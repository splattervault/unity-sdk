// Today players can join voice only from Unity games on Meta Quest (the voice package com.splattervault.sdk.voice is a pilot); there is no PC, phone, browser or Unreal player client yet. The server calls work for every game.
// SERVER / TOOLS CODE ONLY.
// This sample grants and controls voice chat with your SplatterVault organization API key, so it is compiled only into
// the Unity Editor and Unity server builds (UNITY_SERVER). Where the key belongs: an always-on server, your own
// backend, or editor/build tools. Never put it on a match room (game variables that hold secrets can be read there) or
// in a game client build: anyone who pulls it out can act as your organization. Use one least-privilege key per purpose.
// A player's game client or browser gets only its own grant (grant.ToString(Formatting.None)), never the key.
#if UNITY_SERVER || UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Newtonsoft.Json;
using UnityEngine;
using SplatterVault;

/// <summary>
/// Voice for a live session of a game your organization owns: grant keys to the players, then mute, move or remove them.
/// The API key is read from the SPLATTERVAULT_API_KEY environment variable of the machine running the Editor, your
/// backend or your always-on server (never a match room); it is never stored in a serialized field, scene or prefab.
/// </summary>
public class VoiceMatchServer : MonoBehaviour
{
    private const string ApiKeyEnvVar = "SPLATTERVAULT_API_KEY";

    [Tooltip("The live session whose voice you control")]
    [SerializeField] private int sessionId;

    private SplatterVaultClient client;

    /// <summary>The voice calls, once Start has made the client (it reads the organization first). Calls made sooner throw.</summary>
    private StudioVoiceClient Voice
    {
        get
        {
            if (client == null) throw new InvalidOperationException("The voice client is not ready: Start has not finished, or " + ApiKeyEnvVar + " is not set.");
            return client.StudioVoice;
        }
    }

    private async void Start()
    {
        var apiKey = Environment.GetEnvironmentVariable(ApiKeyEnvVar);
        if (string.IsNullOrEmpty(apiKey))
        {
            Debug.LogError("Set the " + ApiKeyEnvVar + " environment variable on the machine running this server.");
            return;
        }
        // CreateAsync auto-resolves the organization id for an organization key.
        client = await SplatterVaultClient.CreateAsync(apiKey);
    }

    /// <summary>
    /// Grants voice to one player; returns what to send to THAT player's client only (it holds their voice key), or null.
    /// <paramref name="deviceKey"/> is the player's device public key: their own client makes it with
    /// <c>SvVoice.NewDeviceKey()</c> (voice package <c>com.splattervault.sdk.voice</c>, github.com/splattervault/unity-sdk-voice) and
    /// sends it to your backend with the match request: a new key for every new grant (in a browser, the voice client for the
    /// web, not published yet, returns the same stored key each time). After an unknown outcome, grant again with the SAME key.
    /// With default voice settings a player without one comes back refused with <c>device_key_required</c>.
    /// </summary>
    public async Task<string> GrantPlayerAsync(string externalId, string displayName, string team, string deviceKey)
    {
        var answer = await Voice.GrantAsync(sessionId, new VoiceGrantRequest
        {
            players = new List<VoiceGrantPlayer>
            {
                new VoiceGrantPlayer { externalId = externalId, displayName = displayName, gameRef = externalId, team = team, devicePublicKey = deviceKey }
            }
        });
        var result = answer.grants[0];
        if (!result.ok)
        {
            // A refused player (device_key_required, invalid_device_key, spectators_full ...) does not throw: the others of the same grant still got theirs.
            Debug.LogWarning("Voice refused " + externalId + ": " + result.error);
            return null;
        }
        Debug.Log("Voice granted to " + externalId + " as participant " + result.participantId);
        // Keep result.participantId (16 lowercase hex characters): mute, kick, revoke and update use it.
        return result.grant.ToString(Formatting.None);
    }

    public Task MuteAsync(string participantId)
    {
        return Voice.MuteAsync(sessionId, participantId); // every room; pass scopes to limit it
    }

    public Task UnmuteAsync(string participantId)
    {
        return Voice.UnmuteAsync(sessionId, participantId);
    }

    /// <summary>Moves a player to another team room in place, with no new key.</summary>
    public Task MoveToTeamAsync(string participantId, string team)
    {
        return Voice.UpdateAsync(sessionId, participantId, new VoiceParticipantUpdate { team = team });
    }

    public Task KickAsync(string participantId)
    {
        return Voice.KickAsync(sessionId, participantId, "removed by the host");
    }

    /// <summary>Server-mutes several players at once (64 ops a call at most); a refused op is an entry with ok false, not an exception.</summary>
    public async Task MuteManyAsync(IList<string> participantIds)
    {
        for (var start = 0; start < participantIds.Count; start += 64)
        {
            var ops = new List<VoiceBatchOp>();
            for (var i = start; i < participantIds.Count && i < start + 64; i++) ops.Add(new VoiceBatchOp { participantId = participantIds[i], op = "mute" });
            var answer = await Voice.BatchAsync(sessionId, ops);
            foreach (var r in answer.results)
                if (!r.ok) Debug.LogWarning("Mute of " + r.participantId + " refused: " + (r.error != null ? r.error.code : "unknown"));
        }
    }
}
#endif
