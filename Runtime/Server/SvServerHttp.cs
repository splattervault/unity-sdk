using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;

namespace SplatterVault
{
    /// <summary>
    /// The keyed sender every server call goes through (a port of the Node SDK 0.8.0's <c>HttpClient</c>, src/core/http.ts):
    /// URL, headers, the API key, Idempotency-Key, per-send timeout, retries by the operation's mode, and error mapping.
    /// <list type="bullet">
    /// <item>The API key goes on every keyed operation, never on a public one, and on a key-optional one only when the call
    /// asks for it.</item>
    /// <item>A redirect is an error (<c>redirect_not_followed</c>), never followed nor sent again.</item>
    /// <item>A write that got no answer, a 500, 502 or 504 is never sent again unless its mode allows it, and its error says
    /// <see cref="SvApiException.IsOutcomeUnknown"/>.</item>
    /// <item>A store change keeps one Idempotency-Key for all its sends (the caller's, as given, or one made for the call).</item>
    /// </list>
    /// It holds the API key but never puts it in an error, a log or <see cref="ToString"/>.
    /// </summary>
    internal sealed class SvServerHttp
    {
        private static readonly Regex Placeholder = new Regex(@"\{([^}]+)\}", RegexOptions.CultureInvariant);

        private readonly string _apiKey;
        private readonly ISvHttpTransport _transport;
        private readonly TimeSpan _timeout;
        private readonly SvRetryPolicy _retry;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Func<TimeSpan, CancellationToken, Task> _delay;

        /// <summary>
        /// A sender with <paramref name="apiKey"/> (an organization or personal API key) and <paramref name="options"/>,
        /// read now: later changes to the options do not reach it.
        /// </summary>
        public SvServerHttp(string apiKey, SvClientOptions options)
        {
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (string.IsNullOrEmpty(apiKey)) throw new ArgumentException("API key is required", nameof(apiKey));
            // Only what an HTTP header carries as is: a key with a control or non-ASCII character is refused here, before it
            // can reach a transport (which would fail the send and report it as a network error). Spaces stay allowed.
            foreach (var c in apiKey)
                if (c < ' ' || c > '~')
                    throw new ArgumentException(
                        "The API key must be plain ASCII text: no line breaks, tabs, control or non-ASCII characters (check for a " +
                        "stray character pasted with it).", nameof(apiKey));
            if (string.IsNullOrWhiteSpace(options.BaseUrl)) throw new ArgumentException("BaseUrl is required", nameof(options));
            _transport = options.Transport ?? throw new ArgumentException("Transport is required", nameof(options));

            _apiKey = apiKey;
            BaseUrl = options.BaseUrl.Trim().TrimEnd('/');
            _timeout = CheckTimeout(options.Timeout, "Timeout");
            _retry = Copy(options.Retry ?? SvClientOptions.NodeRetryPolicy());
            _clock = options.Clock ?? (() => DateTimeOffset.UtcNow);
            _delay = options.Delay ?? ((wait, ct) => Task.Delay(wait, ct));
        }

        /// <summary>The API, <c>/rest</c> included, without a trailing slash.</summary>
        public string BaseUrl { get; }

        /// <summary>The timeout of a send when neither the call nor its operation sets one (Node's <c>http.defaultTimeoutMs</c>).</summary>
        public TimeSpan DefaultTimeout => _timeout;

        /// <summary>The HTTP transport (Node's <c>http.fetchFn</c>): the client's player-token verifier fetches the keys with it.</summary>
        public ISvHttpTransport Transport => _transport;

        /// <summary>Now, on the sender's clock (the system clock unless a test sets one).</summary>
        public DateTimeOffset Now() => _clock();

        /// <summary>Waits as the sender waits between sends (a test may make it instant).</summary>
        public Task DelayAsync(TimeSpan wait, CancellationToken ct) => _delay(wait, ct);

        /// <summary>Names the API address only (never the key).</summary>
        public override string ToString()
        {
            return "SvServerHttp { BaseUrl = " + BaseUrl + " }";
        }

        /// <summary>
        /// Sends operation <paramref name="operationId"/> (an entry of <see cref="SvServerOperations"/>) under its retry
        /// rules. Returns the answer's JSON, or null for an answer with no content (204, or an empty body).
        /// <para>Throws <see cref="SvApiException"/> for a refusal or no answer (with the operation, method, path, request id,
        /// attempts and idempotency key); <see cref="OperationCanceledException"/> when <paramref name="ct"/> is cancelled,
        /// its <see cref="Exception.InnerException"/> an <see cref="SvApiException"/> with code <c>aborted</c>;
        /// <see cref="ArgumentException"/> (nothing sent) for a missing or <c>.</c>/<c>..</c> path value, a bad
        /// Idempotency-Key or timeout; <see cref="KeyNotFoundException"/> for an unknown operation.</para>
        /// </summary>
        public async Task<JToken> SendAsync(string operationId, SvServerCall call, CancellationToken ct)
        {
            var op = SvServerOperations.Get(operationId);
            return await SendAsync(op, call, ct);
        }

        /// <summary>
        /// Sends <paramref name="op"/> under the same rules as an operation of the table: for the route the client calls that
        /// the Studio API description does not list (<see cref="SvServerOperations.AuthMe"/>). Its path must start with
        /// <c>/</c>: it is always below the base URL, never an address of its own.
        /// </summary>
        public async Task<JToken> SendAsync(SvServerOperation op, SvServerCall call, CancellationToken ct)
        {
            if (op == null) throw new ArgumentNullException(nameof(op));
            if (op.Path == null || !op.Path.StartsWith("/", StringComparison.Ordinal))
                throw new ArgumentException("The operation's path must start with \"/\" (it is below the base URL).", nameof(op));
            call = call ?? new SvServerCall();
            var path = FillPath(op.Path, call.Path);
            var url = BaseUrl + path + QueryString(call.Query);

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Accept"] = "application/json" };
            // A public route gets no key: it needs none, and the key goes nowhere it is not needed. A key-optional one gets it
            // only for a call that asks (one the key changes the answer of).
            if (!op.Public || (op.KeyOptional && call.WithKey)) headers["X-API-Key"] = _apiKey;
            string body = null;
            if (call.Body != null)
            {
                headers["Content-Type"] = "application/json";
                body = SvJson.Serialize(call.Body);
            }

            string idempotencyKey = null;
            if (op.Retry == SvRetryMode.IdempotencyKey)
            {
                idempotencyKey = call.IdempotencyKey ?? SvIdempotency.NewKey();
                if (!SvIdempotency.IsValidKey(idempotencyKey))
                    throw new ArgumentException("The Idempotency-Key must be 1-128 visible ASCII characters.", nameof(call));
                headers["Idempotency-Key"] = idempotencyKey;
            }
            else if (call.IdempotencyKey != null)
            {
                throw new ArgumentException(op.Id + " takes no Idempotency-Key.", nameof(call));
            }

            var conditional = op.Retry == SvRetryMode.IfVersion && call.EveryOpHasIfVersion;
            var retryable = op.Retry == SvRetryMode.Safe || op.Retry == SvRetryMode.IdempotencyKey || conditional;
            var maxAttempts = retryable ? _retry.MaxAttempts : 1;
            var timeout = call.Timeout.HasValue
                ? CheckTimeout(call.Timeout.Value, "Timeout")
                : op.TimeoutMs.HasValue
                    ? Max(TimeSpan.FromMilliseconds(op.TimeoutMs.Value), _timeout)
                    : _timeout;
            var write = !op.Read;
            var meta = new Meta(op, path, idempotencyKey);
            // Set once a send of a write ended without telling whether it was applied (no answer, 500, 502, 504).
            var unknownSoFar = false;

            for (var attempt = 1; ; attempt++)
            {
                if (ct.IsCancellationRequested) throw Aborted(meta, attempt - 1, write && unknownSoFar, ct);
                SvHttpResponse answer = null;
                SvApiException error;
                try
                {
                    answer = await SendOnceAsync(NewRequest(op.Method, url, headers, body, timeout), timeout, ct);
                    error = answer == null ? NoAnswer(new SvTransportException(SvTransportFailure.Network, "The transport returned no answer.")) : null;
                }
                catch (Exception) when (ct.IsCancellationRequested)
                {
                    // Cancelled while the request was out (whatever the transport threw then): it may have arrived.
                    throw Aborted(meta, attempt, write, ct);
                }
                catch (SvTransportException e)
                {
                    error = NoAnswer(e);
                }
                catch (OperationCanceledException e)
                {
                    // Not the caller's token: the transport's own timer.
                    error = NoAnswer(new SvTransportException(SvTransportFailure.Timeout, e.Message, e));
                }
                catch (Exception e)
                {
                    // A transport that throws anything else got no answer either (Node: every fetch error is network_error).
                    error = NoAnswer(new SvTransportException(SvTransportFailure.Network, e.Message, e));
                }

                if (answer != null)
                {
                    // A 2xx that is not JSON (a captive portal, a proxy, a cut answer) settles nothing: on any write the
                    // change may or may not have been applied, so the outcome is unknown (also on a first send).
                    if (answer.IsSuccess)
                    {
                        var json = ReadSuccess(answer, meta, attempt, write);
                        var why = call.Validate?.Invoke(json);
                        if (why != null)
                        {
                            var invalid = new SvApiException(answer.Status, SvApiException.InvalidResponseCode,
                                "The answer (HTTP " + answer.Status.ToString(CultureInfo.InvariantCulture) + ") " + why + (write ? "; the change may have been applied." : "."))
                            {
                                RequestId = answer.GetHeader("x-request-id"),
                                IsOutcomeUnknown = write
                            };
                            Stamp(invalid, meta, attempt);
                            throw invalid;
                        }
                        return json;
                    }
                    if (answer.Status >= 300 && answer.Status < 400 && answer.Status != 304)
                    {
                        // Never followed: a redirect would carry X-API-Key to wherever it points, and a 301/302 turns a POST
                        // into a GET of another route. Not sent again.
                        throw RedirectError(answer, meta, attempt, write && unknownSoFar);
                    }
                    error = ErrorFromAnswer(answer);
                    error.RequestId = answer.GetHeader("x-request-id");
                }
                Stamp(error, meta, attempt);
                if (write && (error.IsNetworkError || IsOutcomeUnknownStatus(error.Status))) unknownSoFar = true;

                // A resent change that meets a conflict with its own earlier send.
                var resentConflict = attempt > 1 && error.Status == 409;
                if (conditional && resentConflict && error.Is("version_conflict"))
                {
                    // The second send of an ifVersion write: the first may have been applied after all (its own new version).
                    // Everything else stays as read (Node's error.with()): the answer, its name, errors and buyUrl.
                    var unknown = new SvApiException(409, SvApiException.OutcomeUnknownCode,
                        "The write may have been applied by an earlier send (a repeat of it was answered version_conflict). Read the data again.",
                        error.Details, error.RetryAfter, error.ErrorName, error.Errors, inner: error, buyUrl: error.BuyUrl)
                    {
                        IsOutcomeUnknown = true,
                        RequestId = error.RequestId,
                        Answer = error.Answer
                    };
                    Stamp(unknown, meta, attempt);
                    throw unknown;
                }
                // The same key with a byte-identical body can only conflict with its own send still in progress.
                var inProgress = op.Retry == SvRetryMode.IdempotencyKey && resentConflict && error.Is("idempotency_conflict");

                var transient = error.IsTransient || inProgress;
                // ifVersion writes: only an answer that proves nothing was applied may be sent again (unknown-outcome rule).
                if (conditional && !ProvesNotApplied(error.Status)) transient = false;
                var wait = RetryDelay(error, attempt, maxAttempts, transient);
                if (!wait.HasValue)
                {
                    error.IsOutcomeUnknown = write && (unknownSoFar || inProgress);
                    throw error;
                }
                try
                {
                    await _delay(wait.Value, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw Aborted(meta, attempt, write && unknownSoFar, ct);
                }
            }
        }

        /// <summary>
        /// One send, held to <paramref name="timeout"/> by the sender itself (Node's AbortSignal.timeout): the transport gets a
        /// token linked to <paramref name="ct"/> that cancels after the timeout, and the sender stops waiting then even when the
        /// transport ignores both that token and <see cref="SvHttpRequest.Timeout"/>. A send cut off by the timeout throws an
        /// <see cref="SvTransportException"/> (<see cref="SvTransportFailure.Timeout"/>), mapped to the usual timeout error; one
        /// cut off by <paramref name="ct"/> throws <see cref="OperationCanceledException"/> (the caller's cancellation).
        /// </summary>
        private async Task<SvHttpResponse> SendOnceAsync(SvHttpRequest request, TimeSpan timeout, CancellationToken ct)
        {
            using (var send = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                send.CancelAfter(timeout);
                Task<SvHttpResponse> sending = _transport.SendAsync(request, send.Token);
                if (sending == null) return null;
                if (!sending.IsCompleted)
                {
                    var stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using (send.Token.Register(() => stop.TrySetResult(true)))
                    {
                        if (await Task.WhenAny(sending, stop.Task) != sending)
                        {
                            // The send goes on without us: its outcome (and any exception) is dropped.
                            _ = sending.ContinueWith(t => { _ = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                            ct.ThrowIfCancellationRequested();
                            throw new SvTransportException(SvTransportFailure.Timeout,
                                "No answer within " + ((long)timeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms.");
                        }
                    }
                }
                try
                {
                    return await sending;
                }
                catch (OperationCanceledException e) when (!ct.IsCancellationRequested && send.IsCancellationRequested)
                {
                    // The sender's own timer cancelled the transport.
                    throw new SvTransportException(SvTransportFailure.Timeout,
                        "No answer within " + ((long)timeout.TotalMilliseconds).ToString(CultureInfo.InvariantCulture) + " ms.", e);
                }
            }
        }

        /// <summary>The wait before the next send, or null when this failure is not sent again (Node's retryDelay).</summary>
        private TimeSpan? RetryDelay(SvApiException error, int attempt, int maxAttempts, bool transient)
        {
            if (attempt >= maxAttempts || !transient) return null;
            if (error.RetryAfter.HasValue)
                return error.RetryAfter.Value > _retry.MaxRetryAfter ? (TimeSpan?)null : error.RetryAfter.Value;
            // Exponential from BaseDelay, capped at MaxBackoff, spread between half and all of the wait (Node's backoffMs).
            return _retry.Backoff(attempt);
        }

        /// <summary>Answers that prove the request was not applied (refused before it ran): 408, 429, 503.</summary>
        private static bool ProvesNotApplied(int status)
        {
            return status == 408 || status == 429 || status == 503;
        }

        /// <summary>Answers after which a write may or may not have been applied (with no answer at all): 500, 502, 504.</summary>
        private static bool IsOutcomeUnknownStatus(int status)
        {
            return status == 500 || status == 502 || status == 504;
        }

        private sealed class Meta
        {
            public readonly SvServerOperation Op;
            public readonly string Path;
            public readonly string IdempotencyKey;

            public Meta(SvServerOperation op, string path, string idempotencyKey)
            {
                Op = op;
                Path = path;
                IdempotencyKey = idempotencyKey;
            }
        }

        /// <summary>Says which request failed: operation, method, path, attempts, Idempotency-Key.</summary>
        private static void Stamp(SvApiException error, Meta meta, int attempts)
        {
            error.OperationId = meta.Op.Id;
            error.Method = meta.Op.Method;
            error.Path = meta.Path;
            error.Attempts = attempts;
            error.IdempotencyKey = meta.IdempotencyKey;
        }

        private static SvHttpRequest NewRequest(string method, string url, Dictionary<string, string> headers, string body, TimeSpan timeout)
        {
            // A new request for every send (a transport may change the one it gets); the same headers and body each time.
            var request = new SvHttpRequest { Method = method, Url = url, Body = body, Timeout = timeout };
            foreach (var h in headers) request.Headers[h.Key] = h.Value;
            return request;
        }

        private static SvApiException NoAnswer(SvTransportException failure)
        {
            return SvApiException.FromTransport(failure);
        }

        /// <summary>A 2xx answer's JSON; null for 204 or an empty body; <c>invalid_response</c> when it is not JSON.</summary>
        private static JToken ReadSuccess(SvHttpResponse answer, Meta meta, int attempt, bool outcomeUnknown)
        {
            if (answer.Status == 204 || string.IsNullOrWhiteSpace(answer.Body)) return null;
            try
            {
                return SvJson.Parse(answer.Body);
            }
            catch (Exception e)
            {
                // The page itself (a captive portal, a proxy's HTML) is never quoted.
                var error = new SvApiException(answer.Status, SvApiException.InvalidResponseCode,
                    "The answer (HTTP " + answer.Status.ToString(CultureInfo.InvariantCulture) + ") is not JSON.", inner: e)
                {
                    RequestId = answer.GetHeader("x-request-id"),
                    IsOutcomeUnknown = outcomeUnknown
                };
                Stamp(error, meta, attempt);
                throw error;
            }
        }

        private static SvApiException RedirectError(SvHttpResponse answer, Meta meta, int attempt, bool outcomeUnknown)
        {
            var details = new JObject { ["location"] = answer.GetHeader("Location") };
            var error = new SvApiException(answer.Status, SvApiException.RedirectNotFollowedCode,
                "The API answered with a redirect (HTTP " + answer.Status.ToString(CultureInfo.InvariantCulture) +
                "). The SDK never follows redirects (the API key must not travel to another address): check BaseUrl.", details)
            {
                RequestId = answer.GetHeader("x-request-id"),
                IsOutcomeUnknown = outcomeUnknown
            };
            Stamp(error, meta, attempt);
            return error;
        }

        /// <summary>
        /// The error for a non-2xx answer: <see cref="SvApiException.FromResponse"/>, plus what Node's readErrorBody and
        /// errorFromAnswer read besides: the per-address rate limiter's <c>{ success: false, error: "&lt;sentence&gt;" }</c>
        /// (no code; the sentence is the message), the session routes' platform ban <c>{ banned: true, type, scopes, reason }</c>
        /// (code <c>banned</c>), the refusal code in <c>errors[0].code</c> (every route: the voice routes' codes, an organization key's limits on the session routes), and a 429's <c>X-RateLimit-Reset</c> when it names no <c>Retry-After</c>.
        /// </summary>
        private SvApiException ErrorFromAnswer(SvHttpResponse answer)
        {
            var now = _clock();
            var error = SvApiException.FromResponse(answer, now);
            var body = error.Answer;
            var code = error.ErrorCode;
            var message = error.Message;
            var details = error.Details;
            var changed = false;

            if (body != null && body["success"] is JValue success && success.Type == JTokenType.Boolean && !(bool)success &&
                body["error"] is JValue sentence && sentence.Type == JTokenType.String && !body.ContainsKey("message"))
            {
                // The API's per-address rate limiter (public routes such as POST /regions/nearest): a sentence, not a code.
                code = null;
                message = (string)sentence;
                details = null;
                changed = true;
            }
            else if (code == null && body != null && body["banned"] is JValue banned && banned.Type == JTokenType.Boolean && (bool)banned)
            {
                // The session and billing routes' platform ban: { banned, type, scopes, reason }.
                code = "banned";
                message = body["reason"] is JValue reason && reason.Type == JTokenType.String ? (string)reason
                    : body["message"] is JValue said && said.Type == JTokenType.String ? (string)said
                    : null;
                var about = new JObject();
                if (body.ContainsKey("type")) about["type"] = body["type"].DeepClone();
                if (body.ContainsKey("scopes")) about["scopes"] = body["scopes"].DeepClone();
                details = about;
                changed = true;
            }
            else if (code == null && body != null && error.Errors is JArray errs && errs.Count > 0 &&
                     errs[0] is JObject first && first["code"] is JValue named && named.Type == JTokenType.String &&
                     System.Text.RegularExpressions.Regex.IsMatch((string)named, "^[a-z][a-z0-9_]{0,63}\\z"))
            {
                // The voice routes name a refusal in errors[0].code (the platform error body, { name, message, status, errors }),
                // only when the body has no string `error` of its own (Node's readErrorBody).
                code = (string)named;
                changed = true;
            }

            var retryAfter = error.RetryAfter;
            if (!retryAfter.HasValue && answer.Status == 429)
            {
                // The per-address rate limiter sends X-RateLimit-Reset (epoch seconds) instead of Retry-After.
                retryAfter = ParseRateLimitReset(answer.GetHeader("X-RateLimit-Reset"), now);
                changed |= retryAfter.HasValue;
            }

            if (!changed) return error;
            // Rebuilt with what was read; the answer, its name, errors and buyUrl are kept as FromResponse read them.
            return new SvApiException(answer.Status, code, message, details, retryAfter, error.ErrorName, error.Errors, buyUrl: error.BuyUrl)
            {
                Answer = body
            };
        }

        /// <summary>Seconds until an <c>X-RateLimit-Reset</c> (epoch seconds) from now, 0 to 86400; null when absent or unreadable.</summary>
        private static TimeSpan? ParseRateLimitReset(string header, DateTimeOffset now)
        {
            if (header == null) return null;
            var text = header.Trim();
            if (text.Length < 1 || text.Length > 12) return null;
            foreach (var c in text)
                if (c < '0' || c > '9') return null;
            var reset = long.Parse(text, NumberStyles.None, CultureInfo.InvariantCulture);
            var seconds = reset - now.ToUnixTimeMilliseconds() / 1000.0;
            return TimeSpan.FromSeconds(Math.Min(Math.Max(0, seconds), 86400));
        }

        private static OperationCanceledException Aborted(Meta meta, int attempts, bool outcomeUnknown, CancellationToken ct)
        {
            var inner = new SvApiException(0, SvApiException.AbortedCode, "The call was cancelled by its CancellationToken.")
            {
                IsOutcomeUnknown = outcomeUnknown
            };
            Stamp(inner, meta, attempts);
            return new OperationCanceledException(
                outcomeUnknown
                    ? "The SplatterVault call was cancelled while a send was out: it may have been applied."
                    : "The SplatterVault call was cancelled.",
                inner, ct);
        }

        /// <summary>
        /// Fills each <c>{name}</c> with its value, URL-escaped. Refuses (before sending) a missing or empty value, and
        /// <c>.</c> or <c>..</c>: escaping leaves dots alone, and a dot segment would turn the request into another route.
        /// </summary>
        internal static string FillPath(string template, IDictionary<string, string> values)
        {
            return Placeholder.Replace(template, m =>
            {
                var name = m.Groups[1].Value;
                string value = null;
                if (values != null) values.TryGetValue(name, out value);
                if (string.IsNullOrEmpty(value)) throw new ArgumentException(name + " is required", name);
                if (value == "." || value == "..") throw new ArgumentException(name + " must not be \"" + value + "\"", name);
                return Uri.EscapeDataString(value);
            });
        }

        /// <summary>The query string (with <c>?</c>) of the entries that have a value, in order; empty when none.</summary>
        internal static string QueryString(IList<KeyValuePair<string, string>> query)
        {
            if (query == null) return "";
            var text = new StringBuilder();
            foreach (var entry in query)
            {
                if (entry.Value == null || entry.Key == null) continue;
                text.Append(text.Length == 0 ? '?' : '&').Append(Uri.EscapeDataString(entry.Key)).Append('=').Append(Uri.EscapeDataString(entry.Value));
            }
            return text.ToString();
        }

        private static TimeSpan CheckTimeout(TimeSpan value, string name)
        {
            if (value <= TimeSpan.Zero || value.TotalMilliseconds > int.MaxValue)
                throw new ArgumentOutOfRangeException(name, value, name + " must be more than 0 and at most " + int.MaxValue + " ms.");
            return value;
        }

        private static TimeSpan Max(TimeSpan a, TimeSpan b)
        {
            return a > b ? a : b;
        }

        private static SvRetryPolicy Copy(SvRetryPolicy policy)
        {
            return new SvRetryPolicy
            {
                MaxAttempts = policy.MaxAttempts,
                BaseDelay = policy.BaseDelay,
                MaxBackoff = policy.MaxBackoff,
                MaxRetryAfter = policy.MaxRetryAfter,
                Jitter = policy.Jitter
            };
        }
    }
}
