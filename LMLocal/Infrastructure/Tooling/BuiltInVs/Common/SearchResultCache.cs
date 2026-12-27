using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;

namespace LMLocal.Infrastructure.Tooling.BuiltInVs.Common
{
    internal interface ISearchResultCache
    {
        /// <summary>Grows on every <see cref="Clear"/>: an entry written under an older number is neither stored nor found.</summary>
        int Version { get; }

        bool TryGet<T>(string cacheKey, int version, out CachedToolResults<T> result) where T : class;
        void Set<T>(string cacheKey, int version, CachedToolResults<T> result) where T : class;

        /// <summary>
        /// The id of the entry stored under <paramref name="cacheKey"/> ("r7"): the first part of a cursor page_token.
        /// </summary>
        string GetId(string cacheKey, int version);

        /// <summary>
        /// Finds an entry by its id.
        /// </summary>
        bool TryGetById<T>(string cacheId, out CachedToolResults<T> result) where T : class;

        void Clear();
    }

    internal class SearchResultCache : ISearchResultCache
    {
        // Ids are sequential and are never reused: Clear does not reset the counter, so a token of a cleared entry finds nothing instead
        // of another result.
        private static long _counter = new Random().Next(100, 900);

        // One lock for the three dictionaries: the version check and the write that follows it must be a single action, otherwise an entry
        // of a workspace that was just closed stays in the cache. Searching itself runs outside the lock.
        private readonly object _sync = new object();
        private readonly Dictionary<string, object> _cache = new Dictionary<string, object>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _idByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, object> _byId = new Dictionary<string, object>(StringComparer.Ordinal);
        private int _version;

        public int Version
        {
            get
            {
                lock (_sync)
                {
                    return _version;
                }
            }
        }

        public bool TryGet<T>(string cacheKey, int version, out CachedToolResults<T> result) where T : class
        {
            result = null;
            if (string.IsNullOrEmpty(cacheKey))
                return false;

            lock (_sync)
            {
                if (version != _version)
                    return false;

                if (!_cache.TryGetValue(cacheKey, out object cached))
                    return false;

                result = cached as CachedToolResults<T>;
                return result != null;
            }
        }

        public void Set<T>(string cacheKey, int version, CachedToolResults<T> result) where T : class
        {
            if (string.IsNullOrEmpty(cacheKey) || result == null)
                return;

            lock (_sync)
            {
                if (version != _version)
                    return;

                _cache[cacheKey] = result;

                if (!_idByKey.TryGetValue(cacheKey, out string id))
                {
                    id = "r" + Interlocked.Increment(ref _counter).ToString(CultureInfo.InvariantCulture);
                    _idByKey[cacheKey] = id;
                }

                _byId[id] = result;
            }
        }

        public string GetId(string cacheKey, int version)
        {
            if (string.IsNullOrEmpty(cacheKey))
                return null;

            lock (_sync)
            {
                if (version != _version)
                    return null;

                return _idByKey.TryGetValue(cacheKey, out string id) ? id : null;
            }
        }

        public bool TryGetById<T>(string cacheId, out CachedToolResults<T> result) where T : class
        {
            result = null;
            if (string.IsNullOrEmpty(cacheId))
                return false;

            lock (_sync)
            {
                if (!_byId.TryGetValue(cacheId, out object cached))
                    return false;

                result = cached as CachedToolResults<T>;
                return result != null;
            }
        }

        public void Clear()
        {
            lock (_sync)
            {
                _version++;
                _cache.Clear();
                _idByKey.Clear();
                _byId.Clear();
            }
        }
    }

    internal class CachedToolResults<T> where T : class
    {
        public List<T> AllResults { get; set; }
        public int ItemsScanned { get; set; }

        /// <summary>Optional note returned with every page of this result set (e.g. a search fallback explanation).</summary>
        public string Note { get; set; }

        /// <summary>
        /// What the entry answers: the file name pattern (find_files), the searched text (search_file_content) or the symbol name
        /// (get_symbol_info_js).
        /// </summary>
        public string Subject { get; set; }
    }
}
