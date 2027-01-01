using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace DocTranslatorAddIn
{
    public static class NativeHttpProxy
    {
        private const int MaxResponseBytes = 8 * 1024 * 1024; // 8 MiB hard cap prevents OOM crashes
        private static readonly HttpClient _client;

        static NativeHttpProxy()
        {
            try
            {
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12 | (SecurityProtocolType)12288;
                ServicePointManager.DefaultConnectionLimit = Math.Max(ServicePointManager.DefaultConnectionLimit, 32);
            }
            catch { }

            var handler = new HttpClientHandler
            {
                UseProxy = true,
                DefaultProxyCredentials = CredentialCache.DefaultCredentials,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            _client = new HttpClient(handler)
            {
                // Per-request timeouts are enforced via linked CancellationTokenSource
                Timeout = Timeout.InfiniteTimeSpan
            };
        }

        public static Task<Dictionary<string, object>> SendAsync(Dictionary<string, object> req)
        {
            return SendAsync(req, CancellationToken.None, 60000);
        }

        public static Task<Dictionary<string, object>> SendAsync(Dictionary<string, object> req, CancellationToken ct)
        {
            return SendAsync(req, ct, 60000);
        }

        private static int ParseRetryAfterMs(HttpResponseMessage resp)
        {
            try
            {
                var ra = resp.Headers.RetryAfter;
                if (ra == null) return 0;
                if (ra.Delta.HasValue)
                {
                    int ms = (int)ra.Delta.Value.TotalMilliseconds;
                    return Math.Max(0, Math.Min(ms, 60000));
                }
                if (ra.Date.HasValue)
                {
                    int ms = (int)(ra.Date.Value - DateTimeOffset.UtcNow).TotalMilliseconds;
                    return Math.Max(0, Math.Min(ms, 60000));
                }
            }
            catch { }
            return 0;
        }

        public static Task<Dictionary<string, object>> SendAsync(Dictionary<string, object> req, CancellationToken ct, int timeoutMs)
        {
            return SendAsync(req, ct, timeoutMs, null);
        }

        internal static async Task<Dictionary<string, object>> SendAsync(Dictionary<string, object> req, CancellationToken ct,
            int timeoutMs, Func<Action, Task> dispatch)
        {
            string methodStr = req.ContainsKey("method") && req["method"] != null
                ? Convert.ToString(req["method"]).ToUpperInvariant()
                : "POST";
            string url = req.ContainsKey("url") && req["url"] != null
                ? Convert.ToString(req["url"])
                : "";
            if (string.IsNullOrWhiteSpace(url))
                throw new InvalidOperationException("Request URL is empty.");

            try
            {
                var uri = new Uri(url);
                var sp = ServicePointManager.FindServicePoint(uri);
                if (sp.ConnectionLeaseTimeout < 0) sp.ConnectionLeaseTimeout = 60000;
            }
            catch { }

            string body = req.ContainsKey("body") && req["body"] != null
                ? Convert.ToString(req["body"])
                : null;
            var headers = req.ContainsKey("headers")
                ? req["headers"] as Dictionary<string, object>
                : null;

            string contentType = "application/json";
            using (var timeoutCts = new CancellationTokenSource(Math.Max(5000, timeoutMs)))
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token))
            using (var msg = new HttpRequestMessage(new HttpMethod(methodStr), url))
            {
                var deferredContentHeaders = new List<KeyValuePair<string, string>>();
                if (headers != null)
                {
                    foreach (var kv in headers)
                    {
                        if (kv.Value == null) continue;
                        string key = kv.Key;
                        string val = Convert.ToString(kv.Value);
                        if (string.Equals(key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                        {
                            contentType = val;
                        }
                        else if (string.Equals(key, "Host", StringComparison.OrdinalIgnoreCase))
                        {
                            msg.Headers.Host = val;
                        }
                        else if (!msg.Headers.TryAddWithoutValidation(key, val))
                        {
                            deferredContentHeaders.Add(new KeyValuePair<string, string>(key, val));
                        }
                    }
                }

                if (body != null && methodStr != "GET" && methodStr != "HEAD")
                {
                    string mediaType = contentType.Split(';')[0].Trim();
                    if (string.IsNullOrEmpty(mediaType)) mediaType = "application/json";
                    msg.Content = new StringContent(body, Encoding.UTF8, mediaType);
                    if (contentType.IndexOf("charset", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        msg.Content.Headers.Remove("Content-Type");
                        msg.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                    }
                    foreach (var ch in deferredContentHeaders)
                    {
                        msg.Content.Headers.TryAddWithoutValidation(ch.Key, ch.Value);
                    }
                }

                // Resolve the proxy and prepare headers/content on the worker.
                // The batch dispatcher checks Office and starts the request in
                // one host callback, without waiting there for the response.
                Task<HttpResponseMessage> pending = null;
                Action send = () => pending = _client.SendAsync(msg, HttpCompletionOption.ResponseHeadersRead, linked.Token);
                if (dispatch == null) send();
                else await dispatch(send).ConfigureAwait(false);
                using (var resp = await pending.ConfigureAwait(false))
                {
                    int retryAfterMs = ParseRetryAfterMs(resp);
                    string respBody;
                    using (linked.Token.Register(() => { try { resp.Dispose(); } catch { } }))
                    using (var stream = await resp.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var ms = new MemoryStream())
                    {
                        byte[] buf = new byte[16384];
                        int total = 0;
                        int read;
                        while ((read = await stream.ReadAsync(buf, 0, buf.Length, linked.Token).ConfigureAwait(false)) > 0)
                        {
                            total += read;
                            if (total > MaxResponseBytes)
                                throw new InvalidOperationException("HTTP response exceeded 8 MiB safety limit.");
                            ms.Write(buf, 0, read);
                        }
                        respBody = Encoding.UTF8.GetString(ms.ToArray());
                    }

                    return new Dictionary<string, object>
                    {
                        { "status", (int)resp.StatusCode },
                        { "body", respBody },
                        { "retryAfterMs", retryAfterMs }
                    };
                }
            }
        }
    }
}
