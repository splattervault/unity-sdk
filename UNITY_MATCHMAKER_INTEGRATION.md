# Unity Matchmaker Integration Guide

This guide explains how to use SplatterVault game servers with Unity Matchmaker.

## Overview

Unity Matchmaker (your own UGS matchmaker) asks SplatterVault for a server for each match. You keep your queues, pools and rules in Unity Gaming Services; SplatterVault runs the game servers.

The link between the two is a small Cloud Code module, `SplatterVaultAllocator`, written in the same format as the hosting modules in Unity's [matchmaker-hosting-providers](https://github.com/Unity-Technologies/matchmaker-hosting-providers) repository. It ships with this SDK.

1. Matchmaker forms a match and calls the module's **Allocate** function. It starts a SplatterVault session for the match.
2. Matchmaker calls **Poll** until your game server says it is ready. Poll then hands Matchmaker the address players connect to.
3. Your players' clients get that address from their matchmaking ticket and connect.

This is a Unity/UGS-specific integration built on calls that already exist in the Unity, Node and Unreal SDKs (create a session, wait until it is ready, stop it, regions). It adds no new SDK methods.

## Before You Start: Two Things Your Game Server Must Do

1. **Have a GAME_READY pattern.** Poll hands a server to Matchmaker only after your game server says it is ready: a line it prints matches your game's `GAME_READY` event pattern. To add one, on your game's **Event Tracking** tab in the game console, open the **Manual Editor**, choose **Add Pattern**, pick the event type `GAME_READY` and give it a regex that matches a line your server prints once players can join (check it with the test panel, then save). The **Ready Pattern** field under Process Configuration is not enough on its own: a server started from a server pool may never see it. The session's status turns Active as soon as a new server has an address, before your game has even started, so status alone is not enough. **Without a GAME_READY pattern, allocations can time out** after `MaxAllocationSeconds`. See [Your Game Server](#your-game-server).
2. **Listen on the port SplatterVault assigns**, if your game uses room ports. Put `{{port}}` (or `{{slavePort}}`) in a launch argument on the game's **Arguments** tab, for example `-port={{port}}`, and listen on that port. It is the port Poll hands to Matchmaker.

## Where This Code Runs

The module runs in **Cloud Code** in your own UGS project. Your SplatterVault organization API key lives only in your UGS Secret Manager (as `SPLATTERVAULT_API_KEY`), never in a game build: anyone who pulls it out of a build can start and stop your servers and spend your credits. Use a key made just for this module, with only the permissions it needs (below).

Your game server and game clients never see the key. The game server needs no SplatterVault key at all; the clients get the server address from Unity Matchmaker.

## What's Included

### Cloud Code module: `Integrations~/UnityMatchmaker/modules/SplatterVaultAllocator`
- `Project/SplatterVaultAllocator.cs`: `ModuleConfig` (your settings) and the allocator with `Matchmaker_AllocateServer` and `Matchmaker_PollAllocation`
- `Project/SplatterVaultAllocatorConfig.cs`: every setting, with its default
- `Project/Client/`: the SplatterVault calls the module makes (create, list, get, stop, delete)
- `CONFIGURATION.md`: the settings in detail
- `SplatterVaultAllocator.sln`: the solution `ugs deploy` and the Unity Editor deploy

### Tests: `Integrations~/UnityMatchmaker/tests/SplatterVaultAllocatorTests`
NUnit tests of the module with a fake HTTP handler and a fake clock (no network): request shape, regions, player IPs, refusals and retries, finding a session started earlier, readiness, the time budget, clean-up, and the key never appearing in messages or logs.

Unity does not import folders whose name ends in `~`, so none of this is compiled into your game. In an installed package the folder is under `Library/PackageCache/com.splattervault.sdk@<version>/Integrations~/UnityMatchmaker`. The package cache is read-only and is replaced on updates, so **copy the whole `UnityMatchmaker` folder into your own repository before you edit or deploy it**. It is also in the [SDK repository](https://github.com/splattervault/unity-sdk).

## Quick Start

1. **Create the API key.** In the SplatterVault dashboard, open your organization's API keys and create one with only:
   - **Create sessions**
   - **Stop own sessions only** (the module stops, or deletes while it is still starting, a server that was not ready in time; both need this permission)

   Optionally limit it to this game and give it a concurrency limit. Do not give it an IP allow-list: Cloud Code does not call from addresses you choose. It does not need **Manage pools**.
2. **Add the secret.** In the Unity Dashboard, go to **Administration > Secrets** and add `SPLATTERVAULT_API_KEY` with the key as its value.
3. **Edit `ModuleConfig`.** In your copy of `modules/SplatterVaultAllocator/Project/SplatterVaultAllocator.cs`, set at least `GameKey` (your game's key from the SplatterVault game console) and `DefaultArea`:

```csharp
config.Dependencies.AddSingleton(new SplatterVaultAllocatorConfig
{
    GameKey = "your-game-key",          // from the SplatterVault game console
    DefaultArea = "us-east",            // an area id, or a region code such as NYC3
    MatchIdArgument = "-matchId",       // declare it on your game's Arguments tab first
    IdleTimeoutMinutes = 15,
    AutoDestroyOnProcessExit = true,
    MaxAllocationSeconds = 300,         // keep the pool's ticket timeoutSeconds at least this long
});
```

4. **Deploy.** With the .NET SDK and the UGS CLI set up for your project and environment, run this from the folder that contains `modules` (your copy of `UnityMatchmaker`):

```sh
ugs deploy modules/SplatterVaultAllocator
```

   Per Unity's docs, the CLI's service account needs the **Unity Environments Viewer** and **Cloud Code Editor** roles. Or, in the Unity Editor with the Cloud Code and Deployment packages, create a **Cloud Code C# Module Reference** pointing at `SplatterVaultAllocator.sln` and deploy it from the Deployment window.
5. **Point the pool at the module.** In the Unity Dashboard, open **Matchmaker > Queues**, open your pool and set its hosting to **Hosting via Cloud Code**:

| Field | Value |
|---|---|
| Module Name | `SplatterVaultAllocator` |
| Allocate Function Name | `Matchmaker_AllocateServer` |
| Poll Function Name | `Matchmaker_PollAllocation` |

   In a `.mmq` queue file these are `matchHosting` with `"type": "CloudCode"`, `moduleName`, `allocateFunctionName` and `pollFunctionName`.
6. **Match the timeouts.** Set the pool's ticket `timeoutSeconds` to at least `MaxAllocationSeconds` (300 by default); with `AllowReadyDeadlineFallback` on, to about 420 (720 for a game with browser TLS, see [the ready deadline fallback](#the-ready-deadline-fallback)). The module stops a server that was not ready in time only from a Poll call, and Matchmaker stops polling once the ticket times out: with a shorter ticket timeout, such a server keeps running until `IdleTimeoutMinutes` stops it.

## Settings

All settings are on `SplatterVaultAllocatorConfig`, set in `ModuleConfig.Setup()`. [CONFIGURATION.md](Integrations~/UnityMatchmaker/modules/SplatterVaultAllocator/CONFIGURATION.md) describes each one.

| Setting | Default | What it does |
|---|---|---|
| `GameKey` | `"your-game-key"` | Required: your game's key from the game console. |
| `DefaultArea` | `"us-east"` | Area id or region code when nothing below matches. |
| `AreaByRegion` | empty | QoS region → area or region code (checked first; keys ignore case). |
| `AreaByPool` | empty | Pool name → area or region code (checked second; keys ignore case). |
| `PlayerIpCustomDataKey` | `"player_ip"` | Ticket `CustomData` key with each player's public IP; null turns it off. |
| `MatchIdArgument` | null | Launch argument that receives the match id (declare it on the Arguments tab). |
| `ExtraArguments` | empty | Fixed launch-argument values. |
| `ServerSizeId`, `Channel` | null | Server size and build channel. |
| `IdleTimeoutMinutes` | `15` | A server with no players for this long stops itself. |
| `AutoDestroyOnProcessExit` | `true` | The session ends when your server exits. |
| `FriendlyNamePrefix` | `"mm-"` | Session name = prefix + match id; also how a session started earlier is found. |
| `MaxAllocationSeconds` | `300` | How long Poll waits for ready before it cleans up and fails. |
| `AllowReadyDeadlineFallback` | `false` | Also hand out a server whose ready deadline has passed (see below for the risk and the ticket timeout it needs). |
| `PreferIpAddress` | `true` | Hand out the server's IP address when the connection's host is a host name. |
| `RequireSecureUrl` | `false` | Browser games: wait for the `wss://` address and pass it in `customData["url"]`. |
| `RequestTimeoutSeconds` | `10` | Timeout of one SplatterVault request. |
| `ApiBaseUrl` | `https://splattervault.com/rest` | API base; must be https (http only for localhost). |

## Regions

For each match the module picks where the server starts, in this order:

1. **QoS region**: the value Unity Matchmaker puts in `MatchProperties["Region"]`, looked up in `AreaByRegion`. Per Unity's docs, that value comes from Unity's QoS regions; with a host other than Multiplay, check which values your queue actually produces (they can also be empty) before you rely on this mapping.
2. **Pool**: the matched pool's name, looked up in `AreaByPool`. Use this with one pool per region in your queue.
3. **`DefaultArea`**.

Each value is a SplatterVault area id (`us-east`, `us-central`, `us-west`, `europe`, `southeast-asia`, `south-asia`, `oceania`, and `latam` only where SplatterVault has enabled it for your game) or a region code such as `NYC3`. With an area, SplatterVault picks the best available region inside it and the server never leaves that area. A `latam` warm pool is set up by SplatterVault (ask us); without one, every `latam` match starts a new server.

**Send player IPs.** To place servers near the players inside an area, have each client put its public IP address in its ticket's `CustomData` under `player_ip` (or the key you set in `PlayerIpCustomDataKey`). The module sends up to 32 of them, repeats included (two players behind one address count twice); SplatterVault uses them to choose the region and never stores them. **Without player addresses, SplatterVault places a server inside an area from Cloud Code's own address, not your players'**, and the module logs a warning for each such match. Either send `player_ip`, or map to region codes (such as `NYC3`) instead of areas. For the same reason, the region code `AUTO` is only sent when the match has player addresses; otherwise the module uses `DefaultArea`.

`client.GetRegionAreasAsync(gameKey: "your_game_key")` (or `GET /regions/areas?gameKey=...`) lists the areas and regions your game can use.

## Warm Servers

A new server takes about a minute or more to boot before your game even starts, so keep servers of your game warm in a SplatterVault **server pool** with its **Auto-claim** setting on. A normal session for the same game, server size and area is then served from the pool when a warm server is free; otherwise a new server starts as usual. The module needs nothing extra for this: it keeps sending the same create. The module's key does not need the **Manage pools** permission.

If you set `Channel` (or otherwise pin a build), only a pool running that build can serve the match; without one, every match starts a new server.

## Your Game Server

SplatterVault starts your server build with the launch arguments declared on your game's **Arguments** tab. For Unity Matchmaker:

1. **Read the match id.** Set `MatchIdArgument` (for example `-matchId`) and declare that flag on the Arguments tab. SplatterVault ignores flags the game does not declare, without an error.
2. **Listen on the port SplatterVault gives you.** If your game uses room ports, put `{{port}}` or `{{slavePort}}` in a launch argument (for example `-port={{port}}`) and listen on that port; it is the port Poll hands to Matchmaker (`connection.primaryPort`). A game with a fixed game port set in the game console uses that port instead.
3. **Add a GAME_READY pattern (required).** On your game's **Event Tracking** tab in the game console, open the **Manual Editor**, choose **Add Pattern**, pick the event type `GAME_READY` and give it a regex that matches a line your server prints once players can join (check it with the test panel, then save). Poll hands the server to Matchmaker only after that line. The **Ready Pattern** field under Process Configuration is not enough on its own: a server started from a server pool may never see it. Without a GAME_READY pattern, Poll may never see the server as ready, and the allocation fails after `MaxAllocationSeconds`.
4. **Create the match session first (Multiplayer Services clients).** Clients that use `MultiplayerService.Instance.MatchmakeSessionAsync` join the session whose id is the match id, and do not retry if it does not exist yet. So before printing the ready line, the server signs in with a UGS service account and creates that session. The outline below follows Unity's docs; check them for the exact server-side APIs and options of your package version:

```csharp
// Game server (dedicated server build). Outline only, per Unity's "Game server hosting support" docs.
string matchId = ReadArg("-matchId");
await UnityServices.InitializeAsync();
await ServerAuthenticationService.Instance.SignInWithServiceAccountAsync(serviceAccountKeyId, serviceAccountSecret);
var session = await MultiplayerServerService.Instance.CreateMatchSessionAsync(matchId, sessionOptions);
Debug.Log($"Match ready: {matchId}");   // your GAME_READY pattern matches this line
```

5. **Backfill (optional).** Per Unity's docs, backfill uses the same service account, with the **Matchmaker Backfill Admin** role. Pass its key id and secret to the server as **Hidden** launch arguments set in the game console: Hidden values are not returned with the session, and SplatterVault accepts them only from a key of the organization that owns the game. Never put the service account key in a game client.
6. **Exit when the match ends.** With `AutoDestroyOnProcessExit` on (the default), the session ends when your server exits. `IdleTimeoutMinutes` stops a server nobody joined.

Clients that read their ticket through the Matchmaker REST API (`GET /v2/tickets/status`) get the `ip` and `port` directly and have no match-session step; the GAME_READY pattern still decides when they get them.

### What clients receive

The assignment is `IpPort(ip, port, customData)`:

- `ip`: the server's IP address. When the session's connection host is a host name, the module hands out the server's IP instead, since Unity clients on an IpPort assignment need an IP (turn this off with `PreferIpAddress = false`).
- `port`: the port players join on.
- `customData`: `sessionId`, `host` (the connection's host name or address), and when the session has them `url` (the `wss://` address, for browser games), `code`, `password`, and every named port as `port_<id>` (for example `port_query`).

**Browser games:** set `RequireSecureUrl = true`. Poll then waits until the session has its `wss://` address and always passes it in `customData["url"]`; connect to that, never to `ip`.

### The ready deadline fallback

`AllowReadyDeadlineFallback = true` also hands out a server once its ready deadline (about 5 minutes after the server is up) has passed, even though the game never said it was ready. Use it only for a game that cannot print a ready line. Players may then reach a server that is not accepting them yet, and clients on `MatchmakeSessionAsync` fail outright if the server has not created the match session by then (they do not retry). Since a new server takes a minute or more to boot, the deadline also adds minutes to every match.

The deadline (300 seconds after the server is up, 600 for a game with browser TLS) always falls after `MaxAllocationSeconds` (300 by default), so with the fallback on, Poll keeps waiting for a server that is up until 15 seconds past its deadline, at most 15 minutes past `MaxAllocationSeconds`. Matchmaker stops polling at the ticket timeout, so **set the pool's ticket `timeoutSeconds` to about 420 (7 minutes), or 720 (12 minutes) for a game with browser TLS**, and more if your servers take over two minutes to come up. With a shorter ticket timeout the fallback never fires: the ticket fails and the server keeps running until `IdleTimeoutMinutes` stops it.

## How a Match Is Allocated

- **Allocate** first checks for a session this module already started for the match (Matchmaker may call Allocate again when it never got the first answer), using `GET /credits/sessions?status=Pending,Active` and the session name `FriendlyNamePrefix + matchId`. If one exists, it uses it; otherwise it creates one.
- A create refused with 408, 429 or 503 started nothing, so it is sent once more (after the `Retry-After` the API asked for, when that fits in the call). If it is refused again, Allocate returns an error.
- A create whose answer was lost (a timeout, a network error, a 500, 502 or 504, or an answer that cannot be read) is **never sent again**. The module waits about a second and looks the session up by name instead.
- Every call of one invocation shares a 12-second budget (Cloud Code ends an invocation at 15 seconds), and the secret read gets at most 3 seconds.
- **Poll** reads the session until it is Active, its game said it is ready, and it has a host and a port. Past `MaxAllocationSeconds` (with `AllowReadyDeadlineFallback`, past the session's ready deadline for a server that is up), Poll stops the session if it is Active, or deletes it if it is still starting, then returns an error.

Per Unity's docs, each Allocate and each Poll is a Cloud Code invocation and counts toward your Cloud Code usage; a server that takes longer to become ready means more polls.

## Client Versions

- **Multiplayer Services 2.1 or later** (`com.unity.services.multiplayer`): use **Hosting via Cloud Code**. Clients receive the address the module returned.
- **Multiplayer Services 1.2.x**: these clients cannot read that answer (they fail with `Failed to lookup discriminator value for None`). Either update them to 2.1+, or use Matchmaker's **Backward Compatible** mode for them: the deprecated Multiplay hosting type with a Cloud Code override set to the same module and function names. The module itself does not change.

## Troubleshooting

### Every ticket fails with "GameKey is not set"
- Set `GameKey` in `ModuleConfig.Setup()` to your game's key from the SplatterVault game console, then deploy again.

### "ApiBaseUrl must use https"
- Leave `ApiBaseUrl` at `https://splattervault.com/rest`. Plain http is allowed only for localhost and 127.0.0.1.

### "Could not read the secret SPLATTERVAULT_API_KEY" or "took longer than 3 s"
- Add the secret under **Administration > Secrets** in the same UGS environment the module runs in. The name must match exactly. A slow read is retried with the next allocation.

### "SplatterVault 401" or "SplatterVault 403"
- 401: the key is wrong, revoked or expired. Create a new one and update the secret.
- 403: the key lacks **Create sessions**, may not start this game or this server size, or has an IP allow-list (remove it: Cloud Code calls from addresses you do not choose).

### "SplatterVault 429"
- The key reached its concurrency limit or its starts-per-minute limit. The module already asked once more; raise the limit on the key, or stop servers you no longer need.

### "SplatterVault 400"
- Usually an unknown area or region, a server size the game does not have, or a launch-argument value that does not fit the argument. The message says which.

### A launch argument has no effect
- The flag must be declared on the game's Arguments tab, spelled exactly the same. Undeclared flags are ignored without an error. Hidden arguments are accepted only from a key of the organization that owns the game.

### "was not ready within 300 s"
- Most often: the game has no GAME_READY pattern on its Event Tracking tab (a Ready Pattern under Process Configuration alone is not enough), or the pattern never matches a line your server prints. Check the session's game log in the SplatterVault dashboard.
- Or the server never got a port: check that it is launched with `{{port}}` or `{{slavePort}}` and listens on it.
- New servers take a minute or more to boot; use a warm pool. Raise `MaxAllocationSeconds` (and the ticket `timeoutSeconds` with it) only if your server really needs longer to start.

### "ended before it was ready (stop reason: ...)"
- The server stopped while starting, for example `GAME_CRASH`. Check the session's game log and your credit balance.

### Servers start in the wrong region
- Without player IPs, a server in an area is placed from Cloud Code's own address (the module logs a warning). Send `player_ip` in ticket `CustomData`, or map to region codes.

### Clients get an address but cannot join
- Clients on `MatchmakeSessionAsync`: the server must create the match session (step 4 above) before it prints the ready line.
- Check that the server listens on the `{{port}}` value and that the GAME_READY pattern matches a line printed after it is listening.
- Browser games: set `RequireSecureUrl` and connect to `customData["url"]`.

### Servers keep running after the match
- Make the server exit when the match ends, with `AutoDestroyOnProcessExit` on. `IdleTimeoutMinutes` stops servers nobody joined.
- A server that was never ready is cleaned up only while Matchmaker still polls: keep the ticket `timeoutSeconds` at least `MaxAllocationSeconds` (about 420, or 720 for browser TLS, with `AllowReadyDeadlineFallback` on).

## Support

- SplatterVault SDK: see `README.md`
- Module settings: see `Integrations~/UnityMatchmaker/modules/SplatterVaultAllocator/CONFIGURATION.md`
- Unity Matchmaker: see Unity's Matchmaker and Cloud Code documentation
- Issues: report via Discord `/reportbug`

## License

This integration is provided as-is for use with SplatterVault and Unity Gaming Services.
