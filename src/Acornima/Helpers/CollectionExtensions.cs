namespace System.Collections.Generic;

internal static class CollectionExtensions
{
    public static void Clear<T>(this List<T> list, int maxCapacity)
    {
        list.Clear();
        if (list.Capacity > maxCapacity)
        {
            list.Capacity = 0;
        }
    }

    public static void Clear<T>(ref HashSet<T>? hashSet, int maxCapacity)
    {
        if (hashSet is not null)
        {
#if NET9_0_OR_GREATER
            if (hashSet.Capacity > maxCapacity)
#else
            if (hashSet.Count > maxCapacity)
#endif
            {
                hashSet = null;
                return;
            }

            hashSet.Clear();
        }
    }

    public static void Clear<TKey, TValue>(ref Dictionary<TKey, TValue>? dictionary, int maxCapacity)
        where TKey : notnull
    {
        if (dictionary is not null)
        {
#if NET9_0_OR_GREATER
            if (dictionary.Capacity > maxCapacity)
#else
            if (dictionary.Count > maxCapacity)
#endif
            {
                dictionary = null;
                return;
            }

            dictionary.Clear();
        }
    }
}
