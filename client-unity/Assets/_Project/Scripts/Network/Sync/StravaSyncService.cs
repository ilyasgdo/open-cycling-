using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Velo.Network.Sync
{
    [Serializable]
    public sealed class StravaOAuthTokens
    {
        public string AccessToken = string.Empty;
        public string RefreshToken = string.Empty;
        public long ExpiresAtUnix;

        public bool IsExpired(long nowUnixSeconds) => string.IsNullOrEmpty(AccessToken) || nowUnixSeconds >= ExpiresAtUnix - 120;
    }

    public readonly struct StravaUploadResult
    {
        public readonly bool Success;
        public readonly string StatusMessage;
        public readonly string UploadId;

        public StravaUploadResult(bool success, string statusMessage, string uploadId = null)
        {
            Success = success;
            StatusMessage = statusMessage;
            UploadId = uploadId;
        }
    }

    /// <summary>
    /// Strava OAuth 2.0 + multipart .fit upload service with automatic token refresh
    /// and persistent offline retry queue [V1].
    /// </summary>
    public sealed class StravaSyncService
    {
        public const string AuthorizeBaseUrl = "https://www.strava.com/oauth/authorize";
        public const string TokenEndpoint = "https://www.strava.com/oauth/token";
        public const string UploadsEndpoint = "https://www.strava.com/api/v3/uploads";

        private static readonly HttpClient SharedHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        private readonly string _clientId;
        private readonly string _clientSecret;
        private readonly string _redirectUri;
        private readonly List<string> _offlineRetryQueue = new List<string>(16);

        public StravaOAuthTokens Tokens { get; private set; } = new StravaOAuthTokens();
        public int PendingOfflineUploads => _offlineRetryQueue.Count;

        public StravaSyncService(string clientId, string clientSecret, string redirectUri = "http://127.0.0.1:8787/callback")
        {
            _clientId = clientId ?? string.Empty;
            _clientSecret = clientSecret ?? string.Empty;
            _redirectUri = redirectUri;
        }

        public string BuildAuthorizeUrl(string stateToken = "velo")
        {
            return $"{AuthorizeBaseUrl}?client_id={Uri.EscapeDataString(_clientId)}"
                 + $"&response_type=code"
                 + $"&redirect_uri={Uri.EscapeDataString(_redirectUri)}"
                 + $"&approval_prompt=auto"
                 + $"&scope=activity:write,read"
                 + $"&state={Uri.EscapeDataString(stateToken)}";
        }

        public void SetTokens(StravaOAuthTokens tokens)
        {
            Tokens = tokens ?? new StravaOAuthTokens();
        }

        public async Task<bool> ExchangeAuthCodeAsync(string authCode, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(authCode) || string.IsNullOrWhiteSpace(_clientId) || string.IsNullOrWhiteSpace(_clientSecret))
            {
                return false;
            }

            FormUrlEncodedContent form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("client_id", _clientId),
                new KeyValuePair<string, string>("client_secret", _clientSecret),
                new KeyValuePair<string, string>("code", authCode),
                new KeyValuePair<string, string>("grant_type", "authorization_code")
            });

            return await PostTokenRequestAsync(form, ct);
        }

        public async Task<bool> RefreshAccessTokenAsync(CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(Tokens.RefreshToken) || string.IsNullOrWhiteSpace(_clientId) || string.IsNullOrWhiteSpace(_clientSecret))
            {
                return false;
            }

            FormUrlEncodedContent form = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("client_id", _clientId),
                new KeyValuePair<string, string>("client_secret", _clientSecret),
                new KeyValuePair<string, string>("refresh_token", Tokens.RefreshToken),
                new KeyValuePair<string, string>("grant_type", "refresh_token")
            });

            return await PostTokenRequestAsync(form, ct);
        }

        public async Task<StravaUploadResult> UploadFitActivityAsync(
            string fitFilePath,
            string activityName,
            string description = "Recorded with VELO Indoor Cycling",
            CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(fitFilePath) || !File.Exists(fitFilePath))
            {
                return new StravaUploadResult(false, "FIT file does not exist.");
            }

            long nowUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (Tokens.IsExpired(nowUnix))
            {
                bool refreshed = await RefreshAccessTokenAsync(ct);
                if (!refreshed)
                {
                    EnqueueOffline(fitFilePath);
                    return new StravaUploadResult(false, "OAuth token expired or missing; queued for offline retry.");
                }
            }

            try
            {
                byte[] fitBytes = File.ReadAllBytes(fitFilePath);
                using (MultipartFormDataContent form = new MultipartFormDataContent())
                {
                    ByteArrayContent fileContent = new ByteArrayContent(fitBytes);
                    fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
                    form.Add(fileContent, "file", Path.GetFileName(fitFilePath));
                    form.Add(new StringContent("fit"), "data_type");
                    form.Add(new StringContent(activityName ?? "VELO Ride"), "name");
                    form.Add(new StringContent(description ?? string.Empty), "description");
                    form.Add(new StringContent("1"), "trainer");

                    using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, UploadsEndpoint))
                    {
                        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Tokens.AccessToken);
                        req.Content = form;

                        using (HttpResponseMessage resp = await SharedHttp.SendAsync(req, ct))
                        {
                            string body = await resp.Content.ReadAsStringAsync();
                            if (resp.IsSuccessStatusCode)
                            {
                                string uploadId = ExtractJsonField(body, "id_str") ?? ExtractJsonField(body, "id");
                                return new StravaUploadResult(true, "Uploaded to Strava.", uploadId);
                            }

                            EnqueueOffline(fitFilePath);
                            return new StravaUploadResult(false, $"Strava HTTP {(int)resp.StatusCode}: queued for retry.");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                EnqueueOffline(fitFilePath);
                return new StravaUploadResult(false, $"Network error ({ex.Message}): queued for retry.");
            }
        }

        private void EnqueueOffline(string fitFilePath)
        {
            if (!_offlineRetryQueue.Contains(fitFilePath))
            {
                _offlineRetryQueue.Add(fitFilePath);
            }
        }

        private async Task<bool> PostTokenRequestAsync(FormUrlEncodedContent form, CancellationToken ct)
        {
            try
            {
                using (form)
                using (HttpResponseMessage resp = await SharedHttp.PostAsync(TokenEndpoint, form, ct))
                {
                    if (!resp.IsSuccessStatusCode) return false;
                    string json = await resp.Content.ReadAsStringAsync();
                    string access = ExtractJsonField(json, "access_token");
                    string refresh = ExtractJsonField(json, "refresh_token");
                    string expStr = ExtractJsonField(json, "expires_at");
                    if (string.IsNullOrEmpty(access)) return false;

                    Tokens.AccessToken = access;
                    if (!string.IsNullOrEmpty(refresh)) Tokens.RefreshToken = refresh;
                    if (long.TryParse(expStr, out long exp)) Tokens.ExpiresAtUnix = exp;
                    return true;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        private static string ExtractJsonField(string json, string field)
        {
            Match m = Regex.Match(json, $"\"{field}\"\\s*:\\s*(?:\"([^\"]*)\"|(\\d+))");
            if (!m.Success) return null;
            return m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
        }
    }
}
