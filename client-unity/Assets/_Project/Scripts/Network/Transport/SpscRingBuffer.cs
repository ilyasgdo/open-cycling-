using System;
using System.Threading;

namespace Velo.Network.Transport
{
    /// <summary>
    /// Lock-free single-producer single-consumer bounded ring buffer backed by pre-allocated slots.
    /// Zero GC allocations during steady-state Enqueue/Dequeue.
    /// </summary>
    public sealed class SpscRingBuffer<T> where T : class
    {
        private readonly T[] _slots;
        private readonly int _mask;
        private int _head;
        private int _tail;

        public int Capacity => _slots.Length - 1;

        public SpscRingBuffer(int powerOfTwoCapacity, Func<T> slotFactory)
        {
            if (powerOfTwoCapacity < 2 || (powerOfTwoCapacity & (powerOfTwoCapacity - 1)) != 0)
            {
                throw new ArgumentOutOfRangeException(nameof(powerOfTwoCapacity), "Must be power of two >= 2.");
            }
            if (slotFactory == null)
            {
                throw new ArgumentNullException(nameof(slotFactory));
            }

            _slots = new T[powerOfTwoCapacity];
            _mask = powerOfTwoCapacity - 1;
            for (int i = 0; i < powerOfTwoCapacity; i++)
            {
                _slots[i] = slotFactory();
            }
        }

        /// <summary>
        /// Acquires the next writable producer slot without advancing head yet.
        /// Returns null when the ring buffer is full.
        /// </summary>
        public T AcquireWriteSlot()
        {
            int head = Volatile.Read(ref _head);
            int next = (head + 1) & _mask;
            int tail = Volatile.Read(ref _tail);
            if (next == tail)
            {
                return null;
            }
            return _slots[head];
        }

        public void CommitWrite()
        {
            int head = Volatile.Read(ref _head);
            int next = (head + 1) & _mask;
            Volatile.Write(ref _head, next);
        }

        /// <summary>
        /// Peeks the next readable consumer slot. Returns null when empty.
        /// </summary>
        public T PeekReadSlot()
        {
            int tail = Volatile.Read(ref _tail);
            int head = Volatile.Read(ref _head);
            if (tail == head)
            {
                return null;
            }
            return _slots[tail];
        }

        public void CommitRead()
        {
            int tail = Volatile.Read(ref _tail);
            int next = (tail + 1) & _mask;
            Volatile.Write(ref _tail, next);
        }

        public void Clear()
        {
            Volatile.Write(ref _tail, Volatile.Read(ref _head));
        }
    }
}
