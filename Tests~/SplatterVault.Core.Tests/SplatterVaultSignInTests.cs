using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using SplatterVault.Players;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// Sign in with SplatterVault (device flow): POST /player-auth/splattervault/activation, then polls of
    /// /activation/poll at the API's interval until the player approves, declines, the code runs out or the game cancels.
    /// The approved answer is taken like an email sign-in (refresh token stored with its player, renewed and restored).
    /// </summary>
    [TestClass]
    public class SplatterVaultSignInTests
    {
        private const string SvPlayer = "5e5e5e5e-0000-4000-8000-000000000005";
        private const string EmailPlayer = "0f1e2d3c-4b5a-6978-8a9b-0c1d2e3f4a5b";
        private const string SteamPlayer = "bbbbbbbb-0000-4000-8000-000000000002";
        private const string DeviceCode = "svdc1_AAAAbbbbCCCCddddEEEEffffGGGGhhhhIIIIjjj";
        private const string StartPath = "/player-auth/splattervault/activation";
        private const string PollPath = "/player-auth/splattervault/activation/poll";

        private static JObject Start(double interval = 5, double expiresIn = 600) => new JObject
        {
            ["deviceCode"] = DeviceCode,
            ["userCode"] = "BCDF-GHJK",
            ["verificationUri"] = "https://splattervault.com/activate",
            ["verificationUriComplete"] = "https://splattervault.com/activate?code=BCDF-GHJK",
            ["expiresIn"] = expiresIn,
            ["interval"] = interval
        };

        /// <summary>A player token the way the API signs a SplatterVault sign-in (amr splattervault).</summary>
        private static string SvToken(Kit kit, string tag = "")
        {
            var iat = kit.Now.ToUnixTimeSeconds();
            return Http.Jwt(iat, iat + 3600, SvPlayer, "splattervault", tag);
        }

        private static SvHttpResponse Approved(string token, string refresh = "svpr1_S") =>
            Http.Json(200, Http.SignIn(token, refresh: refresh, playerId: SvPlayer, provider: "splattervault"));

        private static SvHttpResponse Pending() => Http.Error(400, "authorization_pending", "Not approved yet.");

        /// <summary>Answers the start, then each poll from <paramref name="polls"/> in order (other paths: 404).</summary>
        private static void Script(Kit kit, params Func<SvHttpRequest, Task<SvHttpResponse>>[] polls)
        {
            var next = 0;
            kit.Transport.Handler = r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == StartPath) return Http.Done(Http.Json(200, Start()));
                if (path == PollPath) return polls[Math.Min(next++, polls.Length - 1)](r);
                if (path == "/player-auth/sign-out") return Http.Done(Http.Json(204, null));
                return Http.Done(Http.Error(404, "not_found"));
            };
        }

        private static Func<SvHttpRequest, Task<SvHttpResponse>> Answer(SvHttpResponse response) => r => Http.Done(response);

        private static List<string> SignedOutTokens(Kit kit) =>
            kit.Transport.To("POST", "/player-auth/sign-out").Select(r => (string)Kit.Body(r)["refreshToken"]).ToList();

        private static List<double> WaitSeconds(Kit kit)
        {
            lock (kit.Waits) return kit.Waits.Select(w => w.TotalSeconds).ToList();
        }

        [TestMethod]
        public async Task Approved_ShowsTheCodeOnce_PollsAtTheInterval_AndSignsInLikeEmail()
        {
            var kit = new Kit();
            Script(kit, Answer(Pending()), Answer(Pending()), Answer(Approved(SvToken(kit))));
            var codes = new List<SvActivationCode>();
            var signedIn = new List<SvSignInResult>();
            kit.Sv.Auth.SignedIn += signedIn.Add;

            var result = await kit.Sv.Auth.SignInWithSplatterVaultAsync(codes.Add);

            Assert.AreEqual(1, codes.Count, "the code is shown once");
            Assert.AreEqual("BCDF-GHJK", codes[0].UserCode);
            Assert.AreEqual("https://splattervault.com/activate", codes[0].VerificationUri);
            Assert.AreEqual("https://splattervault.com/activate?code=BCDF-GHJK", codes[0].VerificationUriComplete);
            Assert.AreEqual(600, codes[0].ExpiresIn);

            Assert.AreEqual(SvProviders.SplatterVault, result.Method);
            Assert.IsTrue(result.Renewable);
            Assert.IsTrue(result.SavedToDevice);
            Assert.AreEqual(SvPlayer, result.Player.Id);
            Assert.AreEqual(SvProviders.SplatterVault, kit.Sv.Auth.Method);
            Assert.AreEqual(SvPlayer, kit.Sv.Auth.PlayerId);
            Assert.AreEqual(1, signedIn.Count);

            // Stored like an email sign-in: the refresh token with its player, and the last way in.
            Assert.AreEqual("svpr1_S", kit.Recording.RefreshToken());
            Assert.AreEqual(SvPlayer, kit.Recording.RefreshOwner());
            Assert.AreEqual("{\"method\":\"splattervault\",\"player\":\"" + SvPlayer + "\"}", kit.Recording.Get("last_sign_in"));
            Assert.AreEqual(SvProviders.SplatterVault, await kit.Sv.Auth.GetLastSignInMethodAsync());

            // One start (game only), three polls (game + device code), each after the API's interval.
            var start = kit.Transport.Exactly("POST", StartPath).Single();
            Assert.AreEqual("{\"gameId\":123}", start.Body);
            var polls = kit.Transport.Exactly("POST", PollPath);
            Assert.AreEqual(3, polls.Count);
            foreach (var p in polls)
            {
                Assert.AreEqual(123, (int)Kit.Body(p)["gameId"]);
                Assert.AreEqual(DeviceCode, (string)Kit.Body(p)["deviceCode"]);
                Assert.IsFalse(p.Headers.ContainsKey("Authorization"), "no credential on the sign-in routes");
            }
            CollectionAssert.AreEqual(new[] { 5d, 5d, 5d }, WaitSeconds(kit));

            // The device code is a secret: never stored, never logged.
            Assert.IsFalse(kit.Recording.Values.Values.Any(v => v.Contains(DeviceCode)), "the device code was stored");
            Assert.IsFalse(kit.Logs.Any(l => l.Contains(DeviceCode)), "the device code was logged");
            Assert.IsFalse(kit.Transport.Events.Any(e => e.Contains(DeviceCode)));
        }

        [TestMethod]
        public async Task SlowDown_AddsFiveSeconds_AndTakesTheLongerIntervalTheApiNames()
        {
            var kit = new Kit();
            Script(kit,
                Answer(Pending()),
                Answer(Http.Error(400, "slow_down")),                                                   // 5 -> 10
                Answer(Pending()),
                Answer(Http.Json(400, new JObject { ["error"] = "slow_down", ["message"] = "m", ["details"] = new JObject { ["interval"] = 20 } })), // 15, asked 20
                Answer(Http.Json(400, new JObject { ["error"] = "slow_down", ["message"] = "m", ["interval"] = 30 })), // 25, asked 30
                Answer(Http.Json(400, new JObject { ["error"] = "slow_down", ["message"] = "m", ["interval"] = 90 })), // over a minute: honoured
                r => Http.NetworkFailure(),                                                             // backs off, never under 90
                Answer(Approved(SvToken(kit))));

            var result = await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });

            Assert.AreEqual(SvProviders.SplatterVault, result.Method);
            CollectionAssert.AreEqual(new[] { 5d, 5d, 10d, 10d, 20d, 30d, 90d, 90d }, WaitSeconds(kit));
        }

        [TestMethod]
        public async Task Denied_ThrowsAccessDenied_AndChangesNothing()
        {
            var kit = new Kit();
            await kit.SignInByEmailAsync("t1", "svpr1_A");
            Script(kit, Answer(Pending()), Answer(Http.Error(400, "access_denied", "The player declined.")));

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }));

            Assert.AreEqual(SvApiException.AccessDeniedCode, e.ErrorCode);
            Assert.AreEqual(400, e.Status);
            Assert.AreEqual(2, kit.Transport.Exactly("POST", PollPath).Count, "no poll after the refusal");
            Assert.AreEqual(EmailPlayer, kit.Sv.Auth.PlayerId, "the player signed in before stays");
            Assert.AreEqual("t1", kit.Sv.Auth.PlayerToken);
            Assert.AreEqual(SvProviders.Email, kit.Sv.Auth.Method);
            Assert.AreEqual("svpr1_A", kit.Recording.RefreshToken());
            Assert.AreEqual(SvProviders.Email, await kit.Sv.Auth.GetLastSignInMethodAsync());
        }

        [TestMethod]
        public async Task ExpiredByTheApi_ThrowsExpiredToken()
        {
            var kit = new Kit();
            Script(kit, Answer(Pending()), Answer(Http.Error(400, "expired_token", "The code expired.")));

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }));

            Assert.AreEqual(SvApiException.ExpiredTokenCode, e.ErrorCode);
            Assert.AreEqual(400, e.Status);
            Assert.IsFalse(kit.Sv.Auth.IsSignedIn);
            Assert.IsNull(kit.Recording.RefreshToken());
        }

        [TestMethod]
        public async Task CodeRunsOutOnThisDevice_StopsWithoutAnotherPoll()
        {
            var kit = new Kit();
            kit.Transport.Handler = r => Http.Done(FakeTransport.PathOf(r) == StartPath ? Http.Json(200, Start(5, 12)) : Pending());
            var codes = new List<SvActivationCode>();

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(codes.Add));

            Assert.AreEqual(SvApiException.ExpiredTokenCode, e.ErrorCode);
            Assert.AreEqual(0, e.Status, "stopped by the SDK at the code's expiry: nothing sent");
            Assert.AreEqual(12, codes.Single().ExpiresIn);
            Assert.AreEqual(2, kit.Transport.Exactly("POST", PollPath).Count);
            CollectionAssert.AreEqual(new[] { 5d, 5d, 2d }, WaitSeconds(kit), "the last wait ends at the expiry");
        }

        [TestMethod]
        public async Task Cancel_StopsPolling_WithOperationCanceled()
        {
            var kit = new Kit();
            using (var cts = new CancellationTokenSource())
            {
                var polls = 0;
                Script(kit, r =>
                {
                    if (++polls == 2) cts.Cancel(); // the player pressed Cancel while the second poll was out
                    return Http.Done(Pending());
                });

                await AssertCanceledAsync(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }, cts.Token));

                Assert.AreEqual(2, kit.Transport.Exactly("POST", PollPath).Count, "no poll after the cancel");
                Assert.IsFalse(kit.Sv.Auth.IsSignedIn);
                Assert.IsNull(kit.Recording.Get("last_sign_in"));
            }
        }

        [TestMethod]
        public async Task Cancel_DuringTheWait_EndsTheWait()
        {
            // A real wait: the delay itself is cancelled (as Task.Delay is in a game).
            var kit = new Kit(o => o.Delay = (wait, ct) => Task.Delay(Timeout.Infinite, ct));
            Script(kit, Answer(Pending()));
            using (var cts = new CancellationTokenSource())
            {
                var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var flow = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => shown.TrySetResult(true), cts.Token);
                await shown.Task;
                cts.Cancel();
                await AssertCanceledAsync(() => flow);
                Assert.AreEqual(0, kit.Transport.Exactly("POST", PollPath).Count);
            }
        }

        [TestMethod]
        public async Task AlreadyCancelled_SendsNothing()
        {
            var kit = new Kit();
            Script(kit, Answer(Pending()));
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                await AssertCanceledAsync(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }, cts.Token));
                Assert.AreEqual(0, kit.Transport.Requests.Count);
            }
        }

        private static async Task AssertCanceledAsync(Func<Task> action)
        {
            try
            {
                await action();
            }
            catch (OperationCanceledException)
            {
                return;
            }
            Assert.Fail("expected OperationCanceledException");
        }

        [TestMethod]
        public async Task Refresh_KeepsTheSplatterVaultMethod_AndRotatesTheStoredToken()
        {
            var kit = new Kit();
            Script(kit, Answer(Approved(SvToken(kit, "first"))));
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });

            // The API signs the refreshed token with the family's method.
            kit.Transport.Handler = r => Http.Done(FakeTransport.PathOf(r) == "/player-auth/refresh"
                ? Approved(SvToken(kit, "refreshed"), "svpr1_S2")
                : Http.Error(404, "not_found"));
            var refreshed = await kit.Sv.Auth.RefreshAsync();
            Assert.AreEqual(SvProviders.SplatterVault, refreshed.Method);
            Assert.AreEqual("svpr1_S", (string)Kit.Body(kit.Transport.Exactly("POST", "/player-auth/refresh").Single())["refreshToken"]);
            Assert.AreEqual("svpr1_S2", kit.Recording.RefreshToken());
            Assert.AreEqual(SvPlayer, kit.Recording.RefreshOwner());

            // A token that does not say (not a JWT): the session's own method is kept, never "email".
            kit.Transport.Handler = r => Http.Done(Approved("opaque-token", "svpr1_S3"));
            var again = await kit.Sv.Auth.RefreshAsync();
            Assert.AreEqual(SvProviders.SplatterVault, again.Method);
            Assert.AreEqual(SvProviders.SplatterVault, kit.Sv.Auth.Method);
            Assert.AreEqual("svpr1_S3", kit.Recording.RefreshToken());
            Assert.AreEqual(SvProviders.SplatterVault, await kit.Sv.Auth.GetLastSignInMethodAsync());
        }

        [TestMethod]
        public async Task ExpiringToken_IsRenewedByItself_BeforeARequest()
        {
            var kit = new Kit();
            Script(kit, Answer(Approved(SvToken(kit))));
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            kit.Advance(TimeSpan.FromMinutes(59));
            kit.Transport.Handler = r => Http.Done(FakeTransport.PathOf(r) == "/player-auth/refresh"
                ? Approved("t2", "svpr1_S2")
                : Http.Json(200, Http.Holdings()));

            await kit.Sv.Store.GetMineAsync();

            Assert.AreEqual("Bearer t2", kit.Transport.To("GET", "/store/me").Single().Headers["Authorization"]);
            Assert.AreEqual(SvProviders.SplatterVault, kit.Sv.Auth.Method);
        }

        [TestMethod]
        public async Task Restore_AfterARestart_SignsTheSplatterVaultPlayerBackIn()
        {
            var first = new Kit();
            Script(first, Answer(Approved(SvToken(first))));
            await first.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });

            var relaunch = new Kit(store: first.Store); // a new launch: same storage, nothing in memory
            Assert.AreEqual(SvProviders.SplatterVault, await relaunch.Sv.Auth.GetLastSignInMethodAsync());
            relaunch.Transport.Handler = r => Http.Done(FakeTransport.PathOf(r) == "/player-auth/refresh"
                ? Approved("opaque-restored", "svpr1_R")
                : Http.Error(404, "not_found"));

            Assert.IsTrue(await relaunch.Sv.Auth.RestoreAsync());

            Assert.AreEqual("/player-auth/refresh", FakeTransport.PathOf(relaunch.Transport.Requests.Single()));
            Assert.AreEqual("svpr1_S", (string)Kit.Body(relaunch.Transport.Requests.Single())["refreshToken"]);
            Assert.AreEqual(SvPlayer, relaunch.Sv.Auth.PlayerId);
            Assert.AreEqual(SvProviders.SplatterVault, relaunch.Sv.Auth.Method, "restored as a SplatterVault sign-in, not email");
            Assert.AreEqual("svpr1_R", first.Recording.RefreshToken());
            Assert.AreEqual(SvProviders.SplatterVault, await relaunch.Sv.Auth.GetLastSignInMethodAsync());
        }

        [TestMethod]
        public async Task Restore_UsesOnlyTheLastSplatterVaultPlayersToken()
        {
            var store = new SvMemorySecureStore();
            var prefix = new Kit(store: store).Sv.StoragePrefix;
            await store.SetAsync(prefix + "last_sign_in", "{\"method\":\"splattervault\",\"player\":\"" + SvPlayer + "\"}");
            await store.SetAsync(prefix + "refresh_token", "{\"v\":1,\"token\":\"svpr1_X\",\"player\":\"" + SteamPlayer + "\"}");
            var kit = new Kit(store: store);
            Assert.IsFalse(await kit.Sv.Auth.RestoreAsync());
            Assert.AreEqual(0, kit.Transport.Requests.Count);
            Assert.IsNull(await store.GetAsync(prefix + "refresh_token"), "another player's token is deleted, never used");
        }

        [TestMethod]
        public async Task RefreshInvalid_EndsTheSplatterVaultSignIn_AndTellsTheGame()
        {
            var kit = new Kit();
            Script(kit, Answer(Approved(SvToken(kit))));
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            var required = new List<SvSignInRequired>();
            kit.Sv.Auth.SignInRequired += required.Add;
            // The player disconnected the game on the website: the API refuses the family.
            kit.Transport.Handler = r => Http.Done(FakeTransport.PathOf(r) == "/player-auth/refresh"
                ? Http.Error(401, "refresh_invalid")
                : Http.Error(401, "token_expired", "Token expired"));

            await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Store.GetMineAsync());

            Assert.IsNull(kit.Recording.RefreshToken());
            Assert.AreEqual(SvSignInRequiredReason.RefreshInvalid, required.Single().Reason);
            Assert.AreEqual(SvProviders.SplatterVault, required.Single().Method);
        }

        [TestMethod]
        public async Task EmailSignIn_IsUnchanged_ByRefreshAndRestore()
        {
            var kit = new Kit();
            await kit.SignInByEmailAsync("t1", "svpr1_A");
            kit.Transport.Handler = r => Http.Done(Http.Json(200, Http.SignIn("t2", refresh: "svpr1_B")));
            Assert.AreEqual(SvProviders.Email, (await kit.Sv.Auth.RefreshAsync()).Method);

            // The refreshed token says email: email it stays.
            var iat = kit.Now.ToUnixTimeSeconds();
            kit.Transport.Handler = r => Http.Done(Http.Json(200, Http.SignIn(Http.Jwt(iat, iat + 3600, EmailPlayer, "email"), refresh: "svpr1_C")));
            Assert.AreEqual(SvProviders.Email, (await kit.Sv.Auth.RefreshAsync()).Method);
            Assert.AreEqual("{\"method\":\"email\",\"player\":\"" + EmailPlayer + "\"}", kit.Recording.Get("last_sign_in"));

            var relaunch = new Kit(store: kit.Store);
            relaunch.Transport.Handler = r => Http.Done(Http.Json(200, Http.SignIn("t3", refresh: "svpr1_D")));
            Assert.IsTrue(await relaunch.Sv.Auth.RestoreAsync());
            Assert.AreEqual(SvProviders.Email, relaunch.Sv.Auth.Method);
            Assert.AreEqual(EmailPlayer, relaunch.Sv.Auth.PlayerId);
        }

        [TestMethod]
        public async Task TheCurrentPlayersRenewal_DuringTheFlow_IsKept()
        {
            // The epoch moves when the approved answer is ACCEPTED, not when the flow starts: a renewal of the player
            // signed in now that is answered while the player approves is kept (not signed out on the server).
            var kit = new Kit();
            await kit.SignInByEmailAsync("t1", "svpr1_A");
            var refreshGate = new TaskCompletionSource<SvHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var pollGate = new TaskCompletionSource<SvHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            kit.Transport.Handler = r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == "/player-auth/refresh") return refreshGate.Task;
                if (path == StartPath) return Http.Done(Http.Json(200, Start()));
                if (path == PollPath) return pollGate.Task;
                return Http.Done(Http.Json(204, null));
            };

            var renewal = kit.Sv.Auth.RefreshAsync();                                    // in flight...
            var flow = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });               // ...when the flow starts
            refreshGate.SetResult(Http.Json(200, Http.SignIn("t2", refresh: "svpr1_B"))); // and answered during it
            var renewed = await renewal;

            Assert.AreEqual(SvProviders.Email, renewed.Method);
            Assert.AreEqual("t2", kit.Sv.Auth.PlayerToken, "the renewal answered during the flow was thrown away");
            Assert.AreEqual("svpr1_B", kit.Recording.RefreshToken());
            CollectionAssert.DoesNotContain(SignedOutTokens(kit), "svpr1_B");

            pollGate.SetResult(Approved(SvToken(kit)));
            var result = await flow;
            Assert.AreEqual(SvProviders.SplatterVault, result.Method);
            Assert.AreEqual(SvPlayer, kit.Sv.Auth.PlayerId);
            Assert.AreEqual("svpr1_S", kit.Recording.RefreshToken());
        }

        [TestMethod]
        public async Task AGameSignInDuringTheFlow_Supersedes_AndNothingMorePolls()
        {
            var kit = new Kit();
            var polls = 0;
            kit.Transport.Handler = async r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == StartPath) return Http.Json(200, Start());
                if (path == "/player-auth/steam") return Http.Json(200, Http.SignIn("tS", provider: "steam", playerId: SteamPlayer));
                if (path == PollPath && ++polls == 1) await kit.Sv.Auth.SignInWithSteamAsync("AB"); // the player chose Steam
                return Pending();
            };

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }));

            Assert.AreEqual(SvApiException.SupersededCode, e.ErrorCode);
            Assert.AreEqual(1, polls);
            Assert.AreEqual(SteamPlayer, kit.Sv.Auth.PlayerId);
        }

        [TestMethod]
        public async Task AGameSignInWhileTheApprovalIsAnswered_Stands_AndTheApprovalIsEndedOnTheServer()
        {
            var kit = new Kit();
            kit.Transport.Handler = async r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == StartPath) return Http.Json(200, Start());
                if (path == "/player-auth/steam") return Http.Json(200, Http.SignIn("tS", provider: "steam", playerId: SteamPlayer));
                if (path == "/player-auth/sign-out") return Http.Json(204, null);
                await kit.Sv.Auth.SignInWithSteamAsync("AB");
                return Approved(SvToken(kit));
            };

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }));

            Assert.AreEqual(SvApiException.SupersededCode, e.ErrorCode);
            Assert.AreEqual(SteamPlayer, kit.Sv.Auth.PlayerId);
            Assert.AreEqual(SvProviders.Steam, await kit.Sv.Auth.GetLastSignInMethodAsync());
            Assert.IsNull(kit.Recording.RefreshToken());
            CollectionAssert.Contains(SignedOutTokens(kit), "svpr1_S", "the unused sign-in is ended on the server");
        }

        [TestMethod]
        public async Task SignOutDuringTheFlow_Supersedes()
        {
            var kit = new Kit();
            await kit.SignInByEmailAsync("t1", "svpr1_A");
            kit.Transport.Handler = async r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == StartPath) return Http.Json(200, Start());
                if (path == "/player-auth/sign-out") return Http.Json(204, null);
                await kit.Sv.Auth.SignOutAsync();
                return Pending();
            };

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }));
            Assert.AreEqual(SvApiException.SupersededCode, e.ErrorCode);
            Assert.IsFalse(kit.Sv.Auth.IsSignedIn);
        }

        [TestMethod]
        public async Task UnansweredPolls_KeepPolling_SlowerEachTime_AndHonourRetryAfter()
        {
            var kit = new Kit();
            Script(kit,
                r => Http.NetworkFailure(),
                Answer(Http.Error(503, "player_sign_in_disabled", "m", ("Retry-After", "30"))),
                Answer(Pending()),
                Answer(Approved(SvToken(kit))));

            var result = await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });

            Assert.AreEqual(SvProviders.SplatterVault, result.Method);
            Assert.AreEqual(4, kit.Transport.Exactly("POST", PollPath).Count, "each poll sent once: the pipeline never repeats it");
            CollectionAssert.AreEqual(new[] { 5d, 10d, 30d, 5d }, WaitSeconds(kit));
        }

        [TestMethod]
        public async Task TheStart_IsNeverRepeated()
        {
            var kit = new Kit();
            kit.Transport.Handler = r => Http.Done(Http.Error(503, "player_sign_in_disabled"));
            var shown = 0;

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => shown++));

            Assert.AreEqual(503, e.Status);
            Assert.AreEqual(1, kit.Transport.Requests.Count);
            Assert.AreEqual(0, shown);
        }

        [TestMethod]
        public async Task OtherRefusals_EndTheSignIn()
        {
            var kit = new Kit();
            Script(kit, Answer(Http.Error(404, "provider_not_enabled")));
            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }));
            Assert.AreEqual("provider_not_enabled", e.ErrorCode);
            Assert.AreEqual(1, kit.Transport.Exactly("POST", PollPath).Count);
        }

        [TestMethod]
        public async Task AStartWithoutACode_IsInvalidResponse_AndShowsNothing()
        {
            var kit = new Kit();
            var start = Start();
            start.Remove("deviceCode");
            kit.Transport.Handler = r => Http.Done(Http.Json(200, start));
            var shown = 0;
            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => shown++));
            Assert.AreEqual(SvApiException.InvalidResponseCode, e.ErrorCode);
            Assert.AreEqual(0, shown);
            await Assert.ThrowsExceptionAsync<ArgumentNullException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(null));
        }

        [TestMethod]
        public async Task OddIntervalsAndLifetimes_AreKeptInRange()
        {
            var kit = new Kit();
            var polls = 0;
            kit.Transport.Handler = r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == StartPath)
                    return Http.Done(Http.Json(200, new JObject
                    {
                        ["deviceCode"] = DeviceCode, ["userCode"] = "BCDF-GHJK", ["verificationUri"] = "https://splattervault.com/activate",
                        ["interval"] = 0, ["expiresIn"] = "soon"
                    }));
                return Http.Done(++polls < 3 ? Pending() : Approved(SvToken(kit)));
            };
            var codes = new List<SvActivationCode>();
            // A string expiresIn is unreadable JSON for the answer model: refused, not guessed.
            await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(codes.Add));

            kit.Transport.Handler = r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == StartPath)
                    return Http.Done(Http.Json(200, new JObject
                    {
                        ["deviceCode"] = DeviceCode, ["userCode"] = "BCDF-GHJK", ["verificationUri"] = "https://splattervault.com/activate",
                        ["interval"] = 0
                    }));
                return Http.Done(++polls < 3 ? Pending() : Approved(SvToken(kit)));
            };
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(codes.Add);
            Assert.IsNull(codes.Single().VerificationUriComplete);
            Assert.AreEqual(600, codes.Single().ExpiresIn, "no expiresIn: ten minutes");
            CollectionAssert.AreEqual(new[] { 1d, 1d, 1d }, WaitSeconds(kit), "an interval of 0 is polled at most once a second");
        }

        [TestMethod]
        public async Task UnansweredPollsInARow_DoubleTheWait_UpToAMinute()
        {
            var kit = new Kit();
            Script(kit,
                r => Http.NetworkFailure(),
                r => Http.NetworkFailure(),
                Answer(Http.Error(502, "bad_gateway")),
                r => Http.NetworkFailure(),
                Answer(Http.Error(500, "internal_error")),
                Answer(Pending()),
                Answer(Approved(SvToken(kit))));

            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });

            CollectionAssert.AreEqual(new[] { 5d, 10d, 20d, 40d, 60d, 60d, 5d }, WaitSeconds(kit));
        }

        [TestMethod]
        public async Task ARetryAfterPastTheCodesEnd_SendsNoMoreAsks()
        {
            var kit = new Kit();
            kit.Transport.Handler = r => Http.Done(FakeTransport.PathOf(r) == StartPath
                ? Http.Json(200, Start(5, 30))
                : Http.Error(503, "player_sign_in_disabled", "m", ("Retry-After", "30")));

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }));

            Assert.AreEqual(SvApiException.ExpiredTokenCode, e.ErrorCode);
            Assert.AreEqual(0, e.Status);
            Assert.AreEqual(1, kit.Transport.Exactly("POST", PollPath).Count);
            CollectionAssert.AreEqual(new[] { 5d, 25d }, WaitSeconds(kit), "waits until the code's end, then stops");
        }

        private static async Task WaitForAsync(Func<bool> condition)
        {
            for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
            Assert.IsTrue(condition(), "timed out");
        }

        [TestMethod]
        public async Task Cancel_WhileAnAskIsOnItsWay_AnswersAtOnce_AndALateApprovalIsSignedOut()
        {
            var kit = new Kit();
            var poll = new TaskCompletionSource<SvHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            Script(kit, r => poll.Task);
            using (var cts = new CancellationTokenSource())
            {
                var flow = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }, cts.Token);
                await WaitForAsync(() => kit.Transport.Exactly("POST", PollPath).Count == 1);

                cts.Cancel();
                await AssertCanceledAsync(() => flow);
                Assert.IsFalse(poll.Task.IsCompleted, "answered before the ask was");

                // The ask was not aborted: it brings the approval, which nobody takes; its sign-in is ended on the server.
                poll.SetResult(Approved(SvToken(kit), "svpr1_LATE"));
                await WaitForAsync(() => SignedOutTokens(kit).Contains("svpr1_LATE"));
                Assert.IsFalse(kit.Sv.Auth.IsSignedIn);
                Assert.IsNull(kit.Recording.RefreshToken());
                Assert.AreEqual(1, kit.Transport.Exactly("POST", PollPath).Count);
            }
        }

        [TestMethod]
        public async Task ANewerCall_SupersedesTheOneStillWaiting_AndItsLateApprovalIsSignedOut()
        {
            var kit = new Kit();
            var firstPoll = new TaskCompletionSource<SvHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var secondPoll = new TaskCompletionSource<SvHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            var polls = 0;
            Script(kit, r => Interlocked.Increment(ref polls) == 1 ? firstPoll.Task : secondPoll.Task);

            var first = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            await WaitForAsync(() => Volatile.Read(ref polls) == 1);
            using (var cts = new CancellationTokenSource())
            {
                var second = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }, cts.Token);
                await WaitForAsync(() => Volatile.Read(ref polls) == 2);

                // The older call answers at once, its ask still on its way.
                var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => first);
                Assert.AreEqual(SvApiException.SupersededCode, e.ErrorCode);
                Assert.IsFalse(firstPoll.Task.IsCompleted);
                firstPoll.SetResult(Approved(SvToken(kit), "svpr1_FIRST"));
                await WaitForAsync(() => SignedOutTokens(kit).Contains("svpr1_FIRST"));
                Assert.IsFalse(kit.Sv.Auth.IsSignedIn);

                cts.Cancel();
                await AssertCanceledAsync(() => second);
                secondPoll.SetResult(Pending());
            }
        }

        private static JObject ProfileOf(string playerId, string provider) => JObject.Parse(
            "{\"player\":{\"id\":\"" + playerId + "\"},\"game\":{\"gameKey\":\"k\"},\"identities\":[{\"provider\":\"" + provider +
            "\",\"linkedAt\":\"2026-11-14T12:00:00.000Z\"}]}");

        [TestMethod]
        public async Task UnlinkSplatterVault_IsSent_AndDeletesThisDevicesRefreshToken()
        {
            var kit = new Kit();
            Script(kit, Answer(Approved(SvToken(kit))));
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            Assert.AreEqual("svpr1_S", kit.Recording.RefreshToken());

            kit.Transport.Handler = r => Http.Done(Http.Json(200, ProfileOf(SvPlayer, "steam")));
            await kit.Sv.Auth.UnlinkAsync(SvProviders.SplatterVault);

            var last = kit.Transport.Requests.Last();
            Assert.AreEqual("DELETE", last.Method);
            Assert.AreEqual("/player-auth/link/splattervault", FakeTransport.PathOf(last));
            Assert.IsNull(kit.Recording.RefreshToken(), "the API has just ended it");
            Assert.IsTrue(kit.Sv.Auth.IsSignedIn, "the player token lasts until it runs out");
        }

        [TestMethod]
        public async Task UnlinkSplatterVault_KeepsTheRefreshToken_WhenRefused_OrOfAnEmailSignIn()
        {
            var kit = new Kit();
            Script(kit, Answer(Approved(SvToken(kit))));
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            kit.Transport.Handler = r => Http.Done(Http.Error(409, "last_identity"));
            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.UnlinkAsync(SvProviders.SplatterVault));
            Assert.AreEqual("last_identity", e.ErrorCode);
            Assert.AreEqual("svpr1_S", kit.Recording.RefreshToken());

            var email = new Kit();
            await email.SignInByEmailAsync("t1", "svpr1_A");
            email.Transport.Handler = r => Http.Done(Http.Json(200, ProfileOf(EmailPlayer, "email")));
            await email.Sv.Auth.UnlinkAsync(SvProviders.SplatterVault);
            Assert.AreEqual("svpr1_A", email.Recording.RefreshToken(), "an email sign-in is not ended by it");
        }

        [TestMethod]
        public async Task RemoveEmail_EndsASplatterVaultSignInsRefreshTokenToo()
        {
            var kit = new Kit();
            Script(kit, Answer(Approved(SvToken(kit))));
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            kit.Transport.Handler = r => Http.Done(Http.Json(200, ProfileOf(SvPlayer, "splattervault")));

            await kit.Sv.Auth.RemoveEmailAsync(currentPassword: "correct horse");

            Assert.IsNull(kit.Recording.RefreshToken(), "the API revokes every refresh session of the player");
        }

        /// <summary>A kit whose waits last until cancelled (a real wait: the flow sits in it between two asks).</summary>
        private static Kit WaitingKit() => new Kit(o => o.Delay = (wait, ct) => Task.Delay(Timeout.Infinite, ct));

        /// <summary>The flow ended within a few seconds (it would otherwise wait for ever).</summary>
        private static async Task<SvApiException> EndsSoonAsync(Task flow)
        {
            Assert.AreSame(flow, await Task.WhenAny(flow, Task.Delay(5000)), "it did not end at once");
            return await Assert.ThrowsExceptionAsync<SvApiException>(() => flow);
        }

        [TestMethod]
        public async Task AGameSignIn_EndsTheWaitAtOnce_WithSuperseded()
        {
            var kit = WaitingKit();
            Script(kit, Answer(Pending()));
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var flow = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => shown.TrySetResult(true));
            await shown.Task; // now in its first 5 s wait (for ever here)

            await kit.SignInBySteamAsync();

            var e = await EndsSoonAsync(flow);
            Assert.AreEqual(SvApiException.SupersededCode, e.ErrorCode);
            Assert.AreEqual(0, kit.Transport.Exactly("POST", PollPath).Count, "no ask after it");
            Assert.AreEqual(SvProviders.Steam, kit.Sv.Auth.Method, "the game's sign-in stands");
        }

        [TestMethod]
        public async Task ASignOut_EndsTheWaitAtOnce_WithSuperseded()
        {
            var kit = WaitingKit();
            await kit.SignInByEmailAsync();
            Script(kit, Answer(Pending()));
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var flow = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => shown.TrySetResult(true));
            await shown.Task;

            await kit.Sv.Auth.SignOutAsync();

            var e = await EndsSoonAsync(flow);
            Assert.AreEqual(SvApiException.SupersededCode, e.ErrorCode);
            Assert.IsFalse(kit.Sv.Auth.IsSignedIn);
        }

        [TestMethod]
        public async Task ANewerCall_EndsTheOlderWaitAtOnce()
        {
            var kit = WaitingKit();
            Script(kit, Answer(Pending()));
            var shown = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var first = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => shown.TrySetResult(true));
            await shown.Task;
            using (var cts = new CancellationTokenSource())
            {
                var second = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { }, cts.Token);

                var e = await EndsSoonAsync(first);
                Assert.AreEqual(SvApiException.SupersededCode, e.ErrorCode);
                Assert.IsFalse(second.IsCompleted, "the newer one waits on");
                cts.Cancel();
                await AssertCanceledAsync(() => second);
            }
        }

        [TestMethod]
        public async Task AGameSignInWhileAnAskIsOnItsWay_EndsItAtOnce_AndALateApprovalIsSignedOut()
        {
            var kit = new Kit();
            var poll = new TaskCompletionSource<SvHttpResponse>(TaskCreationOptions.RunContinuationsAsynchronously);
            kit.Transport.Handler = r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == StartPath) return Http.Done(Http.Json(200, Start()));
                if (path == PollPath) return poll.Task;
                if (path == "/player-auth/steam") return Http.Done(Http.Json(200, Http.SignIn("tS", provider: "steam", playerId: SteamPlayer)));
                return Http.Done(Http.Json(204, null));
            };
            var flow = kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            await WaitForAsync(() => kit.Transport.Exactly("POST", PollPath).Count == 1);

            await kit.Sv.Auth.SignInWithSteamAsync("AB");

            var e = await EndsSoonAsync(flow);
            Assert.AreEqual(SvApiException.SupersededCode, e.ErrorCode);
            Assert.IsFalse(poll.Task.IsCompleted, "answered before the ask was");
            poll.SetResult(Approved(SvToken(kit), "svpr1_LATE"));
            await WaitForAsync(() => SignedOutTokens(kit).Contains("svpr1_LATE"));
            Assert.AreEqual(SteamPlayer, kit.Sv.Auth.PlayerId, "the game's sign-in stands");
            Assert.IsNull(kit.Recording.RefreshToken());
        }

        [TestMethod]
        public async Task RemoveEmail_KeepsTheRefreshTokenOfAPlayerWhoSignedInMeanwhile()
        {
            var kit = new Kit();
            Script(kit, Answer(Approved(SvToken(kit))));
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            kit.Transport.Handler = async r =>
            {
                var path = FakeTransport.PathOf(r);
                if (path == "/player-auth/email/password")
                    return Http.Json(200, Http.SignIn("tB", refresh: "svpr1_B", playerId: EmailPlayer));
                // Another player signs in on this device while the removal is on its way.
                await kit.Sv.Auth.SignInWithPasswordAsync("b@example.com", "correct horse");
                return Http.Json(200, ProfileOf(SvPlayer, "splattervault"));
            };

            await kit.Sv.Auth.RemoveEmailAsync(currentPassword: "correct horse");

            Assert.AreEqual(EmailPlayer, kit.Sv.Auth.PlayerId);
            Assert.AreEqual("svpr1_B", kit.Recording.RefreshToken(), "the newer player's refresh token stays");
        }

        private static SvHttpResponse Paused() =>
            Http.Error(403, "sign_in_paused", "Sign in with SplatterVault is paused for this game. Try again later.");

        [TestMethod]
        public async Task SignInPaused_IsNotFinal_TheSignInIsKept_AndRenewsOnceResumed()
        {
            var kit = new Kit();
            Script(kit, Answer(Approved(SvToken(kit))));
            await kit.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });
            var required = new List<SvSignInRequired>();
            kit.Sv.Auth.SignInRequired += required.Add;
            var signedOut = 0;
            kit.Sv.Auth.SignedOut += () => signedOut++;
            // The studio switched Sign in with SplatterVault off for now: renewals are paused.
            kit.Transport.Handler = r => Http.Done(FakeTransport.PathOf(r) == "/player-auth/refresh"
                ? Paused()
                : Http.Json(200, ProfileOf(SvPlayer, "splattervault")));

            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.RefreshAsync());
            Assert.AreEqual(SvApiException.SignInPausedCode, e.ErrorCode);
            Assert.AreEqual(403, e.Status);
            Assert.AreEqual("svpr1_S", kit.Recording.RefreshToken(), "kept");
            Assert.IsTrue(kit.Sv.Auth.IsSignedIn);

            // Due for renewal, not yet expired: the request goes through with the current token.
            kit.Advance(TimeSpan.FromMinutes(59));
            await kit.Sv.Auth.GetMeAsync();
            Assert.AreEqual("/player-auth/me", FakeTransport.PathOf(kit.Transport.Requests.Last()));

            // Expired while paused: the request fails with sign_in_paused; nothing is dropped and the game is not told to
            // sign the player in again.
            kit.Advance(TimeSpan.FromMinutes(5));
            e = await Assert.ThrowsExceptionAsync<SvApiException>(() => kit.Sv.Auth.GetMeAsync());
            Assert.AreEqual(SvApiException.SignInPausedCode, e.ErrorCode);
            Assert.AreEqual("svpr1_S", kit.Recording.RefreshToken());
            Assert.AreEqual(0, required.Count);
            Assert.AreEqual(0, signedOut);
            Assert.AreEqual(SvProviders.SplatterVault, await kit.Sv.Auth.GetLastSignInMethodAsync());

            // Switched back on: the same refresh token renews.
            kit.Transport.Handler = r => Http.Done(FakeTransport.PathOf(r) == "/player-auth/refresh"
                ? Approved(SvToken(kit, "resumed"), "svpr1_R2")
                : Http.Json(200, ProfileOf(SvPlayer, "splattervault")));
            await kit.Sv.Auth.GetMeAsync();
            Assert.AreEqual("svpr1_S", (string)Kit.Body(kit.Transport.Exactly("POST", "/player-auth/refresh").Last())["refreshToken"]);
            Assert.AreEqual("svpr1_R2", kit.Recording.RefreshToken());
            Assert.AreEqual(SvProviders.SplatterVault, kit.Sv.Auth.Method);
            Assert.AreEqual(0, required.Count);
        }

        [TestMethod]
        public async Task SignInPaused_AtRestore_KeepsTheRefreshToken_AndALaterRestoreWorks()
        {
            var first = new Kit();
            Script(first, Answer(Approved(SvToken(first))));
            await first.Sv.Auth.SignInWithSplatterVaultAsync(_ => { });

            var relaunch = new Kit(store: first.Store);
            relaunch.Transport.Handler = r => Http.Done(Paused());
            var e = await Assert.ThrowsExceptionAsync<SvApiException>(() => relaunch.Sv.Auth.RestoreAsync());
            Assert.AreEqual(SvApiException.SignInPausedCode, e.ErrorCode);
            Assert.AreEqual("svpr1_S", first.Recording.RefreshToken(), "kept");
            Assert.IsFalse(relaunch.Sv.Auth.IsSignedIn);
            Assert.AreEqual(SvProviders.SplatterVault, await relaunch.Sv.Auth.GetLastSignInMethodAsync());

            relaunch.Transport.Handler = r => Http.Done(Approved("opaque-restored", "svpr1_R"));
            Assert.IsTrue(await relaunch.Sv.Auth.RestoreAsync());
            Assert.AreEqual("svpr1_R", first.Recording.RefreshToken());
            Assert.AreEqual(SvProviders.SplatterVault, relaunch.Sv.Auth.Method);
        }
    }
}
