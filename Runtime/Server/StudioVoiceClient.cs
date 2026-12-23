#if UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace SplatterVault
{
    /// <summary>The JSON bodies of the voice calls that need more than the model's own serialization.</summary>
    internal static class StudioVoiceBodies
    {
        /// <summary>A mute or unmute body: <c>{ "scopes": [...] }</c>, or <c>{}</c> for null or empty scopes (an empty list is refused by the API).</summary>
        public static JObject Mute(IList<string> scopes)
        {
            var body = new JObject();
            if (scopes != null && scopes.Count > 0) body["scopes"] = new JArray(scopes.Cast<object>().ToArray());
            return body;
        }

        /// <summary>A kick body: <c>{ "reason": "..." }</c>, or <c>{}</c>.</summary>
        public static JObject Kick(string reason)
        {
            var body = new JObject();
            if (reason != null) body["reason"] = reason;
            return body;
        }

        /// <summary>An update body; a JSON null only where a clear flag asks for it.</summary>
        public static JObject Update(VoiceParticipantUpdate changes)
        {
            if (changes == null) throw new ArgumentNullException(nameof(changes));
            return Fill(new JObject(), changes.team, changes.clearTeam, changes.observer, changes.channels, changes.clearChannels);
        }

        /// <summary>A batch body: <c>{ "ops": [...] }</c>.</summary>
        public static JObject Batch(IList<VoiceBatchOp> ops)
        {
            var list = new JArray();
            foreach (var op in ops)
            {
                if (op == null) throw new ArgumentException("ops must not hold a null op.", nameof(ops));
                var item = new JObject();
                if (op.participantId != null) item["participantId"] = op.participantId;
                if (op.op != null) item["op"] = op.op;
                if (op.scopes != null && op.scopes.Count > 0) item["scopes"] = new JArray(op.scopes.Cast<object>().ToArray());
                if (op.reason != null) item["reason"] = op.reason;
                list.Add(Fill(item, op.team, op.clearTeam, op.observer, op.channels, op.clearChannels));
            }
            return new JObject { ["ops"] = list };
        }

        private static JObject Fill(JObject body, string team, bool clearTeam, bool? observer, List<VoiceChannelRight> channels, bool clearChannels)
        {
            if (clearTeam && team != null) throw new ArgumentException("Give a team or clearTeam, not both.");
            if (clearChannels && channels != null) throw new ArgumentException("Give channels or clearChannels, not both.");
            if (clearTeam) body["team"] = JValue.CreateNull();
            else if (team != null) body["team"] = team;
            if (observer.HasValue) body["observer"] = observer.Value;
            if (clearChannels) body["channels"] = JValue.CreateNull();
            else if (channels != null) body["channels"] = SplatterVaultClient.StudioBody(channels);
            return body;
        }
    }

    /// <summary>
    /// Voice chat for a live session of a game your organization owns (<c>client.StudioVoice</c>, the Node SDK's
    /// <c>sv.voice</c>): grant voice keys to your players, then mute, unmute, kick, revoke or change them while the match
    /// runs. For an always-on server, a studio backend or editor tools with an ORGANIZATION key, never a match room or a
    /// game client: a player's browser or game client gets only its own grant, never the key. Compiled only in server
    /// builds (UNITY_SERVER), the editor, or with the SPLATTERVAULT_STUDIO define.
    /// <para>Every call throws <see cref="SvApiException"/> on a refusal or no answer (<see cref="SvApiException.ErrorCode"/> is
    /// the refusal's code, such as <c>participant_not_found</c>); onError gets the message first. A refused player of a grant
    /// or a refused op of a batch does not throw: read each entry of the answer. Grant, revoke, kick and batch are never sent
    /// again by the SDK; mute, unmute and update are, because repeating them changes nothing.</para>
    /// <para>When a never-sent-again call fails without a clear answer (no answer, a 500, 502 or 504, a 2xx that is not
    /// JSON, or a <c>CancellationToken</c> cancelled while it was out: then the <see cref="OperationCanceledException"/>'s
    /// <c>InnerException</c> is the <see cref="SvApiException"/>), <see cref="SvApiException.IsOutcomeUnknown"/> is true: it
    /// may have been applied, so read the session's voice roster before deciding. A 429 (<c>rate_limited</c>) means nothing
    /// was applied: wait <see cref="SvApiException.RetryAfter"/> and send it again yourself.</para>
    /// <para>Every call takes <c>orgId</c>, falling back to <see cref="SplatterVaultClient.OrganizationId"/>. A
    /// <c>participantId</c> argument is the 16 lowercase hex characters a grant answered with; anything else is refused before
    /// sending (the <c>participantId</c> inside a batch op is not checked here: a malformed one is that op's <c>invalid_participant_id</c>).</para>
    /// </summary>
    public sealed class StudioVoiceClient
    {
        private const int MaxBatchOps = 64;
        private static readonly Regex ParticipantPattern = new Regex("^[0-9a-f]{16}\\z", RegexOptions.CultureInvariant);

        private readonly SplatterVaultClient _client;

        internal StudioVoiceClient(SplatterVaultClient client)
        {
            _client = client;
        }

        /// <summary>
        /// Grants voice keys for the players of a session (POST /organizations/{orgId}/voice/sessions/{sessionId}/grants). One
        /// result per player, in order: a refused player (such as spectators_full) comes back with ok false and does not fail
        /// the others. Forward each <see cref="VoiceGrantResult.grant"/> to its own player only. Never sent again by the SDK.
        /// </summary>
        /// <param name="sessionId">The live session (1 or more).</param>
        /// <param name="request">The players, and optionally the rooms.</param>
        /// <param name="orgId">The organization; null uses <see cref="SplatterVaultClient.OrganizationId"/>.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a grant already sent may still happen.</param>
        public async Task<VoiceGrantResponse> GrantAsync(
            int sessionId,
            VoiceGrantRequest request,
            int? orgId = null,
            Action<VoiceGrantResponse> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (request == null) throw new ArgumentNullException(nameof(request));
                var call = Call(orgId, sessionId);
                call.Body = SplatterVaultClient.StudioBody(request);
                return Done(await _client.SendAsync("voice.grant", call, cancellationToken), onSuccess);
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Revokes a player's live grants (DELETE .../participants/{participantId}). Never sent again by the SDK.
        /// </summary>
        /// <param name="sessionId">The live session.</param>
        /// <param name="participantId">The player: 16 lowercase hex characters.</param>
        /// <param name="orgId">The organization; null uses <see cref="SplatterVaultClient.OrganizationId"/>.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<VoiceRevokeResult> RevokeAsync(
            int sessionId,
            string participantId,
            int? orgId = null,
            Action<VoiceRevokeResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = Call(orgId, sessionId, participantId);
                return Done(await _client.SendAsync("voice.revoke", call, cancellationToken), onSuccess);
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Server-mutes a player in the given rooms, or in every room when <paramref name="scopes"/> is null or empty
        /// (POST .../participants/{participantId}/mute; empty sends <c>{}</c>). Repeating it changes nothing, so the SDK
        /// sends it again after a failure that may pass.
        /// </summary>
        /// <param name="sessionId">The live session.</param>
        /// <param name="participantId">The player: 16 lowercase hex characters.</param>
        /// <param name="scopes">The rooms ("session", "team"); null or empty for every room.</param>
        /// <param name="orgId">The organization; null uses <see cref="SplatterVaultClient.OrganizationId"/>.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<VoiceMuteResult> MuteAsync(
            int sessionId,
            string participantId,
            IList<string> scopes = null,
            int? orgId = null,
            Action<VoiceMuteResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = Call(orgId, sessionId, participantId);
                call.Body = StudioVoiceBodies.Mute(scopes);
                return Done(await _client.SendAsync("voice.mute", call, cancellationToken), onSuccess);
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Lifts a server mute in the given rooms, or in every room when <paramref name="scopes"/> is null or empty
        /// (POST .../participants/{participantId}/unmute). Sent again after a failure that may pass, like a mute.
        /// </summary>
        /// <param name="sessionId">The live session.</param>
        /// <param name="participantId">The player: 16 lowercase hex characters.</param>
        /// <param name="scopes">The rooms ("session", "team"); null or empty for every room.</param>
        /// <param name="orgId">The organization; null uses <see cref="SplatterVaultClient.OrganizationId"/>.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<VoiceMuteResult> UnmuteAsync(
            int sessionId,
            string participantId,
            IList<string> scopes = null,
            int? orgId = null,
            Action<VoiceMuteResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = Call(orgId, sessionId, participantId);
                call.Body = StudioVoiceBodies.Mute(scopes);
                return Done(await _client.SendAsync("voice.unmute", call, cancellationToken), onSuccess);
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Removes a player from the session's voice and revokes their key (POST .../participants/{participantId}/kick).
        /// Never sent again by the SDK.
        /// </summary>
        /// <param name="sessionId">The live session.</param>
        /// <param name="participantId">The player: 16 lowercase hex characters.</param>
        /// <param name="reason">Optional, at most 200 characters.</param>
        /// <param name="orgId">The organization; null uses <see cref="SplatterVaultClient.OrganizationId"/>.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<VoiceKickResult> KickAsync(
            int sessionId,
            string participantId,
            string reason = null,
            int? orgId = null,
            Action<VoiceKickResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = Call(orgId, sessionId, participantId);
                call.Body = StudioVoiceBodies.Kick(reason);
                return Done(await _client.SendAsync("voice.kick", call, cancellationToken), onSuccess);
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Changes a player's team, observer flag or room rights in place, without a new key (PATCH .../participants/{participantId}).
        /// Give at least one field; <see cref="VoiceParticipantUpdate.clearTeam"/> and <see cref="VoiceParticipantUpdate.clearChannels"/>
        /// clear them. A spectator's team cannot be changed. Repeating it changes nothing, so the SDK sends it again after a
        /// failure that may pass.
        /// </summary>
        /// <param name="sessionId">The live session.</param>
        /// <param name="participantId">The player: 16 lowercase hex characters.</param>
        /// <param name="changes">What to change.</param>
        /// <param name="orgId">The organization; null uses <see cref="SplatterVaultClient.OrganizationId"/>.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<VoiceParticipantUpdated> UpdateAsync(
            int sessionId,
            string participantId,
            VoiceParticipantUpdate changes,
            int? orgId = null,
            Action<VoiceParticipantUpdated> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = Call(orgId, sessionId, participantId);
                call.Body = StudioVoiceBodies.Update(changes);
                return Done(await _client.SendAsync("voice.updateParticipant", call, cancellationToken), onSuccess);
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Applies 1 to 64 changes in order (POST .../participants/batch). A refused op is an entry with ok false in
        /// <see cref="VoiceBatchAnswer.results"/> and does not stop the others or throw; a malformed op fails the whole call.
        /// Never sent again by the SDK.
        /// </summary>
        /// <param name="sessionId">The live session.</param>
        /// <param name="ops">1 to 64 changes.</param>
        /// <param name="orgId">The organization; null uses <see cref="SplatterVaultClient.OrganizationId"/>.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<VoiceBatchAnswer> BatchAsync(
            int sessionId,
            IList<VoiceBatchOp> ops,
            int? orgId = null,
            Action<VoiceBatchAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = Call(orgId, sessionId);
                if (ops == null || ops.Count < 1 || ops.Count > MaxBatchOps)
                    throw new ArgumentException("ops must hold 1 to " + MaxBatchOps.ToString(CultureInfo.InvariantCulture) + " changes.", nameof(ops));
                call.Body = StudioVoiceBodies.Batch(ops);
                return Done(await _client.SendAsync("voice.batch", call, cancellationToken), onSuccess);
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        private static T Done<T>(JToken answer, Action<T> onSuccess)
        {
            T result = SplatterVaultClient.StudioRead<T>(answer);
            onSuccess?.Invoke(result);
            return result;
        }

        /// <summary>Checks the org and session ids and builds the call's path; nothing is sent when one is wrong.</summary>
        private SvServerCall Call(int? orgId, int sessionId)
        {
            int? org = orgId ?? _client.OrganizationId;
            if (!org.HasValue)
                throw new InvalidOperationException(
                    "Organization ID required. Use CreateAsync() to auto-resolve, set OrganizationId, or pass orgId explicitly.");
            if (org.Value < 1) throw new ArgumentException("orgId must be 1 or more.", nameof(orgId));
            if (sessionId < 1) throw new ArgumentException("sessionId must be 1 or more.", nameof(sessionId));
            return new SvServerCall
            {
                Path = new Dictionary<string, string>
                {
                    ["orgId"] = org.Value.ToString(CultureInfo.InvariantCulture),
                    ["sessionId"] = sessionId.ToString(CultureInfo.InvariantCulture)
                }
            };
        }

        /// <summary>As <see cref="Call(int?, int)"/>, plus the player's participantId (16 lowercase hex characters).</summary>
        private SvServerCall Call(int? orgId, int sessionId, string participantId)
        {
            var call = Call(orgId, sessionId);
            if (participantId == null || !ParticipantPattern.IsMatch(participantId))
                throw new ArgumentException("participantId must be 16 lowercase hex characters (the participantId a grant answered with).", nameof(participantId));
            call.Path["participantId"] = participantId;
            return call;
        }
    }
}
#endif
