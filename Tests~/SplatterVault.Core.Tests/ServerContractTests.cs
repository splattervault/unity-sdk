using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// The contract between this SDK and the Studio API description (Tools~/sdk-mock/studio-api.json, a byte copy of the
    /// Node SDK's openapi/studio-api.json): every operation a studio backend calls with its organization API key is in
    /// the operation table, and every table entry is in the description. Ports Node's test/contract.test.ts.
    /// </summary>
    [TestClass]
    public class ServerContractTests
    {
        /// <summary>The public operations (security: []) the SDK calls for a studio backend.</summary>
        private static readonly string[] PublicSdkOps = { "regions.nearest", "regions.areas" };

        /// <summary>Of those, the ones whose answer the API key changes.</summary>
        private static readonly string[] KeyOptionalOps = { "regions.areas" };

        /// <summary>The safe non-GET operations: each is quoted in Node's src/operations.ts.</summary>
        private static readonly string[] SafeWrites =
        {
            "playerAuth.studio.importPlayers",
            "regions.nearest",
            "regions.playerAreas",
            "store.studio.importCatalog",
            "store.studio.importHoldings",
            "studioData.clearPlayerData",
            "studioData.getPlayersData",
            "studioData.importData",
            "studioData.resolvePlayers",
            "voice.mute",
            "voice.unmute",
            "voice.updateParticipant"
        };

        private sealed class SpecOp
        {
            public string Id;
            public string Method;
            public string Path;
            public JArray Security;
            public JToken Node;
        }

        private static string FindUp(string relative)
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = System.IO.Path.Combine(dir.FullName, relative);
                if (File.Exists(candidate) || Directory.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            throw new FileNotFoundException("Not found above the test binaries: " + relative);
        }

        private static List<SpecOp> SpecOps()
        {
            var spec = JObject.Parse(File.ReadAllText(FindUp(System.IO.Path.Combine("Tools~", "sdk-mock", "studio-api.json"))));
            var list = new List<SpecOp>();
            foreach (var path in ((JObject)spec["paths"]).Properties())
            {
                foreach (var item in ((JObject)path.Value).Properties())
                {
                    if (!(item.Value is JObject op) || op["operationId"] == null) continue;
                    list.Add(new SpecOp
                    {
                        Id = (string)op["operationId"],
                        Method = item.Name.ToUpperInvariant(),
                        Path = path.Name,
                        Security = op["security"] as JArray,
                        Node = op
                    });
                }
            }
            return list;
        }

        private static bool HasOrgKey(SpecOp op)
        {
            return op.Security != null && op.Security.OfType<JObject>().Any(s => s.ContainsKey("orgApiKey"));
        }

        private static List<SpecOp> SdkOps()
        {
            return SpecOps().Where(o => HasOrgKey(o) || PublicSdkOps.Contains(o.Id)).ToList();
        }

        [TestMethod]
        public void EveryOperationInTheSpecIsInTheTable()
        {
            var missing = SdkOps().Select(o => o.Id).Where(id => !SvServerOperations.All.ContainsKey(id)).ToList();
            CollectionAssert.AreEqual(new string[0], missing);
        }

        [TestMethod]
        public void EveryTableOperationIsInTheSpec()
        {
            var fromSpec = SdkOps().Select(o => o.Id).OrderBy(x => x, StringComparer.Ordinal).ToList();
            var fromTable = SvServerOperations.All.Keys.OrderBy(x => x, StringComparer.Ordinal).ToList();
            CollectionAssert.AreEqual(fromSpec, fromTable);
        }

        [TestMethod]
        public void TableHas67Operations()
        {
            Assert.AreEqual(67, SvServerOperations.All.Count);
        }

        [TestMethod]
        public void MethodsAndPathsMatchTheSpec()
        {
            foreach (var op in SdkOps())
            {
                var mine = SvServerOperations.Get(op.Id);
                Assert.AreEqual(op.Method, mine.Method, op.Id);
                Assert.AreEqual(op.Path, mine.Path, op.Id);
            }
        }

        [TestMethod]
        public void PublicOperationsHaveNoSecurity()
        {
            var publicOps = SpecOps().Where(o => PublicSdkOps.Contains(o.Id)).ToList();
            CollectionAssert.AreEquivalent(PublicSdkOps, publicOps.Select(o => o.Id).ToList());
            foreach (var op in publicOps)
            {
                Assert.IsNotNull(op.Security, op.Id);
                Assert.AreEqual(0, op.Security.Count, op.Id);
            }
            var keyless = SvServerOperations.All.Values.Where(o => o.Public).Select(o => o.Id).ToList();
            CollectionAssert.AreEquivalent(PublicSdkOps, keyless);
            var keyOptional = SvServerOperations.All.Values.Where(o => o.KeyOptional).Select(o => o.Id).ToList();
            CollectionAssert.AreEquivalent(KeyOptionalOps, keyOptional);
            foreach (var op in publicOps.Where(o => KeyOptionalOps.Contains(o.Id)))
                StringAssert.Matches((string)op.Node["description"], new System.Text.RegularExpressions.Regex(@"send your API key \(X-API-Key\)"));
        }

        [TestMethod]
        public void KeyedOperationsDeclareApiKeySecurity()
        {
            foreach (var entry in SvServerOperations.All.Values.Where(o => !o.Public))
            {
                var op = SpecOps().Single(s => s.Id == entry.Id);
                Assert.IsTrue(HasOrgKey(op), entry.Id + " must declare orgApiKey security");
            }
        }

        [TestMethod]
        public void IdempotencyKeyModeMatchesTheSpecHeader()
        {
            foreach (var op in SdkOps())
            {
                var takesKey = (op.Node["parameters"] as JArray ?? new JArray()).Any(p =>
                    (string)p["in"] == "header" && string.Equals((string)p["name"], "idempotency-key", StringComparison.OrdinalIgnoreCase));
                Assert.AreEqual(takesKey, SvServerOperations.Get(op.Id).Retry == SvRetryMode.IdempotencyKey, op.Id);
            }
        }

        [TestMethod]
        public void SafeWritesMatchNodesList()
        {
            var safeWrites = SvServerOperations.All.Values
                .Where(o => o.Retry == SvRetryMode.Safe && o.Method != "GET")
                .Select(o => o.Id)
                .OrderBy(x => x, StringComparer.Ordinal)
                .ToList();
            CollectionAssert.AreEqual(SafeWrites, safeWrites);
            foreach (var op in SvServerOperations.All.Values.Where(o => o.Method == "GET"))
                Assert.AreEqual(SvRetryMode.Safe, op.Retry, op.Id);
        }

        [TestMethod]
        public void GetThrowsAndNamesTheUnknownId()
        {
            var ex = Assert.ThrowsException<KeyNotFoundException>(() => SvServerOperations.Get("no.such.op"));
            StringAssert.Contains(ex.Message, "no.such.op");
        }

        [TestMethod]
        public void EveryPackageFileHasAMetaFile()
        {
            var root = System.IO.Path.GetDirectoryName(FindUp(System.IO.Path.Combine("Runtime", "SplatterVaultClient.cs")));
            root = System.IO.Path.GetDirectoryName(root);
            var guids = new Dictionary<string, string>();
            foreach (var folder in new[] { "Runtime", "Core", "Editor" })
            {
                var top = System.IO.Path.Combine(root, folder);
                var entries = Directory.GetFileSystemEntries(top, "*", SearchOption.AllDirectories);
                foreach (var entry in entries)
                {
                    if (entry.EndsWith(".meta", StringComparison.Ordinal))
                    {
                        var owner = entry.Substring(0, entry.Length - ".meta".Length);
                        Assert.IsTrue(File.Exists(owner) || Directory.Exists(owner), "orphan .meta: " + entry);
                        var guid = File.ReadLines(entry).FirstOrDefault(l => l.StartsWith("guid: ", StringComparison.Ordinal));
                        Assert.IsNotNull(guid, "no guid in " + entry);
                        if (guids.TryGetValue(guid, out var other)) Assert.Fail("duplicate GUID " + guid + " in " + entry + " and " + other);
                        guids[guid] = entry;
                    }
                    else
                    {
                        Assert.IsTrue(File.Exists(entry + ".meta"), "missing .meta for " + entry);
                    }
                }
            }
        }
    }
}
