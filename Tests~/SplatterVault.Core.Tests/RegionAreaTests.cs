using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Region areas (Runtime/Models.cs): the RegionArea ids, CreateSessionRequest.SetRegionArea and playerIps,
    /// GameSession.requestedArea, the GET /regions/areas answer and how SplatterVaultClient.GetRegionAreasAsync builds
    /// that request (RegionAreasRequest), read and written with the same JSON settings as SplatterVaultClient.
    /// </summary>
    [TestClass]
    public class RegionAreaTests
    {
        // SplatterVaultClient.SerializerSettings
        private static readonly JsonSerializerSettings WireSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            FloatParseHandling = FloatParseHandling.Double
        };

        private static JObject Wire(CreateSessionRequest request)
        {
            return JObject.Parse(JsonConvert.SerializeObject(request, WireSettings));
        }

        // ---- RegionArea ids ----------------------------------------------------------------------------------------

        [TestMethod]
        public void AreaIds_AreTheApisIds_InDisplayOrder()
        {
            Assert.AreEqual("us-east", RegionArea.UsEast);
            Assert.AreEqual("us-central", RegionArea.UsCentral);
            Assert.AreEqual("us-west", RegionArea.UsWest);
            Assert.AreEqual("europe", RegionArea.Europe);
            Assert.AreEqual("southeast-asia", RegionArea.SoutheastAsia);
            Assert.AreEqual("south-asia", RegionArea.SouthAsia);
            Assert.AreEqual("oceania", RegionArea.Oceania);
            CollectionAssert.AreEqual(
                new[] { "us-east", "us-central", "us-west", "europe", "southeast-asia", "south-asia", "oceania", "latam" },
                RegionArea.All.ToArray());
            Assert.AreEqual(8, RegionArea.All.Count);
            Assert.AreEqual("latam", RegionArea.Latam);
        }

        [TestMethod]
        public void AreaIds_AreLowerCaseWithHyphens_AndNeverARegionCode()
        {
            var regionCodes = new HashSet<string>(Enum.GetNames(typeof(Region)), StringComparer.OrdinalIgnoreCase);
            foreach (var id in RegionArea.All)
            {
                Assert.IsTrue(Regex.IsMatch(id, "^[a-z]+(-[a-z]+)*$"), id);
                Assert.IsFalse(regionCodes.Contains(id), id + " is also a region code");
            }
            Assert.AreEqual(RegionArea.All.Count, RegionArea.All.Distinct().Count());
        }

        [TestMethod]
        public void AreaList_CannotBeChanged()
        {
            Assert.IsTrue(((ICollection<string>)RegionArea.All).IsReadOnly);
            Assert.ThrowsException<NotSupportedException>(() => ((IList<string>)RegionArea.All)[0] = "mars");
            Assert.AreEqual("us-east", RegionArea.All[0]);
        }

        [TestMethod]
        public void RegionEnum_IsUnchanged()
        {
            // Unity saves Region fields as numbers: areas must never become (or shift) enum members.
            var names = Enum.GetNames(typeof(Region));
            CollectionAssert.AreEqual(
                new[] { "NYC1", "NYC3", "ATL1", "RIC1", "TOR1", "SFO2", "SFO3", "LON1", "AMS3", "FRA1", "SGP1", "BLR1",
                        "SYD1", "MKC1", "VDFW", "VORD", "VMIA", "VLAX", "VSAO", "VMEX", "VSCL" },
                names);
            Assert.AreEqual(17, (int)Region.VLAX);
            Assert.AreEqual(18, (int)Region.VSAO);
            Assert.AreEqual(19, (int)Region.VMEX);
            Assert.AreEqual(20, (int)Region.VSCL);
            Assert.AreEqual("VSAO", Region.VSAO.ToApiString());
            Assert.AreEqual("VMEX", Region.VMEX.ToApiString());
            Assert.AreEqual("VSCL", Region.VSCL.ToApiString());
        }

        // ---- CreateSessionRequest ----------------------------------------------------------------------------------

        [TestMethod]
        public void SetRegionArea_SendsTheAreaIdAsRegion()
        {
            var request = new CreateSessionRequest { gameKey = "my-game" };
            request.SetRegionArea(RegionArea.Europe);
            Assert.AreEqual("europe", request.region);
            var wire = Wire(request);
            Assert.AreEqual("europe", (string)wire["region"]);
            Assert.AreEqual("my-game", (string)wire["gameTypeConfigKey"]);
        }

        [TestMethod]
        public void SetRegionArea_TakesAnyAreaId_Trimmed()
        {
            // New areas may be added before the SDK knows them; the API reads any letter case.
            var request = new CreateSessionRequest();
            request.SetRegionArea("  north-pole ");
            Assert.AreEqual("north-pole", request.region);
            request.SetRegionArea("US-EAST");
            Assert.AreEqual("US-EAST", request.region);
        }

        [TestMethod]
        public void SetRegionArea_RefusesNullOrBlank_AndKeepsTheRegion()
        {
            var request = new CreateSessionRequest();
            request.SetRegion(Region.FRA1);
            Assert.ThrowsException<ArgumentException>(() => request.SetRegionArea(null));
            Assert.ThrowsException<ArgumentException>(() => request.SetRegionArea(""));
            Assert.ThrowsException<ArgumentException>(() => request.SetRegionArea("   "));
            Assert.AreEqual("FRA1", request.region);
        }

        [TestMethod]
        public void SetRegion_StillSendsTheRegionCode_AndTheDefaultIsNyc3()
        {
            Assert.AreEqual("NYC3", (string)Wire(new CreateSessionRequest())["region"]);
            var request = new CreateSessionRequest();
            request.SetRegionArea(RegionArea.UsWest);
            request.SetRegion(Region.SFO3);
            Assert.AreEqual("SFO3", (string)Wire(request)["region"]);
        }

        [TestMethod]
        public void PlayerIps_AreLeftOut_WhenNullOrEmpty()
        {
            var request = new CreateSessionRequest { gameKey = "g" };
            Assert.IsFalse(Wire(request).ContainsKey("playerIps"));
            request.playerIps = new List<string>(); // what Unity's serializer makes of a null list
            Assert.IsFalse(Wire(request).ContainsKey("playerIps"));
            request.SetPlayerIps(new string[0]);
            Assert.IsFalse(Wire(request).ContainsKey("playerIps"));
        }

        [TestMethod]
        public void PlayerIps_AreSent_WithAnArea()
        {
            var ips = new List<string> { "198.51.100.23", "2001:db8::7" };
            var request = new CreateSessionRequest { gameKey = "g" };
            request.SetRegionArea(RegionArea.UsEast);
            request.SetPlayerIps(ips);
            ips.Add("203.0.113.9"); // a copy is kept
            var wire = Wire(request);
            Assert.AreEqual("us-east", (string)wire["region"]);
            CollectionAssert.AreEqual(new[] { "198.51.100.23", "2001:db8::7" }, wire["playerIps"].ToObject<string[]>());
            request.SetPlayerIps(null);
            Assert.IsNull(request.playerIps);
            Assert.IsFalse(Wire(request).ContainsKey("playerIps"));
        }

        // ---- GameSession.requestedArea -----------------------------------------------------------------------------

        [TestMethod]
        public void Session_ReadsRequestedArea_AndTheRealRegion()
        {
            var session = JsonConvert.DeserializeObject<GameSession>(
                @"{ ""id"": 601, ""status"": ""Pending"", ""region"": ""TOR1"", ""requestedArea"": ""us-east"" }", WireSettings);
            Assert.AreEqual("TOR1", session.region);
            Assert.AreEqual("us-east", session.requestedArea);
        }

        [TestMethod]
        public void Session_RequestedAreaIsNull_ForARegionCode_AndOnAnOlderApi()
        {
            var withNull = JsonConvert.DeserializeObject<GameSession>(
                @"{ ""id"": 602, ""region"": ""NYC3"", ""requestedArea"": null }", WireSettings);
            Assert.IsNull(withNull.requestedArea);
            var older = JsonConvert.DeserializeObject<GameSession>(@"{ ""id"": 603, ""region"": ""NYC3"" }", WireSettings);
            Assert.IsNull(older.requestedArea);
        }

        [TestMethod]
        public void SessionList_ReadsRequestedArea()
        {
            var sessions = JsonConvert.DeserializeObject<List<GameSession>>(
                @"[ { ""id"": 1, ""region"": ""FRA1"", ""requestedArea"": ""europe"" }, { ""id"": 2, ""region"": ""SFO3"" } ]",
                WireSettings);
            Assert.AreEqual("europe", sessions[0].requestedArea);
            Assert.IsNull(sessions[1].requestedArea);
        }

        // ---- GET /regions/areas ------------------------------------------------------------------------------------

        [TestMethod]
        public void AreasAnswer_IsRead()
        {
            var answer = JsonConvert.DeserializeObject<RegionAreasResponse>(@"{ ""areas"": [
                { ""id"": ""us-east"", ""label"": ""US East"", ""regions"": [ ""NYC3"", ""NYC1"", ""TOR1"", ""ATL1"", ""VMIA"" ] },
                { ""id"": ""oceania"", ""label"": ""Oceania"", ""regions"": [ ""SYD1"" ], ""somethingNew"": true }
            ], ""more"": 1 }", WireSettings);
            Assert.AreEqual(2, answer.areas.Count);
            Assert.AreEqual(RegionArea.UsEast, answer.areas[0].id);
            Assert.AreEqual("US East", answer.areas[0].label);
            CollectionAssert.AreEqual(new[] { "NYC3", "NYC1", "TOR1", "ATL1", "VMIA" }, answer.areas[0].regions);
            Assert.AreEqual("oceania", answer.areas[1].id);
            CollectionAssert.AreEqual(new[] { "SYD1" }, answer.areas[1].regions);
        }

        [TestMethod]
        public void AreasRequest_WithoutAGame_IsThePlainPath_AndSendsNoKey()
        {
            Assert.AreEqual("/regions/areas", RegionAreasRequest.Path(null, false));
            Assert.IsFalse(RegionAreasRequest.SendsApiKey(null, false));
        }

        [TestMethod]
        public void AreasRequest_WithAGame_SendsTheGameKey_AndTheApiKey()
        {
            Assert.AreEqual("/regions/areas?gameKey=sys_1774636058786_30e0fc4d", RegionAreasRequest.Path("sys_1774636058786_30e0fc4d", false));
            Assert.IsTrue(RegionAreasRequest.SendsApiKey("sys_1774636058786_30e0fc4d", false));
        }

        [TestMethod]
        public void AreasRequest_EscapesTheGameKey()
        {
            Assert.AreEqual("/regions/areas?gameKey=my%20game%26for%3Dpools", RegionAreasRequest.Path("my game&for=pools", false));
        }

        [TestMethod]
        public void AreasRequest_ForPools_NeverSendsTheKey()
        {
            Assert.AreEqual("/regions/areas?for=pools", RegionAreasRequest.Path(null, true));
            Assert.IsFalse(RegionAreasRequest.SendsApiKey(null, true));
            Assert.AreEqual("/regions/areas?gameKey=42&for=pools", RegionAreasRequest.Path("42", true));
            Assert.IsFalse(RegionAreasRequest.SendsApiKey("42", true));
        }

        [TestMethod]
        public void AreasRequest_RefusesABlankGameKey()
        {
            Assert.ThrowsException<ArgumentException>(() => RegionAreasRequest.Path("", false));
            Assert.ThrowsException<ArgumentException>(() => RegionAreasRequest.Path("  ", true));
        }

        // ---- IL2CPP: every JSON model is kept by Runtime/link.xml ---------------------------------------------------

        [TestMethod]
        public void EveryRuntimeModelIsInLinkXml()
        {
            // Newtonsoft.Json fills the models by reflection: a model missing from link.xml loses its setters in an
            // IL2CPP player build and every answer reads as empty fields. Every [Serializable] class of every Runtime
            // source file (Models.cs, MSTExtensions.cs, Server/, ...), sealed or not, under its file's namespace.
            string runtime = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile()), "..", "..", "Runtime"));
            var kept = new HashSet<string>(LinkXml(runtime).Descendants("type")
                .Where(t => (string)t.Attribute("preserve") == "all")
                .Select(t => (string)t.Attribute("fullname")));

            var serializable = new List<string>();
            foreach (var file in Directory.GetFiles(runtime, "*.cs", SearchOption.AllDirectories))
            {
                string source = File.ReadAllText(file);
                var ns = Regex.Match(source, @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline);
                var models = Regex.Matches(source, @"\[Serializable\]\s*public\s+(?:sealed\s+|abstract\s+)?(?:partial\s+)?class\s+(\w+)(<[^>]+>)?");
                if (models.Count == 0) continue;
                Assert.IsTrue(ns.Success, "no namespace in " + file);
                serializable.AddRange(models.Cast<Match>().Select(m =>
                    ns.Groups[1].Value + "." + m.Groups[1].Value + (m.Groups[2].Success ? "`" + m.Groups[2].Value.Split(',').Length : "")));
            }
            Assert.IsTrue(serializable.Count >= 50, "found " + serializable.Count + " models under Runtime/");
            CollectionAssert.Contains(serializable, "SplatterVault.RegionAreasResponse");
            CollectionAssert.Contains(serializable, "SplatterVault.MST.MSTServerInfo");
            CollectionAssert.Contains(serializable, "SplatterVault.NearestRegionsAnswer");
            CollectionAssert.Contains(serializable, "SplatterVault.ServerPool");
            CollectionAssert.Contains(serializable, "SplatterVault.PlayerSignIn");
            CollectionAssert.Contains(serializable, "SplatterVault.PlayerImportReport");
            var missing = serializable.Where(t => !kept.Contains(t)).ToList();
            Assert.AreEqual(0, missing.Count, "not kept by Runtime/link.xml: " + string.Join(", ", missing));
        }

        [TestMethod]
        public void LinkXmlKeepsTheSha512ThePlayerTokenVerifierUses()
        {
            // SHA512.Create() reaches its implementation through CryptoConfig: if IL2CPP stripped it, every player token
            // would be refused (signature). Unity's class library is mscorlib (netstandard is a facade over it).
            string runtime = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(ThisFile()), "..", "..", "Runtime"));
            var mscorlib = LinkXml(runtime).Descendants("assembly").Single(a => (string)a.Attribute("fullname") == "mscorlib");
            var sha = mscorlib.Elements("type").Single(t => (string)t.Attribute("fullname") == "System.Security.Cryptography.SHA512Managed");
            Assert.AreEqual("all", (string)sha.Attribute("preserve"));
        }

        private static System.Xml.Linq.XDocument LinkXml(string runtime) => System.Xml.Linq.XDocument.Load(Path.Combine(runtime, "link.xml"));

        private static string ThisFile([CallerFilePath] string path = null) => path;
    }
}
