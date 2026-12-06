using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.ModelsList;
using LMLocal.Infrastructure.Security;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.WebView.Controllers;
using Moq;
using NUnit.Framework;

namespace LMLocal.Tests.Unit.Infrastructure
{
    [TestFixture]
    public class SettingsControllerTests
    {
        private Mock<ISettingsManager> _settingsManagerMock;
        private Mock<ITestConnectionService> _testConnectionServiceMock;
        private Mock<ICertificatePathValidator> _certificatePathValidatorMock;
        private Mock<IApiKeyProtectionService> _apiKeyProtectionServiceMock;
        private SettingsController _controller;

        [SetUp]
        public void SetUp()
        {
            _settingsManagerMock = new Mock<ISettingsManager>();
            _settingsManagerMock
                .Setup(m => m.SetAiToolsModeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            _testConnectionServiceMock = new Mock<ITestConnectionService>();
            _certificatePathValidatorMock = new Mock<ICertificatePathValidator>();
            _apiKeyProtectionServiceMock = new Mock<IApiKeyProtectionService>();
            _controller = new SettingsController(
                _settingsManagerMock.Object,
                _testConnectionServiceMock.Object,
                _certificatePathValidatorMock.Object,
                _apiKeyProtectionServiceMock.Object);
        }

        [TearDown]
        public void TearDown()
        {
            _controller = null;
            _settingsManagerMock = null;
            _testConnectionServiceMock = null;
            _certificatePathValidatorMock = null;
            _apiKeyProtectionServiceMock = null;
        }

        // =========================================================================
        // SetApiKeyProtectionAsync / GetApiKeyProtectionStatusAsync
        // =========================================================================

        [Test]
        public async Task SetApiKeyProtectionAsync_DelegatesRequestedModeAndReturnsResultJson()
        {
            _apiKeyProtectionServiceMock
                .Setup(s => s.SetModeAsync(true, It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ApiKeyProtectionResult
                {
                    Success = true,
                    Status = new ApiKeyProtectionStatus { Protected = true }
                });

            var result = await _controller.SetApiKeyProtectionAsync("{\"protect\":true}");

            Assert.That(result, Does.Contain("\"Success\":true"));
            Assert.That(result, Does.Contain("\"Protected\":true"));
            _apiKeyProtectionServiceMock.Verify(s => s.SetModeAsync(true, It.IsAny<CancellationToken>()), Times.Once);
        }

        [Test]
        public async Task SetApiKeyProtectionAsync_NullJson_ReturnsErrorWithoutCallingTheService()
        {
            var result = await _controller.SetApiKeyProtectionAsync(null);

            Assert.That(result, Does.Contain("\"Success\":false"));
            _apiKeyProtectionServiceMock.Verify(s => s.SetModeAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()), Times.Never);
        }

        [Test]
        public async Task SetApiKeyProtectionAsync_WhenServiceThrows_ReturnsErrorJson()
        {
            _apiKeyProtectionServiceMock
                .Setup(s => s.SetModeAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("disk failure"));

            var result = await _controller.SetApiKeyProtectionAsync("{\"protect\":false}");

            Assert.That(result, Does.Contain("\"Success\":false"));
            Assert.That(result, Does.Contain("disk failure"));
        }

        [Test]
        public async Task GetApiKeyProtectionStatusAsync_ReturnsStatusJson()
        {
            _apiKeyProtectionServiceMock
                .Setup(s => s.GetStatusAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(new ApiKeyProtectionStatus
                {
                    Protected = true,
                    Files =
                    {
                        new ApiKeyProtectionFileStatus { FileName = "providers.json", MismatchedKeys = 1 }
                    }
                });

            var result = await _controller.GetApiKeyProtectionStatusAsync();

            Assert.That(result, Does.Contain("\"Protected\":true"));
            Assert.That(result, Does.Contain("providers.json"));
            Assert.That(result, Does.Contain("\"MismatchedKeys\":1"));
        }

        // =========================================================================
        // SetAiToolsAsync
        // =========================================================================

        [Test]
        public async Task SetAiToolsAsync_ReadOnly_ReturnsTrueAndDelegatesMode()
        {
            var json = "{\"mode\":\"readonly\"}";
            var result = await _controller.SetAiToolsAsync(json);

            Assert.That(result, Is.True);
            _settingsManagerMock.Verify(
                m => m.SetAiToolsModeAsync("readonly", It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task SetAiToolsAsync_ReadWrite_ReturnsTrueAndDelegatesMode()
        {
            var json = "{\"mode\":\"readwrite\"}";
            var result = await _controller.SetAiToolsAsync(json);

            Assert.That(result, Is.True);
            _settingsManagerMock.Verify(
                m => m.SetAiToolsModeAsync("readwrite", It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task SetAiToolsAsync_NoTools_ReturnsTrueAndDelegatesMode()
        {
            var json = "{\"mode\":\"none\"}";
            var result = await _controller.SetAiToolsAsync(json);

            Assert.That(result, Is.True);
            _settingsManagerMock.Verify(
                m => m.SetAiToolsModeAsync("none", It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task SetAiToolsAsync_UnrecognizedMode_StillDelegatesToManager()
        {
            var json = "{\"mode\":\"garbage\"}";
            var result = await _controller.SetAiToolsAsync(json);

            Assert.That(result, Is.True);
            _settingsManagerMock.Verify(
                m => m.SetAiToolsModeAsync("garbage", It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task SetAiToolsAsync_WhenManagerThrows_ReturnsFalse()
        {
            _settingsManagerMock
                .Setup(m => m.SetAiToolsModeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("disk failure"));

            var json = "{\"mode\":\"readwrite\"}";
            var result = await _controller.SetAiToolsAsync(json);

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task SetAiToolsAsync_NullJson_ReturnsFalse()
        {
            var result = await _controller.SetAiToolsAsync(null);

            Assert.That(result, Is.False);
            _settingsManagerMock.Verify(
                m => m.SetAiToolsModeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task SetAiToolsAsync_EmptyJson_ReturnsFalse()
        {
            var result = await _controller.SetAiToolsAsync("");

            Assert.That(result, Is.False);
            _settingsManagerMock.Verify(
                m => m.SetAiToolsModeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task SetAiToolsAsync_InvalidJson_ReturnsFalse()
        {
            var result = await _controller.SetAiToolsAsync("{not valid}");

            Assert.That(result, Is.False);
            _settingsManagerMock.Verify(
                m => m.SetAiToolsModeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task SetAiToolsAsync_MissingMode_ReturnsFalse()
        {
            var result = await _controller.SetAiToolsAsync("{}");

            Assert.That(result, Is.False);
            _settingsManagerMock.Verify(
                m => m.SetAiToolsModeAsync(It.IsAny<string>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        // =========================================================================
        // SetSubAgentsAsync
        // =========================================================================

        [Test]
        public async Task SetSubAgentsAsync_True_ReturnsTrueAndDelegatesEnabled()
        {
            var json = "{\"enabled\":true}";
            var result = await _controller.SetSubAgentsAsync(json);

            Assert.That(result, Is.True);
            _settingsManagerMock.Verify(
                m => m.SetSubAgentsEnabledAsync(true, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task SetSubAgentsAsync_False_ReturnsTrueAndDelegatesEnabled()
        {
            var json = "{\"enabled\":false}";
            var result = await _controller.SetSubAgentsAsync(json);

            Assert.That(result, Is.True);
            _settingsManagerMock.Verify(
                m => m.SetSubAgentsEnabledAsync(false, It.IsAny<CancellationToken>()),
                Times.Once);
        }

        [Test]
        public async Task SetSubAgentsAsync_WhenManagerThrows_ReturnsFalse()
        {
            _settingsManagerMock
                .Setup(m => m.SetSubAgentsEnabledAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
                .ThrowsAsync(new InvalidOperationException("disk failure"));

            var json = "{\"enabled\":true}";
            var result = await _controller.SetSubAgentsAsync(json);

            Assert.That(result, Is.False);
        }

        [Test]
        public async Task SetSubAgentsAsync_NullJson_ReturnsFalse()
        {
            var result = await _controller.SetSubAgentsAsync(null);

            Assert.That(result, Is.False);
            _settingsManagerMock.Verify(
                m => m.SetSubAgentsEnabledAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task SetSubAgentsAsync_EmptyJson_ReturnsFalse()
        {
            var result = await _controller.SetSubAgentsAsync("");

            Assert.That(result, Is.False);
            _settingsManagerMock.Verify(
                m => m.SetSubAgentsEnabledAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        [Test]
        public async Task SetSubAgentsAsync_InvalidJson_ReturnsFalse()
        {
            var result = await _controller.SetSubAgentsAsync("{not valid}");

            Assert.That(result, Is.False);
            _settingsManagerMock.Verify(
                m => m.SetSubAgentsEnabledAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()),
                Times.Never);
        }

        // =========================================================================
        // TestCertificateAsync
        // =========================================================================

        [Test]
        public async Task TestCertificateAsync_ValidPath_ReturnsSuccessWithThumbprint()
        {
            var info = new CertificateInfo(
                "AABBCCDD",
                new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                "CN=test",
                "CN=issuer");

            _certificatePathValidatorMock
                .Setup(v => v.ValidateOrThrow("C:\\certs\\server.cer"))
                .Returns(info);

            var result = await _controller.TestCertificateAsync("{\"path\":\"C:\\\\certs\\\\server.cer\"}");

            Assert.That(result, Does.Contain("\"success\":true"));
            Assert.That(result, Does.Contain("\"thumbprint\":\"AABBCCDD\""));
        }

        [Test]
        public async Task TestCertificateAsync_NullPayload_ReturnsFalse()
        {
            var result = await _controller.TestCertificateAsync(null);

            Assert.That(result, Does.Contain("\"success\":false"));
        }

        [Test]
        public async Task TestCertificateAsync_MissingPath_ReturnsFalse()
        {
            var result = await _controller.TestCertificateAsync("{}");

            Assert.That(result, Does.Contain("\"success\":false"));
            _certificatePathValidatorMock.Verify(v => v.ValidateOrThrow(It.IsAny<string>()), Times.Never);
        }

        [Test]
        public async Task TestCertificateAsync_ValidatorThrows_ReturnsFalseWithMessage()
        {
            _certificatePathValidatorMock
                .Setup(v => v.ValidateOrThrow(It.IsAny<string>()))
                .Throws(new CertificatePathException("certificate expired: 2021-01-01T00:00:00.0000000Z"));

            var result = await _controller.TestCertificateAsync("{\"path\":\"C:\\\\certs\\\\expired.cer\"}");

            Assert.That(result, Does.Contain("\"success\":false"));
            Assert.That(result, Does.Contain("certificate expired"));
        }

        [Test]
        public async Task TestCertificateAsync_MissingPath_ReturnsErrorMessageShape()
        {
            var result = await _controller.TestCertificateAsync("{}");

            Assert.That(result, Does.Contain("\"success\":false"));
            Assert.That(result, Does.Contain("\"message\":\"Certificate path is required\""));
            _certificatePathValidatorMock.Verify(v => v.ValidateOrThrow(It.IsAny<string>()), Times.Never);
        }

        // =========================================================================
        // TestConnectionAsync
        // =========================================================================

        private void SetupTestConnectionOk()
        {
            _settingsManagerMock.Setup(m => m.RequestTimeoutSeconds).Returns(30);
            _testConnectionServiceMock
                .Setup(m => m.TestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
                .ReturnsAsync(TestConnectionResult.Ok());
        }

        [Test]
        public async Task TestConnectionAsync_WithoutCertificatePath_DelegatesWithNullPath()
        {
            SetupTestConnectionOk();

            var result = await _controller.TestConnectionAsync(
                "{\"provider\":\"openai\",\"url\":\"https://api.openai.com\",\"apiKey\":\"sk\"}");

            Assert.That(result, Does.Contain("\"success\":true"));
            _testConnectionServiceMock.Verify(
                m => m.TestAsync("openai", "https://api.openai.com", "sk", It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()),
                Times.Once);
        }

        [Test]
        public async Task TestConnectionAsync_WithCertificatePath_PassesPathThrough()
        {
            const string certPath = "C:\\certs\\server.cer";
            _settingsManagerMock.Setup(m => m.RequestTimeoutSeconds).Returns(30);
            _testConnectionServiceMock
                .Setup(m => m.TestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
                .ReturnsAsync(TestConnectionResult.Ok());

            var result = await _controller.TestConnectionAsync(
                "{\"provider\":\"openai\",\"url\":\"https://localhost:8443\",\"certificatePath\":\"C:\\\\certs\\\\server.cer\"}");

            Assert.That(result, Does.Contain("\"success\":true"));
            _testConnectionServiceMock.Verify(
                m => m.TestAsync("openai", "https://localhost:8443", "", certPath, It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()),
                Times.Once);
        }

        [Test]
        public async Task TestConnectionAsync_ServiceFailsWithCertError_Propagates()
        {
            const string certPath = "C:\\certs\\missing.cer";
            _settingsManagerMock.Setup(m => m.RequestTimeoutSeconds).Returns(30);
            _testConnectionServiceMock
                .Setup(m => m.TestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
                .ReturnsAsync(TestConnectionResult.Fail("file not found: " + certPath));

            var result = await _controller.TestConnectionAsync(
                "{\"provider\":\"openai\",\"url\":\"https://localhost:8443\",\"certificatePath\":\"C:\\\\certs\\\\missing.cer\"}");

            Assert.That(result, Does.Contain("\"success\":false"));
            Assert.That(result, Does.Contain("file not found"));
            Assert.That(result, Does.Contain(certPath.Replace("\\", "\\\\")));
        }

        [Test]
        public async Task TestConnectionAsync_ServiceReturnsFailure_PropagatesError()
        {
            _settingsManagerMock.Setup(m => m.RequestTimeoutSeconds).Returns(30);
            _testConnectionServiceMock
                .Setup(m => m.TestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
                .ReturnsAsync(TestConnectionResult.Fail("TLS handshake failed: boom"));

            var result = await _controller.TestConnectionAsync(
                "{\"provider\":\"openai\",\"url\":\"https://api.openai.com\"}");

            Assert.That(result, Does.Contain("\"success\":false"));
            Assert.That(result, Does.Contain("TLS handshake failed"));
        }

        [Test]
        public async Task TestConnectionAsync_MissingProviderOrUrl_ReturnsError()
        {
            _settingsManagerMock.Setup(m => m.RequestTimeoutSeconds).Returns(30);

            var result = await _controller.TestConnectionAsync("{\"provider\":\"\",\"url\":\"\"}");

            Assert.That(result, Does.Contain("\"success\":false"));
            Assert.That(result, Does.Contain("Provider and URL are required"));
            _testConnectionServiceMock.Verify(
                m => m.TestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()),
                Times.Never);
        }

        [Test]
        public async Task TestConnectionAsync_NullPayload_ReturnsError()
        {
            var result = await _controller.TestConnectionAsync(null);

            Assert.That(result, Does.Contain("\"success\":false"));
            _testConnectionServiceMock.Verify(
                m => m.TestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()),
                Times.Never);
        }

        // =========================================================================
        // TestConnectionAsync — URL echo (so the UI can show where the request went)
        // =========================================================================

        [Test]
        public async Task TestConnectionAsync_Success_IncludesTestedUrl()
        {
            SetupTestConnectionOk();

            var result = await _controller.TestConnectionAsync(
                "{\"provider\":\"openai\",\"url\":\"https://api.openai.com\",\"apiKey\":\"sk\"}");

            Assert.That(result, Does.Contain("\"success\":true"));
            Assert.That(result, Does.Contain("\"url\":\"https://api.openai.com\""));
        }

        [Test]
        public async Task TestConnectionAsync_Failure_IncludesTestedUrl()
        {
            _settingsManagerMock.Setup(m => m.RequestTimeoutSeconds).Returns(30);
            _testConnectionServiceMock
                .Setup(m => m.TestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()))
                .ReturnsAsync(TestConnectionResult.Fail("404 Not Found"));

            var result = await _controller.TestConnectionAsync(
                "{\"provider\":\"openai\",\"url\":\"https://api.x.ai/v1\"}");

            Assert.That(result, Does.Contain("\"success\":false"));
            Assert.That(result, Does.Contain("404 Not Found"));
            Assert.That(result, Does.Contain("\"url\":\"https://api.x.ai/v1\""));
        }

        [Test]
        public async Task TestConnectionAsync_MissingProviderOrUrl_IncludesUrlInError()
        {
            _settingsManagerMock.Setup(m => m.RequestTimeoutSeconds).Returns(30);

            var result = await _controller.TestConnectionAsync("{\"provider\":\"\",\"url\":\"https://api.x.ai/v1\"}");

            Assert.That(result, Does.Contain("\"success\":false"));
            Assert.That(result, Does.Contain("Provider and URL are required"));
            Assert.That(result, Does.Contain("\"url\":\"https://api.x.ai/v1\""));
            _testConnectionServiceMock.Verify(
                m => m.TestAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>(), It.IsAny<IReadOnlyDictionary<string, string>>()),
                Times.Never);
        }
    }
}