using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// The keyed sender every server call goes through (Runtime/Server/SvServerHttp.cs). Ports the HTTP cases of the Node
    /// SDK 0.8.0's test/retry.test.ts, test/errors.test.ts and test/review-fixes.test.ts (plus the rate limiter's 429 of
    /// test/region-areas.test.ts), against a fake transport: nothing here calls a server.
    /// </summary>
    [TestClass]
    public class ServerHttpTests
    {
        private const string Key = "sv_org_test_0123456789abcdef";
        private const string Player = "8f14e45f-ceea-467f-a8f1-2a0e3f5b1c9d";
        private static readonly DateTimeOffset Start = DateTimeOffset.Parse("2026-12-14T12:00:00Z");

        private delegate Task<SvHttpResponse> Step(SvHttpRequest request);

        /// <summary>A sender on a fake transport, with a fixed clock and recorded (instant) waits.</summary>
        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly List<TimeSpan> Waits = new List<TimeSpan>();
            public DateTimeOffset Now = Start;
            /// <summary>Runs inside each wait between attempts, after it is recorded.</summary>
            public Func<TimeSpan, CancellationToken, Task> OnDelay;
            public readonly SvServerHttp Sender;

            public Rig(Action<SvClientOptions> tweak = null, bool realDelay = false)
            {
                var options = new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = Transport, Clock = () => Now };
                if (!realDelay)
                {
                    options.Delay = (wait, ct) =>
                    {
                        lock (Waits) Waits.Add(wait);
                        return OnDelay != null ? OnDelay(wait, ct) : Task.CompletedTask;
                    };
                }
                // Exact waits: Node's tests pin Math.random() to 1, which is the whole wait.
                options.Retry.Jitter = 0;
                tweak?.Invoke(options);
                Sender = new SvServerHttp(Key, options);
            }

            /// <summary>Answers from <paramref name="steps"/> in order; the last one repeats.</summary>
            public Rig Answers(params Step[] steps)
            {
                Transport.Handler = r => steps[Math.Min(Transport.Requests.Count - 1, steps.Length - 1)](r);
                return this;
            }

            public Task<JToken> Send(string operationId, SvServerCall call = null, CancellationToken ct = default)
            {
                return Sender.SendAsync(operationId, call ?? new SvServerCall(), ct);
            }

            public List<SvHttpRequest> Sent => Transport.Requests;
        }

        // ── Steps ──────────────────────────────────────────────────────────────────────────────────────────────────────────

        private static Step Reply(int status, JToken body = null, params (string, string)[] headers)
        {
            return r => Http.Done(Http.Json(status, body, headers));
        }

        private static Step Text(int status, string text, params (string, string)[] headers)
        {
            return r => Http.Done(new SvHttpResponse(status, text, headers.ToDictionary(h => h.Item1, h => h.Item2)));
        }

        private static Step Err(int status, string code, params (string, string)[] headers)
        {
            return r => Http.Done(Http.Error(status, code, code + " sentence", headers));
        }

        private static readonly Step NoAnswer = r => Http.NetworkFailure();

        private static readonly Step TimedOut = r =>
        {
            var t = new TaskCompletionSource<SvHttpResponse>();
            t.SetException(new SvTransportException(SvTransportFailure.Timeout, "no answer in time"));
            return t.Task;
        };

        private static readonly JObject Txn = new JObject { ["txn"] = new JObject { ["id"] = "t" }, ["replayed"] = false };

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

        /// <summary>Every {placeholder} of the operation's path filled with "1".</summary>
        private static SvServerCall AnyCall(SvServerOperation op)
        {
            var path = new Dictionary<string, string>();
            foreach (Match m in Regex.Matches(op.Path, @"\{([^}]+)\}")) path[m.Groups[1].Value] = "1";
            return new SvServerCall { Path = path };
        }

        private static SvServerCall PlayerCall(JToken body = null, bool everyOpHasIfVersion = false)
        {
            return new SvServerCall
            {
                Path = new Dictionary<string, string> { ["gameId"] = "1", ["playerId"] = Player, ["player"] = Player },
                Body = body,
                EveryOpHasIfVersion = everyOpHasIfVersion
            };
        }

        private static readonly JObject ConditionalSet = new JObject
        {
            ["ops"] = new JArray(new JObject { ["op"] = "set", ["store"] = "player", ["key"] = "k", ["value"] = 1, ["ifVersion"] = 3 })
        };

        // ── The API key ────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task KeyHeaderOnKeyedOps()
        {
            var rig = new Rig().Answers(Reply(200, new JObject { ["balance"] = 1 }));
            var result = await rig.Send("billing.getCredits");
            Assert.AreEqual(1, (int)result["balance"]);
            var request = rig.Sent.Single();
            Assert.AreEqual("GET", request.Method);
            Assert.AreEqual(FakeTransport.Base + "/credits", request.Url);
            Assert.AreEqual(Key, request.Headers["X-API-Key"]);
            Assert.AreEqual("application/json", request.Headers["Accept"]);
            Assert.IsNull(request.Body);
            Assert.IsFalse(request.Headers.ContainsKey("Content-Type"));
            Assert.IsFalse(request.Headers.ContainsKey("Idempotency-Key"));

            // Every keyed operation of the table sends it, whatever WithKey says.
            foreach (var op in SvServerOperations.All.Values.Where(o => !o.Public))
            {
                var each = new Rig().Answers(Reply(200, new JObject()));
                var call = AnyCall(op);
                call.WithKey = false;
                await each.Send(op.Id, call);
                Assert.AreEqual(Key, each.Sent.Single().Headers["X-API-Key"], op.Id);
                Assert.AreEqual(op.Method, each.Sent.Single().Method, op.Id);
            }
        }

        [TestMethod]
        public async Task NoKeyHeaderOnPublicOps()
        {
            var rig = new Rig().Answers(Reply(200, new JObject { ["regions"] = new JArray() }));
            await rig.Send("regions.nearest", new SvServerCall { Body = new JObject { ["playerIps"] = new JArray("198.51.100.23") } });
            var request = rig.Sent.Single();
            Assert.AreEqual("POST", request.Method);
            Assert.AreEqual(FakeTransport.Base + "/regions/nearest", request.Url);
            Assert.IsFalse(request.Headers.ContainsKey("X-API-Key"));

            foreach (var op in SvServerOperations.All.Values.Where(o => o.Public))
            {
                var each = new Rig().Answers(Reply(200, new JObject()));
                await each.Send(op.Id, AnyCall(op));
                Assert.IsFalse(each.Sent.Single().Headers.ContainsKey("X-API-Key"), op.Id);
            }
        }

        [TestMethod]
        public async Task KeyOptionalSendsKeyOnlyWhenAsked()
        {
            var without = new Rig().Answers(Reply(200, new JObject { ["areas"] = new JArray() }));
            await without.Send("regions.areas");
            Assert.IsFalse(without.Sent.Single().Headers.ContainsKey("X-API-Key"));

            var with = new Rig().Answers(Reply(200, new JObject { ["areas"] = new JArray() }));
            await with.Send("regions.areas", new SvServerCall { WithKey = true });
            Assert.AreEqual(Key, with.Sent.Single().Headers["X-API-Key"]);

            // WithKey only opens a KeyOptional route: a plain public one never gets the key.
            var nearest = new Rig().Answers(Reply(200, new JObject()));
            await nearest.Send("regions.nearest", new SvServerCall { WithKey = true, Body = new JObject() });
            Assert.IsFalse(nearest.Sent.Single().Headers.ContainsKey("X-API-Key"));
        }

        [TestMethod]
        public async Task JsonBodyIsSentWithContentType()
        {
            var body = new JObject { ["gameTypeConfigKey"] = "g", ["region"] = "NYC3", ["note"] = null };
            var rig = new Rig().Answers(Reply(201, new JObject { ["id"] = 7 }));
            var answer = await rig.Send("sessions.createCredit", new SvServerCall { Body = body });
            Assert.AreEqual(7, (int)answer["id"]);
            var request = rig.Sent.Single();
            Assert.AreEqual("application/json", request.Headers["Content-Type"]);
            Assert.AreEqual("application/json", request.Headers["Accept"]);
            Assert.AreEqual(body.ToString(Newtonsoft.Json.Formatting.None), request.Body);
        }

        // ── Redirects ──────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task RedirectIsAnErrorNotFollowed()
        {
            foreach (var status in new[] { 301, 302, 303, 307, 308 })
            {
                var rig = new Rig(o => o.Retry.MaxAttempts = 5).Answers(Reply(status, null, ("Location", "https://elsewhere.test/rest/credits"),
                    ("x-request-id", "rid-" + status)));
                var e = await Fails(rig.Send("billing.getCredits"));
                Assert.AreEqual(status, e.Status);
                Assert.AreEqual(SvApiException.RedirectNotFollowedCode, e.ErrorCode);
                Assert.AreEqual("redirect_not_followed", e.ErrorCode);
                Assert.AreEqual("https://elsewhere.test/rest/credits", (string)e.Details["location"]);
                Assert.AreEqual(1, e.Attempts);
                Assert.AreEqual("rid-" + status, e.RequestId);
                Assert.IsFalse(e.IsTransient);
                Assert.AreEqual(1, rig.Sent.Count, "a redirect is never followed nor retried");
            }

            // A write is never resent elsewhere either, and a JSON body does not turn the redirect into another error.
            var write = new Rig().Answers(Reply(301, new JObject { ["error"] = "moved", ["message"] = "m" }, ("Location", "http://localhost:9/rest/credits/sessions")));
            var w = await Fails(write.Send("sessions.createCredit", new SvServerCall { Body = new JObject { ["gameTypeConfigKey"] = "g" } }));
            Assert.AreEqual(SvApiException.RedirectNotFollowedCode, w.ErrorCode);
            Assert.IsFalse(w.IsOutcomeUnknown);
            Assert.AreEqual(1, write.Sent.Count);

            // After an earlier send of a write was lost, the redirect error still says the outcome is unknown.
            var lost = new Rig().Answers(NoAnswer, Reply(302, null, ("Location", "https://elsewhere.test/")));
            var l = await Fails(lost.Send("store.studio.grant", PlayerCall(new JObject())));
            Assert.AreEqual(SvApiException.RedirectNotFollowedCode, l.ErrorCode);
            Assert.IsTrue(l.IsOutcomeUnknown);
            Assert.AreEqual(2, l.Attempts);

            // 304 is not a redirect (Node): a plain error with its status, not retried.
            var notModified = new Rig().Answers(Reply(304));
            var n = await Fails(notModified.Send("billing.getCredits"));
            Assert.AreEqual(304, n.Status);
            Assert.AreNotEqual(SvApiException.RedirectNotFollowedCode, n.ErrorCode);
            Assert.AreEqual(1, notModified.Sent.Count);
        }

        // ── Never mode ─────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task NeverModeIsNotRetriedOn503Or500OrNoAnswer()
        {
            var never = SvServerOperations.All.Values.Where(o => o.Retry == SvRetryMode.Never).ToList();
            // Node's list: create, stop, rename, claim, sign in, erase, the Meta purchase check.
            foreach (var id in new[]
                     {
                         "sessions.createCredit", "sessions.stopCredit", "sessions.deletePending", "sessions.createSubscription", "sessions.renameCredit",
                         "serverPools.claim", "playerAuth.studio.signIn", "playerAuth.studio.erasePlayer", "store.studio.syncMetaPurchases"
                     })
                Assert.IsTrue(never.Any(o => o.Id == id), id);

            foreach (var op in never)
            {
                foreach (var first in new[] { Err(503, "busy"), Err(500, "internal_error"), NoAnswer, TimedOut, Err(429, "rate_limited", ("Retry-After", "0")), Err(408, "timeout") })
                {
                    var rig = new Rig(o => o.Retry.MaxAttempts = 5).Answers(first, Reply(200, new JObject()));
                    var e = await Fails(rig.Send(op.Id, AnyCall(op)));
                    Assert.AreEqual(1, rig.Sent.Count, op.Id);
                    Assert.AreEqual(1, e.Attempts, op.Id);
                    Assert.AreEqual(op.Id, e.OperationId);
                }
            }
        }

        [TestMethod]
        public async Task NeverModeWriteWithoutAnswerIsOutcomeUnknown()
        {
            var create = new Rig().Answers(NoAnswer);
            var e = await Fails(create.Send("sessions.createCredit", new SvServerCall { Body = new JObject() }));
            Assert.AreEqual(0, e.Status);
            Assert.AreEqual(SvApiException.NetworkErrorCode, e.ErrorCode);
            Assert.IsTrue(e.IsNetworkError);
            Assert.IsTrue(e.IsTransient);
            Assert.IsTrue(e.IsOutcomeUnknown);
            Assert.AreEqual(1, e.Attempts);

            var timeout = await Fails(new Rig().Answers(TimedOut).Send("sessions.createCredit", new SvServerCall { Body = new JObject() }));
            Assert.AreEqual(SvApiException.TimeoutCode, timeout.ErrorCode);
            Assert.IsTrue(timeout.IsOutcomeUnknown);

            foreach (var status in new[] { 500, 502, 504 })
            {
                var claim = await Fails(new Rig().Answers(Reply(status)).Send("serverPools.claim", new SvServerCall { Path = new Dictionary<string, string> { ["id"] = "1" } }));
                Assert.AreEqual(status, claim.Status);
                Assert.IsTrue(claim.IsOutcomeUnknown, status.ToString());
            }

            var erase = await Fails(new Rig().Answers(NoAnswer).Send("playerAuth.studio.erasePlayer", PlayerCall()));
            Assert.IsTrue(erase.IsOutcomeUnknown, "a DELETE is a write");

            // A refusal that changed nothing, or an answer that proves nothing was applied: known.
            var refused = await Fails(new Rig().Answers(Reply(400, new JObject { ["name"] = "BAD_REQUEST", ["message"] = "m" })).Send("sessions.createCredit", new SvServerCall { Body = new JObject() }));
            Assert.IsFalse(refused.IsOutcomeUnknown);
            foreach (var status in new[] { 408, 429, 503 })
            {
                var notApplied = await Fails(new Rig().Answers(Err(status, "x")).Send("sessions.createCredit", new SvServerCall { Body = new JObject() }));
                Assert.IsFalse(notApplied.IsOutcomeUnknown, status.ToString());
            }

            // Reads are never "outcome unknown", GETs and read-only POSTs alike.
            var read = await Fails(new Rig(o => o.Retry.MaxAttempts = 1).Answers(NoAnswer).Send("billing.getUsage"));
            Assert.IsFalse(read.IsOutcomeUnknown);
            var resolve = await Fails(new Rig(o => o.Retry.MaxAttempts = 1).Answers(NoAnswer).Send("studioData.resolvePlayers", PlayerCall(new JObject())));
            Assert.IsFalse(resolve.IsOutcomeUnknown);
            var nearest = await Fails(new Rig(o => o.Retry.MaxAttempts = 1).Answers(Reply(502)).Send("regions.nearest", new SvServerCall { Body = new JObject() }));
            Assert.IsFalse(nearest.IsOutcomeUnknown);
        }

        // ── Safe mode ──────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task SafeModeRetriesTransientAndHonorsRetryAfter()
        {
            // 503, 502 (an HTML page), 504, 429 with Retry-After: 0, then the answer.
            var rig = new Rig(o => o.Retry.MaxAttempts = 5).Answers(
                Err(503, "data_busy"), Text(502, "<html>Bad Gateway</html>"), Reply(504), Err(429, "rate_limited", ("Retry-After", "0")),
                Reply(200, new JObject { ["balance"] = 1 }));
            var answer = await rig.Send("billing.getCredits");
            Assert.AreEqual(1, (int)answer["balance"]);
            Assert.AreEqual(5, rig.Sent.Count);
            CollectionAssert.AreEqual(new[] { 500.0, 1000.0, 2000.0, 0.0 }, rig.Waits.Select(w => w.TotalMilliseconds).ToArray());

            var network = new Rig().Answers(NoAnswer, Reply(200, new JArray()));
            Assert.AreEqual(JTokenType.Array, (await network.Send("sessions.listCredit")).Type);
            Assert.AreEqual(2, network.Sent.Count);

            // 408 and 500 are transient too.
            var rule1 = new Rig().Answers(Err(408, "timeout"), Err(500, "internal_error"), Reply(200, new JObject()));
            await rule1.Send("billing.getCredits");
            Assert.AreEqual(3, rule1.Sent.Count);

            // Gives up after MaxAttempts and throws the last error with its attempt count.
            var giveUp = new Rig(o => o.Retry.MaxAttempts = 4).Answers(Err(503, "data_busy"));
            var e = await Fails(giveUp.Send("studioData.getGameData", new SvServerCall { Path = new Dictionary<string, string> { ["gameId"] = "1" } }));
            Assert.AreEqual(503, e.Status);
            Assert.AreEqual("data_busy", e.ErrorCode);
            Assert.AreEqual(4, e.Attempts);
            Assert.AreEqual(4, giveUp.Sent.Count);

            // Never retried: 400, 401, 403, 404, 409, 422.
            foreach (var status in new[] { 400, 401, 403, 404, 409, 422 })
            {
                var no = new Rig().Answers(Err(status, "nope"));
                var refused = await Fails(no.Send("store.studio.getCatalog"));
                Assert.AreEqual(status, refused.Status);
                Assert.AreEqual(1, refused.Attempts);
                Assert.AreEqual(1, no.Sent.Count);
            }

            // Waits exactly the Retry-After seconds; reads an HTTP date; MaxRetryAfter itself is still waited out.
            var seconds = new Rig().Answers(Err(429, "rate_limited", ("Retry-After", "2")), Reply(200, new JObject()));
            await seconds.Send("store.studio.getCatalog");
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(2) }, seconds.Waits);
            var date = new Rig().Answers(Err(503, "data_busy", ("Retry-After", "Mon, 14 Dec 2026 12:00:03 GMT")), Reply(200, new JObject()));
            await date.Send("billing.getCredits");
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(3) }, date.Waits);
            var ten = new Rig().Answers(Err(429, "rate_limited", ("Retry-After", "10")), Reply(200, new JObject()));
            await ten.Send("billing.getCredits");
            Assert.AreEqual(2, ten.Sent.Count);

            // A Retry-After longer than MaxRetryAfter is not waited out: thrown with RetryAfter for the caller to schedule.
            var tooLong = new Rig().Answers(Err(429, "rate_limited", ("Retry-After", "60")));
            var later = await Fails(tooLong.Send("store.studio.getCatalog"));
            Assert.AreEqual("rate_limited", later.ErrorCode);
            Assert.AreEqual(TimeSpan.FromSeconds(60), later.RetryAfter);
            Assert.AreEqual(1, tooLong.Sent.Count);
            Assert.AreEqual(0, tooLong.Waits.Count);

            // The backoff doubles and is capped at MaxBackoff (8 s by default, Node's maxDelayMs).
            var capped = new Rig(o => o.Retry.MaxAttempts = 7).Answers(Reply(502));
            await Fails(capped.Send("billing.getUsage"));
            CollectionAssert.AreEqual(new[] { 500.0, 1000.0, 2000.0, 4000.0, 8000.0, 8000.0 }, capped.Waits.Select(w => w.TotalMilliseconds).ToArray());

            // The documented-safe writes are retried like reads.
            foreach (var id in new[]
                     {
                         "playerAuth.studio.importPlayers", "studioData.importData", "studioData.resolvePlayers", "studioData.getPlayersData",
                         "store.studio.importCatalog", "store.studio.importHoldings", "studioData.clearPlayerData", "regions.playerAreas"
                     })
            {
                var safe = new Rig().Answers(Err(503, "import_busy"), Reply(200, new JObject()));
                await safe.Send(id, AnyCall(SvServerOperations.Get(id)));
                Assert.AreEqual(2, safe.Sent.Count, id);
            }
        }

        [TestMethod]
        public async Task RateLimitersAnswerReadsXRateLimitReset()
        {
            // The API's per-address limiter: { success: false, error: <a sentence> } with X-RateLimit-Reset (epoch seconds).
            var reset = Start.AddSeconds(30).ToUnixTimeSeconds().ToString();
            var rig = new Rig().Answers(Reply(429, new JObject { ["success"] = false, ["error"] = "Too many requests. Please try again later." },
                ("X-RateLimit-Limit", "120"), ("X-RateLimit-Remaining", "0"), ("X-RateLimit-Reset", reset)));
            var e = await Fails(rig.Send("regions.nearest", new SvServerCall { Body = new JObject() }));
            Assert.AreEqual(429, e.Status);
            Assert.IsNull(e.ErrorCode, "the sentence is not a code");
            StringAssert.Contains(e.Message, "Too many requests. Please try again later.");
            Assert.AreEqual(TimeSpan.FromSeconds(30), e.RetryAfter);
            Assert.IsTrue(e.IsTransient);
            Assert.AreEqual(1, rig.Sent.Count, "30 s is longer than MaxRetryAfter (10 s): thrown, for the caller to schedule");

            // A short reset is waited out; Retry-After wins over X-RateLimit-Reset; other statuses ignore it.
            var shortReset = new Rig().Answers(Reply(429, new JObject { ["error"] = "rate_limited", ["message"] = "m" }, ("X-RateLimit-Reset", Start.AddSeconds(4).ToUnixTimeSeconds().ToString())),
                Reply(200, new JObject()));
            await shortReset.Send("billing.getCredits");
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(4) }, shortReset.Waits);
            var both = new Rig().Answers(Err(429, "rate_limited", ("Retry-After", "1"), ("X-RateLimit-Reset", reset)), Reply(200, new JObject()));
            await both.Send("billing.getCredits");
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(1) }, both.Waits);
            var other = await Fails(new Rig(o => o.Retry.MaxAttempts = 1).Answers(Err(503, "busy", ("X-RateLimit-Reset", reset))).Send("billing.getCredits"));
            Assert.IsNull(other.RetryAfter);
        }

        [TestMethod]
        public void DefaultsAreNodes()
        {
            var options = new SvClientOptions();
            Assert.AreEqual("https://splattervault.com/rest", options.BaseUrl);
            Assert.AreEqual(TimeSpan.FromSeconds(30), options.Timeout);
            Assert.AreEqual(3, options.Retry.MaxAttempts, "Node maxRetries 2: three sends in all");
            Assert.AreEqual(TimeSpan.FromMilliseconds(500), options.Retry.BaseDelay);
            Assert.AreEqual(TimeSpan.FromSeconds(8), options.Retry.MaxBackoff);
            Assert.AreEqual(TimeSpan.FromSeconds(10), options.Retry.MaxRetryAfter);
            Assert.AreEqual(1.0, options.Retry.Jitter, "between half and all of the wait");
            Assert.AreNotSame(options.Retry, new SvClientOptions().Retry);
            Assert.IsNull(options.Transport);
        }

        [TestMethod]
        public async Task DefaultJitterSpreadsEachWaitBetweenHalfAndAll()
        {
            var rig = new Rig(o => o.Retry.Jitter = 1.0).Answers(Reply(502), Reply(502), Reply(200, new JObject()));
            await rig.Send("billing.getUsage");
            Assert.AreEqual(2, rig.Waits.Count);
            Assert.IsTrue(rig.Waits[0].TotalMilliseconds >= 250 && rig.Waits[0].TotalMilliseconds <= 500, rig.Waits[0].ToString());
            Assert.IsTrue(rig.Waits[1].TotalMilliseconds >= 500 && rig.Waits[1].TotalMilliseconds <= 1000, rig.Waits[1].ToString());
        }

        [TestMethod]
        public async Task DefaultDelayWaitsForReal()
        {
            var rig = new Rig(o => o.Retry.BaseDelay = TimeSpan.FromMilliseconds(1), realDelay: true).Answers(Reply(503), Reply(200, new JObject()));
            await rig.Send("billing.getUsage");
            Assert.AreEqual(2, rig.Sent.Count);
        }

        // ── Idempotency keys ───────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task IdempotencyKeyIsGeneratedOnceAndReusedOnEveryAttempt()
        {
            var body = new JObject { ["lines"] = new JArray(new JObject { ["currency"] = "GOLD", ["amount"] = 5 }) };
            var rig = new Rig().Answers(NoAnswer, Err(503, "x"), Reply(201, Txn));
            await rig.Send("store.studio.grant", PlayerCall(body));
            Assert.AreEqual(3, rig.Sent.Count);
            var keys = rig.Sent.Select(r => r.Headers["Idempotency-Key"]).ToList();
            Assert.AreEqual(1, keys.Distinct().Count());
            Assert.IsTrue(Regex.IsMatch(keys[0], "^[0-9a-f]{32}$"), keys[0]);
            Assert.AreEqual(1, rig.Sent.Select(r => r.Body).Distinct().Count(), "the same body every time");

            // After a 500 too: same key, same body.
            var after500 = new Rig().Answers(Err(500, "internal_error"), Reply(200, Txn));
            await after500.Send("store.studio.grant", PlayerCall(body));
            Assert.AreEqual(1, after500.Sent.Select(r => r.Headers["Idempotency-Key"] + "|" + r.Body).Distinct().Count());
            Assert.AreEqual(2, after500.Sent.Count);

            // Each call makes its own key.
            Assert.AreNotEqual(keys[0], after500.Sent[0].Headers["Idempotency-Key"]);

            // A failed call carries its key, and says the outcome is unknown after a lost answer.
            var lost = new Rig(o => o.Retry.MaxAttempts = 2).Answers(NoAnswer);
            var e = await Fails(lost.Send("store.studio.purchase", PlayerCall(new JObject { ["sku"] = "s", ["currency"] = "GOLD" })));
            Assert.AreEqual(lost.Sent[0].Headers["Idempotency-Key"], e.IdempotencyKey);
            Assert.IsTrue(e.IsOutcomeUnknown);
            Assert.AreEqual(2, e.Attempts);

            // A resent change meeting idempotency_conflict (its own first send still in progress) is retried ...
            var resent = new Rig().Answers(Err(503, "x"), Err(409, "idempotency_conflict"), Reply(200, new JObject { ["replayed"] = true }));
            Assert.IsTrue((bool)(await resent.Send("store.studio.grant", PlayerCall(body)))["replayed"]);
            Assert.AreEqual(3, resent.Sent.Count);
            // ... and when the retries run out, its outcome is unknown.
            var stillBusy = new Rig(o => o.Retry.MaxAttempts = 2).Answers(Err(503, "x"), Err(409, "idempotency_conflict"));
            var busy = await Fails(stillBusy.Send("store.studio.grant", PlayerCall(body)));
            Assert.AreEqual("idempotency_conflict", busy.ErrorCode);
            Assert.IsTrue(busy.IsOutcomeUnknown);
            // A first-send idempotency_conflict is a plain refusal.
            var first = new Rig().Answers(Err(409, "idempotency_conflict"));
            var used = await Fails(first.Send("store.studio.grant", new SvServerCall { Path = PlayerCall().Path, Body = body, IdempotencyKey = "used" }));
            Assert.AreEqual("idempotency_conflict", used.ErrorCode);
            Assert.AreEqual(1, used.Attempts);
            Assert.IsFalse(used.IsOutcomeUnknown);
        }

        [TestMethod]
        public async Task CallersIdempotencyKeyIsUsedAsIs()
        {
            var rig = new Rig().Answers(Err(429, "rate_limited", ("Retry-After", "0")), Reply(200, new JObject { ["replayed"] = true }));
            await rig.Send("store.studio.consume", new SvServerCall { Path = PlayerCall().Path, Body = new JObject(), IdempotencyKey = "use:potion:1" });
            CollectionAssert.AreEqual(new[] { "use:potion:1", "use:potion:1" }, rig.Sent.Select(r => r.Headers["Idempotency-Key"]).ToArray());

            var refused = await Fails(new Rig().Answers(Err(409, "insufficient_funds"))
                .Send("store.studio.purchase", new SvServerCall { Path = PlayerCall().Path, Body = new JObject(), IdempotencyKey = "buy:1" }));
            Assert.AreEqual("buy:1", refused.IdempotencyKey);
            Assert.AreEqual("insufficient_funds", refused.ErrorCode);
            Assert.IsFalse(refused.IsOutcomeUnknown);

            // Other operations carry no key.
            var other = await Fails(new Rig().Answers(Err(404, "player_not_found")).Send("store.studio.getPlayer", PlayerCall()));
            Assert.IsNull(other.IdempotencyKey);
            Assert.IsFalse(other.IsOutcomeUnknown);

            // 1-128 visible ASCII characters, or nothing is sent.
            var max = new string('k', 128);
            var ok = new Rig().Answers(Reply(200, Txn));
            await ok.Send("store.studio.reverse", new SvServerCall { Path = PlayerCall().Path, Body = new JObject(), IdempotencyKey = max });
            Assert.AreEqual(max, ok.Sent.Single().Headers["Idempotency-Key"]);
            foreach (var bad in new[] { "", "has space", new string('k', 129), "café", "line\nbreak" })
            {
                var none = new Rig().Answers(Reply(200, Txn));
                await Fails<ArgumentException>(none.Send("store.studio.grant", new SvServerCall { Path = PlayerCall().Path, Body = new JObject(), IdempotencyKey = bad }));
                Assert.AreEqual(0, none.Sent.Count, bad);
            }

            // An operation that takes no key refuses one.
            var notKeyed = new Rig().Answers(Reply(200, new JObject()));
            var e = await Fails<ArgumentException>(notKeyed.Send("store.studio.getPlayer", new SvServerCall { Path = PlayerCall().Path, IdempotencyKey = "k" }));
            StringAssert.Contains(e.Message, "store.studio.getPlayer");
            Assert.AreEqual(0, notKeyed.Sent.Count);
        }

        // ── ifVersion writes ───────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task IfVersionRetriesOnlyOn408_429_503AndOnlyWhenEveryOpHasIfVersion()
        {
            foreach (var first in new[] { Err(408, "timeout"), Err(429, "rate_limited", ("Retry-After", "0")), Err(503, "data_busy") })
            {
                var rig = new Rig().Answers(first, Reply(200, new JObject { ["results"] = new JArray() }));
                await rig.Send("studioData.updatePlayerData", PlayerCall(ConditionalSet, everyOpHasIfVersion: true));
                Assert.AreEqual(2, rig.Sent.Count);
            }

            // After no answer, 500, 502 or 504 the write may have been applied: never resent, outcome unknown.
            foreach (var first in new[] { NoAnswer, TimedOut, Err(500, "internal_error"), Reply(502), Reply(504) })
            {
                var rig = new Rig().Answers(first, Reply(200, new JObject { ["results"] = new JArray() }));
                var e = await Fails(rig.Send("studioData.updatePlayerData", PlayerCall(ConditionalSet, everyOpHasIfVersion: true)));
                Assert.IsTrue(e.IsOutcomeUnknown);
                Assert.AreEqual(1, e.Attempts);
                Assert.AreEqual(1, rig.Sent.Count);
            }

            // Without ifVersion on every op: never resent.
            foreach (var id in new[] { "studioData.updatePlayerData", "studioData.writePlayersData", "studioData.updateGameData" })
            {
                var unconditional = new Rig().Answers(Err(503, "data_busy"), Reply(200, new JObject()));
                var e = await Fails(unconditional.Send(id, PlayerCall(new JObject())));
                Assert.AreEqual(1, unconditional.Sent.Count, id);
                Assert.IsFalse(e.IsOutcomeUnknown, id);
                var conditional = new Rig().Answers(Err(503, "data_busy"), Reply(200, new JObject()));
                await conditional.Send(id, PlayerCall(new JObject(), everyOpHasIfVersion: true));
                Assert.AreEqual(2, conditional.Sent.Count, id);
            }
            var lost = await Fails(new Rig().Answers(NoAnswer).Send("studioData.updateGameData", PlayerCall(new JObject())));
            Assert.IsTrue(lost.IsOutcomeUnknown);

            // The flag means nothing to other operations.
            var never = new Rig().Answers(Err(503, "busy"), Reply(200, new JObject()));
            await Fails(never.Send("sessions.createCredit", new SvServerCall { Body = new JObject(), EveryOpHasIfVersion = true }));
            Assert.AreEqual(1, never.Sent.Count);

            // A resent write that meets version_conflict is outcome_unknown, never a plain conflict.
            var versions = new JArray(new JObject { ["store"] = "player", ["key"] = "k", ["version"] = 4 });
            var resent = new Rig().Answers(Err(503, "data_busy"),
                Reply(409, new JObject { ["error"] = "version_conflict", ["message"] = "changed", ["details"] = versions }, ("x-request-id", "rid-2")));
            var conflict = await Fails(resent.Send("studioData.updatePlayerData", PlayerCall(ConditionalSet, everyOpHasIfVersion: true)));
            Assert.AreEqual(409, conflict.Status);
            Assert.AreEqual(SvApiException.OutcomeUnknownCode, conflict.ErrorCode);
            Assert.IsTrue(conflict.IsOutcomeUnknown);
            Assert.AreEqual(2, conflict.Attempts);
            Assert.IsTrue(JToken.DeepEquals(versions, conflict.Details));
            Assert.AreEqual("rid-2", conflict.RequestId);
            Assert.AreEqual("studioData.updatePlayerData", conflict.OperationId);
            Assert.AreEqual("version_conflict", ((SvApiException)conflict.InnerException).ErrorCode);
            Assert.AreEqual(2, resent.Sent.Count);

            // A first-send version_conflict stays a plain conflict.
            var plain = await Fails(new Rig().Answers(Err(409, "version_conflict")).Send("studioData.updatePlayerData", PlayerCall(ConditionalSet, everyOpHasIfVersion: true)));
            Assert.AreEqual("version_conflict", plain.ErrorCode);
            Assert.IsFalse(plain.IsOutcomeUnknown);
        }

        // ── Timeouts ───────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task PerOperationTimeoutUsesTheLonger()
        {
            var shortClient = new Rig(o => o.Timeout = TimeSpan.FromSeconds(1)).Answers(Reply(200, new JObject()));
            await shortClient.Send("sessions.createCredit", new SvServerCall { Body = new JObject() });
            await shortClient.Send("playerAuth.studio.importPlayers", new SvServerCall { Body = new JObject() });
            await shortClient.Send("billing.getCredits");
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(1) },
                shortClient.Sent.Select(r => r.Timeout).ToArray());

            var longClient = new Rig(o => o.Timeout = TimeSpan.FromSeconds(90)).Answers(Reply(200, new JObject()));
            await longClient.Send("sessions.createCredit", new SvServerCall { Body = new JObject() });
            await longClient.Send("billing.getCredits");
            CollectionAssert.AreEqual(new[] { TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(90) }, longClient.Sent.Select(r => r.Timeout).ToArray());

            // A call's own timeout wins over the client's and the operation's.
            var own = new Rig(o => o.Timeout = TimeSpan.FromSeconds(60)).Answers(Reply(200, new JObject()));
            await own.Send("sessions.createCredit", new SvServerCall { Body = new JObject(), Timeout = TimeSpan.FromMilliseconds(50) });
            Assert.AreEqual(TimeSpan.FromMilliseconds(50), own.Sent.Single().Timeout);

            // Out of range: refused before sending.
            foreach (var bad in new[] { TimeSpan.Zero, TimeSpan.FromMilliseconds(-1), TimeSpan.FromMilliseconds(int.MaxValue + 1.0) })
            {
                var none = new Rig().Answers(Reply(200, new JObject()));
                await Fails<ArgumentOutOfRangeException>(none.Send("billing.getCredits", new SvServerCall { Timeout = bad }));
                Assert.AreEqual(0, none.Sent.Count);
                Assert.ThrowsException<ArgumentOutOfRangeException>(() => new Rig(o => o.Timeout = bad));
            }
            new Rig(o => o.Timeout = TimeSpan.FromMilliseconds(int.MaxValue));
        }

        [TestMethod]
        public async Task TheSenderEnforcesTheTimeoutWhenTheTransportIgnoresIt()
        {
            // A transport that ignores request.Timeout and the token it gets: the sender stops waiting after the timeout
            // and reports the usual timeout error (not a cancellation: the caller cancelled nothing).
            var never = new TaskCompletionSource<SvHttpResponse>();
            var deaf = new Rig(o => o.Retry.MaxAttempts = 2).Answers(r => never.Task);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var e = await Fails(deaf.Send("billing.getUsage", new SvServerCall { Timeout = TimeSpan.FromMilliseconds(100) }));
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(5), watch.Elapsed.ToString());
            Assert.AreEqual(SvApiException.TimeoutCode, e.ErrorCode);
            Assert.AreEqual(0, e.Status);
            Assert.AreEqual(2, e.Attempts, "a read is sent again after a timeout");
            Assert.AreEqual(2, deaf.Sent.Count);

            // A write that timed out is outcome-unknown and never sent again.
            var write = await Fails(new Rig().Answers(r => never.Task).Send("sessions.createCredit", new SvServerCall { Body = new JObject(), Timeout = TimeSpan.FromMilliseconds(100) }));
            Assert.AreEqual(SvApiException.TimeoutCode, write.ErrorCode);
            Assert.IsTrue(write.IsOutcomeUnknown);
            Assert.AreEqual(1, write.Attempts);

            // A transport that honors only the token: the sender's own timer cancels it, also mapped to the timeout error.
            var honoring = new SvServerHttp(Key, new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = new TokenOnlyTransport(), Retry = { MaxAttempts = 1 } });
            var timedOut = await Fails(honoring.SendAsync("billing.getUsage", new SvServerCall { Timeout = TimeSpan.FromMilliseconds(100) }, CancellationToken.None));
            Assert.AreEqual(SvApiException.TimeoutCode, timedOut.ErrorCode);

            // The caller's own cancellation while the deaf transport holds the request: a cancellation, not a timeout.
            var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            var cancelled = await Fails<OperationCanceledException>(new Rig().Answers(r => never.Task).Send("billing.getUsage", new SvServerCall { Timeout = TimeSpan.FromSeconds(30) }, cts.Token));
            Assert.AreEqual(SvApiException.AbortedCode, ((SvApiException)cancelled.InnerException).ErrorCode);
        }

        /// <summary>A transport that ignores request.Timeout and waits until its token is cancelled.</summary>
        private sealed class TokenOnlyTransport : ISvHttpTransport
        {
            public async Task<SvHttpResponse> SendAsync(SvHttpRequest request, CancellationToken cancellationToken)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                return null;
            }
        }

        // ── Answers ────────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task NoContentReturnsNull()
        {
            Assert.IsNull(await new Rig().Answers(Reply(204)).Send("playerAuth.studio.erasePlayer", PlayerCall()));
            Assert.IsNull(await new Rig().Answers(Text(200, "")).Send("studioData.clearPlayerData", PlayerCall()));
            Assert.IsNull(await new Rig().Answers(Text(200, "  \n")).Send("studioData.clearPlayerData", PlayerCall()));
            var created = await new Rig().Answers(Reply(201, new JObject { ["id"] = 3 })).Send("sessions.createCredit", new SvServerCall { Body = new JObject() });
            Assert.AreEqual(3, (int)created["id"]);
        }

        [TestMethod]
        public async Task InvalidJsonOn2xxIsInvalidResponse()
        {
            foreach (var text in new[] { "<html>captive portal</html>", "{\"a\":1} trailing", "{\"a\":" })
            {
                var rig = new Rig(o => o.Retry.MaxAttempts = 5).Answers(Text(200, text, ("x-request-id", "rid-bad")));
                var e = await Fails(rig.Send("billing.getUsage"));
                Assert.AreEqual(200, e.Status);
                Assert.AreEqual(SvApiException.InvalidResponseCode, e.ErrorCode);
                Assert.AreEqual("invalid_response", e.ErrorCode);
                Assert.AreEqual(1, e.Attempts);
                Assert.AreEqual("rid-bad", e.RequestId);
                Assert.AreEqual("billing.getUsage", e.OperationId);
                Assert.IsFalse(e.Message.Contains("captive"), "the page is never quoted");
                Assert.IsFalse(e.IsOutcomeUnknown);
                Assert.AreEqual(1, rig.Sent.Count, "not retried");
            }
        }

        // ── URLs ───────────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task PathParametersAreEscaped()
        {
            var rig = new Rig().Answers(Reply(200, new JObject()));
            await rig.Send("store.studio.getPlayer", new SvServerCall { Path = new Dictionary<string, string> { ["player"] = "studio:a..b" } });
            Assert.AreEqual(FakeTransport.Base + "/store/studio/players/studio%3Aa..b", rig.Sent[0].Url);

            await rig.Send("store.studio.updateItem", new SvServerCall
            {
                Path = new Dictionary<string, string> { ["player"] = "a/../b", ["instanceId"] = "x?y#z %" },
                Body = new JObject()
            });
            Assert.AreEqual(FakeTransport.Base + "/store/studio/players/a%2F..%2Fb/items/x%3Fy%23z%20%25", rig.Sent[1].Url);

            var failing = new Rig().Answers(Err(404, "player_not_found"));
            var e = await Fails(failing.Send("store.studio.getPlayer", new SvServerCall { Path = new Dictionary<string, string> { ["player"] = "p/1" } }));
            Assert.AreEqual("/store/studio/players/p%2F1", e.Path);
            Assert.AreEqual("GET", e.Method);

            // "." and ".." (a dot segment would change the route), and missing values, are refused before sending.
            foreach (var bad in new[] { ".", "..", "", null })
            {
                var none = new Rig().Answers(Reply(200, new JObject()));
                var refused = await Fails<ArgumentException>(none.Send("store.studio.getPlayer", new SvServerCall { Path = new Dictionary<string, string> { ["player"] = bad } }));
                StringAssert.Contains(refused.Message, "player");
                Assert.AreEqual(0, none.Sent.Count);
            }
            var missing = new Rig().Answers(Reply(200, new JObject()));
            await Fails<ArgumentException>(missing.Send("store.studio.getPlayer"));
            await Fails<ArgumentException>(missing.Send("studioData.getPlayerData", new SvServerCall { Path = new Dictionary<string, string> { ["gameId"] = "1" } }));
            Assert.AreEqual(0, missing.Sent.Count);
        }

        [TestMethod]
        public async Task QueryKeepsOrderAndDropsNulls()
        {
            var rig = new Rig().Answers(Reply(200, new JArray()));
            await rig.Send("sessions.listCredit", new SvServerCall
            {
                Query = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("status", "Active,Pending"),
                    new KeyValuePair<string, string>("organizationId", null),
                    new KeyValuePair<string, string>("q", "x y&z=1"),
                    new KeyValuePair<string, string>("slim", "true"),
                    new KeyValuePair<string, string>("empty", "")
                }
            });
            Assert.AreEqual(FakeTransport.Base + "/credits/sessions?status=Active%2CPending&q=x%20y%26z%3D1&slim=true&empty=", rig.Sent[0].Url);

            await rig.Send("sessions.listCredit", new SvServerCall { Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("a", null) } });
            await rig.Send("sessions.listCredit", new SvServerCall { Query = new List<KeyValuePair<string, string>>() });
            await rig.Send("sessions.listCredit");
            Assert.AreEqual(FakeTransport.Base + "/credits/sessions", rig.Sent[1].Url);
            Assert.AreEqual(FakeTransport.Base + "/credits/sessions", rig.Sent[2].Url);
            Assert.AreEqual(FakeTransport.Base + "/credits/sessions", rig.Sent[3].Url);

            // The error's Path is the path alone.
            var failing = new Rig().Answers(Err(400, "bad"));
            var e = await Fails(failing.Send("sessions.listCredit", new SvServerCall { Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("slim", "true") } }));
            Assert.AreEqual("/credits/sessions", e.Path);
        }

        // ── Errors ─────────────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task ErrorCarriesOperationMethodPathRequestIdAttemptsBuyUrl()
        {
            var rig = new Rig().Answers(Reply(402, new JObject
            {
                ["error"] = "insufficient_credits", ["message"] = "Not enough credits.", ["buyUrl"] = "https://splattervault.com/buy?x=1"
            }, ("x-request-id", "0123456789abcdef0123456789abcdef")));
            var e = await Fails(rig.Send("sessions.createCredit", new SvServerCall { Body = new JObject() }));
            Assert.AreEqual(402, e.Status);
            Assert.AreEqual("insufficient_credits", e.ErrorCode);
            Assert.AreEqual("Not enough credits.", e.Message);
            Assert.AreEqual("https://splattervault.com/buy?x=1", e.BuyUrl);
            Assert.AreEqual("sessions.createCredit", e.OperationId);
            Assert.AreEqual("POST", e.Method);
            Assert.AreEqual("/credits/sessions", e.Path);
            Assert.AreEqual("0123456789abcdef0123456789abcdef", e.RequestId);
            Assert.AreEqual(1, e.Attempts);
            Assert.IsNull(e.IdempotencyKey);
            Assert.IsFalse(e.IsOutcomeUnknown);
            Assert.IsNull(e.RetryAfter);

            var conflict = await Fails(new Rig().Answers(Reply(409, new JObject
            {
                ["error"] = "version_conflict", ["message"] = "The data changed since you read it.",
                ["details"] = new JArray(new JObject { ["store"] = "player", ["key"] = "coins", ["version"] = 7 })
            })).Send("studioData.updatePlayerData", PlayerCall(ConditionalSet, everyOpHasIfVersion: true)));
            Assert.AreEqual("PATCH", conflict.Method);
            Assert.AreEqual("/studio-data/games/1/players/" + Player + "/data", conflict.Path);
            Assert.AreEqual(7, (int)conflict.Details[0]["version"]);
            Assert.IsFalse(conflict.IsTransient);
            Assert.IsNull(conflict.RequestId);

            var retried = await Fails(new Rig().Answers(Err(503, "busy")).Send("billing.getUsage"));
            Assert.AreEqual(3, retried.Attempts);

            // The session routes' { name, message, status, errors }: no code, ErrorName set.
            var framework = await Fails(new Rig().Answers(Reply(400, new JObject
            {
                ["name"] = "BAD_REQUEST", ["message"] = "Insufficient credits", ["status"] = 400, ["errors"] = new JArray(new JObject { ["path"] = "region" })
            })).Send("sessions.createCredit", new SvServerCall { Body = new JObject() }));
            Assert.IsNull(framework.ErrorCode);
            Assert.AreEqual("BAD_REQUEST", framework.ErrorName);
            Assert.AreEqual("region", (string)framework.Errors[0]["path"]);
            Assert.AreEqual("Insufficient credits", framework.Message);

            // Their platform ban is read as code banned.
            var banned = await Fails(new Rig().Answers(Reply(403, new JObject
            {
                ["banned"] = true, ["type"] = "ip", ["scopes"] = new JArray("FULL_PLATFORM"), ["reason"] = "Banned."
            })).Send("sessions.listCredit"));
            Assert.AreEqual(403, banned.Status);
            Assert.AreEqual("banned", banned.ErrorCode);
            Assert.AreEqual("Banned.", banned.Message);
            Assert.AreEqual("ip", (string)banned.Details["type"]);
            Assert.AreEqual("FULL_PLATFORM", (string)banned.Details["scopes"][0]);
            Assert.AreEqual("sessions.listCredit", banned.OperationId);
            var noReason = await Fails(new Rig().Answers(Reply(403, new JObject { ["banned"] = true, ["message"] = "You are banned." })).Send("sessions.listCredit"));
            Assert.AreEqual("banned", noReason.ErrorCode);
            Assert.AreEqual("You are banned.", noReason.Message);

            // An unknown code is kept with its status; an error page is never quoted.
            var unknown = await Fails(new Rig().Answers(Err(418, "brand_new_code")).Send("store.studio.getCatalog"));
            Assert.AreEqual(418, unknown.Status);
            Assert.AreEqual("brand_new_code", unknown.ErrorCode);
            var page = await Fails(new Rig().Answers(Text(404, "<html><body>nginx secret page</body></html>")).Send("store.studio.getCatalog"));
            Assert.AreEqual(404, page.Status);
            Assert.IsNull(page.ErrorCode);
            Assert.IsFalse(page.Message.Contains("nginx"));

            // No answer: status 0, network_error, with the transport's failure inside.
            var network = await Fails(new Rig(o => o.Retry.MaxAttempts = 1).Answers(NoAnswer).Send("billing.getUsage"));
            Assert.AreEqual(0, network.Status);
            Assert.AreEqual(SvApiException.NetworkErrorCode, network.ErrorCode);
            Assert.IsInstanceOfType(network.InnerException, typeof(SvTransportException));
            Assert.AreEqual("billing.getUsage", network.OperationId);
            Assert.AreEqual(1, network.Attempts);

            // The API key is never in an error.
            var unauthorized = await Fails(new Rig().Answers(Err(401, "unauthorized")).Send("store.studio.getCatalog"));
            foreach (var err in new Exception[] { unauthorized, network, e, page })
                Assert.IsFalse(err.ToString().Contains(Key));
        }

        [TestMethod]
        public async Task TransportFailuresOfOtherKindsAreNoAnswer()
        {
            // A transport that breaks the contract (throws something else): no answer, like Node's fetch errors.
            var rig = new Rig().Answers(r => throw new InvalidOperationException("socket hang up"), Reply(200, new JObject()));
            await rig.Send("billing.getUsage");
            Assert.AreEqual(2, rig.Sent.Count);
            var broken = new InvalidOperationException("socket hang up");
            var write = await Fails(new Rig().Answers(r => Task.FromException<SvHttpResponse>(broken)).Send("sessions.createCredit", new SvServerCall { Body = new JObject() }));
            Assert.AreEqual(SvApiException.NetworkErrorCode, write.ErrorCode);
            Assert.IsTrue(write.IsOutcomeUnknown);
            Assert.AreSame(broken, write.InnerException.InnerException);

            // A cancellation the caller did not ask for (a transport's own timer): a timeout.
            var own = await Fails(new Rig(o => o.Retry.MaxAttempts = 1).Answers(r => Task.FromCanceled<SvHttpResponse>(new CancellationToken(true))).Send("billing.getUsage"));
            Assert.AreEqual(SvApiException.TimeoutCode, own.ErrorCode);

            // No answer object at all.
            var nothing = await Fails(new Rig(o => o.Retry.MaxAttempts = 1).Answers(r => Task.FromResult<SvHttpResponse>(null)).Send("billing.getUsage"));
            Assert.AreEqual(SvApiException.NetworkErrorCode, nothing.ErrorCode);
        }

        // ── Cancellation ───────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task CancellationStopsBetweenAttempts()
        {
            // Cancelled during the wait before a retry: ends at once, nothing more is sent.
            var cts = new CancellationTokenSource();
            var rig = new Rig().Answers(Err(503, "data_busy", ("Retry-After", "5")), Reply(200, new JObject()));
            rig.OnDelay = (wait, ct) =>
            {
                cts.Cancel();
                return Task.Delay(Timeout.InfiniteTimeSpan, ct);
            };
            var e = await Fails<OperationCanceledException>(rig.Send("studioData.getGameData", new SvServerCall { Path = new Dictionary<string, string> { ["gameId"] = "1" } }, cts.Token));
            Assert.AreEqual(cts.Token, e.CancellationToken);
            var aborted = (SvApiException)e.InnerException;
            Assert.AreEqual(SvApiException.AbortedCode, aborted.ErrorCode);
            Assert.AreEqual("aborted", aborted.ErrorCode);
            Assert.AreEqual(0, aborted.Status);
            Assert.AreEqual(1, aborted.Attempts);
            Assert.AreEqual("studioData.getGameData", aborted.OperationId);
            Assert.IsFalse(aborted.IsOutcomeUnknown);
            Assert.AreEqual(1, rig.Sent.Count);

            // A wait that ignores the token still sends nothing more.
            var deaf = new CancellationTokenSource();
            var ignoring = new Rig().Answers(Err(503, "x"), Reply(200, new JObject()));
            ignoring.OnDelay = (wait, ct) =>
            {
                deaf.Cancel();
                return Task.CompletedTask;
            };
            await Fails<OperationCanceledException>(ignoring.Send("billing.getUsage", null, deaf.Token));
            Assert.AreEqual(1, ignoring.Sent.Count);

            // An already cancelled token sends nothing.
            var before = new Rig().Answers(Reply(200, new JObject()));
            var none = await Fails<OperationCanceledException>(before.Send("billing.getUsage", null, new CancellationToken(true)));
            Assert.AreEqual(0, ((SvApiException)none.InnerException).Attempts);
            Assert.AreEqual(0, before.Sent.Count);

            // Cancelled while a write was out: it may have arrived.
            var during = new CancellationTokenSource();
            var write = new Rig().Answers(r =>
            {
                during.Cancel();
                return Task.FromCanceled<SvHttpResponse>(during.Token);
            });
            var w = await Fails<OperationCanceledException>(write.Send("sessions.createCredit", new SvServerCall { Body = new JObject() }, during.Token));
            Assert.IsTrue(((SvApiException)w.InnerException).IsOutcomeUnknown);
            Assert.AreEqual(1, ((SvApiException)w.InnerException).Attempts);
            var duringRead = new CancellationTokenSource();
            var read = new Rig().Answers(r =>
            {
                duringRead.Cancel();
                return Task.FromCanceled<SvHttpResponse>(duringRead.Token);
            });
            var rd = await Fails<OperationCanceledException>(read.Send("billing.getUsage", null, duringRead.Token));
            Assert.IsFalse(((SvApiException)rd.InnerException).IsOutcomeUnknown);

            // A store change cancelled after a lost answer: outcome unknown, with its key.
            var grantCts = new CancellationTokenSource();
            var grant = new Rig().Answers(NoAnswer);
            grant.OnDelay = (wait, ct) =>
            {
                grantCts.Cancel();
                return Task.FromCanceled(ct);
            };
            var g = await Fails<OperationCanceledException>(grant.Send("store.studio.grant", PlayerCall(new JObject()), grantCts.Token));
            var gInner = (SvApiException)g.InnerException;
            Assert.IsTrue(gInner.IsOutcomeUnknown);
            Assert.AreEqual(grant.Sent[0].Headers["Idempotency-Key"], gInner.IdempotencyKey);

            // The real wait is cancelled too (not waited out).
            var real = new Rig(realDelay: true).Answers(Err(503, "x", ("Retry-After", "5")), Reply(200, new JObject()));
            var soon = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await Fails<OperationCanceledException>(real.Send("billing.getUsage", null, soon.Token));
            Assert.IsTrue(watch.Elapsed < TimeSpan.FromSeconds(4), watch.Elapsed.ToString());
            Assert.AreEqual(1, real.Sent.Count);
        }

        // ── Review fixes (task 2 review) ───────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task InvalidResponseOnAWriteAfterALostSendIsOutcomeUnknown()
        {
            // A 2xx that is not JSON (a captive portal, a proxy) may never have come from the API: it settles nothing, so a
            // write whose earlier send got no answer stays outcome-unknown. Safer than Node 0.8.0, which drops the flag here.
            var lost = new Rig().Answers(NoAnswer, Text(200, "<html>captive portal</html>"));
            var unknown = await Fails(lost.Send("store.studio.grant", PlayerCall(new JObject())));
            Assert.AreEqual(SvApiException.InvalidResponseCode, unknown.ErrorCode);
            Assert.IsTrue(unknown.IsOutcomeUnknown);
            Assert.AreEqual(2, unknown.Attempts);
            Assert.AreEqual(lost.Sent[0].Headers["Idempotency-Key"], unknown.IdempotencyKey);

            var afterBadGateway = new Rig().Answers(Reply(502), Text(200, "not json"));
            Assert.IsTrue((await Fails(afterBadGateway.Send("studioData.clearPlayerData", PlayerCall()))).IsOutcomeUnknown, "a safe write too");

            // Any write: a 2xx that is not JSON may come from the API after the change was applied, so it is unknown even
            // on a first send, or after an answer that proved an earlier send was not applied.
            var firstWrite = await Fails(new Rig().Answers(Text(200, "<html>")).Send("sessions.createCredit", new SvServerCall { Body = new JObject() }));
            Assert.IsTrue(firstWrite.IsOutcomeUnknown, "a first send of a write too");
            Assert.AreEqual(1, firstWrite.Attempts);
            var cut = await Fails(new Rig().Answers(Text(201, "{\"id\":")).Send("sessions.stopCredit", new SvServerCall { Path = new Dictionary<string, string> { ["sessionId"] = "1" } }));
            Assert.IsTrue(cut.IsOutcomeUnknown, "a cut-off answer to a stop");
            var afterNotApplied = await Fails(new Rig().Answers(Err(503, "busy"), Text(200, "<html>")).Send("store.studio.grant", PlayerCall(new JObject())));
            Assert.IsTrue(afterNotApplied.IsOutcomeUnknown, "the later send may have been applied");
            var read = await Fails(new Rig().Answers(NoAnswer, Text(200, "<html>")).Send("billing.getUsage"));
            Assert.IsFalse(read.IsOutcomeUnknown, "reads never are");
        }

        [TestMethod]
        public async Task RebuiltErrorsKeepAnswerNameErrorsAndBuyUrl()
        {
            const string buy = "https://splattervault.com/buy";

            // version_conflict on a resend becomes outcome_unknown, keeping what Node's error.with() keeps.
            var conflictBody = new JObject { ["error"] = "version_conflict", ["message"] = "changed", ["details"] = new JArray(), ["buyUrl"] = buy };
            var resent = new Rig().Answers(Err(503, "data_busy"), Reply(409, conflictBody));
            var unknown = await Fails(resent.Send("studioData.updatePlayerData", PlayerCall(ConditionalSet, everyOpHasIfVersion: true)));
            Assert.AreEqual(SvApiException.OutcomeUnknownCode, unknown.ErrorCode);
            Assert.IsTrue(JToken.DeepEquals(conflictBody, unknown.Answer), "the answer as received (Node: err.body)");
            Assert.AreEqual(buy, unknown.BuyUrl);
            var inner = (SvApiException)unknown.InnerException;
            Assert.AreEqual(inner.ErrorName, unknown.ErrorName);
            Assert.AreEqual(inner.Errors, unknown.Errors);

            // Rebuilt for X-RateLimit-Reset alone: everything else as read.
            var reset = Start.AddSeconds(30).ToUnixTimeSeconds().ToString();
            var framework = new JObject
            {
                ["name"] = "TOO_MANY_REQUESTS", ["message"] = "Slow down.", ["errors"] = new JArray(new JObject { ["path"] = "ip" }), ["buyUrl"] = buy
            };
            var kept = await Fails(new Rig(o => o.Retry.MaxAttempts = 1).Answers(Reply(429, framework, ("X-RateLimit-Reset", reset))).Send("billing.getCredits"));
            Assert.AreEqual(TimeSpan.FromSeconds(30), kept.RetryAfter);
            Assert.AreEqual("TOO_MANY_REQUESTS", kept.ErrorName);
            Assert.AreEqual("ip", (string)kept.Errors[0]["path"]);
            Assert.AreEqual(buy, kept.BuyUrl);
            Assert.AreEqual("Slow down.", kept.Message);
            Assert.IsTrue(JToken.DeepEquals(framework, kept.Answer));

            // The rate limiter's sentence and the platform ban keep their answers (and the ban its buyUrl, as Node reads it).
            var limiter = new JObject { ["success"] = false, ["error"] = "Too many requests. Please try again later." };
            var limited = await Fails(new Rig().Answers(Reply(429, limiter, ("X-RateLimit-Reset", reset))).Send("regions.nearest", new SvServerCall { Body = new JObject() }));
            Assert.IsNull(limited.ErrorCode);
            Assert.IsTrue(JToken.DeepEquals(limiter, limited.Answer));
            var ban = new JObject { ["banned"] = true, ["type"] = "ip", ["scopes"] = new JArray("FULL_PLATFORM"), ["reason"] = "Banned.", ["buyUrl"] = buy };
            var banned = await Fails(new Rig().Answers(Reply(403, ban)).Send("sessions.listCredit"));
            Assert.AreEqual("banned", banned.ErrorCode);
            Assert.AreEqual(buy, banned.BuyUrl);
            Assert.IsTrue(JToken.DeepEquals(ban, banned.Answer));
        }

        [TestMethod]
        public void ApiKeyWithNonAsciiOrControlCharactersIsRefusedAtConstruction()
        {
            var transport = new FakeTransport();
            // Anything a header cannot carry as is: refused here, so it never reaches a transport (which would fail the send
            // and report a network error).
            foreach (var bad in new[] { "sv_org_caf\u00e9", "sv_org_abc\u00a0", "sv_org_\u2028x", "sv_org_\u007f", "sv_org_abc\t", "sv_org_\ud83d\ude00", "sv_org_abc\n" })
            {
                var refused = Assert.ThrowsException<ArgumentException>(() => new SvServerHttp(bad, new SvClientOptions { Transport = transport }));
                StringAssert.Contains(refused.Message, "API key");
                Assert.IsFalse(refused.Message.Contains(bad), "the key is never echoed");
            }
            // Spaces and the rest of visible ASCII stay allowed.
            new SvServerHttp("sv_org_with space", new SvClientOptions { Transport = transport });
            new SvServerHttp("sv_org_!~ok", new SvClientOptions { Transport = transport });
        }

        // ── Construction ───────────────────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public void ConstructionChecksItsInputs()
        {
            var transport = new FakeTransport();
            Assert.ThrowsException<ArgumentNullException>(() => new SvServerHttp(Key, null));
            Assert.ThrowsException<ArgumentException>(() => new SvServerHttp(null, new SvClientOptions { Transport = transport }));
            Assert.ThrowsException<ArgumentException>(() => new SvServerHttp("", new SvClientOptions { Transport = transport }));
            Assert.ThrowsException<ArgumentException>(() => new SvServerHttp("sv_org_abc\n", new SvClientOptions { Transport = transport }));
            Assert.ThrowsException<ArgumentException>(() => new SvServerHttp(Key, new SvClientOptions()));
            Assert.ThrowsException<ArgumentException>(() => new SvServerHttp(Key, new SvClientOptions { Transport = transport, BaseUrl = " " }));
            Assert.AreEqual("https://api.test/rest", new SvServerHttp(Key, new SvClientOptions { Transport = transport, BaseUrl = "https://api.test/rest/" }).BaseUrl);
            Assert.AreEqual("https://splattervault.com/rest", new SvServerHttp(Key, new SvClientOptions { Transport = transport }).BaseUrl);
            Assert.IsFalse(new SvServerHttp(Key, new SvClientOptions { Transport = transport }).ToString().Contains(Key));
        }

        [TestMethod]
        public async Task SettingsAreReadOnceAtConstruction()
        {
            var options = new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = new FakeTransport(), Delay = (w, ct) => Task.CompletedTask };
            options.Retry.MaxAttempts = 2;
            var sender = new SvServerHttp(Key, options);
            options.Retry.MaxAttempts = 5;
            options.Timeout = TimeSpan.FromSeconds(1);
            var transport = (FakeTransport)options.Transport;
            transport.Handler = r => Http.Done(Http.Error(503, "x"));
            await Fails(sender.SendAsync("billing.getUsage", new SvServerCall(), CancellationToken.None));
            Assert.AreEqual(2, transport.Requests.Count);
            Assert.AreEqual(TimeSpan.FromSeconds(30), transport.Requests[0].Timeout);
        }

        [TestMethod]
        public async Task UnknownOperationIsRefused()
        {
            var rig = new Rig();
            await Fails<KeyNotFoundException>(rig.Send("no.such.operation"));
            Assert.AreEqual(0, rig.Sent.Count);
        }
    }
}
