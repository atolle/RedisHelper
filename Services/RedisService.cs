using RedisHelper.Entities;
using StackExchange.Redis;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace RedisHelper
{
    internal class RedisService
    {
        private readonly string redisConnectionString = ConfigurationManager.AppSettings["redisConnectionString"];
        private readonly string redisMigrateToConnectionString = ConfigurationManager.AppSettings["redisMigrateToConnectionString"];
        private readonly string cacheKeyDelimiter = ConfigurationManager.AppSettings["cacheKeyDelimiter"] ?? ":";
        private readonly int keyScanCount;
        private readonly Lazy<ConnectionMultiplexer> redisLazyConnection;
        private readonly Lazy<ConnectionMultiplexer> redisMigrateToLazyConnection;
        private ConnectionMultiplexer redisConnection => redisLazyConnection.Value;
        private ConnectionMultiplexer redisMigrateToConnection => redisMigrateToLazyConnection.Value;
        private readonly IDatabase redisDatabase;
        private readonly IDatabase redisMigrateToDatabase;

        public RedisService()
        {
            if (string.IsNullOrWhiteSpace(redisConnectionString))
            {
                throw new Exception("Configure Redis connection string in RedisHelper.exe.config.");
            }

            int appSettingsKeyScanCount;
            keyScanCount = int.TryParse(ConfigurationManager.AppSettings["keyScanCount"], out appSettingsKeyScanCount) ? appSettingsKeyScanCount : 1000000;
            redisLazyConnection = new Lazy<ConnectionMultiplexer>(() => ConnectionMultiplexer.Connect(redisConnectionString));
            redisDatabase = redisConnection.GetDatabase();

            if (!string.IsNullOrEmpty(redisMigrateToConnectionString))
            {
                redisMigrateToLazyConnection = new Lazy<ConnectionMultiplexer>(() => ConnectionMultiplexer.Connect(redisMigrateToConnectionString));
                redisMigrateToDatabase = redisMigrateToConnection.GetDatabase();
            }
        }

        public bool IsMigrateMode()
        {
            return !string.IsNullOrEmpty(redisConnectionString) &&! string.IsNullOrEmpty(redisMigrateToConnectionString);
        }

        public string Get(string key)
        {
            return redisDatabase.StringGet(key);
        }

        public List<string> GetWildcard(string wildCardKey)
        {
            var result = new List<string>();

            foreach (var server in GetServers())
            {
                var keys = server.Keys(0, wildCardKey, keyScanCount);
                var redisKeys = keys.ToList();

                result.AddRange(redisKeys.Select(key => (string)key));
            }

            return result;
        }

        public TimeSpan? GetTtl(string key)
        {
            return redisDatabase.KeyTimeToLive(key);
        }

        public string GetShard(string key)
        {
            var slot = redisConnection.HashSlot(key);
            var endpoint = redisDatabase.IdentifyEndpoint(key);

            return endpoint == null
                ? $"unknown (slot {slot})"
                : $"{endpoint} (slot {slot})";
        }

        public int GetHashSlot(string key)
        {
            return redisConnection.HashSlot(key);
        }

        /// <summary>
        /// The portion of the key Redis actually hashes: the contents of the first non-empty {hash tag}, otherwise the whole key.
        /// </summary>
        public static string GetHashedPortion(string key)
        {
            var open = key.IndexOf('{');

            if (open > -1)
            {
                var close = key.IndexOf('}', open + 1);

                if (close > open + 1)
                {
                    return key.Substring(open + 1, close - open - 1);
                }
            }

            return key;
        }

        /// <summary>
        /// One entry per primary shard: endpoint, owned slot ranges and key count. Works for keys that don't exist yet,
        /// since placement only depends on the key's hash slot.
        /// </summary>
        public List<ShardInfo> GetShards()
        {
            var shards = new List<ShardInfo>();

            foreach (var server in GetServers())
            {
                // The cached topology doesn't need admin mode; CLUSTER NODES does, so it's only a fallback.
                var config = server.ClusterConfiguration;

                if (config == null)
                {
                    try
                    {
                        config = server.ClusterNodes();
                    }
                    catch (Exception ex) when (ex is RedisServerException || ex is RedisCommandException)
                    {
                        // Not a cluster (or admin mode is off): treat as a single node owning every slot.
                    }
                }

                var self = config?.Nodes.FirstOrDefault(n => n.IsMyself)
                    ?? config?.Nodes.FirstOrDefault(n => Equals(n.EndPoint, server.EndPoint));
                var ranges = self == null
                    ? new List<KeyValuePair<int, int>> { new KeyValuePair<int, int>(0, 16383) }
                    : self.Slots.Select(s => new KeyValuePair<int, int>(s.From, s.To)).ToList();

                shards.Add(new ShardInfo(server.EndPoint.ToString(), self?.NodeId, ranges, server.DatabaseSize(0)));
            }

            return shards
                .OrderBy(s => s.SlotRanges.Count > 0 ? s.SlotRanges.Min(r => r.Key) : int.MaxValue)
                .ToList();
        }

        /// <summary>
        /// Creates keysPerShard keys on every shard. Each key gets its own {hash tag}; candidate tags are hashed locally
        /// until every shard has enough, so nothing is written unless all shards can be covered.
        /// </summary>
        public List<ShardTestKey> CreateShardTestKeys(string prefix, int keysPerShard, TimeSpan? ttl)
        {
            ValidateTestKeyPrefix(prefix);

            var shards = GetShards().Where(s => s.SlotCount > 0).ToList();

            if (shards.Count == 0)
            {
                throw new Exception("No shards found.");
            }

            const int maxAttempts = 1000000;
            var delimiter = TestKeyDelimiter;
            var counts = shards.ToDictionary(s => s, s => 0);
            var keys = new List<ShardTestKey>();

            for (var attempt = 0; attempt < maxAttempts && counts.Values.Any(c => c < keysPerShard); attempt++)
            {
                var key = $"{prefix}{delimiter}{{t{attempt}}}{delimiter}test";
                var slot = GetHashSlot(key);
                var shard = shards.FirstOrDefault(s => s.OwnsSlot(slot));

                if (shard == null || counts[shard] >= keysPerShard)
                {
                    continue;
                }

                counts[shard]++;
                keys.Add(new ShardTestKey(key, slot, shard));
            }

            if (counts.Values.Any(c => c < keysPerShard))
            {
                throw new Exception("Could not generate keys for every shard. Nothing was written.");
            }

            foreach (var testKey in keys)
            {
                redisDatabase.StringSet(testKey.Key, "test", ttl);
            }

            return keys;
        }

        /// <summary>
        /// Deletes every key under the test prefix on every shard. Keys are deleted individually because
        /// multi-key deletes fail across slots in a cluster.
        /// </summary>
        public int DeleteShardTestKeys(string prefix)
        {
            ValidateTestKeyPrefix(prefix);

            const int batchSize = 500;
            var deleted = 0;

            foreach (var server in GetServers())
            {
                var keys = server.Keys(0, $"{prefix}{TestKeyDelimiter}*", keyScanCount).ToList();

                for (var i = 0; i < keys.Count; i += batchSize)
                {
                    var batch = redisDatabase.CreateBatch();
                    var tasks = keys.Skip(i).Take(batchSize).Select(k => batch.KeyDeleteAsync(k)).ToList();

                    batch.Execute();
                    Task.WaitAll(tasks.Cast<Task>().ToArray());
                    deleted += tasks.Count(t => t.Result);
                }
            }

            return deleted;
        }

        private string TestKeyDelimiter => string.IsNullOrEmpty(cacheKeyDelimiter) ? ":" : cacheKeyDelimiter;

        private static void ValidateTestKeyPrefix(string prefix)
        {
            if (string.IsNullOrWhiteSpace(prefix) || prefix.IndexOfAny(new[] { '{', '}', '*', '?', '[', ']', '\\' }) > -1)
            {
                throw new Exception("Test key prefix is required and cannot contain { } * ? [ ] \\");
            }
        }

        public void Set(string key, string value)
        {
            redisDatabase.StringSet(key, value);
        }

        public void SetBatch(Dictionary<string, string> entries)
        {
            const int batchSize = 500;
            var batch = redisDatabase.CreateBatch();
            var tasks = new List<Task>();

            foreach (var kvp in entries)
            {
                tasks.Add(batch.StringSetAsync(kvp.Key, kvp.Value));
                if (tasks.Count % batchSize == 0)
                {
                    batch.Execute();
                    Task.WhenAll(tasks).Wait();
                    tasks.Clear();
                    batch = redisDatabase.CreateBatch();
                }
            }

            if (tasks.Count > 0)
            {
                batch.Execute();
                Task.WhenAll(tasks).Wait();
            }
        }

        public void Delete(string key)
        {
            redisDatabase.KeyDelete(key);
        }

        public void DeleteMulti(List<string> keys)
        {
            redisDatabase.KeyDelete(keys.Select(k => (RedisKey)k).ToArray());
        }

        public MigrationResult MigrateRedis()
        {
            if (redisMigrateToDatabase == null)
                throw new Exception("Configure redisMigrateToConnectionString in RedisHelper.exe.config.");

            var sw = Stopwatch.StartNew();
            var endpoints = redisConnection.GetEndPoints();
            int migrated = 0, skipped = 0, failed = 0;
            const int batchSize = 500;

            foreach (var endpoint in endpoints)
            {
                var server = redisConnection.GetServer(endpoint);
                if (server.IsReplica)
                    continue;

                var keys = server.Keys(0, "*", keyScanCount).ToList();

                for (int i = 0; i < keys.Count; i += batchSize)
                {
                    var chunk = keys.Skip(i).Take(batchSize).ToList();

                    try
                    {
                        // batch read
                        var readBatch = redisDatabase.CreateBatch();
                        var reads = chunk.Select(key => (
                            key,
                            value: readBatch.StringGetAsync(key),
                            ttl: readBatch.KeyTimeToLiveAsync(key)
                        )).ToList();
                        readBatch.Execute();

                        // batch write
                        var writeBatch = redisMigrateToDatabase.CreateBatch();
                        var writes = new List<Task>();

                        foreach (var (key, valueTask, ttlTask) in reads)
                        {
                            var value = valueTask.Result;
                            var ttl = ttlTask.Result;

                            if (value.IsNull)
                            {
                                Interlocked.Increment(ref skipped);
                                continue;
                            }

                            writes.Add(ttl.HasValue
                                ? writeBatch.StringSetAsync(MigrateKey(key), value, ttl)
                                : writeBatch.StringSetAsync(MigrateKey(key), value));
                        }

                        writeBatch.Execute();
                        Task.WhenAll(writes).Wait();

                        var count = Interlocked.Add(ref migrated, writes.Count);
                        if (count % 1000 == 0)
                            Console.WriteLine($"Progress: {count} migrated, {skipped} skipped, {failed} failed — elapsed: {sw.Elapsed:hh\\:mm\\:ss}");
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"FAILED batch at offset {i}: {ex.Message}");
                        Interlocked.Add(ref failed, batchSize);
                    }
                }
            }

            sw.Stop();
            Console.WriteLine($"Migration completed in {sw.Elapsed:hh\\:mm\\:ss\\.fff} — {migrated} migrated, {skipped} skipped, {failed} failed");
            return new MigrationResult(migrated, failed, skipped, sw.Elapsed);
        }

        private string MigrateKey(string key)
        {
            var delimiterIndex = key.IndexOf(cacheKeyDelimiter);

            if (delimiterIndex == -1)
            {
                return key;
            }                

            var prefix = key.Substring(0, delimiterIndex);
            var rest = key.Substring(delimiterIndex + 1);
            return $"{{{prefix}}}:{rest}";
        }

        private IEnumerable<IServer> GetServers()
        {
            /// GetEndPoints(configuredOnly: false) returns every endpoint the multiplexer knows about,
            /// including the seed endpoint used to establish the connection. For Managed
            /// Redis, that seed endpoint resolves to the same physical shard as one of the discovered
            /// endpoints, so scanning all of them double-counts that shard. Excluding the configured
            /// seed(s) from the discovered set leaves exactly the real per-shard endpoints.
            var configuredSeeds = redisConnection.GetEndPoints(configuredOnly: true);
            var allEndpoints = redisConnection.GetEndPoints(configuredOnly: false);

            var shardEndpoints = allEndpoints.Except(configuredSeeds).ToList();

            // Fallback: if discovery found nothing beyond the seed (non-cluster / single-node case), just use the seed itself.
            var targets = shardEndpoints.Any() ? shardEndpoints : configuredSeeds.ToList();

            return targets
                .Select(ep => redisConnection.GetServer(ep))
                .Where(s => !s.IsReplica);
        }
    }
}
