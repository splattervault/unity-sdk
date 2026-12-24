using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SplatterVault
{
    // The request and answer shapes of the voice calls (client.StudioVoice), named as the Node SDK names them. Plain JSON
    // data that holds no key, so they compile in every build (the calls themselves are behind the studio guard), and
    // Runtime/link.xml keeps each one for IL2CPP. Null fields are not sent.

    /// <summary>One room right of a player: whether they may speak and listen in the room <see cref="scope"/> names.</summary>
    [Serializable]
    public class VoiceChannelRight
    {
        /// <summary>The room: "session" or "team".</summary>
        public string scope;

        /// <summary>May speak in the room.</summary>
        public bool? speak;

        /// <summary>May listen in the room.</summary>
        public bool? listen;
    }

    /// <summary>One player of a grant request. <see cref="externalId"/> and <see cref="displayName"/> are needed, and with default voice settings <see cref="devicePublicKey"/> too; the rest is optional.</summary>
    [Serializable]
    public class VoiceGrantPlayer
    {
        /// <summary>Your own id for the player; the answer names it again.</summary>
        public string externalId;
        /// <summary>The name other players see.</summary>
        public string displayName;
        /// <summary>Your own reference for the player in the game (the voice roster shows it as <c>gameRef</c>).</summary>
        public string gameRef;
        /// <summary>The player's team room, when the game has teams.</summary>
        public string team;
        /// <summary>The player's age category.</summary>
        public string ageCategory;
        /// <summary>The player's device public key, made by their own client and sent to your backend (Unity: <c>SvVoice.NewDeviceKey()</c> of the voice package <c>com.splattervault.sdk.voice</c>, a new key for every grant; browser: <c>SvVoice.getDeviceKey()</c> of the voice client for the web, not published yet, the same stored key every time). After an unknown outcome grant again with the same key. Today players can join voice only from Unity games on Meta Quest; there is no PC, phone, browser or Unreal player client yet. Required with default voice settings (else <c>device_key_required</c>).</summary>
        public string devicePublicKey;
        /// <summary>"web" marks a browser player. Browser voice is not available yet: leave it out for now.</summary>
        public string platform;
        /// <summary>Listens to everyone but is never heard.</summary>
        public bool? observer;
        /// <summary>A spectator: hears the match, talks only in the spectators' own room; counted against the game's maxSpectators, outside the player cap. Null (like leaving it out) is not sent.</summary>
        public bool? spectator;
        /// <summary>Per-room rights; when null the player gets the game's defaults.</summary>
        public List<VoiceChannelRight> channels;
    }

    /// <summary>A grant request (POST .../voice/sessions/{sessionId}/grants): 1 to 64 players.</summary>
    [Serializable]
    public class VoiceGrantRequest
    {
        /// <summary>The players to grant voice keys to.</summary>
        public List<VoiceGrantPlayer> players;
        /// <summary>Optional: the rooms to open ("proximity", "session", "team"). Stored with the grant: they hold for every token and live update from it. Null or empty: every room the game allows.</summary>
        public List<string> scopes;
    }

    /// <summary>The answer for one player of a grant, in the order asked.</summary>
    [Serializable]
    public class VoiceGrantResult
    {
        /// <summary>Your id for the player, as sent.</summary>
        public string externalId;
        /// <summary>False when this player was refused (<see cref="error"/> says why, such as spectators_full); the others are not affected.</summary>
        public bool ok;
        /// <summary>The refusal code of this player, or null.</summary>
        public string error;
        /// <summary>The player's participantId: 16 lowercase hex characters, used by revoke, mute, kick and update.</summary>
        public string participantId;
        /// <summary>The player's team room.</summary>
        public string team;
        /// <summary>The player's age category.</summary>
        public string ageCategory;
        /// <summary>The player was granted as a spectator.</summary>
        public bool spectator;
        /// <summary>
        /// The grant, as the API answered it. Forward <c>grant.ToString(Formatting.None)</c> to that player only (it holds
        /// their voice key); never to other players, never into a log.
        /// </summary>
        public JObject grant;
    }

    /// <summary>The answer of a grant.</summary>
    [Serializable]
    public class VoiceGrantResponse
    {
        /// <summary>The session.</summary>
        public int sessionId;
        /// <summary>The trust level of the session's voice.</summary>
        public string trustLevel;
        /// <summary>One entry per player asked, in order.</summary>
        public List<VoiceGrantResult> grants;
    }

    /// <summary>The answer of a revoke.</summary>
    [Serializable]
    public class VoiceRevokeResult
    {
        /// <summary>How many live grants were revoked.</summary>
        public int revoked;
    }

    /// <summary>The answer of a mute or an unmute.</summary>
    [Serializable]
    public class VoiceMuteResult
    {
        /// <summary>The player.</summary>
        public string participantId;
        /// <summary>The rooms the player is now server-muted in.</summary>
        public List<string> mutedScopes;
    }

    /// <summary>The answer of a kick.</summary>
    [Serializable]
    public class VoiceKickResult
    {
        /// <summary>The player.</summary>
        public string participantId;
        /// <summary>True when the player was removed.</summary>
        public bool kicked;
    }

    /// <summary>Changes to a player (PATCH): give at least one. A spectator's team cannot be changed.</summary>
    [Serializable]
    public class VoiceParticipantUpdate
    {
        /// <summary>The new team; null leaves it as it is (see <see cref="clearTeam"/>).</summary>
        public string team;
        /// <summary>True sends <c>"team": null</c>, which clears the team. Not with <see cref="team"/>.</summary>
        [JsonIgnore] public bool clearTeam;
        /// <summary>The new observer flag; null leaves it.</summary>
        public bool? observer;
        /// <summary>The new room rights; null leaves them (see <see cref="clearChannels"/>).</summary>
        public List<VoiceChannelRight> channels;
        /// <summary>True sends <c>"channels": null</c>, which clears the stored rights and goes back to the scopes the grant was given. Not with <see cref="channels"/>.</summary>
        [JsonIgnore] public bool clearChannels;
    }

    /// <summary>The answer of an update.</summary>
    [Serializable]
    public class VoiceParticipantUpdated
    {
        /// <summary>The player.</summary>
        public string participantId;
        /// <summary>The player's version, which grows with each change.</summary>
        public int ver;
        /// <summary>The player's team now.</summary>
        public string team;
        /// <summary>The observer flag now.</summary>
        public bool observer;
        /// <summary>The rights the player's next voice token carries now, after the game's voice settings (session and team only), not the rights you stored. Empty when the player has no session or team room.</summary>
        public List<VoiceChannelRight> channels;
    }

    /// <summary>One change of a batch.</summary>
    [Serializable]
    public class VoiceBatchOp
    {
        /// <summary>The player: 16 lowercase hex characters. Not checked here: a malformed one comes back as that op's <c>invalid_participant_id</c>.</summary>
        public string participantId;
        /// <summary>The change: "mute", "unmute", "kick" or "update". A batch has no revoke: use <c>RevokeAsync</c>.</summary>
        public string op;
        /// <summary>For mute and unmute: the rooms; null means every room, an empty list is refused by the API.</summary>
        public List<string> scopes;
        /// <summary>For kick: a reason, at most 200 characters.</summary>
        public string reason;
        /// <summary>For update: the new team.</summary>
        public string team;
        /// <summary>For update: true sends <c>"team": null</c>.</summary>
        [JsonIgnore] public bool clearTeam;
        /// <summary>For update: the new observer flag.</summary>
        public bool? observer;
        /// <summary>For update: the new room rights.</summary>
        public List<VoiceChannelRight> channels;
        /// <summary>For update: true sends <c>"channels": null</c>.</summary>
        [JsonIgnore] public bool clearChannels;
    }

    /// <summary>Why one op of a batch was refused.</summary>
    [Serializable]
    public class VoiceBatchError
    {
        /// <summary>The stable code, such as participant_not_found.</summary>
        public string code;
        /// <summary>A sentence.</summary>
        public string message;
    }

    /// <summary>The outcome of one op of a batch.</summary>
    [Serializable]
    public class VoiceBatchResult
    {
        /// <summary>The player of the op.</summary>
        public string participantId;
        /// <summary>False when this op was refused (<see cref="error"/>); the others still ran.</summary>
        public bool ok;
        /// <summary>The op's answer (the same shape as the single call's), when ok.</summary>
        public JObject result;
        /// <summary>The refusal, when not ok.</summary>
        public VoiceBatchError error;
    }

    /// <summary>The answer of a batch: one result per op, in order.</summary>
    [Serializable]
    public class VoiceBatchAnswer
    {
        /// <summary>One entry per op, in order.</summary>
        public List<VoiceBatchResult> results;
    }
}
