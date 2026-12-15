#if UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;

namespace SplatterVault
{
    /// <summary>
    /// Your organization's store from your backend (<c>client.StudioStore</c>, the Node SDK's <c>sv.store</c>): virtual
    /// currencies and items, players' holdings, and server-side changes (grant, consume, purchase, update an item, reverse),
    /// each applied exactly once per Idempotency-Key. For an always-on server, a studio backend or editor tools with an
    /// ORGANIZATION key, never a match room or a game client. Compiled only in server builds (UNITY_SERVER), the editor, or
    /// with the SPLATTERVAULT_STUDIO define.
    /// <para>A player is named by their SplatterVault id (uuid) or by another system's id for them: <c>steam:&lt;SteamID&gt;</c>,
    /// <c>meta:&lt;org-scoped id&gt;</c>, <c>studio:&lt;your id&gt;</c>, <c>xsolla:&lt;Login project id&gt;:&lt;user id&gt;</c>,
    /// <c>playfab:&lt;title id&gt;:&lt;PlayFabId&gt;</c>, <c>supabase:&lt;project ref&gt;:&lt;user id&gt;</c>. The SDK escapes it in the
    /// path (null, empty, "." or ".." is refused before sending).</para>
    /// <para><b>Idempotency.</b> Every change sends an Idempotency-Key: the SDK makes one per call (1-128 visible ASCII
    /// characters) and sends that same key on each of its own retries; pass <c>idempotencyKey</c> to choose it. A repeat
    /// answers the first result with <c>replayed</c> true. The key is on <see cref="SvApiException.IdempotencyKey"/> when a
    /// change fails: after no answer, a timeout, a 500, 502 or 504 the change may or may not have happened, so send it
    /// again with that key.</para>
    /// <para>Every call throws <see cref="SvApiException"/> on a refusal or no answer, its message starting "API Error: "
    /// (onError gets it first). The Meta purchase check is never sent again by the SDK; the imports are (the same rows
    /// again change nothing).</para>
    /// <para><b>Callbacks.</b> If <c>onSuccess</c> throws after a write was applied, <c>onError</c> runs and the exception is
    /// rethrown, although the change was made: don't retry a change from <c>onError</c> or a <c>catch</c> without its
    /// idempotency key (<see cref="SvApiException.IdempotencyKey"/>, or the one you passed).</para>
    /// </summary>
    public sealed class StudioStoreClient
    {
        private readonly SplatterVaultClient _client;

        internal StudioStoreClient(SplatterVaultClient client)
        {
            _client = client;
        }

        /// <summary>
        /// The whole catalog (archived entries too) and the store's settings (GET /store/studio/catalog). The key needs
        /// org:view_economy or org:grant_economy.
        /// </summary>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<StudioStoreCatalog> GetCatalogAsync(
            Action<StudioStoreCatalog> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("store.studio.getCatalog", () => new SvServerCall(), onSuccess, onError, cancellationToken);
        }

        /// <summary>A player's balances and items (GET /store/studio/players/{player}).</summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them (see the class remarks).</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<StoreHoldings> GetPlayerAsync(
            string player,
            Action<StoreHoldings> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("store.studio.getPlayer", () => ForPlayer(player, null), onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// One page (50) of a player's store history, newest first (GET /store/studio/players/{player}/history). Pass the
        /// answer's <c>next</c> as <paramref name="before"/> for older ones (<c>next</c> is null on the last page). See
        /// <see cref="HistoryPagesAsync"/> to walk every page.
        /// </summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them.</param>
        /// <param name="before">The previous page's <c>next</c>; null for the newest page.</param>
        /// <param name="onSuccess">Optional callback with the page.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<StoreHistoryPage> GetHistoryAsync(
            string player,
            string before = null,
            Action<StoreHistoryPage> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("store.studio.getPlayerHistory", () =>
            {
                SvServerCall call = ForPlayer(player, null);
                call.Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("before", string.IsNullOrEmpty(before) ? null : before) };
                return call;
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Every page of a player's store history, newest first, from <paramref name="before"/> (default: the newest): call
        /// <see cref="StudioStoreHistoryPager.NextAsync"/> until it answers null. (Node's <c>historyPages</c>.) Makes the
        /// pager only; nothing is sent until <c>NextAsync</c>.
        /// </summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them.</param>
        /// <param name="before">Where to start (a page's <c>next</c>); null for the newest.</param>
        public StudioStoreHistoryPager HistoryPagesAsync(string player, string before = null)
        {
            return new StudioStoreHistoryPager(this, player, before);
        }

        /// <summary>
        /// Gives a player items and currency (POST /store/studio/players/{player}/grants): 1 to 50 lines, each an item
        /// (sku, quantity, custom) or a currency (currency, amount). Bundles give their contents; currency caps and
        /// <c>maxOwned</c> apply. The key needs org:grant_economy. Applied once per key (see the class remarks).
        /// </summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them.</param>
        /// <param name="request">The lines and an optional reason.</param>
        /// <param name="idempotencyKey">Your key (1-128 visible ASCII characters); null makes a new one for this call, reused on every retry. Pass your own if you will send the change again yourself (after a restart, say). After a cancellation the key is on <c>((SvApiException)oce.InnerException).IdempotencyKey</c> when the send had begun; onError gets only the message, not the key.</param>
        /// <param name="onSuccess">Optional callback with the result.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a change already sent may still happen.</param>
        public Task<StoreTxnResult> GrantAsync(
            string player,
            StoreGrantRequest request,
            string idempotencyKey = null,
            Action<StoreTxnResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Change("store.studio.grant", player, request, idempotencyKey, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Uses up or takes a player's items and currency (POST /store/studio/players/{player}/consume): by sku (oldest
        /// first), by instance id, or a currency amount, never below zero (<c>insufficient_items</c> /
        /// <c>insufficient_funds</c> otherwise). Applied once per key.
        /// </summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them.</param>
        /// <param name="request">The lines and an optional reason.</param>
        /// <param name="idempotencyKey">Your key (1-128 visible ASCII characters); null makes a new one for this call, reused on every retry. Pass your own if you will send the change again yourself (after a restart, say). After a cancellation the key is on <c>((SvApiException)oce.InnerException).IdempotencyKey</c> when the send had begun; onError gets only the message, not the key.</param>
        /// <param name="onSuccess">Optional callback with the result.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a change already sent may still happen.</param>
        public Task<StoreTxnResult> ConsumeAsync(
            string player,
            StoreStudioConsumeRequest request,
            string idempotencyKey = null,
            Action<StoreTxnResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Change("store.studio.consume", player, request, idempotencyKey, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Buys an item with the player's virtual currency, from the server (POST /store/studio/players/{player}/purchases;
        /// the item's player-purchase switch does not apply). Send <c>expectedPrice</c> to refuse a changed price
        /// (<c>price_changed</c>). Applied once per key.
        /// </summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them.</param>
        /// <param name="request">The sku, currency and optional quantity, expectedPrice and reason.</param>
        /// <param name="idempotencyKey">Your key (1-128 visible ASCII characters); null makes a new one for this call, reused on every retry. Pass your own if you will send the change again yourself (after a restart, say). After a cancellation the key is on <c>((SvApiException)oce.InnerException).IdempotencyKey</c> when the send had begun; onError gets only the message, not the key.</param>
        /// <param name="onSuccess">Optional callback with the result.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a change already sent may still happen.</param>
        public Task<StoreTxnResult> PurchaseAsync(
            string player,
            StoreStudioPurchaseRequest request,
            string idempotencyKey = null,
            Action<StoreTxnResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Change("store.studio.purchase", player, request, idempotencyKey, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Sets the custom data of one of a player's items (PATCH /store/studio/players/{player}/items/{instanceId}): a JSON
        /// object of at most 1 KB, or null (in the request) to clear it. Applied once per key.
        /// </summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them.</param>
        /// <param name="instanceId">The item's instance id (escaped in the path).</param>
        /// <param name="request">The new custom data.</param>
        /// <param name="idempotencyKey">Your key (1-128 visible ASCII characters); null makes a new one for this call, reused on every retry. Pass your own if you will send the change again yourself (after a restart, say). After a cancellation the key is on <c>((SvApiException)oce.InnerException).IdempotencyKey</c> when the send had begun; onError gets only the message, not the key.</param>
        /// <param name="onSuccess">Optional callback with the result.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a change already sent may still happen.</param>
        public Task<StoreTxnResult> UpdateItemAsync(
            string player,
            string instanceId,
            StoreItemUpdateRequest request,
            string idempotencyKey = null,
            Action<StoreTxnResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("store.studio.updateItem", () =>
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                // A null custom clears the data, so it is sent as JSON null (the serializer would leave it out).
                SvServerCall call = ForPlayer(player, new JObject { ["custom"] = request.custom == null ? JValue.CreateNull() : (JToken)request.custom.DeepClone() });
                call.Path["instanceId"] = instanceId;
                call.IdempotencyKey = idempotencyKey;
                return call;
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Reverses an earlier change, named by its <c>txn</c> id or by the <c>originalKey</c> (the Idempotency-Key it was sent
        /// with) (POST /store/studio/players/{player}/reversals): takes back what the player still holds and gives back what
        /// it took; what was spent already is in <c>shortfall</c>. Once per change (<c>already_reversed</c>). Applied once per key.
        /// </summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them.</param>
        /// <param name="request">The change to reverse (txn or originalKey) and an optional reason.</param>
        /// <param name="idempotencyKey">Your key (1-128 visible ASCII characters); null makes a new one for this call, reused on every retry. Pass your own if you will send the change again yourself (after a restart, say). After a cancellation the key is on <c>((SvApiException)oce.InnerException).IdempotencyKey</c> when the send had begun; onError gets only the message, not the key.</param>
        /// <param name="onSuccess">Optional callback with the result.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a change already sent may still happen.</param>
        public Task<StoreTxnResult> ReverseAsync(
            string player,
            StoreReversalRequest request,
            string idempotencyKey = null,
            Action<StoreTxnResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Change("store.studio.reverse", player, request, idempotencyKey, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Checks the player's Meta Quest purchases and grants what is new (POST /store/studio/players/{player}/platform-purchases/meta;
        /// the player must have Meta linked). Never sent again by the SDK.
        /// </summary>
        /// <param name="player">The player: their SplatterVault id or another system's id for them.</param>
        /// <param name="request">The game and optionally the Meta app.</param>
        /// <param name="onSuccess">Optional callback with the counts.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<MetaPurchaseSyncAnswer> SyncMetaPurchasesAsync(
            string player,
            StudioMetaPurchaseSyncRequest request,
            Action<MetaPurchaseSyncAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("store.studio.syncMetaPurchases", () =>
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                return ForPlayer(player, SplatterVaultClient.StudioBody(request));
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Imports a catalog (POST /store/studio/imports/catalog): <c>format</c> "playfab", "xsolla" or "sv", 1 to 1,000 rows.
        /// Re-running a file changes nothing, so the SDK sends it again after a failure that may pass. The key needs
        /// org:manage_economy. Each send may take up to 120 s (or the client's timeout when that is longer).
        /// </summary>
        /// <param name="request">dryRun, format, optional overwrite and codeMap, and the rows.</param>
        /// <param name="onSuccess">Optional callback with the report.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<StoreImportReport> ImportCatalogAsync(
            StoreCatalogImportRequest request,
            Action<StoreImportReport> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("store.studio.importCatalog", () =>
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                return new SvServerCall { Body = SplatterVaultClient.StudioBody(request) };
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Imports players' balances and items (POST /store/studio/imports/holdings): 1 to 1,000 rows; each player once per
        /// <c>source</c>, so the same rows again change nothing and the SDK sends it again after a failure that may pass. The
        /// key needs org:manage_economy. Each send may take up to 120 s (or the client's timeout when that is longer).
        /// </summary>
        /// <param name="request">gameId, dryRun, the rows and the optional source, codeMap and flags.</param>
        /// <param name="onSuccess">Optional callback with the report.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<StoreImportReport> ImportHoldingsAsync(
            StoreHoldingsImportRequest request,
            Action<StoreImportReport> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("store.studio.importHoldings", () =>
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                return new SvServerCall { Body = SplatterVaultClient.StudioBody(request) };
            }, onSuccess, onError, cancellationToken);
        }

        // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

        private Task<StoreTxnResult> Change(string operation, string player, object request, string idempotencyKey,
            Action<StoreTxnResult> onSuccess, Action<string> onError, CancellationToken cancellationToken)
        {
            return Run(operation, () =>
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                SvServerCall call = ForPlayer(player, SplatterVaultClient.StudioBody(request));
                call.IdempotencyKey = idempotencyKey;
                return call;
            }, onSuccess, onError, cancellationToken);
        }

        private async Task<T> Run<T>(string operation, Func<SvServerCall> build, Action<T> onSuccess, Action<string> onError, CancellationToken cancellationToken)
        {
            try
            {
                JToken answer = await _client.SendAsync(operation, build(), cancellationToken);
                T result = SplatterVaultClient.StudioRead<T>(answer);
                onSuccess?.Invoke(result);
                return result;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>The error of a pager whose last page said there is more but gave no usable new cursor, stamped like the sender's errors (nothing was sent for it, so Attempts is 0).</summary>
        internal static SvApiException BadCursorError(string operationId, string message)
        {
            SvServerOperation op = SvServerOperations.Get(operationId);
            return new SvApiException(200, SvApiException.InvalidResponseCode, message)
            {
                OperationId = op.Id,
                Method = op.Method,
                Path = op.Path
            };
        }

        private static SvServerCall ForPlayer(string player, JToken body)
        {
            return new SvServerCall
            {
                Path = new Dictionary<string, string> { ["player"] = player },
                Body = body
            };
        }
    }

    /// <summary>
    /// Reads every page of a player's store history (<see cref="StudioStoreClient.HistoryPagesAsync"/>). Not for use from
    /// several threads at once.
    /// </summary>
    public sealed class StudioStoreHistoryPager
    {
        private readonly StudioStoreClient _store;
        private readonly string _player;
        private string _before;
        private bool _done;
        private SvApiException _badCursor;

        internal StudioStoreHistoryPager(StudioStoreClient store, string player, string before)
        {
            _store = store;
            _player = player;
            _before = string.IsNullOrEmpty(before) ? null : before;
        }

        /// <summary>True once the walk is over: the last page (no <c>next</c>) was given, and the next <see cref="NextAsync"/> answers null; or a page repeated its cursor and that was reported (every call then throws; check the failure, not just Done).</summary>
        public bool Done
        {
            get { return _done; }
        }

        /// <summary>
        /// The next page (the first call reads from the starting <c>before</c>, each later one from the previous page's
        /// <c>next</c>), or null once the last page (no <c>next</c>) has been given. A failed request throws and can be tried
        /// again. A page whose <c>next</c> repeats the cursor it was asked with is still given (it holds real data); the call
        /// after it throws <c>invalid_response</c> (<see cref="SvApiException.InvalidResponseCode"/>), and so does every call after it (the walk is over, and it is never reported as a normal end).
        /// </summary>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException).</param>
        public async Task<StoreHistoryPage> NextAsync(CancellationToken cancellationToken = default)
        {
            if (_badCursor != null)
            {
                // Sticky: a caller that catches this and loops must not mistake it for a normal end.
                _done = true;
                throw _badCursor;
            }
            if (_done) return null;
            StoreHistoryPage page = await _store.GetHistoryAsync(_player, _before, cancellationToken: cancellationToken);
            if (page == null || string.IsNullOrEmpty(page.next)) _done = true;
            else if (page.next == _before)
            {
                // A next cursor equal to the one just used would be asked for again forever.
                _badCursor = StudioStoreClient.BadCursorError("store.studio.getPlayerHistory", "API Error: the answer gives the same cursor again.");
            }
            else _before = page.next;
            return page;
        }
    }
}
#endif
