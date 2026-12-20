using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// The server client's existing calls (<see cref="SplatterVaultClient"/> as of 4.0.0-preview.8) on the keyed sender: for
    /// each of the 32 operations they reach, the request (method, URL, X-API-Key, body) and how the answer is read, then the
    /// errors, retries, timeouts and cancellation they now get. Ports the matching cases of the Node SDK 0.8.0's
    /// test/methods.test.ts, against a fake transport: nothing here calls a server.
    /// </summary>
    [TestClass]
    public class ClientCallTests
    {
        private const string OrgKey = "sv_org_test_0123456789abcdef";
        private const string PersonalKey = "sv_test_personal_0123456789";
        private const string Player = "8f14e45f-ceea-467f-a8f1-2a0e3f5b1c9d";

        /// <summary>The serializer settings the client wrote request bodies with before (and still does).</summary>
        private static readonly JsonSerializerSettings OldSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            FloatParseHandling = FloatParseHandling.Double
        };

        private static JObject Session(int id = 4211, string status = "Pending") =>
            new JObject { ["id"] = id, ["status"] = status, ["code"] = "ABCD", ["region"] = "NYC3", ["connection"] = null };

        /// <summary>A client on a fake transport, with instant (recorded) waits between attempts.</summary>
        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly List<TimeSpan> Waits = new List<TimeSpan>();
            public readonly SplatterVaultClient Client;

            public Rig(string key = OrgKey, Action<SvClientOptions> tweak = null)
            {
                var options = new SvClientOptions
                {
                    BaseUrl = FakeTransport.Base,
                    Transport = Transport,
                    Delay = (wait, ct) =>
                    {
                        lock (Waits) Waits.Add(wait);
                        return Task.CompletedTask;
                    }
                };
                options.Retry.Jitter = 0;
                tweak?.Invoke(options);
                Client = new SplatterVaultClient(key, options);
            }

            /// <summary>Answers with these, in order; the last one repeats.</summary>
            public Rig Answers(params SvHttpResponse[] answers)
            {
                Transport.Handler = r => Task.FromResult(answers[Math.Min(Transport.Requests.Count - 1, answers.Length - 1)]);
                return this;
            }

            public Rig Answer(JToken body, int status = 200) => Answers(Http.Json(status, body));

            public Rig Route(Func<SvHttpRequest, SvHttpResponse> handler)
            {
                Transport.Handler = r => Task.FromResult(handler(r));
                return this;
            }

            public List<SvHttpRequest> Sent => Transport.Requests;
        }

        /// <summary>
        /// Checks request <paramref name="index"/> of <paramref name="count"/>: method, URL after the base, the API key (null: none
        /// sent) and the JSON body (null: no body, no Content-Type).
        /// </summary>
        private static SvHttpRequest AssertSent(Rig rig, string method, string url, string key, JToken body = null, int index = 0, int count = 1)
        {
            Assert.AreEqual(count, rig.Sent.Count, "requests sent");
            var r = rig.Sent[index];
            Assert.AreEqual(method, r.Method);
            Assert.AreEqual(FakeTransport.Base + url, r.Url);
            Assert.AreEqual("application/json", r.Headers["Accept"]);
            if (key == null) Assert.IsFalse(r.Headers.ContainsKey("X-API-Key"), "no API key on a public call");
            else Assert.AreEqual(key, r.Headers["X-API-Key"]);
            Assert.IsFalse(r.Headers.ContainsKey("Authorization"));
            Assert.IsFalse(r.Headers.ContainsKey("Idempotency-Key"));
            if (body == null)
            {
                Assert.IsNull(r.Body, "no body");
                Assert.IsFalse(r.Headers.ContainsKey("Content-Type"));
            }
            else
            {
                Assert.AreEqual("application/json", r.Headers["Content-Type"]);
                Assert.IsTrue(JToken.DeepEquals(body, SvJson.Parse(r.Body)), "body: " + r.Body);
            }
            return r;
        }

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

        private static Task<SvApiException> Fails(Task task) => Fails<SvApiException>(task);

        // ── Sessions (14) ─────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task SessionsCreateCredit()
        {
            var rig = new Rig().Answer(Session(), 201);
            var request = new CreateSessionRequest { gameKey = "my-game", friendlyName = "Match 7", idleTimeoutMinutes = 15 };
            GameSession called = null;
            var session = await rig.Client.CreateCreditSessionAsync(request, s => called = s);

            var sent = AssertSent(rig, "POST", "/credits/sessions", OrgKey,
                new JObject { ["region"] = "NYC3", ["gameTypeConfigKey"] = "my-game", ["friendlyName"] = "Match 7", ["idleTimeoutMinutes"] = 15 });
            // The very bytes the client sent before.
            Assert.AreEqual(JsonConvert.SerializeObject(request, OldSettings), sent.Body);
            Assert.AreEqual(4211, session.id);
            Assert.AreEqual("Pending", session.status);
            Assert.AreEqual("ABCD", session.code);
            Assert.AreSame(session, called);
        }

        // ── Legacy JSON: own serializer (JsonConvert.DefaultSettings never applies) ──────────────────────────────────────────

        private static CreateSessionRequest FullCreate() => new CreateSessionRequest
        {
            gameKey = "my-game", friendlyName = "Match \u00e9 \"7\"", region = "SFO3", scheduledStartTime = "2026-12-14T20:00:00.000Z",
            scheduledEndTime = "2026-12-14T22:30:00Z", serverSizeId = 4, buildId = 383, idleTimeoutMinutes = 15,
            playerIps = new List<string> { "192.0.2.10", "192.0.2.11" }
        };

        private static ClaimPoolServerRequest FullClaim() => new ClaimPoolServerRequest
        {
            friendlyName = "Ranked #88", mode = "Ranked", idleTimeoutMinutes = 30,
            customVariables = new Dictionary<string, object> { ["rounds"] = 3, ["ratio"] = 0.25, ["map"] = "Docks", ["at"] = "2026-12-14T20:00:00Z", ["on"] = true }
        };

        private const string SessionText =
            "{\"id\":4211,\"code\":\"ABCD\",\"friendlyName\":\"Night \\u00e9\",\"status\":\"Active\",\"region\":\"NYC3\"," +
            "\"scheduledStartTime\":\"2026-12-14T20:00:00.000Z\",\"serverStart\":\"2026-12-14T20:01:02Z\",\"connection\":null,\"extra\":{\"a\":1.5}}";

        [TestMethod]
        public async Task LegacyBodiesAndReadsAreTheSameBytesAsJsonConvert()
        {
            // With no JsonConvert.DefaultSettings, the serializer of its own writes and reads exactly what JsonConvert with
            // the old settings did.
            Assert.IsNull(JsonConvert.DefaultSettings);
            var create = new Rig().Answer(Session(), 201);
            await create.Client.CreateCreditSessionAsync(FullCreate());
            Assert.AreEqual(JsonConvert.SerializeObject(FullCreate(), OldSettings), create.Sent.Single().Body);

            var claim = new Rig().Answer(new JObject { ["sessionId"] = 1, ["serverInstanceId"] = 2 });
            await claim.Client.ClaimPoolServerAsync(12, FullClaim());
            Assert.AreEqual(SvJson.Serialize(SvJson.Parse(JsonConvert.SerializeObject(FullClaim(), OldSettings))), claim.Sent.Single().Body);

            var read = new Rig().Route(r => new SvHttpResponse(201, SessionText));
            GameSession got = await read.Client.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g" });
            GameSession old = JsonConvert.DeserializeObject<GameSession>(SessionText, OldSettings);
            Assert.AreEqual(JsonConvert.SerializeObject(old, OldSettings), JsonConvert.SerializeObject(got, OldSettings));
            Assert.AreEqual(old.scheduledStartTime, got.scheduledStartTime, "dates in string fields read as they always did");
        }

        /// <summary>A game-wide converter that changes every string, both ways.</summary>
        private sealed class ShoutConverter : JsonConverter<string>
        {
            public override void WriteJson(JsonWriter writer, string value, JsonSerializer serializer) => writer.WriteValue(value?.ToUpperInvariant());
            public override string ReadJson(JsonReader reader, Type objectType, string existingValue, bool hasExistingValue, JsonSerializer serializer) =>
                reader.Value?.ToString().ToUpperInvariant();
        }

        [TestMethod]
        [DoNotParallelize]
        public async Task GamesDefaultJsonSettingsDoNotChangeLegacyCalls()
        {
            // Worked out before the game's settings are set (JsonConvert would apply them).
            string createBytes = JsonConvert.SerializeObject(FullCreate(), OldSettings);
            string claimBytes = SvJson.Serialize(SvJson.Parse(JsonConvert.SerializeObject(FullClaim(), OldSettings)));
            string sessionBytes = JsonConvert.SerializeObject(JsonConvert.DeserializeObject<GameSession>(SessionText, OldSettings), OldSettings);

            var saved = JsonConvert.DefaultSettings;
            JsonConvert.DefaultSettings = () => new JsonSerializerSettings
            {
                ContractResolver = new Newtonsoft.Json.Serialization.DefaultContractResolver { NamingStrategy = new Newtonsoft.Json.Serialization.SnakeCaseNamingStrategy() },
                NullValueHandling = NullValueHandling.Include,
                Formatting = Formatting.Indented,
                TypeNameHandling = TypeNameHandling.All,
                Converters = { new ShoutConverter() }
            };
            try
            {
                // The game's settings do change JsonConvert itself (the test would prove nothing otherwise).
                StringAssert.Contains(JsonConvert.SerializeObject(FullCreate()), "friendly_name");

                var create = new Rig().Answer(Session(), 201);
                await create.Client.CreateCreditSessionAsync(FullCreate());
                Assert.AreEqual(createBytes, create.Sent.Single().Body);

                var claim = new Rig().Answer(new JObject { ["sessionId"] = 1, ["serverInstanceId"] = 2 });
                await claim.Client.ClaimPoolServerAsync(12, FullClaim());
                Assert.AreEqual(claimBytes, claim.Sent.Single().Body);

                var read = new Rig().Route(r => new SvHttpResponse(201, SessionText));
                GameSession got = await read.Client.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g" });
                Assert.AreEqual("ABCD", got.code);
                Assert.AreEqual("Night \u00e9", got.friendlyName);
                // Compared with the game's settings cleared again, so only the read itself is checked.
                JsonConvert.DefaultSettings = saved;
                Assert.AreEqual(sessionBytes, JsonConvert.SerializeObject(got, OldSettings));
                JsonConvert.DefaultSettings = () => new JsonSerializerSettings { Converters = { new ShoutConverter() } };

                // Error answers: the sender's errors and the Unity transport's (ApiFailure.From) read the same message.
                var refused = new Rig().Answer(new JObject { ["error"] = "bad_request", ["name"] = "BadRequest", ["message"] = "Nope here" }, 400);
                Assert.AreEqual("API Error: BadRequest: Nope here", (await Fails(refused.Client.GetCreditBalanceAsync())).Message);
                Assert.AreEqual("API Error: BadRequest: Nope here",
                    ApiFailure.From(400, "{\"error\":\"bad_request\",\"name\":\"BadRequest\",\"message\":\"Nope here\"}", "HTTP/1.1 400").Message);
            }
            finally
            {
                JsonConvert.DefaultSettings = saved;
            }
        }

        [TestMethod]
        public async Task SessionsCreateCreditAddsTheOrgOfAnOrgKey()
        {
            var rig = new Rig().Answer(Session(), 201);
            rig.Client.OrganizationId = 7;
            await rig.Client.CreateSessionAsync(new CreateSessionRequest { gameKey = "my-game" });
            Assert.AreEqual(7, (int)SvJson.Parse(rig.Sent[0].Body)["organizationId"]);
            Assert.AreEqual(FakeTransport.Base + "/credits/sessions", rig.Sent[0].Url);
        }

        [TestMethod]
        public async Task SessionsListCreditAndListSubscriptionMergeForAnOrgKey()
        {
            var rig = new Rig().Route(r => FakeTransport.PathOf(r) == "/credits/sessions"
                ? Http.Json(200, new JArray(Session(1)))
                : Http.Json(200, new JArray(Session(2), Session(3))));
            List<GameSession> called = null;
            var sessions = await rig.Client.GetMySessionsAsync(s => called = s);

            AssertSent(rig, "GET", "/credits/sessions", OrgKey, index: 0, count: 2);
            AssertSent(rig, "GET", "/subscriptions/sessions", OrgKey, index: 1, count: 2);
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, sessions.Select(s => s.id).ToArray());
            Assert.AreSame(sessions, called);
        }

        [TestMethod]
        public async Task SessionsListMineForAPersonalKey()
        {
            var rig = new Rig(PersonalKey).Answer(new JArray(Session()));
            var sessions = await rig.Client.GetMySessionsAsync();
            AssertSent(rig, "GET", "/game-sessions/my-sessions", PersonalKey);
            Assert.AreEqual(4211, sessions.Single().id);
        }

        [TestMethod]
        public async Task SessionsGet()
        {
            var rig = new Rig().Answer(Session(status: "Active"));
            var session = await rig.Client.GetSessionAsync(4211);
            AssertSent(rig, "GET", "/game-sessions/4211", OrgKey);
            Assert.AreEqual("Active", session.status);
        }

        [TestMethod]
        public async Task SessionsStopCredit()
        {
            var rig = new Rig().Answer(new JObject { ["session"] = Session(status: "Not Active"), ["totalHours"] = 0.5, ["totalCost"] = 0.67 });
            var result = await rig.Client.StopCreditSessionAsync(4211);
            // An empty JSON object, as the client always sent.
            AssertSent(rig, "POST", "/credits/sessions/4211/stop", OrgKey, new JObject());
            Assert.AreEqual("Not Active", result.session.status);
            Assert.AreEqual(0.5f, result.totalHours);
            Assert.AreEqual(0.67f, result.totalCost);
        }

        [TestMethod]
        public async Task SessionsStopSubscription()
        {
            var rig = new Rig().Answer(Session(9, "Not Active"));
            var session = await rig.Client.StopSubscriptionSessionAsync(9);
            AssertSent(rig, "POST", "/subscriptions/sessions/9/stop", OrgKey, new JObject());
            Assert.AreEqual(9, session.id);

            // The router still wraps a subscription stop in a StopSessionResult.
            var routed = new Rig().Answer(Session(9, "Not Active"));
            StopSessionResult called = null;
            var result = await routed.Client.StopSessionAsync(new GameSession { id = 9, serverType = "Subscription" }, r => called = r);
            AssertSent(routed, "POST", "/subscriptions/sessions/9/stop", OrgKey, new JObject());
            Assert.AreEqual(9, result.session.id);
            Assert.AreSame(result, called);
        }

        [TestMethod]
        public async Task SessionsDeletePending()
        {
            var rig = new Rig().Answer(new JObject { ["message"] = "Session deleted and droplet destroyed", ["session"] = Session(status: "Not Active") });
            DeleteSessionResult called = null;
            var result = await rig.Client.DeletePendingSessionAsync(4211, r => called = r);
            // A DELETE with no body, on the /subscriptions path whatever the session's type.
            AssertSent(rig, "DELETE", "/subscriptions/sessions/4211", OrgKey);
            Assert.AreEqual("Session deleted and droplet destroyed", result.message);
            Assert.AreEqual(4211, result.session.id);
            Assert.AreEqual("Not Active", result.session.status);
            Assert.AreSame(result, called);

            // A session already Active: the platform's 400, sent once, onError told.
            var active = new Rig().Answers(Http.Json(400, new JObject
            {
                ["name"] = "BAD_REQUEST", ["message"] = "Can only delete pending or scheduled sessions", ["status"] = 400
            }));
            string reported = null;
            var error = await Fails(active.Client.DeletePendingSessionAsync(4211, onError: m => reported = m));
            Assert.AreEqual(400, error.Status);
            Assert.AreEqual("sessions.deletePending", error.OperationId);
            Assert.AreEqual("API Error: BAD_REQUEST: Can only delete pending or scheduled sessions", error.Message);
            Assert.AreEqual("BAD_REQUEST", error.ErrorName);
            Assert.AreEqual(error.Message, reported);
            Assert.AreEqual(1, active.Sent.Count);
        }

        [TestMethod]
        public async Task SessionsRenameCredit()
        {
            var rig = new Rig().Answer(Session());
            var session = await rig.Client.UpdateSessionFriendlyNameAsync(new GameSession { id = 4211, serverType = "Credit" }, "Finals");
            AssertSent(rig, "PUT", "/credits/sessions/4211/friendly-name", OrgKey, new JObject { ["friendlyName"] = "Finals" });
            Assert.AreEqual(4211, session.id);
        }

        [TestMethod]
        public async Task SessionsRenameSubscription()
        {
            var rig = new Rig().Answer(Session(9));
            await rig.Client.UpdateSubscriptionSessionFriendlyNameAsync(9, "Scrim");
            AssertSent(rig, "PUT", "/subscriptions/sessions/9/friendly-name", OrgKey, new JObject { ["friendlyName"] = "Scrim" });

            // A null name is still sent as {}.
            var cleared = new Rig().Answer(Session(9));
            await cleared.Client.UpdateSubscriptionSessionFriendlyNameAsync(9, null);
            Assert.AreEqual("{}", cleared.Sent[0].Body);
        }

        [TestMethod]
        public async Task SessionsRescheduleCredit()
        {
            var rig = new Rig().Answer(Session());
            await rig.Client.UpdateCreditSessionScheduleAsync(4211, new DateTime(2026, 11, 16, 18, 0, 0, DateTimeKind.Utc));
            var sent = AssertSent(rig, "PUT", "/credits/sessions/4211/schedule", OrgKey,
                new JObject { ["scheduledStartTime"] = "2026-11-16T18:00:00.0000000Z" });
            Assert.AreEqual("{\"scheduledStartTime\":\"2026-11-16T18:00:00.0000000Z\"}", sent.Body);
        }

        [TestMethod]
        public async Task SessionsRescheduleSubscription()
        {
            var rig = new Rig().Answer(Session(9));
            await rig.Client.UpdateSessionScheduleAsync(new GameSession { id = 9, serverType = "Subscription" },
                scheduledEndTime: new DateTime(2026, 11, 16, 20, 0, 0, DateTimeKind.Utc));
            AssertSent(rig, "PUT", "/subscriptions/sessions/9/schedule", OrgKey,
                new JObject { ["scheduledEndTime"] = "2026-11-16T20:00:00.0000000Z" });
        }

        [TestMethod]
        public async Task SessionsCancelScheduledCredit()
        {
            var rig = new Rig().Answer(new JObject { ["message"] = "Scheduled session canceled", ["session"] = Session(status: "Not Active") });
            var session = await rig.Client.CancelCreditSessionScheduleAsync(4211);
            AssertSent(rig, "POST", "/credits/sessions/4211/cancel-schedule", OrgKey, new JObject());
            Assert.AreEqual("Not Active", session.status);
        }

        [TestMethod]
        public async Task SessionsCancelScheduledSubscription()
        {
            var rig = new Rig().Answer(new JObject { ["message"] = "ok", ["session"] = Session(9) });
            var session = await rig.Client.CancelSessionScheduleAsync(new GameSession { id = 9, serverType = "Subscription" });
            AssertSent(rig, "POST", "/subscriptions/sessions/9/cancel-schedule", OrgKey, new JObject());
            Assert.AreEqual(9, session.id);
        }

        [TestMethod]
        public async Task SessionsCreateSubscription()
        {
            var rig = new Rig().Answer(Session(), 201);
            var session = await rig.Client.CreateSessionAsync(new CreateSessionRequest { gameKey = "my-game" }, "Subscription");
            AssertSent(rig, "POST", "/subscriptions/sessions", OrgKey, new JObject { ["region"] = "NYC3", ["gameTypeConfigKey"] = "my-game" });
            Assert.AreEqual(4211, session.id);
        }

        // ── Games, pools, regions (4) ─────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task GamesGetConfigurableArgs()
        {
            var rig = new Rig().Answer(new JArray(new JObject { ["flag"] = "-maxPlayers", ["type"] = "number", ["userConfigurable"] = true }));
            var args = await rig.Client.GetConfigurableArgsAsync("my game");
            // The key is URL-escaped now (Node does the same).
            AssertSent(rig, "GET", "/game-types/my%20game/configurable-args", OrgKey);
            Assert.AreEqual("-maxPlayers", args.Single().flag);
            Assert.IsTrue(args.Single().userConfigurable);

            // No key: refused before anything is sent (before, the API answered 404).
            var none = new Rig().Answer(new JArray());
            string reported = null;
            var error = await Fails<ArgumentException>(none.Client.GetConfigurableArgsAsync(null, onError: m => reported = m));
            Assert.AreEqual("gameKey", error.ParamName);
            Assert.AreEqual(error.Message, reported);
            Assert.AreEqual(0, none.Sent.Count);
        }

        [TestMethod]
        public async Task ServerPoolsClaim()
        {
            var answer = new JObject
            {
                ["sessionId"] = 4300,
                ["serverInstanceId"] = 77,
                ["connection"] = new JObject { ["host"] = "203.0.113.9", ["primaryPort"] = 7777, ["code"] = "QWER" }
            };
            var rig = new Rig().Answer(answer);
            var result = await rig.Client.ClaimPoolServerAsync(12, new ClaimPoolServerRequest { friendlyName = "Ranked #88", mode = "Ranked", idleTimeoutMinutes = 30 });
            AssertSent(rig, "POST", "/server-pools/12/claim", OrgKey,
                new JObject { ["friendlyName"] = "Ranked #88", ["mode"] = "Ranked", ["idleTimeoutMinutes"] = 30 });
            Assert.AreEqual(4300, result.sessionId);
            Assert.AreEqual("203.0.113.9", result.connection.host);
            Assert.AreEqual(7777, result.connection.primaryPort);

            // No request: an empty object (Node sends the same).
            var bare = new Rig().Answer(answer);
            await bare.Client.ClaimPoolServerAsync(3);
            AssertSent(bare, "POST", "/server-pools/3/claim", OrgKey, new JObject());
        }

        [TestMethod]
        public async Task RegionsPlayerAreas()
        {
            var answer = new JObject
            {
                ["players"] = new JArray(new JObject { ["ip"] = "203.0.113.10", ["located"] = true, ["area"] = "us-east", ["region"] = "NYC3", ["countryCode"] = "US", ["vpn"] = true })
            };
            var rig = new Rig().Answer(answer);
            var result = await rig.Client.GetPlayerAreasAsync(new[] { "203.0.113.10" }, new[] { "us-east" });
            AssertSent(rig, "POST", "/regions/player-areas", OrgKey,
                new JObject { ["playerIps"] = new JArray("203.0.113.10"), ["areas"] = new JArray("us-east") });
            Assert.AreEqual("NYC3", result.players.Single().region);
            Assert.IsTrue(result.players.Single().vpn);

            var one = new Rig().Answer(answer);
            var info = await one.Client.GetPlayerAreaAsync("203.0.113.10");
            AssertSent(one, "POST", "/regions/player-areas", OrgKey, new JObject { ["playerIps"] = new JArray("203.0.113.10") });
            Assert.AreEqual("us-east", info.area);
            Assert.IsTrue(info.vpn);

            // An older API sends no vpn: it reads false.
            var older = new Rig().Answer(new JObject
            {
                ["players"] = new JArray(new JObject { ["ip"] = "203.0.113.10", ["located"] = true, ["area"] = "us-east", ["region"] = "NYC3", ["countryCode"] = "US" })
            });
            Assert.IsFalse((await older.Client.GetPlayerAreaAsync("203.0.113.10")).vpn);

            // Checked before anything is sent, as before.
            var none = new Rig().Answer(answer);
            await Fails<ArgumentException>(none.Client.GetPlayerAreasAsync(new string[0]));
            Assert.AreEqual(0, none.Sent.Count);
        }

        [TestMethod]
        public async Task RegionsAreas()
        {
            var answer = new JObject { ["areas"] = new JArray(new JObject { ["id"] = "us-east", ["label"] = "US East", ["regions"] = new JArray("NYC3", "TOR1") }) };

            // A gameKey takes the API key along (a private game's own regions).
            var keyed = new Rig().Answer(answer);
            var result = await keyed.Client.GetRegionAreasAsync("my-game");
            AssertSent(keyed, "GET", "/regions/areas?gameKey=my-game", OrgKey);
            Assert.AreEqual("US East", result.areas.Single().label);

            // Without one, and for pools, the key goes nowhere.
            var plain = new Rig().Answer(answer);
            await plain.Client.GetRegionAreasAsync();
            AssertSent(plain, "GET", "/regions/areas", null);

            var pools = new Rig().Answer(answer);
            await pools.Client.GetRegionAreasAsync("my game", forPools: true);
            AssertSent(pools, "GET", "/regions/areas?gameKey=my%20game&for=pools", null);

            var empty = new Rig().Answer(new JObject());
            Assert.AreEqual(0, (await empty.Client.GetRegionAreasAsync()).areas.Count);

            var blank = new Rig().Answer(answer);
            await Fails<ArgumentException>(blank.Client.GetRegionAreasAsync("  "));
            Assert.AreEqual(0, blank.Sent.Count);
        }

        // ── Billing (8) ───────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task BillingGetCredits()
        {
            var rig = new Rig().Answer(new JObject { ["id"] = 0, ["balance"] = 120.5 });
            var balance = await rig.Client.GetCreditBalanceAsync();
            AssertSent(rig, "GET", "/credits", OrgKey);
            Assert.AreEqual(120.5f, balance.balance);
        }

        [TestMethod]
        public async Task BillingGetCreditStats()
        {
            var rig = new Rig().Answer(new JObject { ["balance"] = 120.5, ["monthlyUsage"] = 3 });
            var stats = await rig.Client.GetCreditStatsAsync();
            AssertSent(rig, "GET", "/credits/stats", OrgKey);
            Assert.AreEqual(3f, stats.monthlyUsage);
        }

        [TestMethod]
        public async Task BillingGetKeyOrgCredits()
        {
            // An org key whose org id is not resolved (no InitializeAsync): the key's own org.
            var rig = new Rig().Answer(new JObject { ["balance"] = 1, ["availableBalance"] = 1, ["subscriptionBalance"] = 0, ["adHocBalance"] = 1 });
            var stats = await rig.Client.GetOrgCreditBalanceAsync();
            AssertSent(rig, "GET", "/org/credits", OrgKey);
            Assert.AreEqual(1f, stats.availableBalance);
        }

        [TestMethod]
        public async Task BillingGetKeyOrgSubscriptions()
        {
            var rig = new Rig().Answer(new JArray(
                new JObject { ["id"] = 2, ["tier"] = "basic", ["status"] = "canceled" },
                new JObject { ["id"] = 1, ["tier"] = "pro", ["status"] = "active" }));
            var info = await rig.Client.GetOrgSubscriptionAsync();
            AssertSent(rig, "GET", "/org/subscription", OrgKey);
            Assert.AreEqual(1, info.current.id);
            Assert.AreEqual(2, info.all.Count);
        }

        [TestMethod]
        public async Task BillingGetOrgCredits()
        {
            var rig = new Rig().Answer(new JObject { ["balance"] = 1, ["autoBuyPack"] = new JObject { ["credits"] = 500 } });
            rig.Client.OrganizationId = 7;
            var stats = await rig.Client.GetOrgCreditBalanceAsync();
            AssertSent(rig, "GET", "/organizations/7/credits", OrgKey);
#pragma warning disable CS0618 // filled for code that still reads it
            Assert.AreEqual(500f, stats.autoBuyCreditAmount);
#pragma warning restore CS0618

            var explicitOrg = new Rig(PersonalKey).Answer(new JObject { ["balance"] = 1 });
            await explicitOrg.Client.GetOrgCreditBalanceAsync(8);
            AssertSent(explicitOrg, "GET", "/organizations/8/credits", PersonalKey);

            // A personal key with no org id: refused before anything is sent, as before.
            var noOrg = new Rig(PersonalKey).Answer(new JObject());
            await Fails<InvalidOperationException>(noOrg.Client.GetOrgCreditBalanceAsync());
            Assert.AreEqual(0, noOrg.Sent.Count);
        }

        [TestMethod]
        public async Task BillingGetOrgSubscription()
        {
            var rig = new Rig().Answer(new JObject { ["current"] = null, ["all"] = new JArray() });
            var info = await rig.Client.GetOrgSubscriptionAsync(7);
            AssertSent(rig, "GET", "/organizations/7/subscription", OrgKey);
            Assert.IsNull(info.current);
            Assert.AreEqual(0, info.all.Count);
        }

        [TestMethod]
        public async Task BillingGetSubscriptions()
        {
            var rig = new Rig().Answer(new JObject { ["current"] = new JObject { ["id"] = 3, ["status"] = "active" }, ["all"] = new JArray() });
            var details = await rig.Client.GetSubscriptionAsync();
            AssertSent(rig, "GET", "/subscriptions", OrgKey);
            Assert.AreEqual(3, details.current.id);
        }

        [TestMethod]
        public async Task BillingGetUsage()
        {
            var rig = new Rig().Answer(new JObject { ["currentInstances"] = 1 });
            var usage = await rig.Client.GetUsageStatsAsync();
            AssertSent(rig, "GET", "/subscriptions/usage", OrgKey);
            Assert.AreEqual(1, usage.currentInstances);
        }

        // ── Player servers (6) ────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task PlayerServersConnectStart()
        {
            var rig = new Rig().Answer(new JObject { ["authorizeUrl"] = "https://splattervault.com/connect/x", ["expiresIn"] = 600 });
            var state = new string('s', 16);
            var start = await rig.Client.StartPlayerConnectAsync(42, Player, "P1", "https://g.example/c", state);
            AssertSent(rig, "POST", "/studio/player-connect", OrgKey, new JObject
            {
                ["gameId"] = 42, ["playerId"] = Player, ["playerDisplayName"] = "P1", ["redirectUri"] = "https://g.example/c", ["state"] = state
            });
            Assert.AreEqual(600, start.expiresIn);

            var shortState = new Rig().Answer(new JObject());
            await Fails<ArgumentException>(shortState.Client.StartPlayerConnectAsync(42, Player, "P1", "https://g.example/c", "short"));
            Assert.AreEqual(0, shortState.Sent.Count);
        }

        [TestMethod]
        public async Task PlayerServersConnectExchange()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["playerId"] = Player, ["connected"] = true,
                ["spending"] = new JObject { ["enabled"] = true, ["monthlyLimit"] = 500, ["spentThisMonth"] = 0, ["remaining"] = 500 }
            });
            var connection = await rig.Client.ExchangePlayerConnectAsync("C", "https://g.example/c");
            AssertSent(rig, "POST", "/studio/player-connect/exchange", OrgKey, new JObject { ["code"] = "C", ["redirectUri"] = "https://g.example/c" });
            Assert.IsTrue(connection.connected);
            Assert.AreEqual(500.0, connection.spending.remaining);
        }

        [TestMethod]
        public async Task PlayerServersConnection()
        {
            var rig = new Rig().Answer(new JObject { ["playerId"] = Player, ["connected"] = false });
            var connection = await rig.Client.GetPlayerConnectionAsync(Player, 42);
            AssertSent(rig, "GET", "/studio/players/" + Player + "/connection?gameId=42", OrgKey);
            Assert.IsFalse(connection.connected);

            // A player id is escaped, never able to change the route.
            var odd = new Rig().Answer(new JObject { ["connected"] = false });
            await odd.Client.GetPlayerConnectionAsync("../../admin?x=1#y", 42);
            AssertSent(odd, "GET", "/studio/players/..%2F..%2Fadmin%3Fx%3D1%23y/connection?gameId=42", OrgKey);

            var blank = new Rig().Answer(new JObject());
            await Fails<ArgumentException>(blank.Client.GetPlayerConnectionAsync(" ", 42));
            await Fails<ArgumentException>(blank.Client.GetPlayerConnectionAsync(Player, 0));
            Assert.AreEqual(0, blank.Sent.Count);
        }

        [TestMethod]
        public async Task PlayerServersStart()
        {
            var rig = new Rig().Answer(new JObject { ["id"] = 9, ["status"] = "Pending", ["connection"] = null });
            var server = await rig.Client.StartPlayerServerAsync(Player, 42, 7);
            AssertSent(rig, "POST", "/studio/players/" + Player + "/servers", OrgKey, new JObject { ["gameId"] = 42, ["serverSizeId"] = 7 });
            Assert.AreEqual(9, server.id);
            Assert.IsNull(server.connection);
        }

        [TestMethod]
        public async Task PlayerServersList()
        {
            var rig = new Rig().Answer(new JArray(new JObject { ["id"] = 9, ["status"] = "Active" }));
            var servers = await rig.Client.ListPlayerServersAsync(Player, 42);
            AssertSent(rig, "GET", "/studio/players/" + Player + "/servers?gameId=42", OrgKey);
            Assert.AreEqual(9, servers.Single().id);
        }

        [TestMethod]
        public async Task PlayerServersStop()
        {
            var rig = new Rig().Answer(new JObject { ["id"] = 9, ["status"] = "Not Active" });
            var result = await rig.Client.StopPlayerServerAsync(Player, 9);
            AssertSent(rig, "POST", "/studio/players/" + Player + "/servers/9/stop", OrgKey, new JObject());
            Assert.AreEqual("Not Active", result.status);

            var bad = new Rig().Answer(new JObject());
            await Fails<ArgumentException>(bad.Client.StopPlayerServerAsync(Player, 0));
            Assert.AreEqual(0, bad.Sent.Count);
        }

        // ── Every call names its operation (its retry rule and timeout come from it) ─────────────────────────────────────

        [TestMethod]
        public async Task EveryExistingCallUsesItsOperation()
        {
            var calls = new List<(string Op, string Key, Func<SplatterVaultClient, Task> Call)>
            {
                ("sessions.createCredit", OrgKey, c => c.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g" })),
                ("sessions.listCredit", OrgKey, c => c.GetMySessionsAsync()),
                ("sessions.stopCredit", OrgKey, c => c.StopCreditSessionAsync(1)),
                ("sessions.renameCredit", OrgKey, c => c.UpdateCreditSessionFriendlyNameAsync(1, "n")),
                ("sessions.rescheduleCredit", OrgKey, c => c.UpdateCreditSessionScheduleAsync(1, DateTime.UtcNow)),
                ("sessions.cancelScheduledCredit", OrgKey, c => c.CancelCreditSessionScheduleAsync(1)),
                ("sessions.createSubscription", OrgKey, c => c.CreateSubscriptionSessionAsync(new CreateSessionRequest { gameKey = "g" })),
                ("sessions.listSubscription", OrgKey, c => c.GetMySessionsAsync()),
                ("sessions.stopSubscription", OrgKey, c => c.StopSubscriptionSessionAsync(1)),
                ("sessions.renameSubscription", OrgKey, c => c.UpdateSubscriptionSessionFriendlyNameAsync(1, "n")),
                ("sessions.rescheduleSubscription", OrgKey, c => c.UpdateSubscriptionSessionScheduleAsync(1, DateTime.UtcNow)),
                ("sessions.cancelScheduledSubscription", OrgKey, c => c.CancelSubscriptionSessionScheduleAsync(1)),
                ("sessions.deletePending", OrgKey, c => c.DeletePendingSessionAsync(1)),
                ("sessions.listMine", PersonalKey, c => c.GetMySessionsAsync()),
                ("sessions.get", OrgKey, c => c.GetSessionAsync(1)),
                ("games.getConfigurableArgs", OrgKey, c => c.GetConfigurableArgsAsync("g")),
                ("serverPools.claim", OrgKey, c => c.ClaimPoolServerAsync(1)),
                ("regions.playerAreas", OrgKey, c => c.GetPlayerAreasAsync(new[] { "203.0.113.1" })),
                ("regions.areas", OrgKey, c => c.GetRegionAreasAsync()),
                ("billing.getCredits", OrgKey, c => c.GetCreditBalanceAsync()),
                ("billing.getCreditStats", OrgKey, c => c.GetCreditStatsAsync()),
                ("billing.getKeyOrgCredits", OrgKey, c => c.GetOrgCreditBalanceAsync()),
                ("billing.getKeyOrgSubscriptions", OrgKey, c => c.GetOrgSubscriptionAsync()),
                ("billing.getOrgCredits", OrgKey, c => c.GetOrgCreditBalanceAsync(7)),
                ("billing.getOrgSubscription", OrgKey, c => c.GetOrgSubscriptionAsync(7)),
                ("billing.getSubscriptions", OrgKey, c => c.GetSubscriptionAsync()),
                ("billing.getUsage", OrgKey, c => c.GetUsageStatsAsync()),
                ("playerServers.connect.start", OrgKey, c => c.StartPlayerConnectAsync(42, Player, "P1", "https://g.example/c", new string('s', 16))),
                ("playerServers.connect.exchange", OrgKey, c => c.ExchangePlayerConnectAsync("C", "https://g.example/c")),
                ("playerServers.connection", OrgKey, c => c.GetPlayerConnectionAsync(Player, 42)),
                ("playerServers.start", OrgKey, c => c.StartPlayerServerAsync(Player, 42, 7)),
                ("playerServers.list", OrgKey, c => c.ListPlayerServersAsync(Player, 42)),
                ("playerServers.stop", OrgKey, c => c.StopPlayerServerAsync(Player, 9))
            };
            Assert.AreEqual(33, calls.Select(c => c.Op).Distinct().Count());

            foreach (var (op, key, call) in calls)
            {
                // Refused with 404 (never retried); the subscription list is reached once the credit list answers.
                var rig = new Rig(key).Route(r => op == "sessions.listSubscription" && FakeTransport.PathOf(r) == "/credits/sessions"
                    ? Http.Json(200, new JArray())
                    : Http.Error(404, "not_found", "Not found."));
                var error = await Fails(call(rig.Client));
                Assert.AreEqual(op, error.OperationId, op);
                var table = SvServerOperations.Get(op);
                var last = rig.Sent.Last();
                Assert.AreEqual(table.Method, last.Method, op);
                Assert.AreEqual("API Error: Not found.", error.Message, op);
                Assert.AreEqual(404, error.Status, op);
                Assert.AreEqual("not_found", error.ErrorCode, op);
            }
        }

        // ── Client set-up ─────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task InitializeReadsAuthMeAndTheOrgId()
        {
            var rig = new Rig().Answer(new JObject { ["type"] = "organization", ["organizationId"] = 501, ["organizationName"] = "Example Studio" });
            var context = await rig.Client.InitializeAsync();
            AssertSent(rig, "GET", "/auth/me", OrgKey);
            Assert.AreEqual(501, context.organizationId);
            Assert.AreEqual(501, rig.Client.OrganizationId);
            Assert.AreSame(context, rig.Client.AuthContext);

            // An org id set before is kept.
            var preset = new Rig().Answer(new JObject { ["organizationId"] = 501 });
            preset.Client.OrganizationId = 4;
            await preset.Client.InitializeAsync();
            Assert.AreEqual(4, preset.Client.OrganizationId);
        }

        [TestMethod]
        public async Task CreateAsyncWithOptions()
        {
            var transport = new FakeTransport { Handler = r => Http.Done(Http.Json(200, new JObject { ["organizationId"] = 501 })) };
            var client = await SplatterVaultClient.CreateAsync(OrgKey, new SvClientOptions { BaseUrl = FakeTransport.Base + "/", Transport = transport });
            Assert.AreEqual(FakeTransport.Base + "/auth/me", transport.Requests.Single().Url);
            Assert.AreEqual(501, client.OrganizationId);
            Assert.IsTrue(client.IsOrganizationKey);
            Assert.AreEqual(FakeTransport.Base, client.Http.BaseUrl);
        }

        [TestMethod]
        public async Task TheOldConstructorsUseTheDefaultTransport()
        {
            var transport = new FakeTransport { Handler = r => Http.Done(Http.Json(200, new JObject { ["balance"] = 2 })) };
            SplatterVaultClient.UseTestTransport(transport);

            var plain = new SplatterVaultClient(PersonalKey, FakeTransport.Base);
            Assert.IsFalse(plain.IsOrganizationKey);
            Assert.AreEqual(2f, (await plain.GetCreditBalanceAsync()).balance);
            Assert.AreEqual(FakeTransport.Base + "/credits", transport.Requests.Last().Url);
            Assert.AreEqual(PersonalKey, transport.Requests.Last().Headers["X-API-Key"]);

            var withOrg = new SplatterVaultClient(OrgKey, 7, FakeTransport.Base);
            Assert.AreEqual(7, withOrg.OrganizationId);
            await withOrg.GetOrgCreditBalanceAsync();
            Assert.AreEqual(FakeTransport.Base + "/organizations/7/credits", transport.Requests.Last().Url);

            // Plain http only for loopback, or with allowInsecureHttp, as before.
            var local = new SplatterVaultClient(OrgKey, "http://localhost:8790/rest/");
            Assert.AreEqual("http://localhost:8790/rest", local.Http.BaseUrl);
            Assert.AreEqual("http://dev.example/rest", new SplatterVaultClient(OrgKey, "http://dev.example/rest", true).Http.BaseUrl);
            Assert.ThrowsException<ArgumentException>(() => new SplatterVaultClient(OrgKey, "http://dev.example/rest"));
            Assert.AreEqual("API key is required", Assert.ThrowsException<ArgumentException>(() => new SplatterVaultClient("", "http://dev.example/rest")).Message);

            var created = await SplatterVaultClient.CreateAsync(OrgKey, FakeTransport.Base);
            Assert.AreEqual(FakeTransport.Base + "/auth/me", transport.Requests.Last().Url);
            Assert.IsNotNull(created.AuthContext);
        }

        [TestMethod]
        public async Task TheOptionsAreCheckedAndReadOnce()
        {
            var transport = new FakeTransport();
            Assert.ThrowsException<ArgumentException>(() => new SplatterVaultClient(OrgKey, new SvClientOptions { BaseUrl = "http://dev.example/rest", Transport = transport }));
            Assert.ThrowsException<ArgumentException>(() => new SplatterVaultClient(OrgKey, new SvClientOptions { BaseUrl = "ftp://x/rest", Transport = transport }));
            Assert.ThrowsException<ArgumentNullException>(() => new SplatterVaultClient(OrgKey, (SvClientOptions)null));
            Assert.ThrowsException<ArgumentException>(() => new SplatterVaultClient("", new SvClientOptions { Transport = transport }));
            // A key with a line break or a non-ASCII character is refused at once (before, every call failed).
            Assert.ThrowsException<ArgumentException>(() => new SplatterVaultClient(OrgKey + "\n", new SvClientOptions { Transport = transport }));

            var options = new SvClientOptions { BaseUrl = FakeTransport.Base + "/", Transport = transport };
            var client = new SplatterVaultClient(OrgKey, options);
            options.BaseUrl = "https://elsewhere.test/rest";
            Assert.AreEqual(FakeTransport.Base, client.Http.BaseUrl);

            // No transport in the options: the default one (UnityWebRequest in Unity); the caller's object is not changed.
            var fallback = new FakeTransport();
            SplatterVaultClient.UseTestTransport(fallback);
            var bare = new SvClientOptions { BaseUrl = FakeTransport.Base };
            await Fails(new SplatterVaultClient(OrgKey, bare).GetSessionAsync(1));
            Assert.AreEqual(1, fallback.Requests.Count);
            Assert.IsNull(bare.Transport);
        }

        [TestMethod]
        public void TheConstructorsBindAsBefore()
        {
            var transport = new FakeTransport();
            SplatterVaultClient.UseTestTransport(transport);

            // A literal null still binds the (apiKey, baseUrl) constructor and fails as it always did; it would not compile if
            // it were ambiguous with the options constructor.
            var nullUrl = Assert.ThrowsException<ArgumentException>(() => new SplatterVaultClient(OrgKey, null));
            Assert.AreEqual("baseUrl is required", nullUrl.Message);
            Assert.ThrowsException<ArgumentException>(() => SplatterVaultClient.CreateAsync(OrgKey, null).GetAwaiter().GetResult());

            var options = new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = transport };
            Assert.IsNull(new SplatterVaultClient(OrgKey, options).OrganizationId);
            // The org id, as the (apiKey, organizationId) constructor takes it.
            Assert.AreEqual(7, new SplatterVaultClient(OrgKey, options, 7).OrganizationId);
            Assert.AreEqual(7, new SplatterVaultClient(OrgKey, options, organizationId: 7).OrganizationId);
        }

        [TestMethod]
        public void TheOptionsBaseUrlIsCheckedAsNodeDoes()
        {
            var transport = new FakeTransport();
            SplatterVaultClient.UseTestTransport(transport);
            ArgumentException Refused(string url, bool insecure = false) => Assert.ThrowsException<ArgumentException>(() =>
                new SplatterVaultClient(OrgKey, new SvClientOptions { BaseUrl = url, Transport = transport, DangerouslyAllowInsecureHttp = insecure }));

            // Node's checkServiceUrl: no user name or password, query or fragment.
            Assert.AreEqual("BaseUrl must not hold a user name or password", Refused("https://user:pw@api.test/rest").Message);
            Assert.AreEqual("BaseUrl must not hold a user name or password", Refused("https://user@api.test/rest").Message);
            Assert.AreEqual("BaseUrl must not have a query or a fragment", Refused("https://api.test/rest?x=1").Message);
            Assert.AreEqual("BaseUrl must not have a query or a fragment", Refused("https://api.test/rest#top").Message);
            Assert.AreEqual("BaseUrl is required", Refused(" ").Message);

            // Plain http: loopback, or the setting the options have, which the refusal names.
            var http = Refused("http://dev.example/rest");
            StringAssert.Contains(http.Message, "DangerouslyAllowInsecureHttp");
            Assert.IsFalse(http.Message.Contains("allowInsecureHttp for development"));
            var dev = new SplatterVaultClient(OrgKey, new SvClientOptions { BaseUrl = "http://dev.example/rest/", Transport = transport, DangerouslyAllowInsecureHttp = true });
            Assert.AreEqual("http://dev.example/rest", dev.Http.BaseUrl);
            Assert.AreEqual("http://127.0.0.1:8790/rest", new SplatterVaultClient(OrgKey, new SvClientOptions { BaseUrl = "http://127.0.0.1:8790/rest", Transport = transport }).Http.BaseUrl);
            Assert.AreEqual("http://[::1]:8790/rest", new SplatterVaultClient(OrgKey, new SvClientOptions { BaseUrl = "http://[::1]:8790/rest", Transport = transport }).Http.BaseUrl);

            // The string constructors stay as lenient as before, and their refusal names allowInsecureHttp.
            Assert.AreEqual("https://api.test/rest?x=1", new SplatterVaultClient(OrgKey, "https://api.test/rest?x=1").Http.BaseUrl);
            Assert.AreEqual("https://user@api.test/rest", new SplatterVaultClient(OrgKey, "https://user@api.test/rest").Http.BaseUrl);
            var old = Assert.ThrowsException<ArgumentException>(() => new SplatterVaultClient(OrgKey, "http://dev.example/rest"));
            Assert.AreEqual("baseUrl must use https: the API key travels on it (http:// only for localhost, or with allowInsecureHttp for development).", old.Message);
            Assert.AreEqual("http://dev.example/rest", new SplatterVaultClient(OrgKey, 7, "http://dev.example/rest", true).Http.BaseUrl);
        }

        [TestMethod]
        public async Task AnUnsupportedPlatformFailsAtOnce()
        {
            // What the Unity part of the client does in a WebGL build when the options name no transport.
            const string reason = "WebGL builds cannot call the SplatterVault API: browsers block it (CORS).";
            SplatterVaultClient.UseTestDefault(settings => SplatterVaultClient.UseUnsupportedPlatform(settings, reason));

            var client = new SplatterVaultClient(OrgKey, FakeTransport.Base);
            string reported = null;
            var started = DateTime.UtcNow;
            var error = await Fails(client.GetCreditBalanceAsync(onError: m => reported = m));
            // A read, yet one send: no wait to send it again.
            Assert.AreEqual(1, error.Attempts);
            Assert.IsTrue(DateTime.UtcNow - started < TimeSpan.FromMilliseconds(400), "failed at once");
            Assert.IsTrue(error.IsNetworkError);
            StringAssert.Contains(error.Message, reason);
            Assert.AreEqual(error.Message, reported);

            // Options that name a transport keep it, and their retries.
            var own = new Rig().Answers(Http.Json(503, new JObject { ["error"] = "unavailable" }), Http.Json(200, new JObject { ["balance"] = 1 }));
            Assert.AreEqual(1f, (await own.Client.GetCreditBalanceAsync()).balance);
            Assert.AreEqual(2, own.Sent.Count);
        }

        [TestMethod]
        public async Task RoutesOutsideTheTableAreOnlyAuthMe()
        {
            // Every SvServerOperation the code holds besides the table's: exactly { auth.me }.
            var outside = typeof(SvServerOperations)
                .GetProperties(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                .Where(p => p.PropertyType == typeof(SvServerOperation))
                .Select(p => (SvServerOperation)p.GetValue(null))
                .Concat(typeof(SvServerOperations)
                    .GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                    .Where(f => f.FieldType == typeof(SvServerOperation))
                    .Select(f => (SvServerOperation)f.GetValue(null)))
                .Distinct() // a property and its backing field hold the same one
                .Where(op => !SvServerOperations.All.ContainsKey(op.Id) || !ReferenceEquals(SvServerOperations.All[op.Id], op))
                .Select(op => op.Id)
                .ToList();
            CollectionAssert.AreEqual(new[] { "auth.me" }, outside);
            Assert.IsFalse(SvServerOperations.All.ContainsKey("auth.me"));
            var me = SvServerOperations.AuthMe;
            Assert.AreEqual("GET", me.Method);
            Assert.AreEqual("/auth/me", me.Path);
            Assert.AreEqual(SvRetryMode.Safe, me.Retry);
            Assert.IsFalse(me.Public, "keyed");

            // No other type keeps a route of its own (the client has none); compiler-made types only hold what they are handed.
            foreach (var type in typeof(SplatterVaultClient).Assembly.GetTypes().Where(t => t != typeof(SvServerOperations) &&
                         !t.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)))
            {
                var held = type.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
                    .Where(f => f.FieldType == typeof(SvServerOperation));
                Assert.IsFalse(held.Any(), type.FullName + " holds an operation outside SvServerOperations");
            }

            // And nothing in the package makes one: only the table's file constructs operations.
            var runtime = System.IO.Path.GetDirectoryName(FindUp(System.IO.Path.Combine("Runtime", "SplatterVaultClient.cs")));
            var makers = System.IO.Directory.GetFiles(runtime, "*.cs", System.IO.SearchOption.AllDirectories)
                .Concat(System.IO.Directory.GetFiles(System.IO.Path.Combine(runtime, "..", "Core"), "*.cs", System.IO.SearchOption.AllDirectories))
                .Where(f => System.IO.File.ReadAllText(f).Contains("new SvServerOperation("))
                .Select(System.IO.Path.GetFileName)
                .ToList();
            CollectionAssert.AreEqual(new[] { "SvServerOperations.cs" }, makers);

            // The sender sends an operation only below the base URL.
            var transport = new FakeTransport();
            var sender = new SvServerHttp(OrgKey, new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = transport });
            foreach (var path in new[] { "auth/me", "https://evil.test/x", "", null })
            {
                var odd = new SvServerOperation("odd", "GET", path, SvRetryMode.Safe, null, false, false, false);
                await Fails<ArgumentException>(sender.SendAsync(odd, null, CancellationToken.None));
            }
            Assert.AreEqual(0, transport.Requests.Count);
        }

        private static string FindUp(string relative)
        {
            var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = System.IO.Path.Combine(dir.FullName, relative);
                if (System.IO.File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            throw new System.IO.FileNotFoundException("Not found above the test binaries: " + relative);
        }

        [TestMethod]
        public async Task TimeoutsAreNodes()
        {
            var rig = new Rig().Route(r => r.Method == "GET" ? Http.Json(200, Session()) : Http.Json(201, Session()));
            await rig.Client.GetSessionAsync(1);
            await rig.Client.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g" });
            Assert.AreEqual(TimeSpan.FromSeconds(30), rig.Sent[0].Timeout);
            Assert.AreEqual(TimeSpan.FromSeconds(60), rig.Sent[1].Timeout);

            var longer = new Rig(tweak: o => o.Timeout = TimeSpan.FromSeconds(90)).Answer(Session());
            await longer.Client.StopSubscriptionSessionAsync(1);
            Assert.AreEqual(TimeSpan.FromSeconds(90), longer.Sent[0].Timeout);
        }

        [TestMethod]
        public async Task DeletePendingIsSlowLikeStop()
        {
            // At least 60 s (the Slow class, like the stop calls), never less; a longer client timeout still wins.
            var rig = new Rig().Answer(new JObject { ["message"] = "Session deleted and droplet destroyed", ["session"] = Session(status: "Not Active") });
            await rig.Client.DeletePendingSessionAsync(1);
            await rig.Client.StopCreditSessionAsync(1);
            Assert.AreEqual(TimeSpan.FromSeconds(60), rig.Sent[0].Timeout);
            Assert.AreEqual(rig.Sent[1].Timeout, rig.Sent[0].Timeout);
            Assert.AreEqual(60000, SvServerOperations.Get("sessions.deletePending").TimeoutMs);

            var longer = new Rig(tweak: o => o.Timeout = TimeSpan.FromSeconds(90)).Answer(new JObject { ["session"] = Session(status: "Not Active") });
            await longer.Client.DeletePendingSessionAsync(1);
            Assert.AreEqual(TimeSpan.FromSeconds(90), longer.Sent[0].Timeout);
        }

        [TestMethod]
        public async Task ServerSizeReadsTheOrganizationRateFields()
        {
            // An organization pays: the billed rate after its discount, the list rate and the discount.
            var orgPaid = Session(status: "Active");
            orgPaid["serverSize"] = new JObject
            {
                ["id"] = 4, ["friendlyName"] = "Small", ["creditsPerMinute"] = 0.0201, ["listCreditsPerMinute"] = 0.0223, ["discountPercent"] = 10
            };
            var size = (await new Rig().Answer(orgPaid).Client.GetSessionAsync(4211)).serverSize;
            Assert.AreEqual(0.0201f, size.creditsPerMinute);
            Assert.AreEqual(0.0223f, size.listCreditsPerMinute);
            Assert.AreEqual(10f, size.discountPercent);

            // A person pays: neither field is sent.
            var personal = Session(status: "Active");
            personal["serverSize"] = new JObject { ["id"] = 4, ["friendlyName"] = "Small", ["creditsPerMinute"] = 0.0223 };
            var plain = (await new Rig().Answer(personal).Client.GetSessionAsync(4211)).serverSize;
            Assert.AreEqual(0.0223f, plain.creditsPerMinute);
            Assert.IsNull(plain.listCreditsPerMinute);
            Assert.IsNull(plain.discountPercent);
        }

        // ── Errors, retries, cancellation ─────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task ExistingErrorsKeepApiErrorMessage()
        {
            var answers = new[]
            {
                // The studio services' shape: the message alone.
                Http.Json(402, new JObject { ["error"] = "insufficient_credits", ["message"] = "Not enough credits.", ["buyUrl"] = "https://splattervault.com/buy?g=42" }),
                // The framework's shape: name first.
                Http.Json(404, new JObject { ["name"] = "NOT_FOUND", ["message"] = "Resource \"/rest/x\" not found", ["status"] = 404, ["errors"] = new JArray() }),
                // A validation answer whose errors are objects: quoted whole, as before.
                Http.Json(400, new JObject
                {
                    ["name"] = "AJV_VALIDATION_ERROR", ["message"] = "Bad request", ["status"] = 400,
                    ["errors"] = new JArray(new JObject { ["keyword"] = "required" })
                }),
                // A ban (a message of its own).
                Http.Json(403, new JObject { ["banned"] = true, ["type"] = "platform", ["message"] = "Banned until Friday." })
            };

            foreach (var answer in answers)
            {
                var rig = new Rig().Answers(answer);
                string reported = null;
                var error = await Fails(rig.Client.StartPlayerServerAsync(Player, 42, 7, onError: m => reported = m));
                // The very message the client built before (Models.cs ApiFailure.From, from the same answer).
                var before = ApiFailure.From(answer.Status, answer.Body, "HTTP/1.1 " + answer.Status);
                Assert.AreEqual(before.Message, error.Message, answer.Body);
                Assert.AreEqual(error.Message, reported);
                Assert.AreEqual(before.Status, error.Status);
                Assert.AreEqual(before.ErrorName, error.ErrorName);
                Assert.AreEqual(before.BuyUrl, error.BuyUrl);
                Assert.AreEqual(1, rig.Sent.Count, "a refused start is not sent again");
            }

            var credits = new Rig().Answers(answers[0]);
            var refused = await Fails(credits.Client.StartPlayerServerAsync(Player, 42, 7));
            Assert.AreEqual("API Error: Not enough credits.", refused.Message);
            Assert.AreEqual("insufficient_credits", refused.ErrorCode);
            Assert.IsTrue(refused.Is("insufficient_credits"));
            Assert.AreEqual("https://splattervault.com/buy?g=42", refused.BuyUrl);
            Assert.AreEqual("playerServers.start", refused.OperationId);
            Assert.AreEqual("POST", refused.Method);
            Assert.AreEqual("/studio/players/" + Player + "/servers", refused.Path);
            Assert.AreEqual(1, refused.Attempts);

            var named = new Rig().Answers(answers[1]);
            var notFound = await Fails(named.Client.GetSessionAsync(5));
            Assert.AreEqual("API Error: NOT_FOUND: Resource \"/rest/x\" not found", notFound.Message);
            Assert.AreEqual("NOT_FOUND", notFound.ErrorName);
            Assert.IsNull(notFound.ErrorCode);

            // The request id of the answer is kept.
            var traced = new Rig().Answers(Http.Json(409, new JObject { ["error"] = "busy", ["message"] = "Try again." }, ("x-request-id", "req-7")));
            Assert.AreEqual("req-7", (await Fails(traced.Client.ClaimPoolServerAsync(3))).RequestId);

            // An answer that is not JSON (a proxy's page) is never quoted now: the status says what happened.
            var html = new Rig().Answers(new SvHttpResponse(502, "<html>Bad gateway</html>"));
            var gateway = await Fails(html.Client.GetCreditBalanceAsync());
            Assert.AreEqual("API Error: HTTP 502", gateway.Message);
            Assert.AreEqual(502, gateway.Status);

            // A redirect is an SvApiException (an Exception, as before), never followed, with the sentence it always had.
            var moved = new Rig().Answers(new SvHttpResponse(301, "", new Dictionary<string, string> { ["Location"] = "https://evil.test/" }));
            var redirect = await Fails(moved.Client.GetCreditBalanceAsync());
            Assert.AreEqual(SvApiException.RedirectNotFollowedCode, redirect.ErrorCode);
            Assert.AreEqual("API Error: the API answered with a redirect (HTTP 301). The client never follows redirects " +
                            "(the API key must not travel to another address): check baseUrl.", redirect.Message);
            Assert.AreEqual(301, redirect.Status);
            Assert.AreEqual("https://evil.test/", (string)redirect.Details["location"]);
            Assert.AreEqual(1, moved.Sent.Count);
        }

        [TestMethod]
        public async Task NetworkFailureIsFlaggedNetworkError()
        {
            var rig = new Rig();
            rig.Transport.Handler = r => Http.NetworkFailure();
            string reported = null;
            var error = await Fails(rig.Client.GetCreditBalanceAsync(onError: m => reported = m));
            Assert.AreEqual(0, error.Status);
            Assert.AreEqual(SvApiException.NetworkErrorCode, error.ErrorCode);
            Assert.IsTrue(error.IsNetworkError);
            Assert.IsTrue(error.IsTransient);
            StringAssert.StartsWith(error.Message, "API Error: ");
            // The transport's own words, as before.
            StringAssert.Contains(error.Message, "connection reset");
            Assert.AreEqual(error.Message, reported);
            // A read is sent again: 3 sends in all.
            Assert.AreEqual(3, rig.Sent.Count);
            Assert.AreEqual(3, error.Attempts);
            Assert.IsFalse(error.IsOutcomeUnknown);

            // A create is not: it may have been applied.
            var create = new Rig();
            create.Transport.Handler = r => Http.NetworkFailure();
            var lost = await Fails(create.Client.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g" }));
            Assert.IsTrue(lost.IsNetworkError);
            Assert.IsTrue(lost.IsOutcomeUnknown);
            Assert.AreEqual(1, create.Sent.Count);

            // No answer in time.
            var slow = new Rig();
            slow.Transport.Handler = r => Task.FromException<SvHttpResponse>(new SvTransportException(SvTransportFailure.Timeout, "no answer in time"));
            var timedOut = await Fails(slow.Client.GetSessionAsync(1));
            Assert.AreEqual(SvApiException.TimeoutCode, timedOut.ErrorCode);
            Assert.IsTrue(timedOut.IsNetworkError);
        }

        [TestMethod]
        public async Task RetryAfterIsKept()
        {
            // Longer than the SDK waits by itself (10 s): not sent again, and the wait is on the error.
            var rig = new Rig().Answers(Http.Json(429, new JObject { ["error"] = "rate_limited", ["message"] = "Slow down." }, ("Retry-After", "30")));
            var error = await Fails(rig.Client.GetPlayerAreasAsync(new[] { "203.0.113.1" }));
            Assert.AreEqual(TimeSpan.FromSeconds(30), error.RetryAfter);
            Assert.AreEqual("API Error: Slow down.", error.Message);
            Assert.AreEqual(1, rig.Sent.Count);

            // A write is not sent again, whatever the wait.
            var write = new Rig().Answers(Http.Json(429, new JObject { ["error"] = "rate_limited", ["message"] = "Slow down." }, ("Retry-After", "2")));
            var refused = await Fails(write.Client.StartPlayerServerAsync(Player, 42, 7));
            Assert.AreEqual(TimeSpan.FromSeconds(2), refused.RetryAfter);
            Assert.AreEqual(1, write.Sent.Count);

            // A read waits it out, then is sent again.
            var read = new Rig().Answers(
                Http.Json(429, new JObject { ["error"] = "rate_limited", ["message"] = "Slow down." }, ("Retry-After", "2")),
                Http.Json(200, new JObject { ["balance"] = 3 }));
            Assert.AreEqual(3f, (await read.Client.GetCreditBalanceAsync()).balance);
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(2) }, read.Waits);
        }

        [TestMethod]
        public async Task GetsAreRetriedOn503()
        {
            var unavailable = Http.Json(503, new JObject { ["error"] = "unavailable", ["message"] = "Try again." });
            var rig = new Rig().Answers(unavailable, unavailable, Http.Json(200, Session(status: "Active")));
            GameSession called = null;
            var session = await rig.Client.GetSessionAsync(4211, s => called = s);
            Assert.AreEqual("Active", session.status);
            Assert.AreSame(session, called);
            Assert.AreEqual(3, rig.Sent.Count);
            CollectionAssert.AreEqual(new[] { TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1) }, rig.Waits);

            // Three 503s: the last one is the error.
            var down = new Rig().Answers(unavailable);
            var error = await Fails(down.Client.GetMySessionsAsync());
            Assert.AreEqual(503, error.Status);
            Assert.AreEqual(3, error.Attempts);
            Assert.AreEqual("API Error: Try again.", error.Message);
        }

        [TestMethod]
        public async Task CreateIsNotRetried()
        {
            var rig = new Rig().Answers(Http.Json(503, new JObject { ["error"] = "unavailable", ["message"] = "Try again." }));
            var error = await Fails(rig.Client.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g" }));
            Assert.AreEqual(503, error.Status);
            Assert.AreEqual(1, rig.Sent.Count);
            Assert.IsFalse(error.IsOutcomeUnknown, "a 503 says it was not applied");

            // A 500 may have been applied: not sent again, and the error says so.
            foreach (var call in new Func<SplatterVaultClient, Task>[]
            {
                c => c.CreateSubscriptionSessionAsync(new CreateSessionRequest { gameKey = "g" }),
                c => c.StopCreditSessionAsync(1),
                c => c.DeletePendingSessionAsync(1),
                c => c.ClaimPoolServerAsync(1),
                c => c.StartPlayerServerAsync(Player, 42, 7)
            })
            {
                var broken = new Rig().Answers(Http.Json(500, new JObject { ["error"] = "internal", ["message"] = "Oops." }));
                var unknown = await Fails(call(broken.Client));
                Assert.IsTrue(unknown.IsOutcomeUnknown, unknown.OperationId);
                Assert.AreEqual(1, broken.Sent.Count, unknown.OperationId);
                Assert.AreEqual("API Error: Oops.", unknown.Message);
            }
        }

        /// <summary>A transport that never answers until its token is cancelled.</summary>
        private sealed class HangingTransport : ISvHttpTransport
        {
            public int Sent;
            public readonly TaskCompletionSource<bool> Started = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task<SvHttpResponse> SendAsync(SvHttpRequest request, CancellationToken cancellationToken)
            {
                Interlocked.Increment(ref Sent);
                var answer = new TaskCompletionSource<SvHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
                cancellationToken.Register(() => answer.TrySetCanceled(cancellationToken));
                Started.TrySetResult(true);
                return answer.Task;
            }
        }

        [TestMethod]
        public async Task CancellationTokenIsHonored()
        {
            // Already cancelled: nothing is sent; onError hears of it, and the exception is thrown as usual.
            var rig = new Rig().Answer(new JObject { ["balance"] = 1 });
            string reported = null;
            var cancelled = new CancellationToken(true);
            var before = await Fails<OperationCanceledException>(rig.Client.GetCreditBalanceAsync(onError: m => reported = m, cancellationToken: cancelled));
            Assert.AreEqual(0, rig.Sent.Count);
            Assert.AreEqual(before.Message, reported);
            Assert.AreEqual(SvApiException.AbortedCode, ((SvApiException)before.InnerException).ErrorCode);

            // Cancelled while a create is out: it may have arrived.
            var hanging = new HangingTransport();
            var client = new SplatterVaultClient(OrgKey, new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = hanging });
            using (var cts = new CancellationTokenSource())
            {
                var create = client.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g" }, cancellationToken: cts.Token);
                await hanging.Started.Task;
                cts.Cancel();
                var during = await Fails<OperationCanceledException>(create);
                var inner = (SvApiException)during.InnerException;
                Assert.AreEqual(SvApiException.AbortedCode, inner.ErrorCode);
                Assert.IsTrue(inner.IsOutcomeUnknown);
                Assert.AreEqual("sessions.createCredit", inner.OperationId);
                Assert.AreEqual(1, hanging.Sent);
            }

            // Every existing call takes the token, the routers and the two-request list included.
            var token = new CancellationToken(true);
            var any = new Rig().Answer(new JObject());
            var all = new List<Task>
            {
                any.Client.InitializeAsync(token),
                any.Client.CreateSessionAsync(new CreateSessionRequest(), cancellationToken: token),
                any.Client.CreateCreditSessionAsync(new CreateSessionRequest(), cancellationToken: token),
                any.Client.CreateSubscriptionSessionAsync(new CreateSessionRequest(), cancellationToken: token),
                any.Client.GetSessionAsync(1, cancellationToken: token),
                any.Client.GetMySessionsAsync(cancellationToken: token),
                any.Client.StopCreditSessionAsync(1, cancellationToken: token),
                any.Client.StopSubscriptionSessionAsync(1, cancellationToken: token),
                any.Client.StopSessionAsync(new GameSession { id = 1 }, cancellationToken: token),
                any.Client.DeletePendingSessionAsync(1, cancellationToken: token),
                any.Client.UpdateCreditSessionFriendlyNameAsync(1, "n", cancellationToken: token),
                any.Client.UpdateSubscriptionSessionFriendlyNameAsync(1, "n", cancellationToken: token),
                any.Client.UpdateSessionFriendlyNameAsync(new GameSession { id = 1 }, "n", cancellationToken: token),
                any.Client.UpdateCreditSessionScheduleAsync(1, cancellationToken: token),
                any.Client.CancelCreditSessionScheduleAsync(1, cancellationToken: token),
                any.Client.UpdateSubscriptionSessionScheduleAsync(1, cancellationToken: token),
                any.Client.CancelSubscriptionSessionScheduleAsync(1, cancellationToken: token),
                any.Client.UpdateSessionScheduleAsync(new GameSession { id = 1 }, cancellationToken: token),
                any.Client.CancelSessionScheduleAsync(new GameSession { id = 1 }, cancellationToken: token),
                any.Client.ClaimPoolServerAsync(1, cancellationToken: token),
                any.Client.GetRegionAreasAsync(cancellationToken: token),
                any.Client.GetPlayerAreasAsync(new[] { "203.0.113.1" }, cancellationToken: token),
                any.Client.GetPlayerAreaAsync("203.0.113.1", cancellationToken: token),
                any.Client.GetCreditBalanceAsync(cancellationToken: token),
                any.Client.GetCreditStatsAsync(cancellationToken: token),
                any.Client.GetSubscriptionAsync(cancellationToken: token),
                any.Client.GetUsageStatsAsync(cancellationToken: token),
                any.Client.GetOrgCreditBalanceAsync(7, cancellationToken: token),
                any.Client.GetOrgSubscriptionAsync(7, cancellationToken: token),
                any.Client.GetConfigurableArgsAsync("g", cancellationToken: token),
                any.Client.StartPlayerConnectAsync(42, Player, "P1", "https://g.example/c", new string('s', 16), cancellationToken: token),
                any.Client.ExchangePlayerConnectAsync("C", "https://g.example/c", cancellationToken: token),
                any.Client.GetPlayerConnectionAsync(Player, 42, cancellationToken: token),
                any.Client.StartPlayerServerAsync(Player, 42, 7, cancellationToken: token),
                any.Client.ListPlayerServersAsync(Player, 42, cancellationToken: token),
                any.Client.StopPlayerServerAsync(Player, 9, cancellationToken: token),
                SplatterVaultClient.CreateAsync(OrgKey, new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = any.Transport }, token)
            };
            foreach (var task in all) await Fails<OperationCanceledException>(task);
            Assert.AreEqual(0, any.Sent.Count);

            // Cancelled while waiting to send a read again.
            var retrying = new Rig().Answers(Http.Json(503, new JObject { ["error"] = "unavailable" }));
            using (var cts = new CancellationTokenSource())
            {
                retrying.Transport.Handler = r =>
                {
                    cts.Cancel();
                    return Http.Done(Http.Json(503, new JObject { ["error"] = "unavailable" }));
                };
                await Fails<OperationCanceledException>(retrying.Client.GetSessionAsync(1, cancellationToken: cts.Token));
                Assert.AreEqual(1, retrying.Sent.Count);
            }
        }
    }
}
