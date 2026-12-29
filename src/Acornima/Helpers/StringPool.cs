using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Acornima.Helpers;

using static ExceptionHelper;

/// <summary>
/// A heavily slimmed-down version of <see cref="HashSet{String}"/> which can be used to reduce memory allocations when dissecting a string.
/// </summary>
// Based on:
// * https://github.com/dotnet/runtime/blob/v6.0.8/src/libraries/System.Private.CoreLib/src/System/Collections/Generic/HashSet.cs
// * https://github.com/CommunityToolkit/WindowsCommunityToolkit/blob/v7.1.2/Microsoft.Toolkit.HighPerformance/Buffers/StringPool.cs
internal struct StringPool
{
    private const int MinAllocatedCount = 7;

    private int[]? _buckets;
    private Entry[]? _entries;
    private int _count;

    public readonly int Count { [MethodImpl(MethodImplOptions.AggressiveInlining)] get => _count; }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int GrowCapacity(int capacity)
    {
        // NOTE: Using a standard growth factor of 2 is a good fit for our use case.
        // (Ideally, the capacity should be a prime number, since primes provides the most
        // uniform distribution across buckets. However, that would be tedious to implement.
        // Starting with 7 and using the following growth formula is good enough.)

        Debug.Assert(capacity >= MinAllocatedCount);

        var newCapacity = ((long)capacity + 1 << 1) - 1;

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

    /// <summary>Gets a reference to the specified hashcode's bucket, containing an index into <see cref="_entries"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private readonly ref int GetBucketRef(int hashCode)
    {
        int[] buckets = _buckets!;
        return ref buckets[(uint)hashCode % (uint)buckets.Length];
    }

    /// <summary>
    /// Removes all strings from the <see cref="StringPool"/> object but keeps the backing arrays for reuse.
    /// </summary>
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

    /// <summary>Adds the specified string to the <see cref="StringPool"/> object if it's not already contained.</summary>
    /// <param name="value">The string to add.</param>
    /// <returns>The stored string instance.</returns>
    public string GetOrCreate(ReadOnlySpan<char> value)
    {
        Entry[]? entries;

        if (_buckets is null)
        {
            var buckets = new int[MinAllocatedCount];
            entries = new Entry[MinAllocatedCount];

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

        int hashCode = value.GetSequenceHashCode();
        ref int bucket = ref GetBucketRef(hashCode);
        int i = bucket - 1; // Value in _buckets is 1-based

        while (i >= 0)
        {
            ref Entry entry = ref entries![i];
            if (entry.HashCode == hashCode && entry.Value.AsSpan().SequenceEqual(value))
            {
                return entry.Value;
            }
            i = entry.Next;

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
            entries = new Entry[newSize];
            Array.Copy(oldEntries, entries, oldCount);

            // Assign member variables after both arrays allocated to guard against corruption from OOM if second fails
            _buckets = new int[newSize];

            for (i = 0; i < oldCount; i++)
            {
                ref Entry entry = ref entries[i];
                if (entry.Next >= -1)
                {
                    bucket = ref GetBucketRef(entry.HashCode);
                    entry.Next = bucket - 1; // Value in _buckets is 1-based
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
            ref Entry entry = ref entries![index];
            entry.HashCode = hashCode;
            entry.Next = bucket - 1; // Value in _buckets is 1-based
            entry.Value = value.ToString();
            bucket = index + 1;

            return entry.Value;
        }
    }

    private struct Entry
    {
        public int HashCode;
        public int Next; // 0-based index of next entry in chain; -1 means end of chain
        public string Value;
    }
}
