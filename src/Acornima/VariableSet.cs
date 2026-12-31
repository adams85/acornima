using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using Acornima.Ast;
using Acornima.Helpers;

namespace Acornima;

using static ExceptionHelper;

// This is a heavily slimmed-down version of HashSet<T> for collecting variable and parameter names.
// It preserves insertion order, which we rely on: in some cases, we need to store an extra 32-bit integer offset that indicates
// the number of parameters for function and catch clause scopes (see also Scope). Normally, we'd simply store this in the
// Scope struct, however its layout is so unfortunate that adding the two extra int fields to it would increase its size by 8 bytes,
// while there'd be 3*4=12 bytes of wasted space as VariableSet needs only 20 bytes but is padded to 24 bytes on x64 architectures.
// Therefore, we include the extra field in VariableSet itself to minimize the memory footprint.
#if DEBUG
[DebuggerDisplay($"{nameof(Count)} = {{{nameof(Count)}}}")]
[DebuggerTypeProxy(typeof(DebugView))]
#endif
internal struct VariableSet
{
    private const int MinAllocatedCount = 5;

    private int[]? _buckets;
    private Variable[]? _entries;
    private int _count;
    public int ParamCount;

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Reset()
    {
        if (_count != 0)
        {
            // Discard the backing arrays when clearing the buckets array starts to become costly,
            // i.e., when its size exceeds 4-8 kB (1024 * 4 = 4 kB).
            if (_buckets!.Length > 1024)
            {
                this = default;
                return;
            }

#if NET6_0_OR_GREATER
            Array.Clear(_buckets!);
#else
            Array.Clear(_buckets!, 0, _buckets!.Length);
#endif
            _count = 0;
        }

        ParamCount = 0;
    }

    public readonly int Count { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _count; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GrowCapacity(int capacity)
    {
        // NOTE: Using a standard growth factor of 2 is a good fit for our use case.
        // (Ideally, the capacity should be a prime number, since primes provides the most
        // uniform distribution across buckets. However, that would be tedious to implement.
        // Starting with 5 and using the following growth formula is good enough.)

        Debug.Assert(capacity >= MinAllocatedCount);

        var newCapacity = (capacity + ((long)capacity >> 1)) | 1;

#if NET6_0_OR_GREATER
        var maxCapacity = Array.MaxLength;
#else
        const int maxCapacity = 0x7FEFFFFF;
#endif

        return
            newCapacity <= maxCapacity ? (int)newCapacity
            : capacity < maxCapacity ? maxCapacity
            : ThrowArgumentOutOfRangeException(nameof(capacity), capacity);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly ref int GetBucketRef(int hashCode)
    {
        int[] buckets = _buckets!;
        return ref buckets[(uint)hashCode % (uint)buckets.Length];
    }

    public void Clear()
    {
        var oldCount = _count;
        if (oldCount != 0)
        {
            Array.Clear(_entries!, 0, oldCount);
#if NET6_0_OR_GREATER
            Array.Clear(_buckets!);
#else
            Array.Clear(_buckets!, 0, _buckets!.Length);
#endif
            _count = 0;
        }
    }

    public void Clear(int maxCapacity)
    {
        if ((_entries?.Length ?? 0) > maxCapacity)
        {
            this = default;
        }
        else
        {
            Clear();
        }
    }

    public bool Add(Identifier identifier)
    {
        Variable[]? entries;

        if (_buckets is null)
        {
            var buckets = new int[MinAllocatedCount];
            entries = new Variable[MinAllocatedCount];

            // Assign member variables after both arrays are allocated to guard against corruption from OOM if second fails.
            _buckets = buckets;
            _entries = entries;
        }
        else
        {
            entries = _entries;
            Debug.Assert(entries is not null, "expected entries to be non-null");
        }

        uint collisionCount = 0;

        var name = identifier.Name;
        int hashCode = name.GetSequenceHashCode();
        ref int bucket = ref GetBucketRef(hashCode);
        int i = bucket - 1; // Value in _buckets is 1-based

        while (i >= 0)
        {
            ref Variable entry = ref entries![i];
            if (entry._hashCode == hashCode && entry._identifier.Name.AsSpan().SequenceEqual(name))
            {
                return false;
            }
            i = entry._next;

            collisionCount++;
            if (collisionCount > (uint)entries.Length)
            {
                // The chain of entries forms a loop, which means a concurrent update has happened.
                throw new InvalidOperationException(ExceptionMessages.ConcurrentUpdatePerformed);
            }
        }

        int index;
        int oldCount = _count;
        if (oldCount == entries!.Length)
        {
            var newSize = GrowCapacity(oldCount);
            Debug.Assert(newSize >= entries.Length);

            var oldEntries = entries;
            entries = new Variable[newSize];
            Array.Copy(oldEntries, entries, oldCount);

            // Assign member variables after both arrays allocated to guard against corruption from OOM if second fails
            _buckets = new int[newSize];

            for (i = 0; i < oldCount; i++)
            {
                ref Variable entry = ref entries[i];
                if (entry._next >= -1)
                {
                    bucket = ref GetBucketRef(entry._hashCode);
                    entry._next = bucket - 1; // Value in _buckets is 1-based
                    bucket = i + 1;
                }
            }

            _entries = entries;
            bucket = ref GetBucketRef(hashCode);
        }

        index = oldCount;
        _count = oldCount + 1;
        entries = _entries;

        {
            ref Variable entry = ref entries![index];
            entry._hashCode = hashCode;
            entry._next = bucket - 1; // Value in _buckets is 1-based
            entry._identifier = identifier;
            bucket = index + 1;
        }

        return true;
    }

    public readonly bool Contains(string name)
    {
        if (_buckets is null)
        {
            return false;
        }

        Variable[]? entries = _entries;
        Debug.Assert(entries is not null, "expected entries to be non-null");

        var count = _count;
        if (count < 4)
        {
            // Fast path: skip hash calculation and entry lookup when there are few entries.

            foreach (ref readonly var entry in new ReadOnlySpan<Variable>(entries, 0, count))
            {
                if (entry.Identifer.Name.AsSpan().SequenceEqual(name))
                {
                    return true;
                }
            }
        }
        else
        {
            uint collisionCount = 0;

            int hashCode = name.GetSequenceHashCode();
            int i = GetBucketRef(hashCode) - 1; // Value in _buckets is 1-based

            while (i >= 0)
            {
                ref Variable entry = ref entries![i];
                if (entry._hashCode == hashCode && entry._identifier.Name.AsSpan().SequenceEqual(name))
                {
                    return true;
                }
                i = entry._next;

                collisionCount++;
                if (collisionCount > (uint)entries.Length)
                {
                    // The chain of entries forms a loop, which means a concurrent update has happened.
                    throw new InvalidOperationException(ExceptionMessages.ConcurrentUpdatePerformed);
                }
            }
        }

        return false;
    }

    /// <remarks>
    /// WARNING: Items should not be added to the <see cref="VariableSet"/> while the returned <see cref="ReadOnlySpan{T}"/> is in use.
    /// </remarks>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal readonly ReadOnlySpan<Variable> AsReadOnlySpan()
    {
        return new ReadOnlySpan<Variable>(_entries, 0, _count);
    }

#if DEBUG
    public readonly Identifier[] ToArray()
    {
        if (_count == 0)
        {
            return Array.Empty<Identifier>();
        }

        var array = new Identifier[_count];
        for (var i = 0; i < _count; i++)
        {
            array[i] = _entries![i]._identifier;
        }
        return array;
    }

    [DebuggerNonUserCode]
    private sealed class DebugView
    {
        private readonly VariableSet _set;

        public DebugView(VariableSet set)
        {
            _set = set;
        }

        [DebuggerBrowsable(DebuggerBrowsableState.RootHidden)]
        public Identifier[] Items => _set.ToArray();
    }
#endif
}
