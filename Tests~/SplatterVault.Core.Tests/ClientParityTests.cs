using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Task 4 of the Node parity work: the request fields, filters and fixes the server client's existing calls gained, against
    /// a fake transport (nothing here calls a server).
    /// </summary>
    [TestClass]
    public class ClientParityTests
    {
        private const string OrgKey = "sv_org_test_0123456789abcdef";
        private const string Personal = "sv_test_personal_0123456789";

        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly SplatterVaultClient Client;

            public Rig(string key = OrgKey)
            {
                var options = new SvClientOptions
                {
                    BaseUrl = FakeTransport.Base,
                    Transport = Transport,
                    Delay = (wait, ct) => Task.CompletedTask
                };
                options.Retry.Jitter = 0;
                Client = new SplatterVaultClient(key, options);
            }

            public Rig Answer(JToken body, int status = 200)
            {
                Transport.Handler = r => Task.FromResult(Http.Json(status, body));
                return this;
            }

            public SvHttpRequest Only
            {
                get
                {
                    Assert.AreEqual(1, Transport.Requests.Count, "requests sent");
                    return Transport.Requests[0];
                }
            }

            public JObject OnlyBody => (JObject)SvJson.Parse(Only.Body);
        }

        private static JObject Session(int id = 1) => new JObject { ["id"] = id, ["status"] = "Pending" };

        [TestMethod]
        public async Task CreateSendsEveryNodeField()
        {
            var rig = new Rig().Answer(Session(), 201);
            var request = new CreateSessionRequest
            {
                gameKey = "g", friendlyName = "n", serverName = "srv", mode = "ranked", volumeId = 3,
                configFileOverrides = new Dictionary<string, Dictionary<string, string>> { ["7"] = new Dictionary<string, string> { ["k"] = "v" } },
                presetId = 9, reservedIpId = 4, isLive = true, shareConnectionInfo = false, matchSize = "medium"
            };
            await rig.Client.CreateCreditSessionAsync(request);
            var body = rig.OnlyBody;
            Assert.AreEqual("srv", (string)body["serverName"]);
            Assert.AreEqual("ranked", (string)body["mode"]);
            Assert.AreEqual(3, (int)body["volumeId"]);
            Assert.AreEqual("v", (string)body["configFileOverrides"]["7"]["k"]);
            Assert.AreEqual(9, (int)body["presetId"]);
            Assert.AreEqual(4, (int)body["reservedIpId"]);
            Assert.IsTrue((bool)body["isLive"]);
            Assert.IsFalse((bool)body["shareConnectionInfo"]);
            Assert.AreEqual("medium", (string)body["matchSize"]);

            // The subscription route sends them too.
            var sub = new Rig().Answer(Session(), 201);
            await sub.Client.CreateSubscriptionSessionAsync(request);
            Assert.AreEqual("srv", (string)sub.OnlyBody["serverName"]);
            Assert.AreEqual("/subscriptions/sessions", FakeTransport.PathOf(sub.Only));
        }

        [TestMethod]
        public async Task UnsetNewFieldsAreNotSent()
        {
            var rig = new Rig().Answer(Session(), 201);
            await rig.Client.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g" });
            var names = rig.OnlyBody.Properties().Select(p => p.Name).OrderBy(n => n).ToArray();
            CollectionAssert.AreEqual(new[] { "gameTypeConfigKey", "region" }, names);
        }

        [TestMethod]
        public async Task ClaimSendsEveryNodeFieldAndReturnsServerInstanceId()
        {
            var rig = new Rig().Answer(new JObject { ["sessionId"] = 5, ["serverInstanceId"] = 77, ["connection"] = null });
            var request = new ClaimPoolServerRequest
            {
                presetId = 2, isLive = true, shareConnectionInfo = true, streamUrl = "https://s.test/x",
                organizationId = 8, ttlSeconds = 120,
                configFileOverrides = new Dictionary<string, Dictionary<string, string>> { ["1"] = new Dictionary<string, string> { ["a"] = "b" } },
                shareTargets = new PoolClaimShareTargets { groupIds = new List<int> { 1 }, teamIds = new List<int> { 2, 3 }, userIds = new List<int> { 4 } }
            };
            var answer = await rig.Client.ClaimPoolServerAsync(6, request);
            Assert.AreEqual("/server-pools/6/claim", FakeTransport.PathOf(rig.Only));
            var body = rig.OnlyBody;
            Assert.AreEqual(2, (int)body["presetId"]);
            Assert.IsTrue((bool)body["isLive"]);
            Assert.IsTrue((bool)body["shareConnectionInfo"]);
            Assert.AreEqual("https://s.test/x", (string)body["streamUrl"]);
            Assert.AreEqual(8, (int)body["organizationId"]);
            Assert.AreEqual(120, (int)body["ttlSeconds"]);
            Assert.AreEqual("b", (string)body["configFileOverrides"]["1"]["a"]);
            Assert.AreEqual(2, (int)body["shareTargets"]["teamIds"][0]);
            Assert.AreEqual(2, body["shareTargets"]["teamIds"].Count());
            Assert.AreEqual(1, (int)body["shareTargets"]["groupIds"][0]);
            Assert.AreEqual(4, (int)body["shareTargets"]["userIds"][0]);
            Assert.AreEqual(5, answer.sessionId);
            Assert.AreEqual(77, answer.serverInstanceId);
        }

        [TestMethod]
        public async Task RescheduleCanClearEndTime()
        {
            foreach (bool credit in new[] { true, false })
            {
                var rig = new Rig().Answer(Session());
                if (credit) await rig.Client.UpdateCreditSessionScheduleAsync(4, null, null, true);
                else await rig.Client.UpdateSubscriptionSessionScheduleAsync(4, null, null, true);
                var body = rig.OnlyBody;
                Assert.IsTrue(body.ContainsKey("scheduledEndTime"));
                Assert.AreEqual(JTokenType.Null, body["scheduledEndTime"].Type);
                Assert.IsFalse(body.ContainsKey("scheduledStartTime"));
            }
            // The old overload still leaves an unset end time out.
            var old = new Rig().Answer(Session());
            await old.Client.UpdateCreditSessionScheduleAsync(4, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            Assert.IsFalse(old.OnlyBody.ContainsKey("scheduledEndTime"));
            // An end time together with clear is refused before sending.
            var both = new Rig().Answer(Session());
            await Assert.ThrowsExceptionAsync<ArgumentException>(() =>
                both.Client.UpdateCreditSessionScheduleAsync(4, null, DateTime.UtcNow, true));
            Assert.AreEqual(0, both.Transport.Requests.Count);
        }

        [TestMethod]
        public async Task ListCreditSessionsFilters()
        {
            var rig = new Rig().Answer(new JArray(Session(1)));
            var list = await rig.Client.ListCreditSessionsAsync(new ListSessionsQuery { organizationId = 0, status = "Active,Pending" });
            Assert.AreEqual(FakeTransport.Base + "/credits/sessions?organizationId=0&status=Active%2CPending", rig.Only.Url);
            Assert.AreEqual(OrgKey, rig.Only.Headers["X-API-Key"]);
            Assert.AreEqual(1, list.Count);

            var none = new Rig().Answer(new JArray());
            await none.Client.ListCreditSessionsAsync();
            Assert.AreEqual(FakeTransport.Base + "/credits/sessions", none.Only.Url);
        }

        [TestMethod]
        public async Task ListSubscriptionSessionsFilters()
        {
            var rig = new Rig().Answer(new JArray(Session(2)));
            var list = await rig.Client.ListSubscriptionSessionsAsync(new ListSessionsQuery { organizationId = 7 });
            Assert.AreEqual(FakeTransport.Base + "/subscriptions/sessions?organizationId=7", rig.Only.Url);
            Assert.AreEqual(2, list.Single().id);

            var mine = new Rig().Answer(new JArray(Session(3)));
            var l2 = await mine.Client.ListMySessionsAsync(new ListMySessionsQuery { gameType = "my game", status = "Active" });
            Assert.AreEqual(FakeTransport.Base + "/game-sessions/my-sessions?gameType=my%20game&status=Active", mine.Only.Url);
            Assert.AreEqual(3, l2.Single().id);
        }

        [TestMethod]
        public async Task OrgKeyReachesKeyOrgBilling()
        {
            // The org id is known (as after CreateAsync), yet the key routes are still reachable.
            var rig = new Rig().Answer(new JObject { ["balance"] = 1, ["availableBalance"] = 1 });
            rig.Client.OrganizationId = 7;
            var stats = await rig.Client.GetKeyOrgCreditsAsync();
            Assert.AreEqual(FakeTransport.Base + "/org/credits", rig.Only.Url);
            Assert.AreEqual(1f, stats.availableBalance);

            var subs = new Rig().Answer(new JArray(new JObject { ["id"] = 1, ["status"] = "active" }));
            subs.Client.OrganizationId = 7;
            var all = await subs.Client.GetKeyOrgSubscriptionsAsync(9);
            Assert.AreEqual(FakeTransport.Base + "/org/subscription?organizationId=9", subs.Only.Url);
            Assert.AreEqual("active", all.Single().status);
        }

        [TestMethod]
        public async Task SlimStatsAndStripeHistoryQueries()
        {
            var a = new Rig().Answer(Session());
            await a.Client.GetSessionAsync(4, true);
            Assert.AreEqual(FakeTransport.Base + "/game-sessions/4?slim=true", a.Only.Url);

            var a2 = new Rig().Answer(Session());
            await a2.Client.GetSessionAsync(4, false);
            Assert.AreEqual(FakeTransport.Base + "/game-sessions/4", a2.Only.Url);

            var b = new Rig().Answer(new JObject());
            await b.Client.GetCreditStatsAsync(12);
            Assert.AreEqual(FakeTransport.Base + "/credits/stats?organizationId=12", b.Only.Url);

            var c = new Rig().Answer(new JObject());
            await c.Client.GetSubscriptionAsync(true);
            Assert.AreEqual(FakeTransport.Base + "/subscriptions?includeStripeHistory=true", c.Only.Url);
        }

        [TestMethod]
        public async Task CreateDoesNotMutateCallersRequest()
        {
            foreach (bool credit in new[] { true, false })
            {
                var rig = new Rig().Answer(Session(), 201);
                rig.Client.OrganizationId = 7;
                var request = new CreateSessionRequest { gameKey = "g", playerIps = new List<string> { "192.0.2.1" } };
                if (credit) await rig.Client.CreateCreditSessionAsync(request);
                else await rig.Client.CreateSubscriptionSessionAsync(request);
                Assert.AreEqual(7, (int)rig.OnlyBody["organizationId"]);
                Assert.IsNull(request.organizationId, "the caller's request is left as it was");
                Assert.AreEqual("192.0.2.1", (string)rig.OnlyBody["playerIps"][0]);
            }
        }

        [TestMethod]
        public async Task CancelScheduleReturnsMessage()
        {
            var answer = new JObject { ["message"] = "Schedule cancelled", ["session"] = Session(4) };
            var credit = await new Rig().Answer(answer).Client.CancelCreditSessionScheduleAsync(4);
            Assert.AreEqual(4, credit.id);
            Assert.AreEqual("Schedule cancelled", credit.cancelScheduleMessage);
            var sub = await new Rig().Answer(answer).Client.CancelSubscriptionSessionScheduleAsync(4);
            Assert.AreEqual("Schedule cancelled", sub.cancelScheduleMessage);
        }

        [TestMethod]
        public async Task AvailableBalancePrefersApiValue()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["balance"] = 10, ["subscriptionBalance"] = 6, ["adHocBalance"] = 4, ["subscriptionCreditsFrozen"] = false, ["availableBalance"] = 3.5
            });
            var balance = await rig.Client.GetCreditBalanceAsync();
            Assert.AreEqual(3.5f, balance.GetAvailableBalance());
            // Without the API's value it is worked out as before.
            var old = new CreditBalance { subscriptionBalance = 6, adHocBalance = 4, subscriptionCreditsFrozen = true };
            Assert.AreEqual(4f, old.GetAvailableBalance());
        }

        [TestMethod]
        public async Task BannedIsMapped()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["banned"] = true, ["type"] = "ip", ["scopes"] = new JArray("FULL_PLATFORM", "SESSIONS"), ["reason"] = "Banned until Friday."
            }, 403);
            try
            {
                await rig.Client.GetCreditBalanceAsync();
                Assert.Fail("expected a refusal");
            }
            catch (SvApiException e)
            {
                Assert.AreEqual(403, e.Status);
                Assert.AreEqual("banned", e.ErrorCode);
                Assert.IsTrue(e.Message.Contains("Banned until Friday."), e.Message);
                Assert.AreEqual("ip", (string)e.Details["type"]);
                Assert.AreEqual("FULL_PLATFORM", (string)e.Details["scopes"][0]);
                Assert.AreEqual("SESSIONS", (string)e.Details["scopes"][1]);
            }
        }

        [TestMethod]
        public async Task EmptyStringsAndEmptyShareTargetsAreNotSent()
        {
            var create = new Rig().Answer(Session(), 201);
            await create.Client.CreateCreditSessionAsync(new CreateSessionRequest { gameKey = "g", serverName = "", mode = "", matchSize = "" });
            CollectionAssert.AreEqual(new[] { "gameTypeConfigKey", "region" },
                create.OnlyBody.Properties().Select(p => p.Name).OrderBy(n => n).ToArray());

            var claim = new Rig().Answer(new JObject { ["sessionId"] = 1, ["serverInstanceId"] = 2 });
            await claim.Client.ClaimPoolServerAsync(3, new ClaimPoolServerRequest
            {
                streamUrl = "", shareTargets = new PoolClaimShareTargets { groupIds = new List<int>(), teamIds = null, userIds = new List<int>() }
            });
            Assert.AreEqual(0, claim.OnlyBody.Properties().Count(), claim.Only.Body);

            var some = new Rig().Answer(new JObject { ["sessionId"] = 1, ["serverInstanceId"] = 2 });
            await some.Client.ClaimPoolServerAsync(3, new ClaimPoolServerRequest { shareTargets = new PoolClaimShareTargets { userIds = new List<int> { 9 } } });
            Assert.AreEqual(9, (int)some.OnlyBody["shareTargets"]["userIds"][0]);
        }

        [TestMethod]
        public async Task StripeHistoryAndInvoicesDeserialize()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["current"] = null, ["all"] = new JArray(),
                ["history"] = new JArray(new JObject { ["id"] = "sub_1" }), ["invoices"] = new JArray(new JObject { ["id"] = "in_1" }, new JObject { ["id"] = "in_2" })
            });
            var details = await rig.Client.GetSubscriptionAsync(true);
            Assert.AreEqual("sub_1", (string)details.history[0]["id"]);
            Assert.AreEqual(2, details.invoices.Count);
        }

        [TestMethod]
        public async Task StripeHistoryAndInvoiceDatesStayText()
        {
            const string Stamp = "2026-12-14T15:04:05.123Z";
            var rig = new Rig();
            rig.Transport.Handler = r => Task.FromResult(new SvHttpResponse(200,
                "{\"current\":null,\"all\":[],\"history\":[{\"id\":\"sub_1\",\"created\":\"" + Stamp + "\"}],\"invoices\":[{\"id\":\"in_1\",\"paidAt\":\"" + Stamp + "\",\"lines\":[{\"at\":\"" + Stamp + "\"}]}]}"));
            var details = await rig.Client.GetSubscriptionAsync(true);
            Assert.AreEqual(JTokenType.String, details.history[0]["created"].Type);
            Assert.AreEqual(Stamp, (string)details.history[0]["created"]);
            Assert.AreEqual(JTokenType.String, details.invoices[0]["paidAt"].Type);
            Assert.AreEqual(Stamp, (string)details.invoices[0]["paidAt"]);
            Assert.AreEqual(Stamp, (string)details.invoices[0]["lines"][0]["at"]);

            var none = new Rig().Answer(new JObject { ["current"] = null, ["all"] = new JArray() });
            var plain = await none.Client.GetSubscriptionAsync();
            Assert.IsNull(plain.history);
            Assert.IsNull(plain.invoices);
        }

        [TestMethod]
        public async Task GetMySessionsAsyncUnchanged()
        {
            var org = new Rig();
            org.Transport.Handler = r => Task.FromResult(Http.Json(200, new JArray(Session(FakeTransport.PathOf(r) == "/credits/sessions" ? 1 : 2))));
            var merged = await org.Client.GetMySessionsAsync();
            CollectionAssert.AreEqual(new[] { 1, 2 }, merged.Select(s => s.id).ToArray());
            Assert.AreEqual(FakeTransport.Base + "/credits/sessions", org.Transport.Requests[0].Url);
            Assert.AreEqual(FakeTransport.Base + "/subscriptions/sessions", org.Transport.Requests[1].Url);

            var personal = new Rig(Personal).Answer(new JArray(Session()));
            await personal.Client.GetMySessionsAsync();
            Assert.AreEqual(FakeTransport.Base + "/game-sessions/my-sessions", personal.Only.Url);
            // The old default region stays.
            Assert.AreEqual("NYC3", new CreateSessionRequest().region);
        }
    }
}
