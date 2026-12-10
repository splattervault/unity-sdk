using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SplatterVault;

/// <summary>
/// Integration test harness for the SplatterVault Unity SDK.
///
/// Modes:
///   dotnet run -- --api-key KEY                       Run all safe tests
///   dotnet run -- --api-key KEY --start-session       Start a session, save ID to disk
///   dotnet run -- --api-key KEY --session-status      Check saved session status
///   dotnet run -- --api-key KEY --stop-session        Stop the saved session
///   dotnet run -- --models-only                       Run only the offline model tests (no API key, no network)
///
/// The API key can be personal (sv_...) or org (sv_org_...).
/// Org keys auto-detect and route to org endpoints.
/// </summary>
class Program
{
    static int passed = 0;
    static int failed = 0;
    static int skipped = 0;
    static readonly List<string> failures = new();

    static readonly string SessionFilePath = Path.Combine(
        AppContext.BaseDirectory, ".active-session.json");

    // Same settings as SplatterVaultClient uses on the wire.
    static readonly JsonSerializerSettings WireSettings = new()
    {
        NullValueHandling = NullValueHandling.Ignore,
        FloatParseHandling = FloatParseHandling.Double
    };

    static async Task Main(string[] args)
    {
        var config = ParseArgs(args);

        // ── Offline model tests only (no API key, no network) ──────
        if (config.ModelsOnly)
        {
            Console.WriteLine("SplatterVault SDK model tests (offline)");
            Console.WriteLine();
            var modelsSw = Stopwatch.StartNew();
            await RunModelTests();
            PrintSummaryAndExit(modelsSw);
        }

        if (string.IsNullOrEmpty(config.ApiKey))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("ERROR: --api-key is required.");
            Console.ResetColor();
            PrintUsage();
            Environment.Exit(1);
        }

        // ── Session management modes ────────────────────────────────
        if (config.StartSession || config.StopSession || config.SessionStatus)
        {
            using var client = new SplatterVaultClient(config.ApiKey, config.ApiUrl);

            if (config.StartSession)
                await HandleStartSession(client, config);
            else if (config.SessionStatus)
                await HandleSessionStatus(client);
            else if (config.StopSession)
                await HandleStopSession(client, config);
            return;
        }

        // ── Test suite mode ─────────────────────────────────────────
        Console.WriteLine("╔══════════════════════════════════════════════════╗");
        Console.WriteLine("║   SplatterVault SDK Integration Test Harness    ║");
        Console.WriteLine("╚══════════════════════════════════════════════════╝");
        Console.WriteLine();
        Console.WriteLine($"  API URL:          {config.ApiUrl}");
        Console.WriteLine($"  API Key:          {Mask(config.ApiKey)}");
        if (config.OrgId.HasValue)
            Console.WriteLine($"  Org ID:           {config.OrgId}");
        Console.WriteLine($"  Skip destructive: {config.SkipDestructive}");
        Console.WriteLine();

        var sw = Stopwatch.StartNew();

        using var testClient = new SplatterVaultClient(config.ApiKey, config.ApiUrl);

        await RunTest("GET /credits — fetch credit balance", async () =>
        {
            var balance = await testClient.GetCreditBalanceAsync();
            Assert(balance != null, "balance should not be null");
            Console.WriteLine($"    balance={balance!.balance}, available={balance.GetAvailableBalance()}");
        });

        await RunTest("GET /credits/stats — fetch credit stats", async () =>
        {
            var stats = await testClient.GetCreditStatsAsync();
            Assert(stats != null, "stats should not be null");
            Console.WriteLine($"    balance={stats!.balance}, canStart={stats.canStartSession}, monthlyUsage={stats.monthlyUsage}");
        });

        await RunTest("GET /subscriptions — fetch subscription details", async () =>
        {
            var details = await testClient.GetSubscriptionAsync();
            Assert(details != null, "details should not be null");
            Console.WriteLine($"    current={details!.current?.tier ?? "(none)"}, total={details.all?.Count ?? 0}");
        });

        await RunTest("GET /subscriptions/usage — fetch usage stats", async () =>
        {
            var usage = await testClient.GetUsageStatsAsync();
            Assert(usage != null, "usage should not be null");
            Console.WriteLine($"    instances={usage!.currentInstances}/{usage.maxInstances}, totalSessions={usage.totalSessions}");
        });

        await RunTest("GET /game-sessions/my-sessions — list sessions", async () =>
        {
            var sessions = await testClient.GetMySessionsAsync();
            Assert(sessions != null, "sessions should not be null");
            Console.WriteLine($"    count={sessions!.Count}");
            foreach (var s in sessions)
                Console.WriteLine($"      [{s.id}] {s.gameType} {s.region} status={s.status} type={s.serverType}");
        });

        // ── Session lifecycle (destructive) ─────────────────────────
        if (config.SkipDestructive)
        {
            Skip("Credit session lifecycle (create -> get -> rename -> stop)");
            Skip("Session with custom variables");
        }
        else
        {
            await RunTest("Credit session lifecycle (create -> get -> rename -> stop)", async () =>
            {
                var req = new CreateSessionRequest
                {
                    region = Region.NYC3.ToApiString(),
                    gameKey = "sys_1774636058786_30e0fc4d",
                    friendlyName = "SDK-Test-Session"
                };

                Console.WriteLine("    Creating credit session...");
                var session = await testClient.CreateCreditSessionAsync(req);
                Assert(session != null, "created session should not be null");
                Assert(session!.id > 0, $"session id should be > 0, got {session.id}");
                Console.WriteLine($"    Created session {session.id}, status={session.status}");

                Console.WriteLine("    Fetching session by ID...");
                var fetched = await testClient.GetSessionAsync(session.id);
                Assert(fetched != null, "fetched session should not be null");
                Assert(fetched!.id == session.id, $"id mismatch: {fetched.id} != {session.id}");

                Console.WriteLine("    Updating friendly name...");
                var renamed = await testClient.UpdateCreditSessionFriendlyNameAsync(session.id, "SDK-Renamed");
                Assert(renamed != null, "renamed session should not be null");
                Assert(renamed!.friendlyName == "SDK-Renamed",
                    $"name mismatch: '{renamed.friendlyName}' != 'SDK-Renamed'");

                Console.WriteLine("    Stopping session...");
                var result = await testClient.StopCreditSessionAsync(session.id);
                Assert(result != null, "stop result should not be null");
                Console.WriteLine($"    Stopped. hours={result!.totalHours}, cost={result.totalCost}");
            });

            await RunTest("Session with custom variables", async () =>
            {
                var req = new CreateSessionRequest
                {
                    region = Region.NYC3.ToApiString(),
                    gameKey = "sys_1774636058786_30e0fc4d",
                    friendlyName = "SDK-CustomVars-Test"
                };
                req.AddCustomVariable("MAP_NAME", "speedball");
                req.AddCustomVariable("MAX_PLAYERS", 10);

                Console.WriteLine("    Creating session with custom variables...");
                var session = await testClient.CreateCreditSessionAsync(req);
                Assert(session != null, "session should not be null");
                Assert(session!.id > 0, $"session id should be > 0, got {session.id}");
                Console.WriteLine($"    Created session {session.id}");

                Console.WriteLine("    Stopping session...");
                await testClient.StopCreditSessionAsync(session.id);
                Console.WriteLine("    Stopped.");
            });
        }

        // ── Organization tests ──────────────────────────────────────
        if (config.OrgId.HasValue)
        {
            await RunTest($"GET /organizations/{config.OrgId}/credits — org credit balance", async () =>
            {
                var orgCredits = await testClient.GetOrgCreditBalanceAsync(config.OrgId);
                Assert(orgCredits != null, "org credits should not be null");
                Console.WriteLine($"    balance={orgCredits!.balance}, available={orgCredits.GetAvailableBalance()}");
            });

            await RunTest($"GET /organizations/{config.OrgId}/subscription — org subscription", async () =>
            {
                var orgSub = await testClient.GetOrgSubscriptionAsync(config.OrgId);
                Assert(orgSub != null, "org subscription should not be null");
                Console.WriteLine($"    current={orgSub!.current?.tier ?? "(none)"}");
            });
        }
        else
        {
            Skip("Org credit balance (no --org-id provided)");
            Skip("Org subscription (no --org-id provided)");
        }

        // ── Error handling tests ────────────────────────────────────
        await RunTest("Error handling — invalid session ID returns error", async () =>
        {
            try
            {
                await testClient.GetSessionAsync(999999999);
                Assert(false, "Expected exception for invalid session ID");
            }
            catch (Exception ex) when (ex is not AssertionException)
            {
                Assert(ex.Message.Contains("API Error"), $"Expected API Error, got: {ex.Message}");
                Console.WriteLine($"    Correctly threw: {Truncate(ex.Message, 80)}");
            }
        });

        await RunTest("Error handling — empty API key throws ArgumentException", async () =>
        {
            try
            {
                _ = new SplatterVaultClient("", config.ApiUrl);
                Assert(false, "Expected ArgumentException");
            }
            catch (ArgumentException)
            {
                Console.WriteLine("    Correctly threw ArgumentException");
            }
            await Task.CompletedTask;
        });

        await RunTest("Error handling — invalid API key returns auth error", async () =>
        {
            using var badClient = new SplatterVaultClient("sv_invalid_key_12345", config.ApiUrl);
            try
            {
                await badClient.GetCreditBalanceAsync();
                Assert(false, "Expected exception for invalid API key");
            }
            catch (Exception ex) when (ex is not AssertionException)
            {
                Assert(ex.Message.Contains("401") || ex.Message.Contains("Unauthorized") || ex.Message.Contains("API Error"),
                    $"Expected auth error, got: {ex.Message}");
                Console.WriteLine($"    Correctly threw: {Truncate(ex.Message, 80)}");
            }
        });

        // ── Model helper tests (no API calls) ──────────────────────
        await RunModelTests();

        PrintSummaryAndExit(sw);
    }

    // ── Model helper tests (no API calls) ───────────────────────────

    static async Task RunModelTests()
    {
        await RunTest("Model — CreateSessionRequest helpers + JSON serialization", async () =>
        {
            var req = new CreateSessionRequest();
            req.SetRegion(Region.LON1);
            Assert(req.region == "LON1", $"region should be LON1, got {req.region}");

            req.gameKey = "sys_test_key_123";
            Assert(req.gameKey == "sys_test_key_123", $"gameKey mismatch");

            // Verify [JsonProperty] serialization: gameKey -> gameTypeConfigKey
            var json = JsonConvert.SerializeObject(req, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            Assert(json.Contains("gameTypeConfigKey"), $"gameKey should serialize as gameTypeConfigKey, got: {Truncate(json, 100)}");
            Assert(!json.Contains("\"gameKey\""), $"gameKey field name should NOT appear in JSON");

            req.SetScheduledStartTime(new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc));
            Assert(req.scheduledStartTime != null, "scheduledStartTime should be set");

            req.AddCustomVariable("-mstRoomMode", "XBall");
            req.AddCustomVariable("-maxPlayers", 10);
            Assert(req.customVariables!.Count == 2, $"expected 2 custom vars, got {req.customVariables.Count}");

            req.ClearCustomVariables();
            Assert(req.customVariables == null, "custom vars should be null after clear");

            await Task.CompletedTask;
        });

        await RunTest("Model — Region enum: new regions + unchanged integer values", async () =>
        {
            var req = new CreateSessionRequest();
            req.SetRegion(Region.MKC1);
            Assert(req.region == "MKC1", $"region should be MKC1, got {req.region}");
            req.SetRegion(Region.VDFW);
            Assert(req.region == "VDFW", $"region should be VDFW, got {req.region}");
            Assert(Region.VORD.ToApiString() == "VORD", "VORD should map to \"VORD\"");
            Assert(Region.VMIA.ToApiString() == "VMIA", "VMIA should map to \"VMIA\"");
            Assert(Region.VLAX.ToApiString() == "VLAX", "VLAX should map to \"VLAX\"");
            Assert(Region.VSAO.ToApiString() == "VSAO", "VSAO should map to \"VSAO\"");
            Assert(Region.VMEX.ToApiString() == "VMEX", "VMEX should map to \"VMEX\"");
            Assert(Region.VSCL.ToApiString() == "VSCL", "VSCL should map to \"VSCL\"");

            // Unity saves [SerializeField] Region fields by integer value: these must never change.
            var expected = new (Region region, int value)[]
            {
                (Region.NYC1, 0), (Region.NYC3, 1), (Region.ATL1, 2), (Region.RIC1, 3),
                (Region.TOR1, 4), (Region.SFO2, 5), (Region.SFO3, 6), (Region.LON1, 7),
                (Region.AMS3, 8), (Region.FRA1, 9), (Region.SGP1, 10), (Region.BLR1, 11),
                (Region.SYD1, 12), (Region.MKC1, 13), (Region.VDFW, 14), (Region.VORD, 15),
                (Region.VMIA, 16), (Region.VLAX, 17), (Region.VSAO, 18), (Region.VMEX, 19), (Region.VSCL, 20),
            };
            foreach (var (region, value) in expected)
                Assert((int)region == value, $"(int)Region.{region} should be {value}, got {(int)region}");
            Assert(Enum.GetValues(typeof(Region)).Length == expected.Length,
                $"expected {expected.Length} regions, got {Enum.GetValues(typeof(Region)).Length}");

            await Task.CompletedTask;
        });

        // The harness compiles its own copy of the models; make sure its Region enum has not
        // drifted from the shipped Runtime/Models.cs (same members, same order).
        var runtimeModels = FindRuntimeModelsFile();
        if (runtimeModels == null)
        {
            // The harness lives in the SDK repository, so a missing Runtime/Models.cs is a failure, not a skip.
            await RunTest("Model — Region enum matches Runtime/Models.cs", async () =>
            {
                Assert(false, "Runtime/Models.cs not found: run the harness from inside the SDK repository");
                await Task.CompletedTask;
            });
        }
        else
        {
            await RunTest("Model — Region enum matches Runtime/Models.cs", async () =>
            {
                var source = File.ReadAllText(runtimeModels);
                var match = System.Text.RegularExpressions.Regex.Match(source, @"public\s+enum\s+Region\s*\{([^}]*)\}");
                Assert(match.Success, "could not find 'public enum Region' in Runtime/Models.cs");

                var runtimeNames = new List<string>();
                foreach (var line in match.Groups[1].Value.Split('\n'))
                {
                    var code = line;
                    var comment = code.IndexOf("//", StringComparison.Ordinal);
                    if (comment >= 0) code = code[..comment];
                    foreach (var part in code.Split(','))
                    {
                        var name = part.Trim();
                        if (name.Length > 0) runtimeNames.Add(name);
                    }
                }

                var testNames = Enum.GetNames(typeof(Region));
                Assert(string.Join(",", runtimeNames) == string.Join(",", testNames),
                    $"Runtime Region [{string.Join(",", runtimeNames)}] != test copy [{string.Join(",", testNames)}]");

                await Task.CompletedTask;
            });
        }

        await RunTest("Model — CreateSessionRequest channel field", async () =>
        {
            var req = new CreateSessionRequest { gameKey = "sys_test_123" };
            Assert(req.channel == null, "channel should be null by default");

            req.SetChannel("production");
            Assert(req.channel == "production", $"channel should be 'production', got '{req.channel}'");

            var json = JsonConvert.SerializeObject(req, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            Assert(json.Contains("\"channel\":\"production\""), $"channel should serialize in JSON, got: {Truncate(json, 120)}");

            // Without channel set, it should not appear in JSON
            var req2 = new CreateSessionRequest { gameKey = "sys_test_456" };
            var json2 = JsonConvert.SerializeObject(req2, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            Assert(!json2.Contains("channel"), $"channel should not appear when null, got: {Truncate(json2, 120)}");

            await Task.CompletedTask;
        });

        await RunTest("Model — CreditBalance helper methods", async () =>
        {
            var balance = new CreditBalance
            {
                subscriptionBalance = 100f,
                adHocBalance = 50f,
                subscriptionCreditsFrozen = false
            };
            Assert(balance.GetAvailableBalance() == 150f, $"expected 150, got {balance.GetAvailableBalance()}");
            Assert(balance.HasEnoughCredits(60, 0.0223f), "should have enough for 60 min");

            balance.subscriptionCreditsFrozen = true;
            Assert(balance.GetAvailableBalance() == 50f, $"frozen: expected 50, got {balance.GetAvailableBalance()}");

            await Task.CompletedTask;
        });

        await RunTest("Model — GameSession status helpers", async () =>
        {
            var session = new GameSession { status = "Active" };
            Assert(session.IsActive(), "should be active");
            Assert(!session.IsPending(), "should not be pending");

            session.status = "Pending";
            Assert(session.IsPending(), "should be pending");

            session.status = "Not Active";
            Assert(session.IsStopped(), "should be stopped");

            session.status = "Scheduled";
            Assert(session.IsScheduled(), "should be scheduled");

            Assert(session.GetServerPort() == 8100, "default port should be 8100");
            session.slavePort = 9000;
            Assert(session.GetServerPort() == 9000, "port should be 9000");

            await Task.CompletedTask;
        });

        await RunTest("Model — idleTimeoutMinutes is omitted from the JSON when unset", async () =>
        {
            var req = new CreateSessionRequest { gameKey = "sys_test_idle" };
            Assert(req.idleTimeoutMinutes == null, "idleTimeoutMinutes should be null by default");

            var json = JsonConvert.SerializeObject(req, WireSettings);
            Assert(!json.Contains("idleTimeoutMinutes"), $"unset idleTimeoutMinutes must not be sent, got: {Truncate(json, 160)}");

            // The property-level NullValueHandling keeps it out even with serializer settings that include nulls,
            // so an unset value can never reach the API as an explicit null.
            var jsonDefault = JsonConvert.SerializeObject(req);
            Assert(!jsonDefault.Contains("idleTimeoutMinutes"), $"unset idleTimeoutMinutes must not be sent with default settings, got: {Truncate(jsonDefault, 200)}");

            await Task.CompletedTask;
        });

        await RunTest("Model — SetIdleTimeoutMinutes(15) serializes as \"idleTimeoutMinutes\":15", async () =>
        {
            var req = new CreateSessionRequest { gameKey = "sys_test_idle" };
            req.SetIdleTimeoutMinutes(15);
            Assert(req.idleTimeoutMinutes == 15, $"idleTimeoutMinutes should be 15, got {req.idleTimeoutMinutes}");

            var json = JsonConvert.SerializeObject(req, WireSettings);
            Assert(json.Contains("\"idleTimeoutMinutes\":15"), $"expected \"idleTimeoutMinutes\":15, got: {Truncate(json, 160)}");

            // No client-side bounds: the API owns the 5–1440 rule and answers 400 for anything else.
            req.SetIdleTimeoutMinutes(1);
            var json1 = JsonConvert.SerializeObject(req, WireSettings);
            Assert(json1.Contains("\"idleTimeoutMinutes\":1"), $"out-of-range values are sent unchanged for the API to reject, got: {Truncate(json1, 160)}");

            // Clearing the field restores today's behaviour (key absent).
            req.idleTimeoutMinutes = null;
            var jsonCleared = JsonConvert.SerializeObject(req, WireSettings);
            Assert(!jsonCleared.Contains("idleTimeoutMinutes"), $"cleared idleTimeoutMinutes must not be sent, got: {Truncate(jsonCleared, 160)}");

            await Task.CompletedTask;
        });

        await RunTest("Model — GameSession idle fields deserialize and IsIdleTimedOut()", async () =>
        {
            const string json = @"{
                ""id"": 4242,
                ""status"": ""Not Active"",
                ""serverType"": ""Credit"",
                ""serverStart"": ""2026-09-29T11:40:00.000Z"",
                ""idleTimeoutMinutes"": 15,
                ""idleSince"": ""2026-09-29T12:00:00.000Z"",
                ""lastPeerSampleAt"": ""2026-09-29T12:15:30.000Z"",
                ""idleMonitorState"": ""empty"",
                ""stopReason"": ""IDLE_TIMEOUT"",
                ""stopReasonDetails"": { ""triggeredBy"": ""idle_timeout"", ""idleTimeoutMinutes"": 15, ""emptyForSeconds"": 930 }
            }";

            var session = JsonConvert.DeserializeObject<GameSession>(json, WireSettings);
            Assert(session != null, "session should deserialize");
            Assert(session!.idleTimeoutMinutes == 15, $"idleTimeoutMinutes should be 15, got {session.idleTimeoutMinutes}");
            Assert(session.idleMonitorState == "empty", $"idleMonitorState should be 'empty', got '{session.idleMonitorState}'");
            Assert(!string.IsNullOrEmpty(session.idleSince), "idleSince should be populated");
            Assert(!string.IsNullOrEmpty(session.lastPeerSampleAt), "lastPeerSampleAt should be populated");
            Assert(session.IsIdleTimedOut(), "IsIdleTimedOut() should be true for stopReason IDLE_TIMEOUT");
            Assert(session.IsStopped(), "an idle-stopped session is 'Not Active'");

            var idleSince = session.GetIdleSince();
            var expectedIdleSince = new DateTime(2026, 9, 29, 12, 0, 0, DateTimeKind.Utc);
            Assert(idleSince.HasValue, "GetIdleSince() should return a value");
            Assert(idleSince!.Value.Kind == DateTimeKind.Utc, $"GetIdleSince() should be UTC, got {idleSince.Value.Kind}");
            Assert(idleSince.Value == expectedIdleSince, $"GetIdleSince() should be {expectedIdleSince:o}, got {idleSince.Value:o}");

            var lastSample = session.GetLastPeerSampleAt();
            var expectedLastSample = new DateTime(2026, 9, 29, 12, 15, 30, DateTimeKind.Utc);
            Assert(lastSample.HasValue && lastSample.Value == expectedLastSample,
                $"GetLastPeerSampleAt() should be {expectedLastSample:o}, got {(lastSample.HasValue ? lastSample.Value.ToString("o") : "null")}");

            await Task.CompletedTask;
        });

        await RunTest("Model — GameSession without idle timeout (today's behaviour)", async () =>
        {
            // Explicit nulls, as the API sends for sessions created without the field.
            const string jsonNulls = @"{ ""id"": 1, ""status"": ""Active"", ""idleTimeoutMinutes"": null,
                ""idleSince"": null, ""lastPeerSampleAt"": null, ""idleMonitorState"": null, ""stopReason"": null }";
            var s1 = JsonConvert.DeserializeObject<GameSession>(jsonNulls, WireSettings)!;
            Assert(s1.idleTimeoutMinutes == null, "idleTimeoutMinutes should be null");
            Assert(s1.idleMonitorState == null, "idleMonitorState should be null");
            Assert(s1.GetIdleSince() == null, "GetIdleSince() should be null");
            Assert(s1.GetLastPeerSampleAt() == null, "GetLastPeerSampleAt() should be null");
            Assert(!s1.IsIdleTimedOut(), "IsIdleTimedOut() should be false without a stop reason");

            // Fields absent entirely (an API that predates idle timeout).
            var s2 = JsonConvert.DeserializeObject<GameSession>(@"{ ""id"": 2, ""status"": ""Not Active"", ""stopReason"": ""AUTO_DESTROYED"" }", WireSettings)!;
            Assert(s2.idleTimeoutMinutes == null, "idleTimeoutMinutes should be null when absent");
            Assert(s2.GetIdleSince() == null, "GetIdleSince() should be null when absent");
            Assert(!s2.IsIdleTimedOut(), "IsIdleTimedOut() should be false for AUTO_DESTROYED");

            // Garbage timestamps never throw.
            var s3 = new GameSession { idleSince = "not-a-date", lastPeerSampleAt = "" };
            Assert(s3.GetIdleSince() == null, "an unparseable idleSince should give null");
            Assert(s3.GetLastPeerSampleAt() == null, "an empty lastPeerSampleAt should give null");

            await Task.CompletedTask;
        });
    }

    static void PrintSummaryAndExit(Stopwatch sw)
    {
        // ── Summary ─────────────────────────────────────────────────
        sw.Stop();
        Console.WriteLine();
        Console.WriteLine("══════════════════════════════════════════════════");
        Console.Write("  Results: ");
        Console.ForegroundColor = ConsoleColor.Green;
        Console.Write($"{passed} passed");
        Console.ResetColor();
        if (failed > 0)
        {
            Console.Write(", ");
            Console.ForegroundColor = ConsoleColor.Red;
            Console.Write($"{failed} failed");
            Console.ResetColor();
        }
        if (skipped > 0)
        {
            Console.Write(", ");
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.Write($"{skipped} skipped");
            Console.ResetColor();
        }
        Console.WriteLine($"  ({sw.ElapsedMilliseconds}ms)");
        Console.WriteLine("══════════════════════════════════════════════════");

        if (failures.Count > 0)
        {
            Console.WriteLine();
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("Failures:");
            foreach (var f in failures)
                Console.WriteLine($"  x {f}");
            Console.ResetColor();
        }

        Environment.Exit(failed > 0 ? 1 : 0);
    }

    // ── Session management handlers ─────────────────────────────────

    static async Task HandleStartSession(SplatterVaultClient client, TestConfig config)
    {
        if (File.Exists(SessionFilePath))
        {
            var existing = JsonConvert.DeserializeObject<SavedSession>(File.ReadAllText(SessionFilePath));
            Console.ForegroundColor = ConsoleColor.Yellow;
            Console.WriteLine($"WARNING: Active session already saved (ID: {existing?.SessionId}, type: {existing?.SessionType})");
            Console.ResetColor();
            Console.Write("Start a new session anyway? [y/N]: ");
            var answer = Console.ReadLine()?.Trim().ToLower();
            if (answer != "y" && answer != "yes")
            {
                Console.WriteLine("Aborted. Use --session-status to check it or --stop-session to stop it.");
                return;
            }
        }

        var req = new CreateSessionRequest
        {
            region = (config.Region ?? "NYC3"),
            gameKey = config.GameKey ?? "sys_1774636058786_30e0fc4d",
            friendlyName = config.FriendlyName ?? $"SDK-Test-{DateTime.UtcNow:yyyyMMdd-HHmmss}",
            channel = config.Channel
        };

        Console.WriteLine($"Starting {config.SessionType} session...");
        Console.WriteLine($"  Game Key: {req.gameKey}");
        Console.WriteLine($"  Region:   {req.region}");
        Console.WriteLine($"  Name:     {req.friendlyName}");
        if (!string.IsNullOrEmpty(req.channel))
            Console.WriteLine($"  Channel:  {req.channel}");
        Console.WriteLine();

        try
        {
            GameSession session;
            if (config.SessionType == "subscription")
                session = await client.CreateSubscriptionSessionAsync(req);
            else
                session = await client.CreateCreditSessionAsync(req);

            var saved = new SavedSession
            {
                SessionId = session.id,
                SessionType = config.SessionType,
                StartedAt = DateTime.UtcNow.ToString("o"),
                GameKey = req.gameKey,
                Region = req.region,
                FriendlyName = req.friendlyName
            };
            File.WriteAllText(SessionFilePath, JsonConvert.SerializeObject(saved, Formatting.Indented));

            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine($"Session started successfully!");
            Console.ResetColor();
            Console.WriteLine($"  ID:     {session.id}");
            Console.WriteLine($"  Code:   {session.code}");
            Console.WriteLine($"  Status: {session.status}");
            Console.WriteLine($"  Type:   {session.serverType}");
            Console.WriteLine();
            Console.WriteLine($"Session saved to: {SessionFilePath}");
            Console.WriteLine();
            Console.WriteLine("Next steps:");
            Console.WriteLine("  dotnet run -- --api-key <key> --session-status   Check if it's ready");
            Console.WriteLine("  dotnet run -- --api-key <key> --stop-session     Stop it when done");
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Failed to start session: {ex.Message}");
            Console.ResetColor();
            Environment.Exit(1);
        }
    }

    static async Task HandleSessionStatus(SplatterVaultClient client)
    {
        var saved = LoadSavedSession();
        if (saved == null) return;

        Console.WriteLine($"Checking session {saved.SessionId}...");
        Console.WriteLine();

        try
        {
            var session = await client.GetSessionAsync(saved.SessionId);

            Console.WriteLine($"  ID:            {session.id}");
            Console.WriteLine($"  Code:          {session.code}");
            Console.WriteLine($"  Status:        {session.status}");
            Console.WriteLine($"  Type:          {session.serverType}");
            Console.WriteLine($"  Game:          {session.gameType}");
            Console.WriteLine($"  Mode:          {session.mode}");
            Console.WriteLine($"  Region:        {session.region}");
            Console.WriteLine($"  Name:          {session.friendlyName}");
            Console.WriteLine($"  IP:            {session.slaveIp ?? "(not assigned)"}");
            Console.WriteLine($"  Port:          {(session.slavePort.HasValue ? session.slavePort.ToString() : "(not assigned)")}");
            Console.WriteLine($"  Server Start:  {session.serverStart ?? "(not started)"}");
            Console.WriteLine($"  Started at:    {saved.StartedAt}");

            if (!string.IsNullOrEmpty(saved.StartedAt))
            {
                var started = DateTime.Parse(saved.StartedAt);
                var elapsed = DateTime.UtcNow - started;
                Console.WriteLine($"  Elapsed:       {elapsed.Hours}h {elapsed.Minutes}m {elapsed.Seconds}s");
            }

            Console.WriteLine();
            if (session.IsActive())
            {
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("Session is ACTIVE and ready.");
                Console.ResetColor();
                if (!string.IsNullOrEmpty(session.slaveIp))
                    Console.WriteLine($"Connect to: {session.slaveIp}:{session.GetServerPort()}");
            }
            else if (session.IsPending())
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("Session is PENDING — server is still provisioning...");
                Console.ResetColor();
            }
            else if (session.IsStopped())
            {
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine("Session is STOPPED.");
                Console.ResetColor();
                Console.WriteLine("Cleaning up saved session file.");
                File.Delete(SessionFilePath);
            }
            else
            {
                Console.WriteLine($"Session status: {session.status}");
            }
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Failed to get session status: {ex.Message}");
            Console.ResetColor();
        }
    }

    static async Task HandleStopSession(SplatterVaultClient client, TestConfig config)
    {
        var saved = LoadSavedSession();
        if (saved == null) return;

        Console.WriteLine($"Stopping session {saved.SessionId} ({saved.SessionType})...");

        try
        {
            // Fetch current state first
            var session = await client.GetSessionAsync(saved.SessionId);

            if (session.IsStopped())
            {
                Console.ForegroundColor = ConsoleColor.Yellow;
                Console.WriteLine("Session is already stopped.");
                Console.ResetColor();
                File.Delete(SessionFilePath);
                return;
            }

            if (!string.IsNullOrEmpty(saved.StartedAt))
            {
                var started = DateTime.Parse(saved.StartedAt);
                var elapsed = DateTime.UtcNow - started;
                Console.WriteLine($"  Session ran for: {elapsed.Hours}h {elapsed.Minutes}m {elapsed.Seconds}s");
            }

            var type = saved.SessionType ?? session.serverType ?? "credit";
            if (type.Equals("subscription", StringComparison.OrdinalIgnoreCase))
            {
                var stopped = await client.StopSubscriptionSessionAsync(saved.SessionId);
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("Session stopped.");
                Console.ResetColor();
                Console.WriteLine($"  Final status: {stopped.status}");
            }
            else
            {
                var result = await client.StopCreditSessionAsync(saved.SessionId);
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine("Session stopped.");
                Console.ResetColor();
                Console.WriteLine($"  Total hours:  {result.totalHours}");
                Console.WriteLine($"  Total cost:   {result.totalCost} credits");
            }

            File.Delete(SessionFilePath);
            Console.WriteLine();
            Console.WriteLine("Saved session file cleaned up.");
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"Failed to stop session: {ex.Message}");
            Console.ResetColor();
        }
    }

    static SavedSession? LoadSavedSession()
    {
        if (!File.Exists(SessionFilePath))
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("No saved session found. Start one first with --start-session");
            Console.ResetColor();
            return null;
        }

        return JsonConvert.DeserializeObject<SavedSession>(File.ReadAllText(SessionFilePath));
    }

    // ── Test runner helpers ──────────────────────────────────────────

    static async Task RunTest(string name, Func<Task> test)
    {
        Console.Write($"  > {name} ... ");
        try
        {
            await test();
            Console.ForegroundColor = ConsoleColor.Green;
            Console.WriteLine("PASS");
            Console.ResetColor();
            passed++;
        }
        catch (AssertionException ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"FAIL: {ex.Message}");
            Console.ResetColor();
            failed++;
            failures.Add($"{name}: {ex.Message}");
        }
        catch (Exception ex)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"ERROR: {ex.Message}");
            Console.ResetColor();
            failed++;
            failures.Add($"{name}: {ex.Message}");
        }
    }

    // Walks up from the working directory and the build output to find the package's
    // Runtime/Models.cs (the harness lives in Tests~/SplatterVault.Tests).
    static string? FindRuntimeModelsFile()
    {
        foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var dir = new DirectoryInfo(start);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "Runtime", "Models.cs");
                if (File.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
        }
        return null;
    }

    static void Skip(string name)
    {
        Console.ForegroundColor = ConsoleColor.Yellow;
        Console.WriteLine($"  - {name} ... SKIP");
        Console.ResetColor();
        skipped++;
    }

    static void Assert(bool condition, string message)
    {
        if (!condition)
            throw new AssertionException(message);
    }

    static string Mask(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length < 8) return "***";
        return key[..6] + "..." + key[^4..];
    }

    static string Truncate(string s, int max) =>
        s.Length <= max ? s : s[..max] + "...";

    static void PrintUsage()
    {
        Console.WriteLine();
        Console.WriteLine("Usage:");
        Console.WriteLine("  dotnet run -- --api-key <key>                      Run all safe tests");
        Console.WriteLine("  dotnet run -- --api-key <key> --start-session      Start a session (saved to disk)");
        Console.WriteLine("  dotnet run -- --api-key <key> --session-status     Check saved session status");
        Console.WriteLine("  dotnet run -- --api-key <key> --stop-session       Stop the saved session");
        Console.WriteLine();
        Console.WriteLine("Options:");
        Console.WriteLine("  --api-url <url>           API base URL (default: https://splattervault.com/rest)");
        Console.WriteLine("  --api-key <key>           API key (sv_... or sv_org_...)");
        Console.WriteLine("  --org-id <id>             Organization ID for org-scoped tests");
        Console.WriteLine("  --skip-destructive        Skip session create/stop in test suite");
        Console.WriteLine("  --models-only             Run only the offline model tests (no API key needed)");
        Console.WriteLine("  --session-type <type>     credit or subscription (default: credit)");
        Console.WriteLine("  --game-key <key>          Game config key (e.g., sys_1774636058786_30e0fc4d)");
        Console.WriteLine("  --region <region>         NYC3, LON1, TOR1, etc.");
        Console.WriteLine("  --mode <mode>             XBall, NXL, Deathmatch, etc.");
        Console.WriteLine("  --friendly-name <name>    Session friendly name");
        Console.WriteLine("  --channel <name>          Build channel (e.g., production, beta, dev)");
    }

    // ── Argument parsing ────────────────────────────────────────────

    static TestConfig ParseArgs(string[] args)
    {
        var config = new TestConfig();

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--api-url" when i + 1 < args.Length:
                    config.ApiUrl = args[++i];
                    break;
                case "--api-key" when i + 1 < args.Length:
                    config.ApiKey = args[++i];
                    break;
                case "--org-id" when i + 1 < args.Length:
                    config.OrgId = int.Parse(args[++i]);
                    break;
                case "--skip-destructive":
                    config.SkipDestructive = true;
                    break;
                case "--models-only":
                    config.ModelsOnly = true;
                    break;
                case "--start-session":
                    config.StartSession = true;
                    break;
                case "--stop-session":
                    config.StopSession = true;
                    break;
                case "--session-status":
                    config.SessionStatus = true;
                    break;
                case "--session-type" when i + 1 < args.Length:
                    config.SessionType = args[++i].ToLower();
                    break;
                case "--game-key" when i + 1 < args.Length:
                    config.GameKey = args[++i];
                    break;
                case "--region" when i + 1 < args.Length:
                    config.Region = args[++i];
                    break;
                // --mode removed: mode is now a launch arg override via customVariables
                case "--friendly-name" when i + 1 < args.Length:
                    config.FriendlyName = args[++i];
                    break;
                case "--channel" when i + 1 < args.Length:
                    config.Channel = args[++i];
                    break;
            }
        }

        return config;
    }
}

class TestConfig
{
    public string ApiUrl { get; set; } = "https://splattervault.com/rest";
    public string? ApiKey { get; set; }
    public int? OrgId { get; set; }
    public bool SkipDestructive { get; set; }
    public bool ModelsOnly { get; set; }

    // Session management modes
    public bool StartSession { get; set; }
    public bool StopSession { get; set; }
    public bool SessionStatus { get; set; }

    // Session creation options
    public string SessionType { get; set; } = "credit";
    public string? GameKey { get; set; }
    public string? Region { get; set; }
    public string? FriendlyName { get; set; }
    public string? Channel { get; set; }
}

class SavedSession
{
    public int SessionId { get; set; }
    public string? SessionType { get; set; }
    public string? StartedAt { get; set; }
    public string? GameKey { get; set; }
    public string? Region { get; set; }
    public string? FriendlyName { get; set; }
}

class AssertionException : Exception
{
    public AssertionException(string message) : base(message) { }
}
