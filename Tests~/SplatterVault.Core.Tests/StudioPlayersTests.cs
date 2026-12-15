using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Task 5 of the Node parity work: the studio player calls (<c>client.StudioPlayers</c>, Node <c>sv.players</c>:
    /// signIn, import, erase), the compile guard on the studio calls, and the client's own player-token check
    /// (<see cref="SplatterVaultClient.VerifyPlayerTokenAsync(string, int, System.Threading.CancellationToken)"/>, Node
    /// <c>sv.verifyPlayerToken</c>). Ports the matching cases of Node 0.8.0's test/methods.test.ts, test/retry.test.ts,
    /// test/errors.test.ts and test/playerToken.test.ts, against a fake transport (nothing here calls a server).
    /// </summary>
    [TestClass]
    public class StudioPlayersTests
    {
        private const string Key = "sv_org_test_0123456789abcdef";
        private const string Player = "8f14e45f-ceea-467f-a8f1-2a0e3f5b1c9d";
        private const string Guard = "UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO";

        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly SplatterVaultClient Client;

            public Rig(Action<SvClientOptions> tweak = null)
            {
                var options = new SvClientOptions
                {
                    BaseUrl = FakeTransport.Base,
                    Transport = Transport,
                    Delay = (wait, ct) => Task.CompletedTask
                };
                options.Retry.Jitter = 0;
                tweak?.Invoke(options);
                Client = new SplatterVaultClient(Key, options);
            }

            /// <summary>Answers with these, in order; the last one repeats.</summary>
            public Rig Answers(params SvHttpResponse[] answers)
            {
                Transport.Handler = r => Task.FromResult(answers[Math.Min(Transport.Requests.Count - 1, answers.Length - 1)]);
                return this;
            }

            public Rig Answer(JToken body, int status = 200) => Answers(Http.Json(status, body));

            public List<SvHttpRequest> Sent => Transport.Requests;
        }

        private static JObject Body(SvHttpRequest r) => r.Body == null ? null : (JObject)SvJson.Parse(r.Body);

        private static async Task<T> Fails<T>(Task task) where T : Exception
        {
            try
            {
                await task;
            }
            catch (T e)
            {
                return e;
            }
            catch (Exception e)
            {
                Assert.Fail("Expected " + typeof(T).Name + ", got " + e.GetType().Name + ": " + e.Message);
            }
            Assert.Fail("Expected " + typeof(T).Name + ", but the call succeeded.");
            return null;
        }

        private static JObject SignInAnswer() => new JObject
        {
            ["token"] = "eyJ.e30.sig",
            ["expiresAt"] = "2026-11-15T02:00:00.000Z",
            ["player"] = new JObject { ["id"] = Player, ["displayName"] = "Nova", ["createdAt"] = "2026-11-15T01:00:00.000Z", ["newPlayer"] = true },
            ["identities"] = new JArray(new JObject { ["provider"] = "studio", ["linkedAt"] = "2026-11-15T01:00:00.000Z" })
        };

        private static JObject Report() => new JObject
        {
            ["importId"] = "c0ffee00-0000-4000-8000-000000000001",
            ["dryRun"] = true,
            ["counts"] = new JObject { ["rows"] = 1, ["created"] = 1, ["updated"] = 0, ["unchanged"] = 0, ["conflict"] = 0, ["invalid"] = 0 },
            ["results"] = new JArray(new JObject { ["line"] = 1, ["status"] = "created", ["playerId"] = Player, ["ref"] = "row-1" })
        };

        // ── signIn ──────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task SignInPostsTheRequestWithTheKeyAndReadsTheToken()
        {
            var rig = new Rig().Answer(SignInAnswer());
            PlayerSignIn seen = null;
            var signIn = await rig.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameId = 42, externalId = "user-981", displayName = "Nova" },
                onSuccess: s => seen = s);
            var r = rig.Sent.Single();
            Assert.AreEqual("POST", r.Method);
            Assert.AreEqual(FakeTransport.Base + "/player-auth/studio", r.Url);
            Assert.AreEqual(Key, r.Headers["X-API-Key"]);
            Assert.AreEqual("application/json", r.Headers["Content-Type"]);
            Assert.IsFalse(r.Headers.ContainsKey("Idempotency-Key"));
            Assert.IsTrue(JToken.DeepEquals(new JObject { ["gameId"] = 42, ["externalId"] = "user-981", ["displayName"] = "Nova" }, Body(r)), r.Body);
            Assert.AreSame(signIn, seen);
            Assert.AreEqual("eyJ.e30.sig", signIn.token);
            Assert.AreEqual("2026-11-15T02:00:00.000Z", signIn.expiresAt);
            Assert.AreEqual(Player, signIn.player.id);
            Assert.AreEqual("Nova", signIn.player.displayName);
            Assert.AreEqual("2026-11-15T01:00:00.000Z", signIn.player.createdAt);
            Assert.IsTrue(signIn.player.newPlayer);
            Assert.AreEqual("studio", signIn.identities.Single().provider);
            Assert.AreEqual("2026-11-15T01:00:00.000Z", signIn.identities[0].linkedAt);

            // By game key instead.
            var byKey = new Rig().Answer(SignInAnswer());
            await byKey.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameKey = "my-game", externalId = "e" });
            Assert.IsTrue(JToken.DeepEquals(new JObject { ["gameKey"] = "my-game", ["externalId"] = "e" }, Body(byKey.Sent.Single())), byKey.Sent[0].Body);
        }

        [TestMethod]
        public async Task SignInIsNotRetried()
        {
            var busy = new Rig().Answers(Http.Error(503, "busy"));
            var error = await Fails<SvApiException>(busy.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameId = 1, externalId = "e" }));
            Assert.AreEqual(1, busy.Sent.Count);
            Assert.AreEqual(503, error.Status);

            var lost = new Rig();
            lost.Transport.Handler = r => Http.NetworkFailure();
            var unknown = await Fails<SvApiException>(lost.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameId = 1, externalId = "e" }));
            Assert.AreEqual(1, lost.Sent.Count);
            Assert.IsTrue(unknown.IsOutcomeUnknown, "a sign-in that got no answer may have been applied");

            var failed = new Rig().Answers(Http.Error(500, "internal_error"));
            Assert.IsTrue((await Fails<SvApiException>(failed.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameId = 1, externalId = "e" }))).IsOutcomeUnknown);
            Assert.AreEqual(1, failed.Sent.Count);
        }

        [TestMethod]
        public async Task SignInRefusalKeepsTheApiErrorMessageAndCode()
        {
            var rig = new Rig().Answers(Http.Error(409, "identity_in_use", "That account is already signed in as a different player of this studio."));
            string reported = null;
            var error = await Fails<SvApiException>(rig.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameId = 1, externalId = "e" }, onError: m => reported = m));
            Assert.AreEqual("identity_in_use", error.ErrorCode);
            Assert.AreEqual(409, error.Status);
            Assert.AreEqual("playerAuth.studio.signIn", error.OperationId);
            Assert.AreEqual("API Error: That account is already signed in as a different player of this studio.", error.Message);
            Assert.AreEqual(error.Message, reported);

            var none = new Rig().Answer(SignInAnswer());
            await Fails<ArgumentNullException>(none.Client.StudioPlayers.SignInAsync(null));
            Assert.AreEqual(0, none.Sent.Count);
        }

        // ── import ──────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task ImportPostsTheRowsAndReadsTheReport()
        {
            var rig = new Rig().Answer(Report());
            var request = new PlayerImportRequest
            {
                gameId = 42,
                dryRun = true,
                rows = new List<PlayerImportRow>
                {
                    new PlayerImportRow { identities = new List<PlayerImportIdentity> { new PlayerImportIdentity { provider = "steam", providerId = "76561198000000000" } } }
                }
            };
            var report = await rig.Client.StudioPlayers.ImportAsync(request);
            var r = rig.Sent.Single();
            Assert.AreEqual("POST", r.Method);
            Assert.AreEqual(FakeTransport.Base + "/player-auth/studio/import", r.Url);
            Assert.AreEqual(Key, r.Headers["X-API-Key"]);
            var expected = JObject.Parse("{\"gameId\":42,\"dryRun\":true,\"rows\":[{\"identities\":[{\"provider\":\"steam\",\"providerId\":\"76561198000000000\"}]}]}");
            Assert.IsTrue(JToken.DeepEquals(expected, Body(r)), r.Body);

            Assert.AreEqual("c0ffee00-0000-4000-8000-000000000001", report.importId);
            Assert.IsTrue(report.dryRun);
            Assert.AreEqual(1, report.counts.rows);
            Assert.AreEqual(1, report.counts.created);
            Assert.AreEqual(0, report.counts.invalid);
            Assert.AreEqual(1, report.results.Single().line);
            Assert.AreEqual("created", report.results[0].status);
            Assert.AreEqual(Player, report.results[0].playerId);
            Assert.AreEqual("row-1", report.results[0].@ref);
        }

        [TestMethod]
        public async Task ImportSendsEveryFieldItIsGiven()
        {
            var rig = new Rig().Answer(Report());
            await rig.Client.StudioPlayers.ImportAsync(new PlayerImportRequest
            {
                gameKey = "my-game",
                dryRun = false,
                createMissingPlayers = false,
                providerApps = new PlayerImportProviderApps { xsolla = "x1", playfab = "pf", supabase = "sb" },
                jobId = "job-7",
                batch = 2,
                metaAgreement = true,
                rows = new List<PlayerImportRow>
                {
                    new PlayerImportRow
                    {
                        identities = new List<PlayerImportIdentity> { new PlayerImportIdentity { provider = "xsolla", providerId = "u1", providerApp = "x2" } },
                        email = "a@b.test", emailVerified = true, passwordHash = "$2b$10$abc", displayName = "A", @ref = "r1"
                    }
                }
            });
            var expected = new JObject
            {
                ["gameKey"] = "my-game", ["dryRun"] = false, ["createMissingPlayers"] = false,
                ["providerApps"] = new JObject { ["xsolla"] = "x1", ["playfab"] = "pf", ["supabase"] = "sb" },
                ["jobId"] = "job-7", ["batch"] = 2, ["metaAgreement"] = true,
                ["rows"] = new JArray(new JObject
                {
                    ["identities"] = new JArray(new JObject { ["provider"] = "xsolla", ["providerId"] = "u1", ["providerApp"] = "x2" }),
                    ["email"] = "a@b.test", ["emailVerified"] = true, ["passwordHash"] = "$2b$10$abc", ["displayName"] = "A", ["ref"] = "r1"
                })
            };
            Assert.IsTrue(JToken.DeepEquals(expected, Body(rig.Sent.Single())), rig.Sent[0].Body);
        }

        [TestMethod]
        public async Task ImportUsesTheImportTimeout()
        {
            var rig = new Rig().Answer(Report());
            await rig.Client.StudioPlayers.ImportAsync(new PlayerImportRequest { gameId = 1, dryRun = true, rows = new List<PlayerImportRow> { new PlayerImportRow() } });
            Assert.AreEqual(TimeSpan.FromSeconds(120), rig.Sent.Single().Timeout, "imports get 120 s over the client's 30 s");

            var longer = new Rig(o => o.Timeout = TimeSpan.FromSeconds(150)).Answer(Report());
            await longer.Client.StudioPlayers.ImportAsync(new PlayerImportRequest { gameId = 1, dryRun = true, rows = new List<PlayerImportRow>() });
            Assert.AreEqual(TimeSpan.FromSeconds(150), longer.Sent.Single().Timeout, "the longer of the two");

            // A sign-in gets the client's own timeout.
            var signIn = new Rig().Answer(SignInAnswer());
            await signIn.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameId = 1, externalId = "e" });
            Assert.AreEqual(TimeSpan.FromSeconds(30), signIn.Sent.Single().Timeout);
        }

        [TestMethod]
        public async Task ImportIsSafeToRetry()
        {
            // The same rows again change nothing, so the SDK retries it (Node retry.test.ts "documented-safe writes").
            var rig = new Rig().Answers(Http.Error(503, "import_busy"), Http.Json(200, Report()));
            await rig.Client.StudioPlayers.ImportAsync(new PlayerImportRequest { gameId = 1, dryRun = true, rows = new List<PlayerImportRow> { new PlayerImportRow() } });
            Assert.AreEqual(2, rig.Sent.Count);
            Assert.AreEqual(rig.Sent[0].Body, rig.Sent[1].Body);
        }

        // ── erase ───────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task EraseReturnsOn204()
        {
            var rig = new Rig().Answers(new SvHttpResponse(204, ""));
            var done = false;
            await rig.Client.StudioPlayers.EraseAsync(Player, onSuccess: () => done = true);
            var r = rig.Sent.Single();
            Assert.AreEqual("DELETE", r.Method);
            Assert.AreEqual(FakeTransport.Base + "/player-auth/studio/players/" + Player, r.Url);
            Assert.AreEqual(Key, r.Headers["X-API-Key"]);
            Assert.IsNull(r.Body);
            Assert.IsFalse(r.Headers.ContainsKey("Content-Type"));
            Assert.IsTrue(done);
        }

        [TestMethod]
        public async Task EraseEscapesPlayerId()
        {
            var rig = new Rig().Answers(new SvHttpResponse(204, ""));
            await rig.Client.StudioPlayers.EraseAsync("../../admin?x=1#y");
            Assert.AreEqual(FakeTransport.Base + "/player-auth/studio/players/..%2F..%2Fadmin%3Fx%3D1%23y", rig.Sent.Single().Url);

            var bad = new Rig().Answers(new SvHttpResponse(204, ""));
            string reported = null;
            await Fails<ArgumentException>(bad.Client.StudioPlayers.EraseAsync("", onError: m => reported = m));
            Assert.IsNotNull(reported);
            await Fails<ArgumentException>(bad.Client.StudioPlayers.EraseAsync(null));
            await Fails<ArgumentException>(bad.Client.StudioPlayers.EraseAsync("."));
            await Fails<ArgumentException>(bad.Client.StudioPlayers.EraseAsync(".."));
            Assert.AreEqual(0, bad.Sent.Count, "refused before sending");
        }

        [TestMethod]
        public async Task EraseIsNotRetried()
        {
            var busy = new Rig().Answers(Http.Error(503, "busy"));
            await Fails<SvApiException>(busy.Client.StudioPlayers.EraseAsync(Player));
            Assert.AreEqual(1, busy.Sent.Count);

            var lost = new Rig();
            lost.Transport.Handler = r => Http.NetworkFailure();
            Assert.IsTrue((await Fails<SvApiException>(lost.Client.StudioPlayers.EraseAsync(Player))).IsOutcomeUnknown);
            Assert.AreEqual(1, lost.Sent.Count);
        }

        [TestMethod]
        public void StudioPlayersIsOneObjectPerClient()
        {
            var rig = new Rig();
            Assert.IsNotNull(rig.Client.StudioPlayers);
            Assert.AreSame(rig.Client.StudioPlayers, rig.Client.StudioPlayers);
            Assert.AreNotSame(rig.Client.StudioPlayers, new Rig().Client.StudioPlayers);
        }

        // ── The compile guard (spec goal 5) ─────────────────────────────────────────────────────────────────────────────

        private static string RuntimeDir([CallerFilePath] string path = null) =>
            Path.GetFullPath(Path.Combine(Path.GetDirectoryName(path), "..", "..", "Runtime"));

        /// <summary>For each line of <paramref name="file"/>, the #if conditions it is under (outermost first).</summary>
        private static List<(string Line, List<string> Conditions)> Lines(string file)
        {
            var result = new List<(string, List<string>)>();
            var stack = new Stack<string>();
            foreach (var raw in File.ReadAllLines(file))
            {
                var line = raw.Trim();
                if (line.StartsWith("#if ")) stack.Push(line.Substring(4).Trim());
                else if (line.StartsWith("#endif")) stack.Pop();
                else if (line.StartsWith("#else") || line.StartsWith("#elif")) stack.Push("!" + stack.Pop());
                result.Add((raw, stack.Reverse().ToList()));
            }
            Assert.AreEqual(0, stack.Count, "unbalanced #if in " + file);
            return result;
        }

        [TestMethod]
        public void StudioCallsCompileOnlyUnderTheGuardAndKeyFreeCallsAlways()
        {
            var client = Lines(Path.Combine(RuntimeDir(), "SplatterVaultClient.cs"));
            var guarded = new[]
            {
                "StartPlayerConnectAsync", "ExchangePlayerConnectAsync", "GetPlayerConnectionAsync", "StartPlayerServerAsync",
                "ListPlayerServersAsync", "StopPlayerServerAsync", "StudioPlayers", "StudioData", "StudioStore"
            };
            foreach (var name in guarded)
            {
                var hits = client.Where(l => Regex.IsMatch(l.Line, @"^\s*public\s+[\w<>\[\], ]+\s+" + name + @"\b")).ToList();
                Assert.IsTrue(hits.Count >= 1, "no declaration of " + name);
                foreach (var hit in hits)
                    CollectionAssert.Contains(hit.Conditions, Guard, name + " must compile only under #if " + Guard);
            }
            var open = new[] { "GetNearestRegionsAsync", "GetReadyTimesAsync", "ListServerPoolsAsync", "WaitUntilReadyAsync", "VerifyPlayerTokenAsync", "GetSessionAsync" };
            foreach (var name in open)
            {
                var hits = client.Where(l => Regex.IsMatch(l.Line, @"^\s*public\s+[\w<>\[\], ]+\s+" + name + @"\b")).ToList();
                Assert.IsTrue(hits.Count >= 1, "no declaration of " + name);
                foreach (var hit in hits)
                    Assert.AreEqual(0, hit.Conditions.Count, name + " is key-free or existing: it compiles in every build");
            }

            // The whole of each studio client file is guarded: every line between its first and last directive.
            foreach (var name in new[] { "StudioPlayersClient.cs", "StudioDataClient.cs", "StudioStoreClient.cs" })
            {
                var file = Lines(Path.Combine(RuntimeDir(), "Server", name));
                var code = file.Where(l => l.Line.Trim().Length > 0 && !l.Line.Trim().StartsWith("#")).ToList();
                Assert.IsTrue(code.Count > 10, name);
                foreach (var l in code) CollectionAssert.Contains(l.Conditions, Guard, name + ": unguarded line: " + l.Line);
            }
        }

        // ── sv.verifyPlayerToken (Node test/playerToken.test.ts, client cases) ─────────────────────────────────────────

        private static Func<SvHttpRequest, Task<SvHttpResponse>> Jwks(params TestKey[] keys) =>
            r => Task.FromResult(Http.Json(200, new JObject { ["keys"] = new JArray(keys.Select(k => (object)k.Jwk).ToArray()) },
                ("Cache-Control", "private, max-age=300")));

        [TestMethod]
        public async Task TheClientVerifiesAgainstItsOwnBaseUrlAndTransportWithoutTheApiKey()
        {
            var key = TestKey.Make();
            var rig = new Rig();
            rig.Transport.Handler = Jwks(key);
            var token = PlayerTokens.Sign(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds(), new TokenInput { Amr = new[] { "studio" } });
            var claims = await rig.Client.VerifyPlayerTokenAsync(token, 42);
            Assert.AreEqual(PlayerTokens.PlayerId, claims.Sub);
            CollectionAssert.AreEqual(new[] { "studio" }, claims.Amr.ToArray());
            await rig.Client.VerifyPlayerTokenAsync(token, 42);
            await rig.Client.VerifyPlayerTokenAsync(token, new[] { 41, 42 });
            Assert.AreEqual(1, rig.Sent.Count, "one verifier per client: the keys are fetched once");
            var fetch = rig.Sent.Single();
            Assert.AreEqual("GET", fetch.Method);
            Assert.AreEqual(FakeTransport.Base + "/player-auth/keys", fetch.Url);
            Assert.IsFalse(fetch.Headers.ContainsKey("X-API-Key"), "the API key never goes with the key fetch");
            Assert.IsFalse(fetch.Headers.ContainsKey("Authorization"));
        }

        [TestMethod]
        public async Task TheClientVerifierRefusesAnotherGamesTokenAndNeedsAGame()
        {
            var key = TestKey.Make();
            var rig = new Rig();
            rig.Transport.Handler = Jwks(key);
            var token = PlayerTokens.Sign(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var refused = await Fails<PlayerTokenException>(rig.Client.VerifyPlayerTokenAsync(token, 43));
            Assert.AreEqual(PlayerTokenException.TokenInvalidCode, refused.Code);
            Assert.AreEqual("audience", refused.Reason);
            await Fails<PlayerTokenException>(rig.Client.VerifyPlayerTokenAsync(token, new[] { 1, 2 }));
            await Fails<ArgumentException>(rig.Client.VerifyPlayerTokenAsync(token));
            await Fails<ArgumentException>(rig.Client.VerifyPlayerTokenAsync(token, (IReadOnlyList<int>)null));
            var unknown = await Fails<PlayerTokenException>(rig.Client.VerifyPlayerTokenAsync(PlayerTokens.Sign(TestKey.Make(), DateTimeOffset.UtcNow.ToUnixTimeSeconds()), 42));
            Assert.AreEqual("unknown_kid", unknown.Reason);
        }

        [TestMethod]
        public async Task ConcurrentFirstVerificationsShareOneVerifier()
        {
            var key = TestKey.Make();
            var rig = new Rig();
            var gate = new TaskCompletionSource<bool>();
            rig.Transport.Handler = async r =>
            {
                await gate.Task;
                return Http.Json(200, new JObject { ["keys"] = new JArray(key.Jwk) }, ("Cache-Control", "private, max-age=300"));
            };
            var token = PlayerTokens.Sign(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            var calls = Enumerable.Range(0, 8).Select(_ => Task.Run(() => rig.Client.VerifyPlayerTokenAsync(token, 42))).ToList();
            await Task.Delay(50);
            gate.SetResult(true);
            await Task.WhenAll(calls);
            Assert.AreEqual(1, rig.Sent.Count, "the keys are fetched once for all of them");
        }

        [TestMethod]
        public async Task TheClientVerifierKeepsTheClientsInsecureHttpSetting()
        {
            // A development API on plain http (allowed for the client by DangerouslyAllowInsecureHttp): the verifier gets
            // the same setting, so it fetches the keys there instead of refusing the URL.
            var key = TestKey.Make();
            var transport = new FakeTransport { Handler = Jwks(key) };
            var client = new SplatterVaultClient(Key, new SvClientOptions { BaseUrl = "http://dev.test/rest", DangerouslyAllowInsecureHttp = true, Transport = transport });
            await client.VerifyPlayerTokenAsync(PlayerTokens.Sign(key, DateTimeOffset.UtcNow.ToUnixTimeSeconds()), 42);
            Assert.AreEqual("http://dev.test/rest/player-auth/keys", transport.Requests.Single().Url);
        }
    }
}
