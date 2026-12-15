// SERVER-SIDE ONLY: for your Master Server Toolkit (MST) master server.
// This sample starts and stops servers with your SplatterVault API key, so it is compiled only into the
// Unity Editor and Unity server builds (UNITY_SERVER). Where the key belongs: an always-on server, your own
// backend, or editor/build tools. Never put it on a match room (game variables that hold secrets can be read
// there) or in a game client build: anyone who pulls it out can start and stop your servers and spend your
// (or your organization's) credits. Use one least-privilege key per purpose. Game clients sign players in with SvPlayers.
#if UNITY_SERVER || UNITY_EDITOR
using System;
using System.Threading.Tasks;
using UnityEngine;
using SplatterVault;
using SplatterVault.Core; // SvApiException
using SplatterVault.MST;

/// <summary>
/// Minimal MST spawner backed by SplatterVault. Put it on a GameObject in your MST master server.
///
/// How it fits MST: the game server that SplatterVault starts registers its own room with your master,
/// exactly as it would on any other machine. This component only replaces "start a server process":
/// call <see cref="SpawnAsync"/> from your master's spawn handler. It hands the master's public address to
/// the game server as launch arguments. It uses no MST types, so it compiles with or without MST installed.
///
/// The launch-argument flags must be flags your game declares in its SplatterVault game config (flags it
/// does not declare are ignored). The defaults are MST's standard command-line names.
///
/// The API key is read from the SPLATTERVAULT_API_KEY environment variable of the machine running the
/// master server (or the Editor); it is never stored in a serialized field, scene or prefab.
/// </summary>
public class SplatterVaultMSTSpawner : MonoBehaviour
{
    private const string ApiKeyEnvVar = "SPLATTERVAULT_API_KEY";

    [Header("SplatterVault")]
    [Tooltip("Game config key from your SplatterVault dashboard")]
    [SerializeField] private string gameKey = "your_game_key_here";
    [SerializeField] private Region region = Region.NYC3;

    [Tooltip("Optional area id, such as \"us-east\" or \"europe\" (see RegionArea): start new servers in the best available region of that area instead of Region, never outside it. Leave empty to use Region.")]
    [SerializeField] private string regionArea = "";

    [Tooltip("Optional: claim a warm server from this server pool first (0 = always start a new server)")]
    [SerializeField] private int poolId = 0;

    [Header("MST master address handed to the game server")]
    [SerializeField] private string masterIpFlag = "-mstMasterIp";
    [SerializeField] private string masterPortFlag = "-mstMasterPort";
    [Tooltip("Public IP or host name of this master server, reachable from the internet")]
    [SerializeField] private string masterPublicAddress = "";
    [SerializeField] private int masterPort = 5000;

    private SplatterVaultClient client;

    /// <summary>
    /// Start a game server for one room. Returns its session once the session is Active: the server is
    /// up, but the game may still be loading (it registers its room with the master itself when it is
    /// ready). Keep the session to stop the server later. Throws if the session stops before it is
    /// Active, or is not Active within 5 minutes.
    /// </summary>
    public async Task<GameSession> SpawnAsync(string roomName)
    {
        SplatterVaultClient sv = await GetClientAsync();
        int sessionId = 0;

        if (poolId > 0)
        {
            var claim = new ClaimPoolServerRequest { friendlyName = roomName };
            AddMasterAddress(claim.AddCustomVariable);
            try
            {
                PoolClaimResponse claimed = await sv.ClaimPoolServerAsync(poolId, claim);
                sessionId = claimed.sessionId;
            }
            catch (SvApiException ex) when (ex.Status == 409 || !ex.IsOutcomeUnknown)
            {
                // The API refused the claim (usually 409: no warm server is free right now), so nothing was claimed: start a
                // new server instead. A claim whose outcome is unknown (a timeout, no answer, 500/502/504) may have claimed a
                // server after all, so it is not caught here: starting another one could leave two servers for one room.
                Debug.LogWarning($"[SplatterVault] Pool {poolId} claim failed ({ex.Message}); starting a new server");
            }
        }

        if (sessionId == 0)
        {
            var request = new CreateSessionRequest { gameKey = gameKey, friendlyName = roomName };
            if (string.IsNullOrWhiteSpace(regionArea))
                request.SetRegion(region);
            else
                request.SetRegionArea(regionArea); // the session's region says where it landed
            AddMasterAddress(request.AddCustomVariable);
            GameSession created = await sv.CreateCreditSessionAsync(request);
            sessionId = created.id;
        }

        // Throws when the session stops before it is Active, or is not Active within 5 minutes.
        return await sv.WaitForServerReady(sessionId, onStatusUpdate: status => Debug.Log($"[SplatterVault] {status}"));
    }

    /// <summary>
    /// Stop a server started by <see cref="SpawnAsync"/>. A pool server goes back to its pool.
    /// </summary>
    public async Task StopAsync(GameSession session)
    {
        SplatterVaultClient sv = await GetClientAsync();
        await sv.StopSessionAsync(session);
    }

    private async Task<SplatterVaultClient> GetClientAsync()
    {
        if (client != null)
            return client;

        string apiKey = Environment.GetEnvironmentVariable(ApiKeyEnvVar);
        if (string.IsNullOrEmpty(apiKey))
            throw new InvalidOperationException($"Set the {ApiKeyEnvVar} environment variable (sv_... or sv_org_...) on the master server.");

        client = await SplatterVaultClient.CreateAsync(apiKey);
        return client;
    }

    private void AddMasterAddress(Action<string, object> addLaunchArg)
    {
        if (string.IsNullOrEmpty(masterPublicAddress))
            throw new InvalidOperationException("Set masterPublicAddress to the public address of this master server.");

        addLaunchArg(masterIpFlag, masterPublicAddress);
        addLaunchArg(masterPortFlag, masterPort.ToString());
    }
}
#endif
