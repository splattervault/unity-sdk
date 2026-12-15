using System;
using System.Threading;
using System.Threading.Tasks;
using SplatterVault.Core;

namespace SplatterVault
{
    /// <summary>
    /// How the server client sends its requests: the API address, how long one send may take, when a failed request is
    /// sent again, and the HTTP transport. The defaults are the Node SDK's. The client reads these once, when it is made;
    /// later changes to this object do not reach it.
    /// </summary>
    public sealed class SvClientOptions
    {
        /// <summary>The default API address, <c>/rest</c> included.</summary>
        public const string DefaultBaseUrl = "https://splattervault.com/rest";

        /// <summary>
        /// The API, <c>/rest</c> included (default <c>https://splattervault.com/rest</c>). A trailing slash is ignored. https
        /// only (http for localhost, 127.0.0.1 or [::1], or with <see cref="DangerouslyAllowInsecureHttp"/>), with no user
        /// name, password, query or fragment.
        /// </summary>
        public string BaseUrl { get; set; } = DefaultBaseUrl;

        /// <summary>
        /// DEVELOPMENT ONLY: allows a plain-http <see cref="BaseUrl"/> on a host other than localhost, 127.0.0.1 or [::1].
        /// The API key then travels unencrypted: for a development server on a network you trust only.
        /// </summary>
        public bool DangerouslyAllowInsecureHttp { get; set; }

        /// <summary>
        /// How long one send may take, the answer included (default 30 s): more than 0, at most 2^31 - 1 ms. Slow
        /// operations get at least their own default (creating, stopping or claiming a server: 60 s; imports: 120 s).
        /// </summary>
        public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

        /// <summary>
        /// When a failed request is sent again (default: 3 sends in all, waits from 0.5 s doubling up to 8 s, a
        /// <c>Retry-After</c> of up to 10 s waited out). Only requests that are safe to repeat are ever sent again: reads,
        /// the writes the API documents as harmless to repeat, store changes (with the same Idempotency-Key) and data
        /// writes whose every op has <c>ifVersion</c> (only after 408, 429 or 503). Creating, stopping or claiming servers,
        /// sign-ins and erasing a player are never repeated by the SDK.
        /// </summary>
        public SvRetryPolicy Retry { get; set; } = NodeRetryPolicy();

        /// <summary>
        /// Sends the HTTP requests. It must return every HTTP answer as it is, redirects included: a transport must not
        /// follow a 3xx (the API key would travel to the address it names). When no answer arrives (a network failure, a
        /// refused connection, its own timer) it must throw <see cref="SvTransportException"/>, not return null or a made-up
        /// status. It should honor the cancellation token and <see cref="SvHttpRequest.Timeout"/>; the sender also stops
        /// waiting after the timeout on its own. The Unity client uses UnityWebRequest when this is null.
        /// </summary>
        public ISvHttpTransport Transport { get; set; }

        /// <summary>The wall clock, for <c>Retry-After</c> dates and <c>X-RateLimit-Reset</c> (tests).</summary>
        internal Func<DateTimeOffset> Clock { get; set; }

        /// <summary>Waits between sends (tests).</summary>
        internal Func<TimeSpan, CancellationToken, Task> Delay { get; set; }

        /// <summary>The Node SDK's DEFAULT_RETRY: maxRetries 2, baseDelayMs 500, maxDelayMs 8000, maxRetryAfterMs 10000, full jitter.</summary>
        internal static SvRetryPolicy NodeRetryPolicy()
        {
            return new SvRetryPolicy
            {
                MaxAttempts = 3,
                BaseDelay = TimeSpan.FromMilliseconds(500),
                MaxBackoff = TimeSpan.FromSeconds(8),
                MaxRetryAfter = TimeSpan.FromSeconds(10),
                Jitter = 1.0
            };
        }
    }
}
