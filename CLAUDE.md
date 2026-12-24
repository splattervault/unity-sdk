# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Project Overview

SplatterVault Unity SDK — Official C# SDK for Unity game developers to create and manage dedicated game servers through the SplatterVault (ppg-vpl) API. Supports credit-based and subscription-based sessions, organization billing, game configuration discovery, and Master Server Toolkit (MST) integration.

## Ecosystem Context

This SDK consumes the ppg-vpl backend API (`../ppg-vpl/api/`). It is one of several consumers:

- **ppds-ux** (`../ppg-vpl/ppds-ux/`) — Primary web frontend (full API surface)
- **vpl-ux** (`../vpl-ux/`) — Third-party league frontend (league/team/matchup subset)
- **dedicatedServer** (`../ppg-vpl/dedicatedServer/`) — Game server wrapper (Socket.IO)

**When API endpoints change** in `../ppg-vpl/api/`, this SDK's `SplatterVaultClient.cs`, `Models.cs` and the operation table `Runtime/Server/SvServerOperations.cs` may need updates (`Tests~/SplatterVault.Core.Tests/ServerContractTests.cs` fails when the table drifts from `Tools~/sdk-mock/studio-api.json`).

## Repository Structure

```
Core/                              — SplatterVault.Core assembly (noEngineReferences: no UnityEngine), SDK 4.0 game-client side
├── SvHttp.cs, SvApiException.cs, SvJson.cs, SvRetryPolicy.cs, SvIdempotency.cs, SvSecureStore.cs
├── Players/                       — SvPlayers (entry), SvAuth, SvPlayerDataApi + SvDataOps, SvStoreApi, SvModels, SvPipeline
Runtime/                           — SplatterVault.Runtime assembly (references Core)
├── SplatterVaultClient.cs         — Server/tools API client (API key; all v3 HTTP methods)
├── SplatterVaultClient.Unity.cs   — Unity-only half of the client (default UnityWebRequest transport, WebGL refusal)
├── Models.cs                      — v3 request/response models
├── Server/                        — engine-free server/tools layer: SvServerOperations (the 67-operation table, Node's retry modes), SvServerHttp (the sender: key header, retries, timeouts, errors), SvClientOptions, SessionWait (WaitUntilReadyAsync), Studio{Players,Data,Store,Voice}Client (compiled only under UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO; their request/answer models are unguarded and exist in every build)
├── GameServer/                    — SessionEnvironment, GameServerTls (PEM cert/key from SV_TLS_CERT_FILE / SV_TLS_KEY_FILE, DER pair check that works on Unity's Mono), GameServerTlsWatcher
├── Tokens/                        — PlayerTokenVerifier (offline Ed25519 in plain C#, JWKS cache), VerifyPlayerTokenAsync's engine
├── MSTExtensions.cs               — Master Server Toolkit integration
├── SplatterVault.Runtime.asmdef   — Unity assembly definition
├── Players/                       — UnityWebRequestTransport, SvUnityPlatform (registers defaults at startup), Android Keystore, iOS Keychain, Windows DPAPI stores
├── Plugins/iOS/SplatterVaultKeychain.mm — Keychain native plugin
├── AssemblyInfo.cs                — [assembly: AlwaysLinkAssembly]: the linker always processes Runtime, so the SvUnityPlatform start-up hook survives stripping
├── link.xml                       — keeps Core whole + the v3 JSON models and start-up hook (add new v3 model types here); Unity ignores link.xml inside packages, so Editor/SvLinkXmlProvider.cs (IUnityLinkerProcessor) hands it to the linker in every IL2CPP build
Editor/                            — SplatterVault.Editor assembly (Editor only)
├── SvLinkXmlProvider.cs           — IUnityLinkerProcessor: hands Runtime/link.xml to the linker in every IL2CPP build
Samples~/
├── PlayerAccounts/, PlayerData/, Store/, PlatformSignIn/ — game client samples (no API key; Meta/Steam behind SV_META_PLATFORM / STEAMWORKS_NET)
├── BasicExamples/, MSTIntegration/, VoiceServer/ — server/tools code only: #if UNITY_SERVER || UNITY_EDITOR, key from SPLATTERVAULT_API_KEY
Tests~/                            — Unity skips folders ending in ~ (no .meta files needed, nothing imported)
├── SplatterVault.Core.Tests/      — dotnet test (MSTest), 629 tests: the real Core sources plus Runtime/Models.cs, Runtime/Server, Runtime/GameServer and Runtime/Tokens (engine-free) with a fake transport; per-operation call tests, a contract test against Tools~/sdk-mock/studio-api.json, a check that every model is in Runtime/link.xml; never talks to a server. Run under Unity's own Mono instead of .NET, two tests differ and neither is a bug in the package: `PlayerTokenTests.MatchesTheNodeSdkOnEveryFixtureCase` (Mono decodes the bytes ED A0 80 to 2 replacement characters, .NET and Node to 3, so only the text of a malformed `gk` differs) and `UniqueTempFileTests.EachWrite_UsesItsOwnTempName` (Mono's FileSystemWatcher misses a file created and removed at once). Do not relax them; the package's own run is .NET
├── SplatterVault.Tests/           — DEPRECATED, to be deleted (owner): the old .NET 8 harness with its own stale copy of the client; do not run it or add to it
Integrations~/UnityMatchmaker/     — Unity Matchmaker Cloud Code module in Unity's matchmaker-hosting-providers layout (modules/SplatterVaultAllocator: ModuleConfig + IMatchmakerAllocator, plain HttpClient, net9.0; tests/SplatterVaultAllocatorTests: NUnit + Moq, fake handler). Self-contained: never links SDK sources. Test locally on .NET 8: `dotnet test -p:TargetFramework=net8.0 -rp:TargetFramework=net8.0`. Guide: UNITY_MATCHMAKER_INTEGRATION.md
.npmignore                         — keeps repo-only files without a .meta (CLAUDE.md, .gitignore) out of the registry package (npm pack, as OpenUPM builds it); add any new top-level file without a .meta here, and repeat .gitignore rules here (npm skips .gitignore once .npmignore exists)
```

## API Key Rule

The API key belongs only on an always-on server, a studio's own backend, or editor/build tools. Never on a match room (game environment secrets are readable in several places on match servers) and never in a game client build, a serialized field, scene, prefab or ScriptableObject: anyone who extracts it can start/stop the org's servers and spend its credits. One least-privilege key per purpose (permission subset, allowed games, allowed IPs, expiry). Do not name the variable `SV_*` when you store it as an always-on server secret (always-on servers refuse `SV_*` names and reserve `SV_API_KEY`). Samples and docs read `SPLATTERVAULT_API_KEY` inside `#if UNITY_SERVER || UNITY_EDITOR`. The studio calls (`StudioPlayers`, `StudioData`, `StudioStore`, `StudioVoice` and the six player-server methods) compile only under `UNITY_SERVER`, `UNITY_EDITOR` or the opt-in define `SPLATTERVAULT_STUDIO`; the rest of `SplatterVaultClient` is not guarded. Game clients use `SvPlayers` (player sign-in, SDK 4.0), which never accepts or sends an API key (the pipeline strips any `X-API-Key` header); a match room checks player tokens with the keyless `PlayerTokenVerifier` (`client.VerifyPlayerTokenAsync` is the same check for a backend that already has a client).

## Package Info

- Package name: `com.splattervault.sdk`
- Version: 4.3.0 (`main` carries the 4.x line; OpenUPM builds the package from release tags, so 4.3.0 appears there once the `v4.3.0` tag is pushed)
- Unity requirement: 2020.2+ (`UnityWebRequest.Result`)
- Runtime dependency: `com.unity.nuget.newtonsoft-json` 3.0.2 (declared in package.json; its DLL is auto-referenced, so the asmdef lists no reference)
- Install via Unity Package Manager: `https://github.com/splattervault/unity-sdk.git` (a move to a `splattervault` GitHub org is planned: keep this URL identical in package.json, README, INSTALLATION and here so it is one find/replace)

## API Endpoints Consumed

All requests use API key authentication via `X-API-Key` header (not JWT Bearer tokens), except the public `GET /regions/areas`, which carries the key only with a `gameKey` (see Regions). Base URL defaults to `https://splattervault.com/rest`.

### Session Management

- `POST /credits/sessions` — Create credit session
- `POST /subscriptions/sessions` — Create subscription session
- `GET /game-sessions/{id}` — Get session by ID (also answers `connection`; an older API leaves it out, so `GetJoinPort()` falls back to `slavePort`)
- `GET /game-sessions/my-sessions` — List user's sessions (personal key)
- `GET /credits/sessions` — List credit sessions (org key)
- `GET /subscriptions/sessions` — List subscription sessions (org key)
- `POST /credits/sessions/{id}/stop` — Stop credit session (returns billing)
- `POST /subscriptions/sessions/{id}/stop` — Stop subscription session
- `PUT /credits/sessions/{id}/friendly-name` — Update credit session name
- `PUT /subscriptions/sessions/{id}/friendly-name` — Update subscription session name
- `PUT /credits/sessions/{id}/schedule` — Update credit session schedule
- `PUT /subscriptions/sessions/{id}/schedule` — Update subscription session schedule
- `POST /credits/sessions/{id}/cancel-schedule` — Cancel scheduled credit session
- `POST /subscriptions/sessions/{id}/cancel-schedule` — Cancel scheduled subscription session

### Credits & Billing

- `GET /credits` — Personal credit balance
- `GET /credits/stats` — Credit statistics with recent transactions

### Subscriptions

- `GET /subscriptions` — Subscription details (current + all)
- `GET /subscriptions/usage` — Usage stats (instances, balance, limits)

### Organization

- `GET /organizations/{orgId}/credits` — Org credit balance
- `GET /organizations/{orgId}/subscription` — Org subscription info

### Auth Context
- `GET /auth/me` — Resolve authenticated caller's context (org ID, permissions for org keys; user info for user keys)

### Organization (org-key-friendly aliases)
- `GET /org/credits` — Org credit balance (no org ID needed in URL for org API keys)
- `GET /org/subscription` — Org subscription info (no org ID needed in URL for org API keys). Answers a bare array (newest first), unlike `/organizations/{orgId}/subscription` (`{ current, all }`); `GetOrgSubscriptionAsync` reads both and picks `current` as the server does (first `"active"`, else newest)

### Server Pools

- `POST /server-pools/{id}/claim` — Claim a warm pool server (`ClaimPoolServerAsync`). Body: friendlyName, mode, argOverrides, idleTimeoutMinutes, autoDestroyOnProcessExit, scheduledEndTime. Answer: `{ sessionId, serverInstanceId, connection }`; the SDK models all three (`PoolClaimResponse.serverInstanceId` is public). Request body also takes presetId, configFileOverrides, isLive, shareConnectionInfo, streamUrl, shareTargets, organizationId, ttlSeconds. Org keys need `org:manage_pools`. 409 = no warm server free.

### Regions

- `GET /regions/areas?gameKey=&for=pools` — Region areas (`GetRegionAreasAsync`): `{ areas: [{ id, label, regions }] }`. Public; the `X-API-Key` header goes only with a `gameKey` and never with `for=pools` (`RegionAreasRequest` in Models.cs builds path + key decision, unit-tested), mirroring the Node SDK's `regions.areas`.
- `POST /regions/player-areas` — Player areas (`GetPlayerAreasAsync`, `GetPlayerAreaAsync`): `{ playerIps, areas? }` → `{ players: [{ ip, located, area, region, countryCode, vpn }] }` (`vpn`: a hint, not proof, that the address's network is on SplatterVault's VPN, hosting/cloud and some-Tor list; never block on it alone; independent of `located`; false from an older API). Sent WITH the key; server or matchmaker only (`PlayerAreasRequest` in Models.cs validates and builds the body, unit-tested). Mirrors the Node SDK `regions.playerAreas`.
- Player servers (org key, server side only; `PlayerServersRequest` in Models.cs validates and builds each request, unit-tested; a refusal is an `SvApiException` with `BuyUrl`, built by `ApiFailure`): `POST /studio/player-connect` (`StartPlayerConnectAsync`), `POST /studio/player-connect/exchange` (`ExchangePlayerConnectAsync`), `GET /studio/players/{playerId}/connection?gameId=` (`GetPlayerConnectionAsync`), `POST /studio/players/{playerId}/servers` (`StartPlayerServerAsync`; body field is `requestedArea`), `GET /studio/players/{playerId}/servers?gameId=` (`ListPlayerServersAsync`), `POST /studio/players/{playerId}/servers/{sessionId}/stop` (`StopPlayerServerAsync`).

- Parity with the Node SDK 0.8.0 (operation table in `Runtime/Server/SvServerOperations.cs`, checked against `Tools~/sdk-mock/studio-api.json`):
  - Regions and pools: `POST /regions/nearest` (`GetNearestRegionsAsync`, public, no key sent), `GET /regions/ready-times` (`GetReadyTimesAsync`), `GET /server-pools` (`ListServerPoolsAsync`).
  - Session lists: `GET /credits/sessions` and `/subscriptions/sessions` with `organizationId`, `status` (`ListCreditSessionsAsync`, `ListSubscriptionSessionsAsync`), `GET /game-sessions/my-sessions` with `gameType`, `status` (`ListMySessionsAsync`); `GET /game-sessions/{id}?slim=true` (`WaitUntilReadyAsync`).
  - Player tokens: `GET /player-auth/keys` (public keys, no API key; `VerifyPlayerTokenAsync`, `PlayerTokenVerifier`).
  - Studio players (`client.StudioPlayers`): `POST /player-auth/studio`, `POST /player-auth/studio/import`, `DELETE /player-auth/studio/players/{playerId}`.
  - Studio data (`client.StudioData`): `/studio-data/games/{gameId}/players/resolve`, `/players/{playerId}/data` (GET, PATCH, DELETE), `/data/get`, `/data/write`, `/game-data` (GET, PATCH), `/import`, and `GET /studio-data/erased-players`.
  - Studio store (`client.StudioStore`): `GET /store/studio/catalog`, `/store/studio/players/{player}` (+ `/history`, `/grants`, `/consume`, `/purchases`, `/items/{instanceId}`, `/reversals`, `/platform-purchases/meta`) and `/store/studio/imports/{catalog,holdings}`; changes carry an `Idempotency-Key`.
  - Studio voice (`client.StudioVoice`): `POST /organizations/{orgId}/voice/sessions/{sessionId}/grants`, `DELETE|PATCH .../participants/{participantId}`, `POST .../participants/{participantId}/{mute,unmute,kick}`, `POST .../participants/batch`. Refusal codes come from `errors[0].code` (only when the body has no string `error`). Grant, revoke, kick and batch are never resent; mute, unmute and update are.
  - Every request sends `Accept: application/json`; `/auth/me` is the one route outside the table (`SvServerOperations.AuthMe`).

### Game Configuration

- `GET /game-types/{gameKey}/configurable-args` — Discoverable launch arguments (type, options, min/max, validation)

### Player services (SvPlayers, player token `Authorization: Bearer`, no API key)

- `/player-auth/{xsolla,meta,steam,playfab,supabase}`, `/splattervault/activation` + `/splattervault/activation/poll` (Sign in with SplatterVault, `SignInWithSplatterVaultAsync`: device flow, the SDK's own poll loop by the rules shared with the Godot and Unreal SDKs: the API's interval, +5 s or the longer named interval on `slow_down`, doubling back-off up to 60 s after failed asks, no ask at the code's end, a cancel answers at once and abandons the ask in flight (a late approval is signed out); the device code stays in memory; renewable like email: refresh/restore/owner checks accept `email` and `splattervault`, the refreshed method comes from the new token's `amr`), `/email/code`, `/email/code/verify`, `/email/password`, `/refresh`, `/sign-out`, `/device/new`, `/device`, `GET|DELETE /me`, `POST|DELETE /link/:provider` (email: `/link/email`, `/link/email/code`, and `POST /link/email/remove` for removal: `RemoveEmailAsync` sends it and falls back once to `DELETE /link/email` on a 404 from an older API), `PUT /me/password`
- `/player-data/me` (GET, PATCH ops), `/player-data/game` (ETag), `/player-data/games/:game/public` (no credential)
- `/store/catalog`, `/store/me`, `/store/me/history`, `/store/me/purchases`, `/store/me/consume` (Idempotency-Key), `/store/me/platform-purchases/meta`
- Errors `{ error, message, details? }`; act on `error`. Bodies must be `application/json`.

## Key Models (Runtime/Models.cs)

- `CreateSessionRequest` — Session creation payload (`gameKey` serialized as `gameTypeConfigKey`, `customVariables` serialized as `environmentVariables` — both via `[JsonProperty]`; plus region, channel). `region` is a region code, `"AUTO"` or an area id (`SetRegionArea`); `playerIps` (AUTO/area only, at most 32) is left out when null or empty (`ShouldSerializeplayerIps`)
- `GameSession` — Session response (status strings: `"Active"`, `"Pending"`, `"Scheduled"`, `"Not Active"`; serverType: `"Credit"`, `"Subscription"`; readiness `ready` (bool?, null on older APIs), `readyAt`, `readyDeadlineAt`; `connection` (`SessionConnectionInfo`, null until the server has an address). Where players join: `GetJoinHost()` = `connection.host` else `slaveIp`; `GetJoinPort()` = `connection.primaryPort` when `connection` is present (null while not known), else `slavePort`. `slavePort` is the room port the server leased (8100+), the join port only for games launched with `{{slavePort}}`/`{{port}}`. `GetServerPort()` is `[Obsolete]` (`GetJoinPort() ?? 8100`); MST `ipAddress` stays `slaveIp`)
- `GameSession.requestedArea` — the area the create named (null otherwise); `region` is always the real region
- `RegionArea` — static string constants for the area ids (`UsEast` = "us-east", ..., `All`); never add areas to `enum Region`. `RegionAreasResponse` / `RegionAreaInfo` — the `/regions/areas` answer
- `ClaimPoolServerRequest` / `PoolClaimResponse` / `SessionConnectionInfo` — Pool claim request, answer and player connection details
- `CreditBalance` — Balance with `GetAvailableBalance()` helper (handles frozen subscription credits)
- `StopSessionResult` — Billing info (totalHours, totalCost)
- `StructuredLaunchArg` — Game config arg definition (types: select, number, text, boolean, hidden)
- `OrgCreditStats` / `OrgSubscriptionInfo` — Organization billing models. `OrgCreditStats.GetAvailableBalance()` returns the API's `availableBalance` (frozen subscription credits left out); `autoBuyPack { credits, price }` is what the API sends (`autoBuyCreditAmount` is obsolete, filled from it); `Subscription.periodStart` is obsolete (never sent)
- `ApiResponse<T>` / `ApiError` — Standard API envelope
- `Region` enum — 21 regions: 14 DigitalOcean (NYC1, NYC3, ATL1, RIC1, TOR1, SFO2, SFO3, LON1, AMS3, FRA1, SGP1, BLR1, SYD1, MKC1) plus 7 Vultr (VDFW, VORD, VMIA, VLAX, VSAO, VMEX, VSCL; only where the platform has switched that Vultr city on for the game: the API normally answers 400 otherwise; a DigitalOcean region never falls back to Vultr). Append new members at the end only: Unity saves `[SerializeField] Region` fields by integer value, and the test copy in `Tests~/SplatterVault.Tests/Models.cs` must match (a model test checks)

## Authentication

Uses API key auth (`X-API-Key` header), NOT JWT Bearer tokens:

- **Personal keys**: `sv_...` prefix — bills to personal credits
- **Organization keys**: `sv_org_...` prefix — auto-detected via `StartsWith("sv_org_")`, auto-injects `organizationId` on session creation. Use `CreateAsync()` to auto-resolve org ID from the key via `GET /auth/me`.

The API key middleware in ppg-vpl API resolves the key to a user context server-side. This is different from how ppds-ux and vpl-ux authenticate (which use JWT from login flow).

## Important Conventions

1. **JSON serialization** — Uses Newtonsoft.Json with `NullValueHandling.Ignore`. The `gameKey` field serializes as `gameTypeConfigKey` via `[JsonProperty]`.
2. **Status string constants** — The SDK hard-codes status checks: `IsActive()` checks `== "Active"`, `IsPending()` checks `== "Pending"`, etc. If these status values change in the API, the SDK breaks.
3. **Dual callback + async pattern** — All methods return `Task<T>` AND accept optional `onSuccess`/`onError` callbacks for Unity coroutine compatibility.
4. **Org key auto-routing** — `GetMySessionsAsync()` fetches from different endpoints depending on whether it's a personal or org key.
5. **UnityWebRequest** — All HTTP done via `UnityWebRequest` (not HttpClient), required for Unity's threading model.

## API Change Impact

If the ppg-vpl API changes any of the consumed endpoints:

- **Response field renames/removals** — Update `Models.cs` (fields are deserialized by name)
- **Status enum changes** — Update `IsActive()`, `IsPending()`, `IsScheduled()`, `IsStopped()` in `GameSession` class
- **Endpoint path changes** — Update URL strings in `SplatterVaultClient.cs`
- **Auth mechanism changes** — Update `SetRequestHeader("X-API-Key", apiKey)` calls
- **New required request fields** — Update `CreateSessionRequest` and any other request models

## Build/Test Commands

This is a Unity package; Runtime and the samples are built inside Unity projects that import it. The engine-free core has unit tests: `cd "Tests~/SplatterVault.Core.Tests" && dotnet test` (fake transport, no server). Never run the old `Tests~/SplatterVault.Tests` harness casually: it targets production (its `--models-only` mode is offline).
