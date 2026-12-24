# SplatterVault Unity SDK

Official Unity SDK for the SplatterVault platform. **Current version: 4.3.0** (stable). The `main` branch carries the 4.x line; pin a release tag such as `#v4.3.0` when you install from git. Two parts:

- **Game clients** (`SvPlayers`, SDK 4.0): sign players in (Meta Quest, Steam, Xsolla, PlayFab, Supabase, Sign in with SplatterVault, SplatterVault email accounts, guests), keep their saves and settings (player data), and run your store (currencies, catalog, inventory, purchases). No API key: see [Players: sign-in, data and store](#players-sign-in-data-and-store).
- **Servers and tools** (`SplatterVaultClient`, with an API key): create and manage dedicated game servers. Supports credit-based and subscription-based sessions, organization billing, dynamic game configuration, server pools and Master Server Toolkit integration.

## Installation

### Unity Package Manager (recommended)

In Unity: **Window > Package Manager > + > Add package from git URL** and enter:

```
https://github.com/splattervault/unity-sdk.git
```

Or add directly to `Packages/manifest.json`:

```json
{
  "dependencies": {
    "com.splattervault.sdk": "https://github.com/splattervault/unity-sdk.git#v4.3.0"
  }
}
```

### Manual

Copy the `Core/` and `Runtime/` folders into your Unity project's `Assets/SplatterVault/` directory, and install the **Newtonsoft Json** package (`com.unity.nuget.newtonsoft-json`) from the Package Manager.

### Requirements

- Unity 2020.2 or later
- .NET 4.x or .NET Standard 2.0/2.1 API compatibility level
- Newtonsoft.Json: installed automatically with the package (`com.unity.nuget.newtonsoft-json`)
- Internet access enabled in Player Settings

## Where Your API Key Lives

An organization API key can start and stop your servers, spend your credits and, with the right permissions, read and change your players' data and store. Treat it like a database password.

**Put it only on:**

- an **always-on server** (the platform keeps it out of match rooms and out of player reach),
- your **own backend** (a service you run yourself, with its own secret store),
- **editor or build tools** on your own machine (an `#if UNITY_EDITOR` menu item, a CI build step).

**Never put it on:**

- **a match room** (a server started for a match, or a pool server). A game's environment variables that hold secrets can be read in several places on match servers today, so a key set there is not safe.
- **a game client build.** Anything in a client build (a serialized field, a scene, a prefab, a ScriptableObject, a string in code) can be pulled out by players.

Match rooms and game clients do not need the key: players connect to the address and code you give them, and a game client signs players in with `SvPlayers` (below), which never takes a key. A match room that needs to know who a player is checks their player token with `PlayerTokenVerifier` (see [Verify player tokens](#verify-player-tokens)), which needs no key either.

**One key per purpose.** Create a separate organization key for each job (your matchmaker, your store backend, your build pipeline) and give each only what it needs: a subset of permissions, the games it may touch (allowed games), the addresses it may be used from (allowed IPs) and an expiry. A leaked key then costs you one job, not everything, and you can retire it alone.

**Name the variable `SPLATTERVAULT_API_KEY`, not `SV_*`.** Names that start with `SV_` are the platform's own: container hosts silently drop `SV_*` game variables, and always-on servers reserve `SV_API_KEY` for the platform's own capped key. Always-on servers keep their secrets as always-on server secrets and refuse `SV_*` names; name yours such as `SPLATTERVAULT_API_KEY`. The samples read that name.

- Read the key from an environment variable on the machine that runs the code: `Environment.GetEnvironmentVariable("SPLATTERVAULT_API_KEY")`.
- Never commit the key to version control.
- Wrap code that uses it in `#if UNITY_SERVER || UNITY_EDITOR` so it is left out of client builds (all samples do this). Note that `UNITY_SERVER` is also defined in a match room's server build, so the define keeps the key out of clients only; it does not make a match room a safe place for it.
- **The studio calls are compile-guarded.** `StudioPlayers`, `StudioData`, `StudioStore`, `StudioVoice` and the six player-server methods (`StartPlayerConnectAsync` and the rest) compile only under `UNITY_SERVER`, `UNITY_EDITOR` or the opt-in define `SPLATTERVAULT_STUDIO`. For a backend or tool build that is none of those, add `SPLATTERVAULT_STUDIO` in Player Settings > Scripting Define Symbols. `SPLATTERVAULT_STUDIO` is set per build target: set it only on the backend or tool build's own target (or in its build script), never on the target your game client builds from, or the client build compiles the studio calls too. The rest of `SplatterVaultClient` (sessions, billing, regions, pools, waiting, token verification) is not guarded, so the guard is a safety net, not a substitute for keeping the key off clients.

## Players: sign-in, data and store

Game client code (SDK 4.0). `SvPlayers` (namespace `SplatterVault.Players`) takes your **game id**, the number on your game's Sign-in tab, and **never an API key**: a game build must never hold one. Every service is off until you switch it on in the game console (Sign-in, Player data and Store tabs). Full request details are in the API reference ([splattervault.com/developers?tab=reference](https://splattervault.com/developers?tab=reference)).

Native builds only: in a WebGL build `new SvPlayers(...)` throws `PlatformNotSupportedException` (browsers block the API, CORS).

### Sign in

```csharp
using SplatterVault.Core;     // SvApiException
using SplatterVault.Players;  // SvPlayers

var players = new SvPlayers(123);                  // one per game, kept for the whole session

if (!await players.Auth.RestoreAsync())            // the LAST way in on this device: email or SplatterVault (refresh token), or its guest
{
    var last = await players.Auth.GetLastSignInMethodAsync(); // "steam", "meta", ... or null (first launch, signed out)
    // Show your sign-in screen. A platform player is signed in with that platform again, never swapped for the guest.
    if (last == null) await players.Auth.SignInAsGuestAsync(); // e.g. first launch: a guest on this device
}

// Sign in with SplatterVault: the player approves the game on splattervault.com/activate with a code you show
var cancel = new CancellationTokenSource();                              // your "Cancel" button calls cancel.Cancel()
await players.Auth.SignInWithSplatterVaultAsync(code => ShowCode(code.UserCode, code.VerificationUri), cancel.Token);

// SplatterVault email accounts
await players.Auth.RequestEmailCodeAsync("nova@example.com");             // always answers; 1 a minute
await players.Auth.VerifyEmailCodeAsync("nova@example.com", code);       // signs in, or signs up
await players.Auth.SignInWithPasswordAsync("nova@example.com", password);

// Platforms: a fresh proof for every sign-in
await players.Auth.SignInWithMetaAsync(user.ID, userProof.Value);        // Users.GetLoggedInUser / GetUserProof
await players.Auth.SignInWithSteamAsync(ticket.m_rgubTicket, ticket.m_cubTicket); // GetAuthTicketForWebApi("splattervault")
await players.Auth.SignInWithXsollaAsync(xsollaLoginToken);
await players.Auth.SignInWithPlayFabAsync(playFabSessionTicket);
await players.Auth.SignInWithSupabaseAsync(supabaseAccessToken);
await players.Auth.SignInWithStudioTokenAsync(tokenFromYourBackend);     // your server called POST /player-auth/studio
```

| `players.Auth` | Route |
|---|---|
| `SignInWithSplatterVaultAsync(onCode, ct)` | `POST /player-auth/splattervault/activation`, then `/activation/poll` until the player approves (see below) |
| `GetMeAsync()`, `EraseMeAsync()` | `GET` / `DELETE /player-auth/me` (erasing deletes everything kept about the player) |
| `LinkMetaAsync`, `LinkSteamAsync`, `LinkXsollaAsync`, `LinkPlayFabAsync`, `LinkSupabaseAsync`, `UnlinkAsync(provider)` | `POST` / `DELETE /player-auth/link/:provider` |
| `RequestLinkEmailCodeAsync(email)`, `AddEmailAsync(email, code, password?)` | add an email (a guest keeps its player) |
| `ChangeEmailAsync(newEmail, code, currentPassword? \| oldCode?)`, `RemoveEmailAsync(currentPassword? \| oldCode?)`, `RequestEmailRemovalCodeAsync()` | change or remove the email (proof needed) |
| `ChangePasswordAsync(current, new)` | `PUT /player-auth/me/password` |
| `RefreshAsync()`, `SignOutAsync(forgetGuest: false)` | `POST /player-auth/refresh`, `/sign-out` |
| `CreateGuestAsync(displayName, replaceExistingGuest)`, `SignInWithDeviceAsync()`, `HasGuestOnDeviceAsync()`, `ForgetGuestOnDeviceAsync()` | guests |
| `RestoreAsync()`, `GetLastSignInMethodAsync()`, `RetrySavingSecretsAsync()` | start-up; events `SignedIn`, `SignedOut`, `SignInRequired`, `StorageFailed` |

**Restoring a sign-in.** `RestoreAsync` signs back in the way the player last signed in on this device, and nothing else: an email or SplatterVault sign-in with that player's own refresh token, a guest with its device secret (only the guest that last signed in). Refresh tokens and guest secrets are stored with the player they belong to; one of another player (for example left behind because a delete failed) is never used, also not to renew a session, and is deleted again. Two `SignInAsGuestAsync` calls at once share one sign-in, so a first launch never makes two guests. After a Meta, Steam, Xsolla, PlayFab, Supabase or studio sign-in it answers false even when a guest secret is stored, and after `SignOutAsync` it answers false: the guest stays on the device for an explicit `SignInAsGuestAsync`, but the SDK never signs a different player in by itself. Offline it throws `network_error`, and with unreadable storage `storage_unreadable`.

**Tokens.** The player token (1 hour) lives in memory only: `players.Auth.PlayerToken`, for your own game servers to check offline (`GET /rest/player-auth/keys`). Never log or store it. The refresh token of an email or SplatterVault sign-in (`svpr1_…`) and a guest's device secret (`svpd1_…`, its only copy) go straight to the device's secure storage and are never handed to your code.

The SDK renews a token by itself where it can: an email or SplatterVault sign-in with its refresh token, a guest with its device secret. Expiry is counted on this device's clocks (the token's lifetime, kept within 60 s to 24 h, from when the sign-in was sent; due on either the wall clock or a monotonic one), so a phone whose clock is hours off, or is set during a refresh, neither refreshes before every request nor waits past expiry. It renews two minutes before the token runs out (at most every half lifetime), and after a `401 token_expired` it renews once and sends the request once more. Only one refresh runs at a time (requests that need one wait for it), and the new refresh token is saved before the new player token is used: a refresh token works once, and two refreshes of the same one would end the sign-in. Meta, Steam, Xsolla, PlayFab, Supabase and studio sign-ins have no refresh token: when their token runs out the SDK raises `SignInRequired`, and calls `Reauthenticate` if you set it:

```csharp
players.Auth.Reauthenticate = async (info, ct) =>
{
    await SignInWithSteamAgainAsync();   // get a new ticket and call SignInWithSteamAsync
    return players.Auth.IsSignedIn;      // true: the waiting requests are sent again, once
};
players.Auth.SignInRequired += info => ShowSignIn(info.Reason);   // TokenExpired, RefreshInvalid, PlayerDeleted, ...
```

#### Sign in with SplatterVault

Players who have a SplatterVault account sign in without typing anything in the game: it shows a short code, and they approve the game at `https://splattervault.com/activate` on any phone or computer (an RFC 8628 device sign-in). Switch on **Sign in with SplatterVault** on your game's Sign-in tab.

```csharp
using var cancel = new CancellationTokenSource();          // the screen's "Cancel" button: cancel.Cancel()
try
{
    var result = await players.Auth.SignInWithSplatterVaultAsync(code =>
    {
        // Called once. Show both, large; a QR code of code.VerificationUriComplete (the page with the code filled in)
        // suits consoles and headsets. code.ExpiresIn: seconds the code lasts (600).
        ShowCode(code.UserCode, code.VerificationUri);
    }, cancel.Token);
    // result.Method == SvProviders.SplatterVault; renewed by itself and restored at the next launch, like email.
}
catch (OperationCanceledException) { /* the player cancelled */ }
catch (SvApiException e) when (e.ErrorCode == SvApiException.AccessDeniedCode) { /* they declined on the website */ }
catch (SvApiException e) when (e.ErrorCode == SvApiException.ExpiredTokenCode) { /* the code ran out: offer a new one */ }
```

- **What the game gets:** a player of your studio (the same one every time this SplatterVault account signs in again, also to your organization's other games), and the SplatterVault display name only if the player chooses to share it. Never their email or their account.
- **Waiting.** The SDK asks the API whether the player approved at the interval the API sets (5 s); after a `slow_down` 5 s more from then on (or the longer interval that answer names); after a request without an answer, 408, 429 or 5xx a wait that doubles with each such failure in a row (10, 20, 40, then at most 60 s; never shorter than the interval, never sooner than `Retry-After`). It sends no ask that would land at the code's end (the API could only answer `slow_down`). The Godot and Unreal SDKs poll by the same rules. The start is never sent twice by the SDK. Nothing changes until the player approves: a player already signed in stays signed in (and is renewed) while the code is on screen. It ends with `access_denied` (declined), `expired_token` (the code ran out or was already used: status 400 from the API, or status 0 when the SDK stopped at the code's expiry without asking again), `OperationCanceledException` (your token: at once, also while an ask is on its way; an approval that ask brings is signed out on the server), or `superseded` (at once, also while it waits between two asks) when a sign-in the game asked for is accepted, or the game signs out, erases the player or calls `SignInWithSplatterVaultAsync` again meanwhile (that one stands). A session the API ends meanwhile does not end the wait.
- **Secrets.** The code on screen is not secret. The device code that fetches the sign-in stays in the method's memory: never logged, never stored, so after a restart the player starts over. If the approved answer is lost (no connection at that moment), the next ask answers `expired_token`: show a new code.
- **Afterwards** it is renewable like an email sign-in: its refresh token is in secure storage with the player it belongs to, `RestoreAsync` signs it back in, `GetLastSignInMethodAsync()` answers `"splattervault"`. When the player disconnects your game in their SplatterVault account settings, the next renewal fails with `refresh_invalid` and `SignInRequired` is raised (`RefreshInvalid`, method `splattervault`). While the studio has Sign in with SplatterVault switched off for the game, renewals answer 403 `sign_in_paused` (`SvApiException.SignInPausedCode`): not final. The refresh token is kept, nobody is signed out, the current token keeps working until it runs out (then requests and `RestoreAsync` throw `sign_in_paused`), and the same refresh token renews once it is switched back on: retry later. `UnlinkAsync(SvProviders.SplatterVault)` removes the link from inside the game (refused with `last_identity` when it is the player's only way in): the API ends every SplatterVault sign-in of the player, and the account's next sign-in makes a new player; when this device is signed in with it, its refresh token is deleted at once (the player token lasts until it runs out). `RemoveEmailAsync` likewise ends every refresh-token sign-in of the player, SplatterVault ones too.
- **Meta Quest:** opening a browser leaves VR. Show the code and the address (or a QR code) instead of `Application.OpenURL`.
- **Testing:** the local mock (`Tools~/sdk-mock`) approves, declines or expires a code with `POST /__mock/activation/approve|deny|expire {"userCode": "..."}`; start it with `--activation-interval 1` for fast polls.

**Rotating refresh tokens: the trade-off.** Each refresh token works once and the answer carries the next one; a lost answer may be resent with the same token only within 30 seconds. The SDK keeps every resend inside that window (8-second sends, no new send after 25 s, the next token saved before it is used). But if the game quits (or the phone dies) after the API took a refresh token and before the new one was saved, and the game starts again more than 30 seconds later, that email or SplatterVault sign-in has ended: the player signs in again (`refresh_invalid`, `SignInRequired` with `RefreshInvalid`). Nothing else is lost.

**A sign-in or sign-out by the game always wins** over a renewal or a `RestoreAsync` still in flight: when its answer comes back after the game signed out or signed someone else in, the SDK does not use it (it never brings a signed-out player back or replaces the newer player) and ends that answer's refresh token on the server. Every player request is sent only as the player who was signed in when it was called.

**Guests live on one device.** A guest's secret exists only in this device's secure storage. Uninstalling, clearing the app's data, a factory reset, or moving to a new device (the iOS keychain items are this-device-only; on Android the SDK's values are never in a backup, see Backups below) loses the guest for good unless the player added an email. If storage ever reads as `storage_unreadable` (never as "no guest"), offer "start over" with `CreateGuestAsync(replaceExistingGuest: true)`.

### Player data

```csharp
var data = await players.Data.GetMineAsync(new[] { "settings", "matches" }); // player + readonly stores
var settings = data.Player.Get("settings", new GameSettings());
long version = data.Player.VersionOf("settings");                            // 0: not saved yet

try
{
    await players.Data.WriteAsync(new SvDataOps()
        .Set("settings", settings, ifVersion: version)   // never overwrites a newer save
        .Inc("matches", 1));                             // counters: add on the server
}
catch (SvApiException e) when (e.IsOutcomeUnknown)
{
    // No answer (or a repeat met a conflict): it MAY have been applied. Read again; never just write again.
    var now = await players.Data.GetMineAsync(new[] { "settings", "matches" });
}
catch (SvApiException e) when (e.ErrorCode == "version_conflict")
{
    var current = e.DetailsAs<List<SvVersionInfo>>();    // changed elsewhere: read again, then decide
}

var news = await players.Data.GetGameDataAsync();         // the game's public data; ETag-cached, 304 when unchanged
var before = await players.Data.GetPublicAsync();         // the same with no sign-in (launcher, menu)
```

- Players write only their `player` store (`SvDataOps` writes there), at most 25 ops a write, 30 writes a minute. Everything a player writes is untrusted: keep currency, XP and unlocks in `readonly` and change them from your backend.
- **Data writes have no Idempotency-Key.** The SDK sends a write again by itself only when **every** op has `ifVersion` **and** the answer proved nothing was applied (408, 429, 503, or a renewed token after `401 token_expired`). After no answer, a 500, 502 or 504 the write **may have been applied**: the exception has `IsOutcomeUnknown == true` and is never re-sent. A repeat that meets `version_conflict` is reported as `outcome_unknown` (status 409, `IsOutcomeUnknown`), never as a plain conflict, because the earlier send may be what changed the version.
- **Recovering from an unknown outcome:** read the keys again. When the key's version moved and the stored value is the one you wrote, it applied; otherwise write again with the new version. Never "apply it again" blindly (add one more win, add the reward again): that is how one win becomes two. Without `ifVersion` (an `Inc` counter) the same holds: read before counting again.
- Values are any JSON but null (`JToken`, or your own types through `Get<T>()` / `Set<T>()`); dates stay strings exactly as sent; versions are `long`. Send 64-bit ids (Steam, Meta) as strings.

### Store

```csharp
await players.Store.ResumePendingAsync();                     // after sign-in: finish changes a crash interrupted
var catalog = await players.Store.GetCatalogAsync();
var mine = await players.Store.GetMineAsync();                // balances and items

var sword = catalog.Find("sword_gold");
var result = await players.Store.PurchaseAsync(sword.Sku, "GOLD", sword.PriceIn("GOLD").Value); // expectedPrice: the price shown
await players.Store.ConsumeInstanceAsync(mine.Items[0].InstanceId);   // a one-of-a-kind copy
await players.Store.ConsumeSkuAsync("arrow", 5);                       // part of a stack, oldest first
var page = await players.Store.GetHistoryAsync(before: previousPage?.Next);
await players.Store.SyncMetaPurchasesAsync();                          // Quest add-ons: after a purchase and at start
```

- **`e.IsPending`: the change is still kept, to be finished.** Every store error says whether the change is kept for a later `ResumePendingAsync()`: true after no answer, after 408, 429, 500, 502, 503, 504, after a token problem (401) and when another player signed in first (`player_changed`); false for a refusal (`insufficient_funds`, `price_changed`, ...: nothing changed) and when it could not be kept (storage failed). A 429 or 503 proves nothing was applied *yet* (`IsOutcomeUnknown` is false), but the change stays kept and **a later resume applies it**. So while `IsPending` is true, **do not offer to buy again: offer "Finish"** (the Store sample's "Finish unanswered purchases").
- **A "Retry" or "Finish" button:** call `ResumePendingAsync()`, or send the same change once more with its key (`PurchaseAsync(sku, currency, price, idempotencyKey: e.IdempotencyKey)`). **Never call `PurchaseAsync` again without the key**: that is a new purchase and can charge twice. Every store error carries the change's `IdempotencyKey`; so does `SvChangeCanceledException` (an `OperationCanceledException`) when your cancellation token stops the wait. Cancelling never stops the send itself: it runs to its answer and the change stays kept until then.
- **One send at a time per change.** A change already being sent is never sent a second time at once: calling it again with the same key and arguments waits for that send and returns its answer; `ResumePendingAsync` skips it (that send decides it), so resuming from inside `Reauthenticate` cannot wait on itself. A different change under a key that is kept or being sent is refused at once with `change_in_progress` (nothing sent, `IsPending` false, the kept change untouched): use a new key for a new change.
- **Pending changes belong to their player.** `GetPendingAsync` and `ResumePendingAsync` see only the signed-in player's changes, and each one is sent only with that player's token: if another player signs in while a resume runs, it stops and leaves the rest pending (`player_changed`, nothing sent). A change finished meanwhile is skipped. The SDK never resumes by itself: call it after sign-in, at a moment the player expects it.
- **A kept change is applied when it is resumed**, even one the SDK knows was never applied yet (for example the game quit before it was sent) and the player has since forgotten. Resume where the player expects purchases to complete (after sign-in, in the store), or show them and `DiscardPendingAsync(key)` the ones they no longer want.
- **Unreadable list.** If the kept list cannot be read (a backup restored without its key), new changes are still sent with their keys but cannot be finished after a restart; `DiscardPendingAsync` and `DiscardAllPendingAsync()` delete such a list without reading it, and erasing the player does too.
- **Idempotency.** Every purchase and consume gets an Idempotency-Key when the player commits (`Guid.NewGuid().ToString("N")`, or pass your own `idempotencyKey`), the same key on every retry, so the API applies it once. The key and the exact request are kept in secure storage until the API answers; `ResumePendingAsync()` sends the unanswered ones again. `result.Replayed == true` (HTTP 200) means it had already happened: that is a success.
- A refusal (`insufficient_funds`, `price_changed`, `already_owned`, ...) changed nothing and is not kept. Trust the answer's `Balances` and `Items`, not your own arithmetic. Never let the client grant itself anything: rewards come from your backend.

### Errors, retries and limits

Every failure is an `SvApiException`: `Status`, `ErrorCode` (the API's `error`, such as `token_expired`, `insufficient_funds`, `version_conflict`), `Message` (a sentence to log or show), `Details`, `RetryAfter`, `IsTransient`, `IsOutcomeUnknown` (a write that may have been applied: see Player data and Store), `IsPending` and `IdempotencyKey` (store changes). **Act on `ErrorCode`, never on `Message`.** An answer without a code (an unknown route) has `ErrorCode == null` and its `ErrorName`. `Status == 0` means no HTTP answer came with it: the SDK codes `network_error`, `timeout` (sent, no answer), `not_signed_in`, `player_changed`, `change_in_progress`, `superseded` (a sign-in overtaken by a later sign-in or sign-out while it was saved, or while a SplatterVault sign-in waited for approval), `expired_token` (a SplatterVault code that ran out while the SDK waited) and `storage_unreadable` (nothing sent), and `token_expired` repeated by the SDK for a token the API already refused (nothing sent, so a dead sign-in never spends the 60-a-minute budget).

- The SDK sends a request again by itself only when that cannot do anything twice: reads, store changes (same key, byte-identical body) and a refresh within the API's 30-second resend window, after transient failures (no answer, 408, 429, 500, 502, 503, 504); data writes with `ifVersion` everywhere only after 408, 429 or 503. Up to 3 sends, backing off from 0.5 s. A `Retry-After` is always honoured; one over 10 s is not waited out but handed to you in `RetryAfter`. Sign-ins, email codes, new guests, account changes, the Meta purchase check and other data writes are never repeated by the SDK, and a refused proof (`proof_invalid`) is never sent again. A SplatterVault sign-in's asks are the one loop of its own: at the API's interval, never repeated by the retry rules. Tune it with `SvPlayersOptions.RetryPolicy`.
- A player token has **60 requests a minute** across all routes. Never poll: read on demand (game data is ETag-cached).
- **No redirects, no plain HTTP.** The SDK never follows a redirect (a 3xx is an error, never repeated), so a player token, password or guest secret cannot travel to another address. `BaseUrl` must be `https://`, or `http://` on a loopback host (localhost, 127.0.0.1, ::1); `AllowInsecureHttp` (development only, off by default) allows other `http://` hosts.

### Secure storage

| Platform | Where |
|---|---|
| Android 6+ (Meta Quest included) | AES-GCM key in the Android Keystore; sealed values in owner-only files in the app's no-backup directory (never in Auto Backup or a device transfer) |
| iOS | Keychain, `kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly` (native plugin `Runtime/Plugins/iOS`) |
| Windows (player and Editor) | DPAPI (current user), files under `Application.persistentDataPath/SplatterVault` |
| macOS, Linux, older Android | An encrypted file in owner-only files (0700 / 0600; Android: the app's no-backup directory, never external storage), with a warning: it is not plain text, but not protected from someone who can read the app's files. macOS players do not use the Keychain yet (it would need a native macOS plugin) |

**Two clients on one machine** (two standalone players, Multiplayer Play Mode's virtual players, the Editor next to a build) share one store by default, so they share one guest and one email sign-in. The SDK reads the refresh token again from storage right before every refresh, so one client renewing does not end the other's sign-in; to test with different players, give each client its own `SvPlayersOptions.StorageNamespace` (for example from a command-line argument).

**Cost.** Sealing or opening a value with the Android Keystore takes a Keystore round trip on Unity's main thread (about 15 ms on a Quest 3 without caching). The SDK makes the key handle and its lookups once per process and keeps every value it wrote or opened in memory with the sealed bytes it came from; a read still reads the file's few bytes and answers from memory only when they are those exact bytes: a purchase seals only the change it must keep, reading things back opens nothing, and an unchanged last sign-in is not written again. Only cold reads (the first of each value after launch, or one another process changed) and writes reach the Keystore, and after any seal or open fails nothing kept is used.

**Unreadable is not missing.** When storage cannot be read (a keychain locked before the first unlock, a value sealed on another device or with another salt, a damaged file), the SDK raises `StorageFailed`, never treats the guest as gone, and refuses to make a new guest over it: `SignInAsGuestAsync`, `CreateGuestAsync` and `HasGuestOnDeviceAsync` throw `storage_unreadable`, and it reads again next time. A new guest whose secret could not be saved signs in with `SavedToDevice == false` and `Renewable == false`: it lasts until the game quits unless the player adds an email or `RetrySavingSecretsAsync()` succeeds. A custom `ISecureStore` must keep this contract: `GetAsync` returns null only when there is certainly no value, and throws otherwise.

**Backups.** On Android the SDK keeps its sealed values in the app's no-backup directory, so Android Auto Backup and device-to-device transfers never copy them: a value sealed with this device's Keystore key could not be opened on another device anyway (it would read as `storage_unreadable`). Nothing to add to your backup rules. A guest therefore never moves to a new device with a backup: offer "add an email" to players who want to keep their guest.

Plug in your own with `new SvPlayers(new SvPlayersOptions { GameId = 123, SecureStore = myStore })` (any `ISecureStore`). The transport (`ISvHttpTransport`), the base URL, timeouts and the retry policy are options too. Out-of-range numbers are refused when the client is made (`ArgumentOutOfRangeException`), never clamped quietly: `RequestTimeout` more than 0 and at most 2^31 - 1 ms, `RefreshTimeout` more than 0 and at most 10 s, `RenewBeforeExpiry` 0 to 30 minutes, `RetryPolicy.MaxAttempts` 1 to 10, its waits 0 to 2^31 - 1 ms, `Jitter` 0 to 1.

### Samples and tests

Package Manager > SplatterVault SDK > Samples: **Player Accounts** (guest, email and Sign in with SplatterVault UI), **Player Data** (save and load with versions), **Store** (buy, use, history, resume) and **Platform Sign-in** (Meta Quest and Steam; compiled only with the `SV_META_PLATFORM` or `STEAMWORKS_NET` / `SV_STEAMWORKS` scripting define, so they build without those SDKs).

The engine-free core (`Core/`, assembly `SplatterVault.Core`) has unit tests that run without Unity or a server: `cd "Tests~/SplatterVault.Core.Tests" && dotnet test`.

For checks in the Editor or on a device without a real game, the repository has a local API mock in `Tools~/sdk-mock` (Node 18+, no dependencies; fake test credentials only, it never calls SplatterVault; Unity does not import the folder). Start it with `node "Tools~/sdk-mock/server.mjs" --port 8787` and use `new SvPlayers(new SvPlayersOptions { GameId = 4242, BaseUrl = "http://127.0.0.1:8787/rest" })`; plain `http://` is accepted only for loopback hosts, so on an Android or Quest device forward the port first (`adb reverse tcp:8787 tcp:8787`). Its README lists the test game, the fake credentials, and the controls for faults and token expiry; `node "Tools~/sdk-mock/selftest.mjs"` checks the mock itself.

**Not verified on devices yet** (as of 4.0.0): a Meta Quest itself (the Android Keystore store there, and what its JNI calls cost on the main thread at start-up), the iOS Keychain plugin, Windows DPAPI, the Meta proof round trip, and DELETE requests with a JSON body on Android and iOS (now sent only when `RemoveEmailAsync` falls back on an older API). An IL2CPP Android build at Managed Stripping High (no `link.xml` copied, see [IL2CPP Builds](#il2cpp-builds-iosandroid-and-code-stripping)) was checked end to end on an Android emulator with Unity 2021.3 (and, before the latest fixes, 6000.0).

## Quick Start (servers and tools)

```csharp
// Server-side code (always-on server, your backend or an Editor tool), see "Where Your API Key Lives"
using System;
using SplatterVault;

// 1. Create a client with your API key, read from the environment
var client = new SplatterVaultClient(Environment.GetEnvironmentVariable("SPLATTERVAULT_API_KEY"));

// 2. Discover available game options
var args = await client.GetConfigurableArgsAsync("your_game_key");
// Returns configurable launch arguments: mode (select), maxPlayers (number), etc.

// 3. Create a session
var request = new CreateSessionRequest
{
    gameKey = "your_game_key",   // from your SplatterVault dashboard
    friendlyName = "My Server"
};
request.AddCustomVariable("-mstRoomMode", "XBall");  // set game mode
request.AddCustomVariable("-maxPlayers", "10");       // set max players

GameSession session = await client.CreateCreditSessionAsync(request);
Debug.Log($"Server starting! Code: {session.code}");

// 4. Wait until the session is ready for players (throws SessionWaitException if it ends first or time runs out)
session = await client.WaitUntilReadyAsync(session.id);

// 5. Tell players where to connect: the address and the port players join on
Debug.Log($"Connect to {session.GetJoinHost()}:{session.GetJoinPort()}");

// 6. Stop when done
StopSessionResult result = await client.StopCreditSessionAsync(session.id);
Debug.Log($"Cost: {result.totalCost} credits ({result.totalHours} hours)");
```

## Always-on servers: show your player count

On an always-on (Master / API) server, call `AlwaysOn.ReportPlayerCount` whenever the number of players in your game changes, and at least once a minute. The server's page then shows that count; without it the page shows network connections only. A count older than 2 minutes is ignored. It needs an always-on server with agent 1.2.0 or later, and does nothing anywhere else (`SV_STATUS_FILE` is not set there). It throws `ArgumentOutOfRangeException` unless the count is from 0 to 100000, and never throws because of the disk.

```csharp
#if UNITY_SERVER || UNITY_EDITOR
using SplatterVault;

AlwaysOn.ReportPlayerCount(connectedPlayers.Count); // on every join and leave, and on a timer every 30 seconds
#endif
```

## Player servers: players pay for their own server

A player of your game can connect their SplatterVault account to your game once, and then start servers that are paid from their own credits (counted against a monthly limit they choose). This is for your **backend**: every call below uses your **organization** API key (it needs the "Start servers for connected players" permission), so it belongs on an always-on server, your web backend or an editor tool, never on a match room or in a game client build. Game clients cannot make these calls: they hold no key and call your backend instead. The samples keep the key in `SPLATTERVAULT_API_KEY` and compile only under `#if UNITY_SERVER || UNITY_EDITOR`. These six methods also need `UNITY_SERVER`, `UNITY_EDITOR` or the define `SPLATTERVAULT_STUDIO` (see [Where Your API Key Lives](#where-your-api-key-lives)): a client build that calls them no longer compiles.

All the samples below use the org key through `client`, so they are server-only: keep them under `#if UNITY_SERVER || UNITY_EDITOR`, with the key read from `SPLATTERVAULT_API_KEY`.

**1. Connect.** Ask for a link, then send the player's browser to it:

```csharp
#if UNITY_SERVER || UNITY_EDITOR
using System;
using System.Security.Cryptography;
using SplatterVault;

// playerId: take it from YOUR OWN authenticated session (who is signed in to your site), never from the request's
// query, body or headers. Otherwise anyone could connect their account to another player.
string playerId = session.PlayerId;
// state: 16 to 512 random characters, new for each link. Keep it (with playerId) tied to this player's own browser
// session on your site (a cookie or server-side session): it is how you know the player who comes back is the one you sent.
string state;
using (var rng = RandomNumberGenerator.Create())
{
    var bytes = new byte[24];
    rng.GetBytes(bytes);
    state = Convert.ToBase64String(bytes);
}
PlayerConnectStart link = await client.StartPlayerConnectAsync(
    gameId: 7, playerId: playerId, playerDisplayName: session.DisplayName,
    redirectUri: "https://play.example.com/splattervault/return", // one of the game's registered player-servers addresses
    state: state, suggestedMonthlyLimit: 500);
// Send the player's browser to link.authorizeUrl: it works once, for link.expiresIn seconds (10 minutes).
#endif
```

The player approves on SplatterVault and comes back to your `redirectUri` with `?code=...&state=...`. **Check that `state` is the one tied to this player's browser session**: refuse the request when the stored state or the returned `state` is missing, or when they differ. Delete the stored state as soon as you read it, whether the exchange then succeeds or is refused. Then trade the code straight away: a code works **once, within 60 seconds**, for your organization only, and check that the returned `playerId` is the player you started the link for.

```csharp
#if UNITY_SERVER || UNITY_EDITOR
// On your return route. `pending` holds the state and playerId you stored when you started the link.
string storedState = pending?.State;
string playerIdStarted = pending?.PlayerId;
pending = null; // single use: delete it whether the exchange succeeds or is refused (also remove it from your cookie or session store)
string returnedState = returnedStateFromQuery ?? "";
// CryptographicOperations.FixedTimeEquals is not in every Unity profile (2019.4 uses .NET Standard 2.0), so: a length
// check, then an ordinal compare. Both strings are random per-link values, not secrets reused elsewhere.
if (string.IsNullOrEmpty(storedState) || string.IsNullOrEmpty(returnedState) ||
    storedState.Length != returnedState.Length || !string.Equals(storedState, returnedState, StringComparison.Ordinal))
    return Refuse(400);

PlayerConnection connection = await client.ExchangePlayerConnectAsync(code, "https://play.example.com/splattervault/return");
// connection.connected is true now, with spending on and the limit the player chose (connection.spending).
if (connection.playerId != playerIdStarted) return Refuse(400); // not the player this link was for
#endif
```

**2. Check, start, list, stop.**

```csharp
#if UNITY_SERVER || UNITY_EDITOR
using System.Collections.Generic;

PlayerConnection c = await client.GetPlayerConnectionAsync(player.Id, gameId: 7);
if (!c.connected) { /* offer Connect */ }
else if (c.needsCredits) { /* send the player to c.buyUrl */ }
else if (c.canStart)
{
    StartedPlayerServer server = await client.StartPlayerServerAsync(
        player.Id, gameId: 7, serverSizeId: 3,
        friendlyName: "Ada's lobby",
        launchArgs: new Dictionary<string, string> { ["--lobby-format"] = "ffa" }, // only options the game lets players set
        idleTimeoutMinutes: 30,        // 5 to 1440, default 30; it cannot be turned off
        requestedArea: "us-east");     // optional
    // server.status is "Pending" while a new server starts and server.connection is null until it has an address:
    // poll ListPlayerServersAsync until the server shows a connection.
}

List<PlayerServerSummary> servers = await client.ListPlayerServersAsync(player.Id, gameId: 7); // running ones and the newest 20
await client.StopPlayerServerAsync(player.Id, servers[0].id);
#endif
```

A player has at most 2 running servers per game. Starts are limited to 5 a minute per player and 60 a minute per key, and `StartPlayerConnectAsync` to 120 a minute per key (429 `rate_limited`, see `RetryAfter`). `GetPlayerConnectionAsync`, `ListPlayerServersAsync` and `StopPlayerServerAsync` keep working while SplatterVault has player servers switched off, so you can always stop a server; connecting and starting answer 503 `off`.

**Buying credits: `buyUrl` and `needsCredits`.** `PlayerConnection.needsCredits` is true when the player cannot start a server because their credits do not cover a few minutes of it, and `PlayerConnection.buyUrl` is then a SplatterVault page where they buy credits and are sent back to your registered address. A start refused with `insufficient_credits` (402) carries the same page: `SvApiException.BuyUrl`. The player's balance is never told to you.

**Errors.** The calls throw `SvApiException` (an `Exception`, so existing `catch (Exception)` code still works): act on `ErrorCode`, never on the message.

```csharp
#if UNITY_SERVER || UNITY_EDITOR
try { await client.StartPlayerServerAsync(player.Id, 7, 3); }
catch (SvApiException e) when (e.Is("insufficient_credits")) { OfferBuy(e.BuyUrl); }
catch (SvApiException e) when (e.Is("not_connected") || e.Is("spending_off") || e.Is("spending_limit_reached")) { /* ask the player to connect or change their limit */ }
catch (SvApiException e) when (e.Is("too_many_servers")) { /* list and reuse */ }
#endif
```

Other codes: `bad_launch_args` (a launch option players may not set), `rate_limited`, `forbidden` (not an organization key with the permission), `unknown_player`, `game_not_enabled`, `invalid_code` and `identity_in_use` (the exchange).

## Studio calls: players, player data and store from your backend

Four sub-clients on `SplatterVaultClient` (`StudioPlayers`, `StudioData`, `StudioStore` and `StudioVoice`) give your backend the same studio services the Node SDK has. They use an **organization** key, the key needs the permissions each call names, and the game must have the service switched on in the game console. Read [Where Your API Key Lives](#where-your-api-key-lives) first: they belong on an always-on server, your backend or an editor tool, never on a match room or in a game client.

They are compiled only under `UNITY_SERVER`, `UNITY_EDITOR` or the define `SPLATTERVAULT_STUDIO` (Player Settings > Scripting Define Symbols, for a backend or tool build that is none of those). `SPLATTERVAULT_STUDIO` is set per build target: set it only on the backend or tool build's own target (or in its build script), never on the target your game client builds from, or the client build compiles the studio calls too. Their request and answer models (`StudioSignInRequest`, `DataOp`, `StoreGrantRequest` and the rest) exist in every build: they are plain data and hold no key.

The calls follow the same rules as the Node SDK: a refusal is an `SvApiException` (act on `ErrorCode`), every call takes an optional `CancellationToken` last, and the SDK sends a call again after a failure that may pass only when that is safe. Calls that change something are not sent again after the answer was lost; their exception then has `IsOutcomeUnknown` set, so read before you retry yourself. Store changes take an optional `idempotencyKey`: leave it null and the SDK makes one per call and reuses it on every retry, or pass your own (1 to 128 visible ASCII characters) to make a retry of your own safe too.

### Studio players (`client.StudioPlayers`)

Sign a player in with your own id for them (the same `externalId` is always the same player), import players from another system, or erase a player everywhere. The key needs `org:issue_player_tokens` (sign in, erase) or `org:import_players` (import), and the game's "studio" sign-in must be on.

```csharp
#if UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO
using SplatterVault;

PlayerSignIn signedIn = await client.StudioPlayers.SignInAsync(new StudioSignInRequest
{
    gameId = 7,                    // or gameKey = "your_game_key"
    externalId = "account-1234",   // your own id for the player: 1 to 128 visible ASCII characters
    displayName = "Ada"
});
// Hand signedIn.token (about an hour) to that player's game client. signedIn.player.id is their SplatterVault id.

await client.StudioPlayers.EraseAsync(signedIn.player.id); // everything every studio service keeps about them; cannot be undone
#endif
```

`StudioPlayers.ImportAsync(PlayerImportRequest)` imports up to 1,000 rows at a time; set `dryRun = true` to check the rows without writing.

### Studio data (`client.StudioData`)

Read and write players' data and the game's own data. The key needs `org:view_player_data` to read and `org:manage_player_data` to write. Every write is a list of ops (`DataOp.Set`, `DataOp.Delete`, `DataOp.Inc`; `GameDataOp` for the game's data). A write is sent again after a failure only when **every** op carries `ifVersion`; otherwise it is sent once.

```csharp
#if UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using SplatterVault;

// Find the SplatterVault ids of your players (a StudioPlayerRef, or an id string you already have)
ResolvePlayersAnswer who = await client.StudioData.ResolveAsync(7, new object[]
{
    new StudioPlayerRef { provider = "steam", providerId = "76561198000000000" }
});

string playerId = who.players[0].id;

DataOpResults written = await client.StudioData.UpdateAsync(7, playerId, new List<DataOp>
{
    DataOp.Set("profile", "title", JToken.FromObject("Veteran")),
    DataOp.Inc("stats", "wins", 1)
});

StudioPlayerDataAnswer data = await client.StudioData.GetAsync(7, playerId, new DataReadQuery { stores = new List<string> { "profile" } });

// Players who erased their account (so you can delete what you copied): walk the pages until NextAsync returns null
StudioErasedPlayersPager pages = client.StudioData.ErasedPlayerPagesAsync(new ErasedPlayersQuery { since = "2026-01-01T00:00:00Z" });
for (ErasedPlayersPage page = await pages.NextAsync(); page != null; page = await pages.NextAsync())
    foreach (ErasedPlayer erased in page.players) { /* delete your copy of erased.id */ }
#endif
```

The rest: `ClearAsync`, `GetManyAsync`, `WriteManyAsync`, `GetGameDataAsync`, `UpdateGameDataAsync`, `ImportAsync` and `ListErasedPlayersAsync` (one page at a time).

### Studio store (`client.StudioStore`)

Read the catalog and a player's holdings, and grant, use up, sell, change or reverse items and currency. `player` is the player's SplatterVault id or another system's id for them (see the class's documentation). The key needs `org:view_economy` to read, `org:grant_economy` to change a player's holdings and `org:manage_economy` for `ImportCatalogAsync` and `ImportHoldingsAsync`.

```csharp
#if UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO
using System.Collections.Generic;
using SplatterVault;

StudioStoreCatalog catalog = await client.StudioStore.GetCatalogAsync();
StoreHoldings holdings = await client.StudioStore.GetPlayerAsync(playerId);

// Grant 3 of an item; a retry with the same key never grants twice
StoreTxnResult granted = await client.StudioStore.GrantAsync(playerId, new StoreGrantRequest
{
    lines = new List<StoreGrantLine> { new StoreGrantLine { sku = "sword", quantity = 3 } },
    reason = "Tournament prize"
}, idempotencyKey: "prize-2026-05-" + playerId);

StoreTxnResult used = await client.StudioStore.ConsumeAsync(playerId, new StoreStudioConsumeRequest
{
    lines = new List<StoreConsumeLine> { new StoreConsumeLine { sku = "sword", quantity = 1 } }
});

// A player's history, newest first: walk the pages until NextAsync returns null
StudioStoreHistoryPager history = client.StudioStore.HistoryPagesAsync(playerId);
for (StoreHistoryPage page = await history.NextAsync(); page != null; page = await history.NextAsync())
    foreach (StoreHistoryEntry entry in page.txns) { /* ... */ }
#endif
```

Also: `PurchaseAsync`, `UpdateItemAsync`, `ReverseAsync` (each takes an optional `idempotencyKey`), `GetHistoryAsync` (one page), `SyncMetaPurchasesAsync` (never sent again), and the bulk `ImportCatalogAsync` and `ImportHoldingsAsync`.

### Voice (`client.StudioVoice`)

Voice chat for a live session of a game your organization owns: grant a voice key to each player, then change them while the match runs. Today players can join voice only from Unity games on Meta Quest (the voice package `com.splattervault.sdk.voice` is a pilot); there is no PC, phone, browser or Unreal player client yet. The server calls work for every game. Server side only, on an always-on server or your own backend (never a match room): a player's game client or browser gets only its own grant (`grant.ToString(Formatting.None)`), never your key. Every call takes `orgId` or falls back to `client.OrganizationId`, and a `participantId` is the 16 lowercase hex characters a grant answered with (anything else throws `ArgumentException` before sending).

**Each player's device public key.** With the default voice settings a grant needs the player's device public key. The player's own client makes it and sends it to your backend with the match request. In Unity it is `SvVoice.NewDeviceKey()` of the voice package `com.splattervault.sdk.voice` ([github.com/splattervault/unity-sdk-voice](https://github.com/splattervault/unity-sdk-voice)): make a new key for every new grant. In a browser it is `(await SvVoice.getDeviceKey()).publicKey` of the voice client for the web (not published yet), which returns the same stored key every time; that is fine. After an unknown outcome, send the grant again with the SAME device key: the client never got the first grant. Put the key in `devicePublicKey`. A player without one is refused in the answer (`ok` false, `error` = `device_key_required`; a malformed one is `invalid_device_key`) while the call itself succeeds, so read every entry of `grants`.

```csharp
using Newtonsoft.Json; // for Formatting.None
#if UNITY_SERVER || UNITY_EDITOR
// novaDeviceKey: the device public key Nova's client sent you.
VoiceGrantResponse grants = await client.StudioVoice.GrantAsync(sessionId, new VoiceGrantRequest
{
    players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "user-981", displayName = "Nova", gameRef = "user-981", team = "red", devicePublicKey = novaDeviceKey } }
});
VoiceGrantResult nova = grants.grants[0];
if (nova.ok) SendToThatPlayerOnly(nova.grant.ToString(Formatting.None)); // a refused player has ok false and an error such as device_key_required or spectators_full

await client.StudioVoice.MuteAsync(sessionId, nova.participantId);                                        // every room; pass scopes for "session" or "team"
await client.StudioVoice.UpdateAsync(sessionId, nova.participantId, new VoiceParticipantUpdate { team = "blue" }); // clearTeam = true clears it
await client.StudioVoice.KickAsync(sessionId, nova.participantId, "removed by the host");
VoiceBatchAnswer batch = await client.StudioVoice.BatchAsync(sessionId, new List<VoiceBatchOp> { new VoiceBatchOp { participantId = nova.participantId, op = "unmute" } }); // 1 to 64 ops
#endif
```

A refused player of a grant or a refused op of a batch does not throw: read `ok` and `error` of each entry. Other refusals throw `SvApiException`, and `ErrorCode` is the voice code (`participant_not_found`, `session_not_live`, `too_many_ops`, `rate_limited`, `voice_disabled`, `grant_conflict` (another grant for the same player was in progress: send the call again), ...). Mute, unmute and update are sent again after a failure that may pass; grant, revoke, kick and batch never are by the SDK. When one of those four fails without a clear answer (no answer, a 500, 502 or 504, a 2xx that is not JSON, empty or of the wrong shape, or a cancelled `CancellationToken` while it was out: the `OperationCanceledException`'s `InnerException` is the `SvApiException`), `IsOutcomeUnknown` is true: it may have been applied. Send it again yourself: a new grant for the same player replaces the old one (same `participantId`, a new key), but **a new grant lifts a kick**; for kick and revoke, a 404 `participant_not_found` on the repeat means it is already done; a repeated batch is safe too (a kick that already happened is that op's 404). There is no roster route for a backend. A 429 (`rate_limited`) means nothing was applied. The budget is per key and per minute (240 players a minute by default; a grant costs one per player, a batch one per op). `RetryAfter` is the `Retry-After` of the answer; when it is null (no header) wait 60 seconds, then send it again yourself. A batch takes 1 to 64 ops (`mute`, `unmute`, `kick` or `update`; there is no revoke op); the `participantId` inside an op is not checked locally, a malformed one comes back as that op's `invalid_participant_id`, and an op can come back with `internal_error` (its outcome is uncertain: send that op again). On mute and unmute, `scopes` null means every room and an empty list is sent as given and refused (`invalid_scopes`); a grant's `scopes` are different: null or empty opens every room the game allows. `UpdateAsync` answers with the rights the player's next token carries now (`channels`), not the rights you stored. Scopes: A grant's `scopes` (the rooms to open: `proximity`, `session`, `team`) are stored with the grant and hold for the life of its voice key: every token from it and every live update stays inside them. Left out or empty means every room the game allows. A live `channels` only works inside the granted scopes (`no_voice_channels` when nothing is left), and `clearChannels = true` (`channels: null`) goes back to the granted scopes; only a new grant opens more rooms. The sample sends no `scopes`. Spectators: give a place that hears the match but talks only in the spectators' own room with `spectator = true` (counted apart, up to the game's `maxSpectators`); the roster has no spectator flag, so mark spectators from your own grant list (matched by `gameRef`). Browser players (`platform = "web"`): browser voice is not available yet, leave it out for now. The Voice Server sample shows the whole flow.

## Waiting for a session: `WaitUntilReadyAsync`

`WaitUntilReadyAsync` is the documented way to wait for a session, and it follows the Node SDK's `waitUntilReady`. It reads the session with a pause that grows from 2 s to 10 s and returns when the session is Active **and** the game has said it is ready (`ready`), within 5 minutes by default. It stops at once with `SessionWaitException` when the session ends (`session_ended`) or time runs out (`wait_timeout`), and fails at once on a refusal that cannot pass (such as a 404). It needs no Unity: it works in any server code.

```csharp
using UnityEngine;
using SplatterVault;

try
{
    GameSession ready = await client.WaitUntilReadyAsync(session.id, new WaitUntilReadyOptions
    {
        TimeoutMs = 360000,          // default 300000 (5 minutes)
        WaitForConnection = true,    // also wait until the host and the port players join on are known (a game that declares no port ends in wait_timeout)
        RequireSecureUrl = false,    // true: also wait for the wss:// address; a game without browser players, or a server without a certificate, then ends in wait_timeout
        OnPoll = s => Debug.Log($"Session {s.id}: {s.status}")
    });
    Debug.Log($"Connect to {ready.GetJoinHost()}:{ready.GetJoinPort()}");
}
catch (SessionWaitException e) when (e.Code == SessionWaitException.SessionEndedCode) { /* the session ended: see the message */ }
catch (SessionWaitException e) when (e.Code == SessionWaitException.WaitTimeoutCode) { /* not ready in time: the message says what was missing */ }
```

`WaitForServerReady` and `CreateAndWaitForMSTServer` (`using SplatterVault.MST;`) keep the behavior they always had: they return as soon as the session is Active, read every 5 seconds, and throw `TimeoutException` when the session never became Active in time (they return the last session only when it is Active but the game did not say it is ready and `waitForGameReady` was set). New code should use `WaitUntilReadyAsync`.

## Verify player tokens

A game server that needs to know who is connecting takes the player token the game client was given (by `SvPlayers` or by `StudioPlayers.SignInAsync`) and checks it. The check is done on the server with SplatterVault's public keys: **no API key**, so it is safe on a match room. Ask for the game the token must be for. On a game server or match room use the keyless `PlayerTokenVerifier`; `SplatterVaultClient` needs a key, so `client.VerifyPlayerTokenAsync` is for a backend that already has a client.

```csharp
using SplatterVault;

var verifier = new PlayerTokenVerifier(new PlayerTokenVerifierOptions { GameId = 7 }); // keep one for the life of the server

try
{
    // For each connection: no key, no SplatterVaultClient. The verifier caches SplatterVault's public keys.
    PlayerTokenClaims who = await verifier.VerifyAsync(tokenFromTheClient);
    // who.Sub is the player's id, who.Game the game id, who.Exp the end of the token (Unix seconds)
}
catch (PlayerTokenException e) when (e.Code == PlayerTokenException.TokenExpiredCode) { /* ask the client to sign in again */ }
catch (PlayerTokenException e) when (e.Code == PlayerTokenException.TokenInvalidCode) { /* refuse the connection */ }
catch (PlayerTokenException e) when (e.Code == PlayerTokenException.KeysUnavailableCode) { /* could not fetch the keys: try again shortly */ }
```

`VerifyPlayerTokenAsync(token, IReadOnlyList<int> gameIds)` accepts several games, and `PlayerTokenVerifierOptions` has `GameIds` too. The client's method does the same check as the keyless verifier above; it only saves you making one. The verifier caches the public keys and checks the signature on the server, so a token is not looked up one by one.

## Game server helpers

For the game server process that SplatterVault starts. They need no key and no Unity (`SplatterVault` namespace).

```csharp
using System;
using UnityEngine;
using SplatterVault;

// Which session am I? (null fields when the game runs somewhere else)
SessionEnvironment env = SessionEnvironment.Read();
if (env.OnSplatterVault)
    Debug.Log($"Session {env.SessionId} ({env.GameType}), room port {env.SlavePort}");
```

### Secure WebSockets (TLS) for browser players

When **Browser players (secure WebSockets)** is on for your game, each server gets its own certificate (see [Browser games and Unity WebGL](#browser-games-and-unity-webgl-secure-websockets)) in the files named by `SV_TLS_CERT_FILE` and `SV_TLS_KEY_FILE`. `GameServerTls` reads them as PEM text and checks that the certificate and key belong together; `GameServerTlsWatcher` tells you when the server renews them (about every 3 days). Unity transports fix their TLS settings when the listener starts, so the watcher cannot swap the certificate for you: the game uses the renewed pair the next time it starts a listener. A process that cannot restart its listener must be recycled before `NotAfterUtc`.

```csharp
using System;
using SplatterVault;

try
{
    GameServerTlsCredentials tls = GameServerTls.Load(); // the files from SV_TLS_CERT_FILE and SV_TLS_KEY_FILE
    // tls.CertificatePem and tls.PrivateKeyPem go to your transport; tls.NotAfterUtc, tls.KeyAlgorithm, tls.Fingerprint
}
catch (GameServerTlsException e) when (e.Code == "tls_not_configured") { /* this server has no browser-player certificate: serve without TLS */ }

var watcher = new GameServerTlsWatcher(); // checks the files once a minute by default
// Call Poll from one thread on a timer, for example once a second; it checks at most once per interval and never throws.
if (watcher.Poll(out GameServerTlsCredentials renewed))
{
    // a renewed pair: use renewed.CertificatePem / renewed.PrivateKeyPem the next time you start a listener;
    // a transport that cannot restart its listener needs the process recycled before tls.NotAfterUtc
}
```

Load the pair into Unity Transport with the string overloads, which take PEMs up to 16 KB (the `FixedString4096Bytes` overloads stop at 4 KB):

```csharp
var settings = new NetworkSettings();
settings.WithSecureServerParameters(tls.CertificatePem, tls.PrivateKeyPem);
// then create the driver with WebSocketNetworkInterface and these settings
```

The server negotiates TLS 1.2 with NIST curves (P-256, P-384, P-521) and no TLS 1.3 or X25519; all current browsers accept it.

**Limit: native Unity clients.** A native Unity Transport client (`WithSecureClientParameters`, Unity's own TLS, as in desktop and Quest builds) cannot verify the platform's IP-only certificates and fails with `AuthenticationFailure`. Browsers and WebGL builds (which use the browser's WebSocket) are fine. Native clients should connect over the plain or UDP connection, not the `wss://` address.

**Tip:** if your build zip starts through a wrapper script, keep the Unity player in a subfolder. The platform currently runs the first executable it finds at the zip root.

What works with these PEM files:

| Transport | Status |
|-----------|--------|
| Unity Transport 2.x | Tested: Unity 2022.3.55f1 with `com.unity.transport` 2.4.0, a Linux dedicated-server player (Mono) on a SplatterVault server, serving `wss://` with the platform's certificate over `WebSocketNetworkInterface`. Browser-style clients (system trust) verified it; it also ran on a Windows Mono player. Both PKCS#8 (`BEGIN PRIVATE KEY`) and SEC1 keys load. Needs Unity 2022.3 or later. IL2CPP server builds are not tested. |
| Netcode for GameObjects | `UnityTransport.SetServerSecrets` wraps the same call; not separately tested. |
| Mirror SimpleWebTransport | Not supported with the platform's certificates: they use EC keys, and Unity's Mono TLS serves only RSA and DSA keys. |
| FishNet Bayou | Not supported, for the same reason. |

## Other calls for your backend

- `GetNearestRegionsAsync(playerIps)`: the regions nearest to players' addresses (at most `SplatterVaultClient.MaxPlayerIps`, 32). A public route: the key is not sent.
- `GetReadyTimesAsync(new ReadyTimesGame { gameKey = "your_game_key" })`: the typical seconds from start to ready, per region.
- `ListServerPoolsAsync(organizationId?)`: your server pools.
- `ListCreditSessionsAsync(new ListSessionsQuery { status = "Active" })`, `ListSubscriptionSessionsAsync(...)` and `ListMySessionsAsync(new ListMySessionsQuery { gameType = "..." })`: filtered session lists. `GetMySessionsAsync()` still gives the merged list.
- `GetKeyOrgCreditsAsync(organizationId?)` and `GetKeyOrgSubscriptionsAsync(organizationId?)`: billing for the organization the key belongs to.
- Overloads `GetSessionAsync(id, slim)`, `GetCreditStatsAsync(organizationId)`, `GetSubscriptionAsync(includeStripeHistory)` and `UpdateCreditSessionScheduleAsync(..., clearEndTime)` and `UpdateSubscriptionSessionScheduleAsync(..., clearEndTime)` (remove a scheduled end; an end time together with `clearEndTime` throws `ArgumentException`).

### Cancellation, timeouts and retries

Every call takes an optional `CancellationToken` as its last parameter. Cancelling throws `OperationCanceledException` whose inner exception is an `SvApiException` with code `aborted`. Each send has a timeout (30 s; 60 s for create, stop and claim and for player-server start and stop; 120 s for imports). Reads are sent again after no answer, 408, 429, 500, 502, 503 or 504, up to 3 sends with growing pauses, and a `Retry-After` of up to 10 seconds is waited out; calls that change something are never sent again blindly. Change these with `SvClientOptions`:

```csharp
using System;
using SplatterVault;

var client = await SplatterVaultClient.CreateAsync(
    Environment.GetEnvironmentVariable("SPLATTERVAULT_API_KEY"),
    new SvClientOptions { Timeout = TimeSpan.FromSeconds(15) });
```

A failed call throws `SvApiException`: `Status`, `ErrorCode`, `RequestId`, `Attempts`, `RetryAfter`, `IsNetworkError`, `IsTransient` and `IsOutcomeUnknown` say what happened.

## Step-by-Step Guide

### Step 1: Get Your API Key and Game Key

1. Sign up at [splattervault.com](https://splattervault.com)
2. Go to your dashboard and generate an API key
   - **Personal key** (`sv_...`): bills to your personal credits
   - **Organization key** (`sv_org_...`): bills to your org's credits. Create sessions with `CreateCreditSessionAsync`; subscription sessions need a personal key
3. Set it as the `SPLATTERVAULT_API_KEY` environment variable on the machines that run your server-side code (an always-on server, your backend or your tools; never a match room) (see [Where Your API Key Lives](#where-your-api-key-lives))
4. Find your **game key** in the game configuration section (e.g., `sys_1774636058786_30e0fc4d`)

### Step 2: Initialize the Client

```csharp
using SplatterVault;

string apiKey = Environment.GetEnvironmentVariable("SPLATTERVAULT_API_KEY");

// Recommended: CreateAsync auto-resolves the org ID for org keys (sv_org_...)
var client = await SplatterVaultClient.CreateAsync(apiKey);

// Custom API URL (for local development)
var client = await SplatterVaultClient.CreateAsync(apiKey,
    baseUrl: "http://localhost:3000/rest");

// Manual initialization (if you prefer constructor + explicit org ID)
var client = new SplatterVaultClient(apiKey, organizationId: 1);
```

### Step 3: Discover Game Options

Each game defines configurable launch arguments. Query them to build dynamic UI:

```csharp
var args = await client.GetConfigurableArgsAsync("your_game_key");

foreach (var arg in args)
{
    Debug.Log($"{arg.label} ({arg.type}): {arg.description}");

    if (arg.type == "select" && arg.options != null)
    {
        foreach (var opt in arg.options)
            Debug.Log($"  - {opt.label} = {opt.value}");
    }

    if (arg.type == "number")
        Debug.Log($"  Range: {arg.min} - {arg.max}");
}
```

**Argument types:**
| Type | Description | UI Widget |
|------|-------------|-----------|
| `select` | Predefined choices (e.g., game mode) | Dropdown |
| `number` | Numeric with min/max (e.g., max players) | Slider / Input |
| `text` | Free text with optional regex validation | Text field |
| `boolean` | Toggle (e.g., friendly fire) | Checkbox |
| `hidden` | Platform-managed, not shown to users | None |

Arguments with `semantic: "mode"` represent the game mode selection.

### Step 4: Create a Session

```csharp
var request = new CreateSessionRequest
{
    gameKey = "your_game_key",
    friendlyName = "Practice Match"
};
request.SetRegion(Region.NYC3);
// or an area: the best available region in it, never outside it (see "Regions and areas")
// request.SetRegionArea(RegionArea.UsEast);

// Pass any configurable arguments as custom variables
request.AddCustomVariable("-mstRoomMode", "XBall");
request.AddCustomVariable("-maxPlayers", "10");

// Set auto-stop time (optional)
request.SetScheduledEndTime(DateTime.UtcNow.AddHours(2));

// Stop automatically after 15 minutes with nobody connected (optional, see "Idle Timeout")
request.SetIdleTimeoutMinutes(15);

// Create with credits or subscription
GameSession session = await client.CreateCreditSessionAsync(request);
// or: await client.CreateSubscriptionSessionAsync(request);

Debug.Log($"Session {session.id} created, status: {session.status}");
```

### Build Channels

Games can have multiple build channels (e.g., "stable", "beta", "dev"). When creating a session, the server picks which build to use in this order:

1. **Explicit `buildId`** — If you pass a `buildId`, that exact build is used
2. **Named `channel`** — If you pass a `channel` name, the build deployed to that channel is used
3. **Default channel** — If neither is provided, the game's default channel build is used
4. **Legacy fallback** — If no channels are configured, the single active build is used

```csharp
// Use the default channel (most common — no extra config needed)
var request = new CreateSessionRequest { gameKey = "your_game_key" };

// Use a specific channel (e.g., beta testing)
var request = new CreateSessionRequest
{
    gameKey = "your_game_key",
    channel = "beta"
};

// Use an exact build ID (rare — for pinning to a known-good build)
var request = new CreateSessionRequest
{
    gameKey = "your_game_key",
    buildId = 42
};
```

Most developers should just omit both `channel` and `buildId` — the default channel is managed from the SplatterVault dashboard.

### Idle Timeout

Set `idleTimeoutMinutes` to have the platform stop the session once nobody has been connected to it for that many minutes. Leave it unset (null) and the session behaves exactly as before: it is never stopped for being idle.

```csharp
var request = new CreateSessionRequest { gameKey = "your_game_key" };
request.SetIdleTimeoutMinutes(15);   // 5 to 1440 minutes

GameSession session = await client.CreateCreditSessionAsync(request);
if (session.idleTimeoutMinutes == null)
    Debug.LogWarning("This server does not support idle timeout; the session will not idle-stop.");
```

**How it works**
- **Range:** 5 to 1440 minutes (24 hours), whole minutes. The server checks the range; any other value makes the create call throw with a 400 error. Omit the field to turn the feature off.
- **What counts as a connection:** any public IP address that holds an established TCP connection to a port the game server process is listening on, or sends it at least 2 UDP packets within a 10-second window during a check. Players, spectators and admin tools all count. The server checks about every 30 seconds. For a game whose connected clients go quiet for long stretches (for example a lobby with slow keepalives), ask the game owner to set `processConfig.idleDetection.minPacketsPerSource` to 1.
- **When the clock starts:** when the game server is ready (the game's ready signal, or 2 minutes after launch for games without one). The clock runs even if nobody ever joins, so a server nobody joins is stopped about `idleTimeoutMinutes` after it becomes ready. Any connection, or any check that fails, restarts the clock.
- **The stop:** the session ends as if you had stopped it: status `"Not Active"`, `stopReason` `"IDLE_TIMEOUT"` (check with `session.IsIdleTimedOut()`). Credit sessions are billed for the time the server ran, idle minutes included.
- **Pool-served sessions** are returned to their server pool rather than destroyed; the pool's own settings decide what happens to the server.
- **Other auto-stops still apply.** `scheduledEndTime`, `autoDestroyOnProcessExit` and credit limits work as before; whichever fires first ends the session.
- **Scheduled sessions:** the timeout applies once the scheduled server has started and is ready.

**Stopping an idle-stopped session.** `StopSessionAsync` (and the credit/subscription variants) on a session that already idle-stopped throws with a 400 error, "Can only stop active sessions". Refresh the session and check `IsStopped()` first if your code may race the idle stop.

**Monitoring fields** on `GameSession` (all null when the session has no idle timeout):

| Field | Meaning |
|-------|---------|
| `idleTimeoutMinutes` | The timeout set at creation. Null if you did not set one, or the server does not support idle timeout |
| `idleMonitorState` | `"starting"` (not ready yet), `"active"` (someone connected), `"empty"` (nobody connected), `"unknown"` (could not check; treated like a connection, so the clock restarts) |
| `idleSince` | When the current empty period began (UTC, ISO 8601). `GetIdleSince()` returns a UTC `DateTime` |
| `lastPeerSampleAt` | When the server last checked connections. `GetLastPeerSampleAt()` returns a UTC `DateTime`. If it stays null well after the session is Active, the server is not monitoring this session and it will not idle-stop |

**Limitations**
- Clients on private addresses (same LAN or VPC as the server) are not counted, so a server used only from a private network looks empty. This mostly affects local test setups.
- Relay traffic counts only when it arrives on a port the game server listens on. If your server reaches a relay service through an outbound connection (TCP/WebSocket, or a connected UDP socket), players on the relay are not seen: a server that listens on no ports reports `"unknown"` and is never idle-stopped, but a server that also listens on any other port (a query or admin port, for example) looks empty and **will be idle-stopped with players connected**. Do not set `idleTimeoutMinutes` for such games.
- Server-browser queries and relay keep-alives on the game port count as connections, so a publicly listed server may never look idle.
- A player who joins in the last half-minute before the stop may be disconnected.

### Step 5: Monitor Session Status

Sessions go through these states: **Scheduled** -> **Pending** -> **Active** -> **Not Active**

"Active" means the server is up. The game may still be loading: `ready` turns true once the game says it is ready for players (its ready signal, or the start of a match).

```csharp
var session = await client.GetSessionAsync(sessionId);

if (session.IsPending())
    Debug.Log("Server is provisioning...");
else if (session.IsActive() && session.IsReady())
    Debug.Log($"Ready! Connect to {session.GetJoinHost()}:{session.GetJoinPort()}");
else if (session.IsActive())
    Debug.Log("Server is up, game still loading...");
else if (session.IsStopped())
    Debug.Log($"Session has ended ({session.stopReason})");
```

Or let the SDK poll for you with `WaitUntilReadyAsync` (see [Waiting for a session](#waiting-for-a-session-waituntilreadyasync)):

```csharp
// Returns when the session is Active and the game says it is ready. Throws SessionWaitException
// when the session ends first (session_ended) or time runs out (wait_timeout, 5 minutes by default).
GameSession ready = await client.WaitUntilReadyAsync(sessionId);
```

`WaitForServerReady` (`using SplatterVault.MST;`) still works and keeps its old behavior: it returns as soon as the session is Active (pass `waitForGameReady: true` to also wait for the game's ready signal), reads every 5 seconds, throws `InvalidOperationException` when the session stops and `TimeoutException` when it never became Active in time (with `waitForGameReady`, an Active session whose game did not say it is ready is returned as it is). A game with no ready signal never reports `ready`: `WaitUntilReadyAsync` then returns the Active session once its ready deadline (`readyDeadlineAt`, about 5 minutes after the server is up) has passed.

#### Where players join

`GetJoinHost()` and `GetJoinPort()` give the address and the port players connect to. They read the session's `connection` details (`connection.host` and `connection.primaryPort`), and fall back to `slaveIp` and `slavePort` when the API sends no `connection`.

- **Games launched with the room port** (`{{slavePort}}` or `{{port}}` in a launch argument, for example `-mstRoomPort={{slavePort}}`): players join on the room port the server gave the session (8100 and up). `GetJoinPort()` is null until the server has registered the room, which covers a server still booting and the moment right after a pool claim.
- **Every other game** (for example Minecraft Java with `server-port={{gamePort}}`): players join on the game's configured port (25565), whatever `slavePort` says.
- `GetJoinPort()` is also null when the game declares no port. When it is null, read the session again a little later (`GetSessionAsync`).
- `slavePort` is still the room port the server gave the session, unchanged. Read it only if your game takes the room port.
- `GetServerPort()` is obsolete: it returns `GetJoinPort() ?? 8100`, and the 8100 is only a guess.

#### Browser games and Unity WebGL (secure WebSockets)

A game played in a web browser, including a **Unity WebGL** build, can only open secure WebSocket (`wss://`) connections from an https page. Turn on **Browser players (secure WebSockets)** in your game's Process Configuration in the game console: each server of the game then gets its own trusted certificate (renewed automatically), your game server reads the files `SV_TLS_CERT_FILE` and `SV_TLS_KEY_FILE` name and serves `wss://` on the port players join on, and the session's connection info carries the address:

```csharp
// Server and tools code (your backend or master server), never the WebGL build: it uses the API key.
// A new server may wait a few minutes for its certificate: allow about six.
GameSession session = await client.WaitUntilReadyAsync(sessionId, new WaitUntilReadyOptions { TimeoutMs = 360000, RequireSecureUrl = true });
string url = session.GetBrowserUrl();   // "wss://203.0.113.10:8100"; never null here: without a certificate the wait ends in wait_timeout
// Send url to the players' WebGL clients (with their match ticket); they connect to it with a WebSocket transport.
```

- `connection.url` (and `GetBrowserUrl()`) appears once the server has started the match's game with its certificate, and stays while that certificate is valid; `connection.tlsExpiresAt` (`GetTlsExpiresAt()`) says until when, and the server renews it by itself. The primary entry of `connection.ports` carries the same `url`.
- The answer that starts a session or claims a pool server (`PoolClaimResponse.connection`) has no `url` yet: wait for the session and read it there. If `GetBrowserUrl()` is still null right after the game says it is ready, read the session again a few seconds later.
- A warm pool server is offered to claims (and auto-claim) only once its certificate is ready, so a claim stays a matter of seconds. A new server gets its certificate while it installs your game and starts the game once it has it: up to about two minutes, in rare cases up to about four and a half.
- The port players join on must be **TCP or Both** (Port Definitions, the `game` port): a WebSocket runs over TCP, and a UDP-only join port gets no certificate and no `url`.
- **Never bind port 80** in your game server: the server uses it to renew its certificate.
- It is null for a game without browser players, on a server that could not get a certificate (it still runs, without TLS), and on an older API. Browser-player support is switched on by SplatterVault for the whole platform, separately from your game's setting: until it is on, there is no `url`.
- The address uses the server's IPv4 address (the certificate is for that address), not a host name.
- The WebGL client never holds the API key: it gets the address from your backend. See the browser games guide on the SplatterVault developer pages.
- Serving `wss://` from a Unity game server: [Game server helpers](#game-server-helpers) read the certificate files and tell you when they renew, and list which transports can use them.

### Step 6: Stop a Session

```csharp
// By session ID (credit sessions return billing info)
StopSessionResult result = await client.StopCreditSessionAsync(session.id);
Debug.Log($"Billed: {result.totalCost} credits for {result.totalHours} hours");

// Auto-route by server type (credit vs subscription)
await client.StopSessionAsync(session);
```

A stop works only on an Active session: one still starting (`Pending`) or not started yet (`Scheduled`) is refused with 400 "Can only stop active sessions". Delete it instead:

```csharp
// Pending or Scheduled only, credit or subscription: it ends Not Active and SplatterVault
// releases its server (nothing ran for a Scheduled session).
DeleteSessionResult deleted = await client.DeletePendingSessionAsync(session.id);
Debug.Log($"{deleted.message} ({deleted.session.status})");
```

`DeletePendingSessionAsync` sends `DELETE /subscriptions/sessions/{sessionId}` for every session type. For a Scheduled session, `CancelSessionScheduleAsync(session)` (or `CancelCreditSessionScheduleAsync` / `CancelSubscriptionSessionScheduleAsync`) is the alternative. It fails with 400 ("Can only delete pending or scheduled sessions") once the session is no longer Pending or Scheduled: read it with `GetSessionAsync(sessionId)`. Active: stop it instead. Not Active: it already ended (for example an earlier delete whose answer was lost). It fails with 403 when the caller may not stop it and 404 for an unknown id. An organization key needs **Stop own sessions** (`org:stop_own_sessions`, its own sessions) or **Stop sessions** (`org:stop_sessions`).

### Step 7: Check Your Balance

```csharp
// Personal credits
CreditBalance balance = await client.GetCreditBalanceAsync();
Debug.Log($"Available: {balance.GetAvailableBalance()} credits");
Debug.Log($"~{balance.GetBalanceInHours(0.25f):F1} hours at 0.25 credits/min");

// Organization credits
OrgCreditStats orgBalance = await client.GetOrgCreditBalanceAsync();
Debug.Log($"Org balance: {orgBalance.GetAvailableBalance()}");
```

### Server Pools: Claim a Warm Server

A server pool keeps servers of one game already running. Claiming one starts a session on it in seconds instead of booting a new server. Set up pools on your dashboard; the pool fixes the game, region, server size and build. A pool's region can be a region code or an area id (such as `us-east`): an area pool keeps each warm server in the best available region of that area. Either way, the claimed session's `region` says where its server runs.

```csharp
var claim = new ClaimPoolServerRequest { friendlyName = "Ranked 12", mode = "XBall" };
claim.AddCustomVariable("-maxPlayers", "10");   // launch-argument overrides, as on CreateSessionRequest
claim.SetIdleTimeoutMinutes(15);                // optional, 5-1440

try
{
    PoolClaimResponse claimed = await client.ClaimPoolServerAsync(poolId, claim);

    // Wait for the game's ready signal and the join port, then read where players join.
    // A game launched with the room port has no join port in the claim answer: its room registers after the claim.
    GameSession session = await client.WaitUntilReadyAsync(claimed.sessionId, new WaitUntilReadyOptions { WaitForConnection = true });
    int? port = session.GetJoinPort();          // null while the room's port is not known yet: read the session again
    Debug.Log($"Session {session.id}: connect to {session.GetJoinHost()}:{port} (code {session.code})");
}
catch (SvApiException ex) when (ex.Status == 409 || !ex.IsOutcomeUnknown)
{
    // Refused, nothing claimed (409 when no warm server is free right now): create a session instead, or retry later.
    Debug.LogWarning($"Claim failed: {ex.Message}");
}
// Not caught above: a claim whose outcome is unknown (ex.IsOutcomeUnknown: a timeout, no answer, 500/502/504) may have
// claimed a server. Never create a server after it: list your sessions (GetMySessionsAsync) to find the claimed one first.
```

- **Who may claim:** the owner of a personal pool; for an organization's pool, an org API key or member with the `org:manage_pools` permission.
- **Billing:** the pool's servers are billed through the pool, not per session, so stopping a claimed session reports no cost.
- **Stopping:** `StopCreditSessionAsync(sessionId)` (or `StopSessionAsync(session)`) ends the session and returns the server to its pool. `idleTimeoutMinutes`, `autoDestroyOnProcessExit` and `scheduledEndTime` stop it the same way.
- **Launch arguments:** values in `customVariables` are always checked against the game's launch-argument schema on a claim, also with the game owner's key. An invalid value fails the claim with 400 and the server stays in the pool.
- **Connection info:** `connection` holds `host`, `primaryPort` (the port players join on), every player port in `ports`, `code`/`password`, `connectionMode` (`direct_ip`, `launch_url`, `server_browser`, `code_only`), `launchUrl`, `showHost`/`showPassword`, the game's connection `instructions` with the live values filled in and, for browser games, `url` (`wss://...`) and `tlsExpiresAt` (see [Browser games and Unity WebGL](#browser-games-and-unity-webgl-secure-websockets)). For a game launched with the room port, `primaryPort` is null in the claim answer until the room has registered: wait for the session and use `GetJoinPort()` on it (see [Where players join](#where-players-join)).

## Examples

### List Active Sessions

```csharp
var sessions = await client.GetMySessionsAsync();
foreach (var s in sessions)
{
    Debug.Log($"[{s.id}] {s.friendlyName ?? s.code} - {s.status} ({s.gameType})");
    if (s.IsActive())
        Debug.Log($"  Connect: {s.GetJoinHost()}:{s.GetJoinPort()}");
}
```

### Schedule a Tournament

```csharp
DateTime startTime = DateTime.UtcNow.AddHours(1);

for (int i = 0; i < 4; i++)
{
    var matchStart = startTime.AddMinutes(i * 40);
    var matchEnd = matchStart.AddMinutes(30);

    var request = new CreateSessionRequest
    {
        gameKey = "your_game_key",
        friendlyName = $"Match {i + 1}"
    };
    request.SetScheduledStartTime(matchStart);
    request.SetScheduledEndTime(matchEnd);

    var session = await client.CreateCreditSessionAsync(request);
    Debug.Log($"Scheduled match {i + 1}: code {session.code}, starts {matchStart:HH:mm}");
}
```

### Organization Server Management

```csharp
// CreateAsync auto-resolves org ID — no need to provide it (SPLATTERVAULT_API_KEY holds an sv_org_... key)
var client = await SplatterVaultClient.CreateAsync(Environment.GetEnvironmentVariable("SPLATTERVAULT_API_KEY"));
Debug.Log($"Organization: {client.AuthContext.organizationName}");

// Session creation bills to org credits automatically
var session = await client.CreateCreditSessionAsync(new CreateSessionRequest
{
    gameKey = "your_game_key",
    friendlyName = "Team Practice"
});

// Check org balance (org ID auto-resolved)
var credits = await client.GetOrgCreditBalanceAsync();
Debug.Log($"Org has {credits.GetAvailableBalance()} credits remaining");

// Check org subscription (org ID auto-resolved)
var sub = await client.GetOrgSubscriptionAsync();
Debug.Log($"Subscription: {sub.current?.tier ?? "none"}");
```

### Dynamic Game Configuration UI

```csharp
// Build a settings panel from available arguments
var args = await client.GetConfigurableArgsAsync("your_game_key");
var overrides = new Dictionary<string, object>();

foreach (var arg in args)
{
    switch (arg.type)
    {
        case "select":
            // Show dropdown with arg.options
            string selected = ShowDropdown(arg.label, arg.options);
            overrides[arg.flag] = selected;
            break;

        case "number":
            // Show slider with arg.min / arg.max
            float value = ShowSlider(arg.label, arg.min ?? 0, arg.max ?? 100);
            overrides[arg.flag] = value.ToString();
            break;

        case "boolean":
            // Show toggle
            bool enabled = ShowToggle(arg.label);
            overrides[arg.flag] = enabled ? (arg.trueValue ?? "True") : (arg.falseValue ?? "False");
            break;

        case "text":
            // Show text input
            string text = ShowTextField(arg.label);
            overrides[arg.flag] = text;
            break;
    }
}

// Create session with user's selections
var request = new CreateSessionRequest { gameKey = "your_game_key" };
request.SetCustomVariables(overrides);
var session = await client.CreateCreditSessionAsync(request);
```

### MST Integration

With Master Server Toolkit, your **master server** starts game servers on SplatterVault, and each game server registers its own room with the master, as it would on any machine. Pass the master's public address to the game server as launch arguments your game declares:

```csharp
// On the MST master server (server-side code)
using SplatterVault.MST;

var request = new CreateSessionRequest { gameKey = "your_game_key", friendlyName = roomName };
request.AddCustomVariable("-mstMasterIp", masterPublicAddress);
request.AddCustomVariable("-mstMasterPort", "5000");

// Create the server and wait until it is Active (polls every 5 s, up to 5 min)
MSTServerInfo serverInfo = await client.CreateAndWaitForMSTServer(request,
    onProgress: (status) => Debug.Log(status));
```

The **MST Spawner** sample (`SplatterVaultMSTSpawner`) wraps this, and can claim warm pool servers first. See [MST_INTEGRATION.md](MST_INTEGRATION.md).

### Unity Matchmaker

Unity Matchmaker (your own UGS matchmaker) asks SplatterVault for a server for each match. The SDK includes a Cloud Code module for it, `SplatterVaultAllocator` (in `Integrations~/UnityMatchmaker`, written in the same format as the hosting modules in Unity's matchmaker-hosting-providers repository): Matchmaker calls it to start a server for each match, and it hands back the address once your game server says it is ready.

- Your organization API key lives only in your UGS Secret Manager (`SPLATTERVAULT_API_KEY`), never in a game build. The key needs only **Create sessions** and **Stop own sessions only**.
- Your game needs a **GAME_READY pattern** (game console, Event Tracking tab): the module hands out a server only after your game says it is ready, so without one allocations can time out. The Ready Pattern under Process Configuration is not enough on its own. If it uses room ports, launch it with `{{port}}` (or `{{slavePort}}`) on the Arguments tab and listen on that port.
- Copy the `UnityMatchmaker` folder out of the package cache (it is read-only), set your game key and default area in the module's `ModuleConfig`, and run `ugs deploy modules/SplatterVaultAllocator` from the folder that contains `modules`. Then set the pool's hosting to **Hosting via Cloud Code** with `Matchmaker_AllocateServer` and `Matchmaker_PollAllocation`, and keep the pool's ticket `timeoutSeconds` at least `MaxAllocationSeconds`.
- Send each player's public IP in ticket `CustomData` (`player_ip`): without it, SplatterVault places a server inside an area from Cloud Code's own address.
- For Multiplayer Services 2.1+ clients, the game server creates the match session before it prints its ready line.

See [UNITY_MATCHMAKER_INTEGRATION.md](UNITY_MATCHMAKER_INTEGRATION.md).

## API Reference

### SplatterVaultClient

#### Constructor & Factory
```csharp
// Recommended: auto-resolves org ID for org keys
await SplatterVaultClient.CreateAsync(string apiKey)
await SplatterVaultClient.CreateAsync(string apiKey, string baseUrl)
await SplatterVaultClient.CreateAsync(string apiKey, SvClientOptions options, CancellationToken ct = default)

// Manual construction (org ID must be set separately for org-scoped endpoints)
new SplatterVaultClient(string apiKey)
new SplatterVaultClient(string apiKey, int organizationId)
new SplatterVaultClient(string apiKey, string baseUrl)
new SplatterVaultClient(string apiKey, SvClientOptions options, int? organizationId = null)
```

#### Properties
| Property | Type | Description |
|----------|------|-------------|
| `IsOrganizationKey` | `bool` | True for `sv_org_` keys |
| `OrganizationId` | `int?` | Org ID for org-scoped endpoints |
| `AuthContext` | `AuthContext` | Resolved auth context (after `InitializeAsync`/`CreateAsync`) |

#### Methods

| Method | Returns | Description |
|--------|---------|-------------|
| `InitializeAsync()` | `AuthContext` | Resolve auth context; auto-sets org ID for org keys |
| `CreateSessionAsync(request, serverType)` | `GameSession` | Create session (routes by serverType, default "Credit") |
| `GetConfigurableArgsAsync(gameKey)` | `List<StructuredLaunchArg>` | Get available launch arguments for a game |
| `CreateCreditSessionAsync(request)` | `GameSession` | Create credit-billed session |
| `CreateSubscriptionSessionAsync(request)` | `GameSession` | Create subscription-billed session (personal keys only; org keys get 400) |
| `GetSessionAsync(sessionId)` | `GameSession` | Get session details |
| `GetMySessionsAsync()` | `List<GameSession>` | List your sessions |
| `StopCreditSessionAsync(sessionId)` | `StopSessionResult` | Stop credit session (returns billing) |
| `StopSubscriptionSessionAsync(sessionId)` | `GameSession` | Stop subscription session |
| `StopSessionAsync(session)` | `StopSessionResult` | Auto-routes by serverType |
| `DeletePendingSessionAsync(sessionId)` | `DeleteSessionResult` | Delete a session that has not started (Pending or Scheduled, any type); stop refuses those |
| `UpdateSessionFriendlyNameAsync(session, name)` | `GameSession` | Rename a session |
| `UpdateSessionScheduleAsync(session, start, end)` | `GameSession` | Update schedule times |
| `CancelSessionScheduleAsync(session)` | `GameSession` | Cancel scheduled session |
| `ClaimPoolServerAsync(poolId, request?)` | `PoolClaimResponse` | Claim a warm server from a server pool (see [Server Pools](#server-pools-claim-a-warm-server)) |
| `GetRegionAreasAsync(gameKey?, forPools?)` | `RegionAreasResponse` | List the region areas with their regions (public route; the key is sent only with a `gameKey`, see [Regions and areas](#regions-and-areas)) |
| `GetPlayerAreasAsync(playerIps, areas?)` | `PlayerAreasResponse` | Place 1 to 100 IP addresses in region areas (server or matchmaker with an org key only, see [Queue players by area](#queue-players-by-area)) |
| `GetPlayerAreaAsync(playerIp, areas?)` | `PlayerAreaInfo` | The same for one address |
| `StartPlayerConnectAsync(gameId, playerId, playerDisplayName, redirectUri, state, suggestedMonthlyLimit?)` | `PlayerConnectStart` | A link for a player to connect their SplatterVault account (org key, server side only, see [Player servers](#player-servers-players-pay-for-their-own-server)) |
| `ExchangePlayerConnectAsync(code, redirectUri)` | `PlayerConnection` | Trade the code the player came back with (once, within 60 seconds) |
| `GetPlayerConnectionAsync(playerId, gameId)` | `PlayerConnection` | Connected?, spending, `canStart`, `needsCredits`, `buyUrl` |
| `StartPlayerServerAsync(playerId, gameId, serverSizeId, friendlyName?, launchArgs?, idleTimeoutMinutes?, requestedArea?)` | `StartedPlayerServer` | Start a server paid from the player's credits |
| `ListPlayerServersAsync(playerId, gameId)` | `List<PlayerServerSummary>` | The player's running servers and the newest 20 |
| `StopPlayerServerAsync(playerId, sessionId)` | `StopPlayerServerResult` | Stop one of them |
| `WaitUntilReadyAsync(sessionId, options?)` | `GameSession` | Wait until the session is Active and ready ([details](#waiting-for-a-session-waituntilreadyasync)); throws `SessionWaitException` |
| `ListCreditSessionsAsync(query?)`, `ListSubscriptionSessionsAsync(query?)`, `ListMySessionsAsync(query?)` | `List<GameSession>` | Filtered session lists |
| `GetNearestRegionsAsync(playerIps?)` | `NearestRegionsAnswer` | Regions nearest to players (public route, no key sent) |
| `GetReadyTimesAsync(game)` | `ReadyTimesAnswer` | Typical seconds to ready, per region |
| `ListServerPoolsAsync(organizationId?)` | `List<ServerPool>` | Your server pools |
| `GetKeyOrgCreditsAsync(organizationId?)`, `GetKeyOrgSubscriptionsAsync(organizationId?)` | `OrgCreditStats`, `List<Subscription>` | Billing of the key's organization |
| `VerifyPlayerTokenAsync(token, gameId)` | `PlayerTokenClaims` | Check a player token on the server, no key ([details](#verify-player-tokens)) |
| `StudioPlayers`, `StudioData`, `StudioStore`, `StudioVoice` | sub-clients | Studio calls ([details](#studio-calls-players-player-data-and-store-from-your-backend)); `UNITY_SERVER`, `UNITY_EDITOR` or `SPLATTERVAULT_STUDIO` only |
| `GetCreditBalanceAsync()` | `CreditBalance` | Get personal credit balance |
| `GetCreditStatsAsync()` | `CreditStats` | Get detailed credit stats |
| `GetSubscriptionAsync()` | `SubscriptionDetails` | Get subscription info |
| `GetUsageStatsAsync()` | `UsageStats` | Get usage statistics |
| `GetOrgCreditBalanceAsync(orgId?)` | `OrgCreditStats` | Get org credit balance |
| `GetOrgSubscriptionAsync(orgId?)` | `OrgSubscriptionInfo` | Get org subscription |

All methods also accept optional `Action<T> onSuccess` and `Action<string> onError` callbacks (the exceptions are `WaitUntilReadyAsync`, `VerifyPlayerTokenAsync` and `InitializeAsync`, which have none or only throw; the pager factories `HistoryPagesAsync` and `ErasedPlayerPagesAsync` send nothing and take neither callbacks nor a token, their `NextAsync` takes the token), and an optional `CancellationToken` last. If `onSuccess` throws after a write was applied, `onError` runs and the exception is rethrown, although the change was made: don't retry a change from `onError` or a `catch` without its idempotency key (store changes: `SvApiException.IdempotencyKey` or the key you passed; creating or claiming a server has none, so check your sessions first).

Extension methods in `SplatterVault.MST`:

| Method | Returns | Description |
|--------|---------|-------------|
| `WaitForServerReady(sessionId, maxWaitSeconds = 300, onStatusUpdate = null, waitForGameReady = false)` | `GameSession` | Poll until the session is Active (with `waitForGameReady`, until the game is ready); throws as soon as the session stops; new code should use `WaitUntilReadyAsync` (see [Step 5](#step-5-monitor-session-status)) |
| `CreateAndWaitForMSTServer(request, onProgress)` | `MSTServerInfo` | Create a credit session and wait until it is Active |
| `session.GetMSTServerInfo()` | `MSTServerInfo` | Session details for MST: `ipAddress` is `slaveIp`, `port` (`int?`) is `GetJoinPort()`, null while not known |
| `session.GetConnectionString()` | `string` | `"ip:port"` from `slaveIp` and `GetJoinPort()`; null until both are known |

### Models

#### CreateSessionRequest
| Field | Type | Description |
|-------|------|-------------|
| `gameKey` | `string` | Game config key (required) |
| `region` | `string` | Where to start the server (default: "NYC3"): a region code, `"AUTO"` (nearest `playerIps`) or an area id such as `"us-east"` (see [Regions and areas](#regions-and-areas)) |
| `playerIps` | `List<string>` | Region `"AUTO"` or an area only: the players' IP addresses (at most 32, never stored); the region nearest them is picked. Without them the API uses your server's address. Left out of the request when empty |
| `friendlyName` | `string` | Display name |
| `scheduledStartTime` | `string` | ISO 8601 start time |
| `scheduledEndTime` | `string` | ISO 8601 auto-stop time |
| `serverSizeId` | `int?` | Server size (defaults per game) |
| `organizationId` | `int?` | Org billing (auto-injected for org keys) |
| `buildId` | `int?` | Specific game build |
| `channel` | `string` | Build channel name (e.g., "stable", "beta") |
| `customVariables` | `Dictionary<string, object>` | Launch argument overrides (sent to the API as `environmentVariables`) |
| `autoDestroyOnProcessExit` | `bool?` | Stop the session when the game process exits. Null = the game's default |
| `serverName` | `string` | Name of the server (empty is not sent) |
| `mode` | `string` | Game mode (empty is not sent) |
| `volumeId` | `int?` | Volume to attach |
| `configFileOverrides` | `Dictionary<string, Dictionary<string, string>>` | Config file overrides (file, then key and value) |
| `presetId` | `int?` | Game config preset |
| `reservedIpId` | `int?` | Reserved IP to use |
| `isLive` | `bool?` | Mark the session live |
| `shareConnectionInfo` | `bool?` | Share the connection details |
| `matchSize` | `string` | Match size (empty is not sent) |
| `idleTimeoutMinutes` | `int?` | Stop the session after this many minutes with no connections (5–1440). Null = never (see [Idle Timeout](#idle-timeout)) |

**Setters:** `SetRegion()`, `SetRegionArea()`, `SetPlayerIps()`, `SetScheduledStartTime()`, `SetScheduledEndTime()`, `SetOrganizationId()`, `SetBuildId()`, `SetChannel()`, `SetAutoDestroyOnProcessExit()`, `SetIdleTimeoutMinutes()`, `AddCustomVariable()`, `SetCustomVariables()`, `ClearCustomVariables()`

#### GameSession (response)
| Field | Type | Description |
|-------|------|-------------|
| `id` | `int` | Session ID |
| `code` | `string` | Join code |
| `status` | `string` | Pending, Active, Scheduled, Not Active |
| `gameType` | `string` | Resolved game type name |
| `mode` | `string` | Resolved game mode |
| `region` | `string` | Where the server runs: always a region code (such as `"TOR1"`), never an area |
| `requestedArea` | `string` | The area the session was created with (such as `"us-east"`), else null |
| `slaveIp` | `string` | Server IP address |
| `slavePort` | `int?` | The room port the server gave this session (8100 and up). Players join on it only for games launched with `{{slavePort}}` or `{{port}}`: use `GetJoinPort()` |
| `connection` | `SessionConnectionInfo` | How players join: `host`, `primaryPort` (the port players join on), `ports`, `code`, ..., and for browser games `url` (`wss://...`) and `tlsExpiresAt`. Null until the server has an address |
| `serverType` | `string` | Credit or Subscription |
| `serverSize` | `ServerSizeInfo` | Size details: `creditsPerMinute` (the billed rate); for a server an organization pays for, also `listCreditsPerMinute` and `discountPercent` |
| `friendlyName` | `string` | Display name |
| `organizationId` | `int?` | Owning organization |
| `stopReason` | `string` | Why the session ended, e.g. `"IDLE_TIMEOUT"`, `"AUTO_DESTROYED"`. Null while running |
| `idleTimeoutMinutes` | `int?` | Idle timeout set at creation (null = none) |
| `idleMonitorState` | `string` | `starting`, `active`, `empty` or `unknown` (null = not monitored) |
| `idleSince` | `string` | Start of the current no-connection period (ISO 8601, UTC) |
| `lastPeerSampleAt` | `string` | Last connection check (ISO 8601, UTC) |
| `ready` | `bool?` | True once the game said it is ready for players. Null when the API does not report readiness |
| `readyAt` | `string` | When the game first said it was ready (ISO 8601, UTC) |
| `readyDeadlineAt` | `string` | When the game was expected to be ready by: server up + 5 minutes (ISO 8601, UTC). Recorded only |
| `cancelScheduleMessage` | `string` | After `Cancel*SessionScheduleAsync`: the API's message (not part of the API's session object) |

**Helpers:** `IsActive()`, `IsPending()`, `IsScheduled()`, `IsStopped()`, `IsReady()`, `IsIdleTimedOut()`, `GetJoinHost()`, `GetJoinPort()` (null while not known), `GetBrowserUrl()` (`connection.url`: the `wss://` address of a browser game, or null), `GetServerPort()` (obsolete: `GetJoinPort() ?? 8100`), `GetScheduledStartTime()`, `GetScheduledEndTime()`, `GetServerStartTime()`, `GetIdleSince()`, `GetLastPeerSampleAt()`, `GetReadyAt()`, `GetReadyDeadlineAt()`

#### ClaimPoolServerRequest
| Field | Type | Description |
|-------|------|-------------|
| `friendlyName` | `string` | Display name |
| `mode` | `string` | Game mode (the API uses "default" when omitted) |
| `customVariables` | `Dictionary<string, object>` | Launch argument overrides (sent as `argOverrides`) |
| `idleTimeoutMinutes` | `int?` | Stop after this many minutes with no connections (5–1440) |
| `autoDestroyOnProcessExit` | `bool?` | Stop when the game process exits. Null = the game's default |
| `scheduledEndTime` | `string` | ISO 8601 auto-stop time |
| `presetId` | `int?` | Game config preset |
| `configFileOverrides` | `Dictionary<string, Dictionary<string, string>>` | Config file overrides |
| `isLive` | `bool?` | Mark the session live |
| `shareConnectionInfo` | `bool?` | Share the connection details |
| `streamUrl` | `string` | Stream address (empty is not sent) |
| `shareTargets` | `PoolClaimShareTargets` | Who to share with (sent only with at least one id) |
| `organizationId` | `int?` | Organization to bill |
| `ttlSeconds` | `int?` | Lifetime of the claim |

**Setters:** `SetScheduledEndTime()`, `SetIdleTimeoutMinutes()`, `SetAutoDestroyOnProcessExit()`, `AddCustomVariable()`, `SetCustomVariables()`, `ClearCustomVariables()`

#### PoolClaimResponse
| Field | Type | Description |
|-------|------|-------------|
| `sessionId` | `int` | The new session on the claimed server |
| `connection` | `SessionConnectionInfo` | How players connect (null if the server has no address yet) |
| `serverInstanceId` | `int` | The warm server instance that was claimed |

#### RegionAreasResponse / RegionAreaInfo
| Field | Type | Description |
|-------|------|-------------|
| `areas` | `List<RegionAreaInfo>` | The areas, in display order (an area with no region to use is left out) |
| `areas[i].id` | `string` | What to send as region, such as `"us-east"` (new areas may be added: treat it as any string) |
| `areas[i].label` | `string` | Name to show, such as `"US East"` |
| `areas[i].regions` | `List<string>` | The region codes the area may use, in the area's own order |

#### StructuredLaunchArg
| Field | Type | Description |
|-------|------|-------------|
| `flag` | `string` | Argument flag (e.g., "-maxPlayers") |
| `type` | `string` | text, number, boolean, select, hidden |
| `label` | `string` | Display label |
| `description` | `string` | Help text |
| `required` | `bool` | Must be provided |
| `options` | `List<SelectOption>` | Choices for select type |
| `min` / `max` | `float?` | Range for number type |
| `semantic` | `string` | Hint: "mode", "password", "serverName" |

### Regions and areas

```csharp
// US East
Region.NYC1   // New York 1
Region.NYC3   // New York 3 (default)
Region.ATL1   // Atlanta
Region.RIC1   // Richmond
Region.TOR1   // Toronto

// US West
Region.SFO2   // San Francisco 2
Region.SFO3   // San Francisco 3

// Europe
Region.LON1   // London
Region.AMS3   // Amsterdam
Region.FRA1   // Frankfurt

// Asia-Pacific
Region.SGP1   // Singapore
Region.BLR1   // Bangalore
Region.SYD1   // Sydney

// US Central
Region.MKC1   // Kansas City

// Vultr (only where the platform has switched the city on for your game)
Region.VDFW   // Dallas, TX
Region.VORD   // Chicago, IL
Region.VMIA   // Miami, FL
Region.VLAX   // Los Angeles, CA
Region.VSAO   // Sao Paulo
Region.VMEX   // Mexico City
Region.VSCL   // Santiago
```

The Vultr regions (`VDFW`, `VORD`, `VMIA`, `VLAX`, `VSAO`, `VMEX`, `VSCL`) only work where the platform has switched that Vultr city on for your game; otherwise the API normally refuses the create with a 400 error. You get one only by asking for it: a DigitalOcean region never falls back to Vultr, though a Vultr city you ask for can fall back to another Vultr city or a nearby DigitalOcean region.

New regions are always added at the end of the enum, so a `Region` saved in a scene or prefab (Unity stores it as a number) keeps pointing at the same datacenter after an upgrade.

#### Areas

An **area** is a group of regions. Send an area id as the region and the session starts in the best available region of that area, and never leaves it:

| Constant | Id | Regions today |
|----------|----|---------------|
| `RegionArea.UsEast` | `us-east` | NYC3, NYC1, TOR1, ATL1 |
| `RegionArea.UsCentral` | `us-central` | MKC1 |
| `RegionArea.UsWest` | `us-west` | SFO3, SFO2 |
| `RegionArea.Europe` | `europe` | FRA1, AMS3, LON1 |
| `RegionArea.SoutheastAsia` | `southeast-asia` | SGP1 |
| `RegionArea.SouthAsia` | `south-asia` | BLR1 |
| `RegionArea.Oceania` | `oceania` | SYD1 |
| `RegionArea.Latam` | `latam` | VSAO, VMEX, VSCL (Vultr cities, only where switched on for your game; sessions only, never pools) |

`RegionArea.All` lists the ids in display order. Areas are strings, not `Region` members (a `Region` field is saved as a number, and new areas may be added): treat an area id from the API as any string. A game with Vultr cities switched on also uses them in its sessions, after the DigitalOcean regions: `VMIA` in US East, `VORD` and `VDFW` in US Central, `VLAX` in US West. `RIC1` is in no area.

```csharp
var request = new CreateSessionRequest { gameKey = "your_game_key", friendlyName = "Ranked 12" };
request.SetRegionArea(RegionArea.UsEast);
request.SetPlayerIps(playerIps);   // optional: the players' addresses, as your server sees them (at most 32)

GameSession session = await client.CreateCreditSessionAsync(request);
Debug.Log($"Asked for {session.requestedArea}, running in {session.region}");   // e.g. "us-east", "TOR1"
```

- **Best available:** a warm server from one of your auto-claim pools in the area comes first; otherwise a new server starts in the area's region nearest `playerIps` (without them, nearest the address of the machine calling the API, which is your server, not your players).
- **Never outside the area:** when no region of the area can take the session, the create fails with 400; when every one of them fails while the server starts, the session fails. A region code may fall back to a nearby region; an area only ever falls back inside itself.
- **Where it runs:** `GameSession.region` is always the real region; `GameSession.requestedArea` is the area you asked for (null for a region code, `"AUTO"`, a `ClaimPoolServerAsync` claim, or an older API).
- Any letter case works. An unknown region or area is refused with 400 before anything is created or charged.
- **Pools:** a server pool's region can also be an area id (set on the dashboard): each warm server then runs in the best available region of that area. A session created with that area, or with one of the area's regions, can take a warm server from it (with auto-claim on), and the claimed session's `region` is where that server runs.

List the areas and their regions with `GetRegionAreasAsync`:

```csharp
RegionAreasResponse answer = await client.GetRegionAreasAsync(gameKey: "your_game_key");
foreach (RegionAreaInfo area in answer.areas)
    Debug.Log($"{area.label} ({area.id}): {string.Join(", ", area.regions)}");

RegionAreasResponse poolAreas = await client.GetRegionAreasAsync(forPools: true);   // the areas a pool's region may name
```

`GET /regions/areas` is a public route, limited to 120 requests a minute per calling address; the answer may be kept for 5 minutes. With a `gameKey` the client sends your API key (games are private by default, and the key shows the regions your game may use); without one, and with `forPools: true`, it sends no key.

### Queue players by area

Place players' IP addresses in region areas, to queue them by area before you start a server. **For a server or matchmaker with an org key only, never a game build**: the call sends your API key, which must not ship in a client.

```csharp
PlayerAreasResponse answer = await client.GetPlayerAreasAsync(new[] { "203.0.113.5", "198.51.100.7" });
foreach (PlayerAreaInfo p in answer.players)
    Debug.Log($"{p.ip}: {p.area} (located: {p.located}, region: {p.region}, country: {p.countryCode}, vpn: {p.vpn})");

PlayerAreaInfo one = await client.GetPlayerAreaAsync("203.0.113.5", areas: new[] { "us-east", "europe" });
```

`GetPlayerAreasAsync` takes 1 to 100 addresses (never stored) and, optionally, 1 to 8 area ids (at most the number in `RegionArea.All`) to choose from; it answers one entry per address, in request order. An address that cannot be placed has `located` false, the first listed area (us-east when none) and null `region` and `countryCode`. `vpn` is true when the address belongs to a network on SplatterVault's list of VPN providers, hosting and cloud networks and some Tor networks. It is a hint, not proof: some home and business connections on those networks answer true; false only means the network is not on the list or the address cannot be checked (a private address, for one); and the list may change. Do not block or kick a player on it alone. It is reported on its own, whatever `located` says. A player on a VPN is placed by the VPN's exit, so their area may not be where they are. Send each player's own address, never a proxy's, relay's or load balancer's: those answer true, in the proxy's area. With an older API that does not send it, `vpn` reads false. Input outside those limits throws `ArgumentException` before anything is sent. Errors: 400 for bad input, 401 without a valid key, 429 over 500 requests a minute per caller.

The limit is 500 requests a minute per caller (your key's organization, or your account), from any address, not per calling address. One call per player caps a matchmaker at about 8 lookups a second, so batch up to 100 addresses in one `GetPlayerAreasAsync` call. On a 429, wait for the window to end (at most a minute) or batch.

## Error Handling (SplatterVaultClient)

Player services throw `SvApiException` (see [Errors, retries and limits](#errors-retries-and-limits)). `SplatterVaultClient` methods throw an `SvApiException` (namespace `SplatterVault.Core`, an `Exception`) for a refusal or a request with no answer: `Status` is the HTTP status (0: no answer), `ErrorCode` the API's `error`. Its message starts `API Error: ` followed by the API's message (its error name first when the answer has one, such as `API Error: Forbidden: Insufficient credits to start a session`); a request with no answer says what happened instead (`API Error: No answer from SplatterVault in time. ...`). Each call's `onError` gets that same message, then the exception is thrown. Act on `Status` and `ErrorCode`, not on the message. Use try/catch or the callback pattern:

```csharp
// Try/catch pattern
try
{
    var session = await client.CreateCreditSessionAsync(request);
}
catch (SvApiException ex) when (ex.IsOutcomeUnknown)
{
    // Timed out, no answer, or 500/502/504: the server MAY have been created (and is then billed). Do not just create
    // again: list your sessions (GetMySessionsAsync) and look for it first, or you can end up with two servers.
    Debug.LogWarning(ex.Message);
}
catch (SvApiException ex)
{
    // Refused, nothing was created. ex.Message such as "API Error: Forbidden: Insufficient credits to start a session"
    Debug.LogError($"{ex.Status} {ex.ErrorCode}: {ex.Message}");
}

// Callback pattern (onError gets the message; the call still throws, so keep the await inside a try/catch)
await client.CreateCreditSessionAsync(request,
    onSuccess: (session) => Debug.Log($"Created: {session.code}"),
    onError: (error) => Debug.LogError(error)
);
```

**Outcome unknown.** Creating, stopping, deleting and claiming a server (`CreateCreditSessionAsync`, `CreateSubscriptionSessionAsync`, `StopCreditSessionAsync`, `StopSubscriptionSessionAsync`, `StopSessionAsync`, `DeletePendingSessionAsync`, `ClaimPoolServerAsync`), like renaming and rescheduling, are never sent again by the client. When one ends without a clear answer (a timeout, no answer, HTTP 500, 502 or 504, or a 2xx answer that is not JSON), `SvApiException.IsOutcomeUnknown` is true: the change may have been applied. Retrying a create or claim after a timeout can start a second server that is billed too; check your sessions first. A stop is safe to send again (stopping a stopped session answers 400).

**Common errors:**
| Code | Meaning |
|------|---------|
| 400 | Invalid request, e.g. `idleTimeoutMinutes` outside 5–1440, stopping a session that has already stopped, or creating a subscription session with an org key |
| 401 | Invalid or expired API key |
| 403 | Insufficient credits or permissions |
| 404 | Session, pool or game config not found |
| 409 | `ClaimPoolServerAsync`: no warm server free in the pool right now (or the claim is busy, retry) |
| 500 | Server error (report to support) |

## Troubleshooting

### "API key is required"
The key was empty: set the `SPLATTERVAULT_API_KEY` environment variable on the machine running your backend, always-on server or the Editor (restart the Editor after setting it). Don't commit keys to version control, and never put them in a game client build.

### "Game type configuration not found"
Your `gameKey` doesn't match an active config. Check it on your dashboard.

### "Insufficient credits"
Check balance with `GetCreditBalanceAsync()`. Purchase credits on the dashboard.

### IL2CPP Builds (iOS/Android) and code stripping
IL2CPP builds strip managed code that nothing seems to use. Newtonsoft.Json fills the SDK's models by reflection, so a stripped setter or constructor would leave fields empty in a player build.

- The package keeps what it needs by itself, at every stripping level: its editor script `Editor/SvLinkXmlProvider.cs` (an `IUnityLinkerProcessor`) hands the package's `Runtime/link.xml` to the linker in every IL2CPP build, so **there is nothing to copy**. That file keeps `SplatterVault.Core` whole and, of `SplatterVault.Runtime`, the v3 JSON models and the start-up hook (`SplatterVault.Runtime` is also marked `[assembly: AlwaysLinkAssembly]`). `SplatterVaultClient` itself is kept only where your code uses it, so a game client build does not carry the API-key client.
- Why it is needed: `[Preserve]` on a model type keeps the type and its default constructor, not its property setters. Newtonsoft.Json is the only caller of those setters, so without the link.xml the linker removes them even at the Low level, and every answer reads as empty fields (the first sign-in fails with `invalid_response`).
- With a manual install (`Core` and `Runtime` copied into `Assets`) Unity reads `Runtime/link.xml` directly.
- If you also strip Newtonsoft.Json, add it to a link.xml of your own in `Assets`:

```xml
<linker>
  <assembly fullname="Newtonsoft.Json" preserve="all"/>
</linker>
```

## Support

- Dashboard: [splattervault.com](https://splattervault.com)
- Report bugs: `/reportbug` in Discord
- API docs: [splattervault.com/developers?tab=reference](https://splattervault.com/developers?tab=reference)

## License

MIT License. See [LICENSE.md](LICENSE.md) for details.
