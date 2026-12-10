using System;
using System.Collections.Generic;
using System.Linq;

namespace WatermarkTool.Core.Caching
{
    /// <summary>
    /// 带互斥锁 + 按「代价」预算的真 LRU。
    ///
    /// 为什么要按字节而不是按条数：一个水印块位图或一张 PDF 图层单条就能到上百 MB，
    /// 只限条数会让几十条吃掉几个 GB；反过来只看条数又会把小的测量结果挤掉。
    /// 预算用 <c>Func&lt;long&gt;</c> 惰性求值，方便诊断 / 测试时临时压小。
    /// </summary>
    public sealed class SizedLru<TKey, TValue>
    {
        private readonly object _gate = new object();
        private readonly Dictionary<TKey, LinkedListNode<Entry>> _map;
        private readonly LinkedList<Entry> _order = new LinkedList<Entry>();
        private readonly Func<TValue, long> _cost;
        private readonly Func<long> _budget;
        private readonly int _minKeep;
        private long _total;

        private sealed class Entry
        {
            public TKey Key;
            public TValue Value;
            public long Cost;
        }

        public SizedLru(Func<TValue, long> cost, Func<long> budget, int minKeep = 1,
            IEqualityComparer<TKey> comparer = null)
        {
            _cost = cost ?? (_ => 1L);
            _budget = budget ?? (() => long.MaxValue);
            _minKeep = Math.Max(0, minKeep);
            _map = new Dictionary<TKey, LinkedListNode<Entry>>(comparer ?? EqualityComparer<TKey>.Default);
        }

        public int Count
        {
            get { lock (_gate) return _map.Count; }
        }

        public long TotalCost
        {
            get { lock (_gate) return _total; }
        }

        public bool TryGet(TKey key, out TValue value)
        {
            lock (_gate)
            {
                if (_map.TryGetValue(key, out var node))
                {
                    _order.Remove(node);
                    _order.AddFirst(node);
                    value = node.Value.Value;
                    return true;
                }
            }
            value = default;
            return false;
        }

        public void Set(TKey key, TValue value)
        {
            var cost = Math.Max(0L, _cost(value));
            lock (_gate)
            {
                // 单条就超预算：直接拒收。否则「一进去就把缓存清光」，反而反复重渲染。
                if (cost > _budget() && _minKeep == 0) return;

                if (_map.TryGetValue(key, out var existing))
                {
                    _total -= existing.Value.Cost;
                    _order.Remove(existing);
                    _map.Remove(key);
                }

                var node = _order.AddFirst(new Entry { Key = key, Value = value, Cost = cost });
                _map[key] = node;
                _total += cost;
                TrimLocked();
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _map.Clear();
                _order.Clear();
                _total = 0;
            }
        }

        /// <summary>把占用压回预算（正常路径由 Set 自动完成，诊断 / 测试可主动调用）。</summary>
        public void Trim()
        {
            lock (_gate) TrimLocked();
        }

        private void TrimLocked()
        {
            var budget = _budget();
            while (_total > budget && _order.Count > _minKeep)
            {
                var last = _order.Last;
                _order.RemoveLast();
                _map.Remove(last.Value.Key);
                _total -= last.Value.Cost;
            }
        }
    }
}
