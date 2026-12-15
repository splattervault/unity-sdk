using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;
using SplatterVault.Internal.Ed25519;

namespace SplatterVault
{
    /// <summary>
    /// One public key of the player-token key set, by kind. Only OKP / Ed25519 / EdDSA exists today; another kind
    /// (another <c>kty</c>/<c>crv</c> and token <c>alg</c>) would be one more subclass here and one more case in
    /// <see cref="PlayerTokenJwks.Import"/>.
    /// </summary>
    internal abstract class PlayerTokenKey
    {
        /// <summary>The token header <c>alg</c> this key verifies.</summary>
        internal abstract string Alg { get; }

        /// <summary>True when <paramref name="signature"/> signs <paramref name="signingInput"/>. Never throws.</summary>
        internal abstract bool Verify(byte[] signingInput, byte[] signature);
    }

    /// <summary>
    /// An Ed25519 public key (the raw 32 bytes, as OpenSSL imports a JWK: the point is not checked until a verify).
    /// </summary>
    internal sealed class Ed25519PlayerTokenKey : PlayerTokenKey
    {
        private readonly byte[] _publicKey;

        internal Ed25519PlayerTokenKey(byte[] publicKey)
        {
            _publicKey = publicKey;
        }

        internal override string Alg => "EdDSA";

        internal override bool Verify(byte[] signingInput, byte[] signature)
        {
            try
            {
                return Ed25519Verify.Verify(signature, signingInput, _publicKey);
            }
            catch (Exception)
            {
                return false;
            }
        }
    }

    /// <summary>Reading the player-token key set (<c>GET /player-auth/keys</c>) as the Node SDK's jwks.ts does.</summary>
    internal static class PlayerTokenJwks
    {
        /// <summary>The shortest time a fetched key set is kept (whatever its Cache-Control says).</summary>
        internal const double MinKeysLifetimeMs = 60000;

        /// <summary>The longest time a fetched key set is kept (whatever its Cache-Control says).</summary>
        internal const double MaxKeysLifetimeMs = 3600000;

        /// <summary>
        /// The usable keys of a JWKS, by kid. Keys of another kind (or malformed ones) are skipped, never fatal: kept only
        /// with kty "OKP", crv "Ed25519", alg absent or "EdDSA", use absent or "sig", a kid of 16 lower-case hex digits
        /// and an x of 43 base64url characters that decode to 32 bytes and encode back the same. A later entry with
        /// the same kid replaces an earlier one. Throws <see cref="FormatException"/> when there is no keys array.
        /// </summary>
        internal static Dictionary<string, PlayerTokenKey> Import(JToken jwks)
        {
            var keys = new Dictionary<string, PlayerTokenKey>(StringComparer.Ordinal);
            var list = (jwks as JObject)?["keys"] as JArray;
            if (list == null) throw new FormatException("not a JWKS: no keys array");
            foreach (var entry in list)
            {
                if (!(entry is JObject k)) continue;
                if (!Is(k, "kty", "OKP") || !Is(k, "crv", "Ed25519")) continue;
                if (k.ContainsKey("alg") && !Is(k, "alg", "EdDSA")) continue;
                if (k.ContainsKey("use") && !Is(k, "use", "sig")) continue;
                if (!PlayerTokenText.IsString(k["kid"], out var kid) || !PlayerTokenText.IsKid(kid)) continue;
                if (!PlayerTokenText.IsString(k["x"], out var x) || x.Length != 43 || !PlayerTokenText.IsBase64Url(x)) continue;
                var raw = PlayerTokenText.Base64UrlDecode(x);
                if (raw.Length != 32 || PlayerTokenText.Base64UrlEncode(raw) != x) continue;
                keys[kid] = new Ed25519PlayerTokenKey(raw);
            }
            return keys;
        }

        private static bool Is(JObject o, string name, string value)
        {
            return PlayerTokenText.IsString(o[name], out var s) && s == value;
        }

        /// <summary>
        /// How long an answer may be used without fetching again, in ms, from its Cache-Control and Age: max-age minus
        /// Age; 0 for no-store / no-cache; <paramref name="fallbackMs"/> when the answer names no lifetime. Read as
        /// JavaScript reads it (Node's freshnessMs, line for line).
        /// </summary>
        internal static double FreshnessMs(string cacheControl, string age, double fallbackMs)
        {
            if (cacheControl == null || PlayerTokenText.JsTrim(cacheControl).Length == 0) return fallbackMs;
            var directives = cacheControl.ToLowerInvariant().Split(',');
            for (var i = 0; i < directives.Length; i++) directives[i] = PlayerTokenText.JsTrim(directives[i]);
            foreach (var d in directives)
                if (d == "no-store" || d == "no-cache" || d.StartsWith("no-cache=", StringComparison.Ordinal)) return 0;
            string maxAge = null;
            foreach (var d in directives)
            {
                if (d.StartsWith("max-age=", StringComparison.Ordinal))
                {
                    maxAge = d;
                    break;
                }
            }
            if (maxAge == null) return fallbackMs;
            // .replace(/^"|"$/g, ""): one quote off each end.
            var value = maxAge.Substring("max-age=".Length);
            if (value.StartsWith("\"", StringComparison.Ordinal)) value = value.Substring(1);
            if (value.EndsWith("\"", StringComparison.Ordinal)) value = value.Substring(0, value.Length - 1);
            var seconds = PlayerTokenText.JsStringToNumber(value);
            if (double.IsNaN(seconds) || double.IsInfinity(seconds) || seconds < 0) return 0;
            double ageSeconds = 0;
            if (age != null)
            {
                var trimmed = PlayerTokenText.JsTrim(age);
                if (trimmed.Length > 0 && IsAsciiDigits(trimmed)) ageSeconds = PlayerTokenText.JsStringToNumber(trimmed);
            }
            return Math.Max(0, seconds - ageSeconds) * 1000;
        }

        private static bool IsAsciiDigits(string s)
        {
            foreach (var c in s)
                if (c < '0' || c > '9') return false;
            return true;
        }
    }

    /// <summary>Why the key set could not be fetched; the inner exception carries the details.</summary>
    internal sealed class PlayerTokenKeysException : Exception
    {
        internal PlayerTokenKeysException(string message, Exception inner = null) : base(message, inner)
        {
        }
    }

    /// <summary>
    /// The player-token keys, fetched on demand and kept as long as the answer's Cache-Control allows (at least
    /// max(minRefetchIntervalMs, 60 s), at most an hour); fetched again (single-flight, at most once per
    /// minRefetchIntervalMs) when a token names a kid the set does not hold. After a failed fetch, no new fetch for
    /// minRefetchIntervalMs. Node's JwksCache, rule for rule; times are ms since the epoch, as doubles like JavaScript's.
    /// </summary>
    internal sealed class PlayerTokenJwksCache
    {
        internal sealed class CachedSet
        {
            internal readonly Dictionary<string, PlayerTokenKey> Keys;
            internal readonly double FreshUntil;
            internal readonly double StaleUntil;

            internal CachedSet(Dictionary<string, PlayerTokenKey> keys, double freshUntil, double staleUntil)
            {
                Keys = keys;
                FreshUntil = freshUntil;
                StaleUntil = staleUntil;
            }

            internal PlayerTokenKey Get(string kid) => Keys.TryGetValue(kid, out var key) ? key : null;
        }

        private readonly string _url;
        private readonly ISvHttpTransport _transport;
        private readonly string _userAgent;
        private readonly int _timeoutMs;
        private readonly double _minRefetchIntervalMs;
        private readonly double _staleIfErrorMs;
        private readonly double _fallbackMaxAgeMs;
        private readonly Func<double> _now;

        /// <summary>One fetch in flight, shared by every caller that waits for it.</summary>
        private sealed class Fetch
        {
            internal readonly TaskCompletionSource<CachedSet> Completion =
                new TaskCompletionSource<CachedSet>(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>When it started (ms since the epoch, by the verifier's clock).</summary>
            internal double StartedAt;

            /// <summary>
            /// A caller past the set's lifetime waits for it, so its failure starts the no-fetch interval (Node sets
            /// lastFailure in that caller's catch; a failed refetch for an unknown kid alone does not set it).
            /// </summary>
            internal bool RecordsFailure;
        }

        // Everything below is read and written under _gate only. Deciding to fetch (the interval checks) and starting
        // the fetch happen in one locked step, as they do in Node's single thread: callers that saw the same last fetch
        // or failure cannot each start one.
        private readonly object _gate = new object();
        private CachedSet _cached;
        private Fetch _inflight;
        private double _lastFetchStart = double.NegativeInfinity;
        private double _lastFailure = double.NegativeInfinity;

        internal PlayerTokenJwksCache(string url, ISvHttpTransport transport, string userAgent, int timeoutMs, double minRefetchIntervalMs,
            double staleIfErrorMs, double fallbackMaxAgeMs, Func<double> now)
        {
            _url = url;
            _transport = transport;
            _userAgent = userAgent;
            _timeoutMs = timeoutMs;
            _minRefetchIntervalMs = minRefetchIntervalMs;
            _staleIfErrorMs = staleIfErrorMs;
            _fallbackMaxAgeMs = fallbackMaxAgeMs;
            _now = now;
        }

        /// <summary>
        /// The key of <paramref name="kid"/>, or null when the (refreshed) set has none. Throws
        /// <see cref="PlayerTokenKeysException"/> when no usable set exists; <see cref="OperationCanceledException"/> when
        /// <paramref name="cancellationToken"/> fires (the shared fetch goes on for the others).
        /// </summary>
        internal async Task<PlayerTokenKey> KeyForAsync(string kid, CancellationToken cancellationToken)
        {
            var now = _now();
            bool fresh;
            Fetch started;
            Task<CachedSet> wait;
            lock (_gate)
            {
                var cached = _cached;
                fresh = cached != null && now < cached.FreshUntil;
                if (fresh)
                {
                    var key = cached.Get(kid);
                    if (key != null) return key;
                    if (now - _lastFetchStart < _minRefetchIntervalMs) return null;
                    wait = StartOrJoinLocked(now, false, out started);
                }
                else
                {
                    // Past its lifetime (or never fetched): fetch again, unless a fetch failed a moment ago. Then the old
                    // set serves while it may, else the failure stands without another fetch (no fetch per verification
                    // while the API is down).
                    if (now - _lastFailure < _minRefetchIntervalMs)
                    {
                        if (cached != null && now < cached.StaleUntil) return cached.Get(kid);
                        throw new PlayerTokenKeysException("the player token keys could not be fetched a moment ago; not trying again yet");
                    }
                    wait = StartOrJoinLocked(now, true, out started);
                }
            }
            if (started != null) _ = Drive(started);

            // A failed refetch for an unknown kid in a fresh set fails this verification (keys_unavailable), as in Node.
            if (fresh) return (await Await(wait, cancellationToken).ConfigureAwait(false)).Get(kid);
            try
            {
                return (await Await(wait, cancellationToken).ConfigureAwait(false)).Get(kid);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // This caller gave up waiting: not a failed fetch.
                throw;
            }
            catch (Exception)
            {
                // The failure time was recorded when the fetch failed (Drive), together with clearing it.
                var failedAt = _now();
                CachedSet stale;
                lock (_gate) stale = _cached;
                if (stale != null && failedAt < stale.StaleUntil) return stale.Get(kid);
                throw;
            }
        }

        /// <summary>Fetches the set now (joining a fetch already under way). Its failure does not start the no-fetch interval.</summary>
        internal Task<CachedSet> Refresh()
        {
            Task<CachedSet> wait;
            Fetch started;
            var now = _now();
            lock (_gate) wait = StartOrJoinLocked(now, false, out started);
            if (started != null) _ = Drive(started);
            return wait;
        }

        /// <summary>
        /// Under _gate: joins the fetch under way, or claims a new one (started at <paramref name="now"/>) that the caller
        /// must run with <see cref="Drive"/> once it has left the lock. (The clock is read before the lock: no caller code
        /// runs under it.)
        /// </summary>
        private Task<CachedSet> StartOrJoinLocked(double now, bool recordsFailure, out Fetch started)
        {
            if (_inflight != null)
            {
                if (recordsFailure) _inflight.RecordsFailure = true;
                started = null;
                return _inflight.Completion.Task;
            }
            _lastFetchStart = now;
            started = new Fetch { RecordsFailure = recordsFailure, StartedAt = now };
            _inflight = started;
            return started.Completion.Task;
        }

        private async Task Drive(Fetch fetch)
        {
            try
            {
                var set = await FetchSetAsync().ConfigureAwait(false);
                lock (_gate)
                    if (_inflight == fetch) _inflight = null;
                fetch.Completion.TrySetResult(set);
            }
            catch (Exception e)
            {
                // Nothing here may throw before the fetch is cleared and its waiters answered: a throw would leave it
                // in flight and every later caller waiting on it forever. A clock that throws counts the failure from
                // when the fetch started instead.
                double failedAt;
                try
                {
                    failedAt = _now();
                }
                catch (Exception)
                {
                    failedAt = fetch.StartedAt;
                }
                lock (_gate)
                {
                    if (_inflight == fetch) _inflight = null;
                    // In the same step as clearing the fetch, so no caller can start another before the failure counts.
                    if (fetch.RecordsFailure) _lastFailure = failedAt;
                }
                fetch.Completion.TrySetException(e);
            }
        }

        /// <summary>Waits for <paramref name="task"/>, or gives up when <paramref name="cancellationToken"/> fires.</summary>
        private static async Task<T> Await<T>(Task<T> task, CancellationToken cancellationToken)
        {
            if (!cancellationToken.CanBeCanceled || task.IsCompleted) return await task.ConfigureAwait(false);
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false) != task)
                {
                    // Observed, so a failure after this caller left is never an unobserved task exception.
                    _ = task.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                    throw new OperationCanceledException(cancellationToken);
                }
            }
            return await task.ConfigureAwait(false);
        }

        private async Task<CachedSet> FetchSetAsync()
        {
            var request = new SvHttpRequest { Method = "GET", Url = _url, Timeout = TimeSpan.FromMilliseconds(_timeoutMs) };
            request.Headers["Accept"] = "application/json";
            request.Headers["Cache-Control"] = "no-cache";
            if (_userAgent != null) request.Headers["User-Agent"] = _userAgent;
            // The keys route is public: never a key or a player's token, whatever a transport might add by default.
            request.Headers.Remove("X-API-Key");
            request.Headers.Remove("Authorization");

            SvHttpResponse res;
            using (var timeout = new CancellationTokenSource())
            {
                timeout.CancelAfter(_timeoutMs);
                try
                {
                    res = await _transport.SendAsync(request, timeout.Token).ConfigureAwait(false);
                    if (res == null) throw new InvalidOperationException("the transport answered nothing");
                }
                catch (Exception e)
                {
                    throw new PlayerTokenKeysException("could not fetch the player token keys: " + e.Message, e);
                }
            }
            var text = res.Body ?? "";
            // Never followed: keys from wherever a redirect points would be trusted to sign player tokens. A transport
            // must hand a 3xx back as an answer (UnityWebRequestTransport does: redirectLimit 0).
            if (res.Status != 200)
            {
                var code = "";
                try
                {
                    if (PlayerTokenText.ParseJson(text) is JObject body && PlayerTokenText.IsString(body["error"], out var error)) code = " " + error;
                }
                catch (FormatException)
                {
                    // not JSON
                }
                var redirect = res.Status >= 300 && res.Status < 400 ? " (a redirect, which is never followed)" : "";
                throw new PlayerTokenKeysException("the player token keys answered HTTP " + res.Status + code + redirect);
            }
            Dictionary<string, PlayerTokenKey> keys;
            try
            {
                keys = PlayerTokenJwks.Import(PlayerTokenText.ParseJson(text));
            }
            catch (Exception e)
            {
                throw new PlayerTokenKeysException("the player token keys answer is not a JWKS", e);
            }
            var fetchedAt = _now();
            // Kept at least max(minRefetchIntervalMs, 60 s), even for no-store (else every verification would fetch),
            // and at most an hour (a key SplatterVault stops publishing is not trusted much longer, whatever the answer said).
            var floor = Math.Max(_minRefetchIntervalMs, PlayerTokenJwks.MinKeysLifetimeMs);
            var named = PlayerTokenJwks.FreshnessMs(res.GetHeader("Cache-Control"), res.GetHeader("Age"), _fallbackMaxAgeMs);
            var lifetime = Math.Min(Math.Max(named, floor), PlayerTokenJwks.MaxKeysLifetimeMs);
            var set = new CachedSet(keys, fetchedAt + lifetime, fetchedAt + lifetime + _staleIfErrorMs);
            lock (_gate) _cached = set;
            return set;
        }
    }
}
