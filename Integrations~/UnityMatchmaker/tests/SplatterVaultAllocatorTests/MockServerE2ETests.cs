using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Testing;
using Moq;
using Newtonsoft.Json.Linq;
using NUnit.Framework;
using SplatterVaultAllocatorModule;
using SplatterVaultAllocatorModule.Client;
using Unity.Services.CloudCode.Apis;
using Unity.Services.CloudCode.Apis.Matchmaker;
using Unity.Services.CloudCode.Core;
using MatchmakingResults = Unity.Services.CloudCode.Apis.Matchmaker.MatchmakingResults;

namespace SplatterVaultAllocatorTests;

/// <summary>
/// End-to-end tests of the allocator against the SDK's local API mock (Tools~/sdk-mock/server.mjs): the real
/// <see cref="SplatterVaultAllocator"/>, the real <see cref="SplatterVaultHttpClientFactory"/> and real HTTP to a mock
/// this fixture starts as a child process (<c>node server.mjs --port 0 --quiet --exit-on-stdin-close</c>) and stops at
/// the end (it also exits by itself when this test host dies: its stdin pipe closes). Only the Secret Manager is faked.
/// The mock's game-server sessions move on one step per poll (Active on the first, registered and ready on the second);
/// its /__mock controls set faults and read what the allocator did.
/// Skipped when node (SV_NODE, else node on the PATH) or the mock is not found, unless SV_E2E_REQUIRED=1 (CI), which
/// fails instead. Run only these: dotnet test --filter TestCategory=E2E.
/// </summary>
[TestFixture]
[Category("E2E")]
[NonParallelizable]
public class MockServerE2ETests
{
	private const string ApiKey = "sv_org_E2E_mock_key_never_log_51c2";

	private Process? _mock;
	private Thread? _stdoutReader;
	private Thread? _stderrReader;
	private readonly StringBuilder _mockErrors = new();
	private string _root = "";
	private string _gameKey = "";
	private HttpClient _control = null!;

	private readonly Mock<IGameApiClient> _gameClient = new();
	private readonly Mock<ISecretClient> _secrets = new();
	private readonly Mock<IExecutionContext> _context = new();
	private FakeLogger<SplatterVaultAllocator> _logger = new();
	private List<TimeSpan> _delays = new();

	// ── The mock process ──────────────────────────────────────────────

	[OneTimeSetUp]
	public async Task StartMock()
	{
		var server = FindMockServer();
		if (server == null)
			SkipOrFail("Tools~/sdk-mock/server.mjs was not found above the test assembly.");

		_gameKey = ReadTestGameKey(server!);

		var node = Environment.GetEnvironmentVariable("SV_NODE");
		var start = new ProcessStartInfo(string.IsNullOrWhiteSpace(node) ? "node" : node)
		{
			UseShellExecute = false,
			// The mock's stdin is a pipe this fixture holds open: closing it stops the mock (--exit-on-stdin-close), and
			// the operating system closes it if this test host is killed, so no mock outlives the run.
			RedirectStandardInput = true,
			RedirectStandardOutput = true,
			RedirectStandardError = true,
			CreateNoWindow = true,
		};
		start.ArgumentList.Add(server!);
		start.ArgumentList.Add("--port");
		start.ArgumentList.Add("0");
		start.ArgumentList.Add("--quiet");
		start.ArgumentList.Add("--exit-on-stdin-close");

		var listening = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
		try
		{
			_mock = Process.Start(start)!;
			// Dedicated readers (not the thread pool): the mock prints its address once, then stays quiet (--quiet), but
			// both pipes are drained until it exits so it can never block on a full pipe.
			var mock = _mock;
			_stderrReader = StartReader("mock stderr", () =>
			{
				string? line;
				while ((line = mock.StandardError.ReadLine()) != null)
					lock (_mockErrors) _mockErrors.AppendLine(line);
			});
			_stdoutReader = StartReader("mock stdout", () =>
			{
				string? line;
				while ((line = mock.StandardOutput.ReadLine()) != null)
				{
					var match = Regex.Match(line, @"listening on (http://127\.0\.0\.1:\d+)/rest");
					if (match.Success)
						listening.TrySetResult(match.Groups[1].Value);
				}
				// stdout ended: the mock exited. Let the stderr reader finish first, so the message has all of it.
				listening.TrySetException(new InvalidOperationException("the mock exited: " + MockErrors(waitForReaders: true)));
			});
		}
		catch (System.ComponentModel.Win32Exception e)
		{
			_mock = null;
			SkipOrFail($"node could not be started ({e.Message}). Install Node 18+ or set SV_NODE.");
		}

		var first = await Task.WhenAny(listening.Task, Task.Delay(TimeSpan.FromSeconds(20)));
		if (first != listening.Task)
			Assert.Fail($"The mock ({start.FileName} {server}) did not print its listening line within 20 s (exited: {_mock?.HasExited}). {MockErrors(waitForReaders: true)}");
		_root = await listening.Task;
		_control = new HttpClient { BaseAddress = new Uri(_root + "/__mock/"), Timeout = TimeSpan.FromSeconds(10) };

		var health = await Control(HttpMethod.Get, "health");
		Assert.That((string?)health["gameKey"], Is.EqualTo(_gameKey), "server.mjs TEST.gameKey is the game the mock serves");
		Assert.That((string?)health["version"], Is.Not.Null);
	}

	private static Thread StartReader(string name, Action read)
	{
		var thread = new Thread(() => read()) { IsBackground = true, Name = name };
		thread.Start();
		return thread;
	}

	/// <summary>
	/// What the mock wrote to stderr. <paramref name="waitForReaders"/>: first give the stderr reader (when called from
	/// elsewhere, both readers) a moment to drain what the mock wrote before it exited, so the text is complete.
	/// </summary>
	private string MockErrors(bool waitForReaders = false)
	{
		if (waitForReaders)
		{
			foreach (var reader in new[] { _stderrReader, _stdoutReader })
			{
				if (reader != null && reader != Thread.CurrentThread && reader.IsAlive)
					reader.Join(TimeSpan.FromSeconds(2));
			}
		}
		lock (_mockErrors) return _mockErrors.ToString();
	}

	[OneTimeTearDown]
	public void StopMock()
	{
		_control?.Dispose();
		var mock = _mock;
		_mock = null;
		if (mock == null)
			return;
		try
		{
			// The polite way first: closing its stdin makes the mock close its server and exit (--exit-on-stdin-close).
			try
			{
				mock.StandardInput.Close();
			}
			catch (Exception e) when (e is IOException or InvalidOperationException or ObjectDisposedException)
			{
				// The pipe is already gone (the mock exited).
			}
			if (!mock.WaitForExit(5000))
			{
				try
				{
					mock.Kill(entireProcessTree: true);
				}
				catch (InvalidOperationException)
				{
					// It exited meanwhile.
				}
				if (!mock.WaitForExit(5000))
					TestContext.Progress.WriteLine($"The SDK mock (pid {SafePid(mock)}) did not exit after it was killed.");
			}
			// The readers end at end of stream, once the mock is gone.
			_stdoutReader?.Join(TimeSpan.FromSeconds(2));
			_stderrReader?.Join(TimeSpan.FromSeconds(2));
		}
		catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
		{
			TestContext.Progress.WriteLine($"Stopping the SDK mock: {e.Message}");
		}
		finally
		{
			mock.Dispose();
		}
	}

	private static string SafePid(Process process)
	{
		try
		{
			return process.Id.ToString();
		}
		catch (InvalidOperationException)
		{
			return "?";
		}
	}

	[SetUp]
	public async Task SetUp()
	{
		SplatterVaultAllocator.ForgetKnownGames();
		_logger = new FakeLogger<SplatterVaultAllocator>();
		_delays = new List<TimeSpan>();
		_gameClient.Reset();
		_secrets.Reset();
		_gameClient.SetupGet(g => g.SecretManager).Returns(_secrets.Object);
		_secrets.Setup(s => s.GetSecret(_context.Object, SplatterVaultAllocator.ApiKeySecretName)).ReturnsAsync(new Secret(ApiKey));
		await Control(HttpMethod.Post, "reset");
	}

	[TearDown]
	public void NoKeyInTheLogs()
	{
		foreach (var record in _logger.Collector.GetSnapshot())
			Assert.That(record.Message + " " + record.Exception, Does.Not.Contain(ApiKey), "the API key never reaches a log");
	}

	private static void SkipOrFail(string why)
	{
		if (Environment.GetEnvironmentVariable("SV_E2E_REQUIRED") == "1")
			Assert.Fail(why + " (SV_E2E_REQUIRED=1)");
		Assert.Ignore(why + " Set SV_E2E_REQUIRED=1 to fail instead.");
	}

	/// <summary>Tools~/sdk-mock/server.mjs in the nearest folder above the test assembly that has one.</summary>
	private static string? FindMockServer()
	{
		for (var dir = new DirectoryInfo(TestContext.CurrentContext.TestDirectory); dir != null; dir = dir.Parent)
		{
			var candidate = Path.Combine(dir.FullName, "Tools~", "sdk-mock", "server.mjs");
			if (File.Exists(candidate))
				return candidate;
		}
		return null;
	}

	/// <summary>The test game's key, from the mock's own fixtures (export const TEST = Object.freeze({ ... gameKey: "..." })).</summary>
	private static string ReadTestGameKey(string server)
	{
		var text = File.ReadAllText(server);
		var block = Regex.Match(text, @"export const TEST = Object\.freeze\(\{(.*?)\}\);", RegexOptions.Singleline);
		Assert.That(block.Success, Is.True, "server.mjs has its TEST fixtures");
		var key = Regex.Match(block.Groups[1].Value, @"\bgameKey:\s*""([^""]+)""");
		Assert.That(key.Success, Is.True, "TEST has a gameKey");
		return key.Groups[1].Value;
	}

	// ── Helpers ───────────────────────────────────────────────────────

	private async Task<JObject> Control(HttpMethod method, string path, object? body = null)
	{
		using var request = new HttpRequestMessage(method, path);
		if (body != null)
			request.Content = new StringContent(JObject.FromObject(body).ToString(), Encoding.UTF8, "application/json");
		using var response = await _control.SendAsync(request);
		var text = await response.Content.ReadAsStringAsync();
		Assert.That(response.IsSuccessStatusCode, Is.True, $"mock control {method} {path}: {(int)response.StatusCode} {text}");
		return JObject.Parse(text);
	}

	private Task Fault(object fault) => Control(HttpMethod.Post, "fault", fault);

	private Task SessionDefaults(object settings) => Control(HttpMethod.Post, "sessions/config", settings);

	private async Task<List<JObject>> Sessions() =>
		(await Control(HttpMethod.Get, "sessions"))["sessions"]!.Children<JObject>().ToList();

	private async Task<JObject> Session(long id) => (await Sessions()).Single(s => (long)s["id"]! == id);

	/// <summary>The allocator's requests to the API, oldest first: "METHOD /path STATUS".</summary>
	private async Task<List<string>> Traffic()
	{
		var log = await Control(HttpMethod.Get, "requests");
		var requests = log["requests"]!.Children<JObject>().ToList();
		Assert.That(requests.All(r => (bool)r["headers"]!["xApiKey"]! && !(bool)r["headers"]!["authorization"]!), Is.True,
			"every request carried X-API-Key and no Authorization");
		return requests.Select(r => $"{r["method"]} {r["path"]} {r["status"]}").ToList();
	}

	private SplatterVaultAllocator Allocator(Action<SplatterVaultAllocatorConfig>? edit = null)
	{
		var config = new SplatterVaultAllocatorConfig
		{
			ApiBaseUrl = _root + "/rest",
			GameKey = _gameKey,
			DefaultArea = "us-east",
		};
		edit?.Invoke(config);
		return new SplatterVaultAllocator(_gameClient.Object, new SplatterVaultHttpClientFactory(), config, _logger)
		{
			// Real waits (a Retry-After of 1 s waits 1 s), recorded.
			Delay = (wait, token) =>
			{
				lock (_delays) _delays.Add(wait);
				return Task.Delay(wait, token);
			},
		};
	}

	private static AllocateRequest MakeAllocate(string matchId, Dictionary<string, object>? properties = null) =>
		new(matchId, new MatchmakingResults(null, matchId, "poolId", "poolName", "queueName", properties ?? new Dictionary<string, object>()));

	private static PollRequest MakePoll(string matchId, AllocateResponse allocation, DateTimeOffset? createdAt = null) =>
		new(matchId, allocation.AllocationData!, createdAt ?? DateTimeOffset.UtcNow);

	private async Task<(AllocateResponse Allocation, long SessionId)> AllocateAsync(SplatterVaultAllocator allocator, string matchId,
		Dictionary<string, object>? properties = null)
	{
		var allocation = await allocator.Allocate(_context.Object, MakeAllocate(matchId, properties));
		Assert.That(allocation.Status, Is.EqualTo(AllocateStatus.Created), allocation.Message);
		var id = (long)allocation.AllocationData!["sessionId"];
		Assert.That(id, Is.GreaterThan(0));
		return (allocation, id);
	}

	// ── Allocate + Poll ───────────────────────────────────────────────

	[Test]
	public async Task HappyPathAllocatesThenPollsToAnAssignment()
	{
		var allocator = Allocator(c =>
		{
			c.MatchIdArgument = "-matchId";
			c.ExtraArguments = new Dictionary<string, string> { { "-mode", "ranked" } };
		});
		var players = new Dictionary<string, object>
		{
			{ "Players", JArray.Parse("""[{"Id":"p1","CustomData":{"player_ip":"203.0.113.5"}},{"Id":"p2","CustomData":{"player_ip":"203.0.113.6"}}]""") },
		};

		var (allocation, id) = await AllocateAsync(allocator, "e2e-happy", players);
		Assert.That(allocation.AllocationData!["region"], Is.EqualTo("us-east"));
		Assert.That(allocation.AllocationData!["gameKey"], Is.EqualTo(_gameKey));

		var session = await Session(id);
		Assert.That((string?)session["status"], Is.EqualTo("Pending"));
		Assert.That((string?)session["region"], Is.EqualTo("NYC3"), "an area: its first region");
		Assert.That((string?)session["requestedArea"], Is.EqualTo("us-east"));
		var sent = (JObject)session["request"]!;
		Assert.That((string?)sent["gameTypeConfigKey"], Is.EqualTo(_gameKey));
		Assert.That((string?)sent["region"], Is.EqualTo("us-east"));
		Assert.That((string?)sent["friendlyName"], Is.EqualTo("mm-e2e-happy"));
		Assert.That(sent["playerIps"]!.Values<string>(), Is.EqualTo(new[] { "203.0.113.5", "203.0.113.6" }));
		Assert.That((string?)sent["environmentVariables"]!["-matchId"], Is.EqualTo("e2e-happy"));
		Assert.That((string?)sent["environmentVariables"]!["-mode"], Is.EqualTo("ranked"));
		Assert.That((int?)sent["idleTimeoutMinutes"], Is.EqualTo(15));
		Assert.That((bool?)sent["autoDestroyOnProcessExit"], Is.True);

		var first = await allocator.Poll(_context.Object, MakePoll("e2e-happy", allocation));
		Assert.That(first.Status, Is.EqualTo(PollStatus.Pending), first.Message);
		Assert.That((string?)(await Session(id))["status"], Is.EqualTo("Active"), "first poll: Active, not ready yet");

		var second = await allocator.Poll(_context.Object, MakePoll("e2e-happy", allocation));
		Assert.That(second.Status, Is.EqualTo(PollStatus.Allocated), second.Message);
		session = await Session(id);
		var ip = (string)session["slaveIp"]!;
		Assert.That(ip, Does.StartWith("203.0.113."));
		Assert.That(second.AssignmentData!.Type, Is.EqualTo(AssignmentType.IpPort));
		Assert.That(second.AssignmentData.Ip, Is.EqualTo(ip));
		Assert.That(second.AssignmentData.Port, Is.EqualTo(8100));
		var data = second.AssignmentData.CustomData!;
		Assert.That(data["sessionId"], Is.EqualTo(id));
		Assert.That(data["host"], Is.EqualTo(ip));
		Assert.That(data["code"], Is.EqualTo("MK" + id));
		Assert.That(data["password"], Is.EqualTo("MK" + id), "the API's connection.password is the session code");
		Assert.That(data["port_game"], Is.EqualTo(8100));
		Assert.That(data.Keys, Is.EquivalentTo(new[] { "sessionId", "host", "code", "password", "port_game" }), "no url for this game");

		Assert.That(await Traffic(), Is.EqualTo(new[]
		{
			"GET /rest/credits/sessions 200",
			"POST /rest/credits/sessions 201",
			$"GET /rest/game-sessions/{id} 200",
			$"GET /rest/game-sessions/{id} 200",
		}), "a look-up, the create, two polls");
	}

	[Test]
	public async Task ASecondAllocateForTheSameMatchTakesTheSameSession()
	{
		var allocator = Allocator();
		var (_, id) = await AllocateAsync(allocator, "e2e-twice");
		SplatterVaultAllocator.ForgetKnownGames(); // as a fresh Cloud Code instance would

		var (_, again) = await AllocateAsync(allocator, "e2e-twice");

		Assert.That(again, Is.EqualTo(id));
		Assert.That(await Sessions(), Has.Count.EqualTo(1), "no second server");
		Assert.That((await Traffic()).Count(t => t.StartsWith("POST ")), Is.EqualTo(1), "one create only");
	}

	[Test]
	public async Task ALostCreateAnswerIsFoundByTheList()
	{
		await Fault(new { match = "/credits/sessions", method = "POST", drop = true, after = true });

		var (_, id) = await AllocateAsync(Allocator(), "e2e-lost");

		var sessions = await Sessions();
		Assert.That(sessions, Has.Count.EqualTo(1), "the create went through once; it was never sent again");
		Assert.That((long)sessions[0]["id"]!, Is.EqualTo(id));
		Assert.That(_delays, Is.EqualTo(new[] { TimeSpan.FromSeconds(1) }), "waited a moment before looking");
		Assert.That(await Traffic(), Is.EqualTo(new[]
		{
			"GET /rest/credits/sessions 200",
			"POST /rest/credits/sessions dropped-after",
			"GET /rest/credits/sessions 200",
		}));
	}

	[Test]
	public async Task A429IsRetriedOnceAfterRetryAfter()
	{
		await Fault(new { match = "/credits/sessions", method = "POST", status = 429, retryAfter = 1, code = "api_key_rate_limit" });

		var (_, id) = await AllocateAsync(Allocator(), "e2e-429");

		Assert.That(_delays, Is.EqualTo(new[] { TimeSpan.FromSeconds(1) }), "waited the Retry-After");
		Assert.That(await Sessions(), Has.Count.EqualTo(1));
		Assert.That((long)(await Sessions())[0]["id"]!, Is.EqualTo(id));
		Assert.That((await Traffic()).Where(t => t.StartsWith("POST ")), Is.EqualTo(new[]
		{
			"POST /rest/credits/sessions 429",
			"POST /rest/credits/sessions 201",
		}));
		Assert.That(_logger.Collector.GetSnapshot().Any(r => r.Message.Contains("asking once more")), Is.True);
	}

	[Test]
	public async Task AConcurrency429WithoutRetryAfterIsRetriedAfterTheDefaultWait()
	{
		// A 429 that says no Retry-After (a proxy's, or a client of the API's no-header path): the allocator waits its own
		// default (1 s) and asks once more, within the invocation's budget.
		await Fault(new
		{
			match = "/credits/sessions", method = "POST", status = 429, code = "api_key_concurrency_limit", retryAfter = (int?)null,
			message = "This API key already has 1 server running or starting, its limit of 1. Stop one, or raise the key's limit.",
		});

		var (_, id) = await AllocateAsync(Allocator(), "e2e-429-bare");

		Assert.That(_delays, Is.EqualTo(new[] { TimeSpan.FromSeconds(1) }), "no Retry-After: the default wait");
		Assert.That((long)(await Sessions()).Single()["id"]!, Is.EqualTo(id));
		Assert.That((await Traffic()).Where(t => t.StartsWith("POST ")), Is.EqualTo(new[]
		{
			"POST /rest/credits/sessions 429",
			"POST /rest/credits/sessions 201",
		}));
		Assert.That(_logger.Collector.GetSnapshot().Any(r => r.Message.Contains("asking once more in 1 s")), Is.True);
	}

	[Test]
	public async Task AConcurrency429WithTheApisRetryAfterIsAnErrorWithoutAWait()
	{
		// As the API answers it: a concurrency refusal carries Retry-After 30, more than an invocation has left, so the
		// allocator does not wait and tells why.
		await Fault(new { match = "/credits/sessions", method = "POST", status = 429, code = "api_key_concurrency_limit" });

		var allocation = await Allocator().Allocate(_context.Object, MakeAllocate("e2e-429-busy"));

		Assert.That(allocation.Status, Is.EqualTo(AllocateStatus.Error));
		Assert.That(allocation.Message, Does.Contain("SplatterVault asked to wait 30 s, longer than this call had left."));
		Assert.That(_delays, Is.Empty, "no wait");
		Assert.That(await Sessions(), Is.Empty, "no server was started");
		Assert.That((await Traffic()).Count(t => t.StartsWith("POST ")), Is.EqualTo(1), "asked once");
	}

	[Test]
	public async Task Two503sAreAnError()
	{
		await Fault(new { match = "/credits/sessions", method = "POST", status = 503, times = 2, message = "Down for maintenance." });

		var allocation = await Allocator().Allocate(_context.Object, MakeAllocate("e2e-503"));

		Assert.That(allocation.Status, Is.EqualTo(AllocateStatus.Error));
		Assert.That(allocation.Message, Does.Contain("SplatterVault 503: Down for maintenance."));
		Assert.That(allocation.Message, Does.Contain("refused twice"));
		Assert.That(await Sessions(), Is.Empty, "no server was started");
		Assert.That((await Traffic()).Count(t => t == "POST /rest/credits/sessions 503"), Is.EqualTo(2));
	}

	[Test]
	public async Task NeverActivePastTheDeadlineDeletesThePendingSession()
	{
		await SessionDefaults(new { activeAfterPolls = (int?)null });
		var allocator = Allocator();
		var (allocation, id) = await AllocateAsync(allocator, "e2e-never-active");

		var poll = await allocator.Poll(_context.Object, MakePoll("e2e-never-active", allocation, DateTimeOffset.UtcNow.AddSeconds(-301)));

		Assert.That(poll.Status, Is.EqualTo(PollStatus.Error));
		Assert.That(poll.Message, Does.Contain("was not ready within 300 s").And.Contain("deleted while still starting"));
		var session = await Session(id);
		Assert.That((string?)session["status"], Is.EqualTo("Not Active"));
		Assert.That((await Traffic()).Last(), Is.EqualTo($"DELETE /rest/subscriptions/sessions/{id} 200"));
	}

	[Test]
	public async Task NeverReadyPastTheDeadlineStopsTheActiveSession()
	{
		await SessionDefaults(new { readyAfterPolls = (int?)null });
		var allocator = Allocator();
		var (allocation, id) = await AllocateAsync(allocator, "e2e-never-ready");

		var early = await allocator.Poll(_context.Object, MakePoll("e2e-never-ready", allocation));
		Assert.That(early.Status, Is.EqualTo(PollStatus.Pending));
		var late = await allocator.Poll(_context.Object, MakePoll("e2e-never-ready", allocation, DateTimeOffset.UtcNow.AddSeconds(-301)));

		Assert.That(late.Status, Is.EqualTo(PollStatus.Error));
		Assert.That(late.Message, Does.Contain("was not ready within 300 s").And.Contain("it was stopped."));
		var session = await Session(id);
		Assert.That((string?)session["status"], Is.EqualTo("Not Active"));
		Assert.That((string?)session["stopReason"], Is.EqualTo("USER_REQUESTED"));
		Assert.That((await Traffic()).Last(), Is.EqualTo($"POST /rest/credits/sessions/{id}/stop 200"));
	}

	[Test]
	public async Task RequireSecureUrlWaitsForTheWssAddress()
	{
		var allocator = Allocator(c => c.RequireSecureUrl = true);
		var (allocation, id) = await AllocateAsync(allocator, "e2e-wss");

		Assert.That((await allocator.Poll(_context.Object, MakePoll("e2e-wss", allocation))).Status, Is.EqualTo(PollStatus.Pending), "Active");
		Assert.That((await allocator.Poll(_context.Object, MakePoll("e2e-wss", allocation))).Status, Is.EqualTo(PollStatus.Pending), "ready, no url yet");
		Assert.That((bool?)(await Session(id))["ready"], Is.True);

		await Control(HttpMethod.Post, "sessions/set", new { id, browserUrl = true });
		var poll = await allocator.Poll(_context.Object, MakePoll("e2e-wss", allocation));

		Assert.That(poll.Status, Is.EqualTo(PollStatus.Allocated), poll.Message);
		var ip = (string)(await Session(id))["slaveIp"]!;
		Assert.That(poll.AssignmentData!.CustomData!["url"], Is.EqualTo($"wss://{ip}:8100"));
	}

	[TestCase(true, TestName = "E2E: a host name with PreferIpAddress hands out the IP")]
	[TestCase(false, TestName = "E2E: a host name without PreferIpAddress hands out the host name")]
	public async Task AHostNameConnection(bool preferIp)
	{
		await SessionDefaults(new { host = "hostname", readyAfterPolls = 1 });
		var allocator = Allocator(c => c.PreferIpAddress = preferIp);
		var (allocation, id) = await AllocateAsync(allocator, "e2e-host");

		var poll = await allocator.Poll(_context.Object, MakePoll("e2e-host", allocation));

		Assert.That(poll.Status, Is.EqualTo(PollStatus.Allocated), poll.Message);
		var session = await Session(id);
		var hostName = (string)session["connection"]!["host"]!;
		Assert.That(hostName, Is.EqualTo($"s{id}.sessions.sv-mock.test"));
		Assert.That(poll.AssignmentData!.Ip, Is.EqualTo(preferIp ? (string)session["slaveIp"]! : hostName));
		Assert.That(poll.AssignmentData.CustomData!["host"], Is.EqualTo(hostName));
	}

	[Test]
	public async Task AnApiWithoutTheReadyFieldNeedsTheFallback()
	{
		await SessionDefaults(new { readyField = false, readyAfterPolls = (int?)null });
		var (allocation, _) = await AllocateAsync(Allocator(), "e2e-no-ready");

		Assert.That((await Allocator().Poll(_context.Object, MakePoll("e2e-no-ready", allocation))).Status, Is.EqualTo(PollStatus.Pending),
			"no ready field, fallback off: never handed out");
		var poll = await Allocator(c => c.AllowReadyDeadlineFallback = true).Poll(_context.Object, MakePoll("e2e-no-ready", allocation));
		Assert.That(poll.Status, Is.EqualTo(PollStatus.Allocated), "fallback on: Active is enough");
	}

	[Test]
	public async Task AReadyFalseSessionPastItsDeadlineNeedsTheFallback()
	{
		// The realistic case: the API sends ready (false: the game never said so) and readyDeadlineAt, null until the server
		// registers and then registration + 300 s. Only the fallback hands such a server out, and only past the deadline.
		await SessionDefaults(new { readyAfterPolls = (int?)null });
		var (allocation, id) = await AllocateAsync(Allocator(), "e2e-deadline");
		var withFallback = Allocator(c => c.AllowReadyDeadlineFallback = true);

		Assert.That((await withFallback.Poll(_context.Object, MakePoll("e2e-deadline", allocation))).Status, Is.EqualTo(PollStatus.Pending),
			"Active, not registered: no deadline yet, so not even the fallback hands it out");
		var booting = await Session(id);
		Assert.That((string?)booting["status"], Is.EqualTo("Active"));
		Assert.That(booting["readyDeadlineAt"]!.Type, Is.EqualTo(JTokenType.Null), "Active before it registered: readyDeadlineAt null");

		Assert.That((await withFallback.Poll(_context.Object, MakePoll("e2e-deadline", allocation))).Status, Is.EqualTo(PollStatus.Pending),
			"registered, deadline 300 s ahead: still waiting");
		var registered = await Session(id);
		Assert.That((bool?)registered["ready"], Is.False);
		Assert.That((DateTimeOffset)registered["readyDeadlineAt"]!, Is.GreaterThan(DateTimeOffset.UtcNow));

		var passed = await Control(HttpMethod.Post, "sessions/set", new { id, deadlinePassed = true });
		Assert.That((DateTimeOffset)passed["session"]!["readyDeadlineAt"]!, Is.LessThan(DateTimeOffset.UtcNow));

		var strict = await Allocator().Poll(_context.Object, MakePoll("e2e-deadline", allocation));
		Assert.That(strict.Status, Is.EqualTo(PollStatus.Pending), "ready false, fallback off: never handed out, even past the deadline");
		var poll = await withFallback.Poll(_context.Object, MakePoll("e2e-deadline", allocation));
		Assert.That(poll.Status, Is.EqualTo(PollStatus.Allocated), poll.Message);
		Assert.That(poll.AssignmentData!.Ip, Is.EqualTo((string)(await Session(id))["slaveIp"]!));
		Assert.That((bool?)(await Session(id))["ready"], Is.False, "handed out by the deadline, not by ready");
	}

	[Test]
	public async Task ASessionThatEndsBeforeItIsReadyIsAnError()
	{
		await SessionDefaults(new { endAfterPolls = 1, stopReason = "GAME_CRASH" });
		var allocator = Allocator();
		var (allocation, id) = await AllocateAsync(allocator, "e2e-ended");

		var poll = await allocator.Poll(_context.Object, MakePoll("e2e-ended", allocation));

		Assert.That(poll.Status, Is.EqualTo(PollStatus.Error));
		Assert.That(poll.Message, Is.EqualTo($"SplatterVault session {id} ended before it was ready (stop reason: GAME_CRASH)."));
		Assert.That((await Traffic()).Count(t => t.StartsWith("POST /rest/credits/sessions/") || t.StartsWith("DELETE ")), Is.Zero,
			"an ended session needs no clean-up");
	}
}
