// SERVER / TOOLS CODE ONLY.
// This sample starts and stops servers with your SplatterVault API key, so it is compiled only into the
// Unity Editor and Unity server builds (UNITY_SERVER). Where the key belongs: an always-on server, your own
// backend, or editor/build tools. Never put it on a match room (game variables that hold secrets can be read
// there) or in a game client build: anyone who pulls it out can start and stop your servers and spend your
// (or your organization's) credits. Use one least-privilege key per purpose. Game clients sign players in with SvPlayers.
#if UNITY_SERVER || UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEngine;
using SplatterVault;

/// <summary>
/// Simple example of managing game sessions with the SplatterVault SDK.
/// Attach this to a GameObject in a scene that runs in the Editor or on your own always-on server or backend.
/// The API key is read from the SPLATTERVAULT_API_KEY environment variable of the machine running
/// the Editor, your backend or your always-on server (never a match room); it is never stored in a serialized field, scene or prefab.
/// </summary>
public class SimpleSessionManager : MonoBehaviour
{
    private const string ApiKeyEnvVar = "SPLATTERVAULT_API_KEY";

    [Header("Configuration")]
    [SerializeField] private Region region = Region.NYC3;

    [Tooltip("Optional area id, such as \"us-east\" or \"europe\" (see RegionArea): start in the best available region of that area instead of Region. Leave empty to use Region.")]
    [SerializeField] private string regionArea = "";

    [Tooltip("Game config key from your SplatterVault dashboard")]
    [SerializeField] private string gameKey = "your_game_key_here";


    [Header("Session Info")]
    [SerializeField] private string currentSessionCode;
    [SerializeField] private int currentSessionId;
    [SerializeField] private string sessionStatus;

    private SplatterVaultClient client;
    private GameSession activeSession;

    async void Start()
    {
        string apiKey = Environment.GetEnvironmentVariable(ApiKeyEnvVar);
        if (string.IsNullOrEmpty(apiKey))
        {
            Debug.LogError($"Set the {ApiKeyEnvVar} environment variable (sv_... or sv_org_...) before starting the Editor or the server.");
            return;
        }

        try
        {
            // CreateAsync auto-resolves org ID for org API keys
            client = await SplatterVaultClient.CreateAsync(apiKey);
            Debug.Log($"SplatterVault client initialized (org key: {client.IsOrganizationKey})");

            if (client.AuthContext?.organizationId != null)
                Debug.Log($"  Organization: {client.AuthContext.organizationName} (ID: {client.AuthContext.organizationId})");
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to initialize client: {ex.Message}");
        }
    }

    /// <summary>
    /// Create a new game session
    /// Call this from a button or other UI element
    /// </summary>
    public async void CreateSession()
    {
        if (client == null)
        {
            Debug.LogError("Client not initialized!");
            return;
        }

        try
        {
            Debug.Log("Creating new session...");

            var request = new CreateSessionRequest
            {
                gameKey = this.gameKey,
                friendlyName = $"Unity Game - {DateTime.Now:HH:mm}"
            };
            // If your game declares a launchArgument with semantic: "public",
            // toggle it via customVariables, e.g.:
            // request.AddCustomVariable("--public", "true");
            ApplyRegion(request);

            activeSession = await client.CreateCreditSessionAsync(request);

            currentSessionCode = activeSession.code;
            currentSessionId = activeSession.id;
            sessionStatus = activeSession.status;

            Debug.Log($"✓ Session created! Code: {activeSession.code}");
            Debug.Log($"  Session ID: {activeSession.id}");
            Debug.Log($"  Status: {activeSession.status}");
            // region is where the server runs; requestedArea is the area asked for (null for a region code)
            Debug.Log($"  Region: {activeSession.region}" +
                      (string.IsNullOrEmpty(activeSession.requestedArea) ? "" : $" (best available in {activeSession.requestedArea})"));

            // Hand the server to your players or matchmaker
            PublishServer(activeSession);
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to create session: {ex.Message}");
        }
    }

    /// <summary>
    /// Create a session with auto-stop (automatic cleanup after 2 hours)
    /// </summary>
    public async void CreateSessionWithAutoStop()
    {
        if (client == null)
        {
            Debug.LogError("Client not initialized!");
            return;
        }

        try
        {
            Debug.Log("Creating session with auto-stop...");

            var request = new CreateSessionRequest
            {
                gameKey = this.gameKey,
                friendlyName = "Practice Match"
            };
            ApplyRegion(request);

            // Set auto-stop time to 2 hours from now
            request.SetScheduledEndTime(DateTime.UtcNow.AddHours(2));

            activeSession = await client.CreateCreditSessionAsync(request);

            currentSessionCode = activeSession.code;
            currentSessionId = activeSession.id;
            sessionStatus = activeSession.status;

            Debug.Log($"✓ Session created with auto-stop! Code: {activeSession.code}");
            Debug.Log($"  Will auto-stop at: {activeSession.GetScheduledEndTime()}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to create session: {ex.Message}");
        }
    }

    /// <summary>
    /// List all your active sessions
    /// </summary>
    public async void ListMySessions()
    {
        if (client == null)
        {
            Debug.LogError("Client not initialized!");
            return;
        }

        try
        {
            Debug.Log("Fetching your sessions...");

            List<GameSession> sessions = await client.GetMySessionsAsync();

            Debug.Log($"Found {sessions.Count} session(s):");
            foreach (var session in sessions)
            {
                string name = session.friendlyName ?? session.code;
                Debug.Log($"  - {name} (ID: {session.id}, Status: {session.status})");
            }
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to list sessions: {ex.Message}");
        }
    }

    /// <summary>
    /// Check your credit balance
    /// </summary>
    public async void CheckCredits()
    {
        if (client == null)
        {
            Debug.LogError("Client not initialized!");
            return;
        }

        try
        {
            Debug.Log("Checking credit balance...");

            CreditBalance balance = await client.GetCreditBalanceAsync();

            // 0.25 credits/min is a typical small server rate — adjust based on your server size
            float hours = balance.GetBalanceInHours(0.25f);
            Debug.Log($"✓ Credit Balance: {balance.balance} credits (~{hours:F1} hours at 0.25/min)");
            Debug.Log($"  Total Purchased: {balance.totalPurchased}");
            Debug.Log($"  Total Used: {balance.totalUsed}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to get credits: {ex.Message}");
        }
    }

    /// <summary>
    /// Check organization credit balance (only works with org API keys)
    /// </summary>
    public async void CheckOrgCredits()
    {
        if (client == null)
        {
            Debug.LogError("Client not initialized!");
            return;
        }

        if (!client.IsOrganizationKey)
        {
            Debug.LogWarning("CheckOrgCredits requires an organization API key (sv_org_...)");
            return;
        }

        try
        {
            Debug.Log("Checking organization credit balance...");

            OrgCreditStats stats = await client.GetOrgCreditBalanceAsync();

            Debug.Log($"Org Credit Balance: {stats.balance}");
            Debug.Log($"  Subscription Credits: {stats.subscriptionBalance}");
            Debug.Log($"  Ad-hoc Credits: {stats.adHocBalance}");
            Debug.Log($"  Total Purchased: {stats.totalPurchased}");
            Debug.Log($"  Total Used: {stats.totalUsed}");
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to get org credits: {ex.Message}");
        }
    }

    /// <summary>
    /// Stop the currently active session
    /// </summary>
    public async void StopCurrentSession()
    {
        if (client == null || activeSession == null)
        {
            Debug.LogError("No active session to stop!");
            return;
        }

        try
        {
            Debug.Log($"Stopping session {activeSession.code}...");

            await client.StopSessionAsync(activeSession);

            Debug.Log("✓ Session stopped successfully");

            currentSessionCode = null;
            currentSessionId = 0;
            sessionStatus = "Stopped";
            activeSession = null;
        }
        catch (Exception ex)
        {
            Debug.LogError($"Failed to stop session: {ex.Message}");
        }
    }

    /// <summary>
    /// Region or area: with regionArea set (e.g. "us-east"), the server starts in the best available region of that
    /// area and never outside it; otherwise in Region. GetRegionAreasAsync lists the areas with their regions.
    /// For an area (or "AUTO"), request.SetPlayerIps(...) with your players' addresses picks the region nearest them.
    /// </summary>
    private void ApplyRegion(CreateSessionRequest request)
    {
        if (string.IsNullOrWhiteSpace(regionArea))
            request.SetRegion(region);
        else
            request.SetRegionArea(regionArea);
    }

    /// <summary>
    /// Your server-side logic to tell players or your matchmaker about the new server.
    /// Players connect to session.GetJoinHost():session.GetJoinPort() (or with session.code); they never
    /// need the API key. Both are null until the server is up and the port is known: read the session again
    /// later (GetSessionAsync), or wait for it with WaitForServerReady (using SplatterVault.MST).
    /// </summary>
    private void PublishServer(GameSession session)
    {
        Debug.Log($"Server code: {session.code}");
        // Implement your logic here, for example:
        // matchmaker.AddServer(session.id, session.code);
    }

    void OnApplicationQuit()
    {
        // Optional: Stop the session when quitting
        if (activeSession != null && activeSession.IsActive())
        {
            StopCurrentSession();
        }
    }
}
#endif
