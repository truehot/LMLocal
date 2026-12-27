using System.Collections.Generic;
using LMLocal.Infrastructure.Tooling.BuiltInVs.Common;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure.Tooling.BuiltInVs.Common
{
    /// <summary>
    /// Entry ids ("r7") are what a cursor page_token names: stable for a live entry, never reused after Clear.
    /// A version taken before Clear finds nothing and stores nothing, so a search that began before a workspace change leaves no entry behind.
    /// </summary>
    [TestFixture]
    public class SearchResultCacheTests
    {
        private static CachedToolResults<string> Entry(params string[] items)
        {
            return new CachedToolResults<string> { AllResults = new List<string>(items), ItemsScanned = items.Length };
        }

        [Test]
        public void Id_IsRPlusANumber_AndTheSameKeyKeepsItsId()
        {
            var cache = new SearchResultCache();

            cache.Set("k1", cache.Version, Entry("a"));
            string id = cache.GetId("k1", cache.Version);
            cache.Set("k1", cache.Version, Entry("a", "b"));

            Assert.That(id, Does.Match("^r[0-9]+$"));
            Assert.That(cache.GetId("k1", cache.Version), Is.EqualTo(id));
        }

        [Test]
        public void DifferentKeys_GetDifferentIds()
        {
            var cache = new SearchResultCache();

            cache.Set("k1", cache.Version, Entry("a"));
            cache.Set("k2", cache.Version, Entry("b"));

            Assert.That(cache.GetId("k1", cache.Version), Is.Not.EqualTo(cache.GetId("k2", cache.Version)));
        }

        [Test]
        public void TryGetById_FindsTheLatestEntryOfTheKey()
        {
            var cache = new SearchResultCache();
            cache.Set("k1", cache.Version, Entry("a"));
            string id = cache.GetId("k1", cache.Version);
            cache.Set("k1", cache.Version, Entry("a", "b"));

            Assert.That(cache.TryGetById(id, out CachedToolResults<string> found), Is.True);
            Assert.That(found.AllResults, Is.EqualTo(new[] { "a", "b" }));
        }

        [Test]
        public void TryGetById_OfAnotherEntryType_IsAMiss()
        {
            var cache = new SearchResultCache();
            cache.Set("k1", cache.Version, Entry("a"));

            Assert.That(cache.TryGetById(cache.GetId("k1", cache.Version), out CachedToolResults<object> _), Is.False);
        }

        [Test]
        public void Clear_DropsTheEntries_AndANewEntryOfTheSameKeyGetsANewId()
        {
            var cache = new SearchResultCache();
            cache.Set("k1", cache.Version, Entry("a"));
            string oldId = cache.GetId("k1", cache.Version);

            cache.Clear();

            Assert.That(cache.GetId("k1", cache.Version), Is.Null);
            Assert.That(cache.TryGetById(oldId, out CachedToolResults<string> _), Is.False);

            cache.Set("k1", cache.Version, Entry("a"));

            Assert.That(cache.GetId("k1", cache.Version), Is.Not.EqualTo(oldId));
            Assert.That(cache.TryGetById(oldId, out CachedToolResults<string> _), Is.False);
        }

        [Test]
        public void Version_GrowsOnEveryClear()
        {
            var cache = new SearchResultCache();
            int first = cache.Version;

            cache.Clear();
            int second = cache.Version;
            cache.Clear();

            Assert.That(second, Is.GreaterThan(first));
            Assert.That(cache.Version, Is.GreaterThan(second));
        }

        [Test]
        public void Set_WithTheVersionOfBeforeTheClear_StoresNothing()
        {
            var cache = new SearchResultCache();
            int outdated = cache.Version;

            cache.Clear();
            cache.Set("k1", outdated, Entry("a"));

            Assert.That(cache.TryGet("k1", cache.Version, out CachedToolResults<string> _), Is.False);
            Assert.That(cache.GetId("k1", cache.Version), Is.Null);
        }

        [Test]
        public void TryGet_WithTheVersionOfBeforeTheClear_FindsNothing()
        {
            var cache = new SearchResultCache();
            int outdated = cache.Version;
            cache.Clear();
            cache.Set("k1", cache.Version, Entry("b"));

            Assert.That(cache.TryGet("k1", outdated, out CachedToolResults<string> _), Is.False);
            Assert.That(cache.GetId("k1", outdated), Is.Null);
            Assert.That(cache.TryGet("k1", cache.Version, out CachedToolResults<string> stored), Is.True);
            Assert.That(stored.AllResults, Is.EqualTo(new[] { "b" }));
        }

        [Test]
        public void IdsAreNotReusedByAnotherCacheInTheSameProcess()
        {
            var first = new SearchResultCache();
            var second = new SearchResultCache();
            first.Set("k", first.Version, Entry("a"));
            second.Set("k", second.Version, Entry("a"));

            Assert.That(first.GetId("k", first.Version), Is.Not.EqualTo(second.GetId("k", second.Version)));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("r1")]
        public void UnknownOrEmpty_IsAMiss(string id)
        {
            var cache = new SearchResultCache();

            Assert.That(cache.TryGetById(id, out CachedToolResults<string> _), Is.False);
            Assert.That(cache.GetId(id, cache.Version), Is.Null);
        }
    }
}
