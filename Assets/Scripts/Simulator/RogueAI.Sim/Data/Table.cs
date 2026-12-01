using System;
using System.Collections.Generic;

namespace RogueAI.Sim
{
    /// <summary>Anything stored in a Table. Ids are unique per table and must never change.</summary>
    public interface IHasId { int Id { get; } }

    /// <summary>Edit a record in place (works for structs and classes).</summary>
    public delegate void RefAction<T>(ref T item);

    /// <summary>
    /// What the UI (and any read-only consumer) sees of a table. Reads return
    /// copies of struct records, so UI code cannot change the world by
    /// accident; changes go through commands.
    /// </summary>
    public interface IReadOnlyTable<T> where T : IHasId
    {
        int Count { get; }

        /// <summary>Increments on every add, remove or change. Poll it to know when to rebuild a view.</summary>
        int Version { get; }

        bool Contains(int id);
        bool TryGet(int id, out T item);
        T Get(int id);

        /// <summary>Record at a dense position, 0..Count-1. Use in a for loop to enumerate without allocating.</summary>
        T At(int index);

        event Action<int> Added;
        event Action<int> Changed;
        event Action<int> Removed;
    }

    /// <summary>
    /// A dictionary-like store keyed by int id, backed by a dense array so it
    /// can be enumerated without allocating and edited in place by reference.
    /// Single-threaded: touch it from the main thread only. Removal swaps the
    /// last record into the gap, so order is stable only while nothing is removed.
    /// </summary>
    public sealed class Table<T> : IReadOnlyTable<T> where T : IHasId
    {
        private T[] _items = new T[16];
        private int _count;
        private readonly Dictionary<int, int> _index = new Dictionary<int, int>();

        public int Count => _count;
        public int Version { get; private set; }

        public event Action<int> Added;
        public event Action<int> Changed;
        public event Action<int> Removed;

        public bool Contains(int id) => _index.ContainsKey(id);

        public bool TryGet(int id, out T item)
        {
            if (_index.TryGetValue(id, out int i)) { item = _items[i]; return true; }
            item = default;
            return false;
        }

        public T Get(int id)
        {
            if (!_index.TryGetValue(id, out int i)) throw new KeyNotFoundException("No record with id " + id + " in " + typeof(T).Name + " table");
            return _items[i];
        }

        public T At(int index)
        {
            if ((uint)index >= (uint)_count) throw new ArgumentOutOfRangeException(nameof(index));
            return _items[index];
        }

        /// <summary>Adds a new record. Throws if the id already exists.</summary>
        public void Add(T item)
        {
            int id = item.Id;
            if (_index.ContainsKey(id)) throw new InvalidOperationException(typeof(T).Name + " id " + id + " already exists");
            if (_count == _items.Length) Array.Resize(ref _items, _items.Length * 2);
            _items[_count] = item;
            _index[id] = _count;
            _count++;
            Version++;
            Added?.Invoke(id);
        }

        /// <summary>Adds the record, or replaces the existing one with the same id.</summary>
        public void Set(T item)
        {
            if (_index.TryGetValue(item.Id, out int i))
            {
                _items[i] = item;
                Version++;
                Changed?.Invoke(item.Id);
            }
            else Add(item);
        }

        /// <summary>
        /// Edits a record in place. Raises Changed afterward. The action must not
        /// change the record's Id. Returns false if there is no such record.
        /// </summary>
        public bool Modify(int id, RefAction<T> action)
        {
            if (!_index.TryGetValue(id, out int i)) return false;
            action(ref _items[i]);
            if (_items[i].Id != id) throw new InvalidOperationException("Modify must not change a record's Id");
            Version++;
            Changed?.Invoke(id);
            return true;
        }

        public bool Remove(int id)
        {
            if (!_index.TryGetValue(id, out int i)) return false;
            int last = _count - 1;
            if (i != last)
            {
                _items[i] = _items[last];
                _index[_items[i].Id] = i;
            }
            _items[last] = default;
            _count--;
            _index.Remove(id);
            Version++;
            Removed?.Invoke(id);
            return true;
        }

        public void Clear()
        {
            Array.Clear(_items, 0, _count);
            _count = 0;
            _index.Clear();
            Version++;
        }
    }
}
