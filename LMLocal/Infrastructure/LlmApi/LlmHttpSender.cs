using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LMLocal.Application.Abstractions.Ports;
using LMLocal.Core.Common;
using LMLocal.Core.Exceptions;
using LMLocal.Core.Models;
using LMLocal.Infrastructure.HttpWrapper;
using LMLocal.Infrastructure.Security;

namespace LMLocal.Infrastructure.LlmApi
{
    /// <summary>Sends one HTTP request to a provider: built-in headers, bearer token, profile headers and error parsing live here for every call.</summary>
    internal sealed class LlmHttpSender
    {
        /// <summary>Signature of a client send function, so a temporary client can take part in one request.</summary>
        internal delegate Task<HttpResponseMessage> SendFunc(HttpRequestMessage request, HttpCompletionOption completionOption, CancellationToken cancellationToken);

        private readonly IHttpClientWrapper _httpClientWrapper;
        private readonly ISettingsManager _settingsManager;

        /// <summary>Creates a sender that uses the given wrapper for every request without an explicit client.</summary>
        public LlmHttpSender(IHttpClientWrapper httpClientWrapper, ISettingsManager settingsManager)
        {
            _httpClientWrapper = httpClientWrapper ?? throw new ArgumentNullException(nameof(httpClientWrapper));
            _settingsManager = settingsManager ?? throw new ArgumentNullException(nameof(settingsManager));
        }

        /// <summary>The send function of the shared client, used when no temporary client takes part in the request.</summary>
        public SendFunc SharedClientSend => _httpClientWrapper.SendAsync;

        /// <summary>Adds the user agent, the bearer token and the profile headers to a request; a key that cannot be decrypted on this computer fails the request here.</summary>
        private void ApplyHeaders(HttpRequestMessage request, string apiKey, IReadOnlyList<KeyValuePair<string, string>> headers)
        {
            if (!string.IsNullOrEmpty(_settingsManager.UserAgent))
                request.Headers.UserAgent.ParseAdd(_settingsManager.UserAgent);

            ApplyAuthorization(request, apiKey);

            if (headers == null)
                return;

            foreach (var header in headers)
                request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        /// <summary>
        /// Sends a request over the shared client and returns a successful response only; any other status becomes an ApiException with the parsed error and the Retry-After hint.
        /// </summary>
        public Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, HttpCompletionOption completionOption, string apiKey, IReadOnlyList<KeyValuePair<string, string>> headers, string operation, CancellationToken cancellationToken)
        {
            return SendAsync(_httpClientWrapper.SendAsync, request, completionOption, apiKey, headers, operation, cancellationToken);
        }

        /// <summary>
        /// Sends a request over an explicit client and returns a successful response only; the response is disposed when the status is an error.
        /// </summary>
        public async Task<HttpResponseMessage> SendAsync(SendFunc sendAsync, HttpRequestMessage request, HttpCompletionOption completionOption, string apiKey, IReadOnlyList<KeyValuePair<string, string>> headers, string operation, CancellationToken cancellationToken)
        {
            if (sendAsync == null) throw new ArgumentNullException(nameof(sendAsync));
            if (request == null) throw new ArgumentNullException(nameof(request));

            ApplyHeaders(request, apiKey, headers);

            var response = await sendAsync(request, completionOption, cancellationToken).ConfigureAwait(false);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!response.IsSuccessStatusCode)
                    throw await BuildApiExceptionAsync(response, operation, cancellationToken).ConfigureAwait(false);

                return response;
            }
            catch
            {
                response?.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Sends a request over the shared client and reads the whole body as text; a failed status becomes an ApiException.
        /// </summary>
        public Task<string> SendAndReadAsync(HttpRequestMessage request, HttpCompletionOption completionOption, string apiKey, IReadOnlyList<KeyValuePair<string, string>> headers, string operation, CancellationToken cancellationToken)
        {
            return SendAndReadAsync(_httpClientWrapper.SendAsync, request, completionOption, apiKey, headers, operation, cancellationToken);
        }

        /// <summary>
        /// Sends a request over an explicit client and reads the whole body as text; a failed status becomes an ApiException, and cancelling the token while the body is read aborts the response and throws OperationCanceledException.
        /// </summary>
        public async Task<string> SendAndReadAsync(SendFunc sendAsync, HttpRequestMessage request, HttpCompletionOption completionOption, string apiKey, IReadOnlyList<KeyValuePair<string, string>> headers, string operation, CancellationToken cancellationToken)
        {
            using (var response = await SendAsync(sendAsync, request, completionOption, apiKey, headers, operation, cancellationToken).ConfigureAwait(false))
            {
                return await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>Reads the whole body as text; ReadAsStringAsync takes no token here, so cancelling disposes the response to abort the read.</summary>
        private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
        {
            using (cancellationToken.Register(response.Dispose))
            {
                string body;

                try
                {
                    body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                }
                catch (Exception) when (cancellationToken.IsCancellationRequested)
                {
                    throw new OperationCanceledException(cancellationToken);
                }

                cancellationToken.ThrowIfCancellationRequested();
                return body;
            }
        }

        /// <summary>Turns a non-success response into an ApiException with the parsed error body and the Retry-After header applied.</summary>
        private static async Task<ApiException> BuildApiExceptionAsync(HttpResponseMessage response, string operation, CancellationToken cancellationToken)
        {
            var rawError = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
            var errorInfo = ApiErrorParser.ParseErrorBody(rawError);
            errorInfo.Code = (int)response.StatusCode;
            ApiErrorParser.ApplyRetryAfterHeader(errorInfo, response.Headers);
            InternalLogger.Warn($"{operation}: API error: {errorInfo}");
            return new ApiException(errorInfo, (int)response.StatusCode);
        }

        /// <summary>
        /// Adds the bearer token of a provider request; a key that cannot be decrypted on this computer fails the request instead of being sent.
        /// </summary>
        private static void ApplyAuthorization(HttpRequestMessage request, string apiKey)
        {
            if (string.IsNullOrEmpty(apiKey))
                return;

            if (ApiKeyProtection.IsProtected(apiKey))
                throw new ApiException(new ApiErrorInfo { Message = ApiKeyProtection.UnreadableKeyMessage });

            request.Headers.Add("Authorization", $"Bearer {apiKey}");
        }
    }
}
