using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Player areas (Runtime/Models.cs): PlayerAreasRequest (what GetPlayerAreasAsync checks and sends for
    /// POST /regions/player-areas) and the PlayerAreasResponse answer.
    /// </summary>
    [TestClass]
    public class PlayerAreaTests
    {
        private static List<string> Ips(int n)
        {
            return Enumerable.Range(1, n).Select(i => "203.0.113." + i).ToList();
        }

        [TestMethod]
        public void Validate_AcceptsOneAndMaxIps()
        {
            PlayerAreasRequest.Validate(Ips(1), null);
            PlayerAreasRequest.Validate(Ips(100), null);
            Assert.AreEqual(100, PlayerAreasRequest.MaxIps);
        }

        [TestMethod]
        public void Validate_RejectsNullEmptyAndTooManyIps()
        {
            Assert.ThrowsException<ArgumentException>(() => PlayerAreasRequest.Validate(null, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerAreasRequest.Validate(new List<string>(), null));
            Assert.ThrowsException<ArgumentException>(() => PlayerAreasRequest.Validate(Ips(101), null));
        }

        [TestMethod]
        public void Validate_RejectsNullOrBlankIpEntry()
        {
            Assert.ThrowsException<ArgumentException>(() => PlayerAreasRequest.Validate(new List<string> { "192.0.2.4", null }, null));
            Assert.ThrowsException<ArgumentException>(() => PlayerAreasRequest.Validate(new List<string> { "  " }, null));
        }

        [TestMethod]
        public void Validate_RejectsEmptyAreasListAndBadAreaEntries()
        {
            Assert.ThrowsException<ArgumentException>(() => PlayerAreasRequest.Validate(Ips(1), new List<string>()));
            Assert.ThrowsException<ArgumentException>(() => PlayerAreasRequest.Validate(Ips(1), new List<string> { "" }));
            Assert.ThrowsException<ArgumentException>(() => PlayerAreasRequest.Validate(Ips(1), new List<string> { null }));
            Assert.ThrowsException<ArgumentException>(() =>
                PlayerAreasRequest.Validate(Ips(1), Enumerable.Repeat("us-east", RegionArea.All.Count + 1).ToList()));
            PlayerAreasRequest.Validate(Ips(1), RegionArea.All.ToList());
            Assert.AreEqual(8, PlayerAreasRequest.MaxAreas);
            PlayerAreasRequest.Validate(Ips(1), new List<string> { "us-east", "europe" });
        }

        [TestMethod]
        public void ToJson_LeavesOutAreasWhenNull_AndKeepsOrder()
        {
            JObject withoutAreas = JObject.Parse(PlayerAreasRequest.ToJson(new[] { "192.0.2.9", "192.0.2.1" }, null));
            Assert.IsNull(withoutAreas["areas"]);
            CollectionAssert.AreEqual(new[] { "192.0.2.9", "192.0.2.1" }, withoutAreas["playerIps"].Select(t => (string)t).ToArray());

            JObject withAreas = JObject.Parse(PlayerAreasRequest.ToJson(new[] { "192.0.2.1" }, new[] { "europe", "us-east" }));
            CollectionAssert.AreEqual(new[] { "europe", "us-east" }, withAreas["areas"].Select(t => (string)t).ToArray());
        }

        [TestMethod]
        public void Response_Deserializes_PlacedAndUnplaced()
        {
            const string json = "{\"players\":[" +
                "{\"ip\":\"203.0.113.5\",\"located\":true,\"area\":\"us-east\",\"region\":\"NYC3\",\"countryCode\":\"US\"}," +
                "{\"ip\":\"10.0.0.1\",\"located\":false,\"area\":\"us-east\",\"region\":null,\"countryCode\":null}]}";
            var settings = new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore, FloatParseHandling = FloatParseHandling.Double };
            PlayerAreasResponse r = JsonConvert.DeserializeObject<PlayerAreasResponse>(json, settings);
            Assert.AreEqual(2, r.players.Count);
            Assert.AreEqual("203.0.113.5", r.players[0].ip);
            Assert.IsTrue(r.players[0].located);
            Assert.AreEqual("us-east", r.players[0].area);
            Assert.AreEqual("NYC3", r.players[0].region);
            Assert.AreEqual("US", r.players[0].countryCode);
            Assert.IsFalse(r.players[1].located);
            Assert.AreEqual("us-east", r.players[1].area);
            Assert.IsNull(r.players[1].region);
            Assert.IsNull(r.players[1].countryCode);
        }
    }
}
