using System;
using System.Diagnostics;
using System.Net.Http;

namespace Pushimo
{
    /// <summary>Options of <see cref="PushimoClient"/>.</summary>
    public sealed class PushimoClientOptions
    {
        /// <summary>API key (<c>pak_live_…</c>). Defaults to the <c>PUSHIMO_API_KEY</c> environment variable.</summary>
        [DebuggerBrowsable(DebuggerBrowsableState.Never)]
        public string? ApiKey { get; set; }

        /// <summary>Default source for every send.</summary>
        public string? Source { get; set; }

        /// <summary>Timeout of each attempt. Default 10 seconds.</summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);

        /// <summary>Extra attempts after a retryable failure. Default 2, 0 disables.</summary>
        public int MaxRetries { get; set; } = 2;

        /// <summary>Appended to the X-Pushimo-Client header, e.g. <c>billing/3.2</c>.</summary>
        public string? AppInfo { get; set; }

        /// <summary>
        /// Your own HttpClient (for example from IHttpClientFactory). Configure its handler with
        /// <c>AllowAutoRedirect = false</c>. You keep ownership: the client does not dispose it.
        /// </summary>
        public HttpClient? HttpClient { get; set; }

        /// <summary>For local testing only. Must be https:// (http:// only for localhost).</summary>
        public Uri BaseUrl { get; set; } = new Uri(PushimoClient.DefaultBaseUrl);
    }
}
