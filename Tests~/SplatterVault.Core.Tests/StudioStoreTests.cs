using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Task 7 of the Node parity work: the studio store (<c>client.StudioStore</c>, Node <c>sv.store</c>). Ports the store
    /// cases of Node 0.8.0's tests against a fake transport.
    /// </summary>
    [TestClass]
    public class StudioStoreTests
    {
        private const string Key = "sv_org_test_0123456789abcdef";
        private const string Player = "8f14e45f-ceea-467f-a8f1-2a0e3f5b1c9d";
        private const string Txn = "11111111-2222-4333-8444-555555555555";
        private const string Base = "/store/studio";

        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly SplatterVaultClient Client;

            public Rig()
            {
                var options = new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = Transport, Delay = (wait, ct) => Task.CompletedTask };
                options.Retry.Jitter = 0;
                Client = new SplatterVaultClient(Key, options);
            }

            public Rig Answers(params SvHttpResponse[] answers)
            {
                Transport.Handler = r => Task.FromResult(answers[Math.Min(Transport.Requests.Count - 1, answers.Length - 1)]);
                return this;
            }

            public Rig Answer(JToken body, int status = 200) => Answers(Http.Json(status, body));

            public List<SvHttpRequest> Sent => Transport.Requests;
            public StudioStoreClient Store => Client.StudioStore;
        }

        private static JObject Body(SvHttpRequest r) => r.Body == null ? null : (JObject)SvJson.Parse(r.Body);

        private static async Task<T> Fails<T>(Task task) where T : Exception
        {
            try { await task; }
            catch (T e) { return e; }
            catch (Exception e) { Assert.Fail("Expected " + typeof(T).Name + ", got " + e.GetType().Name + ": " + e.Message); }
            Assert.Fail("Expected " + typeof(T).Name + ", but the call succeeded.");
            return null;
        }

        private static void Request(SvHttpRequest r, string method, string path)
        {
            Assert.AreEqual(method, r.Method);
            Assert.AreEqual(FakeTransport.Base + path, r.Url);
            Assert.AreEqual(Key, r.Headers["X-API-Key"]);
        }

        private static JObject TxnAnswer(bool replayed = false) => new JObject
        {
            ["txn"] = new JObject { ["id"] = Txn, ["kind"] = "grant", ["createdAt"] = "2026-12-01T10:00:00.000Z", ["reason"] = null, ["reverses"] = null },
            ["changes"] = new JArray(new JObject { ["currency"] = "GOLD", ["delta"] = 50, ["after"] = 150 }),
            ["balances"] = new JArray(new JObject { ["currency"] = "GOLD", ["amount"] = 150 }),
            ["items"] = new JArray(),
            ["shortfall"] = new JArray(new JObject { ["sku"] = "sword", ["missing"] = 1 }),
            ["replayed"] = replayed
        };

        private static JObject ReportAnswer() => new JObject
        {
            ["dryRun"] = true,
            ["counts"] = new JObject { ["rows"] = 2, ["created"] = 1, ["updated"] = 0, ["unchanged"] = 1, ["conflict"] = 0, ["invalid"] = 0 },
            ["results"] = new JArray(new JObject { ["line"] = 1, ["status"] = "created", ["sku"] = "sword" }, new JObject { ["line"] = 2, ["status"] = "unchanged", ["currency"] = "GOLD", ["message"] = "same" })
        };

        private static SvHttpResponse Server500() => Http.Json(500, new JObject { ["error"] = "server_error" });

        // ── one method / path / body test per operation ────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task GetCatalogReadsSettingsCurrenciesItems()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["settings"] = new JObject { ["enabled"] = true, ["playerPurchases"] = false, ["playerConsume"] = true, ["updatedAt"] = "2026-12-01T10:00:00.000Z" },
                ["currencies"] = new JArray(new JObject { ["code"] = "GOLD", ["name"] = "Gold", ["cap"] = 9000000000L, ["status"] = "active", ["updatedAt"] = "2026-12-01T10:00:00.000Z" }),
                ["items"] = new JArray(new JObject
                {
                    ["sku"] = "sword", ["name"] = "Sword", ["kind"] = "item", ["stackable"] = false, ["maxOwned"] = null, ["playerPurchasable"] = true, ["playerConsumable"] = false,
                    ["prices"] = new JArray(new JObject { ["currency"] = "GOLD", ["amount"] = 500 }), ["contents"] = new JArray(), ["tags"] = new JArray("a"),
                    ["custom"] = new JObject { ["t"] = "2026-12-01T10:00:00.000Z" }, ["status"] = "archived", ["updatedAt"] = "2026-12-01T10:00:00.000Z"
                })
            });
            StudioStoreCatalog c = await rig.Store.GetCatalogAsync();
            Request(rig.Sent.Single(), "GET", Base + "/catalog");
            Assert.IsNull(rig.Sent.Single().Body);
            Assert.IsTrue(c.settings.enabled);
            Assert.IsFalse(c.settings.playerPurchases);
            Assert.AreEqual(9000000000L, c.currencies[0].cap);
            Assert.AreEqual("archived", c.items[0].status);
            Assert.IsTrue(c.items[0].playerPurchasable);
            Assert.AreEqual(500, c.items[0].prices[0].amount);
            Assert.AreEqual("2026-12-01T10:00:00.000Z", c.settings.updatedAt, "dates stay strings");
            Assert.AreEqual("2026-12-01T10:00:00.000Z", (string)c.items[0].custom["t"], "also inside values");
        }

        [TestMethod]
        public async Task GetPlayerReadsHoldings()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["player"] = new JObject { ["id"] = Player },
                ["balances"] = new JArray(new JObject { ["currency"] = "GOLD", ["amount"] = 7 }),
                ["items"] = new JArray(new JObject { ["instanceId"] = Txn, ["sku"] = "sword", ["quantity"] = 1, ["custom"] = null, ["acquiredAt"] = "2026-12-01T10:00:00.000Z" })
            });
            StoreHoldings h = await rig.Store.GetPlayerAsync(Player);
            Request(rig.Sent.Single(), "GET", Base + "/players/" + Player);
            Assert.AreEqual(Player, h.player.id);
            Assert.AreEqual(7, h.balances[0].amount);
            Assert.AreEqual("sword", h.items[0].sku);
            Assert.AreEqual("2026-12-01T10:00:00.000Z", h.items[0].acquiredAt);
        }

        [TestMethod]
        public async Task GetHistorySendsBefore()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["txns"] = new JArray(new JObject
                {
                    ["id"] = Txn, ["kind"] = "grant", ["createdAt"] = "2026-12-01T10:00:00.000Z", ["reverses"] = null, ["changes"] = new JArray(), ["shortfall"] = new JArray(),
                    ["actorType"] = "org_key", ["reason"] = "gift"
                }),
                ["next"] = null
            });
            StoreHistoryPage page = await rig.Store.GetHistoryAsync(Player, "cursor-1");
            Request(rig.Sent.Single(), "GET", Base + "/players/" + Player + "/history?before=cursor-1");
            Assert.AreEqual("org_key", page.txns[0].actorType);
            Assert.AreEqual("gift", page.txns[0].reason);
            Assert.IsNull(page.next);

            var none = new Rig().Answer(new JObject { ["txns"] = new JArray(), ["next"] = null });
            await none.Store.GetHistoryAsync(Player);
            Request(none.Sent.Single(), "GET", Base + "/players/" + Player + "/history");
        }

        [TestMethod]
        public async Task GrantPostsLinesWithAnIdempotencyKey()
        {
            var rig = new Rig().Answer(TxnAnswer(), 201);
            StoreTxnResult r = await rig.Store.GrantAsync(Player, new StoreGrantRequest
            {
                lines = new List<StoreGrantLine>
                {
                    new StoreGrantLine { sku = "sword", quantity = 2, custom = new JObject { ["skin"] = "red" } },
                    new StoreGrantLine { currency = "GOLD", amount = 50 }
                },
                reason = "welcome"
            });
            Request(rig.Sent.Single(), "POST", Base + "/players/" + Player + "/grants");
            JObject body = Body(rig.Sent.Single());
            Assert.AreEqual("welcome", (string)body["reason"]);
            JObject first = (JObject)body["lines"][0];
            Assert.AreEqual("sword", (string)first["sku"]);
            Assert.AreEqual(2, (long)first["quantity"]);
            Assert.AreEqual("red", (string)first["custom"]["skin"]);
            Assert.IsNull(first["currency"], "one of sku or currency");
            JObject second = (JObject)body["lines"][1];
            Assert.AreEqual("GOLD", (string)second["currency"]);
            Assert.AreEqual(50, (long)second["amount"]);
            Assert.IsNull(second["sku"]);
            Assert.IsFalse(string.IsNullOrEmpty(rig.Sent.Single().Headers["Idempotency-Key"]));
            Assert.AreEqual(Txn, r.txn.id);
            Assert.AreEqual(1, r.shortfall[0].missing);
            Assert.IsFalse(r.replayed);
        }

        [TestMethod]
        public async Task ConsumePostsSkuInstanceAndCurrencyLines()
        {
            var rig = new Rig().Answer(TxnAnswer(), 201);
            await rig.Store.ConsumeAsync(Player, new StoreStudioConsumeRequest
            {
                lines = new List<StoreConsumeLine>
                {
                    new StoreConsumeLine { sku = "potion", quantity = 3 },
                    new StoreConsumeLine { instanceId = Txn },
                    new StoreConsumeLine { currency = "GOLD", amount = 10 }
                }
            });
            Request(rig.Sent.Single(), "POST", Base + "/players/" + Player + "/consume");
            JArray lines = (JArray)Body(rig.Sent.Single())["lines"];
            Assert.AreEqual("potion", (string)lines[0]["sku"]);
            Assert.AreEqual(3, (long)lines[0]["quantity"]);
            Assert.AreEqual(Txn, (string)lines[1]["instanceId"]);
            Assert.IsNull(lines[1]["quantity"]);
            Assert.AreEqual(10, (long)lines[2]["amount"]);
            Assert.IsTrue(rig.Sent.Single().Headers.ContainsKey("Idempotency-Key"));
        }

        [TestMethod]
        public async Task PurchasePostsTheRequest()
        {
            var rig = new Rig().Answer(TxnAnswer(), 201);
            await rig.Store.PurchaseAsync(Player, new StoreStudioPurchaseRequest { sku = "sword", currency = "GOLD", quantity = 2, expectedPrice = 500, reason = "shop" });
            Request(rig.Sent.Single(), "POST", Base + "/players/" + Player + "/purchases");
            JObject body = Body(rig.Sent.Single());
            Assert.AreEqual("sword", (string)body["sku"]);
            Assert.AreEqual("GOLD", (string)body["currency"]);
            Assert.AreEqual(2, (long)body["quantity"]);
            Assert.AreEqual(500, (long)body["expectedPrice"]);
            Assert.AreEqual("shop", (string)body["reason"]);
            Assert.IsTrue(rig.Sent.Single().Headers.ContainsKey("Idempotency-Key"));
        }

        [TestMethod]
        public async Task UpdateItemPatchesCustomAndCanSendNull()
        {
            var rig = new Rig().Answer(TxnAnswer(), 201);
            await rig.Store.UpdateItemAsync(Player, Txn, new StoreItemUpdateRequest { custom = new JObject { ["skin"] = "blue" } });
            Request(rig.Sent.Single(), "PATCH", Base + "/players/" + Player + "/items/" + Txn);
            Assert.AreEqual("blue", (string)Body(rig.Sent.Single())["custom"]["skin"]);
            Assert.IsTrue(rig.Sent.Single().Headers.ContainsKey("Idempotency-Key"));

            var clear = new Rig().Answer(TxnAnswer(), 201);
            await clear.Store.UpdateItemAsync(Player, Txn, new StoreItemUpdateRequest { custom = null });
            JObject body = Body(clear.Sent.Single());
            Assert.IsTrue(body.ContainsKey("custom"), "null clears the data, so it is sent");
            Assert.AreEqual(JTokenType.Null, body["custom"].Type);
        }

        [TestMethod]
        public async Task UpdateItemEscapesTheInstanceId()
        {
            var rig = new Rig().Answer(TxnAnswer(), 201);
            await rig.Store.UpdateItemAsync(Player, "a/b?c#d", new StoreItemUpdateRequest { custom = new JObject() });
            Assert.AreEqual(FakeTransport.Base + Base + "/players/" + Player + "/items/a%2Fb%3Fc%23d", rig.Sent.Single().Url);
        }

        [TestMethod]
        public async Task ReversePostsTxnOrOriginalKey()
        {
            var rig = new Rig().Answer(TxnAnswer(), 201);
            await rig.Store.ReverseAsync(Player, new StoreReversalRequest { txn = Txn, reason = "fraud" });
            Request(rig.Sent.Single(), "POST", Base + "/players/" + Player + "/reversals");
            JObject body = Body(rig.Sent.Single());
            Assert.AreEqual(Txn, (string)body["txn"]);
            Assert.AreEqual("fraud", (string)body["reason"]);
            Assert.IsNull(body["originalKey"]);
            Assert.IsTrue(rig.Sent.Single().Headers.ContainsKey("Idempotency-Key"));

            var byKey = new Rig().Answer(TxnAnswer(), 201);
            await byKey.Store.ReverseAsync(Player, new StoreReversalRequest { originalKey = "k-1" });
            Assert.AreEqual("k-1", (string)Body(byKey.Sent.Single())["originalKey"]);
        }

        [TestMethod]
        public async Task SyncMetaPurchasesPostsGameAndApp()
        {
            var rig = new Rig().Answer(new JObject { ["granted"] = 1, ["alreadyGranted"] = 2, ["unmapped"] = 3, ["consumePending"] = 4 });
            MetaPurchaseSyncAnswer a = await rig.Store.SyncMetaPurchasesAsync(Player, new StudioMetaPurchaseSyncRequest { gameId = 42, appId = "app-1" });
            Request(rig.Sent.Single(), "POST", Base + "/players/" + Player + "/platform-purchases/meta");
            JObject body = Body(rig.Sent.Single());
            Assert.AreEqual(42, (long)body["gameId"]);
            Assert.AreEqual("app-1", (string)body["appId"]);
            Assert.IsFalse(rig.Sent.Single().Headers.ContainsKey("Idempotency-Key"));
            Assert.AreEqual(1, a.granted);
            Assert.AreEqual(2, a.alreadyGranted);
            Assert.AreEqual(3, a.unmapped);
            Assert.AreEqual(4, a.consumePending);
        }

        [TestMethod]
        public async Task ImportCatalogPostsRows()
        {
            var rig = new Rig().Answer(ReportAnswer());
            StoreImportReport r = await rig.Store.ImportCatalogAsync(new StoreCatalogImportRequest
            {
                dryRun = true, format = "playfab", overwrite = true,
                codeMap = new Dictionary<string, string> { ["GD"] = "GOLD" },
                rows = new List<JObject> { new JObject { ["ItemId"] = "sword" } }
            });
            Request(rig.Sent.Single(), "POST", Base + "/imports/catalog");
            JObject body = Body(rig.Sent.Single());
            Assert.IsTrue((bool)body["dryRun"]);
            Assert.AreEqual("playfab", (string)body["format"]);
            Assert.IsTrue((bool)body["overwrite"]);
            Assert.AreEqual("GOLD", (string)body["codeMap"]["GD"]);
            Assert.AreEqual("sword", (string)body["rows"][0]["ItemId"]);
            Assert.IsFalse(rig.Sent.Single().Headers.ContainsKey("Idempotency-Key"));
            Assert.IsTrue(r.dryRun);
            Assert.AreEqual(2, r.counts.rows);
            Assert.AreEqual("created", r.results[0].status);
            Assert.AreEqual("GOLD", r.results[1].currency);
        }

        [TestMethod]
        public async Task ImportHoldingsPostsRows()
        {
            var rig = new Rig().Answer(ReportAnswer());
            await rig.Store.ImportHoldingsAsync(new StoreHoldingsImportRequest
            {
                gameId = 42, dryRun = false, createMissingPlayers = true, source = "playfab", metaAgreement = true,
                rows = new List<StoreHoldingsRow>
                {
                    new StoreHoldingsRow
                    {
                        player = new StudioPlayerRef { provider = "steam", providerId = "7656" }, displayName = "Ann",
                        balances = new Dictionary<string, long> { ["GOLD"] = 5 },
                        items = new List<JObject> { new JObject { ["sku"] = "sword", ["quantity"] = 1 } }
                    },
                    new StoreHoldingsRow { playerId = Player }
                }
            });
            Request(rig.Sent.Single(), "POST", Base + "/imports/holdings");
            JObject body = Body(rig.Sent.Single());
            Assert.AreEqual(42, (long)body["gameId"]);
            Assert.IsFalse((bool)body["dryRun"]);
            Assert.IsTrue((bool)body["createMissingPlayers"]);
            Assert.AreEqual("playfab", (string)body["source"]);
            Assert.IsTrue((bool)body["metaAgreement"]);
            Assert.AreEqual("steam", (string)body["rows"][0]["player"]["provider"]);
            Assert.AreEqual(5, (long)body["rows"][0]["balances"]["GOLD"]);
            Assert.AreEqual("sword", (string)body["rows"][0]["items"][0]["sku"]);
            Assert.AreEqual(Player, (string)body["rows"][1]["playerId"]);
        }

        // ── idempotency (Review Focus 3) ───────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task GrantKeepsOneIdempotencyKeyAcrossRetries()
        {
            var rig = new Rig().Answers(Server500(), Http.Json(503, new JObject { ["error"] = "unavailable" }), Http.Json(201, TxnAnswer()));
            await rig.Store.GrantAsync(Player, GrantOne());
            Assert.AreEqual(3, rig.Sent.Count);
            string key = rig.Sent[0].Headers["Idempotency-Key"];
            Assert.IsFalse(string.IsNullOrEmpty(key));
            Assert.IsTrue(rig.Sent.All(r => r.Headers["Idempotency-Key"] == key), "one key for every attempt");

            var again = new Rig().Answer(TxnAnswer());
            await again.Store.GrantAsync(Player, GrantOne());
            Assert.AreNotEqual(key, again.Sent.Single().Headers["Idempotency-Key"], "a new call makes a new key");
        }

        [TestMethod]
        public async Task CallerIdempotencyKeyUsedAsIs()
        {
            var rig = new Rig().Answers(Server500(), Http.Json(200, TxnAnswer(true)));
            StoreTxnResult r = await rig.Store.GrantAsync(Player, GrantOne(), idempotencyKey: "my-key-1");
            Assert.IsTrue(rig.Sent.All(x => x.Headers["Idempotency-Key"] == "my-key-1"));
            Assert.IsTrue(r.replayed);

            foreach (Func<StudioStoreClient, string, Task> call in new Func<StudioStoreClient, string, Task>[]
            {
                (s, k) => s.ConsumeAsync(Player, new StoreStudioConsumeRequest { lines = new List<StoreConsumeLine> { new StoreConsumeLine { currency = "GOLD", amount = 1 } } }, k),
                (s, k) => s.PurchaseAsync(Player, new StoreStudioPurchaseRequest { sku = "a", currency = "GOLD" }, k),
                (s, k) => s.UpdateItemAsync(Player, Txn, new StoreItemUpdateRequest { custom = null }, k),
                (s, k) => s.ReverseAsync(Player, new StoreReversalRequest { txn = Txn }, k)
            })
            {
                var each = new Rig().Answer(TxnAnswer());
                await call(each.Store, "caller-" + each.GetHashCode());
                Assert.AreEqual("caller-" + each.GetHashCode(), each.Sent.Single().Headers["Idempotency-Key"]);
            }
        }

        [TestMethod]
        public async Task InvalidIdempotencyKeyIsRefusedBeforeSending()
        {
            var rig = new Rig().Answer(TxnAnswer());
            await Fails<ArgumentException>(rig.Store.GrantAsync(Player, GrantOne(), idempotencyKey: "bad key with spaces"));
            Assert.AreEqual(0, rig.Sent.Count);
        }

        [TestMethod]
        public async Task TheIdempotencyKeyIsOnTheError()
        {
            var rig = new Rig().Answer(new JObject { ["error"] = "server_error" }, 500);
            var generated = await Fails<SvApiException>(rig.Store.GrantAsync(Player, GrantOne()));
            Assert.IsFalse(string.IsNullOrEmpty(generated.IdempotencyKey));
            Assert.IsTrue(rig.Sent.All(r => r.Headers["Idempotency-Key"] == generated.IdempotencyKey));
            Assert.IsTrue(generated.IsOutcomeUnknown);

            var given = new Rig().Answer(new JObject { ["error"] = "insufficient_funds" }, 409);
            var refused = await Fails<SvApiException>(given.Store.PurchaseAsync(Player, new StoreStudioPurchaseRequest { sku = "a", currency = "GOLD" }, "mine-9"));
            Assert.AreEqual("mine-9", refused.IdempotencyKey);
            Assert.AreEqual("insufficient_funds", refused.ErrorCode);
        }

        [TestMethod]
        public async Task MetaSyncIsNeverRetried()
        {
            var rig = new Rig().Answers(Server500(), Http.Json(200, new JObject()));
            var e = await Fails<SvApiException>(rig.Store.SyncMetaPurchasesAsync(Player, new StudioMetaPurchaseSyncRequest { gameId = 1 }));
            Assert.AreEqual(1, rig.Sent.Count);
            Assert.IsTrue(e.IsOutcomeUnknown);
        }

        [TestMethod]
        public async Task ImportsAreRetried()
        {
            var rig = new Rig().Answers(Http.Json(503, new JObject { ["error"] = "unavailable" }), Http.Json(200, ReportAnswer()));
            await rig.Store.ImportCatalogAsync(new StoreCatalogImportRequest { dryRun = false, format = "sv", rows = new List<JObject> { new JObject() } });
            Assert.AreEqual(2, rig.Sent.Count);

            var holdings = new Rig().Answers(Server500(), Http.Json(200, ReportAnswer()));
            await holdings.Store.ImportHoldingsAsync(new StoreHoldingsImportRequest { gameId = 1, dryRun = false, rows = new List<StoreHoldingsRow> { new StoreHoldingsRow { playerId = Player } } });
            Assert.AreEqual(2, holdings.Sent.Count);
        }

        // ── player refs and plumbing (Review Focus 4) ──────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task StorePlayerRefIsEscaped()
        {
            var rig = new Rig().Answer(new JObject { ["player"] = new JObject { ["id"] = Player }, ["balances"] = new JArray(), ["items"] = new JArray() });
            await rig.Store.GetPlayerAsync("steam:7656");
            Assert.AreEqual(FakeTransport.Base + Base + "/players/steam%3A7656", rig.Sent.Last().Url);
            await rig.Store.GetPlayerAsync("xsolla:proj/1:u?x=1#y");
            Assert.AreEqual(FakeTransport.Base + Base + "/players/xsolla%3Aproj%2F1%3Au%3Fx%3D1%23y", rig.Sent.Last().Url);
            await rig.Store.GetPlayerAsync("../../admin");
            Assert.AreEqual(FakeTransport.Base + Base + "/players/..%2F..%2Fadmin", rig.Sent.Last().Url);

            var grant = new Rig().Answer(TxnAnswer());
            await grant.Store.GrantAsync("meta:a b/c", GrantOne());
            Assert.AreEqual(FakeTransport.Base + Base + "/players/meta%3Aa%20b%2Fc/grants", grant.Sent.Single().Url);
        }

        [TestMethod]
        public async Task BadPlayerRefsAreRefusedBeforeSending()
        {
            var rig = new Rig().Answer(TxnAnswer());
            string reported = null;
            await Fails<ArgumentException>(rig.Store.GetPlayerAsync(null));
            await Fails<ArgumentException>(rig.Store.GetPlayerAsync(""));
            await Fails<ArgumentException>(rig.Store.GetPlayerAsync("."));
            await Fails<ArgumentException>(rig.Store.GetPlayerAsync("..", onError: m => reported = m));
            await Fails<ArgumentException>(rig.Store.UpdateItemAsync(Player, "..", new StoreItemUpdateRequest()));
            await Fails<ArgumentNullException>(rig.Store.GrantAsync(Player, null));
            await Fails<ArgumentNullException>(rig.Store.ImportCatalogAsync(null));
            Assert.IsNotNull(reported, "onError gets the refusal");
            Assert.AreEqual(0, rig.Sent.Count);
        }

        [TestMethod]
        public async Task CallbacksGetTheAnswerOrTheError()
        {
            var rig = new Rig().Answer(TxnAnswer());
            StoreTxnResult got = null;
            await rig.Store.GrantAsync(Player, GrantOne(), onSuccess: r => got = r);
            Assert.AreEqual(Txn, got.txn.id);

            var bad = new Rig().Answer(new JObject { ["error"] = "forbidden" }, 403);
            string message = null;
            await Fails<SvApiException>(bad.Store.GrantAsync(Player, GrantOne(), onError: m => message = m));
            StringAssert.StartsWith(message, "API Error: ");
        }

        // ── history pager ──────────────────────────────────────────────────────────────────────────────────────────────

        private static JObject HistoryPage(string next) => new JObject { ["txns"] = new JArray(), ["next"] = next };

        [TestMethod]
        public async Task HistoryPagesFollowBefore()
        {
            var rig = new Rig().Answers(Http.Json(200, HistoryPage("b1")), Http.Json(200, HistoryPage("b2")), Http.Json(200, HistoryPage(null)));
            var pager = rig.Store.HistoryPagesAsync(Player);
            Assert.AreEqual(0, rig.Sent.Count, "nothing is sent until NextAsync");
            int pages = 0;
            while (await pager.NextAsync() != null) pages++;
            Assert.AreEqual(3, pages);
            Assert.IsTrue(pager.Done);
            Assert.IsNull(await pager.NextAsync());
            Assert.AreEqual(3, rig.Sent.Count, "no request after the last page");
            Assert.AreEqual(FakeTransport.Base + Base + "/players/" + Player + "/history", rig.Sent[0].Url);
            Assert.AreEqual(FakeTransport.Base + Base + "/players/" + Player + "/history?before=b1", rig.Sent[1].Url);
            Assert.AreEqual(FakeTransport.Base + Base + "/players/" + Player + "/history?before=b2", rig.Sent[2].Url);
        }

        [TestMethod]
        public async Task HistoryPagesStartFromBeforeAndAreRetryableAfterAFailure()
        {
            var rig = new Rig().Answers(Http.Json(400, new JObject { ["error"] = "invalid" }), Http.Json(200, HistoryPage(null)));
            var pager = rig.Store.HistoryPagesAsync(Player, "start");
            await Fails<SvApiException>(pager.NextAsync());
            Assert.IsFalse(pager.Done);
            Assert.IsNotNull(await pager.NextAsync());
            StringAssert.EndsWith(rig.Sent[0].Url, "?before=start");
            StringAssert.EndsWith(rig.Sent[1].Url, "?before=start");
        }

        [TestMethod]
        public async Task HistoryPagerGivesTheRepeatedCursorPageThenFails()
        {
            var same = new Rig().Answers(Http.Json(200, HistoryPage("c1")), Http.Json(200, HistoryPage("c1")));
            var pager = same.Store.HistoryPagesAsync(Player);
            Assert.IsNotNull(await pager.NextAsync());
            Assert.IsNotNull(await pager.NextAsync(), "the page that carried the repeated cursor is still given");
            Assert.IsFalse(pager.Done);
            Assert.AreEqual(2, same.Sent.Count);
            var e = await Fails<SvApiException>(pager.NextAsync());
            Assert.AreEqual(SvApiException.InvalidResponseCode, e.ErrorCode);
            Assert.AreEqual("store.studio.getPlayerHistory", e.OperationId);
            Assert.AreEqual("GET", e.Method);
            Assert.AreEqual("/store/studio/players/{player}/history", e.Path);
            Assert.IsTrue(pager.Done);
            Assert.AreEqual(2, same.Sent.Count, "no request for the failure");
            var again = await Fails<SvApiException>(pager.NextAsync());
            Assert.AreEqual(SvApiException.InvalidResponseCode, again.ErrorCode, "sticky: never a normal end");
            Assert.AreEqual(2, same.Sent.Count, "stopped: no endless loop");
        }

        [TestMethod]
        public async Task HistoryPagerEndsOnAnEmptyNext()
        {
            // Like Node (`!page.next`): an empty next ends the walk, with no error and no second request.
            var rig = new Rig().Answers(Http.Json(200, HistoryPage("")), Http.Json(200, HistoryPage(null)));
            var pager = rig.Store.HistoryPagesAsync(Player);
            Assert.IsNotNull(await pager.NextAsync());
            Assert.IsTrue(pager.Done, "an empty next ends the walk");
            Assert.IsNull(await pager.NextAsync());
            Assert.AreEqual(1, rig.Sent.Count);
        }

        private static StoreGrantRequest GrantOne() => new StoreGrantRequest { lines = new List<StoreGrantLine> { new StoreGrantLine { currency = "GOLD", amount = 1 } } };
    }
}
