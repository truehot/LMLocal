using System.Collections.Generic;

namespace System.Linq
{
    /// <summary>
    /// LINQ operators added after .NET Framework 4.8 (<c>MaxBy</c>, <c>MinBy</c>, <c>DistinctBy</c>, <c>Chunk</c>), so a script written for current .NET compiles here.
    /// </summary>
    public static class EnumerableNet6
    {
        /// <summary>Element with the largest key, or the default value when the sequence is empty.</summary>
        public static TSource MaxBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
        {
            return MaxBy(source, keySelector, Comparer<TKey>.Default);
        }

        /// <summary>Element with the largest key by the given comparer, or the default value when the sequence is empty.</summary>
        public static TSource MaxBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IComparer<TKey> comparer)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (keySelector == null) throw new ArgumentNullException(nameof(keySelector));

            comparer = comparer ?? Comparer<TKey>.Default;

            TSource best = default(TSource);
            TKey bestKey = default(TKey);
            bool hasValue = false;
            bool skipNullKeys = default(TKey) == null;

            foreach (TSource item in source)
            {
                TKey key = keySelector(item);

                if (!hasValue)
                {
                    best = item;
                    bestKey = key;
                    hasValue = true;
                    continue;
                }

                if (skipNullKeys)
                {
                    if (key == null)
                        continue;

                    if (bestKey == null)
                    {
                        best = item;
                        bestKey = key;
                        continue;
                    }
                }

                if (comparer.Compare(key, bestKey) > 0)
                {
                    best = item;
                    bestKey = key;
                }
            }

            return best;
        }

        /// <summary>Element with the smallest key, or the default value when the sequence is empty.</summary>
        public static TSource MinBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
        {
            return MinBy(source, keySelector, Comparer<TKey>.Default);
        }

        /// <summary>Element with the smallest key by the given comparer, or the default value when the sequence is empty.</summary>
        public static TSource MinBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IComparer<TKey> comparer)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (keySelector == null) throw new ArgumentNullException(nameof(keySelector));

            comparer = comparer ?? Comparer<TKey>.Default;

            TSource best = default(TSource);
            TKey bestKey = default(TKey);
            bool hasValue = false;
            bool skipNullKeys = default(TKey) == null;

            foreach (TSource item in source)
            {
                TKey key = keySelector(item);

                if (!hasValue)
                {
                    best = item;
                    bestKey = key;
                    hasValue = true;
                    continue;
                }

                if (skipNullKeys)
                {
                    if (key == null)
                        continue;

                    if (bestKey == null)
                    {
                        best = item;
                        bestKey = key;
                        continue;
                    }
                }

                if (comparer.Compare(key, bestKey) < 0)
                {
                    best = item;
                    bestKey = key;
                }
            }

            return best;
        }

        /// <summary>Elements with distinct keys, keeping the first element of every key.</summary>
        public static IEnumerable<TSource> DistinctBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector)
        {
            return DistinctBy(source, keySelector, EqualityComparer<TKey>.Default);
        }

        /// <summary>Elements with distinct keys by the given comparer, keeping the first element of every key.</summary>
        public static IEnumerable<TSource> DistinctBy<TSource, TKey>(this IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IEqualityComparer<TKey> comparer)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (keySelector == null) throw new ArgumentNullException(nameof(keySelector));

            return DistinctByIterator(source, keySelector, comparer ?? EqualityComparer<TKey>.Default);
        }

        /// <summary>Splits the sequence into arrays of at most <paramref name="size"/> elements.</summary>
        public static IEnumerable<TSource[]> Chunk<TSource>(this IEnumerable<TSource> source, int size)
        {
            if (source == null) throw new ArgumentNullException(nameof(source));
            if (size < 1) throw new ArgumentOutOfRangeException(nameof(size));

            return ChunkIterator(source, size);
        }

        private static IEnumerable<TSource> DistinctByIterator<TSource, TKey>(IEnumerable<TSource> source, Func<TSource, TKey> keySelector, IEqualityComparer<TKey> comparer)
        {
            var seen = new HashSet<TKey>(comparer);

            foreach (TSource item in source)
            {
                if (seen.Add(keySelector(item)))
                    yield return item;
            }
        }

        private static IEnumerable<TSource[]> ChunkIterator<TSource>(IEnumerable<TSource> source, int size)
        {
            var chunk = new List<TSource>(size);

            foreach (TSource item in source)
            {
                chunk.Add(item);

                if (chunk.Count == size)
                {
                    yield return chunk.ToArray();
                    chunk.Clear();
                }
            }

            if (chunk.Count > 0)
                yield return chunk.ToArray();
        }
    }
}
