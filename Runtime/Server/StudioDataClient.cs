#if UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;

namespace SplatterVault
{
    /// <summary>
    /// Player data from your backend (<c>client.StudioData</c>, the Node SDK's <c>sv.playerData</c>): each player's stores
    /// ("player", "readonly", "internal") and the game's own data ("public", "internal"), with versions for safe concurrent
    /// changes (<c>ifVersion</c>). For an always-on server, a studio backend or editor tools with an ORGANIZATION key,
    /// never a match room or a game client. Compiled only in server builds (UNITY_SERVER), the editor, or with the
    /// SPLATTERVAULT_STUDIO define.
    /// <para>Every call throws <see cref="SvApiException"/> on a refusal or no answer, its message starting "API Error: "
    /// (onError gets it first). Writes are all or nothing. The SDK sends a write again only when every op carries
    /// <c>ifVersion</c>, and only after an answer that proves nothing was applied (408, 429, 503). After no answer, a
    /// timeout, a 500, 502 or 504 the write may or may not have been applied: <see cref="SvApiException.IsOutcomeUnknown"/>
    /// is true and it is not sent again. Then read the key again: if its version moved and the value is the one you wrote,
    /// your write was applied; do not simply apply your change again on top of it.</para>
    /// <para><b>Callbacks.</b> If <c>onSuccess</c> throws after a write was applied, <c>onError</c> runs and the exception is
    /// rethrown, although the change was made: don't retry a change from <c>onError</c> or a <c>catch</c> without its
    /// idempotency key (data writes have none: send it with <c>ifVersion</c>, or read the key again first).</para>
    /// </summary>
    public sealed class StudioDataClient
    {
        private readonly SplatterVaultClient _client;

        internal StudioDataClient(SplatterVaultClient client)
        {
            _client = client;
        }

        /// <summary>
        /// SplatterVault player ids for the ids other systems know your players by (POST /studio-data/games/{gameId}/players/resolve),
        /// at most 100. Each ref is a <see cref="StudioPlayerRef"/> or a string (a SplatterVault player id). The answer's id is null for
        /// refs nobody holds. A lookup only: nobody is created.
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="refs">The refs: <see cref="StudioPlayerRef"/> objects or player id strings.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<ResolvePlayersAnswer> ResolveAsync(
            int gameId,
            IEnumerable<object> refs,
            Action<ResolvePlayersAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.resolvePlayers", () =>
            {
                if (refs == null) throw new ArgumentNullException(nameof(refs));
                var list = new JArray();
                foreach (object r in refs)
                {
                    if (r is string s) list.Add(s);
                    else if (r is StudioPlayerRef p) list.Add(SplatterVaultClient.StudioBody(p));
                    else throw new ArgumentException("Each ref must be a StudioPlayerRef or a player id string.", nameof(refs));
                }
                return Game(gameId, new JObject { ["refs"] = list });
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// One player's data in a game, by store and key (GET /studio-data/games/{gameId}/players/{playerId}/data).
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="playerId">The player's SplatterVault id (escaped in the path; null, empty, "." or ".." is refused before sending).</param>
        /// <param name="query">Which stores and keys; null reads everything.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<StudioPlayerDataAnswer> GetAsync(
            int gameId,
            string playerId,
            DataReadQuery query = null,
            Action<StudioPlayerDataAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.getPlayerData", () =>
            {
                SvServerCall call = Game(gameId, null);
                call.Path["playerId"] = playerId;
                call.Query = ReadQuery(query);
                return call;
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Changes one player's data (PATCH /studio-data/games/{gameId}/players/{playerId}/data): at most 100 ops (set, delete,
        /// inc), all or nothing. A failed <c>ifVersion</c> is <c>version_conflict</c> with the current versions in the error's
        /// details. Sent again by the SDK only when every op has an ifVersion (see the class remarks).
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="playerId">The player's SplatterVault id (escaped in the path).</param>
        /// <param name="ops">The ops, in order.</param>
        /// <param name="onSuccess">Optional callback with the results.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a write already sent may still be applied.</param>
        public Task<DataOpResults> UpdateAsync(
            int gameId,
            string playerId,
            IList<DataOp> ops,
            Action<DataOpResults> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.updatePlayerData", () =>
            {
                JArray body = OpsBody(ops, nameof(ops), out bool conditional);
                SvServerCall call = Game(gameId, new JObject { ["ops"] = body });
                call.Path["playerId"] = playerId;
                call.EveryOpHasIfVersion = conditional;
                return call;
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Deletes all of one player's data in a game (DELETE /studio-data/games/{gameId}/players/{playerId}/data); the player
        /// stays. Completes when done, also when there was nothing. Safe to send again, so the SDK does.
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="playerId">The player's SplatterVault id (escaped in the path).</param>
        /// <param name="onSuccess">Optional callback once done.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task ClearAsync(
            int gameId,
            string playerId,
            Action onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                SvServerCall call = Game(gameId, null);
                call.Path["playerId"] = playerId;
                await _client.SendAsync("studioData.clearPlayerData", call, cancellationToken);
                onSuccess?.Invoke();
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Several players' data (POST /studio-data/games/{gameId}/data/get): at most 100 players and 50 keys; the answer's
        /// notFound lists ids of no live player. An empty stores or keys list is refused (it would read everything).
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="request">The players and optionally the stores and keys.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<PlayersDataAnswer> GetManyAsync(
            int gameId,
            PlayersDataRequest request,
            Action<PlayersDataAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.getPlayersData", () =>
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                NonEmpty(request.stores, "stores");
                NonEmpty(request.keys, "keys");
                return Game(gameId, SplatterVaultClient.StudioBody(request));
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Changes several players' data atomically (POST /studio-data/games/{gameId}/data/write): at most 100 players and
        /// 1,000 ops in all, all or nothing across every player. Sent again by the SDK only when every op of every player has
        /// an ifVersion (see the class remarks).
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="request">The writes.</param>
        /// <param name="onSuccess">Optional callback with the results.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a write already sent may still be applied.</param>
        public Task<PlayersWriteAnswer> WriteManyAsync(
            int gameId,
            PlayersWriteRequest request,
            Action<PlayersWriteAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.writePlayersData", () =>
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                if (request.writes == null) throw new ArgumentException("writes is required.", nameof(request));
                bool conditional = request.writes.Count > 0;
                foreach (PlayerWrite w in request.writes)
                {
                    if (w == null) throw new ArgumentException("A write must not be null.", nameof(request));
                    OpsBody(w.ops, "ops", out bool each);
                    if (!each) conditional = false;
                }
                SvServerCall call = Game(gameId, SplatterVaultClient.StudioBody(request));
                call.EveryOpHasIfVersion = conditional;
                return call;
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// The game's own data (GET /studio-data/games/{gameId}/game-data): "public" (players can read it) and "internal" (only
        /// your backend).
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="query">Which stores ("public", "internal") and keys; null reads everything.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<StudioGameDataAnswer> GetGameDataAsync(
            int gameId,
            DataReadQuery query = null,
            Action<StudioGameDataAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.getGameData", () =>
            {
                SvServerCall call = Game(gameId, null);
                call.Query = ReadQuery(query);
                return call;
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Changes the game's data (PATCH /studio-data/games/{gameId}/game-data): set and delete, at most 100 ops, values at
        /// most 256 KiB. Players read "public" within 30 seconds. Sent again by the SDK only when every op has an ifVersion.
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="ops">The ops, in order.</param>
        /// <param name="onSuccess">Optional callback with the results.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a write already sent may still be applied.</param>
        public Task<DataOpResults> UpdateGameDataAsync(
            int gameId,
            IList<GameDataOp> ops,
            Action<DataOpResults> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.updateGameData", () =>
            {
                if (ops == null) throw new ArgumentNullException(nameof(ops));
                var body = new JArray();
                bool conditional = ops.Count > 0;
                foreach (GameDataOp op in ops)
                {
                    if (op == null) throw new ArgumentException("An op must not be null.", nameof(ops));
                    body.Add(SplatterVaultClient.StudioBody(op));
                    if (!op.ifVersion.HasValue) conditional = false;
                }
                SvServerCall call = Game(gameId, new JObject { ["ops"] = body });
                call.EveryOpHasIfVersion = conditional;
                return call;
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Imports player and game data (POST /studio-data/games/{gameId}/import): at most 1,000 rows (8 MiB). dryRun true
        /// writes nothing. The same rows again change nothing, so the SDK sends it again after a failure that may pass. Each
        /// send may take up to 120 s (or the client's timeout when that is longer).
        /// </summary>
        /// <param name="gameId">One of your organization's games.</param>
        /// <param name="request">dryRun and the rows.</param>
        /// <param name="onSuccess">Optional callback with the report.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<DataImportReport> ImportAsync(
            int gameId,
            DataImportRequest request,
            Action<DataImportReport> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.importData", () =>
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                return Game(gameId, SplatterVaultClient.StudioBody(request));
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// One page (oldest first, 500 at most) of your organization's erased players, for deleting what you keep about them
        /// (GET /studio-data/erased-players). Store the answer's <c>next</c> and pass it back as the cursor; <c>more</c> true
        /// means call again now.
        /// </summary>
        /// <param name="query">The cursor, or for the very first call a since time; null starts at the beginning.</param>
        /// <param name="onSuccess">Optional callback with the page.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public Task<ErasedPlayersPage> ListErasedPlayersAsync(
            ErasedPlayersQuery query = null,
            Action<ErasedPlayersPage> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return Run("studioData.listErasedPlayers", () =>
            {
                string cursor = query?.cursor;
                string since = null;
                if (cursor == null && query != null)
                {
                    if (query.since != null && query.sinceTime.HasValue)
                        throw new ArgumentException("Give since or sinceTime, not both.", nameof(query));
                    since = query.since ?? (query.sinceTime.HasValue
                        ? query.sinceTime.Value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture)
                        : null);
                }
                return new SvServerCall
                {
                    Query = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("cursor", cursor),
                        new KeyValuePair<string, string>("since", since)
                    }
                };
            }, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Every page of erased players from the cursor (or since time) until a page says <c>more</c> false: call
        /// <see cref="StudioErasedPlayersPager.NextAsync"/> until it answers null. (An <c>IAsyncEnumerable</c> needs C# 8 on a
        /// newer runtime than Unity's, so this is a pager; Node's <c>erasedPlayerPages</c>.) Save each page's <c>next</c> once
        /// you have handled it, and start there next time (poll every few minutes). Makes the pager only; nothing is sent
        /// until <c>NextAsync</c>.
        /// </summary>
        /// <param name="query">The cursor, or for the very first call a since time; null starts at the beginning.</param>
        public StudioErasedPlayersPager ErasedPlayerPagesAsync(ErasedPlayersQuery query = null)
        {
            return new StudioErasedPlayersPager(this, query);
        }

        // ── helpers ─────────────────────────────────────────────────────────────────────────────────────────────────────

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

        private static SvServerCall Game(int gameId, JToken body)
        {
            return new SvServerCall
            {
                Path = new Dictionary<string, string> { ["gameId"] = gameId.ToString(CultureInfo.InvariantCulture) },
                Body = body
            };
        }

        /// <summary>The ops as JSON; <paramref name="conditional"/> is true when there is at least one and every one has an ifVersion (computed here, never passed in).</summary>
        private static JArray OpsBody(IList<DataOp> ops, string name, out bool conditional)
        {
            if (ops == null) throw new ArgumentNullException(name);
            var body = new JArray();
            conditional = ops.Count > 0;
            foreach (DataOp op in ops)
            {
                if (op == null) throw new ArgumentException("An op must not be null.", name);
                body.Add(SplatterVaultClient.StudioBody(op));
                if (!op.ifVersion.HasValue) conditional = false;
            }
            return body;
        }

        private static void NonEmpty(List<string> list, string name)
        {
            if (list != null && list.Count == 0)
                throw new ArgumentException(name + " must not be empty: leave it out to read every one, or name at least one.");
        }

        private static IList<KeyValuePair<string, string>> ReadQuery(DataReadQuery query)
        {
            if (query == null) return null;
            NonEmpty(query.stores, "stores");
            NonEmpty(query.keys, "keys");
            return new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("stores", query.stores == null ? null : string.Join(",", query.stores)),
                new KeyValuePair<string, string>("keys", query.keys == null ? null : string.Join(",", query.keys)),
                new KeyValuePair<string, string>("keysOnly", query.keysOnly.HasValue ? (query.keysOnly.Value ? "true" : "false") : null)
            };
        }
    }

    /// <summary>
    /// Reads every page of erased players (<see cref="StudioDataClient.ErasedPlayerPagesAsync"/>). Not for use from several
    /// threads at once.
    /// </summary>
    public sealed class StudioErasedPlayersPager
    {
        private readonly StudioDataClient _data;
        private ErasedPlayersQuery _next;
        private bool _done;
        private SvApiException _badCursor;

        internal StudioErasedPlayersPager(StudioDataClient data, ErasedPlayersQuery start)
        {
            _data = data;
            _next = start == null ? new ErasedPlayersQuery() : new ErasedPlayersQuery { cursor = start.cursor, since = start.since, sinceTime = start.sinceTime };
        }

        /// <summary>True once the walk is over: a page said <c>more</c> false (the next <see cref="NextAsync"/> answers null), or a page gave no usable new cursor and that was reported (every call then throws; check the failure, not just Done).</summary>
        public bool Done
        {
            get { return _done; }
        }

        /// <summary>
        /// The next page (the first call reads from the starting cursor or since time, each later one from the previous page's
        /// <c>next</c>), or null once the last page (<c>more</c> false) has been given. A failed request throws and can be tried
        /// again. A page that says <c>more</c> but gives no new cursor is still given (it holds real data); the call after it
        /// throws <c>invalid_response</c> (<see cref="SvApiException.InvalidResponseCode"/>), and so does every call after it (the walk is over, and it is never reported as a normal end).
        /// </summary>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException).</param>
        public async Task<ErasedPlayersPage> NextAsync(CancellationToken cancellationToken = default)
        {
            if (_badCursor != null)
            {
                // Sticky: a caller that catches this and loops must not mistake it for a normal end.
                _done = true;
                throw _badCursor;
            }
            if (_done) return null;
            ErasedPlayersPage page = await _data.ListErasedPlayersAsync(_next, cancellationToken: cancellationToken);
            if (page == null || !page.more) _done = true;
            else if (string.IsNullOrEmpty(page.next) || page.next == _next.cursor)
            {
                // A page that says "more" but gives no new cursor would be asked for again forever.
                _badCursor = StudioStoreClient.BadCursorError("studioData.listErasedPlayers", "API Error: the answer says there is more but gives no new cursor.");
            }
            else _next = new ErasedPlayersQuery { cursor = page.next };
            return page;
        }
    }
}
#endif
