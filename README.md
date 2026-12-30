# Redis Helper

_NOTE: This app supports wildcard searches, which are performed via key scans. This should be used with caution in production environments containing a large number of keys, as Redis is single-threaded and key scans can cause bottlenecks._

## Usage

1. Clone
2. Configure App.config
3. Build
4. Run RedisHelper.exe

## Configuration

The only required configurations are redisConnectionString and keyScanCount

![image](https://github.com/user-attachments/assets/01021621-8a4c-4140-9917-d853ff20bb44)

### Partition keys and delimiter

Optionally, you can set a cachePartitionKey and cacheKeyDelimiter, which are used to pull key prefixes. This is meant to give you a high-level view of your keys, if you are creating keys using a common pattern.

Example:

Partition key: 'QA1'

Delimter: ':'

Keys in Redis: QA1:foo, QA1:bar, QA2:baz

Returned prefixes: foo, bar

### How configuration affects queries

If you configure a cachePartitionKey, all queries will be prefixed with the cachePartitionKey + cacheKeyDelimiter.

Example:

Partition key: 'QA1'

Delimter: ':'

User's query: \*foo\*

Actual query sent to Redis: QA1:\*foo\*

<img width="1192" height="825" alt="image" src="https://github.com/user-attachments/assets/d89c98ba-1888-4555-bd79-d7d7eb033c80" />

## Shard tools

The **SHARD TOOLS** button opens a dialog for working with a clustered Redis:

- **Shard map**: each primary shard with its slot ranges and key count.
- **Shard calculator**: type any key (it doesn't need to exist; nothing is read from Redis) to see the part Redis hashes (the `{hash tag}` if present), its slot and the shard that owns it.
- **Create test keys on every shard**: generates N keys per shard by hashing candidate `{hash tags}` locally, then writes them with an optional TTL. **DELETE TEST KEYS** removes everything under the prefix on all shards.

Optional config: `shardTestKeyPrefix` sets the default test key prefix (defaults to `<cachePartitionKey><delimiter>redis-helper-shard-test`).

Test keys look like `<prefix>:{t123}:test`.
