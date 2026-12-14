using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using DJMaxEditor.DJMax;

namespace DJMaxEditor.Editor
{
    /// <summary>
    /// Authoritative UI selection shared by every editor surface and the Inspector.
    /// Events are retained by object identity; no chart data is copied.
    /// </summary>
    public sealed class ChartSelectionService
    {
        private sealed class ReferenceComparer : IEqualityComparer<EventData>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();

            public bool Equals(EventData x, EventData y)
            {
                return object.ReferenceEquals(x, y);
            }

            public int GetHashCode(EventData obj)
            {
                return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
            }
        }

        private readonly List<EventData> _items = new List<EventData>();
        private readonly HashSet<EventData> _itemSet = new HashSet<EventData>(ReferenceComparer.Instance);
        private readonly ReadOnlyCollection<EventData> _readOnlyItems;

        public ChartSelectionService()
        {
            _readOnlyItems = _items.AsReadOnly();
        }

        public event EventHandler SelectionChanged;

        public IList<EventData> Items
        {
            get { return _readOnlyItems; }
        }

        public int Count
        {
            get { return _items.Count; }
        }

        public bool Contains(EventData item)
        {
            if (item == null) return false;
            return _itemSet.Contains(item);
        }

        public void Add(EventData item)
        {
            if (item == null || !_itemSet.Add(item)) return;
            _items.Add(item);
            OnSelectionChanged();
        }

        public bool Remove(EventData item)
        {
            if (item == null || !_itemSet.Remove(item)) return false;
            for (int i = 0; i < _items.Count; i++)
            {
                if (object.ReferenceEquals(_items[i], item))
                {
                    _items.RemoveAt(i);
                    OnSelectionChanged();
                    return true;
                }
            }
            return false;
        }

        public bool RemoveRange(IEnumerable<EventData> items)
        {
            if (items == null || _items.Count == 0)
            {
                return false;
            }

            bool removedAny = false;
            foreach (EventData item in items)
            {
                if (item != null && _itemSet.Remove(item))
                {
                    removedAny = true;
                }
            }

            if (!removedAny)
            {
                return false;
            }

            int write = 0;
            for (int read = 0; read < _items.Count; read++)
            {
                EventData candidate = _items[read];
                if (_itemSet.Contains(candidate))
                {
                    _items[write++] = candidate;
                }
            }
            if (write < _items.Count)
            {
                _items.RemoveRange(write, _items.Count - write);
            }

            OnSelectionChanged();
            return true;
        }

        /// <summary>
        /// Removes any selected event references that are no longer present in <paramref name="model"/>
        /// (for example after Undo removes newly created/pasted notes) so subsequent move/delete edits
        /// cannot resurrect undone ghost events.
        /// </summary>
        public bool PruneMissing(PlayerData model)
        {
            if (_items.Count == 0)
            {
                return false;
            }
            if (model == null || model.Tracks == null)
            {
                Clear();
                return true;
            }

            EventData[] liveEvents = model.Tracks.Events;
            var liveSet = new HashSet<EventData>(ReferenceComparer.Instance);
            if (liveEvents != null)
            {
                for (int i = 0; i < liveEvents.Length; i++)
                {
                    if (liveEvents[i] != null)
                    {
                        liveSet.Add(liveEvents[i]);
                    }
                }
            }

            bool removedAny = false;
            int write = 0;
            for (int read = 0; read < _items.Count; read++)
            {
                EventData candidate = _items[read];
                if (liveSet.Contains(candidate))
                {
                    _items[write++] = candidate;
                }
                else
                {
                    _itemSet.Remove(candidate);
                    removedAny = true;
                }
            }

            if (!removedAny)
            {
                return false;
            }

            _items.RemoveRange(write, _items.Count - write);
            OnSelectionChanged();
            return true;
        }

        public void Toggle(EventData item)
        {
            if (item == null) return;
            if (!Remove(item))
            {
                _itemSet.Add(item);
                _items.Add(item);
                OnSelectionChanged();
            }
        }

        public void Replace(IEnumerable<EventData> events)
        {
            var replacement = new List<EventData>();
            if (events != null)
            {
                var seen = new HashSet<EventData>(ReferenceComparer.Instance);
                foreach (EventData item in events)
                {
                    if (item != null && seen.Add(item))
                    {
                        replacement.Add(item);
                    }
                }
            }

            if (SameItems(replacement))
            {
                return;
            }

            _items.Clear();
            _itemSet.Clear();
            _items.AddRange(replacement);
            for (int i = 0; i < replacement.Count; i++)
            {
                _itemSet.Add(replacement[i]);
            }
            OnSelectionChanged();
        }

        public void Clear()
        {
            if (_items.Count == 0)
            {
                return;
            }

            _items.Clear();
            _itemSet.Clear();
            OnSelectionChanged();
        }

        private bool SameItems(IList<EventData> other)
        {
            if (other == null || other.Count != _items.Count)
            {
                return false;
            }

            for (int i = 0; i < _items.Count; i++)
            {
                if (!object.ReferenceEquals(_items[i], other[i]))
                {
                    return false;
                }
            }
            return true;
        }

        private void OnSelectionChanged()
        {
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}
