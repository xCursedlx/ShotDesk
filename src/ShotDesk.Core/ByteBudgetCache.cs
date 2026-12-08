namespace ShotDesk.Core;

/// <summary>
/// Кэш с ограничением по объёму (в байтах): при переполнении выбрасываются давно не использованные записи.
/// Нужен для миниатюр: список перестраивается при каждом новом кадре, и без кэша все картинки декодировались бы заново.
/// </summary>
public sealed class ByteBudgetCache<TKey, TValue> where TKey : notnull
{
    readonly long _budget;
    readonly object _gate = new();
    readonly Dictionary<TKey, LinkedListNode<Entry>> _map = new();
    readonly LinkedList<Entry> _lru = new();   // впереди — недавно использованные
    long _bytes;

    sealed record Entry(TKey Key, TValue Value, long Size);

    public ByteBudgetCache(long budgetBytes) => _budget = Math.Max(1, budgetBytes);

    public long Bytes { get { lock (_gate) return _bytes; } }
    public int Count { get { lock (_gate) return _map.Count; } }

    public bool TryGet(TKey key, out TValue value)
    {
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var node))
            {
                _lru.Remove(node); _lru.AddFirst(node);
                value = node.Value.Value;
                return true;
            }
        }
        value = default!;
        return false;
    }

    public void Put(TKey key, TValue value, long size)
    {
        size = Math.Max(0, size);
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var old)) { _bytes -= old.Value.Size; _lru.Remove(old); _map.Remove(key); }
            var node = new LinkedListNode<Entry>(new Entry(key, value, size));
            _lru.AddFirst(node); _map[key] = node; _bytes += size;
            // только что добавленную запись не выбрасываем, даже если она одна больше бюджета
            while (_bytes > _budget && _lru.Count > 1)
            {
                var last = _lru.Last!;
                _lru.RemoveLast(); _map.Remove(last.Value.Key); _bytes -= last.Value.Size;
            }
        }
    }

    public void Clear()
    {
        lock (_gate) { _map.Clear(); _lru.Clear(); _bytes = 0; }
    }
}
