using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace Pushimo
{
    /// <summary>
    /// Pushimo API client. Thread-safe; create one and reuse it.
    /// <code>
    /// using var pushimo = new PushimoClient(new PushimoClientOptions { Source = "Shop" }); // reads PUSHIMO_API_KEY
    /// await pushimo.SendAsync(new Notification { Title = "New order", Message = "Order #1042" });
    /// </code>
    /// </summary>
    [DebuggerDisplay("{ToString(),nq}")]
    public sealed class PushimoClient : IDisposable
    {
        /// <summary>SDK version, sent in the X-Pushimo-Client header.</summary>
        public const string Version = "1.0.0";

        /// <summary>The Pushimo API v1 base URL.</summary>
        public const string DefaultBaseUrl = "https://api.pushimo.com/v1/";

        private const int MaxRetryAfter = 60;
        private static readonly Regex DeviceId = new("^dev_[0-9A-HJKMNP-TV-Z]{26}$", RegexOptions.CultureInvariant);
        private static readonly int[] RetryStatuses = { 409, 429, 500, 502, 503, 504 };
        private static readonly JsonWriterOptions WriterOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        private readonly string _apiKey;
        private readonly string _baseUrl;
        private readonly string? _source;
        private readonly TimeSpan _timeout;
        private readonly int _maxRetries;
        private readonly string _clientHeader;
        private readonly HttpClient _http;
        private readonly bool _ownsHttp;
        private readonly Random _random = new();

        /// <summary>Test hook: replaces the delay between attempts.</summary>
        internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; } = Task.Delay;

        /// <summary>Creates a client with an API key and default options.</summary>
        public PushimoClient(string apiKey) : this(new PushimoClientOptions { ApiKey = apiKey }) { }

        /// <summary>Creates a client. An empty <see cref="PushimoClientOptions.ApiKey"/> reads <c>PUSHIMO_API_KEY</c>.</summary>
        /// <exception cref="PushimoConfigurationException">The options are invalid.</exception>
        public PushimoClient(PushimoClientOptions? options = null)
        {
            options ??= new PushimoClientOptions();
            var key = (options.ApiKey ?? "").Trim();
            if (key.Length == 0)
            {
                key = (Environment.GetEnvironmentVariable("PUSHIMO_API_KEY") ?? "").Trim();
            }
            if (key.Length == 0)
            {
                throw new PushimoConfigurationException("No API key. Pass your Pushimo API key (pak_live_…) or set PUSHIMO_API_KEY.", "missing_api_key");
            }
            if (key.StartsWith("PUSHIMO-", StringComparison.OrdinalIgnoreCase))
            {
                throw new PushimoConfigurationException("This is a User Key: it only links phones. Use an API key (pak_live_…) from your Pushimo dashboard.", "unsupported_credential");
            }
            if (key.StartsWith("pwk_", StringComparison.Ordinal))
            {
                throw new PushimoConfigurationException("This is a WordPress site key: it only works in the Pushimo WordPress plugin. Use an API key (pak_live_…).", "unsupported_credential");
            }
            if (key.StartsWith("pat_", StringComparison.Ordinal) || key.StartsWith("prt_", StringComparison.Ordinal))
            {
                throw new PushimoConfigurationException("App tokens cannot send notifications. Use an API key (pak_live_…).", "unsupported_credential");
            }
            _apiKey = key;

            var url = options.BaseUrl;
            var local = url is { IsAbsoluteUri: true } && (url.IsLoopback || url.Host == "localhost");
            if (url is null || !url.IsAbsoluteUri || !(url.Scheme == Uri.UriSchemeHttps || (url.Scheme == Uri.UriSchemeHttp && local)))
            {
                throw new PushimoConfigurationException("BaseUrl must be an https:// URL (http:// is allowed only for localhost).", "invalid_base_url");
            }
            _baseUrl = url.AbsoluteUri.TrimEnd('/') + "/";
            if (options.Timeout <= TimeSpan.Zero)
            {
                throw new PushimoConfigurationException("Timeout must be positive.", "invalid_option");
            }
            if (options.MaxRetries < 0)
            {
                throw new PushimoConfigurationException("MaxRetries must be 0 or more.", "invalid_option");
            }
            _timeout = options.Timeout;
            _maxRetries = options.MaxRetries;
            _source = options.Source;
            _clientHeader = "pushimo-dotnet/" + Version + (string.IsNullOrEmpty(options.AppInfo) ? "" : " " + options.AppInfo);
            if (options.HttpClient is not null)
            {
                _http = options.HttpClient;
            }
            else
            {
                _http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };
                _ownsHttp = true;
            }
        }

        /// <summary>
        /// Sends a notification to the account's phones (<c>POST /v1/push</c>). The result means the
        /// notification was accepted and queued, not that a phone received it.
        /// </summary>
        /// <exception cref="PushimoException">The send failed (see the subclasses).</exception>
        public async Task<SendResult> SendAsync(Notification notification, SendOptions? options = null, CancellationToken cancellationToken = default)
        {
            var body = BuildSendBody(notification ?? throw new ArgumentNullException(nameof(notification)), _source);
            var idempotencyKey = options?.IdempotencyKey ?? Guid.NewGuid().ToString();
            var reply = await RequestAsync(HttpMethod.Post, "push", body, idempotencyKey, cancellationToken).ConfigureAwait(false);
            var d = reply.Data;
            return new SendResult
            {
                Id = Str(d, "id") ?? "",
                SourceId = Str(d, "source_id") ?? "",
                Status = Str(d, "status") ?? "queued",
                Deduplicated = Bool(d, "deduplicated"),
                Devices = Int(d, "devices"),
                Quota = QuotaFrom(reply.Headers),
                RateLimit = RateLimitFrom(reply.Headers),
                RequestId = reply.RequestId,
            };
        }

        /// <summary>The account behind the API key: name, API plan, usage and phones (<c>GET /v1/account</c>).</summary>
        /// <exception cref="PushimoException">The call failed.</exception>
        public async Task<Account> GetAccountAsync(CancellationToken cancellationToken = default)
        {
            var reply = await RequestAsync(HttpMethod.Get, "account", null, null, cancellationToken).ConfigureAwait(false);
            var d = reply.Data;
            var account = Obj(d, "account");
            var plan = Obj(d, "plan");
            var devices = Obj(d, "devices");
            var list = new List<Device>();
            if (devices is { } dv && dv.TryGetProperty("list", out var items) && items.ValueKind == JsonValueKind.Array)
            {
                foreach (var x in items.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object))
                {
                    list.Add(new Device
                    {
                        Id = Str(x, "id") ?? "",
                        Name = Str(x, "name") ?? "",
                        Platform = Str(x, "platform") ?? "",
                        Model = Str(x, "model"),
                        PushEnabled = Bool(x, "push_enabled"),
                    });
                }
            }
            return new Account
            {
                Id = Str(account, "id") ?? "",
                Name = Str(account, "name") ?? "",
                Email = Str(account, "email") ?? "",
                Plan = new Plan(Str(plan, "key") ?? "", Str(plan, "name") ?? "", Bool(plan, "paid")),
                Entitlements = ParseEntitlements(Obj(d, "entitlements"), new Entitlements()),
                DeviceLimit = Int(devices, "limit"),
                DevicesUsed = Int(devices, "used"),
                Devices = list,
                HistoryDays = Int(d, "history_days"),
                UpgradeUrl = Str(d, "upgrade_url"),
                RequestId = reply.RequestId,
            };
        }

        /// <summary>Plan period, limits and usage of the API product (<c>GET /v1/usage</c>).</summary>
        /// <exception cref="PushimoException">The call failed.</exception>
        public async Task<Usage> GetUsageAsync(CancellationToken cancellationToken = default)
        {
            var reply = await RequestAsync(HttpMethod.Get, "usage", null, null, cancellationToken).ConfigureAwait(false);
            return ParseEntitlements(reply.Data, new Usage()) with { RequestId = reply.RequestId };
        }

        /// <summary>Never includes the API key.</summary>
        public override string ToString() => $"PushimoClient {{ BaseUrl = {_baseUrl}, Source = {_source} }}";

        /// <summary>Disposes the HttpClient the client created (never one you passed in).</summary>
        public void Dispose()
        {
            if (_ownsHttp)
            {
                _http.Dispose();
            }
        }

        private sealed class Reply
        {
            public Reply(JsonElement data, HttpResponseHeaders headers, string? requestId)
            {
                Data = data;
                Headers = headers;
                RequestId = requestId;
            }

            public JsonElement Data { get; }
            public HttpResponseHeaders Headers { get; }
            public string? RequestId { get; }
        }

        private async Task<Reply> RequestAsync(HttpMethod method, string path, byte[]? body, string? idempotencyKey, CancellationToken ct)
        {
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    return await AttemptAsync(method, path, body, idempotencyKey, ct).ConfigureAwait(false);
                }
                catch (PushimoException e) when (!ct.IsCancellationRequested && RetryDelay(e, attempt) is { } wait)
                {
                    await Delay(wait, ct).ConfigureAwait(false);
                }
            }
        }

        private async Task<Reply> AttemptAsync(HttpMethod method, string path, byte[]? body, string? idempotencyKey, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(method, _baseUrl + path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.TryAddWithoutValidation("X-Pushimo-Client", _clientHeader);
            request.Headers.TryAddWithoutValidation("User-Agent", _clientHeader);
            if (idempotencyKey is not null)
            {
                request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            }
            if (body is not null)
            {
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(_timeout);
            HttpResponseMessage? response = null;
            byte[] raw;
            try
            {
                response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeout.Token).ConfigureAwait(false);
#if NET5_0_OR_GREATER
                raw = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
#else
                raw = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
#endif
            }
            catch (OperationCanceledException e) when (!ct.IsCancellationRequested)
            {
                response?.Dispose();
                throw new PushimoTimeoutException("Pushimo did not answer in time. Check your connection and try again.", e);
            }
            catch (HttpRequestException e)
            {
                response?.Dispose();
                throw new PushimoConnectionException("Could not reach Pushimo. Check your connection and try again.", "connection_error", e);
            }
            catch (IOException e)
            {
                response?.Dispose();
                throw new PushimoConnectionException("Could not reach Pushimo. Check your connection and try again.", "connection_error", e);
            }

            using (response)
            {
                JsonElement? root = null;
                try
                {
                    using var doc = JsonDocument.Parse(raw);
                    if (doc.RootElement.ValueKind == JsonValueKind.Object)
                    {
                        root = doc.RootElement.Clone();
                    }
                }
                catch (JsonException)
                {
                    root = null;
                }
                var requestId = Str(Obj(root, "meta"), "request_id") ?? Header(response.Headers, "X-Request-Id");
                var status = (int)response.StatusCode;
                if (status < 200 || status >= 300)
                {
                    throw ErrorFrom(status, response.Headers, Obj(root, "error"), requestId);
                }
                if (Obj(root, "data") is not { } data)
                {
                    throw new PushimoServerException("Pushimo sent a response the SDK could not read.", "invalid_response", status, requestId: requestId);
                }
                return new Reply(data, response.Headers, requestId);
            }
        }

        /// <summary>CONFORMANCE.md §7.</summary>
        private TimeSpan? RetryDelay(PushimoException e, int attempt)
        {
            if (attempt > _maxRetries)
            {
                return null;
            }
            var retryable = e is PushimoConnectionException || (e.HttpStatus is { } s && Array.IndexOf(RetryStatuses, s) >= 0);
            if (!retryable)
            {
                return null;
            }
            if (e.RetryAfter is { } after)
            {
                return after > MaxRetryAfter ? null : TimeSpan.FromSeconds(after);
            }
            var backoff = Math.Min(8.0, 0.5 * Math.Pow(2, attempt - 1));
            double jitter;
            lock (_random)
            {
                jitter = 0.75 + (_random.NextDouble() * 0.5);
            }
            return TimeSpan.FromSeconds(backoff * jitter);
        }

        private static PushimoException ErrorFrom(int status, HttpResponseHeaders headers, JsonElement? error, string? requestId)
        {
            var code = Str(error, "code") ?? "http_" + status.ToString(CultureInfo.InvariantCulture);
            var message = Str(error, "message") ?? (status >= 500
                ? $"Pushimo is having a problem right now (HTTP {status}). Please try again in a minute."
                : $"The request failed with HTTP {status}.");
            var details = new Dictionary<string, object?>();
            if (Obj(error, "details") is { } d)
            {
                foreach (var p in d.EnumerateObject())
                {
                    details[p.Name] = p.Value.ValueKind switch
                    {
                        JsonValueKind.String => p.Value.GetString(),
                        JsonValueKind.Number => p.Value.TryGetInt64(out var l) ? l : p.Value.GetDouble(),
                        JsonValueKind.True => true,
                        JsonValueKind.False => false,
                        JsonValueKind.Null => null,
                        _ => p.Value.GetRawText(),
                    };
                }
            }
            int? retryAfter = null;
            if (int.TryParse(Header(headers, "Retry-After"), NumberStyles.None, CultureInfo.InvariantCulture, out var ra))
            {
                retryAfter = ra;
            }
            else if (details.TryGetValue("retry_after", out var dra) && dra is long l2)
            {
                retryAfter = (int)l2;
            }
            var quota = QuotaFrom(headers);
            return status switch
            {
                400 or 413 or 422 => new PushimoValidationException(message, code, status, details, requestId, retryAfter, quota),
                401 => new PushimoAuthenticationException(message, code, status, details, requestId, retryAfter, quota),
                402 => new PushimoQuotaExceededException(message, code, status, details, requestId, retryAfter, quota),
                403 => new PushimoPermissionDeniedException(message, code, status, details, requestId, retryAfter, quota),
                404 or 405 => new PushimoNotFoundException(message, code, status, details, requestId, retryAfter, quota),
                409 => new PushimoConflictException(message, code, status, details, requestId, retryAfter, quota),
                429 => new PushimoRateLimitException(message, code, status, details, requestId, retryAfter, quota),
                >= 500 => new PushimoServerException(message, code, status, details, requestId, retryAfter, quota),
                _ => new PushimoException(message, code, status, details, requestId, retryAfter, quota),
            };
        }

        /// <summary>Checks what the API's HTML-to-text cleaning cannot change (CONFORMANCE.md §4).</summary>
        internal static byte[] BuildSendBody(Notification n, string? defaultSource)
        {
            var source = n.Source ?? defaultSource;
            if (string.IsNullOrWhiteSpace(source))
            {
                throw Invalid("source", "Source is required: set Notification.Source or PushimoClientOptions.Source.");
            }
            if (string.IsNullOrWhiteSpace(n.Title))
            {
                throw Invalid("title", "Title is required.");
            }
            Text(source!, "source");
            Text(n.Title, "title");
            if (n.Message is not null)
            {
                Text(n.Message, "message");
            }
            if (n.Url is not null && !ValidUrl(n.Url, httpsOnly: false))
            {
                throw Invalid("url", "Url must be an http:// or https:// URL.");
            }
            if (n.ImageUrl is not null && !ValidUrl(n.ImageUrl, httpsOnly: true))
            {
                throw Invalid("image_url", "ImageUrl must be an https:// URL.");
            }
            if (n.Metadata is { } meta)
            {
                if (meta.Count > 20)
                {
                    throw Invalid("metadata", "Metadata can have at most 20 keys.");
                }
                foreach (var kv in meta)
                {
                    var len = CodePoints(kv.Key);
                    if (len < 1 || len > 40)
                    {
                        throw Invalid("metadata", "Metadata keys must be 1 to 40 characters.");
                    }
                    if (kv.Value is null)
                    {
                        throw Invalid("metadata", $"metadata.{kv.Key} must be a string.");
                    }
                    Text(kv.Key, "metadata");
                    Text(kv.Value, "metadata");
                }
            }
            if (n.DedupeKey is not null)
            {
                Text(n.DedupeKey, "dedupe_key");
                var len = CodePoints(n.DedupeKey);
                if (len < 1 || len > 128)
                {
                    throw Invalid("dedupe_key", "DedupeKey must be between 1 and 128 characters.");
                }
            }
            if (n.Devices is { } devices)
            {
                if (devices.Count > 20)
                {
                    throw Invalid("devices", "Devices must be a list of at most 20 device ids (dev_…).");
                }
                if (devices.Any(d => d is null || !DeviceId.IsMatch(d)))
                {
                    throw Invalid("devices", "Devices must contain device ids like dev_01H….");
                }
            }

            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, WriterOptions))
            {
                w.WriteStartObject();
                w.WriteString("source", source);
                w.WriteString("title", n.Title);
                if (n.Message is not null)
                {
                    w.WriteString("message", n.Message);
                }
                if (n.Priority is { } p)
                {
                    w.WriteString("priority", p switch { Priority.Low => "low", Priority.High => "high", _ => "normal" });
                }
                if (n.Url is not null)
                {
                    w.WriteString("url", n.Url);
                }
                if (n.ImageUrl is not null)
                {
                    w.WriteString("image_url", n.ImageUrl);
                }
                if (n.Metadata is not null)
                {
                    w.WriteStartObject("metadata");
                    foreach (var kv in n.Metadata)
                    {
                        w.WriteString(kv.Key, kv.Value);
                    }
                    w.WriteEndObject();
                }
                if (n.DedupeKey is not null)
                {
                    w.WriteString("dedupe_key", n.DedupeKey);
                }
                if (n.Devices is not null)
                {
                    w.WriteStartArray("devices");
                    foreach (var d in n.Devices)
                    {
                        w.WriteStringValue(d);
                    }
                    w.WriteEndArray();
                }
                w.WriteEndObject();
            }
            return stream.ToArray();
        }

        private static PushimoValidationException Invalid(string field, string message) =>
            new(message, "validation_failed", details: new Dictionary<string, object?> { ["field"] = field });

        /// <summary>Rejects lone surrogates (text that is not valid Unicode).</summary>
        private static void Text(string value, string field)
        {
            for (var i = 0; i < value.Length; i++)
            {
                if (char.IsHighSurrogate(value[i]) && i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                {
                    i++;
                }
                else if (char.IsSurrogate(value[i]))
                {
                    throw Invalid(field, field + " must be valid Unicode text.");
                }
            }
        }

        /// <summary>Unicode code points, as the API counts them (not UTF-16 units).</summary>
        private static int CodePoints(string s) => s.Length - s.Count(char.IsLowSurrogate);

        private static bool ValidUrl(string value, bool httpsOnly)
        {
            if (value.Any(char.IsWhiteSpace) || !Uri.TryCreate(value, UriKind.Absolute, out var u) || string.IsNullOrEmpty(u.Host))
            {
                return false;
            }
            return httpsOnly ? u.Scheme == Uri.UriSchemeHttps : u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp;
        }

        private static string? Header(HttpResponseHeaders h, string name) =>
            h.TryGetValues(name, out var v) ? v.FirstOrDefault()?.Trim() : null;

        private static Quota? QuotaFrom(HttpResponseHeaders h)
        {
            if (!int.TryParse(Header(h, "X-Pushimo-Quota-Limit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit)
                || !int.TryParse(Header(h, "X-Pushimo-Quota-Remaining"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var remaining))
            {
                return null;
            }
            return new Quota(limit, remaining, ParseTime(Header(h, "X-Pushimo-Quota-Reset")));
        }

        private static RateLimit? RateLimitFrom(HttpResponseHeaders h)
        {
            if (!int.TryParse(Header(h, "X-RateLimit-Limit"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var limit)
                || !int.TryParse(Header(h, "X-RateLimit-Remaining"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var remaining)
                || !long.TryParse(Header(h, "X-RateLimit-Reset"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var reset))
            {
                return null;
            }
            return new RateLimit(limit, remaining, reset);
        }

        private static T ParseEntitlements<T>(JsonElement? d, T seed) where T : Entitlements
        {
            var limits = Obj(d, "limits");
            var usage = Obj(d, "usage");
            return seed with
            {
                Plan = Str(d, "plan") ?? "",
                Status = Str(d, "status") ?? "",
                PeriodStart = ParseTime(Str(d, "period_start")),
                PeriodEnd = ParseTime(Str(d, "period_end")),
                CancelAtPeriodEnd = Bool(d, "cancel_at_period_end"),
                NotificationLimit = Int(limits, "notifications"),
                SendRatePerMinute = Int(limits, "send_rate_per_minute"),
                NotificationsUsed = Int(usage, "notifications"),
            };
        }

        private static DateTimeOffset? ParseTime(string? s) =>
            DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var t) ? t.ToUniversalTime() : null;

        private static JsonElement? Obj(JsonElement? e, string name) =>
            e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Object ? v : null;

        private static string? Str(JsonElement? e, string name) =>
            e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static int? Int(JsonElement? e, string name) =>
            e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

        private static bool Bool(JsonElement? e, string name) =>
            e is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    }
}
