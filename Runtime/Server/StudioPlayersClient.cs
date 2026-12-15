#if UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO
using System;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SplatterVault
{
    /// <summary>
    /// Studio player sign-in from your backend (<c>client.StudioPlayers</c>, the Node SDK's <c>sv.players</c>): sign players
    /// in with your own ids, import players from other systems, erase players. For an always-on server, a studio backend
    /// or editor tools with an ORGANIZATION key, never a match room or a game client: the key that signs players in must
    /// not ship in a build players have. Compiled only in server builds (UNITY_SERVER), the editor, or with the
    /// SPLATTERVAULT_STUDIO define.
    /// <para>Every call throws <see cref="SvApiException"/> on a refusal or no answer, its message starting "API Error: "
    /// (onError gets it first), like the client's other calls. A sign-in or an erase that got no answer (or a 500, 502,
    /// 504) is never sent again by the SDK: <see cref="SvApiException.IsOutcomeUnknown"/> says so. An import is sent again
    /// after a failure that may pass (the same rows again change nothing).</para>
    /// <para><b>Callbacks.</b> If <c>onSuccess</c> throws after a write was applied, <c>onError</c> runs and the exception is
    /// rethrown, although the change was made: don't retry a change from <c>onError</c> or a <c>catch</c> without its
    /// idempotency key (sign-ins and erases have none: check the player first).</para>
    /// </summary>
    public sealed class StudioPlayersClient
    {
        private readonly SplatterVaultClient _client;

        internal StudioPlayersClient(SplatterVaultClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Signs a player in with your own id for them (<see cref="StudioSignInRequest.externalId"/>, 1 to 128 visible ASCII
        /// characters) and answers a player token (about an hour) to hand to that player's game client
        /// (POST /player-auth/studio). The same externalId is always the same player. The key needs org:issue_player_tokens,
        /// and the game's "studio" sign-in must be on. Never sent again by the SDK.
        /// </summary>
        /// <param name="request">The game (gameId or gameKey), your id for the player and an optional display name.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a sign-in already sent may still happen.</param>
        public async Task<PlayerSignIn> SignInAsync(
            StudioSignInRequest request,
            Action<PlayerSignIn> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                JToken answer = await _client.SendAsync("playerAuth.studio.signIn", new SvServerCall { Body = SplatterVaultClient.StudioBody(request) }, cancellationToken);
                PlayerSignIn result = SplatterVaultClient.StudioRead<PlayerSignIn>(answer);
                onSuccess?.Invoke(result);
                return result;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Imports players from other systems (POST /player-auth/studio/import): at most 1,000 rows (1 MB) of identities,
        /// emails, bcrypt password hashes and names. <see cref="PlayerImportRequest.dryRun"/> true writes nothing. The same
        /// rows again change nothing, so the SDK sends it again after a failure that may pass. Each send may take up to
        /// 120 s (or the client's timeout when that is longer). The key needs org:import_players.
        /// </summary>
        /// <param name="request">The game (gameId or gameKey), dryRun and the rows.</param>
        /// <param name="onSuccess">Optional callback with the report.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<PlayerImportReport> ImportAsync(
            PlayerImportRequest request,
            Action<PlayerImportReport> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                JToken answer = await _client.SendAsync("playerAuth.studio.importPlayers", new SvServerCall { Body = SplatterVaultClient.StudioBody(request) }, cancellationToken);
                PlayerImportReport result = SplatterVaultClient.StudioRead<PlayerImportReport>(answer);
                onSuccess?.Invoke(result);
                return result;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Erases a player and everything every studio service keeps about them: identities, data in every game, store
        /// holdings (DELETE /player-auth/studio/players/{playerId}). It cannot be undone, and their tokens stop working.
        /// Completes when erased (204). Never sent again by the SDK. The key needs org:issue_player_tokens.
        /// </summary>
        /// <param name="playerId">The player's SplatterVault id (escaped in the path; null, empty, "." or ".." is refused before sending).</param>
        /// <param name="onSuccess">Optional callback once erased.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); an erase already sent may still happen.</param>
        public async Task EraseAsync(
            string playerId,
            Action onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                await _client.SendAsync("playerAuth.studio.erasePlayer", SplatterVaultClient.At("playerId", playerId), cancellationToken);
                onSuccess?.Invoke();
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }
    }
}
#endif
