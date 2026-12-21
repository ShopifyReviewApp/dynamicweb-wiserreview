using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;

namespace WiserReview.DynamicWeb
{
    /// <summary>HTTP calls to WiserReview: product sync, the order webhook, and reading reviews for the Google review feeds.</summary>
    internal static class WiserReviewClient
    {
        private static readonly HttpClient Http;

        static WiserReviewClient()
        {
            // .NET Framework 4.7.x may default to TLS 1.0 on older servers
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        }

        /// <summary>POST {ProductEndpoint}?wsid=... with header x-wiserrw-api-key. Body: {"products":[...]} (max 100).</summary>
        public static async Task<bool> SendProductsAsync(WiserReviewSettings settings, string json)
        {
            var url = settings.ProductEndpoint + (settings.ProductEndpoint.Contains("?") ? "&" : "?") + "wsid=" + Uri.EscapeDataString(settings.Wsid);
            return await PostAsync(url, json, settings.ApiKey, settings.DryRun, "products").ConfigureAwait(false);
        }

        /// <summary>POST to the webhook URL WiserReview generated (it already carries wsid + fuid in its query string).</summary>
        public static async Task<bool> SendOrderAsync(WiserReviewSettings settings, string json)
        {
            return await PostAsync(settings.OrderWebhookUrl, json, null, settings.DryRun, "order").ConfigureAwait(false);
        }

        /// <summary>GET with an optional Bearer token. Returns the body, or null on failure (logged without the URL: it may hold the API key).</summary>
        public static async Task<string> GetAsync(string url, string bearer, string what)
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Get, url))
                    {
                        if (!string.IsNullOrEmpty(bearer)) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
                        using (var res = await Http.SendAsync(req).ConfigureAwait(false))
                        {
                            var body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                            if (res.IsSuccessStatusCode) return body;
                            WiserReviewLog.Error(what + " -> HTTP " + (int)res.StatusCode + " " + Trim(body));
                            if ((int)res.StatusCode >= 400 && (int)res.StatusCode < 500) return null;
                        }
                    }
                }
                catch (Exception ex)
                {
                    WiserReviewLog.Error(what + " attempt " + attempt + " failed", ex);
                }
                await Task.Delay(1000 * attempt).ConfigureAwait(false);
            }
            return null;
        }

        private static async Task<bool> PostAsync(string url, string json, string apiKey, bool dryRun, string what)
        {
            if (dryRun)
            {
                WiserReviewLog.Info("DRY RUN " + what + " payload: " + json);
                return true;
            }
            if (string.IsNullOrWhiteSpace(url))
            {
                WiserReviewLog.Error("No URL configured for " + what);
                return false;
            }

            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    using (var req = new HttpRequestMessage(HttpMethod.Post, url))
                    {
                        req.Content = new StringContent(json, Encoding.UTF8, "application/json");
                        if (!string.IsNullOrEmpty(apiKey)) req.Headers.Add("x-wiserrw-api-key", apiKey);
                        using (var res = await Http.SendAsync(req).ConfigureAwait(false))
                        {
                            var body = await res.Content.ReadAsStringAsync().ConfigureAwait(false);
                            // the order webhook answers HTTP 200 even on failure, with {"status":"fail"} in the body
                            var ok = res.IsSuccessStatusCode && body.IndexOf("\"fail\"", StringComparison.OrdinalIgnoreCase) < 0;
                            WiserReviewLog.Info(what + " -> HTTP " + (int)res.StatusCode + " " + Trim(body));
                            if (ok) return true;
                            // 4xx = bad credentials / payload, retrying will not help
                            if ((int)res.StatusCode >= 400 && (int)res.StatusCode < 500) return false;
                        }
                    }
                }
                catch (Exception ex)
                {
                    WiserReviewLog.Error(what + " attempt " + attempt + " failed", ex);
                }
                await Task.Delay(1000 * attempt).ConfigureAwait(false);
            }
            return false;
        }

        private static string Trim(string s) { return s == null ? "" : (s.Length > 300 ? s.Substring(0, 300) + "..." : s); }
    }
}
