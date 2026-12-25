namespace Zephyron.Gui;

// Значки уже на диске. Удерживаем в памяти только последние записи.
internal sealed class BoundedCache<T>(int capacity)
{
    private readonly Dictionary<string, T> _items = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<string> _order = new();

    public bool TryGetValue(string key, out T value)
    {
        lock (_items) return _items.TryGetValue(key, out value!);
    }

    public bool ContainsKey(string key) => TryGetValue(key, out _);

    public T this[string key]
    {
        set
        {
            lock (_items)
            {
                if (!_items.ContainsKey(key))
                {
                    if (_items.Count >= capacity) _items.Remove(_order.Dequeue());
                    _order.Enqueue(key);
                }
                _items[key] = value;
            }
        }
    }

    public T GetOrAdd(string key, Func<string, T> make)
    {
        if (TryGetValue(key, out var item)) return item;
        var created = make(key);
        lock (_items)
        {
            if (_items.TryGetValue(key, out item)) return item;
            return this[key] = created;
        }
    }
}
