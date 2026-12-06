using System.Text;
using System.Threading.Tasks;
using LMLocal.Infrastructure.Security;
using Newtonsoft.Json.Linq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class ApiKeyProtectionTests
    {
        [Test]
        public void Protect_ThenUnprotect_RoundTripsUnicodeKeys()
        {
            string protectedValue = ApiKeyProtection.Protect("sk-äöü-秘密-key");

            Assert.That(ApiKeyProtection.IsProtected(protectedValue), Is.True);
            Assert.That(ApiKeyProtection.TryUnprotect(protectedValue, out string plain), Is.True);
            Assert.That(plain, Is.EqualTo("sk-äöü-秘密-key"));
        }

        [Test]
        public void TryUnprotect_ReturnsFalse_ForAPlainValue()
        {
            Assert.That(ApiKeyProtection.TryUnprotect("sk-plain", out string plain), Is.False);
            Assert.That(plain, Is.Null);
        }

        [Test]
        public void TryUnprotect_ReturnsFalse_ForACorruptedPayload()
        {
            Assert.That(ApiKeyProtection.TryUnprotect(ApiKeyProtection.ValuePrefix + "AAAA", out string plain), Is.False);
            Assert.That(plain, Is.Null);
        }

        [Test]
        public void ProtectJson_EncryptsOnlyApiKeyValues()
        {
            const string json = "{\"ApiKey\":\"a\",\"providers\":[{\"customApiKey\":\"b\"}],\"Other\":\"c\"}";

            string result = ApiKeyProtection.ProtectJson(json);

            Assert.That(result, Does.Contain(ApiKeyProtection.ValuePrefix));
            Assert.That(result, Does.Not.Contain("\"a\""));
            Assert.That(result, Does.Not.Contain("\"b\""));
            Assert.That(result, Does.Contain("\"c\""));

            var root = JObject.Parse(result);
            Assert.That(ApiKeyProtection.IsProtected((string)root["ApiKey"]), Is.True);
            Assert.That(ApiKeyProtection.IsProtected((string)root["providers"][0]["customApiKey"]), Is.True);
        }

        [Test]
        public void ProtectJson_LeavesHeaderValuesUntouched()
        {
            const string json = "{\"headers\":{\"ApiKey\":\"header-value\"},\"ApiKey\":\"body-value\"}";

            string result = ApiKeyProtection.ProtectJson(json);
            var root = JObject.Parse(result);

            Assert.That((string)root["headers"]["ApiKey"], Is.EqualTo("header-value"));
            Assert.That(ApiKeyProtection.IsProtected((string)root["ApiKey"]), Is.True);
        }

        [Test]
        public void ProtectJson_KeepsNullAndEmptyValues()
        {
            const string json = "{\"customApiKey\":null,\"agents\":[{\"customApiKey\":\"\"}]}";

            string result = ApiKeyProtection.ProtectJson(json);

            Assert.That(result, Is.EqualTo(json));
        }

        [Test]
        public void ProtectJson_DoesNotEncryptTwice()
        {
            string once = ApiKeyProtection.ProtectJson("{\"ApiKey\":\"a\"}");
            string twice = ApiKeyProtection.ProtectJson(once);

            Assert.That(twice, Is.EqualTo(once));
            Assert.That(ApiKeyProtection.UnprotectJson(twice), Does.Contain("\"a\""));
        }

        [Test]
        public void ProtectJson_ReturnsTheInput_WhenTheTextIsNotJson()
        {
            const string broken = "{ not json";

            Assert.That(ApiKeyProtection.ProtectJson(broken), Is.EqualTo(broken));
            Assert.That(ApiKeyProtection.UnprotectJson(broken), Is.EqualTo(broken));
            Assert.That(ApiKeyProtection.IsValidJson(broken), Is.False);
        }

        [Test]
        public void UnprotectJson_KeepsAValueThatCannotBeDecryptedHere()
        {
            string json = "{\"ApiKey\":\"" + ApiKeyProtection.ValuePrefix + "AAAA\"}";

            string result = ApiKeyProtection.UnprotectJson(json);

            Assert.That(JObject.Parse(result)["ApiKey"].ToString(), Is.EqualTo(ApiKeyProtection.ValuePrefix + "AAAA"));
        }

        [Test]
        public void UnprotectJson_RoundTripsAndKeepsComments()
        {
            const string json = "{\n  // keep this note\n  \"ApiKey\": \"sk-secret\"\n}";

            string protectedJson = ApiKeyProtection.ProtectJson(json);
            string restored = ApiKeyProtection.UnprotectJson(protectedJson);

            Assert.That(restored, Does.Contain("keep this note"));
            Assert.That(restored, Does.Contain("sk-secret"));
        }

        [Test]
        public void ProtectJson_KeepsIndentationAndLineEndings()
        {
            const string json = "{\r\n    \"ApiKey\": \"sk\"\r\n}";

            string protectedJson = ApiKeyProtection.ProtectJson(json);

            Assert.That(protectedJson, Does.Contain("{\r\n    \"ApiKey\": \"" + ApiKeyProtection.ValuePrefix));
            Assert.That(protectedJson, Does.EndWith("\"\r\n}"));
        }

        [Test]
        public async Task TryReadModeAsync_ReturnsFalse_WhenTheFileDoesNotExist()
        {
            var fs = new InMemoryFileSystem();

            Assert.That(await ApiKeyProtection.TryReadModeAsync(fs, "settings.json"), Is.False);
        }

        [Test]
        public async Task TryReadModeAsync_ReturnsFalse_WhenTheFlagIsAbsent()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("settings.json", Encoding.UTF8.GetBytes("{\"ApiKey\":\"sk\"}"));

            Assert.That(await ApiKeyProtection.TryReadModeAsync(fs, "settings.json"), Is.False);
        }

        [Test]
        public async Task TryReadModeAsync_ReturnsTheStoredFlag()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("settings.json", Encoding.UTF8.GetBytes("{\"ProtectApiKeysOnDisk\":true}"));

            Assert.That(await ApiKeyProtection.TryReadModeAsync(fs, "settings.json"), Is.True);
        }

        [Test]
        public async Task TryReadModeAsync_ReturnsTrue_WhenTheFileIsCorrupted()
        {
            var fs = new InMemoryFileSystem();
            await fs.WriteAllBytesAsync("settings.json", Encoding.UTF8.GetBytes("{ broken"));

            Assert.That(await ApiKeyProtection.TryReadModeAsync(fs, "settings.json"), Is.True);
        }

        [Test]
        public void TryAnalyze_CountsValuesThatDoNotMatchTheMode()
        {
            string json = "{\"ApiKey\":\"plain\",\"providers\":[{\"customApiKey\":\"" + ApiKeyProtection.ValuePrefix + "AAAA\"}]}";

            Assert.That(ApiKeyProtection.TryAnalyze(json, protectMode: true, out int mismatched, out int unreadable), Is.True);
            Assert.That(mismatched, Is.EqualTo(1));
            Assert.That(unreadable, Is.EqualTo(1));
        }

        [Test]
        public void TryAnalyze_DoesNotCountAnUnreadableKeyAsMismatched_InPlainTextMode()
        {
            string json = "{\"ApiKey\":\"" + ApiKeyProtection.ValuePrefix + "AAAA\"}";

            Assert.That(ApiKeyProtection.TryAnalyze(json, protectMode: false, out int mismatched, out int unreadable), Is.True);
            Assert.That(mismatched, Is.Zero);
            Assert.That(unreadable, Is.EqualTo(1));
        }

        [TestCase("{'ApiKey': 'sk-secret'}")]
        [TestCase("{\"ApiKey\": /* note: \"x\" */ \"sk-secret\"}")]
        [TestCase("{\"ApiKey\": // note\n \"sk-secret\"}")]
        [TestCase("// note\n{\"ApiKey\": \"sk-secret\"}")]
        public void ProtectJson_EncryptsHandEditedValues(string json)
        {
            string protectedJson = ApiKeyProtection.ProtectJson(json);

            Assert.That(protectedJson, Does.Not.Contain("sk-secret"));
            Assert.That(ApiKeyProtection.UnprotectJson(protectedJson), Does.Contain("\"sk-secret\""));
            Assert.That(ApiKeyProtection.TryAnalyze(protectedJson, protectMode: true, out int mismatched, out _), Is.True);
            Assert.That(mismatched, Is.Zero);
        }

        [Test]
        public void ReadModeFromJson_AndSetModeFlag_AcceptALeadingComment()
        {
            const string json = "// note\n{\"ProtectApiKeysOnDisk\": false}";

            Assert.That(ApiKeyProtection.ReadModeFromJson(json), Is.False);
            Assert.That(ApiKeyProtection.ReadModeFromJson(ApiKeyProtection.SetModeFlag(json, protect: true)), Is.True);
        }

        [Test]
        public void IsValidJson_ReturnsFalse_WhenExtraTextFollowsTheJson()
        {
            Assert.That(ApiKeyProtection.IsValidJson("{\"ApiKey\":\"sk\"}}"), Is.False);
        }

        [Test]
        public void TryAnalyze_ReturnsFalse_ForBrokenJson()
        {
            Assert.That(ApiKeyProtection.TryAnalyze("{ broken", protectMode: false, out int mismatched, out int unreadable), Is.False);
            Assert.That(mismatched, Is.Zero);
            Assert.That(unreadable, Is.Zero);
        }

        [Test]
        public void SetModeFlag_AddsAndRemovesTheFlag()
        {
            string withFlag = ApiKeyProtection.SetModeFlag("{\"ApiKey\":\"sk\"}", protect: true);
            Assert.That(withFlag, Does.Contain("\"ProtectApiKeysOnDisk\": true"));

            string withoutFlag = ApiKeyProtection.SetModeFlag(withFlag, protect: false);
            Assert.That(withoutFlag, Does.Contain("\"ProtectApiKeysOnDisk\": false"));
        }

        [Test]
        public void SetModeFlag_ReturnsNull_ForBrokenJson()
        {
            Assert.That(ApiKeyProtection.SetModeFlag("{ broken", protect: true), Is.Null);
        }

        [Test]
        public void UnreadableKeyMessage_MatchesTheValuePrefixContract()
        {
            Assert.That(ApiKeyProtection.IsProtected(ApiKeyProtection.ValuePrefix + "x"), Is.True);
            Assert.That(ApiKeyProtection.IsProtected(null), Is.False);
            Assert.That(ApiKeyProtection.IsProtected(string.Empty), Is.False);
            Assert.That(ApiKeyProtection.UnreadableKeyMessage, Does.Contain("cannot be decrypted"));
        }
    }
}
