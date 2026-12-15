using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;
using SplatterVault.Players;

namespace SplatterVault
{
    /// <summary>How a <see cref="PlayerTokenVerifier"/> is set up. Every number is checked when the verifier is made.</summary>
    public sealed class PlayerTokenVerifierOptions
    {
        /// <summary>The game whose player tokens to accept (the token's aud must be sv-player:&lt;game id&gt;). Or set <see cref="GameIds"/>, or name the game per verify.</summary>
        public int? GameId { get; set; }

        /// <summary>The games whose player tokens to accept, when there are several. Not together with <see cref="GameId"/>.</summary>
        public IReadOnlyList<int> GameIds { get; set; }

        /// <summary>
        /// The API, /rest included (default https://splattervault.com/rest); the keys are at &lt;BaseUrl&gt;/player-auth/keys.
        /// https only (http for localhost, 127.x.x.x and [::1]); no user name, query or fragment; redirects are never followed.
        /// </summary>
        public string BaseUrl { get; set; } = PlayerTokenVerifier.DefaultBaseUrl;

        /// <summary>The key set's URL, if not under <see cref="BaseUrl"/> (same rules).</summary>
        public string JwksUrl { get; set; }

        /// <summary>A fixed key set: the JSON text of a saved GET /player-auth/keys answer. Nothing is ever fetched.</summary>
        public string Keys { get; set; }

        /// <summary>The HTTP transport for fetching the keys (default: the platform's, UnityWebRequest in a Unity player).</summary>
        public ISvHttpTransport Transport { get; set; }

        /// <summary>How long fetching the keys may take, 1 to 2147483647 ms (default 10,000).</summary>
        public int TimeoutMs { get; set; } = 10000;

        /// <summary>Clock tolerance for iat and exp, 0 to 300 s (default 30, as the API).</summary>
        public double ClockToleranceSeconds { get; set; } = PlayerTokenVerifier.PlayerTokenClockSkewSeconds;

        /// <summary>The longest exp - iat accepted, 1 to 3600 s (default 3600, as the API issues them).</summary>
        public int MaxLifetimeSeconds { get; set; } = PlayerTokenVerifier.PlayerTokenMaxLifetimeSeconds;

        /// <summary>The shortest time between two key fetches caused by an unknown kid or a failed fetch, 0 to 3,600,000 ms (default 10,000).</summary>
        public int MinRefetchIntervalMs { get; set; } = 10000;

        /// <summary>
        /// How long past its lifetime the last key set may still be used while fetching a new one fails, 0 to 3600 s
        /// (default 300: the API's five-minute key-cache guidance). 0 refuses every token (keys_unavailable) as soon as
        /// a fetch fails after the set expired.
        /// </summary>
        public double StaleIfErrorSeconds { get; set; } = PlayerTokenVerifier.DefaultStaleIfErrorSeconds;

        /// <summary>Your clock (default: the system clock).</summary>
        public Func<DateTimeOffset> Clock { get; set; }

        /// <summary>Sent as User-Agent when fetching the keys (default: none, the transport's own).</summary>
        public string UserAgent { get; set; }

        /// <summary>
        /// DEVELOPMENT ONLY: allows a plain-http <see cref="BaseUrl"/> / <see cref="JwksUrl"/> on a host other than
        /// localhost / 127.x.x.x / [::1]. Keys fetched over plain http can be replaced on the way (anyone in between could
        /// then mint player tokens your server accepts): for a development server you trust only.
        /// </summary>
        public bool DangerouslyAllowInsecureHttp { get; set; }
    }

    /// <summary>What a verified player token says. Only SplatterVault can have signed it. Names are the token's claim names.</summary>
    public sealed class PlayerTokenClaims
    {
        internal PlayerTokenClaims(JObject raw, string aud, string sub, string scope, int game, string gk, int? org, string amr, string app,
            long iat, long exp, string jti)
        {
            Raw = raw;
            Aud = aud;
            Sub = sub;
            Scope = scope;
            Game = game;
            Gk = gk;
            Org = org;
            Amr = new List<string> { amr }.AsReadOnly();
            App = app;
            Iat = iat;
            Exp = exp;
            Jti = jti;
        }

        /// <summary>Always "splattervault".</summary>
        public string Iss => PlayerTokenVerifier.PlayerTokenIssuer;

        /// <summary>"sv-player:&lt;game id&gt;": the game the token is for.</summary>
        public string Aud { get; }

        /// <summary>The player's SplatterVault id (uuid): the same player in every game of your organization.</summary>
        public string Sub { get; }

        /// <summary>Whose players: "org:&lt;organization id&gt;", or "game:&lt;game id&gt;" for a personal game.</summary>
        public string Scope { get; }

        /// <summary>The game id the token was issued for.</summary>
        public int Game { get; }

        /// <summary>The game's key when issued ("" when it had none).</summary>
        public string Gk { get; }

        /// <summary>The game's organization, null for a personal game.</summary>
        public int? Org { get; }

        /// <summary>
        /// How the player signed in: exactly one method (xsolla, meta, steam, studio, playfab, supabase, email, device,
        /// splattervault today; a method added later is accepted too).
        /// </summary>
        public IReadOnlyList<string> Amr { get; }

        /// <summary>The platform app the sign-in proof was checked against (Xsolla project, Meta or Steam app); null for studio.</summary>
        public string App { get; }

        /// <summary>Issued at (seconds since the epoch).</summary>
        public long Iat { get; }

        /// <summary>Expires at (seconds since the epoch): about an hour after <see cref="Iat"/>.</summary>
        public long Exp { get; }

        /// <summary>The token's unique id.</summary>
        public string Jti { get; }

        /// <summary>All the token's claims as JSON, any others included.</summary>
        public JObject Raw { get; }
    }

    /// <summary>
    /// A player token that was not accepted. <see cref="Code"/>: token_invalid (not a genuine, well-formed token for
    /// this game), token_expired (a genuine token past its exp plus the clock tolerance: the player signs in or
    /// refreshes again) or keys_unavailable (the public keys could not be fetched, so the token could not be checked:
    /// try again shortly). <see cref="Reason"/> says which check refused it, for your logs; never show it to players.
    /// </summary>
    public sealed class PlayerTokenException : Exception
    {
        /// <summary>Not a genuine, well-formed token for this game.</summary>
        public const string TokenInvalidCode = "token_invalid";

        /// <summary>A genuine token past its exp (plus the clock tolerance).</summary>
        public const string TokenExpiredCode = "token_expired";

        /// <summary>The public keys could not be fetched: try again shortly.</summary>
        public const string KeysUnavailableCode = "keys_unavailable";

        internal PlayerTokenException(string code, string reason, string message, Exception inner = null) : base(message, inner)
        {
            Code = code;
            Reason = reason;
        }

        /// <summary>token_invalid, token_expired or keys_unavailable.</summary>
        public string Code { get; }

        /// <summary>
        /// Which check refused the token: malformed, header, unknown_kid, signature, issuer, claims, lifetime,
        /// not_yet_valid, audience (another game's token), expired, keys.
        /// </summary>
        public string Reason { get; }
    }

    /// <summary>
    /// Verifies SplatterVault player tokens offline, against the public keys from GET /player-auth/keys (Ed25519,
    /// fetched when needed, no API key, kept as long as the answer's Cache-Control allows; fetched again when a token
    /// names an unknown key). Use one verifier for the life of your server. The same checks, codes and caching as the
    /// Node SDK's PlayerTokenVerifier (0.8.0).
    /// <para>It checks what the API itself checks (the signature, iss, the claims' shapes, aud = sv-player:&lt;game&gt;,
    /// iat and exp with a 30-second tolerance, no nbf) and that the token is for one of your games. Two differences
    /// from the API: a sign-in method (amr) added later is accepted; and offline it cannot know what happened after the
    /// token was issued (a player erased since, a game moved to another owner still verifies until the token expires,
    /// within the hour). Where that matters, ask the API.</para>
    /// <para>For a server or a host deciding whether to admit another player; verifying your own token in a game client
    /// protects nothing. Await it: never block Unity's main thread on the task (.Result / .Wait()), the key fetch needs it.</para>
    /// </summary>
    public sealed class PlayerTokenVerifier
    {
        /// <summary>The default API base URL.</summary>
        public const string DefaultBaseUrl = "https://splattervault.com/rest";

        /// <summary>Every player token's issuer.</summary>
        public const string PlayerTokenIssuer = "splattervault";

        /// <summary>Every player token's audience is this prefix and the game id: sv-player:42.</summary>
        public const string PlayerTokenAudiencePrefix = "sv-player:";

        /// <summary>The longest lifetime (exp - iat) of a player token the API issues.</summary>
        public const int PlayerTokenMaxLifetimeSeconds = 3600;

        /// <summary>The clock skew the API allows when it checks a player token, and this verifier's default.</summary>
        public const int PlayerTokenClockSkewSeconds = 30;

        /// <summary>How long an expired key set may still serve while fetching a new one fails (the API's 5-minute guidance).</summary>
        public const int DefaultStaleIfErrorSeconds = 300;

        private const int PlayerTokenMaxLength = 2048;
        private const int MaxGameKeyLength = 255;

        private readonly IReadOnlyList<int> _games;
        private readonly double _skew;
        private readonly int _maxLifetime;
        private readonly Func<DateTimeOffset> _clock;
        private readonly Dictionary<string, PlayerTokenKey> _fixedKeys;
        private readonly PlayerTokenJwksCache _cache;

        /// <summary>A verifier; options are checked here (out-of-range numbers, URLs, a missing transport throw).</summary>
        public PlayerTokenVerifier(PlayerTokenVerifierOptions options = null)
        {
            options = options ?? new PlayerTokenVerifierOptions();
            if (options.GameId.HasValue && options.GameIds != null)
                throw new ArgumentException("Set GameId or GameIds, not both.", nameof(options));
            if (options.GameId.HasValue) _games = GameList(new[] { options.GameId.Value });
            else if (options.GameIds != null) _games = GameList(options.GameIds);

            // Checked here: a NaN tolerance or lifetime would switch the expiry and lifetime checks off.
            _skew = NumberInRange(options.ClockToleranceSeconds, "ClockToleranceSeconds", 0, 300);
            _maxLifetime = IntInRange(options.MaxLifetimeSeconds, "MaxLifetimeSeconds", 1, 3600);
            _clock = options.Clock ?? (() => DateTimeOffset.UtcNow);
            var timeoutMs = IntInRange(options.TimeoutMs, "TimeoutMs", 1, int.MaxValue);
            var minRefetchIntervalMs = IntInRange(options.MinRefetchIntervalMs, "MinRefetchIntervalMs", 0, 3600000);
            var staleIfErrorSeconds = NumberInRange(options.StaleIfErrorSeconds, "StaleIfErrorSeconds", 0, 3600);

            if (options.Keys != null)
            {
                try
                {
                    _fixedKeys = PlayerTokenJwks.Import(PlayerTokenText.ParseJson(options.Keys));
                }
                catch (FormatException e)
                {
                    throw new ArgumentException("Keys must be the JSON text of a GET /player-auth/keys answer (" + e.Message + ").", nameof(options), e);
                }
                return;
            }

            var transport = options.Transport;
            if (transport == null)
            {
                if (SvPlayersDefaults.UnsupportedPlatformMessage != null)
                    throw new PlatformNotSupportedException(SvPlayersDefaults.UnsupportedPlatformMessage + " Pass a saved key set in PlayerTokenVerifierOptions.Keys instead.");
                transport = SvPlayersDefaults.TransportFactory?.Invoke();
                if (transport == null)
                    throw new InvalidOperationException(
                        "No HTTP transport. In Unity the SplatterVault.Runtime assembly registers one when the game starts; " +
                        "elsewhere set PlayerTokenVerifierOptions.Transport (or Keys).");
            }
            if (options.UserAgent != null)
                foreach (var c in options.UserAgent)
                    if (c < '\x20' || c == '\x7f')
                        throw new ArgumentException("UserAgent must not hold control characters.", nameof(options));

            var insecure = options.DangerouslyAllowInsecureHttp;
            var url = options.JwksUrl != null
                ? CheckServiceUrl(options.JwksUrl, "JwksUrl", insecure)
                : CheckServiceUrl(options.BaseUrl ?? DefaultBaseUrl, "BaseUrl", insecure) + "/player-auth/keys";
            _cache = new PlayerTokenJwksCache(url, transport, options.UserAgent, timeoutMs, minRefetchIntervalMs,
                staleIfErrorSeconds * 1000, 60000, NowMs);
        }

        private double NowMs() => _clock().ToUnixTimeMilliseconds();

        /// <summary>
        /// The claims of a valid player token for game <paramref name="gameId"/>; throws
        /// <see cref="PlayerTokenException"/> otherwise. claims.Sub is the player's id.
        /// </summary>
        /// <exception cref="ArgumentException">A game id that is not a positive number (a programming error).</exception>
        public Task<PlayerTokenClaims> VerifyAsync(string token, int gameId, CancellationToken cancellationToken = default)
        {
            return VerifyCoreAsync(token, new[] { gameId }, cancellationToken);
        }

        /// <summary>
        /// The claims of a valid player token for one of <paramref name="gameIds"/> (omitted or null: the options' games);
        /// throws <see cref="PlayerTokenException"/> otherwise. claims.Sub is the player's id.
        /// </summary>
        /// <exception cref="ArgumentException">No game named, or a game id that is not a positive number (a programming error).</exception>
        public Task<PlayerTokenClaims> VerifyAsync(string token, IReadOnlyList<int> gameIds = null, CancellationToken cancellationToken = default)
        {
            return VerifyCoreAsync(token, gameIds, cancellationToken);
        }

        private static PlayerTokenException Invalid(string reason, string message)
        {
            return new PlayerTokenException(PlayerTokenException.TokenInvalidCode, reason, message);
        }

        private async Task<PlayerTokenClaims> VerifyCoreAsync(string token, IReadOnlyList<int> gameIds, CancellationToken cancellationToken)
        {
            var games = gameIds != null ? GameList(gameIds) : _games ?? GameList(null);
            if (token == null || token.Length == 0 || token.Length > PlayerTokenMaxLength) throw Invalid("malformed", "not a player token");
            var parts = token.Split('.');
            if (parts.Length != 3) throw Invalid("malformed", "not a player token");
            foreach (var part in parts)
                if (!PlayerTokenText.IsBase64Url(part)) throw Invalid("malformed", "not a player token");
            string h = parts[0], p = parts[1], s = parts[2];

            var header = PlayerTokenText.DecodeJsonPart(h);
            if (header == null || !IsString(header, "alg", "EdDSA")) throw Invalid("header", "the token is not signed with EdDSA");
            if (header.ContainsKey("typ") && !IsString(header, "typ", "JWT")) throw Invalid("header", "the token's typ is not JWT");
            if (header.ContainsKey("crit") || header.ContainsKey("jku") || header.ContainsKey("jwk") || header.ContainsKey("x5u"))
                throw Invalid("header", "the token's header names keys or extensions it may not");
            if (!PlayerTokenText.IsString(header["kid"], out var kid) || !PlayerTokenText.IsKid(kid)) throw Invalid("header", "the token names no valid kid");
            var alg = (string)header["alg"];

            var key = await KeyForAsync(kid, cancellationToken).ConfigureAwait(false);
            if (key == null) throw Invalid("unknown_kid", "the token names a key SplatterVault does not publish");

            var signature = PlayerTokenText.Base64UrlDecode(s);
            if (signature.Length != 64 || PlayerTokenText.Base64UrlEncode(signature) != s) throw Invalid("signature", "the signature is malformed");
            bool ok;
            try
            {
                // The key's kind decides the algorithm, and it must be the one the header names.
                ok = key.Alg == alg && key.Verify(Encoding.ASCII.GetBytes(h + "." + p), signature);
            }
            catch (Exception)
            {
                ok = false;
            }
            if (!ok) throw Invalid("signature", "the signature does not verify");

            var claims = PlayerTokenText.DecodeJsonPart(p);
            if (claims == null) throw Invalid("claims", "the claims are not a JSON object");
            if (!IsString(claims, "iss", PlayerTokenIssuer) || !PlayerTokenText.IsString(claims["aud"], out var aud)) throw Invalid("issuer", "not a SplatterVault player token");
            if (claims.ContainsKey("nbf")) throw Invalid("claims", "player tokens carry no nbf");
            if (!PlayerTokenText.TryGetNumber(claims["iat"], out var iat) || !PlayerTokenText.IsSafeInteger(iat) ||
                !PlayerTokenText.TryGetNumber(claims["exp"], out var exp) || !PlayerTokenText.IsSafeInteger(exp))
                throw Invalid("claims", "iat and exp must be integers");
            if (exp <= iat || exp - iat > _maxLifetime) throw Invalid("lifetime", "the token's lifetime is not one the API issues");
            double nowSeconds = _clock().ToUnixTimeSeconds();
            if (iat > nowSeconds + _skew) throw Invalid("not_yet_valid", "the token was issued in the future (check the server clock)");
            if (!PlayerTokenText.IsString(claims["jti"], out var jti) || !PlayerTokenText.IsJti(jti)) throw Invalid("claims", "the token has no valid jti");
            var problem = ClaimsProblem(claims);
            if (problem != null) throw Invalid("claims", "the token's " + problem + " claim is not valid");
            PlayerTokenText.IsPositiveInt32(claims["game"], out var game);
            if (aud != PlayerTokenAudiencePrefix + game.ToString(CultureInfo.InvariantCulture)) throw Invalid("claims", "aud does not name the token's game");
            var mine = false;
            foreach (var g in games)
                if (g == game) mine = true;
            if (!mine) throw Invalid("audience", "the token is for another game");
            if (nowSeconds > exp + _skew) throw new PlayerTokenException(PlayerTokenException.TokenExpiredCode, "expired", "Token expired");

            int? org = PlayerTokenText.IsPositiveInt32(claims["org"], out var orgId) ? orgId : (int?)null;
            PlayerTokenText.IsString(claims["sub"], out var sub);
            PlayerTokenText.IsString(claims["scope"], out var scope);
            PlayerTokenText.IsString(claims["gk"], out var gk);
            PlayerTokenText.IsString(claims["amr"][0], out var amr);
            PlayerTokenText.IsString(claims["app"], out var app);
            return new PlayerTokenClaims(claims, aud, sub, scope, game, gk, org, amr, app, (long)iat, (long)exp, jti);
        }

        private async Task<PlayerTokenKey> KeyForAsync(string kid, CancellationToken cancellationToken)
        {
            if (_fixedKeys != null) return _fixedKeys.TryGetValue(kid, out var fixedKey) ? fixedKey : null;
            try
            {
                return await _cache.KeyForAsync(kid, cancellationToken).ConfigureAwait(false);
            }
            catch (PlayerTokenKeysException e)
            {
                throw new PlayerTokenException(PlayerTokenException.KeysUnavailableCode, "keys", e.Message + "; the token could not be checked", e);
            }
        }

        private static bool IsString(JObject o, string name, string value)
        {
            return PlayerTokenText.IsString(o[name], out var s) && s == value;
        }

        /// <summary>Null when the claims hang together as the API issues them, else the first problem (Node's claimsProblem).</summary>
        private static string ClaimsProblem(JObject c)
        {
            if (!PlayerTokenText.IsString(c["sub"], out var sub) || !PlayerTokenText.IsLowerUuid(sub)) return "sub";
            if (!PlayerTokenText.IsString(c["scope"], out var scope) || !PlayerTokenText.TryParseScope(scope, out var kind, out var id) || id > int.MaxValue) return "scope";
            if (!PlayerTokenText.IsPositiveInt32(c["game"], out var game)) return "game";
            if (!PlayerTokenText.IsString(c["gk"], out var gk) || gk.Length > MaxGameKeyLength) return "gk";
            var org = c["org"];
            var orgIsNull = org != null && org.Type == JTokenType.Null;
            var orgId = 0;
            if (!orgIsNull && !PlayerTokenText.IsPositiveInt32(org, out orgId)) return "org";
            if (kind == "org" ? orgIsNull || orgId != id : !orgIsNull || game != id) return "scope/org/game";
            // One sign-in method. Its value is not limited to today's list: a method SplatterVault adds later must not
            // make genuine tokens fail in a server that has not updated this SDK.
            if (!(c["amr"] is JArray amr) || amr.Count != 1 || !PlayerTokenText.IsString(amr[0], out var method) || !PlayerTokenText.IsSignInMethod(method)) return "amr";
            if (c.ContainsKey("app") && (method == "studio" || !PlayerTokenText.IsString(c["app"], out var app) || !PlayerTokenText.IsAppId(app))) return "app";
            return null;
        }

        private static IReadOnlyList<int> GameList(IReadOnlyList<int> list)
        {
            if (list == null || list.Count == 0) throw new ArgumentException("gameId is required: the game (or games) whose player tokens to accept");
            var copy = new int[list.Count];
            for (var i = 0; i < copy.Length; i++)
            {
                if (list[i] <= 0) throw new ArgumentException("gameId must be a positive integer game id");
                copy[i] = list[i];
            }
            return copy;
        }

        private static double NumberInRange(double value, string name, double min, double max)
        {
            if (double.IsNaN(value) || double.IsInfinity(value) || value < min || value > max)
                throw new ArgumentOutOfRangeException(name, value, name + " must be a finite number from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture));
            return value;
        }

        private static int IntInRange(int value, string name, int min, int max)
        {
            if (value < min || value > max)
                throw new ArgumentOutOfRangeException(name, value, name + " must be a whole number from " + min.ToString(CultureInfo.InvariantCulture) + " to " + max.ToString(CultureInfo.InvariantCulture));
            return value;
        }

        /// <summary>
        /// A URL the keys are fetched from, without trailing slashes: absolute, https (http only for localhost,
        /// 127.x.x.x or [::1], or with <paramref name="allowInsecureHttp"/>), no user name or password, no query or fragment.
        /// </summary>
        private static string CheckServiceUrl(string value, string name, bool allowInsecureHttp)
        {
            var trimmed = value.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
                throw new ArgumentException(name + " must be an absolute https URL");
            if (!string.IsNullOrEmpty(uri.UserInfo)) throw new ArgumentException(name + " must not hold a user name or password");
            if (trimmed.IndexOf('?') >= 0 || trimmed.IndexOf('#') >= 0) throw new ArgumentException(name + " must not have a query or a fragment");
            if (uri.Scheme == "http" && !IsLoopbackHost(uri.Host) && !allowInsecureHttp)
                throw new ArgumentException(name + " must use https: plain http is allowed only for loopback hosts (localhost, 127.0.0.1, [::1]), " +
                                            "or with DangerouslyAllowInsecureHttp for a development server you trust");
            return trimmed.TrimEnd('/');
        }

        /// <summary>localhost, 127.x.x.x or [::1] (Node's isLoopbackHost).</summary>
        private static bool IsLoopbackHost(string host)
        {
            var h = host.ToLowerInvariant();
            if (h == "localhost" || h == "[::1]" || h == "::1") return true;
            var octets = h.Split('.');
            if (octets.Length != 4 || octets[0] != "127") return false;
            foreach (var o in octets)
            {
                if (o.Length < 1 || o.Length > 3) return false;
                foreach (var c in o)
                    if (c < '0' || c > '9') return false;
            }
            return true;
        }
    }
}
