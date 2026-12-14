using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Player servers (Runtime/Models.cs): what the six SplatterVaultClient player-server calls check and send
    /// (PlayerServersRequest), the answers they read, and the exception a refusal becomes (ApiFailure).
    /// </summary>
    [TestClass]
    public class PlayerServerTests
    {
        private const string State = "0123456789abcdef";

        private static readonly JsonSerializerSettings WireSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            FloatParseHandling = FloatParseHandling.Double
        };

        [TestMethod]
        public void ConnectJson_HasTheRequiredFieldsAndOmitsTheLimit()
        {
            var body = JObject.Parse(PlayerServersRequest.ConnectJson(7, "p-1", "Ada", "https://x.test/cb", State, null));
            Assert.AreEqual(7, (int)body["gameId"]);
            Assert.AreEqual("p-1", (string)body["playerId"]);
            Assert.AreEqual("Ada", (string)body["playerDisplayName"]);
            Assert.AreEqual("https://x.test/cb", (string)body["redirectUri"]);
            Assert.AreEqual(State, (string)body["state"]);
            Assert.IsFalse(body.ContainsKey("suggestedMonthlyLimit"));
            Assert.AreEqual(5, body.Count);
        }

        [TestMethod]
        public void ConnectJson_SendsTheSuggestedLimit()
        {
            var body = JObject.Parse(PlayerServersRequest.ConnectJson(7, "p-1", "Ada", "https://x.test/cb", State, 200));
            Assert.AreEqual(200, (int)body["suggestedMonthlyLimit"]);
        }

        [TestMethod]
        public void ConnectJson_RefusesBadInputBeforeSending()
        {
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(0, "p", "Ada", "u", State, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, " ", "Ada", "u", State, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, "p", "", "u", State, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, "p", new string('a', 65), "u", State, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, "p", "Ada", null, State, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, "p", "Ada", "u", null, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, "p", "Ada", "u", "short", null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, "p", "Ada", "u", new string('s', 513), null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, "p", "Ada", "u", State, 24));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectJson(1, "p", "Ada", "u", State, 100001));
            PlayerServersRequest.ConnectJson(1, "p", "Ada", "u", new string('s', 512), 25);
            PlayerServersRequest.ConnectJson(1, "p", "Ada", "u", State, 100000);
        }

        [TestMethod]
        public void ExchangeJson_HasCodeAndRedirectUri()
        {
            var body = JObject.Parse(PlayerServersRequest.ExchangeJson("abc", "https://x.test/cb"));
            Assert.AreEqual("abc", (string)body["code"]);
            Assert.AreEqual("https://x.test/cb", (string)body["redirectUri"]);
            Assert.AreEqual(2, body.Count);
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ExchangeJson("", "u"));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ExchangeJson("c", null));
        }

        [TestMethod]
        public void Paths_AreBuiltAndEscaped()
        {
            Assert.AreEqual("/studio/player-connect", PlayerServersRequest.ConnectPath);
            Assert.AreEqual("/studio/player-connect/exchange", PlayerServersRequest.ExchangePath);
            Assert.AreEqual("/studio/players/p-1/connection?gameId=7", PlayerServersRequest.ConnectionPath("p-1", 7));
            Assert.AreEqual("/studio/players/p-1/servers", PlayerServersRequest.ServersPath("p-1"));
            Assert.AreEqual("/studio/players/p-1/servers?gameId=7", PlayerServersRequest.ListPath("p-1", 7));
            Assert.AreEqual("/studio/players/p-1/servers/42/stop", PlayerServersRequest.StopPath("p-1", 42));
            Assert.AreEqual("/studio/players/a%2Fb%3Fc/servers", PlayerServersRequest.ServersPath("a/b?c"));
        }

        [TestMethod]
        public void Paths_RefuseMissingIds()
        {
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectionPath("", 7));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ConnectionPath("p", 0));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ListPath(null, 7));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.ListPath("p", -1));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StopPath("p", 0));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StopPath(" ", 3));
        }

        [TestMethod]
        public void StartJson_SendsOnlyWhatWasGiven()
        {
            var minimal = JObject.Parse(PlayerServersRequest.StartJson(7, 3, null, null, null, null));
            Assert.AreEqual(2, minimal.Count);
            Assert.AreEqual(7, (int)minimal["gameId"]);
            Assert.AreEqual(3, (int)minimal["serverSizeId"]);

            var full = JObject.Parse(PlayerServersRequest.StartJson(7, 3, "us-east", "Ada's lobby",
                new Dictionary<string, string> { ["--lobby-format"] = "ffa" }, 30));
            Assert.AreEqual("us-east", (string)full["requestedArea"]);
            Assert.AreEqual("Ada's lobby", (string)full["friendlyName"]);
            Assert.AreEqual("ffa", (string)full["launchArgs"]["--lobby-format"]);
            Assert.AreEqual(30, (int)full["idleTimeoutMinutes"]);
            Assert.IsFalse(full.ContainsKey("region"));

            // An empty launchArgs map is left out, like null.
            Assert.IsFalse(JObject.Parse(PlayerServersRequest.StartJson(7, 3, null, null, new Dictionary<string, string>(), null)).ContainsKey("launchArgs"));
        }

        [TestMethod]
        public void StartJson_RefusesBadInput()
        {
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StartJson(0, 3, null, null, null, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StartJson(7, 0, null, null, null, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StartJson(7, 3, " ", null, null, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StartJson(7, 3, null, "", null, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StartJson(7, 3, null, new string('n', 65), null, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StartJson(7, 3, null, null, null, 4));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StartJson(7, 3, null, null, null, 1441));
            Assert.ThrowsException<ArgumentException>(() => PlayerServersRequest.StartJson(7, 3, null, null,
                new Dictionary<string, string> { [" "] = "x" }, null));
            PlayerServersRequest.StartJson(7, 3, null, null, null, 5);
            PlayerServersRequest.StartJson(7, 3, null, null, null, 1440);
        }

        [TestMethod]
        public void Connection_ReadsBuyUrlAndNeedsCredits()
        {
            var c = JsonConvert.DeserializeObject<PlayerConnection>(@"{ ""playerId"": ""p-1"", ""connected"": true,
                ""spending"": { ""enabled"": true, ""monthlyLimit"": 500, ""spentThisMonth"": 12.5, ""remaining"": 487.5 },
                ""canStart"": false, ""buyUrl"": ""https://splattervault.com/buy?x=1"", ""needsCredits"": true }", WireSettings);
            Assert.IsTrue(c.connected);
            Assert.IsFalse(c.canStart);
            Assert.IsTrue(c.needsCredits);
            Assert.AreEqual("https://splattervault.com/buy?x=1", c.buyUrl);
            Assert.AreEqual(500, c.spending.monthlyLimit);
            Assert.AreEqual(487.5, c.spending.remaining);
        }

        [TestMethod]
        public void Connection_AnOlderApiLeavesBuyUrlAndNeedsCreditsOut()
        {
            var c = JsonConvert.DeserializeObject<PlayerConnection>(@"{ ""playerId"": ""p-1"", ""connected"": false,
                ""spending"": { ""enabled"": false, ""monthlyLimit"": null, ""spentThisMonth"": 0, ""remaining"": 0 }, ""canStart"": false }", WireSettings);
            Assert.IsNull(c.buyUrl);
            Assert.IsFalse(c.needsCredits);
            Assert.IsNull(c.spending.monthlyLimit);
        }

        [TestMethod]
        public void StartedServerAndList_ReadTheirAnswers()
        {
            var started = JsonConvert.DeserializeObject<StartedPlayerServer>(
                @"{ ""id"": 91, ""code"": ""ABCD"", ""status"": ""Pending"", ""friendlyName"": ""Ada lobby"", ""connection"": null }", WireSettings);
            Assert.AreEqual(91, started.id);
            Assert.AreEqual("Pending", started.status);
            Assert.IsNull(started.connection);

            var list = JsonConvert.DeserializeObject<List<PlayerServerSummary>>(@"[
                { ""id"": 91, ""code"": ""ABCD"", ""status"": ""Active"", ""friendlyName"": ""a"", ""createdAt"": ""2026-12-13T10:00:00.000Z"",
                  ""stoppedAt"": null, ""stopReason"": null, ""connection"": { ""host"": ""1.2.3.4"", ""primaryPort"": 7777 } },
                { ""id"": 90, ""code"": null, ""status"": ""Stopped"", ""friendlyName"": null, ""createdAt"": ""2026-12-12T10:00:00.000Z"",
                  ""stoppedAt"": ""2026-12-12T11:00:00.000Z"", ""stopReason"": ""idle"", ""connection"": null } ]", WireSettings);
            Assert.AreEqual(2, list.Count);
            Assert.AreEqual("1.2.3.4", list[0].connection.host);
            Assert.AreEqual(7777, list[0].connection.primaryPort);
            Assert.AreEqual("idle", list[1].stopReason);
            Assert.IsNull(list[1].connection);

            var stop = JsonConvert.DeserializeObject<StopPlayerServerResult>(@"{ ""id"": 91, ""status"": ""Stopped"" }", WireSettings);
            Assert.AreEqual("Stopped", stop.status);

            var link = JsonConvert.DeserializeObject<PlayerConnectStart>(@"{ ""authorizeUrl"": ""https://splattervault.com/connect?r=1"", ""expiresIn"": 600 }", WireSettings);
            Assert.AreEqual(600, link.expiresIn);
        }

        [TestMethod]
        public void ApiFailure_ExposesBuyUrlCodeAndStatus()
        {
            var ex = ApiFailure.From(402,
                @"{ ""error"": ""insufficient_credits"", ""message"": ""Not enough credits."", ""buyUrl"": ""https://splattervault.com/buy?x=1"" }", "HTTP/1.1 402");
            Assert.AreEqual(402, ex.Status);
            Assert.AreEqual("insufficient_credits", ex.ErrorCode);
            Assert.AreEqual("https://splattervault.com/buy?x=1", ex.BuyUrl);
            Assert.AreEqual("API Error: Not enough credits.", ex.Message);
            Assert.IsTrue(ex.Is("insufficient_credits"));
        }

        [TestMethod]
        public void ApiFailure_WithoutBuyUrlOrBody()
        {
            var off = ApiFailure.From(403, @"{ ""error"": ""spending_off"", ""message"": ""Turned off."" }", "x");
            Assert.AreEqual("spending_off", off.ErrorCode);
            Assert.IsNull(off.BuyUrl);

            var html = ApiFailure.From(502, "<html>bad gateway</html>", "HTTP/1.1 502");
            Assert.AreEqual(502, html.Status);
            Assert.IsNull(html.ErrorCode);
            Assert.IsNull(html.BuyUrl);
            Assert.IsTrue(html.Message.StartsWith("API Error: "));

            var none = ApiFailure.From(0, null, "Cannot connect to destination host");
            Assert.AreEqual(0, none.Status);
            Assert.AreEqual("API Error: Cannot connect to destination host", none.Message);
        }

        [TestMethod]
        public void ApiFailure_KeepsTheFrameworkShapeMessage()
        {
            var ex = ApiFailure.From(404, @"{ ""name"": ""NOT_FOUND"", ""message"": ""Not found"", ""status"": 404 }", "x");
            Assert.AreEqual("API Error: NOT_FOUND: Not found", ex.Message);
            Assert.IsNull(ex.BuyUrl);
        }

        [TestMethod]
        public void BuyUrl_IsNotAStringFieldOnlyWhenAString()
        {
            var ex = ApiFailure.From(402, @"{ ""error"": ""insufficient_credits"", ""message"": ""m"", ""buyUrl"": 5 }", "x");
            Assert.IsNull(ex.BuyUrl);
        }
    }
}
