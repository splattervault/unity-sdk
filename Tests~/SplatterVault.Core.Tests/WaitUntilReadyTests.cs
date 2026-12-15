using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Task 5 of the Node parity work: <see cref="SplatterVaultClient.WaitUntilReadyAsync"/>, the Node SDK 0.8.0's
    /// sessions.waitUntilReady (spec ruling 1: WaitForServerReady stays as it is). Ports the waitUntilReady cases of Node's
    /// test/followups.test.ts, test/release-0.2.0.test.ts and test/matchFlow.test.ts. Time is a fake clock that the waits
    /// move forward (Node's fake timers), and nothing here calls a server.
    /// </summary>
    [TestClass]
    public class WaitUntilReadyTests
    {
        private const string Key = "sv_org_test_0123456789abcdef";
        private const string Url = "wss://203.0.113.10:8100";
        private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-11-15T01:00:00Z");

        /// <summary>A client on a fake transport and a fake clock: each wait moves the clock forward by its length.</summary>
        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly List<double> ReadAtMs = new List<double>();
            public readonly CancellationTokenSource Cancel = new CancellationTokenSource();
            public DateTimeOffset Now = T0;
            public Action OnWait;
            public readonly SplatterVaultClient Client;

            public Rig(int maxAttempts = 3)
            {
                var options = new SvClientOptions
                {
                    BaseUrl = FakeTransport.Base,
                    Transport = Transport,
                    Clock = () => Now,
                    Delay = (wait, ct) =>
                    {
                        OnWait?.Invoke();
                        ct.ThrowIfCancellationRequested();
                        Now += wait;
                        return Task.CompletedTask;
                    }
                };
                options.Retry.Jitter = 0;
                options.Retry.MaxAttempts = maxAttempts;
                Client = new SplatterVaultClient(Key, options);
            }

            /// <summary>Read <c>i</c> (0-based) answers <c>reply(i)</c>.</summary>
            public Rig Reads(Func<int, SvHttpResponse> reply)
            {
                Transport.Handler = r =>
                {
                    ReadAtMs.Add((Now - T0).TotalMilliseconds);
                    return Task.FromResult(reply(Transport.Requests.Count - 1));
                };
                return this;
            }

            /// <summary>Answers these, in order; the last one repeats.</summary>
            public Rig Answers(params SvHttpResponse[] answers) => Reads(i => answers[Math.Min(i, answers.Length - 1)]);

            public double Elapsed => (Now - T0).TotalMilliseconds;

            public double[] Gaps => ReadAtMs.Skip(1).Select((t, i) => t - ReadAtMs[i]).ToArray();

            public List<SvHttpRequest> Sent => Transport.Requests;
        }

        /// <summary>Node followups' session(): Pending, not ready, by default.</summary>
        private static SvHttpResponse Session(JObject fields = null)
        {
            var body = new JObject { ["id"] = 7, ["status"] = "Pending", ["readyAt"] = null, ["readyDeadlineAt"] = null, ["ready"] = false };
            if (fields != null) foreach (var p in fields.Properties()) body[p.Name] = p.Value;
            return Http.Json(200, body);
        }

        /// <summary>Node release-0.2.0's session(): Active and ready, no connection, by default.</summary>
        private static SvHttpResponse Ready(JObject fields = null)
        {
            var body = new JObject
            {
                ["id"] = 7, ["status"] = "Active", ["ready"] = true, ["readyAt"] = "2026-12-05T10:00:00Z", ["readyDeadlineAt"] = null, ["connection"] = null
            };
            if (fields != null) foreach (var p in fields.Properties()) body[p.Name] = p.Value;
            return Http.Json(200, body);
        }

        private static JObject Conn(JObject fields = null)
        {
            var c = new JObject { ["host"] = "203.0.113.10", ["primaryPort"] = 8100, ["ports"] = new JArray(), ["showHost"] = true, ["showPassword"] = false };
            if (fields != null) foreach (var p in fields.Properties()) c[p.Name] = p.Value;
            return c;
        }

        private static JObject F(string name, JToken value) => new JObject { [name] = value };

        private static JObject F(string n1, JToken v1, string n2, JToken v2) => new JObject { [n1] = v1, [n2] = v2 };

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

        // ── Node test/followups.test.ts ─────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task PollsTheSlimSessionUntilTheGameSaysReadyWithAGrowingInterval()
        {
            var rig = new Rig().Reads(i => i < 2 ? Session(F("status", "Pending"))
                : i < 4 ? Session(F("status", "Active"))
                : Session(new JObject { ["status"] = "Active", ["ready"] = true, ["readyAt"] = "2026-11-15T01:00:00Z" }));
            var seen = new List<string>();
            var ready = await rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { OnPoll = s => seen.Add(s.status + "/" + s.ready) });
            Assert.AreEqual(7, ready.id);
            Assert.AreEqual("Active", ready.status);
            Assert.AreEqual(true, ready.ready);
            Assert.AreEqual(5, rig.Sent.Count);
            Assert.IsTrue(rig.Sent.All(r => r.Method == "GET" && r.Url == FakeTransport.Base + "/game-sessions/7?slim=true"));
            Assert.IsTrue(rig.Sent.All(r => r.Headers["X-API-Key"] == Key));
            CollectionAssert.AreEqual(new[] { "Pending/False", "Pending/False", "Active/False", "Active/False", "Active/True" }, seen);
            CollectionAssert.AreEqual(new[] { 2000.0, 3000, 4500, 6750 }, rig.Gaps);
        }

        [TestMethod]
        public async Task CapsTheIntervalAt10Seconds()
        {
            var rig = new Rig().Reads(i => i < 8 ? Session(F("status", "Pending")) : Session(F("status", "Active", "ready", true)));
            await rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { IntervalMs = 4000 });
            CollectionAssert.AreEqual(new[] { 4000.0, 6000, 9000, 10000, 10000, 10000, 10000, 10000 }, rig.Gaps);
        }

        [TestMethod]
        public async Task AnIntervalAbove10SecondsIsItsOwnCap()
        {
            var rig = new Rig().Reads(i => i < 3 ? Session(F("status", "Pending")) : Session(F("status", "Active", "ready", true)));
            await rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { IntervalMs = 20000 });
            CollectionAssert.AreEqual(new[] { 20000.0, 20000, 20000 }, rig.Gaps);
        }

        [TestMethod]
        public async Task WaitForGameReadyFalseReturnsAsSoonAsTheSessionIsActive()
        {
            var rig = new Rig().Answers(Session(F("status", "Pending")), Session(F("status", "Active", "ready", false)));
            var session = await rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { WaitForGameReady = false });
            Assert.AreEqual("Active", session.status);
            Assert.AreEqual(false, session.ready);
            Assert.AreEqual(2, rig.Sent.Count);
        }

        [TestMethod]
        public async Task ReturnsAnActiveSessionWhoseReadyDeadlinePassedWithReadyFalse()
        {
            var rig = new Rig().Answers(Session(new JObject { ["status"] = "Active", ["ready"] = false, ["readyDeadlineAt"] = "2026-11-15T01:00:05Z" }));
            var session = await rig.Client.WaitUntilReadyAsync(7);
            Assert.AreEqual(false, session.ready);
            Assert.IsTrue(rig.Now >= DateTimeOffset.Parse("2026-11-15T01:00:05Z"));
            Assert.AreEqual(3, rig.Sent.Count, "reads at 0, 2 and 5 s");
        }

        [TestMethod]
        public async Task AnAnswerWithoutReadinessFieldsCountsActiveAsReady()
        {
            var rig = new Rig().Answers(Http.Json(200, new JObject { ["id"] = 7, ["status"] = "Active" }));
            var session = await rig.Client.WaitUntilReadyAsync(7);
            Assert.AreEqual("Active", session.status);
            Assert.AreEqual(1, rig.Sent.Count);

            // ready: null is not "no readiness fields": as Node, it waits for the deadline (here: until the timeout).
            var nulled = new Rig().Answers(Http.Json(200, new JObject { ["id"] = 7, ["status"] = "Active", ["ready"] = null }));
            var error = await Fails<SessionWaitException>(nulled.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { TimeoutMs = 5000 }));
            Assert.AreEqual(SessionWaitException.WaitTimeoutCode, error.Code);
        }

        [TestMethod]
        public async Task SessionEndedAsSoonAsTheSessionIsNotActive()
        {
            var rig = new Rig().Answers(Session(F("status", "Pending")), Session(F("status", "Not Active", "stopReason", "GAME_CRASH")));
            var error = await Fails<SessionWaitException>(rig.Client.WaitUntilReadyAsync(7));
            Assert.AreEqual("session_ended", error.Code);
            Assert.AreEqual(SessionWaitException.SessionEndedCode, error.Code);
            Assert.AreEqual(7, error.SessionId);
            Assert.AreEqual("Not Active", error.SessionStatus);
            Assert.AreEqual("GAME_CRASH", error.StopReason);
            Assert.AreEqual(7, error.Session.id);
            Assert.AreEqual("session 7 ended before it was ready (stop reason: GAME_CRASH)", error.Message);
            Assert.AreEqual(2, rig.Sent.Count);
        }

        [TestMethod]
        public async Task WaitUntilReadyThrowsWaitTimeout()
        {
            var rig = new Rig().Answers(Session(F("status", "Active", "ready", false)));
            var error = await Fails<SessionWaitException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { TimeoutMs = 30000 }));
            Assert.AreEqual("wait_timeout", error.Code);
            Assert.AreEqual(SessionWaitException.WaitTimeoutCode, error.Code);
            Assert.AreEqual("Active", error.SessionStatus);
            Assert.IsNull(error.StopReason);
            Assert.AreEqual(false, error.Session.ready);
            Assert.AreEqual("session 7 was not ready within 30000 ms (last status: Active, game not ready yet)", error.Message);
            Assert.IsTrue(rig.Elapsed >= 30000, "elapsed " + rig.Elapsed);
            Assert.IsTrue(rig.Elapsed < 31000, "elapsed " + rig.Elapsed);
            Assert.IsTrue(rig.Sent.Count <= 8, "reads " + rig.Sent.Count);
            // The last wait is cut to what is left (30000 - 26250), and the last read is at the deadline.
            CollectionAssert.AreEqual(new[] { 2000.0, 3000, 4500, 6750, 10000, 3750 }, rig.Gaps);
        }

        [TestMethod]
        public async Task EachReadWaitsAtMostTheClientTimeoutOrWhatIsLeft()
        {
            var rig = new Rig().Answers(Session(F("status", "Pending")));
            await Fails<SessionWaitException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { TimeoutMs = 5000 }));
            Assert.AreEqual(TimeSpan.FromSeconds(5), rig.Sent[0].Timeout, "the first read: what is left (5 s), under the client's 30 s");
            Assert.AreEqual(TimeSpan.FromSeconds(3), rig.Sent[1].Timeout, "after 2 s");
            Assert.AreEqual(TimeSpan.FromMilliseconds(1), rig.Sent.Last().Timeout, "at the deadline: at least 1 ms");

            var longer = new Rig().Answers(Session(F("status", "Active", "ready", true)));
            await longer.Client.WaitUntilReadyAsync(7);
            Assert.AreEqual(TimeSpan.FromSeconds(30), longer.Sent[0].Timeout, "the client's own timeout");
        }

        [TestMethod]
        public async Task ToleratesTwoTransientReadFailuresInARowAndThrowsTheThird()
        {
            var busy = Http.Json(503, new JObject { ["error"] = "x", ["message"] = "m" });
            var ok = new Rig(maxAttempts: 1).Answers(busy, busy, Session(F("status", "Active", "ready", true)));
            Assert.AreEqual(true, (await ok.Client.WaitUntilReadyAsync(7)).ready);
            Assert.AreEqual(3, ok.Sent.Count);

            var bad = new Rig(maxAttempts: 1).Answers(busy, busy, busy);
            var error = await Fails<SvApiException>(bad.Client.WaitUntilReadyAsync(7));
            Assert.AreEqual(503, error.Status);
            Assert.AreEqual(3, bad.Sent.Count);

            // A request with no answer is transient too; a success in between starts the count again.
            var network = new Rig(maxAttempts: 1);
            network.Transport.Handler = r =>
            {
                var i = network.Transport.Requests.Count - 1;
                return i == 2 ? Http.Done(Session(F("status", "Pending"))) : i < 5 ? Http.NetworkFailure() : Http.Done(Session(F("status", "Active", "ready", true)));
            };
            Assert.AreEqual(true, (await network.Client.WaitUntilReadyAsync(7)).ready);
            Assert.AreEqual(6, network.Sent.Count);
        }

        [TestMethod]
        public async Task WaitUntilReadyFailsFastOn404()
        {
            var rig = new Rig().Answers(Http.Json(404, new JObject { ["name"] = "NOT_FOUND", ["message"] = "Game session not found" }));
            var error = await Fails<SvApiException>(rig.Client.WaitUntilReadyAsync(7));
            Assert.AreEqual(404, error.Status);
            Assert.AreEqual("NOT_FOUND", error.ErrorName);
            Assert.AreEqual("sessions.get", error.OperationId);
            Assert.AreEqual(1, rig.Sent.Count);
            Assert.AreEqual(0, rig.Elapsed, "no wait before the refusal is thrown");
        }

        [TestMethod]
        public async Task CancellationEndsTheWaitBetweenReadsOrDuringOne()
        {
            var between = new Rig().Answers(Session(F("status", "Pending")));
            between.OnWait = () => between.Cancel.Cancel();
            var stopped = await Fails<OperationCanceledException>(between.Client.WaitUntilReadyAsync(7, null, between.Cancel.Token));
            Assert.AreEqual(SvApiException.AbortedCode, ((SvApiException)stopped.InnerException).ErrorCode);
            Assert.AreEqual("sessions.get", ((SvApiException)stopped.InnerException).OperationId);
            Assert.AreEqual(1, between.Sent.Count);

            var during = new Rig();
            during.Transport.Handler = r =>
            {
                during.Cancel.Cancel();
                return Task.FromCanceled<SvHttpResponse>(during.Cancel.Token);
            };
            var aborted = await Fails<OperationCanceledException>(during.Client.WaitUntilReadyAsync(7, null, during.Cancel.Token));
            Assert.AreEqual(SvApiException.AbortedCode, ((SvApiException)aborted.InnerException).ErrorCode);
            Assert.AreEqual(1, during.Sent.Count);
        }

        [TestMethod]
        public async Task ValidatesItsOptionsBeforeReading()
        {
            var rig = new Rig().Answers(Session());
            await Fails<ArgumentOutOfRangeException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { IntervalMs = 10 }));
            await Fails<ArgumentOutOfRangeException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { IntervalMs = 249 }));
            await Fails<ArgumentOutOfRangeException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { IntervalMs = 60001 }));
            await Fails<ArgumentOutOfRangeException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { TimeoutMs = 0 }));
            await Fails<ArgumentOutOfRangeException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { TimeoutMs = -1 }));
            Assert.AreEqual(0, rig.Sent.Count);
            var defaults = new WaitUntilReadyOptions();
            Assert.AreEqual(300000, defaults.TimeoutMs);
            Assert.AreEqual(2000, defaults.IntervalMs);
            Assert.IsTrue(defaults.WaitForGameReady);
            Assert.IsFalse(defaults.WaitForConnection);
            Assert.IsFalse(defaults.RequireSecureUrl);
        }

        // ── Node test/release-0.2.0.test.ts: the connection ─────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task ByDefaultAReadySessionIsReturnedBeforeItsPortIsKnown()
        {
            var rig = new Rig().Answers(Ready(F("connection", Conn(F("primaryPort", null)))));
            var session = await rig.Client.WaitUntilReadyAsync(7);
            Assert.IsNull(session.connection.primaryPort);
            Assert.AreEqual(1, rig.Sent.Count);
        }

        [TestMethod]
        public async Task WaitForConnectionWaitsForAHostAndThePortPlayersJoinOn()
        {
            var rig = new Rig().Answers(
                Ready(F("connection", null)),
                Ready(F("connection", Conn(F("host", null)))),
                Ready(F("connection", Conn(F("primaryPort", null)))),
                Ready(F("connection", Conn())));
            var session = await rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { WaitForConnection = true });
            Assert.AreEqual("203.0.113.10", session.connection.host);
            Assert.AreEqual(8100, session.connection.primaryPort);
            Assert.AreEqual(4, rig.Sent.Count);
        }

        [TestMethod]
        public async Task WaitForConnectionStillWaitsForTheGameUnlessWaitForGameReadyIsFalse()
        {
            var notReady = new Rig().Answers(Ready(F("ready", false, "connection", Conn())), Ready(F("ready", true, "connection", Conn())));
            await notReady.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { WaitForConnection = true });
            Assert.AreEqual(2, notReady.Sent.Count);

            var early = new Rig().Answers(Ready(F("ready", false, "connection", Conn())));
            await early.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { WaitForConnection = true, WaitForGameReady = false });
            Assert.AreEqual(1, early.Sent.Count);
        }

        [TestMethod]
        public async Task WaitUntilReadyRequiresSecureUrlWhenAsked()
        {
            var rig = new Rig().Answers(
                Ready(new JObject { ["status"] = "Pending", ["ready"] = false, ["connection"] = null }),
                Ready(F("connection", Conn(F("primaryPort", null)))),
                Ready(F("connection", Conn())),
                Ready(F("connection", Conn(F("url", Url, "tlsExpiresAt", "2026-12-11T10:00:00Z")))));
            var session = await rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { RequireSecureUrl = true });
            Assert.AreEqual(Url, session.connection.GetBrowserUrl());
            Assert.AreEqual(Url, session.GetBrowserUrl());
            Assert.AreEqual(4, rig.Sent.Count, "RequireSecureUrl implies WaitForConnection");
        }

        [TestMethod]
        public async Task AGameWithoutBrowserPlayersNeverGetsAUrlAndTheTimeoutSaysWhatWasMissing()
        {
            var rig = new Rig().Answers(Ready(F("connection", Conn())));
            var error = await Fails<SessionWaitException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { RequireSecureUrl = true, TimeoutMs = 20000 }));
            Assert.AreEqual("wait_timeout", error.Code);
            Assert.AreEqual("Active", error.SessionStatus);
            StringAssert.Contains(error.Message, "no wss:// url yet: is Browser players (secure WebSockets) turned on");

            var noPort = new Rig().Answers(Ready(F("connection", Conn(F("primaryPort", null)))));
            var error2 = await Fails<SessionWaitException>(noPort.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { WaitForConnection = true, TimeoutMs = 20000 }));
            StringAssert.Contains(error2.Message, "last status: Active, no connection port yet");

            // A session never Active says only its status.
            var pending = new Rig().Answers(Session(F("status", "Pending")));
            var error3 = await Fails<SessionWaitException>(pending.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { TimeoutMs = 3000 }));
            Assert.AreEqual("session 7 was not ready within 3000 ms (last status: Pending)", error3.Message);
        }

        [TestMethod]
        public async Task ASessionThatEndsWhileWaitingForTheUrlIsSessionEnded()
        {
            var rig = new Rig().Answers(Ready(F("connection", Conn())), Ready(F("status", "Not Active", "stopReason", "GAME_CRASH")));
            var error = await Fails<SessionWaitException>(rig.Client.WaitUntilReadyAsync(7, new WaitUntilReadyOptions { RequireSecureUrl = true }));
            Assert.AreEqual("session_ended", error.Code);
            Assert.AreEqual("GAME_CRASH", error.StopReason);
        }

        // ── Node test/matchFlow.test.ts: a session that boots, becomes ready, learns its port, then its wss:// URL ────

        [TestMethod]
        public async Task MatchFlowPendingThenActiveWithoutAPortThenThePortAndTheUrl()
        {
            JObject Read(int i)
            {
                if (i == 0) return new JObject { ["id"] = 901, ["status"] = "Pending", ["ready"] = false, ["connection"] = null };
                var connection = Conn(F("primaryPort", i >= 2 ? (JToken)8100 : null));
                if (i >= 2) { connection["url"] = Url; connection["tlsExpiresAt"] = "2026-12-11T10:00:00Z"; }
                return new JObject { ["id"] = 901, ["status"] = "Active", ["ready"] = true, ["readyAt"] = "2026-12-05T10:00:00Z", ["connection"] = connection };
            }

            var rig = new Rig().Reads(i => Http.Json(200, Read(i)));
            var session = await rig.Client.WaitUntilReadyAsync(901, new WaitUntilReadyOptions { RequireSecureUrl = true });
            Assert.AreEqual(Url, session.GetBrowserUrl());
            Assert.AreEqual("203.0.113.10", session.GetJoinHost());
            Assert.AreEqual(8100, session.GetJoinPort());
            Assert.AreEqual(3, rig.Sent.Count(r => r.Method == "GET"));
            Assert.IsTrue(rig.Sent.All(r => r.Url == FakeTransport.Base + "/game-sessions/901?slim=true"));
        }
    }
}
