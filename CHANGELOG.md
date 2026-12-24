# Changelog

All notable changes to this package will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

## [4.3.0] - 2026-12-24

Tested on Unity 2021.3 (editor, and a Windows Mono player with stripping on High): 36 of 36 voice calls, and the package's unit tests on .NET 8. Not tested: IL2CPP, the Dedicated Server build target, other Unity versions. Two unit tests that are not about voice differ under Unity's Mono (see CLAUDE.md).

### Added
- `client.StudioVoice` (voice chat from your backend, the Node SDK's `sv.voice`): Today players can join voice only from Unity games on Meta Quest (the voice package `com.splattervault.sdk.voice` is a pilot); there is no PC, phone, browser or Unreal player client yet. The server calls work for every game. `GrantAsync` hands voice keys to a live session's players (one result per player; a refused player such as `spectators_full` comes back with `ok` false and does not fail the others), then `RevokeAsync`, `MuteAsync`, `UnmuteAsync`, `KickAsync`, `UpdateAsync` (team, observer, channel rights; `clearTeam` and `clearChannels` send JSON null) and `BatchAsync` (1 to 64 ops; a refused op is an entry in `results`, not an exception) change them while the match runs. Each takes `orgId` or falls back to `OrganizationId`. A `participantId` must be 16 lowercase hex characters, `sessionId` 1 or more and a batch 1 to 64 ops, or the call throws `ArgumentException` before sending. Mute, unmute and update are sent again after a failure that may pass; grant, revoke, kick and batch never are (`IsOutcomeUnknown`, also for a 2xx that is not JSON and for a cancel while the call was out). Server builds, the editor and `SPLATTERVAULT_STUDIO` only. New `Voice Server` sample.
- A voice grant's `scopes` are stored with the grant and limit the player for its whole life (every token and live update): null or empty is every room the game allows, a live `channels` only works inside them (`no_voice_channels` when nothing is left) and `clearChannels` goes back to them.
- A voice grant needs each player's `devicePublicKey` (made by the player's own client) with default voice settings; `spectator = true` is a place that hears the match and talks only in the spectators' room; browser voice (`platform = "web"`) is not available yet. An empty or wrong-shaped 2xx answer of a voice call is `invalid_response` with `IsOutcomeUnknown`; an empty `scopes` list of a mute or unmute is sent as given (the API refuses it); a grant's empty `scopes` is every room the game allows.
- `Tools~/sdk-mock` 0.5.0 (voice grant and live-change routes) with the matching `studio-api.json`.

### Changed
- Every route: the refusal code is read from `errors[0].code` of the platform error body (`SvApiException.ErrorCode`, such as `participant_not_found` or `too_many_ops` on the voice routes) when the body has no `error` of its own. The session routes' organization-key limits (`api_key_game_not_allowed`, `api_key_rate_limit`) now give their `ErrorCode` where it used to be null.

## [4.2.1] - 2026-12-20

### Fixed
- Unity Matchmaker module: `AllowReadyDeadlineFallback` could never fire. The ready deadline is set when the server is up (+300 s, +600 s with browser TLS), so it always fell after Poll gave up at `MaxAllocationSeconds`. With the fallback on, Poll now keeps waiting for a server that is up until 15 s past its deadline (at most 15 minutes past `MaxAllocationSeconds`), then cleans up as before. Matchmaker stops polling at the ticket timeout, so set the pool's ticket `timeoutSeconds` to about 420 (720 for browser-TLS games) when the fallback is on. Off (the default): unchanged.

## [4.2.0] - 2026-12-20

### Added
- `PlayerAreaInfo.vpn` (`POST /regions/player-areas`, `GetPlayerAreasAsync` / `GetPlayerAreaAsync`): true when the address belongs to a network on SplatterVault's list of VPN providers, hosting and cloud networks and some Tor networks. It is a hint, not proof: some home and business connections on those networks answer true, false only means the network is not on the list or the address cannot be checked, and the list may change; do not block or kick a player on it alone. It is reported on its own, whatever `located` says. A player on a VPN is placed by the VPN's exit, so their area may not be where they are. Send each player's own address, never a proxy's, relay's or load balancer's. False from an older API.

## [4.1.0] - 2026-12-19

The Unity Matchmaker module ran end to end against a real Unity Matchmaker queue (Cloud Code hosting) before this release.

### Added
- Unity Matchmaker integration: `Integrations~/UnityMatchmaker`, a Cloud Code module (`SplatterVaultAllocator`) written in the format of Unity's matchmaker-hosting-providers repository, with its NUnit tests. Unity Matchmaker (your own UGS matchmaker) asks SplatterVault for a server for each match. Guide: [UNITY_MATCHMAKER_INTEGRATION.md](UNITY_MATCHMAKER_INTEGRATION.md). The module needs nothing in `Runtime/` or `Core/`, and Unity does not import the folder.
  - **Allocate** starts a credit session. The area comes from the QoS region, then the pool, then a default (map keys ignore case). Up to 32 player IPs come from ticket `CustomData`, repeats kept. A match without player IPs logs that SplatterVault places it from Cloud Code's own address.
  - **No second server for one match:** Allocate first looks for an open session it already started for the match (by name and game) and uses it. A create whose answer was lost (timeout, network error, 500/502/504, an unreadable answer) is never sent again: the module waits about a second and finds the session by name.
  - **Refusals:** a create refused with 408, 429 or 503 is sent once more, after `Retry-After` when that fits.
  - **Poll** hands out a server only when it is Active, its game said it is ready (`ready == true`, from its Ready Pattern), and it has a host and a port. The assignment is `IpPort(ip, port, { sessionId, host, url?, code?, password?, port_<id>... })`, with the server's IP when the host is a host name.
  - **Clean-up:** past `MaxAllocationSeconds`, an Active session is stopped and a session still starting is deleted, best effort.
  - **Limits:** all calls of one invocation share a 12-second budget, and the secret read gets at most 3 seconds.
  - **Safety:** `ApiBaseUrl` must be https (http only for localhost). The API key is removed from any API text before it is cut, and never reaches a message or a log.
  - **New settings:** `AllowReadyDeadlineFallback` (off), `PreferIpAddress` (on) and `RequireSecureUrl` (off, for browser games).
  - **Key:** the organization API key stays in the UGS Secret Manager (`SPLATTERVAULT_API_KEY`) and needs only Create sessions and Stop own sessions.
- `DeletePendingSessionAsync(sessionId)` (`DELETE /subscriptions/sessions/{sessionId}`, `sessions.deletePending`): deletes a session that has not started yet, status Pending or Scheduled, of any type (credit sessions included). The stop calls refuse such a session with 400 "Can only stop active sessions"; after this one the session ends Not Active and SplatterVault releases its server (nothing ran for a Scheduled session, for which `CancelSessionScheduleAsync` is the alternative). Returns the new `DeleteSessionResult` (`message`, `session`, kept by `link.xml`). Fails with 400 "Can only delete pending or scheduled sessions" once the session is no longer Pending or Scheduled (read it: Active, stop it; Not Active, it already ended, for example an earlier delete whose answer was lost), 403 and 404. An organization key needs Stop own sessions (`org:stop_own_sessions`, its own sessions) or Stop sessions (`org:stop_sessions`). Never sent again by the client, like a stop, and given at least 60 s like one: after an unknown outcome `SvApiException.IsOutcomeUnknown` is true. Not behind the studio compile guard, like the stop calls.
- `ServerSizeInfo.listCreditsPerMinute` and `ServerSizeInfo.discountPercent` (`float?`): for a server an organization pays for, the size's rate before the organization's discount on the game and that discount in percent; null when no organization pays. `creditsPerMinute` stays the rate the payer is billed (after the discount).

## [4.0.0] - 2026-12-16

First stable 4.0 release. It contains everything from 4.0.0-preview.1 through 4.0.0-preview.9 (see those entries below); nothing else changed. Install with `https://github.com/splattervault/unity-sdk.git#v4.0.0`; the `main` branch now carries the 4.x line.

### Upgrading from 3.x

Game clients that never call the player services (`SvPlayers`) need only the first two groups below. Details are in the linked preview entries.

**Compile guards and defines**
- The six player-server methods (`StartPlayerConnectAsync`, `ExchangePlayerConnectAsync`, `GetPlayerConnectionAsync`, `StartPlayerServerAsync`, `ListPlayerServersAsync`, `StopPlayerServerAsync`) compile only under `UNITY_SERVER`, `UNITY_EDITOR` or the define `SPLATTERVAULT_STUDIO`. Move those calls to a server or backend, or add the define. The guard shows only when the player is built: the Editor compiles the call fine ([preview.9](#400-preview9---2026-12-14)).
- Platform sign-in sample code compiles only with `SV_META_PLATFORM`, or `STEAMWORKS_NET` / `SV_STEAMWORKS` ([preview.1](#400-preview1---2026-11-15)).

**Key placement and environment variable name**
- The API key belongs on an always-on server, your own backend or editor tools: never on a match room or in a game client. Use one least-privilege key per purpose ([preview.9](#400-preview9---2026-12-14)).
- Read the key from `SPLATTERVAULT_API_KEY`. Do not use `SV_*` names: always-on servers refuse them and reserve `SV_API_KEY`, and container hosts drop them. Re-imported samples read `SPLATTERVAULT_API_KEY`, so set it where they run.
- `new SplatterVaultClient(...)` now throws `ArgumentException` for a key with a line break, tab, other control character or non-ASCII character (before, every call failed).

**Removed, renamed or obsolete APIs**
- `GameSession.GetServerPort()` is obsolete (a warning) and now returns `GetJoinPort() ?? 8100`. Use `GetJoinPort()` and handle null ([preview.2](#400-preview2---2026-11-16)).
- `MSTServerInfo.port` is now `int?` (null while the port is unknown, was 8100), and `MSTServerInfo.GetConnectionAddress()` / `GetConnectionString()` return null until the host and port are known. Add null handling.
- `Tests~/SplatterVault.Tests` (the old integration harness) is deprecated and is to be deleted; use `Tests~/SplatterVault.Core.Tests` ([preview.9](#400-preview9---2026-12-14)).

**Errors and exceptions**
- A refused request throws `SvApiException` (a subclass of `Exception`) instead of a plain `Exception`; `catch (Exception)` still works, `Status` and `ErrorCode` are new ([preview.8](#400-preview8---2026-12-13)).
- A redirect throws `SvApiException` `redirect_not_followed` and a 2xx that is not JSON throws `invalid_response` (was `JsonReaderException`). Redirects are never followed now (3xx is an error), so the API key is never sent elsewhere ([preview.1](#400-preview1---2026-11-15), [preview.9](#400-preview9---2026-12-14)).
- Network failures carry `ErrorCode` `network_error` or `timeout`; a change answered with no answer, 500, 502, 504 or a non-JSON 2xx sets `IsOutcomeUnknown`. Do not blindly repeat those writes; read state first.
- Error text for non-JSON error answers is `"API Error: HTTP <status>"`, and the rate limiter's answer gives `ErrorCode` null with its sentence as the message; a platform ban has `ErrorCode` `banned`. Update any code that matches on message text.
- Null requests to `CreateCreditSessionAsync` / `CreateSubscriptionSessionAsync` throw `ArgumentNullException`; `GetConfigurableArgsAsync` refuses an empty, `"."` or `".."` game key (`ArgumentException`).

**Timeouts and retries**
- Every call now has a timeout: 30 s, and 60 s for create, stop, claim and player-server start/stop. It throws `SvApiException` `timeout`. Raise `SvClientOptions.Timeout` if you need longer.
- Reads are retried (up to 3 sends, pauses 0.5 s doubling to 8 s; `Retry-After` up to 10 s honoured); writes are not. `WaitForServerReady` / `CreateAndWaitForMSTServer` reads now follow the same rules, so a lasting outage throws sooner and one read can overshoot `maxWaitSeconds` by up to about 95 s. `WaitUntilReadyAsync` is the documented way to wait ([preview.9](#400-preview9---2026-12-14)).

**Join port (`GetJoinPort`)**
- Players join on `GetJoinHost()` / `GetJoinPort()` (from `GameSession.connection`), not `slaveIp` / `slavePort`: for a fixed-port game (Minecraft, Valheim) `slavePort` is not the port players use. `GetJoinPort()` is null until the port is known; read the session again a little later ([preview.2](#400-preview2---2026-11-16)).
- For browser players use the new `connection.url` (`GetBrowserUrl()`), which needs a TCP or Both join port ([preview.3](#400-preview3---2026-12-06)).

**Source-compatibility exceptions**
- A method group converted to an old delegate type (such as `Func<int, Action<GameSession>, Action<string>, Task<GameSession>> get = client.GetSessionAsync;`) no longer compiles: use a lambda. A `default` literal where a new overload also fits (such as `GetSessionAsync(id, default)`) is ambiguous: pass an explicit typed argument (`onSuccess: null`).
- Every public method gained a trailing `CancellationToken`: ordinary calls compile unchanged, but a precompiled plugin built against 3.x must be recompiled ([preview.9](#400-preview9---2026-12-14)).

**Other behaviour changes**
- Legacy calls serialize with their own settings: a game-wide `JsonConvert.DefaultSettings` (naming strategy, converters, `TypeNameHandling`) no longer affects them.
- Empty `serverName`, `mode`, `matchSize`, `streamUrl` and an empty `shareTargets` are no longer sent; creating a session no longer writes the organization id into your request object.
- The options constructor's `BaseUrl` refuses a user name, password, query or fragment.
- WebGL builds cannot call the API: each call fails at once with `network_error`. The player services throw `PlatformNotSupportedException` on WebGL.
- IL2CPP: nothing to copy; the package hands its `link.xml` to the linker. Remove your own copy if you had made one ([preview.1](#400-preview1---2026-11-15)).
- Region enums gained values (`VSAO`, `VMEX`, `VSCL`, appended; saved values unchanged); a session's `region` can be an area such as `us-east` ([preview.3](#400-preview3---2026-12-06), [preview.6](#400-preview6---2026-12-09)).

### Known limits
- Mirror SimpleWebTransport and FishNet Bayou cannot serve the platform's EC (P-256) certificates on Unity's Mono, so they cannot be used for browser TLS.
- Native Unity Transport clients cannot verify IP-only certificates (`AuthenticationFailure`): native clients should join over UDP or plain, not `wss://`.
- Netcode for GameObjects and IL2CPP server builds are not tested with browser TLS.
- WebGL builds cannot call the API (the API is for servers and tools); hand WebGL clients their address from your backend.

## [4.0.0-preview.9] - 2026-12-14

**Parity with the Node SDK 0.8.0.** The server and tools client now has the same calls, sender, retries, errors, studio services and helpers as the Node SDK. Existing calls keep their names, defaults and results; the behavior changes are listed below. Studio calls need an organization key and belong on an always-on server, your own backend or editor tools, never on a match room or in a game client.

### Added
- **A shared sender** for the server and tools client: `SvClientOptions` (`BaseUrl`, `Timeout`, `Retry`, `Transport`, `DangerouslyAllowInsecureHttp`), `new SplatterVaultClient(apiKey, SvClientOptions, organizationId = null)` and `SplatterVaultClient.CreateAsync(apiKey, SvClientOptions, CancellationToken)`. Every call that sends a request, old and new, takes an optional `CancellationToken` as its last parameter (`InitializeAsync` too; the pager factories `HistoryPagesAsync` and `ErasedPlayerPagesAsync` send nothing, their `NextAsync` takes it). `SvApiException` also carries `OperationId`, `Method`, `Path`, `RequestId`, `Attempts` and `RetryAfter`, with the new codes `redirect_not_followed` and `aborted`.
- **Studio services** (`UNITY_SERVER`, `UNITY_EDITOR` or `SPLATTERVAULT_STUDIO` only): `client.StudioPlayers` (`SignInAsync`, `ImportAsync`, `EraseAsync`), `client.StudioData` (`ResolveAsync`, `GetAsync`, `UpdateAsync`, `ClearAsync`, `GetManyAsync`, `WriteManyAsync`, `GetGameDataAsync`, `UpdateGameDataAsync`, `ImportAsync`, `ListErasedPlayersAsync`, `ErasedPlayerPagesAsync`) and `client.StudioStore` (`GetCatalogAsync`, `GetPlayerAsync`, `GetHistoryAsync`, `HistoryPagesAsync`, `GrantAsync`, `ConsumeAsync`, `PurchaseAsync`, `UpdateItemAsync`, `ReverseAsync`, `SyncMetaPurchasesAsync`, `ImportCatalogAsync`, `ImportHoldingsAsync`), with their request and answer models (a player named by another system's id is a `StudioPlayerRef`, not `PlayerRef`, so it cannot clash with Photon Fusion/Quantum's `PlayerRef`). A data write is sent again only when every op carries `ifVersion`; a store change takes an optional `idempotencyKey` (one key, reused on every retry).
- `WaitUntilReadyAsync(sessionId, WaitUntilReadyOptions)`: the Node SDK's `waitUntilReady` (5 minute default, pauses from 2 s growing to 10 s, waits for the game's ready signal, optional `WaitForConnection` and `RequireSecureUrl`, fails at once on a refusal that cannot pass), throwing `SessionWaitException` (`session_ended`, `wait_timeout`). It is the documented way to wait. `SessionConnectionInfo.GetBrowserUrl()`.
- `VerifyPlayerTokenAsync(token, gameId | gameIds)` and the engine-free `PlayerTokenVerifier` (`PlayerTokenClaims`, `PlayerTokenException`): checks a player token on the server with SplatterVault's public keys, no API key, offline Ed25519 in plain C#. `Runtime/link.xml` keeps `SHA512Managed` so IL2CPP stripping cannot make every token fail.
- Game server helpers (no Unity, no key): `SessionEnvironment.Read()`, `GameServerTls.Load/TryLoad/GetFiles` (PEM text of the certificate and key from `SV_TLS_CERT_FILE` and `SV_TLS_KEY_FILE`, checked as a pair) and `GameServerTlsWatcher` (reports a renewed pair once, never a half-renewed one).
- Browser-TLS test results (docs): Unity Transport 2.x is tested with the platform's certificate (Unity 2022.3.55f1, `com.unity.transport` 2.4.0, Linux dedicated-server player on Mono, `WebSocketNetworkInterface`, `WithSecureServerParameters` string overloads; PKCS#8 and SEC1 keys load; TLS 1.2 with NIST curves). A native Unity Transport client cannot verify the platform's IP-only certificates (browsers and WebGL are fine): native clients should join over the plain or UDP connection. Netcode for GameObjects and IL2CPP server builds are not tested; Mirror SimpleWebTransport and FishNet Bayou stay unsupported.
- `GetNearestRegionsAsync(playerIps)` (a public route: the key is not sent; `SplatterVaultClient.MaxPlayerIps`), `GetReadyTimesAsync(ReadyTimesGame)`, `ListServerPoolsAsync(organizationId)`, `ListCreditSessionsAsync` / `ListSubscriptionSessionsAsync` (`ListSessionsQuery`), `ListMySessionsAsync` (`ListMySessionsQuery`), `GetKeyOrgCreditsAsync` and `GetKeyOrgSubscriptionsAsync`.
- Overloads `GetSessionAsync(id, slim)`, `GetCreditStatsAsync(organizationId)`, `GetSubscriptionAsync(includeStripeHistory)` (`SubscriptionDetails.history` / `invoices`), `UpdateCreditSessionScheduleAsync(..., clearEndTime)` and `UpdateSubscriptionSessionScheduleAsync(..., clearEndTime)` (an end time together with `clearEndTime` throws `ArgumentException`).
- New fields: `CreateSessionRequest` (`serverName`, `mode`, `volumeId`, `configFileOverrides`, `presetId`, `reservedIpId`, `isLive`, `shareConnectionInfo`, `matchSize`), `ClaimPoolServerRequest` (`presetId`, `configFileOverrides`, `isLive`, `shareConnectionInfo`, `streamUrl`, `shareTargets`, `organizationId`, `ttlSeconds`), `PoolClaimResponse.serverInstanceId`, `CreditBalance.availableBalance` and `graceExpiresAt`, and `GameSession.cancelScheduleMessage`.
- `Tools~/sdk-mock` re-synced with the Node SDK's copy (`studio-api.json` is byte-equal to the Node SDK's copy, which equals the API's description), and a contract test that the operations the SDK knows equal that description.

### Changed
- **Compile guard (client builds):** the six player-server methods (`StartPlayerConnectAsync`, `ExchangePlayerConnectAsync`, `GetPlayerConnectionAsync`, `StartPlayerServerAsync`, `ListPlayerServersAsync`, `StopPlayerServerAsync`) now compile only under `UNITY_SERVER`, `UNITY_EDITOR` or the define `SPLATTERVAULT_STUDIO` (Player Settings > Scripting Define Symbols). A build that calls them otherwise must move the calls to a server or backend, or define `SPLATTERVAULT_STUDIO`. Their models stay in every build. The other calls (sessions, billing, regions, pools) are not guarded.
- **Timeouts:** every send now has one: 30 s, and 60 s for create, stop and claim and for player-server start and stop. A send that runs out throws `SvApiException` with code `timeout`. Before, there was none. The sender enforces the timeout itself (a token cancelled after it), also with a custom `Transport` that ignores `SvHttpRequest.Timeout`; a custom transport must not follow a 3xx and must throw `SvTransportException` when no answer arrives.
- **Retries:** reads (every GET, `/auth/me`, and `POST /regions/player-areas`) are now sent again after no answer, 408, 429, 500, 502, 503 or 504, up to 3 sends with pauses from 0.5 s doubling to 8 s, and a `Retry-After` of up to 10 s is waited out. Calls that change something are never sent again blindly.
- **Network failures** now carry `ErrorCode` `network_error` or `timeout` (`IsNetworkError`, `IsTransient` true), and the message reads `"API Error: No answer from SplatterVault (network error). UnityWebRequest: <Unity error>"` (the old text is still inside it). `IsOutcomeUnknown` is true for a change after no answer, 500, 502 or 504. `RetryAfter` is now read (it was always null).
- **Error messages:** an error answer that is not JSON (a proxy page) reads `"API Error: HTTP <status>"` instead of quoting the page; an empty body, a JSON answer without a `message` and a JSON answer that is not an object also read from the status or the code. JSON answers with a `message` keep exactly the old text. The rate limiter's `{ success: false, error: "<sentence>" }` now gives `ErrorCode` null and the sentence as the message (it was the code), and a platform ban answer has `ErrorCode` `banned`.
- A redirect now throws `SvApiException` (`redirect_not_followed`, `Details.location`) instead of a plain `Exception`; the message is unchanged. A 2xx answer that is not JSON throws `SvApiException` `invalid_response` instead of `JsonReaderException`.
- `GetConfigurableArgsAsync` escapes `gameKey` and refuses an empty one, `"."` and `".."` (`ArgumentException`, nothing sent).
- A change (any write: create, stop, claim, rename, reschedule, studio writes) answered with a 2xx that is not JSON has `IsOutcomeUnknown` set, on its first send too: the change may have been applied (safer than Node, which loses the flag).
- Empty strings (`serverName`, `mode`, `matchSize`, `streamUrl`) and an empty `shareTargets` on `CreateSessionRequest` / `ClaimPoolServerRequest` are not sent.
- The API key is checked when the client is made: a line break, tab, other control character or non-ASCII character throws `ArgumentException` (before, every call failed). A null request to `CreateCreditSessionAsync` / `CreateSubscriptionSessionAsync` throws `ArgumentNullException` before sending.
- Requests send `Accept: application/json`. WebGL builds still cannot call the API: each call fails at once with `network_error` (before, UnityWebRequest's CORS error came back).
- `InitializeAsync` gained an optional `CancellationToken`, and every public method an optional trailing parameter. This is source-compatible; code compiled against an earlier build (a precompiled plugin) must be recompiled. The options constructor's `BaseUrl` refuses a user name, password, query or fragment; the string constructors are as lenient as before.
- The key guidance changed everywhere: README, INSTALLATION, CLAUDE.md and the samples now say the key belongs on an always-on server, your own backend or editor tools, never on a match room or in a game client, with one least-privilege key per purpose, and read it from `SPLATTERVAULT_API_KEY` (always-on servers refuse `SV_*` names for their secrets and reserve `SV_API_KEY`). Re-imported samples read `SPLATTERVAULT_API_KEY`: set that variable (or change the sample) where they run.
- `WaitForServerReady` and `CreateAndWaitForMSTServer` keep their old defaults (return on Active, 5 s reads, `TimeoutException` when the session never became Active in time); `WaitUntilReadyAsync` is the documented way. `GetMySessionsAsync` still gives the merged list, and the default region is still `"NYC3"`. Their status reads now go through the sender, so each read is retried and timed out like any other (up to 3 sends, 30 s each): a short outage no longer ends the wait, a lasting one throws sooner (after one read's sends instead of waiting out `maxWaitSeconds`), and a read that starts just before the deadline can overshoot `maxWaitSeconds` by up to about 95 s.
- The legacy calls (sessions, billing, regions, pools) write their bodies and read their answers and error answers with a serializer of their own: `JsonConvert.DefaultSettings` (a game-wide naming strategy, converters, `TypeNameHandling`) no longer changes them. Without `DefaultSettings` the bytes are the same as before. `SubscriptionDetails.history` and `invoices` keep ISO dates as the text the API sent.
- **Source compatibility.** The new overloads and trailing `CancellationToken` parameters are source-compatible for ordinary calls, with two exceptions: a method group converted to one of the old delegate shapes (such as `Func<int, Action<GameSession>, Action<string>, Task<GameSession>> get = client.GetSessionAsync;`, now that the method also takes a `CancellationToken`) and a `default` literal in a position where a new overload now also takes an argument (such as `GetSessionAsync(id, default)`) no longer compile, as the call is ambiguous. Use a lambda (`(id, ok, fail) => client.GetSessionAsync(id, ok, fail)`) or an explicit, typed argument (`onSuccess: null`) instead.
- The player-server compile guard shows up only when the player is built: the Editor defines `UNITY_EDITOR`, so a client script that calls a guarded method compiles in the Editor and fails in the client build.

### Fixed
- Creating a session with an organization key no longer writes the organization id into your `CreateSessionRequest` object (a copy is sent).
- `Cancel*SessionScheduleAsync` no longer drops the API's message: read `GameSession.cancelScheduleMessage`.
- `CreditBalance.GetAvailableBalance()` uses the API's own `availableBalance` when it sends one.

### Tests
- `Tests~/SplatterVault.Core.Tests`: 598 tests (was 313), covering the sender, every call's method, path, body and key header, retry modes, the studio services, the waiting loop, the token verifier and the game server helpers.
- `Tests~/SplatterVault.Tests` (the old integration harness with its own copy of the client) is deprecated and is to be deleted.

## [4.0.0-preview.8] - 2026-12-13

**Player servers.** Your backend can connect a player of your game to a SplatterVault account and start servers that the player pays for. Organization API key only, server side only (never a game build).

### Added
- `SplatterVaultClient.StartPlayerConnectAsync`, `ExchangePlayerConnectAsync`, `GetPlayerConnectionAsync`, `StartPlayerServerAsync`, `ListPlayerServersAsync` and `StopPlayerServerAsync` (the studio API's player-server routes), with the models `PlayerConnectStart`, `PlayerConnection` (`spending`, `canStart`, `buyUrl`, `needsCredits`), `PlayerSpending`, `StartedPlayerServer`, `PlayerServerSummary` and `StopPlayerServerResult`. Input is checked before anything is sent (`ArgumentException`). The README's "Player servers" section covers the connect flow (`state` tied to the player's browser session, the 60-second code exchange), start, list and stop, and org keys staying server side.
- `SvApiException.BuyUrl`: the SplatterVault page where a player buys credits, set on an `insufficient_credits` refusal.

### Changed
- `SplatterVaultClient` now throws `SvApiException` (a subclass of `Exception`) for a refused request, with `Status` and `ErrorCode` from the API's answer, instead of a plain `Exception`. The message is unchanged apart from a missing error name no longer leaving a leading ": ".

## [4.0.0-preview.7] - 2026-12-12

### Added
- `AlwaysOn.ReportPlayerCount(int count)` (namespace `SplatterVault`): tells a SplatterVault always-on (Master / API) server how many players are in your game, by writing the file named by `SV_STATUS_FILE` (a new file, then replaced over the old one). Does nothing when `SV_STATUS_FILE` is not set; throws `ArgumentOutOfRangeException` unless `count` is from 0 to 100000; never throws because of the disk. Call it whenever the count changes and at least once a minute: a count older than 2 minutes is ignored. Needs an always-on server with agent 1.2.0 or later.

## [4.0.0-preview.6] - 2026-12-09

### Added
- Latin America: Vultr regions `Region.VSAO` (Sao Paulo), `Region.VMEX` (Mexico City) and `Region.VSCL` (Santiago), appended to the `Region` enum (existing values keep their numbers), and the area `RegionArea.Latam` (`"latam"`, last in `RegionArea.All`). Like the other Vultr cities they only work where the platform has switched them on for your game. The `latam` area is for sessions only, never for pools.

## [4.0.0-preview.5] - 2026-12-08

**Sign in with SplatterVault.** Players with a SplatterVault account sign in without typing anything in the game: it shows a short code, and they approve the game at `splattervault.com/activate` on any phone or computer (an RFC 8628 device sign-in). The game gets a player of the studio (and the display name only if the player shares it), never the account or its email. It needs the API's Sign in with SplatterVault routes and the **Sign in with SplatterVault** switch on the game's Sign-in tab.

### Added
- `SvAuth.SignInWithSplatterVaultAsync(Action<SvActivationCode> onCode, CancellationToken ct = default)`: starts the sign-in (`POST /player-auth/splattervault/activation`, sent once, never repeated by the SDK), calls `onCode` once with the code to show, then asks `POST /player-auth/splattervault/activation/poll` until the player approves, by the polling rules shared with the Godot and Unreal SDKs: the API's interval (5 s); after `slow_down` 5 s more from then on, or the longer interval the answer names; after an ask without an answer, 408, 429 or 5xx a wait that doubles with each such failure in a row (10, 20, 40, then at most 60 s; never shorter than the interval, never sooner than `Retry-After`); and no ask that would land at the code's end (it could only be answered `slow_down`). The approved answer is taken like an email sign-in: its refresh token is saved with its player before the token is used, `last_sign_in` says `splattervault`, `SignedIn` is raised. Ends with `SvApiException` `access_denied` (declined) or `expired_token` (the code ran out or was already used: 400 from the API, or status 0 when the SDK stopped at the code's expiry), `OperationCanceledException` (the token; at once, also while an ask is on its way: that ask is not aborted, and an approval it brings is signed out on the server), or `superseded` (the game signed someone in or out, erased the player, or called it again meanwhile; a session the API ends does not end the wait).
- `SvActivationCode` (`UserCode`, `VerificationUri`, `VerificationUriComplete`, `ExpiresIn`): what the player needs; nothing in it is secret.
- `SvProviders.SplatterVault` (`"splattervault"`), and `SvApiException.AccessDeniedCode` / `ExpiredTokenCode`.
- `SvApiException.SignInPausedCode` (`sign_in_paused`, 403): the API's answer to renewing a SplatterVault sign-in while the studio has Sign in with SplatterVault switched off. Not final: `RefreshAsync` and `RestoreAsync` throw it and keep the refresh token, a request made before the token runs out still goes through with it, nobody is signed out and `SignInRequired` is not raised; the same refresh token renews once it is switched back on.

### Changed
- Refresh, restore and the "whose refresh token is this" check accept a SplatterVault sign-in as well as an email one. A refreshed sign-in keeps its method: the new token's `amr` when it is `email` or `splattervault`, else the session's (or the last sign-in's) method, else `email` (as before). Email and guest sign-ins behave exactly as before.
- The auth epoch moves when a SplatterVault sign-in's approved answer is accepted, not when it starts: renewals of the player signed in now keep working while the code is on screen. A separate counter of what the game itself does (sign-ins, sign-outs, erase) ends a waiting SplatterVault sign-in with `superseded`, and so does a newer `SignInWithSplatterVaultAsync` call: at once (its wait is woken and an ask on its way is abandoned, its approval signed out on the server), not after the current 5 to 60 s wait.
- `RemoveEmailAsync` deletes the stored refresh token only while the player who removed the email is still the one signed in (a player who signed in during the request keeps theirs).
- `UnlinkAsync(SvProviders.SplatterVault)` now also deletes this device's refresh token when the device is signed in with SplatterVault (the API has just ended it), instead of waiting for the next renewal to fail with `refresh_invalid`. `RemoveEmailAsync`'s documentation says what the API does: every refresh-token sign-in of the player ends, SplatterVault ones too.
- Docs: the player-areas lookup (`POST /regions/player-areas`) now allows 500 requests a minute per caller (it was 120).

### Documentation
- README: "Sign in with SplatterVault" (the flow, what the game gets, waiting and errors, secrets, renewal and disconnecting, Meta Quest, testing with the mock), and the sign-in lists, route table, restore, tokens and retry rules name it. The Player Accounts sample has a "Sign in with SplatterVault" button with a code screen (open the page, Cancel).

### Tests
- `Tests~/SplatterVault.Core.Tests` (`SplatterVaultSignInTests`, 37 tests; 294 in all): approval (the code shown once, polls at the interval, stored like email, the device code never stored or logged), `slow_down` growth and the API's interval (top level or in `details`), denial, expiry by the API and on the device, cancel (between polls and during the wait), refresh and automatic renewal keeping `splattervault`, restore after a restart, a leftover token of another player, `refresh_invalid`, email unchanged, a renewal answered during the wait is kept, a game sign-in or sign-out during the wait (and while the approval is answered: that sign-in is ended on the server), unanswered asks (doubling up to a minute) and `Retry-After` (also past the code's end), a cancel while an ask is on its way (its late approval signed out), a newer call, a game sign-in or a sign-out ending the wait at once (also with an ask on its way), renewals paused by the studio (`sign_in_paused`: refresh, renewal before and after expiry, restore), email removal racing another sign-in, unlinking SplatterVault and removing the email (the refresh token deleted; kept when refused or for an email sign-in), the start never repeated, other refusals, a start without a code, odd intervals.
- `Tools~/sdk-mock` 0.3.0 (the same files as the Node, Godot and Unreal SDKs' `tools/sdk-mock`; it keeps the player-areas route of 4.0.0-preview.4): the start, poll and code-exchange routes (pending, `slow_down`, denied, expired, answered once, PKCE), controls `/__mock/activation` (list, `approve`, `deny`, `expire`), `/__mock/authorize` and `/__mock/splattervault/disconnect`, `--activation-interval` / `--activation-ttl` (also through `/__mock/config`), refresh by the family's method (a SplatterVault family needs the connection active and the identity linked; with the provider switched off its renewals are paused: 403 `sign_in_paused`, the sign-in kept, `providers.splattervault` false / true in `/__mock/config` pauses and resumes); it answers as the API's code does (a declined code says so first, `slow_down` also for an approved code and without moving the poll clock, an approval that can no longer sign in is declined, the code exchange wants exactly the redirect URI the code was made for), and a disconnect, an unlink of `splattervault` or an erase end what the account gave the player. Its self-test covers them (1719 checks).

### Notes
- `Tools~/sdk-mock/studio-api.json` is the API's generated description (copied unchanged), with the three Sign in with SplatterVault operations and `POST /regions/player-areas`.
- IL2CPP: the new models (`SvActivationCode` and the internal start answer) are Core types with `[Preserve]`, and `Runtime/link.xml` keeps `SplatterVault.Core` whole.

## [4.0.0-preview.4] - 2026-12-08

Player areas. Additive; server and tools code only (`SplatterVaultClient` and its models).

### Added
- `SplatterVaultClient.GetPlayerAreasAsync(IList<string> playerIps, IList<string> areas = null, onSuccess, onError)` (`POST /regions/player-areas`, sent with the API key): places 1 to 100 player IP addresses in region areas, to queue players by area. One `PlayerAreaInfo` (`ip`, `located`, `area`, `region`, `countryCode`) per address in `PlayerAreasResponse.players`, in request order; an address that cannot be placed has `located` false, the first listed area (us-east when none) and null `region` and `countryCode`. Input outside the limits (1 to 100 addresses, 1 to 7 non-blank area ids when given) throws `ArgumentException` before anything is sent. Rate limited to 120 requests a minute per caller (your key's organization, or your account), from any address; batch up to 100 addresses a call.
- `SplatterVaultClient.GetPlayerAreaAsync(string playerIp, IList<string> areas = null, onSuccess, onError)`: the same for one address.
- For a server or matchmaker with an org key, never a game build. README: "Queue players by area".

### Tests
- `PlayerAreaTests`: input checks, request body, answer fields. Mock (`Tools~/sdk-mock`) synced from the node SDK, with the new route.

## [4.0.0-preview.3] - 2026-12-06

Region areas, and browser games (secure WebSockets). Both are additive and change server and tools code only (`SplatterVaultClient` and its models); the player services are unchanged.

- **Region areas.** A session's region can now be an **area**, such as `us-east` or `europe`: the session starts in the best available region of that area (a warm server from an auto-claim pool there first) and never leaves it. The session reports the region it got in `region` and the area in `requestedArea`. A server pool's region can be an area too.
- **Browser games.** A game with **Browser players (secure WebSockets)** turned on in the game console gets its own trusted certificate on each server, and its sessions' connection details carry the `wss://` address players' browsers (including Unity WebGL builds) connect to. An older API simply sends no address.

### Added
- `RegionArea`: the area ids as string constants (`UsEast` = `"us-east"`, `UsCentral`, `UsWest`, `Europe`, `SoutheastAsia`, `SouthAsia`, `Oceania`) and `RegionArea.All` (read-only, in the API's display order). A separate static class, not new `Region` members: `Region` is unchanged, because Unity saves enum fields as numbers, and the API can add areas (treat an area id from it as any string).
- `CreateSessionRequest.SetRegionArea(string areaId)`: sets `region` to the area id (trimmed; null or blank throws `ArgumentException`). Any area id works, also one the SDK does not list yet.
- `CreateSessionRequest.playerIps` (`List<string>`) and `SetPlayerIps(IEnumerable<string>)`: for region `"AUTO"` or an area, the players' IP addresses (at most 32, never stored); the API picks the region nearest them, and without them the address of the machine calling it (your server). Left out of the request when null or empty (`ShouldSerializeplayerIps`), so a request without them is sent exactly as before, also when Unity's serializer has made the list empty.
- `GameSession.requestedArea`: the area the session was created with (such as `"us-east"`), else null (a region code, `"AUTO"`, a `ClaimPoolServerAsync` claim, or an older API). `GameSession.region` is always the region the server runs in, never an area.
- `SplatterVaultClient.GetRegionAreasAsync(string gameKey = null, bool forPools = false, onSuccess, onError)` (`GET /regions/areas`): the areas with their `id`, `label` and region codes (`RegionAreasResponse` / `RegionAreaInfo`), in display order. A public route: the API key is sent only with a `gameKey` (a private game's own regions, such as the Vultr cities switched on for it), never without one and never with `forPools: true` (the areas a server pool's region may name). A blank `gameKey` throws `ArgumentException`. Rate limited to 120 requests a minute per calling address.
- `SessionConnectionInfo.url`: the secure WebSocket address, `wss://<server IP>:<primaryPort>`. Sent once the server has started the match's game with its certificate (a game with browser players on and a TCP or Both join port), while that certificate is valid; null otherwise and on an older API. Session reads and session lists carry it; a pool claim answer (`PoolClaimResponse.connection`) has the field but normally no address yet, so wait for the session.
- `SessionConnectionInfo.tlsExpiresAt` (ISO 8601 string, UTC, like the SDK's other dates) and `GetTlsExpiresAt()`: when the server's current certificate expires. The server renews it by itself.
- `SessionConnectionPort.url`: the same address on the primary port's entry of `ports`; null on the others.
- `GameSession.GetBrowserUrl()`: `connection.url`, or null.

### Documentation
- README: "Regions and areas" (was "Regions"), with the areas, their regions, `SetRegionArea`, `playerIps`, `requestedArea`, `GetRegionAreasAsync` and area pools; the Step 4 example, the Server Pools section (a pool's region can be an area id; the claimed session's `region` says where its server runs) and the API reference tables list them. The Basic Examples `SimpleSessionManager` and the MST Spawner sample take an optional `regionArea` (empty: `Region` as before), and `MST_MASTER_INTEGRATION.md` describes it.
- README: "Browser games and Unity WebGL (secure WebSockets)" under Where players join. Unity WebGL clients can only open `wss://` connections from an https page: hand them `GetBrowserUrl()` from your backend (never the API key). It says when the address appears (after the server starts the game with its certificate, not in a claim answer), how long a new server may wait for its certificate, that the join port must be TCP or Both, and never to bind port 80 in the game server.

### Tests
- `Tests~/SplatterVault.Core.Tests`: the area ids and their order, `Region` unchanged, `SetRegionArea` (sent as `region`, trimmed, blank refused), `playerIps` (left out when null or empty, sent with an area), `requestedArea` on a session and in a session list (null for a region code and on an older API), the areas answer, and how `GetRegionAreasAsync` builds its request (path, `gameKey` escaped, `for=pools`, and when the API key is sent). A new check fails when a `[Serializable]` model of `Runtime/Models.cs` is missing from `Runtime/link.xml`.
- `Tests~/SplatterVault.Core.Tests`: the address on the connection and on the primary port, its expiry parsed as UTC, a pool claim answer with it, and no address from an older API (or a game without browser players).
- `Tools~/sdk-mock` (the local API mock, the same files as the Node SDK's `tools/sdk-mock`) serves `GET /regions/areas`, and its `studio-api.json` is the current API description; its self-test covers the areas.

### Notes
- IL2CPP: the new answer models `RegionAreasResponse` and `RegionAreaInfo` are in `Runtime/link.xml`; `playerIps`, `ShouldSerializeplayerIps` and `requestedArea` belong to `CreateSessionRequest` and `GameSession`, which it already keeps whole. The browser-game members are fields of `SessionConnectionInfo` and `SessionConnectionPort`, also kept whole (`preserve="all"`).
- The API serves areas since 2026-12-06. An API from before then does not know area ids (a create with one fails) and sends no `requestedArea` (null).

## [4.0.0-preview.2] - 2026-11-16

Where players join a session. `slavePort` is the room port the server gave the session (8100 and up), and players join on it only for games launched with `{{slavePort}}` or `{{port}}` in a launch argument. For a game that listens on a fixed port (for example Minecraft Java on 25565, Valheim on 2456), `GetServerPort()` gave the wrong port. The SDK now reads the session's connection details, which name the port players join on. This changes server and tools code only (the session models `SplatterVaultClient` answers, and `SplatterVault.MST`); the player services are unchanged.

### Added
- `GameSession.connection` (`SessionConnectionInfo`, the class pool claim answers already use): how players join, with `host`, `primaryPort` (the port players join on), `ports`, `password`, `code`, `serverName`, `connectionMode`, `launchUrl`, `showHost`, `showPassword`, `version`, `platform` and `instructions`. Null until the server has an address. Session reads (`GetSessionAsync`, and so `WaitForServerReady`) and session lists carry it.
- `GameSession.GetJoinHost()`: `connection.host`, else `slaveIp`.
- `GameSession.GetJoinPort()` (`int?`): `connection.primaryPort` when `connection` is present, else `slavePort`. Null while the port is not known: a game launched with the room port has none until the server has registered the room (a server still booting, or a pool server just claimed), and a game that declares no port has none. When it is null, read the session again a little later.

### Changed (breaking for preview users)
- `GameSession.GetServerPort()` is obsolete (a compiler warning, not an error) and returns `GetJoinPort() ?? 8100`. It used to return `slavePort ?? 8100`, so for a game that listens on a fixed port it now returns that port instead of the room port. Use `GetJoinPort()` and handle null.
- `MSTServerInfo.port` is now `int?` (was `int`) and comes from `GetJoinPort()`: null while the port is not known, where it used to be 8100. `ipAddress` is still `slaveIp`. `MSTServerInfo.GetConnectionAddress()` returns null until both are known.
- `GetConnectionString()` (`SplatterVault.MST`) uses `GetJoinPort()` and returns null while the port is not known (it used to fall back to 8100). The address is still `slaveIp`.

### Documentation
- README: new "Where players join" section (Step 5). The Quick Start, status, session list and pool claim examples use `GetJoinHost()` and `GetJoinPort()`. The pool claim example waits for the session and reads it, because for a game launched with the room port the claim answer's `primaryPort` is null until the room has registered. `slavePort` is described as the room port. The MST guides and the Basic Examples sample match.

### Tests
- `Tests~/SplatterVault.Core.Tests` now also compiles `Runtime/Models.cs` (it has no UnityEngine references) and checks the join helpers: connection details present (a fixed-port game and a room-port game), absent, null, and with a null port; a pool claim answer with a null port; and that the obsolete `GetServerPort()` still works.

### Notes
- `slaveIp` and `slavePort` are read as before. Where the API sends no `connection`, `GetJoinHost()` and `GetJoinPort()` give `slaveIp` and `slavePort`, the values `GetServerPort()` used.

## [4.0.0-preview.1] - 2026-11-15

Game clients can now use SplatterVault's studio services: player sign-in and accounts, player data, and the store. Nothing here takes or sends an API key; game builds never need one. **No breaking changes for v3 users** except two security fixes (see Security): everything from 3.7 (`SplatterVaultClient` for servers and tools, with an API key) is otherwise unchanged and source-compatible, and a project that never calls the player services keeps working as it is. This is a preview: the player services' API can still change before 4.0.0.

### Added
- **`SvPlayers`** (namespace `SplatterVault.Players`): the game client's entry point, made with your game id (or Game Key) and the API base URL. Requires an API with the studio services (`/rest/player-auth`, `/rest/player-data`, `/rest/store`).
- **`SvPlayers.Auth`**: sign in with Meta Quest (`userId`, `nonce`), Steam (hex ticket, or the ticket bytes), Xsolla, PlayFab, Supabase, or a player token from your own backend (`SignInWithStudioTokenAsync`); SplatterVault email accounts (request a code, verify it with an optional new password and display name, password sign-in, refresh, sign-out); guests (`SignInAsGuestAsync`, `CreateGuestAsync`, `SignInWithDeviceAsync`); `RestoreAsync` (the last way in on this device); `GetMeAsync`, `EraseMeAsync`; link and unlink platforms; add, change and remove the email (`currentPassword` or `oldCode`); change the password. Events `SignedIn`, `SignedOut`, `SignInRequired`, and an optional `Reauthenticate` callback.
- **Tokens**: the player token lives in memory only. The refresh token and the guest's device secret go to secure storage and are never handed out. The SDK renews email and guest sign-ins by itself (before expiry, and once after `401 token_expired`, then sends the request once more); one refresh at a time, and the new refresh token is saved before the new player token is used. Other sign-ins raise `SignInRequired` for a fresh proof.
- **`SvPlayers.Data`**: `GetMineAsync` (stores, keys, keysOnly), `WriteAsync` with the `SvDataOps` builder (`Set`, `Delete`, `Inc` with `ifVersion`, `field`, `min`, `max`), `GetGameDataAsync` (ETag cache, 304 returns the kept copy), `GetPublicAsync` (no credential). Values are `JToken` with typed `Get<T>`; versions are `long`.
- **`SvPlayers.Store`**: catalog, balances and items, history paging (`before`), `PurchaseAsync` (with `expectedPrice`), `ConsumeInstanceAsync` / `ConsumeSkuAsync`, `SyncMetaPurchasesAsync`. Every change carries an Idempotency-Key made when the player commits and reused on every retry; unanswered changes are kept in secure storage and finished with `ResumePendingAsync`. `Replayed` (HTTP 200) is a success.
- **`SvApiException`**: `Status`, `ErrorCode` (the API's `error`), `Message`, `Details`, `RetryAfter`, `IsTransient`, `IsOutcomeUnknown` (a write that may have been applied), `IsPending` and `IdempotencyKey` (store changes), `ErrorName`/`Errors` for framework-shaped answers. SDK codes with status 0: `network_error`, `timeout`, `not_signed_in`, `player_changed`, `change_in_progress`, `superseded`, `storage_unreadable`; `SvChangeCanceledException` when a cancellation token stops the wait for a store change; `outcome_unknown` (status 409) for a repeated `ifVersion` write answered `version_conflict`.
- **Retry rules** (`SvRetryPolicy`): only requests that cannot do anything twice are repeated (reads, store changes with their key, data writes whose every op has `ifVersion` only after 408, 429 or 503, a refresh within the 30-second resend window), after transient failures only, honouring `Retry-After`.
- **New assembly `SplatterVault.Core`** (`Core/`, no UnityEngine references): transport interface, errors, JSON settings (dates stay strings), retry policy, idempotency keys, secure-store interface, models and the player services. `SplatterVault.Runtime` now references it and adds the UnityWebRequest transport (completion event, timeout, abort on cancel, JSON bodies for every method including DELETE) and the platform secure stores: Android Keystore (AES-GCM, no extra dependency), iOS Keychain (native plugin in `Runtime/Plugins/iOS`), Windows DPAPI, and an encrypted-file fallback with a warning. Plug in your own `ISecureStore` or `ISvHttpTransport` through `SvPlayersOptions`.
- Code stripping (IL2CPP): `SplatterVault.Runtime` is marked `[assembly: AlwaysLinkAssembly]`, so the linker always processes it and keeps its start-up hook (`SvUnityPlatform`, which plugs the transport and secure storage into `SvPlayers`) even in a build whose code names no Runtime type; Core models carry `[Preserve]`. Unity reads `link.xml` files only from `Assets`, so the new editor assembly `SplatterVault.Editor` (`Editor/SvLinkXmlProvider.cs`, an `IUnityLinkerProcessor`) hands the package's `Runtime/link.xml` to the linker in every IL2CPP build: nothing to copy. `[Preserve]` alone is not enough (it keeps a type and its default constructor, not its property setters; a 2021.3 IL2CPP Android build stripped 103 of the models' 122 setters at Low and at High, and the first sign-in failed with `invalid_response`). The link.xml keeps `SplatterVault.Core` whole and, of `SplatterVault.Runtime`, the v3 JSON models and the start-up hook (not `SplatterVaultClient`, which stays only in builds that use it).
- Samples: **Player Accounts** (guest and email UI), **Player Data** (save and load with versions), **Store** (buy, use, history, resume) and **Platform Sign-in** (Meta Quest and Steam, compiled only with `SV_META_PLATFORM` or `STEAMWORKS_NET` / `SV_STEAMWORKS`). No API key anywhere.
- `Tests~/SplatterVault.Core.Tests`: a `dotnet test` project that compiles the real `Core/` sources against a fake transport.

- Storage safety: `ISecureStore.GetAsync` returns null only when nothing is stored and throws when storage cannot be read; the SDK then answers `storage_unreadable` and never makes a new guest over an unreadable one (`CreateGuestAsync(replaceExistingGuest: true)` is the explicit way out). `StorageFailed` event; `SvSignInResult.SavedToDevice`; `RetrySavingSecretsAsync()`. The guest secret is stored with the player it belongs to and only that player's erase, deletion or device unlink forgets it; an erased player's unanswered store changes are dropped.
- `RestoreAsync` restores only the last way the player signed in on this device (email or that guest), never a different player; `GetLastSignInMethodAsync()` tells a platform player's game which platform to use again.
- Refresh tokens are stored with their player and used only for that player (a leftover of another player is never used to renew or restore, and is deleted again); concurrent `SignInAsGuestAsync` calls share one sign-in; `DiscardAllPendingAsync()`, and an unreadable pending list can be deleted without reading it; token lifetimes are kept within 60 s to 24 h (odd or out-of-range `iat`/`exp` fall back to one hour); the refresh resend window runs on a monotonic clock.
- The v3 friendly-name requests build their JSON without an anonymous type (same JSON), so the narrower `link.xml` cannot strip what they send.
- Token expiry is measured on the device's clock (the token's lifetime from when the sign-in was sent), so a wrong device clock neither refreshes before every request nor waits past expiry. Refresh sends time out after 8 s (`SvPlayersOptions.RefreshTimeout`) so every resend lands inside the API's 30-second grace.
- `RemoveEmailAsync` sends `POST /player-auth/link/email/remove` (same body), because some HTTP stacks drop or refuse a DELETE body. On an API without that route (it answers 404), it sends the same body once as `DELETE /player-auth/link/email`, the older form.
- The UnityWebRequest transport never follows redirects (a redirect could carry a password or guest secret elsewhere). The encrypted-file fallback uses owner-only modes (0700/0600) and, on Android, the app's no-backup directory.

### Changed before release (device check and cross-SDK review, 2026-11-15)
- **IL2CPP builds work without copying `link.xml`.** A 2021.3.29f1 and a 6000.0.34f1 IL2CPP ARM64 Android build stripped 103 of the 122 property setters of the Core models at Low and at High (`[Preserve]` keeps a type and its default constructor only), and the first sign-in failed with `invalid_response`. The new editor assembly `SplatterVault.Editor` (`Editor/SvLinkXmlProvider.cs`, an `IUnityLinkerProcessor`) hands `Runtime/link.xml` to the linker in every build; checked on an Android emulator (API 35) with both editors.
- **Data writes with `ifVersion` are re-sent only after an answer that proves nothing was applied** (408, 429, 503, or the 401 `token_expired` renewal), no longer after no answer, 500, 502 or 504: those now throw with `IsOutcomeUnknown`, and a repeat answered `version_conflict` is `outcome_unknown`, never a plain conflict (a repeat after a lost answer could otherwise be read as "someone else changed it" and the game would apply its change twice). README and the Player Data sample show the recovery: read again.
- **Pending store changes are per player.** `ResumePendingAsync` checks the signed-in player right before each send and stops when another player signed in (the rest stays pending); every store change is sent only with its own player's token (`player_changed`, nothing sent, otherwise); kept changes are replaced and removed by key AND player; a change finished meanwhile is skipped. `DiscardPendingAsync(key)` discards only the signed-in player's change and needs a signed-in player.
- **Store errors say whether the change is still kept: `SvApiException.IsPending`** (true after no answer, 408, 429, 500, 502, 503, 504, a 401 or `player_changed`; false for a refusal or when it could not be kept). A 429 or 503 is not `IsOutcomeUnknown` but stays kept and is applied by a later resume, so the Store sample now turns "Buy" and "Use" off and offers "Finish unanswered purchases" whenever a change is pending (it used to offer "Buy" again after 408/429/503, a second purchase).
- **Store errors carry the change's `IdempotencyKey`**, so a "Retry" can send exactly that change again; README and the Store sample's "Finish unanswered purchases" button use `ResumePendingAsync` (never a new `PurchaseAsync` without the key). A store change answered `idempotency_conflict` on a repeat of its own send (the SDK's second or third send of it, or the re-send after a 401 renewal) stays pending as an unknown outcome; on its first send it is a refusal.
- **Android: secrets are never in a backup.** The Keystore store keeps its sealed values in owner-only files in the app's no-backup directory (`getNoBackupFilesDir()`), no longer in SharedPreferences, which Android Auto Backup copied to other devices where they could not be opened (`storage_unreadable`); the encrypted-file fallback moved there too. Values stored by earlier, unreleased builds of this preview are not read (sign in again).
- **Options are checked when the client is made** (`ArgumentOutOfRangeException`), never clamped quietly: `RequestTimeout` (0 < t ≤ 2^31 - 1 ms), `RefreshTimeout` (0 < t ≤ 10 s; was clamped to 10 s), `RenewBeforeExpiry` (0 to 30 min), and `SvRetryPolicy` setters (`MaxAttempts` 1 to 10, waits 0 to 2^31 - 1 ms, `Jitter` 0 to 1, NaN refused).
- A redirect answer reads as an `SvApiException` with the 3xx status and a message naming it (never followed, never repeated).
- **A late renewal never wins.** A sign-in the game asks for starts a new auth epoch as soon as its answer arrives, before anything is saved, and sets its session only while that epoch holds (`superseded` otherwise); sign-out starts one at its first step, erase when it clears the session. A refresh, guest renewal, `RestoreAsync` or `Reauthenticate` request started under an older epoch is not used (every refresh attempt and the device fallback re-check it after each await), and a late renewal's new refresh token is signed out on the server: a sign-out during a refresh used to sign the player back in, a late 401 after sign-out still asked the game to sign in again, a renewal landing while a new sign-in saved its token overwrote it, and a failed second refresh attempt deleted or spent the next player's token. Every player request is sent only as the player who was signed in when it was called. A password change keeps its new refresh token only while the same player is signed in; erase forgets only the erased player's records.
- **One send per store change at a time.** A change already being sent is joined by a new call with the same key and arguments (its answer is returned) and skipped by `ResumePendingAsync` (never joined: resuming from inside `Reauthenticate` used to deadlock). A different change under a key that is kept or being sent is refused with `change_in_progress` (nothing sent, the kept change untouched; it used to be replaced). The network send of a change runs to its answer: a caller's cancellation token stops only that caller's wait, with `SvChangeCanceledException` (an `OperationCanceledException` carrying `IdempotencyKey` and `IsPending`).
- **Two clients sharing one store** (two players on one machine, Multiplayer Play Mode) read the refresh token from storage again before every refresh, so one client's rotation no longer makes the other send a spent token (which ended the sign-in for both).
- **Storage:** every write uses a temp file of its own (two processes sharing a store can no longer tear a value); an interrupted write is recovered from its newest complete temp file on the next read (torn ones are deleted); deleting a value deletes its temp files first, so no secret outlives sign-out or erase. When the platform's store exists but cannot be opened (the Android Keystore store fails to open, an unreadable salt), the SDK uses `SvUnreadableSecureStore` (everything reads as `storage_unreadable`) instead of a different, empty store that would let a new guest be made over the stored one.
- **Secure storage is cheap on the main thread.** On a Quest 3 every sealed read or write cost ~13-16 ms (about a frame), because each one looked up the Keystore key, a Cipher and the JNI methods again. The Android Keystore store now makes the key handle, one Cipher and the method ids once per process (dropped and made again after any Java failure, such as `KeyPermanentlyInvalidatedException`; a value that still does not open is unreadable, as before), and the file stores (Android Keystore, Windows DPAPI, the encrypted-file fallback) keep each value they wrote or opened in memory with the sealed bytes it came from, and answer a read from memory only when the file still holds exactly those bytes (a value another process changed is opened from its file; an unreadable value is never kept; after any seal or open fails, nothing kept is used). File times are not used: on Android the first local-time conversion of a process loads the time zone data, about 2 s on the main thread. Each store checks once that what it seals opens again, and every write is compared with what landed in the file. A purchase now seals once and opens nothing (was: seal + open), a restore no longer rewrites an unchanged last sign-in (was: one extra seal per restore and per guest renewal).

### Security
- **`SplatterVaultClient` (v3, API key) never follows redirects** (`redirectLimit = 0`): UnityWebRequest followed up to 32 by default, sending the `X-API-Key` header to wherever the redirect pointed. A 3xx is now an error.
- **`SplatterVaultClient` refuses an `http://` base URL** unless its host is loopback (localhost, 127.0.0.1, ::1) or you use the new overloads with `allowInsecureHttp: true` (development only) on the constructors or `CreateAsync`. The 3.7 signatures are unchanged (code built against 3.7 keeps binding to them). `SvPlayers` already refused it (`AllowInsecureHttp`).

### Notes
- Manual installs (folders copied into `Assets`): copy the new `Core` folder next to `Runtime`; `SplatterVault.Runtime` now references `SplatterVault.Core`. Package Manager installs need nothing.
- Rotating refresh tokens: quitting after the API took a refresh token but before the new one was saved, then relaunching more than 30 seconds later, ends that email sign-in (sign in again).
- A guest exists on one device only: uninstalling, clearing data, a factory reset or moving to a new device (its secrets are never in a backup) loses it unless the player added an email.
- Checked on an Android emulator (API 35, ARM64 IL2CPP through translation, Unity 2021.3.29f1, Managed Stripping High, no `link.xml` copied; the stripping fix and the flow before the pending-per-player and redirect steps also with 6000.0.34f1): guest sign-in, data set/inc/read/`ifVersion` conflict, game data 304, catalog, purchase (replay, lost answer resent with its key, price change), consume, history, Retry-After, forced token expiry, the Keystore store in the no-backup directory, restore after a restart, sign-out, erase, pending changes per player and refused redirects.
- Not verified on devices yet: a Meta Quest itself (the Keystore store there, and its main-thread cost), iOS Keychain plugin, Windows DPAPI, Meta proof round trip, DELETE with a JSON body on Android and iOS (now only the fallback of `RemoveEmailAsync` on an older API).
- WebGL is not supported for player services: `new SvPlayers(...)` throws `PlatformNotSupportedException` (browsers block the API, CORS).
- Player data writes have no Idempotency-Key on the API: the SDK repeats one only when every op has `ifVersion` and the answer proved nothing was applied (408, 429, 503).
- A kept store change is applied whenever it is resumed, even one never sent before the game quit: resume at a moment the player expects it, or discard it.
- A player token allows 60 requests a minute across all routes: read on demand, never poll.

## [3.7.0] - 2026-11-15

### Security
- **Your API key belongs on servers only.** Every sample now reads the key from the `SV_API_KEY` environment variable and is compiled only into the Unity Editor and dedicated server builds (`#if UNITY_SERVER || UNITY_EDITOR`). Until now every sample kept the key in an Inspector field, which is saved into scenes and prefabs and ships inside the game build: anyone who pulls it out can start and stop your servers and spend your (or your organization's) credits. If you copied a sample into a game client, take the key out and replace it on your dashboard. Game clients will sign players in instead (SDK 4.0).
- README and INSTALLATION no longer suggest keeping the key in a `[SerializeField]` field or a ScriptableObject.

### Added
- `ClaimPoolServerAsync(poolId, request, onSuccess, onError)`: claim a warm server from one of your server pools and start a session on it (`POST /server-pools/{id}/claim`). Much faster than creating a session. Returns `PoolClaimResponse` with `sessionId` and `connection` (how players connect). Stopping the session (`StopCreditSessionAsync`) returns the server to its pool. Fails with 409 when no warm server is free. An organization key needs the `org:manage_pools` permission.
- `ClaimPoolServerRequest`: `friendlyName`, `mode`, `customVariables` (launch-argument overrides, sent as `argOverrides`), `idleTimeoutMinutes`, `autoDestroyOnProcessExit`, `scheduledEndTime`, with the same setters as `CreateSessionRequest`. All optional. On a claim, launch-argument values are always checked against the game's schema, also with the game owner's key.
- `SessionConnectionInfo`, `SessionConnectionPort`, `SessionConnectionInstructions`: host, main port, all player ports, join code, connection mode, launch link and the game's connection steps.
- `GameSession.ready`, `readyAt`, `readyDeadlineAt` with `IsReady()`, `GetReadyAt()` and `GetReadyDeadlineAt()`: whether, and when, the game server said it is ready for players. `ready` is null on an older API.
- `WaitForServerReady` has a new last parameter, `waitForGameReady` (default `false`, which keeps the 3.6 behaviour: return as soon as the session is Active). Pass `true` to also wait, once Active, for the game to say it is ready (`ready`). A game with no ready signal for the mode it runs never says so: the call then returns the Active session once its ready deadline has passed (about 5 minutes after the server is up) or when `maxWaitSeconds` runs out. Existing calls compile and behave unchanged.
- `OrgCreditStats.availableBalance`, `subscriptionCreditsFrozen`, `hasSubscription` and `autoBuyPack` (`AutoBuyPack { credits, price }`): fields the API already sent that the SDK did not read.
- `package.json` now depends on `com.unity.nuget.newtonsoft-json` 3.0.2, so Newtonsoft.Json is installed with the SDK. If your project already has a newer version, Unity keeps the newer one.

### Fixed
- `WaitForServerReady` (and `CreateAndWaitForMSTServer`) kept polling for the full 5 minutes when a server failed: it looked for "Failed" and "Error" statuses that the API never sends, and its own catch swallowed the error. It now stops as soon as the session is "Not Active" and throws `InvalidOperationException` with the stop reason. A failing status request is retried up to 3 times in a row and then thrown, instead of being hidden until the timeout.
- `GetOrgSubscriptionAsync` threw with an organization key whose org ID was not resolved (a client made with `new SplatterVaultClient(key)` instead of `CreateAsync`). That path reads `GET /org/subscription`, which answers a plain list, and the SDK expected `{ current, all }`. It now reads either answer and sets `current` the way the server does: the active subscription, else the newest.
- `OrgCreditStats.GetAvailableBalance()` counted subscription credits while they were frozen, so an organization could look able to pay when it was not. It now returns the API's `availableBalance`, which leaves frozen credits out (on an API that does not send it, the SDK leaves them out itself, as `CreditBalance.GetAvailableBalance()` already did).
- The Basic Examples sample did not compile: `TournamentManager` called `HasEnoughCredits` with one argument and awaited `async void` methods.
- `package.json` claimed Unity 2019.4, but the SDK uses `UnityWebRequest.Result`, which needs Unity 2020.2.

### Changed
- Minimum Unity version is now 2020.2.
- The MST sample is replaced by `SplatterVaultMSTSpawner`, a small server-side spawner for an MST master server: it starts a server (or claims one from a pool) with the master's address as launch arguments, and the game server registers its own room. The sample is now called "MST Spawner".
- The .NET test harness moved from `Tests/` to `Tests~/`. Unity skips folders whose name ends in `~`, so the harness is not imported into your project. A new `.npmignore` leaves the repository-only `CLAUDE.md` (which has no `.meta` file) out of the registry package. Installing from a registry (OpenUPM) therefore no longer warns about files without `.meta` files. A Git URL install still contains `CLAUDE.md`; Unity's warning about it is harmless.
- The repository URL is the same everywhere: `https://github.com/splattervault/unity-sdk`.

### Deprecated
- `OrgCreditStats.autoBuyCreditAmount`: the API never sent it (it sends `autoBuyPack`), so it was always null. The client now fills it from `autoBuyPack.credits`; use `autoBuyPack` instead.
- `Subscription.periodStart`: the API never sends it, so it is always null. Use `periodEnd`.

### Removed
- MST samples `MSTIntegrationExample`, `SplatterVaultMSTBridge` and `SplatterVaultSessionManager`: every MST call in them was commented out, they used the old `Barebones` namespaces, and they registered rooms from the spawning side, which is not how MST rooms work.
- The Photon Bolt sample. It was never listed in `package.json`, did not compile, and created servers from the game client, which needs the API key inside the client build.

## [3.6.0] - 2026-11-14

### Added
- `Region.MKC1` (Kansas City), a DigitalOcean region the session API already accepts.
- Vultr regions `Region.VDFW` (Dallas, TX), `Region.VORD` (Chicago, IL), `Region.VMIA` (Miami, FL) and `Region.VLAX` (Los Angeles, CA). These only work where the platform has switched that Vultr city on for your game; otherwise the create call is normally refused with a 400 error. You get one only by asking for it: a DigitalOcean region never falls back to Vultr, though a Vultr city you ask for can fall back to another Vultr city or a nearby DigitalOcean region.

### Notes
- The new members are appended to the end of the enum, so the integer values of all existing regions are unchanged (`NYC1` is still 0, `SYD1` is still 12). Unity saves `[SerializeField] Region` fields by integer value, so regions already chosen in scenes and prefabs keep pointing at the same datacenter. (3.4.0 inserted members in the middle of the enum and removed `SFO1`, which renumbered regions saved before 3.4.0; check scenes saved with 3.3.x or earlier if you have not already.)
- No wire change: `CreateSessionRequest.region` is still a plain string and the API already returns these codes, so code that passed them as strings works as before. Only `SetRegion(Region)` could not reach them.

## [3.5.0] - 2026-09-29

### Added
- `CreateSessionRequest.idleTimeoutMinutes` (nullable `int?`) and `SetIdleTimeoutMinutes(int)`. The platform stops the session once nobody has been connected for that many minutes (5–1440; the server rejects other values with 400). The clock starts when the server is ready, so a server nobody joins is stopped after that long. Pool-served sessions are returned to their pool. When omitted, nothing changes: the session is never idle-stopped. Serializes as `idleTimeoutMinutes` and is left out of the request when null.
- `GameSession` idle-monitoring fields: `idleTimeoutMinutes`, `idleMonitorState` (`starting` / `active` / `empty` / `unknown`), `idleSince` and `lastPeerSampleAt`, with `GetIdleSince()` and `GetLastPeerSampleAt()` (UTC `DateTime?`, culture-independent parsing).
- `GameSession.IsIdleTimedOut()`: true when `stopReason` is `"IDLE_TIMEOUT"`, the new stop reason for idle stops. Status strings are unchanged; an idle-stopped session is `"Not Active"`.

### Changed (server)
- `CreateSubscriptionSessionAsync` with an organization API key (`sv_org_...`) now fails with a 400 error ("Organization API keys create sessions with credits: use POST /rest/credits/sessions…") instead of an unexplained 403. It never succeeded with an org key: an organization's subscription grants monthly credits, so use `CreateCreditSessionAsync`. Personal keys are unaffected.

### Notes
- Requires server support. An older API ignores the field and the create response has `idleTimeoutMinutes == null`, so check it if you rely on the timeout.
- See the README "Idle Timeout" section for what counts as a connection and the known limitations (private-network clients, relay-only networking, server-browser queries).

## [3.4.0] - 2026-06-23

### Added
- `Region` enum now covers all 13 offered regions — added `ATL1` (Atlanta), `RIC1` (Richmond), `AMS3` (Amsterdam), `FRA1` (Frankfurt), `SGP1` (Singapore), `BLR1` (Bangalore), and `SYD1` (Sydney). Previously the enum exposed only 7 regions, so strongly-typed callers could not target most EU/APAC datacenters even though the session API accepts them.

### Breaking
- Removed the retired `Region.SFO1` value (the SFO1 datacenter is no longer offered). Code referencing `Region.SFO1` will no longer compile — use `Region.SFO2` or `Region.SFO3` instead.

## [3.3.0] - 2026-06-02

### Added
- `CreateSessionRequest.autoDestroyOnProcessExit` (nullable `bool?`) and `SetAutoDestroyOnProcessExit(bool)` setter. When `true`, the session is automatically stopped if the game server process exits (clean or crash). When omitted, the platform falls back to the per-game-type default configured by the game owner. Explicit `false` overrides a `true` game-type default.
- New session stop reason `AUTO_DESTROYED` (surfaced by the API) — distinguishes auto-destroyed sessions from `GAME_CRASH` / `PROCESS_EXIT`.

## [3.2.1] - 2026-06-01

### Fixed
- **Launch-argument overrides never reached the server.** `CreateSessionRequest.customVariables` serialized under the JSON key `customVariables`, but the API only reads `environmentVariables` (the field was renamed server-side). The C# field now carries `[JsonProperty("environmentVariables")]`, so overrides set via `AddCustomVariable` / `SetCustomVariables` are actually applied. No SDK API changes — `customVariables` and its methods keep the same names.

### Notes
- Override values are validated server-side against the game's launch-arg schema (number min/max, select options, text pattern, required). When a session is created with the **owning game's API key**, the owner may pass any value for a declared arg (server-side validation is bypassed). Flags not declared in the game's `launchArguments` are still ignored.

## [3.2.0] - 2026-04-07

### Breaking
- Removed session-level `isPublic` from `CreateSessionRequest` and `GameSession`. The backend no longer has a per-session public/private column — games that need the concept declare a boolean launchArgument with `semantic: "public"` that the session creator toggles via `customVariables`. To preserve old behavior, pass `customVariables = { "--public" = "true" }` on create (or use `request.AddCustomVariable("--public", "true")`).
- Removed `isPublic` from `MSTServerInfo` (populated from the removed session field).

## [3.1.0] - 2026-04-02

### Added
- `CreateAsync(apiKey, baseUrl)` — static factory that auto-resolves organization ID for org API keys via `GET /auth/me`
- `InitializeAsync()` — resolves auth context from the server, auto-sets `organizationId` for org keys
- `AuthContext` property — exposes the resolved auth context (type, organizationId, permissions, etc.)
- `CreateSessionAsync(request, serverType)` — unified session creation that routes to credit or subscription endpoint
- `AuthContext` model class for the `/auth/me` response
- `CreateSessionRequest.channel` field — select a build channel by name (e.g., "stable", "beta")
- `SetChannel(string)` helper on `CreateSessionRequest`
- Build Channels documentation section in README

### Changed
- `GetOrgCreditBalanceAsync` now falls back to `/org/credits` for org API keys when org ID is not explicitly set
- `GetOrgSubscriptionAsync` now falls back to `/org/subscription` for org API keys when org ID is not explicitly set
- Updated `ResolveOrgId` error message to suggest `CreateAsync()` for auto-resolution
- Updated `SimpleSessionManager` sample to use `CreateAsync` pattern

### Developer Experience
- **Org API key users no longer need to know or provide their organization ID** — `CreateAsync` handles it automatically
- Before: `new SplatterVaultClient("sv_org_key", orgId: 42)`
- After: `await SplatterVaultClient.CreateAsync("sv_org_key")`

## [3.0.0] - 2026-03-31

### Breaking Changes
- **Removed game-specific enums**: `GameType`, `PaintballMode`, `SnapshotMode`, `ValheimMode` and all `ToApiString()` extensions. The SDK no longer hardcodes knowledge of specific games.
- **`CreateSessionRequest.gameType` removed** — replaced by `gameKey`
- **`CreateSessionRequest.mode` removed** — mode is now a launch argument, pass via `AddCustomVariable()`
- **`CreateSessionRequest.gameTypeConfigKey` removed** — replaced by `gameKey`
- Helper methods removed: `SetGameType()`, `SetPaintballMode()`, `SetSnapshotMode()`, `SetValheimMode()`, `SetGameTypeConfigKey()`, `SetMode()`

### Added
- `CreateSessionRequest.gameKey` — game config key (e.g., `"sys_1774636058786_30e0fc4d"`), serializes as `gameTypeConfigKey` for the API
- `GetConfigurableArgsAsync(gameKey)` — fetch available launch arguments for a game (mode, max players, etc.)
- `StructuredLaunchArg` and `SelectOption` models for dynamic game configuration UI
- **Organization API key support** — `sv_org_` prefixed keys work across all endpoints
- Organization constructor, `GetOrgCreditBalanceAsync()`, `GetOrgSubscriptionAsync()`
- `OrgCreditStats`, `OrgSubscriptionInfo`, `SubscriptionDetails`, `CancelScheduleResult` models
- `GameSession.organizationId`, `stopReason`, `stopReasonDetails` fields
- .NET 8 integration test harness in `Tests/` directory

### Fixed
- `GameSession.stopReasonDetails` changed from `string` to `object` (API returns JSONB)

### Migration from v2.x
```csharp
// OLD (v2.x)
request.SetGameType(GameType.PaintballPlayground);
request.SetPaintballMode(PaintballMode.XBall);

// NEW (v3.0)
request.gameKey = "sys_1774636058786_30e0fc4d";  // from your dashboard
request.AddCustomVariable("-mstRoomMode", "XBall");  // mode is a launch arg

// Discover available options dynamically:
var args = await client.GetConfigurableArgsAsync(gameKey);
```

## [2.0.0] - 2026-03-20

### Breaking Changes
- `StopSessionAsync` now requires a `GameSession` object instead of a session ID, to route to the correct API endpoint based on `serverType`
- `UpdateSessionFriendlyNameAsync` now requires a `GameSession` object instead of a session ID
- `CreditBalance` fields changed from `int` to `float` to match API decimal values
- `CreditBalance.GetBalanceInHours()` replaced with `GetBalanceInHours(float creditsPerMinute)` — rates vary by server size (0.25–11.75)
- `CreditBalance.HasEnoughCredits(int)` replaced with `HasEnoughCredits(float minutes, float creditsPerMinute)`
- `GetConnectionString` no longer accepts a port parameter — uses the actual `slavePort` from the API
- Removed `JsonHelper` class (all deserialization now uses Newtonsoft.Json)

### Fixed
- **CRITICAL:** `StopSessionAsync` was calling `DELETE /game-sessions/:id` (admin-only delete endpoint) instead of `POST /credits/sessions/:id/stop` or `POST /subscriptions/sessions/:id/stop`
- **CRITICAL:** Credit balance/amount fields were `int` but API returns decimals (e.g., `19401.93`) — values were being truncated
- **HIGH:** `CreateSubscriptionSessionAsync` used `JsonUtility.ToJson` which silently dropped `Dictionary` fields (`customVariables`)
- **HIGH:** `UpdateSessionFriendlyNameAsync` called `PATCH /game-sessions/:id` (admin endpoint) instead of `PUT /{serverType}/sessions/:id/friendly-name`
- **HIGH:** All JSON deserialization used `JsonUtility` which cannot handle nullable fields, decimals, or nested objects — replaced with `Newtonsoft.Json` throughout
- `GetConnectionString` hardcoded port `7777` instead of using actual `slavePort` from API (production uses `8100`)
- `MSTServerInfo.port` hardcoded `8100` instead of reading from session

### Added
- `StopCreditSessionAsync` and `StopSubscriptionSessionAsync` for explicit endpoint control
- `StopSessionResult` class with `session`, `totalHours`, `totalCost` fields (returned by credit stop endpoint)
- `ServerSizeInfo` class (`id`, `friendlyName`, `creditsPerMinute`)
- `GameSession.hostname`, `slavePort`, `serverStoppedAt`, `serverSizeId`, `buildId`, `volumeId`, `creditsDeducted`, `serverSize` fields
- `GameSession.IsPending()`, `IsStopped()`, `GetServerPort()` helpers
- `CreditBalance.subscriptionBalance`, `adHocBalance`, `subscriptionCreditsFrozen`, `isInGracePeriod` fields
- `CreditBalance.GetAvailableBalance()` — respects frozen subscription credits
- `CreditStats.subscriptionBalance`, `adHocBalance`, `subscriptionCreditsFrozen` fields
- `Subscription.currentInstances` field
- `CreateSessionRequest.serverSizeId` field
- `Region.NYC1`, `Region.SFO2`, `Region.SFO3` enum values
- `PutAsync` HTTP method (used by friendly-name update endpoints)
- `.meta` files for all assets (deterministic GUIDs for stable references)

### Changed
- All JSON serialization/deserialization now uses `Newtonsoft.Json` consistently
- `UsageStats.creditBalance` and `creditHours` changed from `int` to `float`
- `CreditTransaction.amount` changed from `int` to `float`

## [1.1.0] - 2025-11-18

### Added
- Custom game type configuration support
- `gameTypeConfigKey` field in `CreateSessionRequest` for custom game type configs
- `customVariables` dictionary in `CreateSessionRequest` for custom variable values
- Helper methods for custom variables:
  - `SetGameTypeConfigKey(string configKey)` - Set custom config key
  - `AddCustomVariable(string name, object value)` - Add single custom variable
  - `SetCustomVariables(Dictionary<string, object> variables)` - Set multiple variables at once
  - `ClearCustomVariables()` - Clear all custom variables
- Documentation section on custom game type configurations
- Examples showing custom configuration usage with variables

### Changed
- Updated README with custom configuration examples and best practices
- Updated Models documentation to include new custom configuration fields

### Technical Details
- Fully backward compatible - all new fields are optional
- Custom variables support any object type (strings, numbers, booleans, etc.)
- Unique keys follow format: `usr_{userId}_{hash}` for user configs, `sys_{gameType}_{hash}` for system configs

## [1.0.0] - 2025-11-09

### Added
- Initial release of SplatterVault Unity SDK
- Complete API client for SplatterVault game session management
- Strongly-typed enums for game types, regions, and modes
- Full async/await support with UnityWebRequest
- Master Server Toolkit (MST) integration suite
- Comprehensive error handling and retry logic
- Session management features:
  - Create credit-based sessions
  - Create subscription-based sessions
  - Get session details
  - List user sessions
  - Stop sessions
  - Update friendly names
- Scheduling support:
  - Immediate start with/without auto-stop
  - Scheduled start with/without auto-stop
  - Flexible DateTime-based scheduling
- Credit management:
  - Check credit balance
  - Get credit statistics
  - Balance conversion (credits to hours)
- Subscription support:
  - Get subscription details
  - Usage statistics
- MST Integration:
  - Extension methods for MST compatibility
  - Automated bridge component
  - Server polling and ready detection
  - Unity Events integration
  - Auto-stop on empty server
- Example scripts:
  - SimpleSessionManager - Basic session management
  - TournamentManager - Advanced tournament scheduling
  - MSTIntegrationExample - MST integration patterns
  - SplatterVaultMSTBridge - Drag-and-drop bridge component
- Documentation:
  - Complete README with API reference
  - Installation guide
  - MST integration guide
  - Publishing guide for UPM

### Features
- Type-safe API with compile-time validation
- Game-specific mode enums (PaintballMode, SnapshotMode, ValheimMode)
- Region-specific enums (NYC3, TOR1, SFO1, LON1)
- Automatic JSON parsing and error handling
- Session state checking (IsActive, IsScheduled, IsReadyForMST)
- Connection string helpers
- MST property conversion
- Inspector-visible status fields
- Context menu helpers for debugging

### Technical Details
- Minimum Unity version: 2019.4
- .NET compatibility: .NET 4.x or .NET Standard 2.0
- No external dependencies
- Fully async/await compatible
- UnityWebRequest-based HTTP client
