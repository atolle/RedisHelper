using System.Collections.Generic;
using System.Linq;

namespace RedisHelper.Entities
{
    internal class ShardInfo
    {
        public ShardInfo(string endpoint, string nodeId, List<KeyValuePair<int, int>> slotRanges, long keyCount)
        {
            Endpoint = endpoint;
            NodeId = nodeId;
            SlotRanges = slotRanges;
            KeyCount = keyCount;
        }

        public string Endpoint { get; }
        public string NodeId { get; }
        public List<KeyValuePair<int, int>> SlotRanges { get; }
        public long KeyCount { get; }

        public int SlotCount => SlotRanges.Sum(r => r.Value - r.Key + 1);

        public string SlotRangesText => string.Join(", ", SlotRanges.Select(r => r.Key == r.Value ? r.Key.ToString() : $"{r.Key}-{r.Value}"));

        public bool OwnsSlot(int slot)
        {
            return SlotRanges.Any(r => slot >= r.Key && slot <= r.Value);
        }
    }

    internal class ShardTestKey
    {
        public ShardTestKey(string key, int slot, ShardInfo shard)
        {
            Key = key;
            Slot = slot;
            Shard = shard;
        }

        public string Key { get; }
        public int Slot { get; }
        public ShardInfo Shard { get; }
    }
}
