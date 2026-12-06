using System;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.ModelsList;
using LMLocal.Core.Common;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.Security;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Infrastructure.WebView.Models;
using LMLocal.Models;

namespace LMLocal.Infrastructure.WebView.Controllers
{
    /// <summary>
    /// Bridge class for communication between WebView2 and backend settings logic.
    /// </summary>
    public interface ISettingsController
    {
        Task<string> GetSettingsAsync();
        Task<bool> UpdateSettingsAsync(string newSettingsJson);
        Task<string> TestConnectionAsync(string payload);
        Task<string> TestCertificateAsync(string payload);
        Task<bool> SetAiToolsAsync(string json);
        Task<bool> SetSubAgentsAsync(string json);

        /// <summary>Switches the API key storage mode and returns the result with the state of every file as JSON.</summary>
        Task<string> SetApiKeyProtectionAsync(string json);

        /// <summary>Returns the current API key storage mode and the files that do not match it as JSON.</summary>
        Task<string> GetApiKeyProtectionStatusAsync();
    }

    [System.Runtime.InteropServices.ComVisible(true)]
    public class SettingsController : ISettingsController
    {
        private readonly ISettingsManager _settingsManager;
        private readonly ITestConnectionService _testConnectionService;
        private readonly ICertificatePathValidator _certificatePathValidator;
        private readonly IApiKeyProtectionService _apiKeyProtectionService;

        internal SettingsController(
            ISettingsManager settingsManager,
            ITestConnectionService testConnectionService,
            ICertificatePathValidator certificatePathValidator,
            IApiKeyProtectionService apiKeyProtectionService)
        {
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
            _testConnectionService = testConnectionService ?? throw new ArgumentNullException(nameof(testConnectionService));
            _certificatePathValidator = certificatePathValidator ?? throw new ArgumentNullException(nameof(certificatePathValidator));
            _apiKeyProtectionService = apiKeyProtectionService ?? throw new ArgumentNullException(nameof(apiKeyProtectionService));
        }

        public Task<string> GetSettingsAsync()
        {
            try
            {
                return Task.FromResult(_settingsManager.Current.ToJson());
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetSettingsAsync failed", ex);
                return Task.FromResult<string>(null);
            }
        }

        public async Task<bool> UpdateSettingsAsync(string newSettingsJson)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(newSettingsJson))
                {
                    return false;
                }

                var newSettings = newSettingsJson.FromJson<AppSettings>();

                await _settingsManager.SaveAsync(newSettings).ConfigureAwait(false);

                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("UpdateSettingsAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Updates only the AI Tools settings (EnableAiTools / EnableAiWriteTools). Expects JSON: { "mode": "none" | "readonly" | "readwrite" }
        /// </summary>
        public async Task<bool> SetAiToolsAsync(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json))
                    return false;

                var request = json.FromJson<SetAiToolsRequest>();
                if (request == null || string.IsNullOrWhiteSpace(request.Mode))
                    return false;

                await _settingsManager.SetAiToolsModeAsync(request.Mode).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("SetAiToolsAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Updates only the Sub Agents setting (EnableSubAgents). Expects JSON: { "enabled": true | false }
        /// </summary>
        public async Task<bool> SetSubAgentsAsync(string json)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(json))
                    return false;

                var request = json.FromJson<SetSubAgentsRequest>();
                if (request == null)
                    return false;

                await _settingsManager.SetSubAgentsEnabledAsync(request.Enabled).ConfigureAwait(false);
                return true;
            }
            catch (Exception ex)
            {
                InternalLogger.Error("SetSubAgentsAsync failed", ex);
                return false;
            }
        }

        /// <summary>
        /// Switches the API key storage mode; the response carries the outcome and the state of every file.
        /// </summary>
        public async Task<string> SetApiKeyProtectionAsync(string json)
        {
            try
            {
                var request = string.IsNullOrWhiteSpace(json) ? null : json.FromJson<SetApiKeyProtectionRequest>();
                if (request == null)
                    return new ApiKeyProtectionResult { Success = false, Error = "Invalid parameters" }.ToJson();

                ApiKeyProtectionResult result = await _apiKeyProtectionService.SetModeAsync(request.Protect).ConfigureAwait(false);
                return result.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("SetApiKeyProtectionAsync failed", ex);
                return new ApiKeyProtectionResult { Success = false, Error = ex.Message }.ToJson();
            }
        }

        /// <summary>
        /// Returns the API key storage mode and the files that do not match it.
        /// </summary>
        public async Task<string> GetApiKeyProtectionStatusAsync()
        {
            try
            {
                ApiKeyProtectionStatus status = await _apiKeyProtectionService.GetStatusAsync().ConfigureAwait(false);
                return status.ToJson();
            }
            catch (Exception ex)
            {
                InternalLogger.Error("GetApiKeyProtectionStatusAsync failed", ex);
                return new ApiKeyProtectionStatus { Error = ex.Message }.ToJson();
            }
        }

        public async Task<string> TestConnectionAsync(string payload)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(payload))
                    return ErrorResponse("Invalid parameters");

                var request = payload.FromJson<TestConnectionRequest>();
                if (request == null || string.IsNullOrWhiteSpace(request.Provider) || string.IsNullOrWhiteSpace(request.Url))
                    return ErrorResponse("Provider and URL are required", request?.Url);

                var requestTimeout = _settingsManager.RequestTimeoutSeconds;
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(requestTimeout)))
                {
                    TestConnectionResult result = await _testConnectionService.TestAsync(
                        request.Provider,
                        request.Url,
                        request.ApiKey ?? string.Empty,
                        request.CertificatePath,
                        cts.Token,
                        request.Headers
                    ).ConfigureAwait(false);

                    return new TestConnectionResponse
                    {
                        Success = result.Success,
                        Error = result.Error == null ? null : new ErrorInfo { Message = result.Error },
                        Url = request.Url
                    }.ToJson();
                }
            }
            catch (Exception ex)
            {
                InternalLogger.Error("TestConnectionAsync failed", ex);
                return ErrorResponse(ex.Message);
            }
        }

        /// <summary>
        /// Validates that the configured certificate file can be loaded and reports its thumbprint.
        /// </summary>
        public Task<string> TestCertificateAsync(string payload)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(payload))
                    return Task.FromResult(ErrorResponse("Certificate path is required"));

                var request = payload.FromJson<TestCertificateRequest>();
                if (request == null || string.IsNullOrWhiteSpace(request.Path))
                    return Task.FromResult(ErrorResponse("Certificate path is required"));

                CertificateInfo info = _certificatePathValidator.ValidateOrThrow(request.Path);

                return Task.FromResult(new TestCertificateResponse
                {
                    Success = true,
                    Thumbprint = info.Thumbprint
                }.ToJson());
            }
            catch (Exception ex)
            {
                InternalLogger.Error("TestCertificateAsync failed", ex);
                return Task.FromResult(ErrorResponse(ex.Message));
            }
        }

        /// <summary>
        /// Builds a failure response matching the frontend contract: error is an object with a "message" property (the toast in settings.dialog.js reads result.error.message).
        /// </summary>
        private static string ErrorResponse(string message, string url = null)
        {
            return new TestConnectionResponse
            {
                Success = false,
                Error = new ErrorInfo { Message = message },
                Url = url
            }.ToJson();
        }
    }
}
