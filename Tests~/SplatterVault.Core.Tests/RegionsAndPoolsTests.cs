using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Task 5 of the Node parity work: the small new calls GetNearestRegionsAsync (regions.nearest, public: no key),
    /// GetReadyTimesAsync (regions.readyTimes) and ListServerPoolsAsync (serverPools.list), and the browser URL of a
    /// connection. Ports Node 0.8.0's test/ready-times.test.ts, the nearest/pool cases of test/methods.test.ts,
    /// test/release-0.2.0.test.ts and test/region-areas.test.ts, against a fake transport (nothing here calls a server).
    /// </summary>
    [TestClass]
    public class RegionsAndPoolsTests
    {
        private const string Key = "sv_org_test_0123456789abcdef";

        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly List<TimeSpan> Waits = new List<TimeSpan>();
            public DateTimeOffset Now = DateTimeOffset.Parse("2026-12-05T10:00:00Z");
            public readonly SplatterVaultClient Client;

            public Rig()
            {
                var options = new SvClientOptions
                {
                    BaseUrl = FakeTransport.Base,
                    Transport = Transport,
                    Clock = () => Now,
                    Delay = (wait, ct) =>
                    {
                        Waits.Add(wait);
                        return Task.CompletedTask;
                    }
                };
                options.Retry.Jitter = 0;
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

        // ── regions.nearest ─────────────────────────────────────────────────────────────────────────────────────────────

        private static JObject Ranking() => new JObject
        {
            ["regions"] = new JArray(new JObject { ["slug"] = "NYC3", ["name"] = "New York 3" }, new JObject { ["slug"] = "TOR1", ["name"] = "Toronto 1" }),
            ["basis"] = "players",
            ["playersLocated"] = 2
        };

        [TestMethod]
        public async Task NearestSendsNoKey()
        {
            // A public route: sent WITHOUT the API key, and (a lookup) sent again after a transient failure.
            var rig = new Rig().Answers(Http.Json(503, new JObject { ["name"] = "x", ["message"] = "busy" }), Http.Json(200, Ranking()));
            var answer = await rig.Client.GetNearestRegionsAsync(new[] { "198.51.100.23", "2001:db8::1" });
            Assert.AreEqual(2, rig.Sent.Count, "a lookup is retried after a transient failure");
            foreach (var r in rig.Sent)
            {
                Assert.AreEqual("POST", r.Method);
                Assert.AreEqual(FakeTransport.Base + "/regions/nearest", r.Url);
                Assert.IsFalse(r.Headers.ContainsKey("X-API-Key"), "no API key on a public route");
                Assert.IsFalse(r.Headers.ContainsKey("Authorization"));
                Assert.AreEqual("application/json", r.Headers["Content-Type"]);
                Assert.IsTrue(JToken.DeepEquals(new JObject { ["playerIps"] = new JArray("198.51.100.23", "2001:db8::1") }, Body(r)), r.Body);
            }
            Assert.AreEqual("players", answer.basis);
            Assert.AreEqual(2, answer.playersLocated);
            CollectionAssert.AreEqual(new[] { "NYC3", "TOR1" }, answer.regions.Select(x => x.slug).ToArray());
            Assert.AreEqual("New York 3", answer.regions[0].name);
        }

        [TestMethod]
        public async Task NearestWithoutAddressesSendsAnEmptyObject()
        {
            var rig = new Rig().Answer(new JObject { ["regions"] = new JArray(), ["basis"] = "requester", ["playersLocated"] = 0 });
            var answer = await rig.Client.GetNearestRegionsAsync();
            Assert.IsTrue(JToken.DeepEquals(new JObject(), Body(rig.Sent.Single())), rig.Sent[0].Body);
            Assert.AreEqual("requester", answer.basis);
            Assert.AreEqual(0, answer.regions.Count);

            // An empty list is sent as one, as Node does.
            var empty = new Rig().Answer(Ranking());
            await empty.Client.GetNearestRegionsAsync(new string[0]);
            Assert.IsTrue(JToken.DeepEquals(new JObject { ["playerIps"] = new JArray() }, Body(empty.Sent.Single())));
        }

        [TestMethod]
        public async Task NearestEachRowHasItsArea()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["regions"] = new JArray(new JObject { ["slug"] = "TOR1", ["name"] = "Toronto 1", ["area"] = "us-east" },
                    new JObject { ["slug"] = "VJNB", ["name"] = "Johannesburg", ["area"] = null }),
                ["basis"] = "players",
                ["playersLocated"] = 1
            });
            var answer = await rig.Client.GetNearestRegionsAsync(new[] { "198.51.100.23" });
            CollectionAssert.AreEqual(new[] { "us-east", null }, answer.regions.Select(r => r.area).ToArray());
        }

        [TestMethod]
        public async Task NearestRefusesMoreThan32AddressesOrANullOneBeforeSending()
        {
            Assert.AreEqual(32, SplatterVaultClient.MaxPlayerIps);
            var rig = new Rig().Answer(Ranking());
            string reported = null;
            await Fails<ArgumentException>(rig.Client.GetNearestRegionsAsync(Enumerable.Range(0, 33).Select(i => "198.51.100." + i).ToList(), onError: m => reported = m));
            Assert.IsNotNull(reported, "onError hears of it");
            await Fails<ArgumentException>(rig.Client.GetNearestRegionsAsync(new[] { "198.51.100.1", null }));
            Assert.AreEqual(0, rig.Sent.Count);
            // 32 is fine.
            await rig.Client.GetNearestRegionsAsync(Enumerable.Range(0, 32).Select(i => "198.51.100." + i).ToList());
            Assert.AreEqual(1, rig.Sent.Count);
        }

        [TestMethod]
        public async Task NearestRateLimiter429HasNoCodeTheSentenceAndRetryAfter()
        {
            var rig = new Rig();
            var reset = (rig.Now.ToUnixTimeSeconds() + 42).ToString();
            rig.Answers(Http.Json(429, new JObject { ["success"] = false, ["error"] = "Too many requests. Please try again later." },
                ("x-ratelimit-limit", "120"), ("x-ratelimit-remaining", "0"), ("x-ratelimit-reset", reset)));
            var error = await Fails<SvApiException>(rig.Client.GetNearestRegionsAsync(new[] { "198.51.100.23" }));
            Assert.AreEqual(429, error.Status);
            Assert.IsNull(error.ErrorCode);
            Assert.AreEqual(TimeSpan.FromSeconds(42), error.RetryAfter);
            Assert.IsTrue(error.IsTransient);
            StringAssert.Contains(error.Message, "Too many requests. Please try again later.");
            StringAssert.StartsWith(error.Message, "API Error: ");
            Assert.AreEqual(1, rig.Sent.Count, "42 s is longer than the longest Retry-After the SDK waits out (10 s): thrown");
        }

        // ── regions.readyTimes ──────────────────────────────────────────────────────────────────────────────────────────

        private static JObject ReadyTimes() => new JObject
        {
            ["windowDays"] = 14,
            ["minSessions"] = 5,
            ["computedAt"] = "2026-12-09T12:00:00.000Z",
            ["regions"] = new JArray(
                new JObject
                {
                    ["region"] = "NYC3", ["area"] = "us-east", ["enoughData"] = true, ["medianSeconds"] = 12.4, ["warmMedianSeconds"] = 9.6,
                    ["coldMedianSeconds"] = 66.2, ["serverWaitingNow"] = false
                },
                new JObject
                {
                    ["region"] = "VSAO", ["area"] = "latam", ["enoughData"] = false, ["medianSeconds"] = null, ["warmMedianSeconds"] = null,
                    ["coldMedianSeconds"] = null, ["serverWaitingNow"] = false, ["estimatedSeconds"] = 210, ["estimated"] = true
                })
        };

        [TestMethod]
        public async Task ReadyTimesIsAKeyedGetNamingTheGameByKey()
        {
            Assert.AreEqual("GET", SvServerOperations.Get("regions.readyTimes").Method);
            Assert.AreEqual(SvRetryMode.Safe, SvServerOperations.Get("regions.readyTimes").Retry);
            var rig = new Rig().Answer(ReadyTimes());
            ReadyTimesAnswer seen = null;
            var answer = await rig.Client.GetReadyTimesAsync(new ReadyTimesGame { gameKey = "k" }, onSuccess: a => seen = a);
            var r = rig.Sent.Single();
            Assert.AreEqual("GET", r.Method);
            Assert.AreEqual(FakeTransport.Base + "/regions/ready-times?gameKey=k", r.Url);
            Assert.AreEqual(Key, r.Headers["X-API-Key"]);
            Assert.IsNull(r.Body);
            Assert.AreSame(answer, seen);

            Assert.AreEqual(14, answer.windowDays);
            Assert.AreEqual(5, answer.minSessions);
            Assert.AreEqual("2026-12-09T12:00:00.000Z", answer.computedAt);
            Assert.AreEqual(2, answer.regions.Count);
            var nyc = answer.regions[0];
            Assert.AreEqual("NYC3", nyc.region);
            Assert.AreEqual("us-east", nyc.area);
            Assert.IsTrue(nyc.enoughData);
            Assert.AreEqual(12.4, nyc.medianSeconds);
            Assert.AreEqual(9.6, nyc.warmMedianSeconds);
            Assert.AreEqual(66.2, nyc.coldMedianSeconds);
            Assert.IsFalse(nyc.serverWaitingNow);
            Assert.IsNull(nyc.estimatedSeconds);
            Assert.IsNull(nyc.estimated);
            var sao = answer.regions[1];
            Assert.IsFalse(sao.enoughData);
            Assert.IsNull(sao.medianSeconds);
            Assert.AreEqual(210, sao.estimatedSeconds);
            Assert.AreEqual(true, sao.estimated);
        }

        [TestMethod]
        public async Task ReadyTimesSendsTheIdSizeOrganizationAndLiveFalseWhenGiven()
        {
            var rig = new Rig().Answer(ReadyTimes());
            await rig.Client.GetReadyTimesAsync(new ReadyTimesGame { gameTypeConfigId = 7, serverSizeId = 3, live = false });
            Assert.AreEqual(FakeTransport.Base + "/regions/ready-times?gameTypeConfigId=7&serverSizeId=3&live=false", rig.Sent[0].Url);

            var all = new Rig().Answer(ReadyTimes());
            await all.Client.GetReadyTimesAsync(new ReadyTimesGame { gameTypeConfigId = 7, gameKey = "a b", organizationId = 11, serverSizeId = 3, live = true });
            Assert.AreEqual(FakeTransport.Base + "/regions/ready-times?gameTypeConfigId=7&gameKey=a%20b&organizationId=11&serverSizeId=3&live=true", all.Sent[0].Url);
        }

        [TestMethod]
        public async Task ReadyTimesRefusesACallThatNamesNoGameOrABadIdBeforeSending()
        {
            var rig = new Rig().Answer(ReadyTimes());
            await Fails<ArgumentException>(rig.Client.GetReadyTimesAsync(null));
            await Fails<ArgumentException>(rig.Client.GetReadyTimesAsync(new ReadyTimesGame()));
            await Fails<ArgumentException>(rig.Client.GetReadyTimesAsync(new ReadyTimesGame { gameKey = "" }));
            await Fails<ArgumentException>(rig.Client.GetReadyTimesAsync(new ReadyTimesGame { gameKey = "   " }));
            await Fails<ArgumentException>(rig.Client.GetReadyTimesAsync(new ReadyTimesGame { gameTypeConfigId = 0 }));
            await Fails<ArgumentException>(rig.Client.GetReadyTimesAsync(new ReadyTimesGame { gameKey = "k", serverSizeId = 0 }));
            await Fails<ArgumentException>(rig.Client.GetReadyTimesAsync(new ReadyTimesGame { gameKey = "k", organizationId = -1 }));
            Assert.AreEqual(0, rig.Sent.Count);
        }

        // ── serverPools.list ────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task ListServerPoolsIsAKeyedGetOptionallyOfOneOrganization()
        {
            var pool = new JObject
            {
                ["id"] = 12, ["name"] = "NYC warm", ["description"] = null, ["ownerUserId"] = 3, ["ownerOrganizationId"] = 7, ["gameTypeConfigId"] = 9,
                ["region"] = "NYC3", ["serverSizeId"] = null, ["status"] = "active", ["provisioningMode"] = "live", ["sizingMode"] = "autoscale",
                ["fixedCount"] = 0, ["minInstances"] = 1, ["maxInstances"] = 4, ["autoClaim"] = true, ["shared"] = false, ["warmStart"] = true,
                ["buildId"] = 383, ["liveBurnPerMinute"] = 0.02, ["createdAt"] = "2026-12-01T00:00:00.000Z", ["updatedAt"] = "2026-12-02T00:00:00.000Z"
            };
            var rig = new Rig().Answer(new JArray(pool));
            var pools = await rig.Client.ListServerPoolsAsync(7);
            var r = rig.Sent.Single();
            Assert.AreEqual("GET", r.Method);
            Assert.AreEqual(FakeTransport.Base + "/server-pools?organizationId=7", r.Url);
            Assert.AreEqual(Key, r.Headers["X-API-Key"]);
            var p = pools.Single();
            Assert.AreEqual(12, p.id);
            Assert.AreEqual("NYC warm", p.name);
            Assert.IsNull(p.description);
            Assert.AreEqual(3, p.ownerUserId);
            Assert.AreEqual(7, p.ownerOrganizationId);
            Assert.AreEqual(9, p.gameTypeConfigId);
            Assert.AreEqual("NYC3", p.region);
            Assert.IsNull(p.serverSizeId);
            Assert.AreEqual("active", p.status);
            Assert.AreEqual("live", p.provisioningMode);
            Assert.AreEqual("autoscale", p.sizingMode);
            Assert.AreEqual(0, p.fixedCount);
            Assert.AreEqual(1, p.minInstances);
            Assert.AreEqual(4, p.maxInstances);
            Assert.IsTrue(p.autoClaim);
            Assert.IsFalse(p.shared);
            Assert.IsTrue(p.warmStart);
            Assert.AreEqual(383, p.buildId);
            Assert.AreEqual(0.02, p.liveBurnPerMinute);
            Assert.AreEqual("2026-12-01T00:00:00.000Z", p.createdAt);
            Assert.AreEqual("2026-12-02T00:00:00.000Z", p.updatedAt);

            // No organization: no query. An area pool's region is the area id.
            var mine = new Rig().Answer(new JArray(new JObject { ["id"] = 12, ["name"] = "NYC warm", ["gameTypeConfigId"] = 9, ["region"] = "us-east", ["status"] = "active", ["autoClaim"] = true }));
            var list = await mine.Client.ListServerPoolsAsync();
            Assert.AreEqual(FakeTransport.Base + "/server-pools", mine.Sent.Single().Url);
            Assert.AreEqual("us-east", list[0].region);
            Assert.IsNull(list[0].ownerOrganizationId);

            // An empty body reads as an empty list.
            var none = new Rig().Answers(new SvHttpResponse(200, ""));
            Assert.AreEqual(0, (await none.Client.ListServerPoolsAsync()).Count);
        }

        // ── Every new call uses its operation ───────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task EveryNewCallUsesItsOperationAndKeepsTheApiErrorMessage()
        {
            var calls = new List<(string Op, Func<SplatterVaultClient, Task> Call)>
            {
                ("regions.nearest", c => c.GetNearestRegionsAsync(new[] { "198.51.100.1" })),
                ("regions.readyTimes", c => c.GetReadyTimesAsync(new ReadyTimesGame { gameKey = "k" })),
                ("serverPools.list", c => c.ListServerPoolsAsync())
            };
            foreach (var (op, call) in calls)
            {
                var rig = new Rig().Answers(Http.Error(404, "not_found", "Not found."));
                var error = await Fails<SvApiException>(call(rig.Client));
                Assert.AreEqual(op, error.OperationId, op);
                Assert.AreEqual(SvServerOperations.Get(op).Method, rig.Sent.Single().Method, op);
                Assert.AreEqual("API Error: Not found.", error.Message, op);
                Assert.AreEqual(404, error.Status, op);
            }
        }

        // ── The browser URL of a connection (Node connectionUrl) ────────────────────────────────────────────────────────

        private static SessionConnectionInfo Conn(string url) =>
            new SessionConnectionInfo { host = "203.0.113.10", primaryPort = 8100, ports = new List<SessionConnectionPort>(), showHost = true, url = url };

        [TestMethod]
        public void ConnectionBrowserUrlIsTheApisUrlAsSent()
        {
            var connection = Conn("wss://203.0.113.10:8100");
            connection.tlsExpiresAt = "2026-12-11T10:00:00Z";
            Assert.AreEqual("wss://203.0.113.10:8100", connection.GetBrowserUrl());
            Assert.AreEqual("wss://203.0.113.10:8100", new GameSession { connection = connection }.GetBrowserUrl());
        }

        [TestMethod]
        public void ConnectionBrowserUrlIsNullWithoutAUrlAndNeverBuiltFromHostAndPort()
        {
            Assert.IsNull(Conn(null).GetBrowserUrl());
            Assert.IsNull(Conn("").GetBrowserUrl());
            Assert.IsNull(new GameSession { connection = Conn(null), slaveIp = "203.0.113.10", slavePort = 8100 }.GetBrowserUrl());
            Assert.IsNull(new GameSession().GetBrowserUrl());

            // As read from the API: a connection without url has none.
            var read = SvJson.ToObject<SessionConnectionInfo>(JObject.Parse("{\"host\":\"203.0.113.10\",\"primaryPort\":8100,\"ports\":[]}"));
            Assert.IsNull(read.GetBrowserUrl());
        }
    }
}
