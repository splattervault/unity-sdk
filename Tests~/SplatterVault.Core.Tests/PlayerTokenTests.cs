using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;

namespace SplatterVault.Core.Tests
{
    /// <summary>A key made in the test (BigInteger signer), with its kid and JWK as the API publishes them.</summary>
    internal sealed class TestKey
    {
        private static int _counter;

        public Ed25519Reference.Key Key;
        public string X;
        public string Kid;

        public JObject Jwk => new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["x"] = X, ["kid"] = Kid, ["alg"] = "EdDSA", ["use"] = "sig" };

        /// <summary>A fresh key (seeded, so runs repeat); kid = first 8 bytes of SHA-256("sv player token kid v1\n" || key).</summary>
        public static TestKey Make()
        {
            var n = Interlocked.Increment(ref _counter);
            using (var sha = SHA256.Create())
            {
                var key = Ed25519Reference.KeyFromSeed(sha.ComputeHash(Encoding.UTF8.GetBytes("player token test key " + n)));
                var kid = sha.ComputeHash(Encoding.ASCII.GetBytes("sv player token kid v1\n").Concat(key.PublicKey).ToArray());
                return new TestKey { Key = key, X = PlayerTokenText.Base64UrlEncode(key.PublicKey), Kid = Ed25519Reference.ToHex(kid.Take(8).ToArray()) };
            }
        }

        /// <summary>This key's signing secret under another key's kid (a forgery).</summary>
        public TestKey WithKid(string kid) => new TestKey { Key = Key, X = X, Kid = kid };
    }

    /// <summary>What a test token says (the Node helper's TokenInput). A null in Claims removes a claim; JSON null is JValue.CreateNull().</summary>
    internal sealed class TokenInput
    {
        public int? Game;
        public bool OrgSet;
        public int? Org;
        public string[] Amr;
        public string App;
        public long? Iat;
        public long? Exp;
        public Dictionary<string, JToken> Claims = new Dictionary<string, JToken>();
        public Dictionary<string, JToken> Header = new Dictionary<string, JToken>();
    }

    internal static class PlayerTokens
    {
        public const string PlayerId = "8f14e45f-ceea-467f-a8f1-2a0e3f5b1c9d";

        private static readonly RandomNumberGenerator Rng = RandomNumberGenerator.Create();

        private static string B64(JObject o) => PlayerTokenText.Base64UrlEncode(Encoding.UTF8.GetBytes(o.ToString(Formatting.None)));

        /// <summary>A player token as the API issues it: org game 42 of organization 7 by default, issued at nowSeconds.</summary>
        public static string Sign(TestKey key, long nowSeconds, TokenInput input = null)
        {
            input = input ?? new TokenInput();
            var game = input.Game ?? 42;
            int? org = input.OrgSet ? input.Org : 7;
            var amr = input.Amr ?? new[] { "steam" };
            var claims = new JObject
            {
                ["iss"] = "splattervault",
                ["aud"] = "sv-player:" + game,
                ["sub"] = PlayerId,
                ["scope"] = org == null ? "game:" + game : "org:" + org,
                ["game"] = game,
                ["gk"] = "my-game",
                ["org"] = org == null ? JValue.CreateNull() : new JValue(org.Value),
                ["amr"] = new JArray(amr.Cast<object>().ToArray())
            };
            if (input.App != null) claims["app"] = input.App;
            else if (amr.Length == 0 || amr[0] != "studio") claims["app"] = "480";
            var iat = input.Iat ?? nowSeconds;
            claims["iat"] = iat;
            claims["exp"] = input.Exp ?? iat + 3600;
            var jti = new byte[16];
            Rng.GetBytes(jti);
            claims["jti"] = PlayerTokenText.Base64UrlEncode(jti);
            foreach (var kv in input.Claims)
            {
                if (kv.Value == null) claims.Remove(kv.Key);
                else claims[kv.Key] = kv.Value;
            }
            var header = new JObject { ["alg"] = "EdDSA", ["typ"] = "JWT", ["kid"] = key.Kid };
            foreach (var kv in input.Header) header[kv.Key] = kv.Value;
            return SignParts(key, B64(header), B64(claims));
        }

        public static string SignParts(TestKey key, string h, string p)
        {
            var sig = Ed25519Reference.Sign(key.Key, Encoding.ASCII.GetBytes(h + "." + p));
            return h + "." + p + "." + PlayerTokenText.Base64UrlEncode(sig);
        }

        public static TokenInput Claim(string name, JToken value)
        {
            var t = new TokenInput();
            t.Claims[name] = value;
            return t;
        }

        public static TokenInput Header(string name, JToken value)
        {
            var t = new TokenInput();
            t.Header[name] = value;
            return t;
        }
    }

    [TestClass]
    public class PlayerTokenTests
    {
        private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-11-15T01:00:00.000Z");
        private static readonly long S0 = T0.ToUnixTimeSeconds();
        private const string Base = FakeTransport.Base;

        private static Func<SvHttpRequest, Task<SvHttpResponse>> Jwks(IEnumerable<TestKey> keys, string cacheControl = "private, max-age=300", params (string, string)[] extra)
        {
            var body = new JObject { ["keys"] = new JArray(keys.Select(k => (object)k.Jwk).ToArray()) };
            var headers = new List<(string, string)> { ("Cache-Control", cacheControl) };
            headers.AddRange(extra);
            return r => Task.FromResult(Http.Json(200, body, headers.ToArray()));
        }

        private static Func<SvHttpRequest, Task<SvHttpResponse>> Jwks(params TestKey[] keys) => Jwks(keys, "private, max-age=300");

        private static readonly Func<SvHttpRequest, Task<SvHttpResponse>> NetworkDown = r => Http.NetworkFailure();

        private sealed class Setup
        {
            public PlayerTokenVerifier Verifier;
            public FakeTransport Transport;
            public DateTimeOffset Now = T0;
            public void Advance(long ms) => Now = Now.AddMilliseconds(ms);
            public List<SvHttpRequest> Calls => Transport.Requests;
        }

        private static Setup Make(IList<Func<SvHttpRequest, Task<SvHttpResponse>>> steps, Action<PlayerTokenVerifierOptions> configure = null)
        {
            var setup = new Setup { Transport = new FakeTransport() };
            var index = 0;
            setup.Transport.Handler = r => steps[Math.Min(Interlocked.Increment(ref index) - 1, steps.Count - 1)](r);
            var options = new PlayerTokenVerifierOptions { BaseUrl = Base, Transport = setup.Transport, GameId = 42, Clock = () => setup.Now };
            configure?.Invoke(options);
            setup.Verifier = new PlayerTokenVerifier(options);
            return setup;
        }

        private static Setup Make(params Func<SvHttpRequest, Task<SvHttpResponse>>[] steps) => Make(steps.ToList());

        private static async Task<PlayerTokenException> Refusal(Task task)
        {
            try
            {
                await task;
            }
            catch (PlayerTokenException e)
            {
                return e;
            }
            Assert.Fail("expected a refusal");
            return null;
        }

        private static void IsRefusal(PlayerTokenException e, string code, string reason, string message = null)
        {
            Assert.AreEqual(code, e.Code, e.Message);
            Assert.AreEqual(reason, e.Reason, e.Message);
            if (message != null) Assert.AreEqual(message, e.Message);
        }

        // ---- verifying a player token (Node: describe "verifying a player token") ----

        [TestMethod]
        public async Task AcceptsATokenTheApiIssuedForThisGame_AndAnswersItsClaims()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            var claims = await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0));
            Assert.AreEqual("splattervault", claims.Iss);
            Assert.AreEqual("sv-player:42", claims.Aud);
            Assert.AreEqual(PlayerTokens.PlayerId, claims.Sub);
            Assert.AreEqual(42, claims.Game);
            Assert.AreEqual(7, claims.Org);
            Assert.AreEqual("org:7", claims.Scope);
            CollectionAssert.AreEqual(new[] { "steam" }, claims.Amr.ToArray());
            Assert.AreEqual("480", claims.App);
            Assert.AreEqual("my-game", claims.Gk);
            Assert.AreEqual(S0, claims.Iat);
            Assert.AreEqual(S0 + 3600, claims.Exp);
            Assert.AreEqual(22, claims.Jti.Length);
            Assert.AreEqual(PlayerTokens.PlayerId, (string)claims.Raw["sub"]);

            Assert.AreEqual(1, s.Calls.Count);
            var call = s.Calls[0];
            Assert.AreEqual(Base + "/player-auth/keys", call.Url);
            Assert.AreEqual("GET", call.Method);
            Assert.IsFalse(call.Headers.ContainsKey("X-API-Key"), "the keys route is public: never an API key");
            Assert.IsFalse(call.Headers.ContainsKey("Authorization"));
            Assert.AreEqual("application/json", call.Headers["Accept"]);
            Assert.AreEqual("no-cache", call.Headers["Cache-Control"]);
            Assert.IsNull(call.Body);
            Assert.AreEqual(TimeSpan.FromSeconds(10), call.Timeout);
        }

        [TestMethod]
        public async Task AcceptsAPersonalGamesToken_AndAStudioSignInWithNoApp()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            var personal = await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { OrgSet = true, Org = null }));
            Assert.IsNull(personal.Org);
            Assert.AreEqual("game:42", personal.Scope);
            var studio = await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Amr = new[] { "studio" } }));
            Assert.IsNull(studio.App);
            Assert.IsFalse(studio.Raw.ContainsKey("app"));
        }

        [TestMethod]
        public async Task AcceptsASignInMethodAddedAfterThisSdk_StillOneMethod()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            var epic = await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Amr = new[] { "epic" } }));
            CollectionAssert.AreEqual(new[] { "epic" }, epic.Amr.ToArray());
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Amr = new[] { "steam", "meta" } }))), "token_invalid", "claims");
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Amr = new string[0] }))), "token_invalid", "claims");
        }

        [TestMethod]
        public async Task RefusesAnotherGamesToken_EvenOfTheSameStudioAndPlayer()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            var token = PlayerTokens.Sign(key, S0, new TokenInput { Game = 43 });
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(token)), "token_invalid", "audience", "the token is for another game");
            Assert.AreEqual(43, (await s.Verifier.VerifyAsync(token, new[] { 42, 43 })).Game);
            Assert.AreEqual(43, (await s.Verifier.VerifyAsync(token, 43)).Game);
        }

        [TestMethod]
        public async Task RefusesAnAudThatDoesNotNameTheTokensGame()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, PlayerTokens.Claim("aud", "sv-player:41")))), "token_invalid", "claims");
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, PlayerTokens.Claim("aud", new JArray("sv-player:42"))))), "token_invalid", "issuer");
        }

        [TestMethod]
        public async Task ChecksExpWithA30SecondTolerance_TokenExpiredOnlyAfterIt()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(new[] { key }, "private, max-age=86400"));
            var token = PlayerTokens.Sign(key, S0);
            s.Advance((3600 + 30) * 1000);
            Assert.AreEqual(PlayerTokens.PlayerId, (await s.Verifier.VerifyAsync(token)).Sub);
            s.Advance(1000);
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(token)), "token_expired", "expired", "Token expired");
        }

        [TestMethod]
        public async Task RefusesATokenIssuedInTheFutureBeyondTheTolerance()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Iat = S0 + 30 }));
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Iat = S0 + 31 }))), "token_invalid", "not_yet_valid");
        }

        [TestMethod]
        public async Task RefusesAnyNbf_AsTheApiDoes()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, PlayerTokens.Claim("nbf", S0 - 10)))), "token_invalid", "claims", "player tokens carry no nbf");
        }

        [TestMethod]
        public async Task RefusesLifetimesTheApiNeverIssues()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Exp = S0 + 3601 }))), "token_invalid", "lifetime");
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Exp = S0 }))), "token_invalid", "lifetime");
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, PlayerTokens.Claim("exp", (S0 + 60).ToString())))), "token_invalid", "claims");
        }

        [TestMethod]
        public async Task RefusesAWrongIssuerAndMalformedClaims()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            var cases = new List<Dictionary<string, JToken>>
            {
                new Dictionary<string, JToken> { ["iss"] = "evil" },
                new Dictionary<string, JToken> { ["sub"] = PlayerTokens.PlayerId.ToUpperInvariant() },
                new Dictionary<string, JToken> { ["sub"] = "not-a-uuid" },
                new Dictionary<string, JToken> { ["scope"] = "org:8" },
                new Dictionary<string, JToken> { ["scope"] = "team:7" },
                new Dictionary<string, JToken> { ["org"] = 0, ["scope"] = "org:0" },
                new Dictionary<string, JToken> { ["game"] = 0, ["aud"] = "sv-player:0" },
                new Dictionary<string, JToken> { ["gk"] = new string('x', 256) },
                new Dictionary<string, JToken> { ["jti"] = "short" },
                new Dictionary<string, JToken> { ["jti"] = null },
                new Dictionary<string, JToken> { ["amr"] = "steam" },
            };
            foreach (var claims in cases)
            {
                var input = new TokenInput { Claims = claims };
                var e = await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, input)));
                Assert.AreEqual("token_invalid", e.Code, string.Join(",", claims.Keys));
            }
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { Amr = new[] { "studio" }, App = "1" }))), "token_invalid", "claims");
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, new TokenInput { App = "has space" }))), "token_invalid", "claims");
        }

        [TestMethod]
        public async Task RefusesBadHeaders_AlgTypCritJkuJwkX5uKid()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            var headers = new List<(string, JToken)>
            {
                ("alg", "none"), ("alg", "HS256"), ("alg", "ES256"), ("typ", "at+jwt"), ("crit", new JArray("exp")),
                ("jku", "https://evil"), ("jwk", key.Jwk), ("x5u", "https://evil"), ("kid", "ABCDEF0123456789"), ("kid", 7)
            };
            foreach (var (name, value) in headers)
            {
                var e = await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0, PlayerTokens.Header(name, value))));
                Assert.AreEqual("header", e.Reason, name + "=" + value);
            }
        }

        [TestMethod]
        public async Task RefusesAForgedOrTamperedSignature()
        {
            var key = TestKey.Make();
            var other = TestKey.Make();
            var s = Make(Jwks(key));
            var token = PlayerTokens.Sign(key, S0);
            var parts = token.Split('.');
            var (h, p, sig) = (parts[0], parts[1], parts[2]);
            // Another key's signature under this key's kid.
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(other.WithKid(key.Kid), S0))), "token_invalid", "signature", "the signature does not verify");
            // Changed claims.
            var claims = JObject.Parse(Encoding.UTF8.GetString(PlayerTokenText.Base64UrlDecode(p)));
            claims["sub"] = "11111111-1111-4111-8111-111111111111";
            var tampered = h + "." + PlayerTokenText.Base64UrlEncode(Encoding.UTF8.GetBytes(claims.ToString(Formatting.None))) + "." + sig;
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(tampered)), "token_invalid", "signature");
            // A non-canonical signature encoding (an extra character) and a short one.
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(h + "." + p + "." + sig + "A")), "token_invalid", "signature", "the signature is malformed");
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(h + "." + p + "." + sig.Substring(0, 40))), "token_invalid", "signature");
        }

        [TestMethod]
        public async Task RejectsSPlusLTwinToken()
        {
            // The same token with S + L: Node and the API (OpenSSL) refuse it; so must this.
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            var token = PlayerTokens.Sign(key, S0);
            await s.Verifier.VerifyAsync(token);
            var parts = token.Split('.');
            var sig = PlayerTokenText.Base64UrlDecode(parts[2]);
            var twinS = Ed25519Reference.FromLe(sig, 32, 32) + Ed25519Reference.L;
            Array.Copy(Ed25519Reference.ToLe(twinS), 0, sig, 32, 32);
            var twin = parts[0] + "." + parts[1] + "." + PlayerTokenText.Base64UrlEncode(sig);
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(twin)), "token_invalid", "signature", "the signature does not verify");
        }

        [TestMethod]
        public async Task RefusesThingsThatAreNotTokens()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(key));
            foreach (var t in new[] { "", "a.b", "a.b.c.d", "a.b.c=", "a+b.c.d", new string('x', 2049), null })
            {
                var e = await Refusal(s.Verifier.VerifyAsync(t));
                Assert.IsTrue(e.Reason == "malformed" || e.Reason == "header", (t ?? "null") + ": " + e.Reason);
            }
            Assert.AreEqual(0, s.Calls.Count);
        }

        [TestMethod]
        public async Task NeedsAGameId()
        {
            var key = TestKey.Make();
            var transport = new FakeTransport { Handler = Jwks(key) };
            var v = new PlayerTokenVerifier(new PlayerTokenVerifierOptions { BaseUrl = Base, Transport = transport, Clock = () => T0 });
            var e = await Assert.ThrowsExceptionAsync<ArgumentException>(() => v.VerifyAsync(PlayerTokens.Sign(key, S0)));
            StringAssert.Contains(e.Message, "gameId is required");
            e = await Assert.ThrowsExceptionAsync<ArgumentException>(() => v.VerifyAsync(PlayerTokens.Sign(key, S0), new int[0]));
            StringAssert.Contains(e.Message, "gameId is required");
            e = Assert.ThrowsException<ArgumentException>(() => new PlayerTokenVerifier(new PlayerTokenVerifierOptions { GameId = -1, Transport = transport }));
            StringAssert.Contains(e.Message, "positive integer");
            e = await Assert.ThrowsExceptionAsync<ArgumentException>(() => v.VerifyAsync(PlayerTokens.Sign(key, S0), 0));
            StringAssert.Contains(e.Message, "positive integer");
            Assert.ThrowsException<ArgumentException>(() => new PlayerTokenVerifier(new PlayerTokenVerifierOptions { GameIds = new int[0], Transport = transport }));
            Assert.ThrowsException<ArgumentException>(() => new PlayerTokenVerifier(new PlayerTokenVerifierOptions { GameId = 1, GameIds = new[] { 2 }, Transport = transport }));
            Assert.AreEqual(0, transport.Requests.Count);
        }

        // ---- the key set (Node: describe "the key set (JWKS)") ----

        [TestMethod]
        public async Task IsFetchedOnce_AndKeptForItsCacheControlMaxAge()
        {
            var key = TestKey.Make();
            var s = Make(Jwks(new[] { key }, "private, max-age=300"));
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0));
            s.Advance(299_000);
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0 + 299));
            Assert.AreEqual(1, s.Calls.Count);
            s.Advance(1_000);
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0 + 300));
            Assert.AreEqual(2, s.Calls.Count);
        }

        [TestMethod]
        public async Task TakesAgeOffMaxAge_ANoStoreAnswerIsStillKeptForThe60SecondFloor()
        {
            Assert.AreEqual(200_000d, PlayerTokenJwks.FreshnessMs("private, max-age=300", "100", 60_000));
            Assert.AreEqual(0d, PlayerTokenJwks.FreshnessMs("max-age=300", "400", 60_000));
            Assert.AreEqual(0d, PlayerTokenJwks.FreshnessMs("no-store", null, 60_000));
            Assert.AreEqual(0d, PlayerTokenJwks.FreshnessMs("no-cache, max-age=300", null, 60_000));
            Assert.AreEqual(60_000d, PlayerTokenJwks.FreshnessMs(null, null, 60_000));
            Assert.AreEqual(60_000d, PlayerTokenJwks.FreshnessMs("private", null, 60_000));
            Assert.AreEqual(0d, PlayerTokenJwks.FreshnessMs("max-age=abc", null, 60_000));

            var key = TestKey.Make();
            var s = Make(Jwks(new[] { key }, "no-store"));
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0));
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0));
            Assert.AreEqual(1, s.Calls.Count);
            s.Advance(60_000);
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0 + 60));
            Assert.AreEqual(2, s.Calls.Count);
        }

        [TestMethod]
        public void FreshnessFollowsJavaScriptsReadingOfTheHeaders()
        {
            // Number("") is 0, quotes are stripped once each side, Number() trims and reads hex, Age must be digits.
            Assert.AreEqual(0d, PlayerTokenJwks.FreshnessMs("max-age=", null, 60_000));
            Assert.AreEqual(300_000d, PlayerTokenJwks.FreshnessMs("max-age=\"300\"", null, 60_000));
            Assert.AreEqual(16_000d, PlayerTokenJwks.FreshnessMs("max-age=0x10", null, 60_000));
            Assert.AreEqual(0d, PlayerTokenJwks.FreshnessMs("max-age=-5", null, 60_000));
            Assert.AreEqual(0d, PlayerTokenJwks.FreshnessMs("max-age=Infinity", null, 60_000));
            Assert.AreEqual(1_500d, PlayerTokenJwks.FreshnessMs("max-age=1.5", null, 60_000));
            Assert.AreEqual(300_000d, PlayerTokenJwks.FreshnessMs("max-age=300", "1.5", 60_000));
            Assert.AreEqual(300_000d, PlayerTokenJwks.FreshnessMs("max-age=300", "\u0661", 60_000), "an Arabic-Indic digit is not \\d in JavaScript");
            Assert.AreEqual(290_000d, PlayerTokenJwks.FreshnessMs("MAX-AGE=300", " 10 ", 60_000));
            Assert.AreEqual(60_000d, PlayerTokenJwks.FreshnessMs("max-age = 300", null, 60_000));
            Assert.AreEqual(60_000d, PlayerTokenJwks.FreshnessMs(" \t", null, 60_000));
            Assert.AreEqual(0d, PlayerTokenJwks.FreshnessMs("public, no-cache=\"set-cookie\"", null, 60_000));
            Assert.AreEqual(300_000d, PlayerTokenJwks.FreshnessMs("max-age=300, max-age=10", null, 60_000), "the first max-age");
            Assert.AreEqual(300_000d, PlayerTokenJwks.FreshnessMs("\uFEFFmax-age=300", null, 60_000), "JavaScript's trim removes a BOM");
        }

        [TestMethod]
        public async Task FetchesAgainWhenATokenNamesAnUnknownKid_AtMostOncePerMinRefetchInterval()
        {
            var oldKey = TestKey.Make();
            var newKey = TestKey.Make();
            var s = Make(Jwks(oldKey), Jwks(newKey, oldKey), Jwks(newKey, oldKey));
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(oldKey, S0));
            s.Advance(10_000);
            // The new key signs before this verifier's cache expired: one refetch, then it verifies.
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(newKey, S0 + 10));
            Assert.AreEqual(2, s.Calls.Count);
            // A forged kid right after: no refetch storm.
            var stranger = TestKey.Make();
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(stranger, S0 + 10))), "token_invalid", "unknown_kid", "the token names a key SplatterVault does not publish");
            Assert.AreEqual(2, s.Calls.Count);
            s.Advance(10_000);
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(stranger, S0 + 20))), "token_invalid", "unknown_kid");
            Assert.AreEqual(3, s.Calls.Count);
        }

        [TestMethod]
        public async Task SharesOneFetchBetweenConcurrentVerifications()
        {
            var key = TestKey.Make();
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var s = Make(async r =>
            {
                await gate.Task;
                return await Jwks(key)(r);
            });
            var token = PlayerTokens.Sign(key, S0);
            var all = Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => s.Verifier.VerifyAsync(token))));
            await Task.Delay(50);
            gate.SetResult(true);
            Assert.AreEqual(20, (await all).Length);
            Assert.AreEqual(1, s.Calls.Count);
        }

        [TestMethod]
        public async Task AnswersKeysUnavailableWhenTheKeysCannotBeFetched()
        {
            var key = TestKey.Make();
            var off = Make(r => Task.FromResult(Http.Error(503, "player_sign_in_disabled", "Player sign-in is off.")));
            var e = await Refusal(off.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0)));
            IsRefusal(e, "keys_unavailable", "keys", "the player token keys answered HTTP 503 player_sign_in_disabled; the token could not be checked");

            var down = Make(NetworkDown);
            e = await Refusal(down.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0)));
            IsRefusal(e, "keys_unavailable", "keys", "could not fetch the player token keys: connection reset; the token could not be checked");
            Assert.IsNotNull(e.InnerException);
            Assert.IsInstanceOfType(e.InnerException.InnerException, typeof(SvTransportException));

            var junk = Make(r => Task.FromResult(new SvHttpResponse(200, "<html>")));
            IsRefusal(await Refusal(junk.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0))), "keys_unavailable", "keys", "the player token keys answer is not a JWKS; the token could not be checked");
        }

        [TestMethod]
        public async Task ARedirectIsAnErrorAndIsNeverFollowed()
        {
            var key = TestKey.Make();
            var s = Make(r => Task.FromResult(new SvHttpResponse(302, "", new Dictionary<string, string> { ["Location"] = "https://evil.test/keys" })));
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0))), "keys_unavailable", "keys",
                "the player token keys answered HTTP 302 (a redirect, which is never followed); the token could not be checked");
            Assert.AreEqual(1, s.Calls.Count);
            Assert.AreEqual(Base + "/player-auth/keys", s.Calls[0].Url);
        }

        [TestMethod]
        public async Task KeepsUsingTheExpiredSetForStaleIfErrorSecondsWhenARefetchFails_ThenRefuses()
        {
            var key = TestKey.Make();
            var s = Make(new List<Func<SvHttpRequest, Task<SvHttpResponse>>> { Jwks(new[] { key }, "max-age=300"), NetworkDown }, o => o.StaleIfErrorSeconds = 600);
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0));
            s.Advance(301_000);
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0 + 301));
            Assert.AreEqual(2, s.Calls.Count);
            // Right after a failure the old set serves without another fetch.
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0 + 301));
            Assert.AreEqual(2, s.Calls.Count);
            s.Advance(600_000);
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0 + 901))), "keys_unavailable", "keys");
        }

        [TestMethod]
        public async Task StaleIfErrorSecondsZero_RefusesAsSoonAsTheRefetchFails()
        {
            var key = TestKey.Make();
            var s = Make(new List<Func<SvHttpRequest, Task<SvHttpResponse>>> { Jwks(new[] { key }, "max-age=60"), NetworkDown }, o => o.StaleIfErrorSeconds = 0);
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0));
            s.Advance(61_000);
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0 + 61))), "keys_unavailable", "keys");
        }

        [TestMethod]
        public async Task AfterAFailedFetchNoFetchForMinRefetchInterval_ThenItTriesAgain()
        {
            var key = TestKey.Make();
            var s = Make(NetworkDown, Jwks(key));
            IsRefusal(await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0))), "keys_unavailable", "keys");
            var e = await Refusal(s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0)));
            IsRefusal(e, "keys_unavailable", "keys", "the player token keys could not be fetched a moment ago; not trying again yet; the token could not be checked");
            Assert.AreEqual(1, s.Calls.Count);
            s.Advance(10_000);
            await s.Verifier.VerifyAsync(PlayerTokens.Sign(key, S0 + 10));
            Assert.AreEqual(2, s.Calls.Count);
        }

        [TestMethod]
        public void SkipsKeysItCannotUse_InsteadOfFailingTheSet()
        {
            var key = TestKey.Make();
            var keys = PlayerTokenJwks.Import(new JObject
            {
                ["keys"] = new JArray(
                    new JObject { ["kty"] = "RSA", ["kid"] = "0000000000000000", ["n"] = "x", ["e"] = "AQAB" },
                    new JObject { ["kty"] = "OKP", ["crv"] = "X25519", ["kid"] = "1111111111111111", ["x"] = key.X },
                    new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["kid"] = "short", ["x"] = key.X },
                    new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["kid"] = "2222222222222222", ["x"] = "too-short" },
                    new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["kid"] = "3333333333333333", ["x"] = key.X, ["alg"] = "ES256" },
                    // Also skipped (Node's rules): use other than sig, alg null, kid with a newline, x not canonical, x 44 chars, not an object.
                    new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["kid"] = "4444444444444444", ["x"] = key.X, ["use"] = "enc" },
                    new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["kid"] = "5555555555555555", ["x"] = key.X, ["alg"] = null },
                    new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["kid"] = "666666666666666\n", ["x"] = key.X },
                    new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["kid"] = "7777777777777777", ["x"] = NonCanonical(key.X) },
                    new JObject { ["kty"] = "OKP", ["crv"] = "Ed25519", ["kid"] = "8888888888888888", ["x"] = key.X + "A" },
                    "not a key",
                    key.Jwk)
            });
            CollectionAssert.AreEqual(new[] { key.Kid }, keys.Keys.ToArray());
            var e = Assert.ThrowsException<FormatException>(() => PlayerTokenJwks.Import(new JObject()));
            StringAssert.Contains(e.Message, "no keys");
            Assert.ThrowsException<FormatException>(() => PlayerTokenJwks.Import(JValue.CreateNull()));
            Assert.ThrowsException<FormatException>(() => PlayerTokenJwks.Import(new JArray()));
        }

        /// <summary>The same 32 bytes with the last character's 2 unused bits set (decodes the same, encodes differently).</summary>
        private static string NonCanonical(string x)
        {
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
            var last = alphabet.IndexOf(x[x.Length - 1]);
            return x.Substring(0, x.Length - 1) + alphabet[(last & ~3) | 1];
        }

        [TestMethod]
        public async Task CanVerifyFullyOfflineAgainstASavedKeySet()
        {
            var key = TestKey.Make();
            var v = new PlayerTokenVerifier(new PlayerTokenVerifierOptions
            {
                Keys = new JObject { ["keys"] = new JArray(key.Jwk) }.ToString(),
                GameId = 42,
                Clock = () => T0
            });
            Assert.AreEqual(PlayerTokens.PlayerId, (await v.VerifyAsync(PlayerTokens.Sign(key, S0))).Sub);
            IsRefusal(await Refusal(v.VerifyAsync(PlayerTokens.Sign(TestKey.Make(), S0))), "token_invalid", "unknown_kid");
            Assert.ThrowsException<ArgumentException>(() => new PlayerTokenVerifier(new PlayerTokenVerifierOptions { Keys = "{}" }));
            Assert.ThrowsException<ArgumentException>(() => new PlayerTokenVerifier(new PlayerTokenVerifierOptions { Keys = "not json" }));
        }

        // ---- beyond the Node tests ----

        [TestMethod]
        public async Task MatchesTheNodeSdkOnEveryFixtureCase()
        {
            // Fixtures/player-token-cases.json: tokens signed by OpenSSL and judged by the Node SDK 0.8.0's own
            // PlayerTokenVerifier (fixed keys, fixed clock). Same verdict, same code, reason and message, same claims.
            // Read as JSON.parse reads it: Newtonsoft would turn a date-like gk into a DateTime and a lone surrogate
            // escape into U+FFFD, and Node's values are neither.
            var fixture = (JObject)PlayerTokenText.ParseJson(Ed25519Tests.Fixture("player-token-cases.json"));
            var keys = fixture["jwks"].ToString(Formatting.None);
            var cases = (JArray)fixture["cases"];
            Assert.IsTrue(cases.Count >= 130);
            foreach (var c in cases)
            {
                var name = (string)c["name"];
                var now = DateTimeOffset.FromUnixTimeMilliseconds((long)c["nowMs"]);
                var v = new PlayerTokenVerifier(new PlayerTokenVerifierOptions { Keys = keys, Clock = () => now });
                var games = c["gameIds"].Select(g => (int)g).ToArray();
                PlayerTokenClaims claims = null;
                PlayerTokenException refusal = null;
                try
                {
                    claims = await v.VerifyAsync((string)c["token"], games);
                }
                catch (PlayerTokenException e)
                {
                    refusal = e;
                }
                if ((bool)c["ok"])
                {
                    Assert.IsNull(refusal, name + ": refused " + refusal?.Code + "/" + refusal?.Reason + " " + refusal?.Message);
                    var node = (JObject)c["claims"];
                    Assert.AreEqual((string)node["iss"], claims.Iss, name);
                    Assert.AreEqual((string)node["aud"], claims.Aud, name);
                    Assert.AreEqual((string)node["sub"], claims.Sub, name);
                    Assert.AreEqual((string)node["scope"], claims.Scope, name);
                    Assert.AreEqual((int)node["game"], claims.Game, name);
                    Assert.AreEqual((string)node["gk"], claims.Gk, name);
                    Assert.AreEqual(node["org"].Type == JTokenType.Null ? (int?)null : (int)node["org"], claims.Org, name);
                    CollectionAssert.AreEqual(node["amr"].Select(a => (string)a).ToArray(), claims.Amr.ToArray(), name);
                    Assert.AreEqual(node.ContainsKey("app") ? (string)node["app"] : null, claims.App, name);
                    Assert.AreEqual((long)node["iat"], claims.Iat, name);
                    Assert.AreEqual((long)node["exp"], claims.Exp, name);
                    Assert.AreEqual((string)node["jti"], claims.Jti, name);
                    if (node.ContainsKey("extra")) Assert.IsTrue(JToken.DeepEquals(node["extra"], claims.Raw["extra"]), name);
                }
                else
                {
                    Assert.IsNotNull(refusal, name + ": accepted, Node refuses with " + c["code"] + "/" + c["reason"]);
                    Assert.AreEqual((string)c["code"], refusal.Code, name);
                    Assert.AreEqual((string)c["reason"], refusal.Reason, name);
                    Assert.AreEqual((string)c["message"], refusal.Message, name);
                }
            }
        }

        [TestMethod]
        public void OptionsAreCheckedWhenTheVerifierIsMade()
        {
            var t = new FakeTransport();
            PlayerTokenVerifier Make(Action<PlayerTokenVerifierOptions> f)
            {
                var o = new PlayerTokenVerifierOptions { Transport = t };
                f(o);
                return new PlayerTokenVerifier(o);
            }
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.ClockToleranceSeconds = double.NaN));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.ClockToleranceSeconds = -1));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.ClockToleranceSeconds = 301));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.MaxLifetimeSeconds = 0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.MaxLifetimeSeconds = 3601));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.TimeoutMs = 0));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.MinRefetchIntervalMs = -1));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.MinRefetchIntervalMs = 3_600_001));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.StaleIfErrorSeconds = double.PositiveInfinity));
            Assert.ThrowsException<ArgumentOutOfRangeException>(() => Make(o => o.StaleIfErrorSeconds = 3601));
            Assert.ThrowsException<ArgumentException>(() => Make(o => o.BaseUrl = "http://api.example.com/rest"));
            Assert.ThrowsException<ArgumentException>(() => Make(o => o.BaseUrl = "https://user:pw@api.example.com/rest"));
            Assert.ThrowsException<ArgumentException>(() => Make(o => o.BaseUrl = "https://api.example.com/rest?x=1"));
            Assert.ThrowsException<ArgumentException>(() => Make(o => o.BaseUrl = "https://api.example.com/rest#f"));
            Assert.ThrowsException<ArgumentException>(() => Make(o => o.BaseUrl = "ftp://api.example.com/rest"));
            Assert.ThrowsException<ArgumentException>(() => Make(o => o.BaseUrl = "not a url"));
            Assert.ThrowsException<ArgumentException>(() => Make(o => o.JwksUrl = "http://api.example.com/keys"));
            Assert.ThrowsException<ArgumentException>(() => Make(o => o.UserAgent = "bad\r\nX-API-Key: leaked"));
            // Allowed: loopback http, the development override, the limits themselves.
            Make(o => o.BaseUrl = "http://localhost:3000/rest");
            Make(o => o.BaseUrl = "http://127.0.0.1/rest");
            Make(o => o.BaseUrl = "http://[::1]:8080/rest");
            Make(o => { o.BaseUrl = "http://dev.example.com/rest"; o.DangerouslyAllowInsecureHttp = true; });
            Make(o => { o.ClockToleranceSeconds = 0; o.MaxLifetimeSeconds = 1; o.TimeoutMs = int.MaxValue; o.MinRefetchIntervalMs = 0; o.StaleIfErrorSeconds = 3600; });
            Make(o => { o.ClockToleranceSeconds = 300; o.MaxLifetimeSeconds = 3600; o.MinRefetchIntervalMs = 3_600_000; o.StaleIfErrorSeconds = 0; });
        }

        [TestMethod]
        public async Task FetchesFromJwksUrlOrTheTrimmedBaseUrl_WithTheTimeoutAndUserAgentAsked()
        {
            var key = TestKey.Make();
            var t = new FakeTransport { Handler = Jwks(key) };
            await new PlayerTokenVerifier(new PlayerTokenVerifierOptions { BaseUrl = Base + "//", Transport = t, GameId = 42, Clock = () => T0, TimeoutMs = 2500, UserAgent = "my-server/1.0" })
                .VerifyAsync(PlayerTokens.Sign(key, S0));
            Assert.AreEqual(Base + "/player-auth/keys", t.Requests[0].Url);
            Assert.AreEqual(TimeSpan.FromMilliseconds(2500), t.Requests[0].Timeout);
            Assert.AreEqual("my-server/1.0", t.Requests[0].Headers["User-Agent"]);
            await new PlayerTokenVerifier(new PlayerTokenVerifierOptions { JwksUrl = "https://keys.test/jwks.json", Transport = t, GameId = 42, Clock = () => T0 })
                .VerifyAsync(PlayerTokens.Sign(key, S0));
            Assert.AreEqual("https://keys.test/jwks.json", t.Requests[1].Url);
            Assert.IsFalse(t.Requests[1].Headers.ContainsKey("User-Agent"), "no User-Agent unless asked: the transport's own is used");
        }

        [TestMethod]
        public async Task ACallerThatGivesUpDoesNotCancelTheSharedFetch()
        {
            var key = TestKey.Make();
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var s = Make(async r =>
            {
                await gate.Task;
                return await Jwks(key)(r);
            });
            var token = PlayerTokens.Sign(key, S0);
            using (var cts = new CancellationTokenSource())
            {
                var first = s.Verifier.VerifyAsync(token, cancellationToken: cts.Token);
                var second = s.Verifier.VerifyAsync(token);
                cts.Cancel();
                await Assert.ThrowsExceptionAsync<OperationCanceledException>(() => first);
                gate.SetResult(true);
                Assert.AreEqual(42, (await second).Game);
                Assert.AreEqual(1, s.Calls.Count);
            }
            // The keys it fetched are kept: no new fetch, no failure recorded.
            await s.Verifier.VerifyAsync(token);
            Assert.AreEqual(1, s.Calls.Count);
        }

        /// <summary>
        /// Runs <paramref name="threads"/> verifications on their own threads, each held at its first clock read (the
        /// cache's, before it looks at the last fetch) until all have made it: they all see the same cache state.
        /// </summary>
        private static async Task<List<object>> RaceAsync(PlayerTokenVerifier verifier, string token, int threads, Action<Func<bool>> arm)
        {
            var barrier = new Barrier(threads);
            var arrivals = 0;
            arm(() =>
            {
                if (Interlocked.Increment(ref arrivals) > threads) return false;
                barrier.SignalAndWait();
                return true;
            });
            var runs = Enumerable.Range(0, threads).Select(_ => Task.Factory.StartNew(() =>
            {
                try
                {
                    return (object)verifier.VerifyAsync(token).GetAwaiter().GetResult();
                }
                catch (PlayerTokenException e)
                {
                    return e;
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
            var results = (await Task.WhenAll(runs)).ToList();
            arm(null);
            barrier.Dispose();
            return results;
        }

        [TestMethod]
        public async Task ConcurrentUnknownKids_StartAtMostOneFetchPerInterval()
        {
            // Callers that all saw the same last fetch must not each start one: the interval check and the start of the
            // fetch are one step. The transport answers at once, so a finished fetch cannot simply be joined.
            const int threads = 16;
            var key = TestKey.Make();
            var stranger = TestKey.Make();
            var now = T0;
            Func<bool> hold = null;
            var transport = new FakeTransport { Handler = Jwks(key) };
            var v = new PlayerTokenVerifier(new PlayerTokenVerifierOptions
            {
                BaseUrl = Base, Transport = transport, GameId = 42,
                Clock = () =>
                {
                    Volatile.Read(ref hold)?.Invoke();
                    return now;
                }
            });
            await v.VerifyAsync(PlayerTokens.Sign(key, S0));
            Assert.AreEqual(1, transport.Requests.Count);
            var strangerToken = PlayerTokens.Sign(stranger, S0);
            for (var round = 1; round <= 40; round++)
            {
                now = now.AddMilliseconds(10_000); // a refetch is allowed again
                var results = await RaceAsync(v, strangerToken, threads, h => Volatile.Write(ref hold, h));
                Assert.IsTrue(results.All(r => r is PlayerTokenException e && e.Reason == "unknown_kid"), "round " + round);
                Assert.AreEqual(1 + round, transport.Requests.Count, "round " + round + ": one fetch per interval");
            }
        }

        [TestMethod]
        public async Task ConcurrentCallersPastTheSetsLifetime_StartAtMostOneFailingFetchPerInterval()
        {
            // The same for the fetch after the set expired: one failed fetch starts the no-fetch interval for everyone.
            const int threads = 16;
            var key = TestKey.Make();
            var now = T0;
            Func<bool> hold = null;
            var index = 0;
            var steps = new List<Func<SvHttpRequest, Task<SvHttpResponse>>> { Jwks(new[] { key }, "max-age=60"), NetworkDown };
            var transport = new FakeTransport { Handler = r => steps[Math.Min(Interlocked.Increment(ref index) - 1, steps.Count - 1)](r) };
            var v = new PlayerTokenVerifier(new PlayerTokenVerifierOptions
            {
                BaseUrl = Base, Transport = transport, GameId = 42,
                Clock = () =>
                {
                    Volatile.Read(ref hold)?.Invoke();
                    return now;
                }
            });
            var token = PlayerTokens.Sign(key, S0);
            await v.VerifyAsync(token);
            now = now.AddMilliseconds(51_000);
            for (var round = 1; round <= 6; round++)
            {
                now = now.AddMilliseconds(10_000); // past the set's lifetime, and past the last failure's interval
                var results = await RaceAsync(v, token, threads, h => Volatile.Write(ref hold, h));
                Assert.IsTrue(results.All(r => r is PlayerTokenClaims), "round " + round + ": the stale set serves");
                Assert.AreEqual(1 + round, transport.Requests.Count, "round " + round + ": one failed fetch per interval");
            }
        }

        [TestMethod]
        public async Task AClockThatThrowsWhenAFetchFails_LeavesNoFetchStuck()
        {
            // The fetch fails and the clock throws as the failure time is read: the fetch must still be cleared and its
            // waiters answered, else every later verification waits on it forever.
            var key = TestKey.Make();
            var now = T0;
            var throwOnce = 0;
            var index = 0;
            var steps = new List<Func<SvHttpRequest, Task<SvHttpResponse>>>
            {
                r =>
                {
                    Volatile.Write(ref throwOnce, 1); // the next clock read (recording the failure) throws
                    return Http.NetworkFailure();
                },
                Jwks(key)
            };
            var transport = new FakeTransport { Handler = r => steps[Math.Min(Interlocked.Increment(ref index) - 1, steps.Count - 1)](r) };
            var v = new PlayerTokenVerifier(new PlayerTokenVerifierOptions
            {
                BaseUrl = Base, Transport = transport, GameId = 42,
                Clock = () =>
                {
                    if (Interlocked.Exchange(ref throwOnce, 0) == 1) throw new InvalidOperationException("clock failed");
                    return now;
                }
            });
            var token = PlayerTokens.Sign(key, S0);

            async Task<object> Within(Task<PlayerTokenClaims> task)
            {
                var done = await Task.WhenAny(task, Task.Delay(5000));
                Assert.AreSame(task, done, "a verification hung on a fetch that never finished");
                try
                {
                    return await task;
                }
                catch (PlayerTokenException e)
                {
                    return e;
                }
            }

            IsRefusal((PlayerTokenException)await Within(v.VerifyAsync(token)), "keys_unavailable", "keys",
                "could not fetch the player token keys: connection reset; the token could not be checked");
            // The failure still counts (from when the fetch started): no new fetch right away.
            IsRefusal((PlayerTokenException)await Within(v.VerifyAsync(token)), "keys_unavailable", "keys");
            Assert.AreEqual(1, transport.Requests.Count);
            now = now.AddMilliseconds(10_000);
            Assert.IsInstanceOfType(await Within(v.VerifyAsync(token)), typeof(PlayerTokenClaims));
            Assert.AreEqual(2, transport.Requests.Count);
        }

        [TestMethod]
        public async Task VerifyAsyncCallShapesCompile_NullMeansTheOptionsGames()
        {
            // Compile-level: every documented shape resolves to one overload, a literal null included.
            var key = TestKey.Make();
            var v = new PlayerTokenVerifier(new PlayerTokenVerifierOptions { Keys = new JObject { ["keys"] = new JArray(key.Jwk) }.ToString(), GameId = 42, Clock = () => T0 });
            var token = PlayerTokens.Sign(key, S0);
            using (var cts = new CancellationTokenSource())
            {
                Assert.AreEqual(42, (await v.VerifyAsync(token)).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, null)).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, null, cts.Token)).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, cancellationToken: cts.Token)).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, 42)).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, 42, cts.Token)).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, gameId: 42)).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, new[] { 42, 43 })).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, new List<int> { 42 }, cts.Token)).Game);
                Assert.AreEqual(42, (await v.VerifyAsync(token, gameIds: new[] { 42 })).Game);
                IReadOnlyList<int> none = null;
                Assert.AreEqual(42, (await v.VerifyAsync(token, none)).Game);
                IsRefusal(await Refusal(v.VerifyAsync(token, 43)), "token_invalid", "audience");
            }
        }

        [TestMethod]
        public void JsonIsReadAsJsonParseReadsIt()
        {
            Assert.AreEqual(1L, (long)PlayerTokenText.ParseJson(" \t\r\n{\"a\":1}\n")["a"]);
            Assert.AreEqual("last", (string)PlayerTokenText.ParseJson("{\"a\":\"first\",\"a\":\"last\"}")["a"]);
            Assert.AreEqual(42d, (double)PlayerTokenText.ParseJson("4.2e1"));
            Assert.IsTrue(double.IsPositiveInfinity((double)PlayerTokenText.ParseJson("1e400")));
            Assert.AreEqual(9007199254740993L, (long)PlayerTokenText.ParseJson("9007199254740993"));
            Assert.AreEqual("\ud800", (string)PlayerTokenText.ParseJson("\"\\ud800\""));
            var deep = new string('[', 5000) + new string(']', 5000);
            Assert.IsInstanceOfType(PlayerTokenText.ParseJson(deep), typeof(JArray), "no recursion: any depth");
            foreach (var bad in new[] { "", " ", "{", "{\"a\":1,}", "[1,]", "{'a':1}", "{a:1}", "01", "1.", ".5", "-", "+1", "NaN", "Infinity",
                "\"\t\"", "\"\\x\"", "\"\\u12\"", "{} //", "{}/**/", "\uFEFF{}", "\u00a0{}", "[1 2]", "{\"a\" 1}", "tru", "nul", "true false", "\"abc", new string('[', 10) })
                Assert.ThrowsException<FormatException>(() => PlayerTokenText.ParseJson(bad), bad);
        }

        [TestMethod]
        public void Base64UrlDecodesAsNodesBuffer()
        {
            // Node: Buffer.from(s, "base64url"); a lone last character gives nothing, leftover bits are dropped.
            Assert.AreEqual("", Ed25519Reference.ToHex(PlayerTokenText.Base64UrlDecode("Q")));
            Assert.AreEqual("41", Ed25519Reference.ToHex(PlayerTokenText.Base64UrlDecode("QQ")));
            Assert.AreEqual("41", Ed25519Reference.ToHex(PlayerTokenText.Base64UrlDecode("QR")));
            Assert.AreEqual("4142", Ed25519Reference.ToHex(PlayerTokenText.Base64UrlDecode("QUJ")));
            Assert.AreEqual("414243", Ed25519Reference.ToHex(PlayerTokenText.Base64UrlDecode("QUJDR")));
            Assert.AreEqual("41424344", Ed25519Reference.ToHex(PlayerTokenText.Base64UrlDecode("QUJDRB")));
            Assert.AreEqual("fbff", Ed25519Reference.ToHex(PlayerTokenText.Base64UrlDecode("-_8")));
        }
    }
}
