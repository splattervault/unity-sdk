using System;
using System.Collections.Generic;

namespace SplatterVault
{
    /// <summary>How the SDK may resend a request after an answer that leaves its outcome unknown (500, 502, 504, no answer).</summary>
    internal enum SvRetryMode
    {
        /// <summary>A read, or a write the API documents as harmless to repeat: resent like any read.</summary>
        Safe,
        /// <summary>A store change: resent only with the same Idempotency-Key on every attempt.</summary>
        IdempotencyKey,
        /// <summary>A data write: resent only when it carries an ifVersion condition.</summary>
        IfVersion,
        /// <summary>Never resent: after an unknown outcome the error says so.</summary>
        Never
    }

    /// <summary>One operation of the Studio API this SDK calls (an entry of the Node SDK's operations table).</summary>
    internal sealed class SvServerOperation
    {
        /// <summary>The operationId in the API description, such as sessions.createCredit.</summary>
        public string Id { get; }
        /// <summary>The HTTP method.</summary>
        public string Method { get; }
        /// <summary>The path below the base URL, with {name} placeholders, exactly as the API description writes it.</summary>
        public string Path { get; }
        /// <summary>How the SDK may resend it.</summary>
        public SvRetryMode Retry { get; }
        /// <summary>Overrides the client's default timeout for this operation (slow operations: imports, server creation).</summary>
        public int? TimeoutMs { get; }
        /// <summary>A POST that only reads (its outcome is never unknown). GETs are reads anyway.</summary>
        public bool Read { get; }
        /// <summary>A public route (security: [] in the description): sent WITHOUT the API key, which it does not need.</summary>
        public bool Public { get; }
        /// <summary>A public route that answers more to a caller with the key (GET /regions/areas): sent without the key unless the call asks for it.</summary>
        public bool KeyOptional { get; }

        /// <summary>Creates one table entry.</summary>
        public SvServerOperation(string id, string method, string path, SvRetryMode retry, int? timeoutMs, bool read, bool isPublic, bool keyOptional)
        {
            Id = id;
            Method = method;
            Path = path;
            Retry = retry;
            TimeoutMs = timeoutMs;
            Read = read || method == "GET";
            Public = isPublic;
            KeyOptional = keyOptional;
        }
    }

    /// <summary>
    /// Every operation of the Studio API this SDK calls, by its operationId: each one an organization API key may call, and
    /// the public ones a studio backend uses. The contract test checks this table against the API description in both directions.
    /// </summary>
    internal static class SvServerOperations
    {
        private const int Slow = 60000;
        private const int Import = 120000;

        /// <summary>All operations by operationId.</summary>
        public static IReadOnlyDictionary<string, SvServerOperation> All { get; } = Build();

        /// <summary>
        /// GET /auth/me: what the API key is (the client's InitializeAsync). The Studio API description does not list it, so it
        /// is not in <see cref="All"/> (which the contract test matches against the description both ways). It is the one
        /// route outside the table, sent under the same rules, as a keyed read.
        /// </summary>
        public static SvServerOperation AuthMe { get; } =
            new SvServerOperation("auth.me", "GET", "/auth/me", SvRetryMode.Safe, null, false, false, false);

        /// <summary>The operation with this id; throws KeyNotFoundException naming the id when there is none.</summary>
        public static SvServerOperation Get(string id)
        {
            if (id != null && All.TryGetValue(id, out var op)) return op;
            throw new KeyNotFoundException("No Studio API operation named \"" + id + "\".");
        }

        private static void Add(Dictionary<string, SvServerOperation> list, string id, string method, string path, SvRetryMode retry,
            int? timeoutMs = null, bool read = false, bool isPublic = false, bool keyOptional = false)
        {
            list.Add(id, new SvServerOperation(id, method, path, retry, timeoutMs, read, isPublic, keyOptional));
        }

        private static IReadOnlyDictionary<string, SvServerOperation> Build()
        {
            var list = new Dictionary<string, SvServerOperation>(StringComparer.Ordinal);
            // ── Game-server sessions ───────────────────────────────────────────────────────────────────────────────────────
            Add(list, "sessions.createCredit", "POST", "/credits/sessions", SvRetryMode.Never, timeoutMs: Slow);
            Add(list, "sessions.listCredit", "GET", "/credits/sessions", SvRetryMode.Safe);
            Add(list, "sessions.stopCredit", "POST", "/credits/sessions/{sessionId}/stop", SvRetryMode.Never, timeoutMs: Slow);
            Add(list, "sessions.renameCredit", "PUT", "/credits/sessions/{sessionId}/friendly-name", SvRetryMode.Never);
            Add(list, "sessions.rescheduleCredit", "PUT", "/credits/sessions/{sessionId}/schedule", SvRetryMode.Never);
            Add(list, "sessions.cancelScheduledCredit", "POST", "/credits/sessions/{sessionId}/cancel-schedule", SvRetryMode.Never);
            Add(list, "sessions.createSubscription", "POST", "/subscriptions/sessions", SvRetryMode.Never, timeoutMs: Slow);
            Add(list, "sessions.listSubscription", "GET", "/subscriptions/sessions", SvRetryMode.Safe);
            Add(list, "sessions.stopSubscription", "POST", "/subscriptions/sessions/{sessionId}/stop", SvRetryMode.Never, timeoutMs: Slow);
            Add(list, "sessions.renameSubscription", "PUT", "/subscriptions/sessions/{sessionId}/friendly-name", SvRetryMode.Never);
            Add(list, "sessions.rescheduleSubscription", "PUT", "/subscriptions/sessions/{sessionId}/schedule", SvRetryMode.Never);
            Add(list, "sessions.cancelScheduledSubscription", "POST", "/subscriptions/sessions/{sessionId}/cancel-schedule", SvRetryMode.Never);
            // "Deletes a session that has not started yet" (Pending or Scheduled, any session type): it removes the server,
            // so a resend after an unknown outcome is left to the caller, as for stop.
            Add(list, "sessions.deletePending", "DELETE", "/subscriptions/sessions/{sessionId}", SvRetryMode.Never, timeoutMs: Slow);
            Add(list, "sessions.listMine", "GET", "/game-sessions/my-sessions", SvRetryMode.Safe);
            Add(list, "sessions.get", "GET", "/game-sessions/{id}", SvRetryMode.Safe);
            Add(list, "games.getConfigurableArgs", "GET", "/game-types/{id}/configurable-args", SvRetryMode.Safe);
            Add(list, "serverPools.claim", "POST", "/server-pools/{id}/claim", SvRetryMode.Never, timeoutMs: Slow);
            Add(list, "serverPools.list", "GET", "/server-pools", SvRetryMode.Safe);
            // Public (no credential), "Ranks the regions": a lookup only.
            Add(list, "regions.nearest", "POST", "/regions/nearest", SvRetryMode.Safe, read: true, isPublic: true);
            // Public, "List the region areas"; "for a private game, send your API key (X-API-Key) with gameKey".
            // Keyed (a website session, personal key or org key may call it), "Places players": a lookup only.
            Add(list, "regions.playerAreas", "POST", "/regions/player-areas", SvRetryMode.Safe, read: true);
            // Keyed (signed-in caller), "Typical time from starting a session ... ready": a lookup only; per-caller, never cached.
            Add(list, "regions.readyTimes", "GET", "/regions/ready-times", SvRetryMode.Safe);
            Add(list, "regions.areas", "GET", "/regions/areas", SvRetryMode.Safe, isPublic: true, keyOptional: true);

            // ── Billing ────────────────────────────────────────────────────────────────────────────────────────────────────
            Add(list, "billing.getCredits", "GET", "/credits", SvRetryMode.Safe);
            Add(list, "billing.getCreditStats", "GET", "/credits/stats", SvRetryMode.Safe);
            Add(list, "billing.getKeyOrgCredits", "GET", "/org/credits", SvRetryMode.Safe);
            Add(list, "billing.getKeyOrgSubscriptions", "GET", "/org/subscription", SvRetryMode.Safe);
            Add(list, "billing.getOrgCredits", "GET", "/organizations/{orgId}/credits", SvRetryMode.Safe);
            Add(list, "billing.getOrgSubscription", "GET", "/organizations/{orgId}/subscription", SvRetryMode.Safe);
            Add(list, "billing.getSubscriptions", "GET", "/subscriptions", SvRetryMode.Safe);
            Add(list, "billing.getUsage", "GET", "/subscriptions/usage", SvRetryMode.Safe);

            // ── Player sign-in (studio backend) ────────────────────────────────────────────────────────────────────────────
            Add(list, "playerAuth.studio.signIn", "POST", "/player-auth/studio", SvRetryMode.Never);
            // "running the same rows again changes nothing"; 503 import_busy: "send the same batch again".
            Add(list, "playerAuth.studio.importPlayers", "POST", "/player-auth/studio/import", SvRetryMode.Safe, timeoutMs: Import);
            Add(list, "playerAuth.studio.erasePlayer", "DELETE", "/player-auth/studio/players/{playerId}", SvRetryMode.Never);

            // ── Player servers (studio backend): a player's own SplatterVault account pays ───────────────────────────────────
            // "The link works once": a second send makes another link, so no retry.
            Add(list, "playerServers.connect.start", "POST", "/studio/player-connect", SvRetryMode.Never);
            // "It works once, within 60 seconds": a resend after an unknown outcome would be refused.
            Add(list, "playerServers.connect.exchange", "POST", "/studio/player-connect/exchange", SvRetryMode.Never);
            Add(list, "playerServers.connection", "GET", "/studio/players/{playerId}/connection", SvRetryMode.Safe);
            Add(list, "playerServers.start", "POST", "/studio/players/{playerId}/servers", SvRetryMode.Never, timeoutMs: Slow);
            Add(list, "playerServers.list", "GET", "/studio/players/{playerId}/servers", SvRetryMode.Safe);
            Add(list, "playerServers.stop", "POST", "/studio/players/{playerId}/servers/{sessionId}/stop", SvRetryMode.Never, timeoutMs: Slow);

            // ── Player data (studio backend) ───────────────────────────────────────────────────────────────────────────────
            // "A lookup only: nobody is created."
            Add(list, "studioData.resolvePlayers", "POST", "/studio-data/games/{gameId}/players/resolve", SvRetryMode.Safe, read: true);
            Add(list, "studioData.getPlayerData", "GET", "/studio-data/games/{gameId}/players/{playerId}/data", SvRetryMode.Safe);
            Add(list, "studioData.updatePlayerData", "PATCH", "/studio-data/games/{gameId}/players/{playerId}/data", SvRetryMode.IfVersion);
            // 204 "Deleted (or there was nothing)".
            Add(list, "studioData.clearPlayerData", "DELETE", "/studio-data/games/{gameId}/players/{playerId}/data", SvRetryMode.Safe);
            Add(list, "studioData.getPlayersData", "POST", "/studio-data/games/{gameId}/data/get", SvRetryMode.Safe, read: true);
            Add(list, "studioData.writePlayersData", "POST", "/studio-data/games/{gameId}/data/write", SvRetryMode.IfVersion);
            Add(list, "studioData.getGameData", "GET", "/studio-data/games/{gameId}/game-data", SvRetryMode.Safe);
            Add(list, "studioData.updateGameData", "PATCH", "/studio-data/games/{gameId}/game-data", SvRetryMode.IfVersion);
            // "Re-sending the same rows changes nothing."
            Add(list, "studioData.importData", "POST", "/studio-data/games/{gameId}/import", SvRetryMode.Safe, timeoutMs: Import);
            Add(list, "studioData.listErasedPlayers", "GET", "/studio-data/erased-players", SvRetryMode.Safe);

            // ── Store (studio backend) ─────────────────────────────────────────────────────────────────────────────────────
            Add(list, "store.studio.getCatalog", "GET", "/store/studio/catalog", SvRetryMode.Safe);
            Add(list, "store.studio.getPlayer", "GET", "/store/studio/players/{player}", SvRetryMode.Safe);
            Add(list, "store.studio.getPlayerHistory", "GET", "/store/studio/players/{player}/history", SvRetryMode.Safe);
            Add(list, "store.studio.grant", "POST", "/store/studio/players/{player}/grants", SvRetryMode.IdempotencyKey);
            Add(list, "store.studio.consume", "POST", "/store/studio/players/{player}/consume", SvRetryMode.IdempotencyKey);
            Add(list, "store.studio.purchase", "POST", "/store/studio/players/{player}/purchases", SvRetryMode.IdempotencyKey);
            Add(list, "store.studio.updateItem", "PATCH", "/store/studio/players/{player}/items/{instanceId}", SvRetryMode.IdempotencyKey);
            Add(list, "store.studio.reverse", "POST", "/store/studio/players/{player}/reversals", SvRetryMode.IdempotencyKey);
            Add(list, "store.studio.syncMetaPurchases", "POST", "/store/studio/players/{player}/platform-purchases/meta", SvRetryMode.Never);
            // "re-running a file changes nothing" (catalog); holdings: "the same row again is unchanged" (once per source).
            Add(list, "store.studio.importCatalog", "POST", "/store/studio/imports/catalog", SvRetryMode.Safe, timeoutMs: Import);
            Add(list, "store.studio.importHoldings", "POST", "/store/studio/imports/holdings", SvRetryMode.Safe, timeoutMs: Import);

            // ── Voice (studio backend): grants and live changes for a session's voice ─────────────────────────────────────
            // Mute, unmute and update leave the same state when repeated, so they are resent; a grant, a revoke, a kick and a
            // batch are never resent (a second send may change what the first did).
            Add(list, "voice.grant", "POST", "/organizations/{orgId}/voice/sessions/{sessionId}/grants", SvRetryMode.Never);
            Add(list, "voice.revoke", "DELETE", "/organizations/{orgId}/voice/sessions/{sessionId}/participants/{participantId}", SvRetryMode.Never);
            Add(list, "voice.mute", "POST", "/organizations/{orgId}/voice/sessions/{sessionId}/participants/{participantId}/mute", SvRetryMode.Safe);
            Add(list, "voice.unmute", "POST", "/organizations/{orgId}/voice/sessions/{sessionId}/participants/{participantId}/unmute", SvRetryMode.Safe);
            Add(list, "voice.kick", "POST", "/organizations/{orgId}/voice/sessions/{sessionId}/participants/{participantId}/kick", SvRetryMode.Never);
            Add(list, "voice.updateParticipant", "PATCH", "/organizations/{orgId}/voice/sessions/{sessionId}/participants/{participantId}", SvRetryMode.Safe);
            Add(list, "voice.batch", "POST", "/organizations/{orgId}/voice/sessions/{sessionId}/participants/batch", SvRetryMode.Never);
            return list;
        }
    }
}
