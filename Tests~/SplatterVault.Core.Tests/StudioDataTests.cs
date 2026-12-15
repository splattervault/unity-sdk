using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Task 6 of the Node parity work: the studio data calls (<c>client.StudioData</c>, Node <c>sv.playerData</c>). Ports the
    /// playerData cases of Node 0.8.0's test/methods.test.ts and test/retry.test.ts against a fake transport.
    /// </summary>
    [TestClass]
    public class StudioDataTests
    {
        private const string Key = "sv_org_test_0123456789abcdef";
        private const string Player = "8f14e45f-ceea-467f-a8f1-2a0e3f5b1c9d";
        private const string Data = "/studio-data/games/42";

        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly SplatterVaultClient Client;

            public Rig(Action<SvClientOptions> tweak = null)
            {
                var options = new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = Transport, Delay = (wait, ct) => Task.CompletedTask };
                options.Retry.Jitter = 0;
                tweak?.Invoke(options);
                Client = new SplatterVaultClient(Key, options);
            }

            public Rig Answers(params SvHttpResponse[] answers)
            {
                Transport.Handler = r => Task.FromResult(answers[Math.Min(Transport.Requests.Count - 1, answers.Length - 1)]);
                return this;
            }

            public Rig Answer(JToken body, int status = 200) => Answers(Http.Json(status, body));

            public List<SvHttpRequest> Sent => Transport.Requests;
            public StudioDataClient Data => Client.StudioData;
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

        private static JObject Entry() => new JObject
        {
            ["value"] = new JObject { ["gun"] = "pistol" }, ["version"] = 3, ["sizeBytes"] = 14, ["updatedAt"] = "2026-11-02T00:00:00.000Z", ["updatedBy"] = "studio"
        };

        private static JObject Results(params JObject[] r) => new JObject { ["results"] = new JArray(r) };

        private static JObject Report() => new JObject
        {
            ["importId"] = "c0ffee00-0000-4000-8000-000000000001",
            ["dryRun"] = true,
            ["counts"] = new JObject { ["rows"] = 1, ["created"] = 0, ["updated"] = 1, ["unchanged"] = 0, ["conflict"] = 0, ["invalid"] = 0 },
            ["results"] = new JArray(new JObject { ["line"] = 1, ["status"] = "updated", ["playerId"] = Player, ["message"] = "ok" })
        };

        private static void Request(SvHttpRequest r, string method, string path)
        {
            Assert.AreEqual(method, r.Method);
            Assert.AreEqual(FakeTransport.Base + path, r.Url);
            Assert.AreEqual(Key, r.Headers["X-API-Key"]);
        }

        // ── one method / path / body test per operation ────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task ResolvePostsRefsAndPlayerIds()
        {
            var rig = new Rig().Answer(new JObject { ["players"] = new JArray(new JObject { ["index"] = 0, ["id"] = Player }, new JObject { ["index"] = 1, ["id"] = null }) });
            var answer = await rig.Data.ResolveAsync(42, new object[] { new StudioPlayerRef { provider = "steam", providerId = "76561198000000000" }, Player });
            Request(rig.Sent.Single(), "POST", Data + "/players/resolve");
            Assert.IsTrue(JToken.DeepEquals(new JObject { ["refs"] = new JArray(new JObject { ["provider"] = "steam", ["providerId"] = "76561198000000000" }, Player) }, Body(rig.Sent[0])), rig.Sent[0].Body);
            Assert.AreEqual(Player, answer.players[0].id);
            Assert.AreEqual(1, answer.players[1].index);
            Assert.IsNull(answer.players[1].id);
            await Fails<ArgumentException>(rig.Data.ResolveAsync(42, new object[] { 5 }));
        }

        [TestMethod]
        public async Task GetReadsStoresAndKeysFromTheQuery()
        {
            var rig = new Rig().Answer(new JObject { ["data"] = new JObject { ["player"] = new JObject { ["coins"] = Entry() } } });
            var answer = await rig.Data.GetAsync(42, Player, new DataReadQuery { stores = new List<string> { "player", "readonly" }, keys = new List<string> { "coins", "level" }, keysOnly = true });
            var r = rig.Sent.Single();
            Request(r, "GET", Data + "/players/" + Player + "/data?stores=player%2Creadonly&keys=coins%2Clevel&keysOnly=true");
            Assert.IsNull(r.Body);
            var coins = answer.data.player["coins"];
            Assert.AreEqual(3, coins.version);
            Assert.AreEqual(14, coins.sizeBytes);
            Assert.AreEqual("studio", coins.updatedBy);
            Assert.AreEqual("pistol", (string)coins.value["gun"]);
            Assert.IsNull(answer.data.@readonly);

            var all = new Rig().Answer(new JObject { ["data"] = new JObject() });
            await all.Data.GetAsync(42, Player);
            Request(all.Sent.Single(), "GET", Data + "/players/" + Player + "/data");
        }

        [TestMethod]
        public async Task GetRefusesAnEmptyStoresOrKeysList()
        {
            var rig = new Rig().Answer(new JObject { ["data"] = new JObject() });
            await Fails<ArgumentException>(rig.Data.GetAsync(42, Player, new DataReadQuery { stores = new List<string>() }));
            await Fails<ArgumentException>(rig.Data.GetAsync(42, Player, new DataReadQuery { keys = new List<string>() }));
            await Fails<ArgumentException>(rig.Data.GetGameDataAsync(42, new DataReadQuery { keys = new List<string>() }));
            await Fails<ArgumentException>(rig.Data.GetManyAsync(42, new PlayersDataRequest { players = new List<string> { Player }, stores = new List<string>() }));
            Assert.AreEqual(0, rig.Sent.Count, "an empty list would read everything: refused before sending");
        }

        [TestMethod]
        public async Task UpdatePatchesTheOps()
        {
            var rig = new Rig().Answer(Results(new JObject { ["store"] = "player", ["key"] = "loadout", ["version"] = 3 }, new JObject { ["store"] = "readonly", ["key"] = "xp", ["version"] = 8, ["value"] = 450 }));
            var answer = await rig.Data.UpdateAsync(42, Player, new List<DataOp>
            {
                DataOp.Set("player", "loadout", new JObject { ["gun"] = "pistol" }, ifVersion: 2),
                DataOp.Inc("readonly", "xp", 50, max: 10000)
            });
            Request(rig.Sent.Single(), "PATCH", Data + "/players/" + Player + "/data");
            Assert.IsTrue(JToken.DeepEquals(new JObject
            {
                ["ops"] = new JArray(
                    new JObject { ["op"] = "set", ["store"] = "player", ["key"] = "loadout", ["value"] = new JObject { ["gun"] = "pistol" }, ["ifVersion"] = 2 },
                    new JObject { ["op"] = "inc", ["store"] = "readonly", ["key"] = "xp", ["by"] = 50, ["max"] = 10000 })
            }, Body(rig.Sent[0])), rig.Sent[0].Body);
            Assert.AreEqual(3, answer.results[0].version);
            Assert.AreEqual(450, (int)answer.results[1].value);
        }

        [TestMethod]
        public async Task ClearDeletesAndCompletesOn204()
        {
            var rig = new Rig().Answers(new SvHttpResponse(204, ""));
            bool done = false;
            await rig.Data.ClearAsync(42, Player, onSuccess: () => done = true);
            var r = rig.Sent.Single();
            Request(r, "DELETE", Data + "/players/" + Player + "/data");
            Assert.IsNull(r.Body);
            Assert.IsTrue(done);
        }

        [TestMethod]
        public async Task GetManyPostsThePlayers()
        {
            var rig = new Rig().Answer(new JObject { ["players"] = new JObject { [Player] = new JObject { ["player"] = new JObject { ["coins"] = Entry() } } }, ["notFound"] = new JArray("gone") });
            var answer = await rig.Data.GetManyAsync(42, new PlayersDataRequest { players = new List<string> { Player }, stores = new List<string> { "player" }, keys = new List<string> { "coins" } });
            Request(rig.Sent.Single(), "POST", Data + "/data/get");
            Assert.IsTrue(JToken.DeepEquals(new JObject { ["players"] = new JArray(Player), ["stores"] = new JArray("player"), ["keys"] = new JArray("coins") }, Body(rig.Sent[0])), rig.Sent[0].Body);
            Assert.AreEqual(3, answer.players[Player].player["coins"].version);
            CollectionAssert.AreEqual(new[] { "gone" }, answer.notFound);
        }

        [TestMethod]
        public async Task WriteManyPostsTheWrites()
        {
            var rig = new Rig().Answer(new JObject { ["results"] = new JArray(new JObject { ["player"] = Player, ["results"] = new JArray(new JObject { ["store"] = "internal", ["key"] = "flag", ["version"] = null }) }) });
            var answer = await rig.Data.WriteManyAsync(42, new PlayersWriteRequest { writes = new List<PlayerWrite> { new PlayerWrite { player = Player, ops = new List<DataOp> { DataOp.Delete("internal", "flag") } } } });
            Request(rig.Sent.Single(), "POST", Data + "/data/write");
            Assert.IsTrue(JToken.DeepEquals(new JObject { ["writes"] = new JArray(new JObject { ["player"] = Player, ["ops"] = new JArray(new JObject { ["op"] = "delete", ["store"] = "internal", ["key"] = "flag" }) }) }, Body(rig.Sent[0])), rig.Sent[0].Body);
            Assert.AreEqual(Player, answer.results[0].player);
            Assert.IsNull(answer.results[0].results[0].version);
        }

        [TestMethod]
        public async Task GetGameDataReadsTheQuery()
        {
            var rig = new Rig().Answer(new JObject { ["data"] = new JObject { ["public"] = new JObject { ["motd"] = Entry() } } });
            var answer = await rig.Data.GetGameDataAsync(42, new DataReadQuery { stores = new List<string> { "public" }, keysOnly = false });
            Request(rig.Sent.Single(), "GET", Data + "/game-data?stores=public&keysOnly=false");
            Assert.AreEqual(3, answer.data.@public["motd"].version);
        }

        [TestMethod]
        public async Task UpdateGameDataPatchesTheOps()
        {
            var rig = new Rig().Answer(Results(new JObject { ["store"] = "public", ["key"] = "motd", ["version"] = 4 }));
            var answer = await rig.Data.UpdateGameDataAsync(42, new List<GameDataOp> { GameDataOp.Set("public", "motd", "Season 3 is live") });
            Request(rig.Sent.Single(), "PATCH", Data + "/game-data");
            Assert.IsTrue(JToken.DeepEquals(new JObject { ["ops"] = new JArray(new JObject { ["op"] = "set", ["store"] = "public", ["key"] = "motd", ["value"] = "Season 3 is live" }) }, Body(rig.Sent[0])), rig.Sent[0].Body);
            Assert.AreEqual(4, answer.results[0].version);
        }

        [TestMethod]
        public async Task ImportPostsTheRowsAndReadsTheReport()
        {
            var rig = new Rig().Answer(Report());
            var request = new DataImportRequest
            {
                dryRun = true,
                overwrite = true,
                rows = new List<DataImportRow>
                {
                    new DataImportRow { type = "gameData", store = "public", data = new JObject { ["motd"] = "hi" } },
                    new DataImportRow { type = "player", line = 7, @ref = new StudioPlayerRef { provider = "steam", providerId = "1" }, data = new JObject { ["player"] = new JObject { ["coins"] = 5 } } }
                }
            };
            var report = await rig.Data.ImportAsync(42, request);
            Request(rig.Sent.Single(), "POST", Data + "/import");
            Assert.IsTrue(JToken.DeepEquals(new JObject
            {
                ["dryRun"] = true,
                ["overwrite"] = true,
                ["rows"] = new JArray(
                    new JObject { ["type"] = "gameData", ["store"] = "public", ["data"] = new JObject { ["motd"] = "hi" } },
                    new JObject { ["type"] = "player", ["line"] = 7, ["ref"] = new JObject { ["provider"] = "steam", ["providerId"] = "1" }, ["data"] = new JObject { ["player"] = new JObject { ["coins"] = 5 } } })
            }, Body(rig.Sent[0])), rig.Sent[0].Body);
            Assert.AreEqual(1, report.counts.updated);
            Assert.AreEqual("updated", report.results[0].status);
            Assert.AreEqual("ok", report.results[0].message);
        }

        [TestMethod]
        public async Task ListErasedPlayersSendsSinceAsAnIsoTime()
        {
            var page = new JObject { ["players"] = new JArray(new JObject { ["id"] = Player, ["erasedAt"] = "2026-11-02T00:00:00.000Z" }), ["next"] = "cur1", ["until"] = "2026-11-15T00:55:00.000Z", ["more"] = false };
            var rig = new Rig().Answer(page);
            var got = await rig.Data.ListErasedPlayersAsync(new ErasedPlayersQuery { sinceTime = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc) });
            Request(rig.Sent.Single(), "GET", "/studio-data/erased-players?since=2026-11-01T00%3A00%3A00.000Z");
            Assert.AreEqual(Player, got.players[0].id);
            Assert.AreEqual("cur1", got.next);
            Assert.IsFalse(got.more);

            var cursor = new Rig().Answer(page);
            await cursor.Data.ListErasedPlayersAsync(new ErasedPlayersQuery { cursor = "c9", since = "2026-11-01T00:00:00Z" });
            Request(cursor.Sent.Single(), "GET", "/studio-data/erased-players?cursor=c9");

            var none = new Rig().Answer(page);
            await none.Data.ListErasedPlayersAsync();
            Request(none.Sent.Single(), "GET", "/studio-data/erased-players");
            await Fails<ArgumentException>(none.Data.ListErasedPlayersAsync(new ErasedPlayersQuery { since = "x", sinceTime = DateTime.UtcNow }));
        }

        // ── retry rules ────────────────────────────────────────────────────────────────────────────────────────────────

        private static async Task<int> Attempts(Func<Rig, Task> call, SvHttpResponse first = null)
        {
            var rig = new Rig().Answers(first ?? Http.Error(503, "data_busy"), Http.Json(200, new JObject { ["results"] = new JArray() }));
            try { await call(rig); } catch (SvApiException) { }
            return rig.Sent.Count;
        }

        [TestMethod]
        public async Task UpdateRetriesOnlyWhenEveryOpHasIfVersion()
        {
            Func<List<DataOp>, Task<int>> run = ops => Attempts(r => r.Data.UpdateAsync(1, Player, ops));
            Assert.AreEqual(2, await run(new List<DataOp> { DataOp.Set("player", "a", 1, 0), DataOp.Delete("player", "b", 4) }));
            Assert.AreEqual(1, await run(new List<DataOp> { DataOp.Set("player", "a", 1, 0), DataOp.Inc("player", "n", 1) }));
            Assert.AreEqual(1, await run(new List<DataOp> { DataOp.Inc("player", "n", 1) }));
            Assert.AreEqual(1, await run(new List<DataOp>()), "no ops: nothing carries a version");
        }

        [TestMethod]
        public async Task WriteWithoutIfVersionIsNeverRetried()
        {
            Func<bool, Task<int>> many = withVersion => Attempts(r => r.Data.WriteManyAsync(1, new PlayersWriteRequest
            {
                writes = new List<PlayerWrite>
                {
                    new PlayerWrite { player = Player, ops = new List<DataOp> { DataOp.Set("player", "a", 1, 1) } },
                    new PlayerWrite { player = Player, ops = new List<DataOp> { DataOp.Set("player", "b", 1, withVersion ? 2 : (long?)null) } }
                }
            }));
            Assert.AreEqual(2, await many(true));
            Assert.AreEqual(1, await many(false));

            Func<long?, Task<int>> game = v => Attempts(r => r.Data.UpdateGameDataAsync(1, new List<GameDataOp> { GameDataOp.Set("public", "motd", "hi", v) }));
            Assert.AreEqual(2, await game(3));
            Assert.AreEqual(1, await game(null));
        }

        [TestMethod]
        public async Task ConditionalWriteAfterNoAnswerOrA5xxIsNotResentAndSaysOutcomeUnknown()
        {
            var ops = new List<DataOp> { DataOp.Set("player", "k", 1, 3) };
            var failed = new Rig().Answers(Http.Error(500, "internal_error"));
            var e = await Fails<SvApiException>(failed.Data.UpdateAsync(1, Player, ops));
            Assert.AreEqual(1, failed.Sent.Count);
            Assert.IsTrue(e.IsOutcomeUnknown);

            var lost = new Rig();
            lost.Transport.Handler = r => Http.NetworkFailure();
            Assert.IsTrue((await Fails<SvApiException>(lost.Data.UpdateAsync(1, Player, ops))).IsOutcomeUnknown);
            Assert.AreEqual(1, lost.Sent.Count);
        }

        [TestMethod]
        public async Task ClearIsSafeToRetry()
        {
            var rig = new Rig().Answers(Http.Error(503, "data_busy"), new SvHttpResponse(204, ""));
            await rig.Data.ClearAsync(1, Player);
            Assert.AreEqual(2, rig.Sent.Count);
        }

        [TestMethod]
        public async Task LookupsAreSafeToRetry()
        {
            var ok = new JObject { ["players"] = new JObject(), ["notFound"] = new JArray() };
            var rig = new Rig().Answers(Http.Error(503, "busy"), Http.Json(200, ok));
            await rig.Data.GetManyAsync(1, new PlayersDataRequest { players = new List<string> { Player } });
            Assert.AreEqual(2, rig.Sent.Count);
            var resolve = new Rig().Answers(Http.Error(503, "busy"), Http.Json(200, new JObject { ["players"] = new JArray() }));
            await resolve.Data.ResolveAsync(1, new object[] { Player });
            Assert.AreEqual(2, resolve.Sent.Count);
        }

        [TestMethod]
        public async Task ImportUsesTheImportTimeout()
        {
            var rows = new List<DataImportRow> { new DataImportRow { type = "gameData", store = "public", data = new JObject() } };
            var rig = new Rig().Answer(Report());
            await rig.Data.ImportAsync(1, new DataImportRequest { dryRun = true, rows = rows });
            Assert.AreEqual(TimeSpan.FromSeconds(120), rig.Sent.Single().Timeout, "imports get 120 s over the client's 30 s");

            var longer = new Rig(o => o.Timeout = TimeSpan.FromSeconds(150)).Answer(Report());
            await longer.Data.ImportAsync(1, new DataImportRequest { dryRun = true, rows = rows });
            Assert.AreEqual(TimeSpan.FromSeconds(150), longer.Sent.Single().Timeout);

            var retried = new Rig().Answers(Http.Error(503, "import_busy"), Http.Json(200, Report()));
            await retried.Data.ImportAsync(1, new DataImportRequest { dryRun = true, rows = rows });
            Assert.AreEqual(2, retried.Sent.Count);
        }

        // ── paths, pager, plumbing ─────────────────────────────────────────────────────────────────────────────────────

        [TestMethod]
        public async Task PlayerIdIsEscaped()
        {
            var rig = new Rig().Answers(new SvHttpResponse(204, ""));
            await rig.Data.ClearAsync(42, "../../admin?x=1#y");
            Assert.AreEqual(FakeTransport.Base + Data + "/players/..%2F..%2Fadmin%3Fx%3D1%23y/data", rig.Sent.Single().Url);

            var get = new Rig().Answer(new JObject { ["data"] = new JObject() });
            await get.Data.GetAsync(42, "a/b");
            Assert.AreEqual(FakeTransport.Base + Data + "/players/a%2Fb/data", get.Sent.Single().Url);

            var bad = new Rig().Answers(new SvHttpResponse(204, ""));
            string reported = null;
            await Fails<ArgumentException>(bad.Data.ClearAsync(42, "", onError: m => reported = m));
            Assert.IsNotNull(reported);
            await Fails<ArgumentException>(bad.Data.ClearAsync(42, null));
            await Fails<ArgumentException>(bad.Data.ClearAsync(42, "."));
            await Fails<ArgumentException>(bad.Data.UpdateAsync(42, "..", new List<DataOp> { DataOp.Delete("player", "k") }));
            await Fails<ArgumentException>(bad.Data.GetAsync(42, ""));
            Assert.AreEqual(0, bad.Sent.Count, "refused before sending");
        }

        [TestMethod]
        public async Task ErasedPlayerPagesFollowsCursor()
        {
            var rig = new Rig().Answers(
                Http.Json(200, new JObject { ["players"] = new JArray(new JObject { ["id"] = "p1", ["erasedAt"] = "x" }), ["next"] = "n1", ["until"] = "u", ["more"] = true }),
                Http.Json(200, new JObject { ["players"] = new JArray(new JObject { ["id"] = "p2", ["erasedAt"] = "x" }), ["next"] = "n2", ["until"] = "u", ["more"] = false }));
            var pager = rig.Data.ErasedPlayerPagesAsync(new ErasedPlayersQuery { since = "2026-11-01T00:00:00Z" });
            Assert.AreEqual(0, rig.Sent.Count, "nothing is sent until NextAsync");
            var nexts = new List<string>();
            ErasedPlayersPage page;
            while ((page = await pager.NextAsync()) != null) nexts.Add(page.next);
            CollectionAssert.AreEqual(new[] { "n1", "n2" }, nexts);
            Assert.IsTrue(pager.Done);
            Assert.IsNull(await pager.NextAsync());
            Assert.AreEqual(2, rig.Sent.Count, "no request after the last page");
            Assert.AreEqual(FakeTransport.Base + "/studio-data/erased-players?since=2026-11-01T00%3A00%3A00Z", rig.Sent[0].Url);
            Assert.AreEqual(FakeTransport.Base + "/studio-data/erased-players?cursor=n1", rig.Sent[1].Url);
        }

        [TestMethod]
        public async Task ErasedPlayerPagesCanRetryAfterAFailure()
        {
            var rig = new Rig().Answers(Http.Error(403, "forbidden"), Http.Json(200, new JObject { ["players"] = new JArray(), ["next"] = "n", ["until"] = "u", ["more"] = false }));
            var pager = rig.Data.ErasedPlayerPagesAsync();
            await Fails<SvApiException>(pager.NextAsync());
            Assert.IsFalse(pager.Done);
            Assert.AreEqual("n", (await pager.NextAsync()).next);
        }

        [TestMethod]
        public async Task ErrorsReadApiErrorAndReachOnError()
        {
            var rig = new Rig().Answers(Http.Error(409, "version_conflict", "Changed since you read it."));
            string reported = null;
            var e = await Fails<SvApiException>(rig.Data.UpdateAsync(1, Player, new List<DataOp> { DataOp.Set("player", "k", 1, 2) }, onError: m => reported = m));
            Assert.AreEqual("version_conflict", e.ErrorCode);
            StringAssert.StartsWith(e.Message, "API Error: ");
            Assert.AreEqual(e.Message, reported);
            await Fails<ArgumentNullException>(rig.Data.UpdateAsync(1, Player, null));
            await Fails<ArgumentNullException>(rig.Data.ImportAsync(1, null));
        }

        [TestMethod]
        public void StudioDataIsOneObjectPerClient()
        {
            var rig = new Rig();
            Assert.AreSame(rig.Client.StudioData, rig.Client.StudioData);
            Assert.AreNotSame(rig.Client.StudioData, new Rig().Client.StudioData);
        }

        // ── review fixes: dates stay text, game settings cannot change the wire, edges, pager guard ──────────────────────

        private const string Stamp = "2026-11-02T00:00:00.000+02:00";

        private static JObject StampEntry() => new JObject { ["value"] = new JObject { ["at"] = Stamp, ["list"] = new JArray(Stamp) }, ["version"] = 1, ["sizeBytes"] = 1, ["updatedAt"] = Stamp, ["updatedBy"] = "studio" };

        private static void AssertStamp(StudioDataEntry e)
        {
            Assert.AreEqual(JTokenType.String, e.value["at"].Type);
            Assert.AreEqual(Stamp, (string)e.value["at"]);
            Assert.AreEqual(JTokenType.String, e.value["list"][0].Type);
            Assert.AreEqual(Stamp, (string)e.value["list"][0]);
            Assert.AreEqual(Stamp, e.updatedAt);
        }

        [TestMethod]
        public async Task DateLikeTextInValuesComesBackAsTheSameText()
        {
            var get = new Rig().Answer(new JObject { ["data"] = new JObject { ["player"] = new JObject { ["k"] = StampEntry() } } });
            var got = await get.Data.GetAsync(1, Player);
            AssertStamp(got.data.player["k"]);

            var many = new Rig().Answer(new JObject { ["players"] = new JObject { [Player] = new JObject { ["player"] = new JObject { ["k"] = StampEntry() } } }, ["notFound"] = new JArray() });
            AssertStamp((await many.Data.GetManyAsync(1, new PlayersDataRequest { players = new List<string> { Player } })).players[Player].player["k"]);

            var game = new Rig().Answer(new JObject { ["data"] = new JObject { ["public"] = new JObject { ["k"] = StampEntry() } } });
            AssertStamp((await game.Data.GetGameDataAsync(1)).data.@public["k"]);

            // And written back, byte for byte.
            var write = new Rig().Answer(Results());
            await write.Data.UpdateAsync(1, Player, new List<DataOp> { DataOp.Set("player", "k", got.data.player["k"].value) });
            StringAssert.Contains(write.Sent.Single().Body, "\"at\":\"" + Stamp + "\"");
            StringAssert.Contains(write.Sent[0].Body, "\"list\":[\"" + Stamp + "\"]");
        }

        [TestMethod]
        public async Task SignInKeepsTheExactTextOfItsDates()
        {
            var answer = new JObject
            {
                ["token"] = "t", ["expiresAt"] = Stamp,
                ["player"] = new JObject { ["id"] = Player, ["createdAt"] = Stamp, ["newPlayer"] = false },
                ["identities"] = new JArray(new JObject { ["provider"] = "studio", ["linkedAt"] = Stamp })
            };
            var rig = new Rig().Answer(answer);
            var s = await rig.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameId = 1, externalId = "e" });
            Assert.AreEqual(Stamp, s.expiresAt);
            Assert.AreEqual(Stamp, s.player.createdAt);
            Assert.AreEqual(Stamp, s.identities[0].linkedAt);
        }

        [TestMethod]
        [DoNotParallelize]
        public async Task GamesDefaultJsonSettingsDoNotChangeStudioCalls()
        {
            var saved = Newtonsoft.Json.JsonConvert.DefaultSettings;
            Newtonsoft.Json.JsonConvert.DefaultSettings = () => new Newtonsoft.Json.JsonSerializerSettings
            {
                ContractResolver = new Newtonsoft.Json.Serialization.DefaultContractResolver { NamingStrategy = new Newtonsoft.Json.Serialization.SnakeCaseNamingStrategy() },
                DateParseHandling = Newtonsoft.Json.DateParseHandling.DateTime
            };
            try
            {
                var rig = new Rig().Answer(Results(new JObject { ["store"] = "player", ["key"] = "k", ["version"] = 2 }));
                var got = await rig.Data.UpdateAsync(1, Player, new List<DataOp> { DataOp.Set("player", "k", Stamp, ifVersion: 1) });
                Assert.IsTrue(JToken.DeepEquals(new JObject { ["ops"] = new JArray(new JObject { ["op"] = "set", ["store"] = "player", ["key"] = "k", ["value"] = Stamp, ["ifVersion"] = 1 }) }, Body(rig.Sent.Single())), rig.Sent[0].Body);
                Assert.AreEqual(2, got.results[0].version);

                var read = new Rig().Answer(new JObject { ["data"] = new JObject { ["player"] = new JObject { ["k"] = StampEntry() } } });
                AssertStamp((await read.Data.GetAsync(1, Player)).data.player["k"]);

                var imp = new Rig().Answer(Report());
                await imp.Data.ImportAsync(1, new DataImportRequest { dryRun = true, rows = new List<DataImportRow> { new DataImportRow { type = "player", playerId = Player, data = new JObject() } } });
                StringAssert.Contains(imp.Sent.Single().Body, "\"dryRun\":true");
                StringAssert.Contains(imp.Sent[0].Body, "\"playerId\"");

                var si = new Rig().Answer(new JObject { ["token"] = "t", ["expiresAt"] = Stamp, ["player"] = new JObject { ["id"] = Player, ["createdAt"] = Stamp }, ["identities"] = new JArray() });
                var signed = await si.Client.StudioPlayers.SignInAsync(new StudioSignInRequest { gameId = 1, externalId = "e" });
                StringAssert.Contains(si.Sent.Single().Body, "\"externalId\"");
                Assert.AreEqual(Stamp, signed.player.createdAt);
            }
            finally
            {
                Newtonsoft.Json.JsonConvert.DefaultSettings = saved;
            }
        }

        [TestMethod]
        public async Task EmptyListsAtTheEdges()
        {
            var empty = new Rig().Answers(Http.Error(503, "busy"), Http.Json(200, new JObject { ["results"] = new JArray() }));
            await Fails<SvApiException>(empty.Data.WriteManyAsync(1, new PlayersWriteRequest { writes = new List<PlayerWrite>() }));
            Assert.AreEqual(1, empty.Sent.Count, "empty writes carry no ifVersion: not retried");

            var noOps = new Rig().Answers(Http.Error(503, "busy"), Http.Json(200, new JObject { ["results"] = new JArray() }));
            await Fails<SvApiException>(noOps.Data.WriteManyAsync(1, new PlayersWriteRequest { writes = new List<PlayerWrite> { new PlayerWrite { player = Player, ops = new List<DataOp>() } } }));
            Assert.AreEqual(1, noOps.Sent.Count);

            var game = new Rig().Answers(Http.Error(503, "busy"), Http.Json(200, new JObject { ["results"] = new JArray() }));
            await Fails<SvApiException>(game.Data.UpdateGameDataAsync(1, new List<GameDataOp>()));
            Assert.AreEqual(1, game.Sent.Count);

            var keys = new Rig().Answer(new JObject());
            await Fails<ArgumentException>(keys.Data.GetManyAsync(1, new PlayersDataRequest { players = new List<string> { Player }, keys = new List<string>() }));
            Assert.AreEqual(0, keys.Sent.Count);
        }

        [TestMethod]
        public async Task PagerGivesAMorePageWithoutANewCursorThenFails()
        {
            Func<string, JObject> page = next => new JObject { ["players"] = new JArray(), ["next"] = next, ["until"] = "u", ["more"] = true };
            var noNext = new Rig().Answer(new JObject { ["players"] = new JArray(), ["until"] = "u", ["more"] = true });
            var first = noNext.Data.ErasedPlayerPagesAsync();
            Assert.IsNotNull(await first.NextAsync(), "the page is still given");
            var e = await Fails<SvApiException>(first.NextAsync());
            Assert.AreEqual(SvApiException.InvalidResponseCode, e.ErrorCode);
            Assert.AreEqual("studioData.listErasedPlayers", e.OperationId);
            Assert.AreEqual("GET", e.Method);
            Assert.AreEqual("/studio-data/erased-players", e.Path);
            Assert.AreEqual(1, noNext.Sent.Count);

            var same = new Rig().Answers(Http.Json(200, page("c1")), Http.Json(200, page("c1")));
            var pager = same.Data.ErasedPlayerPagesAsync();
            await pager.NextAsync();
            Assert.IsNotNull(await pager.NextAsync());
            Assert.IsFalse(pager.Done);
            Assert.AreEqual(SvApiException.InvalidResponseCode, (await Fails<SvApiException>(pager.NextAsync())).ErrorCode);
            Assert.IsTrue(pager.Done);
            Assert.AreEqual(2, same.Sent.Count);
            var again = await Fails<SvApiException>(pager.NextAsync());
            Assert.AreEqual(SvApiException.InvalidResponseCode, again.ErrorCode, "sticky: never a normal end");
            Assert.AreEqual(2, same.Sent.Count, "stopped: no endless loop");

            var third = await Fails<SvApiException>(first.NextAsync());
            Assert.AreEqual(SvApiException.InvalidResponseCode, third.ErrorCode);
            Assert.AreEqual(1, noNext.Sent.Count);
        }

        [TestMethod]
        public async Task PagerCopiesTheCallersQuery()
        {
            var rig = new Rig().Answer(new JObject { ["players"] = new JArray(), ["next"] = "n", ["until"] = "u", ["more"] = false });
            var query = new ErasedPlayersQuery { cursor = "mine" };
            var pager = rig.Data.ErasedPlayerPagesAsync(query);
            query.cursor = "changed";
            await pager.NextAsync();
            StringAssert.EndsWith(rig.Sent.Single().Url, "?cursor=mine");
        }
    }
}
