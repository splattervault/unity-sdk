using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;

namespace SplatterVault
{
    /// <summary>
    /// Available server regions.
    /// Unity saves enum fields (e.g. <c>[SerializeField] Region region</c>) by their integer
    /// value, so new regions are only ever appended at the end. Never insert, reorder or
    /// remove members: that silently changes the region saved in existing scenes and prefabs.
    /// The Vultr regions (VDFW, VORD, VMIA, VLAX, VSAO, VMEX, VSCL) only work where the platform has switched that
    /// Vultr city on for your game; otherwise the API normally refuses the create (HTTP 400).
    /// A DigitalOcean region never falls back to Vultr.
    /// </summary>
    public enum Region
    {
        // US East
        NYC1,   // New York 1
        NYC3,   // New York 3
        ATL1,   // Atlanta
        RIC1,   // Richmond
        TOR1,   // Toronto

        // US West
        SFO2,   // San Francisco 2
        SFO3,   // San Francisco 3

        // Europe
        LON1,   // London
        AMS3,   // Amsterdam
        FRA1,   // Frankfurt

        // Asia-Pacific
        SGP1,   // Singapore
        BLR1,   // Bangalore
        SYD1,   // Sydney

        // Added in 3.6.0 (appended to keep the saved integer values above unchanged)
        MKC1,   // Kansas City
        VDFW,   // Dallas (Vultr)
        VORD,   // Chicago (Vultr)
        VMIA,   // Miami (Vultr)
        VLAX,   // Los Angeles (Vultr)

        // Added in 4.0.0 (appended again, saved integer values above unchanged)
        VSAO,   // Sao Paulo (Vultr)
        VMEX,   // Mexico City (Vultr)
        VSCL    // Santiago (Vultr)
    }

    /// <summary>
    /// Extension methods for enum to string conversion
    /// </summary>
    public static class EnumExtensions
    {
        public static string ToApiString(this Region region)
        {
            return region.ToString();
        }
    }

    /// <summary>
    /// Region areas: groups of regions, such as <see cref="UsEast"/> ("us-east"). Send an area id as a session's
    /// region (<see cref="CreateSessionRequest.SetRegionArea"/>) to start in the best available region of that area
    /// (a warm server from an auto-claim pool there first); the session never leaves the area. A server pool's region
    /// can also be an area id: its warm servers then run in that area's regions.
    /// <see cref="SplatterVaultClient.GetRegionAreasAsync"/> lists the areas with their regions (a game's own list
    /// can differ, for example with the Vultr cities switched on for it).
    /// These are plain strings, not a <see cref="Region"/> member (Unity saves enum fields as numbers, and new areas
    /// may be added): treat an area id from the API as any string.
    /// </summary>
    public static class RegionArea
    {
        /// <summary>US East (New York, Toronto, Atlanta, ...).</summary>
        public const string UsEast = "us-east";
        /// <summary>US Central (Kansas City, ...).</summary>
        public const string UsCentral = "us-central";
        /// <summary>US West (San Francisco, ...).</summary>
        public const string UsWest = "us-west";
        /// <summary>Europe (Frankfurt, Amsterdam, London).</summary>
        public const string Europe = "europe";
        /// <summary>Southeast Asia (Singapore).</summary>
        public const string SoutheastAsia = "southeast-asia";
        /// <summary>South Asia (Bangalore).</summary>
        public const string SouthAsia = "south-asia";
        /// <summary>Oceania (Sydney).</summary>
        public const string Oceania = "oceania";
        /// <summary>Latin America (Sao Paulo, Mexico City, Santiago; Vultr cities only, for sessions, never pools).</summary>
        public const string Latam = "latam";

        /// <summary>
        /// The areas the API serves today, in its display order. The API can add areas: use
        /// <see cref="SplatterVaultClient.GetRegionAreasAsync"/> for the current list and each area's regions.
        /// </summary>
        public static readonly IReadOnlyList<string> All = Array.AsReadOnly(new[]
        {
            UsEast, UsCentral, UsWest, Europe, SoutheastAsia, SouthAsia, Oceania, Latam
        });
    }

    /// <summary>
    /// How <see cref="SplatterVaultClient.GetRegionAreasAsync"/> builds GET /regions/areas (kept free of UnityEngine
    /// so the unit tests check it). The route is public: the API key goes only with a <c>gameKey</c> for sessions,
    /// the one case where it changes the answer (a private game's own regions).
    /// </summary>
    internal static class RegionAreasRequest
    {
        /// <summary>The path and query, relative to the base URL.</summary>
        internal static string Path(string gameKey, bool forPools)
        {
            if (gameKey != null && gameKey.Trim().Length == 0)
                throw new ArgumentException("gameKey must be your game's key (or leave it null)", nameof(gameKey));

            var path = new StringBuilder("/regions/areas");
            char separator = '?';
            if (gameKey != null)
            {
                path.Append(separator).Append("gameKey=").Append(Uri.EscapeDataString(gameKey));
                separator = '&';
            }
            if (forPools)
                path.Append(separator).Append("for=pools");
            return path.ToString();
        }

        /// <summary>Whether the call carries the X-API-Key header: only with a gameKey, and never for pools.</summary>
        internal static bool SendsApiKey(string gameKey, bool forPools)
        {
            return gameKey != null && !forPools;
        }
    }

    /// <summary>
    /// What <see cref="SplatterVaultClient.GetPlayerAreasAsync"/> checks and sends for POST /regions/player-areas
    /// (kept free of UnityEngine so the unit tests check it). Server or matchmaker code with an org key only.
    /// </summary>
    internal static class PlayerAreasRequest
    {
        /// <summary>The most addresses one call may carry.</summary>
        internal const int MaxIps = 100;

        /// <summary>The most areas one call may list: every area the SDK knows (<see cref="RegionArea.All"/>).</summary>
        internal static int MaxAreas => RegionArea.All.Count;

        /// <summary>Throws ArgumentException unless the input is one the API accepts (checked before anything is sent).</summary>
        internal static void Validate(IList<string> playerIps, IList<string> areas)
        {
            if (playerIps == null || playerIps.Count == 0)
                throw new ArgumentException("playerIps must hold at least one address", nameof(playerIps));
            if (playerIps.Count > MaxIps)
                throw new ArgumentException("playerIps holds at most " + MaxIps + " addresses", nameof(playerIps));
            foreach (string ip in playerIps)
            {
                if (string.IsNullOrWhiteSpace(ip))
                    throw new ArgumentException("playerIps must not hold a null or blank address", nameof(playerIps));
            }

            if (areas == null)
                return;
            if (areas.Count == 0 || areas.Count > MaxAreas)
                throw new ArgumentException("areas must hold 1 to " + MaxAreas + " area ids (or be null)", nameof(areas));
            foreach (string area in areas)
            {
                if (string.IsNullOrWhiteSpace(area))
                    throw new ArgumentException("areas must not hold a null or blank area id", nameof(areas));
            }
        }

        /// <summary>The request body; <c>areas</c> is left out when null.</summary>
        internal static string ToJson(IList<string> playerIps, IList<string> areas)
        {
            var body = new JObject { ["playerIps"] = new JArray(playerIps) };
            if (areas != null)
                body["areas"] = new JArray(areas);
            return body.ToString(Formatting.None);
        }
    }

    /// <summary>
    /// Request model for creating a new game session
    /// </summary>
    [Serializable]
    public class CreateSessionRequest
    {
        /// <summary>
        /// Where to start the server: a region code such as "NYC3" (<see cref="SetRegion"/>), "AUTO" (the region
        /// nearest <see cref="playerIps"/>), or an area id such as "us-east" (<see cref="SetRegionArea"/>): the best
        /// available region in that area, and never outside it. Anything else is refused with 400. The session's
        /// <see cref="GameSession.region"/> says where it runs, and <see cref="GameSession.requestedArea"/> the area
        /// asked for.
        /// </summary>
        public string region = Region.NYC3.ToApiString();

        /// <summary>
        /// Region "AUTO" or an area only: the players' IP addresses as your server sees them (at most 32; never
        /// stored). The region nearest them is picked; without them the API uses the address of the machine that
        /// calls it (your server). Left out of the request when null or empty. Use <see cref="SetPlayerIps"/>.
        /// </summary>
        public List<string> playerIps;

        /// <summary>
        /// Used by Json.NET: sends <see cref="playerIps"/> only when it holds an address, so a request without them
        /// is the same as before (Unity's serializer turns a null list into an empty one).
        /// </summary>
        public bool ShouldSerializeplayerIps()
        {
            return playerIps != null && playerIps.Count > 0;
        }

        /// <summary>
        /// Game configuration key (e.g., "sys_1774636058786_30e0fc4d").
        /// Get this from your SplatterVault dashboard.
        /// Serializes as "gameTypeConfigKey" for the API.
        /// </summary>
        [JsonProperty("gameTypeConfigKey")]
        public string gameKey;

        public string friendlyName;
        public string scheduledStartTime; // ISO 8601 format
        public string scheduledEndTime;   // ISO 8601 format
        public int? serverSizeId;         // Optional: server size ID (defaults per game type)
        public int? organizationId;       // Optional: bill to organization credits instead of personal
        public int? buildId;              // Optional: use a specific build
        public string channel;            // Optional: use the build deployed to this channel (e.g., "stable", "beta")

        /// <summary>
        /// Launch argument overrides. Keys are the arg flag (e.g., "-mstRoomMode"),
        /// values are the override value. Use GetConfigurableArgsAsync() to discover
        /// available arguments for a game.
        /// Transmitted to the API as "environmentVariables".
        /// </summary>
        [JsonProperty("environmentVariables")]
        public Dictionary<string, object> customVariables;

        /// <summary>
        /// When true, the session is automatically stopped if the game server process exits
        /// (either cleanly with code 0 or via crash). When omitted, the platform falls back to
        /// the game-type default configured by the game owner. Explicit false overrides a true
        /// game-type default — set this if you want the session to keep running across game
        /// process restarts.
        /// Serializes as "autoDestroyOnProcessExit".
        /// </summary>
        [JsonProperty("autoDestroyOnProcessExit", NullValueHandling = NullValueHandling.Ignore)]
        public bool? autoDestroyOnProcessExit;

        /// <summary>
        /// Stop the session automatically after this many minutes with no network connections
        /// (5–1440). Omit (null) to keep today's behaviour: the session is never idle-stopped.
        /// The clock starts when the server is ready, so a server nobody joins is stopped after
        /// this long. Pool-served sessions are returned to their pool. The stopped session reports
        /// stopReason "IDLE_TIMEOUT" (see <see cref="GameSession.IsIdleTimedOut"/>).
        /// The range is checked by the server: any other value makes the create call fail with 400.
        /// Serializes as "idleTimeoutMinutes".
        /// </summary>
        [JsonProperty("idleTimeoutMinutes", NullValueHandling = NullValueHandling.Ignore)]
        public int? idleTimeoutMinutes;

        /// <summary>The server's name (POST /credits/sessions "serverName"). Null: left out.</summary>
        public string serverName;

        /// <summary>The game mode the room is launched with (the game's launch arguments read it). Null: left out.</summary>
        public string mode;

        /// <summary>A volume to attach (never together with a region fallback). Null: left out.</summary>
        public int? volumeId;

        /// <summary>
        /// Config file values, <c>{ templateId: { fieldKey: value } }</c>, checked against the game's config file templates
        /// (each value one line). Null: left out.
        /// </summary>
        public Dictionary<string, Dictionary<string, string>> configFileOverrides;

        /// <summary>A launch preset of the game to start from. Null: left out.</summary>
        public int? presetId;

        /// <summary>A reserved IP to give the server. Null: left out.</summary>
        public int? reservedIpId;

        /// <summary>List the session as live (spectators can find it). Null: left out.</summary>
        public bool? isLive;

        /// <summary>Show how to join to anyone who can see the session while it is live. Null: left out.</summary>
        public bool? shareConnectionInfo;

        /// <summary>The server size for this game's matches, such as "medium", when the game offers sizes. Null: left out.</summary>
        public string matchSize;

        /// <summary>Used by Json.NET: an empty string (Unity's serializer turns null into "") is not sent.</summary>
        public bool ShouldSerializeserverName() { return !string.IsNullOrEmpty(serverName); }

        /// <summary>Used by Json.NET: an empty string (Unity's serializer turns null into "") is not sent.</summary>
        public bool ShouldSerializemode() { return !string.IsNullOrEmpty(mode); }

        /// <summary>Used by Json.NET: an empty string (Unity's serializer turns null into "") is not sent.</summary>
        public bool ShouldSerializematchSize() { return !string.IsNullOrEmpty(matchSize); }

        /// <summary>
        /// A copy of this request (the lists and dictionaries are copied one level deep; launch argument values are shared).
        /// The client sends a copy with the organization id added, so the caller's request is never changed.
        /// </summary>
        internal CreateSessionRequest Copy()
        {
            var copy = (CreateSessionRequest)MemberwiseClone();
            if (playerIps != null) copy.playerIps = new List<string>(playerIps);
            if (customVariables != null) copy.customVariables = new Dictionary<string, object>(customVariables);
            if (configFileOverrides != null)
            {
                copy.configFileOverrides = new Dictionary<string, Dictionary<string, string>>();
                foreach (var entry in configFileOverrides)
                    copy.configFileOverrides[entry.Key] = entry.Value == null ? null : new Dictionary<string, string>(entry.Value);
            }
            return copy;
        }

        /// <summary>
        /// Set the region using strongly-typed enum
        /// </summary>
        public void SetRegion(Region region)
        {
            this.region = region.ToApiString();
        }

        /// <summary>
        /// Start the session in the best available region of an area, such as <see cref="RegionArea.UsEast"/>
        /// ("us-east"): a warm server from one of your auto-claim pools in that area first, else a new server in the
        /// region nearest <see cref="playerIps"/> (else nearest your server). The session never leaves the area: when
        /// no region of it can take the session the create is refused with 400, and when every one of them fails while
        /// the server starts, the session fails. Read the region it got from <see cref="GameSession.region"/>;
        /// <see cref="GameSession.requestedArea"/> holds the area. Any area id from
        /// <see cref="SplatterVaultClient.GetRegionAreasAsync"/> works (the API accepts any letter case).
        /// </summary>
        /// <param name="areaId">An area id, such as "us-east" (see <see cref="RegionArea"/>).</param>
        public void SetRegionArea(string areaId)
        {
            if (string.IsNullOrWhiteSpace(areaId))
                throw new ArgumentException("areaId must be an area id such as \"us-east\" (see RegionArea)", nameof(areaId));
            region = areaId.Trim();
        }

        /// <summary>
        /// Set the players' IP addresses for region "AUTO" or an area (at most 32; see <see cref="playerIps"/>).
        /// Null or an empty list clears them.
        /// </summary>
        public void SetPlayerIps(IEnumerable<string> ips)
        {
            playerIps = ips == null ? null : new List<string>(ips);
        }

        /// <summary>
        /// Set the scheduled start time from a DateTime
        /// </summary>
        public void SetScheduledStartTime(DateTime dateTime)
        {
            scheduledStartTime = dateTime.ToUniversalTime().ToString("o");
        }

        /// <summary>
        /// Set the scheduled end time (auto-stop) from a DateTime
        /// </summary>
        public void SetScheduledEndTime(DateTime dateTime)
        {
            scheduledEndTime = dateTime.ToUniversalTime().ToString("o");
        }

        /// <summary>
        /// Set the organization ID to bill session to org credits
        /// </summary>
        public void SetOrganizationId(int orgId)
        {
            organizationId = orgId;
        }

        /// <summary>
        /// Set the build ID to use a specific game build
        /// </summary>
        public void SetBuildId(int id)
        {
            buildId = id;
        }

        /// <summary>
        /// Set the build channel name (e.g., "stable", "beta", "dev").
        /// The server will use the build currently deployed to this channel.
        /// If omitted, the game's default channel is used.
        /// </summary>
        public void SetChannel(string channelName)
        {
            channel = channelName;
        }

        /// <summary>
        /// Configure whether the session should auto-stop when the game process exits.
        /// Pass true to opt in, false to opt out of the game-type default, or leave unset
        /// to inherit the game-type default.
        /// </summary>
        public void SetAutoDestroyOnProcessExit(bool value)
        {
            autoDestroyOnProcessExit = value;
        }

        /// <summary>
        /// Stop the session automatically after this many minutes with no network connections.
        /// The server accepts 5 to 1440 and rejects anything else with 400. Set
        /// <see cref="idleTimeoutMinutes"/> back to null to turn the idle timeout off.
        /// </summary>
        public void SetIdleTimeoutMinutes(int minutes)
        {
            idleTimeoutMinutes = minutes;
        }

        /// <summary>
        /// Add a launch argument override. The flag must exactly match a `flag` value
        /// in the game's launchArguments schema (e.g. "-mstMasterIp"); flags not in the
        /// schema have no effect. Non-user-configurable (hidden/infra) flags CAN be
        /// overridden — use GetConfigurableArgsAsync() only to discover player-facing args.
        ///
        /// Values are validated server-side against the schema (number min/max, select
        /// options, text pattern, required) — except when the request is made with the
        /// owning game's API key, in which case the owner may pass any value for a
        /// declared arg (validation is bypassed).
        /// </summary>
        /// <param name="flag">Argument flag (e.g., "-mstRoomMode", "-maxPlayers")</param>
        /// <param name="value">Override value</param>
        public void AddCustomVariable(string flag, object value)
        {
            if (customVariables == null)
                customVariables = new Dictionary<string, object>();
            customVariables[flag] = value;
        }

        /// <summary>
        /// Set multiple launch argument overrides at once
        /// </summary>
        public void SetCustomVariables(Dictionary<string, object> variables)
        {
            customVariables = variables;
        }

        /// <summary>
        /// Clear all launch argument overrides
        /// </summary>
        public void ClearCustomVariables()
        {
            customVariables = null;
        }
    }

    /// <summary>
    /// Game session model (response from API)
    /// </summary>
    [Serializable]
    public class GameSession
    {
        public int id;
        public string code;
        public string serverName;
        public string hostname;
        public string friendlyName;
        public string status;
        public string gameType;  // Resolved game type name (read-only from API)

        /// <summary>
        /// Where the server runs: always a region code such as "NYC3", never an area. When the region asked for had
        /// no capacity, a nearby region (for an area, another region of that area). Read it once the session is Active.
        /// </summary>
        public string region;

        /// <summary>
        /// The area the session was created with, such as "us-east" (<see cref="CreateSessionRequest.SetRegionArea"/>),
        /// else null (a region code, "AUTO", a <c>ClaimPoolServerAsync</c> claim, or an API from before areas).
        /// <see cref="region"/> is the region the server got inside it.
        /// </summary>
        public string requestedArea;

        public string mode;      // Resolved mode (read-only from API)
        public string scheduledStartTime;
        public string scheduledEndTime;
        public string serverStart;
        public string serverStoppedAt;

        /// <summary>The server's IP address, once it is up. Use <see cref="GetJoinHost"/> for the address players join.</summary>
        public string slaveIp;

        /// <summary>
        /// The room port the server gave this session (8100 and up), once the server has registered the room.
        /// Players join on it only for games launched with <c>{{slavePort}}</c> or <c>{{port}}</c> in a launch
        /// argument; a game that listens on a fixed port (for example Minecraft Java on 25565) does not. Use
        /// <see cref="GetJoinPort"/> for the port players join on.
        /// </summary>
        public int? slavePort;

        /// <summary>
        /// How players join this session: <c>host</c>, <c>primaryPort</c> (the port players join on), every player
        /// port, the code, the connection mode and the game's instructions. Null until the server has an address.
        /// Use <see cref="GetJoinHost"/> and <see cref="GetJoinPort"/>, which fall back to <see cref="slaveIp"/> and
        /// <see cref="slavePort"/> when the API sends no connection details.
        /// </summary>
        public SessionConnectionInfo connection;

        public int createdById;
        public string serverType; // "Credit", "Subscription", etc.
        public int serverSizeId;
        public int? buildId;
        public int? volumeId;
        public bool creditsDeducted;
        public int? organizationId;
        public string stopReason;
        public object stopReasonDetails;

        /// <summary>
        /// Idle timeout set at creation, in minutes. Null = the session is never idle-stopped.
        /// </summary>
        public int? idleTimeoutMinutes;

        /// <summary>
        /// Start of the current no-connection period (ISO 8601, UTC), as last reported by the
        /// server. Null while players are connected, before monitoring starts, or when the
        /// session has no idle timeout. Use <see cref="GetIdleSince"/> for a DateTime.
        /// </summary>
        public string idleSince;

        /// <summary>
        /// When the server last reported connection activity for this session (ISO 8601, UTC).
        /// Stays null on a session with an idle timeout until monitoring starts; if it stays
        /// null long after the session is Active, the server is not monitoring it and it will
        /// not be idle-stopped.
        /// </summary>
        public string lastPeerSampleAt;

        /// <summary>
        /// Last idle-monitor state: "starting", "active", "empty" or "unknown". Null when the
        /// session is not monitored.
        /// </summary>
        public string idleMonitorState;

        /// <summary>
        /// True once the game server has said it is ready for players (the game's ready signal, or the
        /// start of a match). It stays true after the session stops. Null when the API does not report
        /// readiness (older servers). A game with no ready signal configured never turns ready, so do not
        /// wait on this alone; see <see cref="readyDeadlineAt"/>.
        /// </summary>
        public bool? ready;

        /// <summary>
        /// When the game server first said it was ready for players (ISO 8601, UTC). Null until then.
        /// Use <see cref="GetReadyAt"/> for a DateTime.
        /// </summary>
        public string readyAt;

        /// <summary>
        /// When the game server is expected to be ready by: the moment its server was up (registration, or
        /// the claim of a pool server) plus 5 minutes (ISO 8601, UTC). Null until the server is up. The
        /// platform only records it; nothing stops a session that misses it.
        /// </summary>
        public string readyDeadlineAt;

        /// <summary>
        /// Server size details (populated when API includes the relation)
        /// </summary>
        public ServerSizeInfo serverSize;

        public DateTime? GetScheduledStartTime()
        {
            if (string.IsNullOrEmpty(scheduledStartTime)) return null;
            return DateTime.Parse(scheduledStartTime);
        }

        public DateTime? GetScheduledEndTime()
        {
            if (string.IsNullOrEmpty(scheduledEndTime)) return null;
            return DateTime.Parse(scheduledEndTime);
        }

        public DateTime? GetServerStartTime()
        {
            if (string.IsNullOrEmpty(serverStart)) return null;
            return DateTime.Parse(serverStart);
        }

        /// <summary>
        /// Start of the current no-connection period as a UTC DateTime, or null.
        /// </summary>
        public DateTime? GetIdleSince() => ParseUtcTimestamp(idleSince);

        /// <summary>
        /// When the server last reported connection activity, as a UTC DateTime, or null.
        /// </summary>
        public DateTime? GetLastPeerSampleAt() => ParseUtcTimestamp(lastPeerSampleAt);

        /// <summary>
        /// When the game server first said it was ready, as a UTC DateTime, or null.
        /// </summary>
        public DateTime? GetReadyAt() => ParseUtcTimestamp(readyAt);

        /// <summary>
        /// When the game server is expected to be ready by, as a UTC DateTime, or null.
        /// </summary>
        public DateTime? GetReadyDeadlineAt() => ParseUtcTimestamp(readyDeadlineAt);

        /// <summary>
        /// True when the API reports that the game server has said it is ready for players.
        /// False while it has not, and when the API does not report readiness (<see cref="ready"/> is null).
        /// </summary>
        public bool IsReady() => ready == true;

        public bool IsActive() => status == "Active";
        public bool IsPending() => status == "Pending";
        public bool IsScheduled() => status == "Scheduled";
        public bool IsStopped() => status == "Not Active";

        /// <summary>
        /// True when the session was stopped by its idle timeout (stopReason "IDLE_TIMEOUT").
        /// </summary>
        public bool IsIdleTimedOut() => stopReason == "IDLE_TIMEOUT";

        /// <summary>
        /// The address players join: <c>connection.host</c> (a host name or IP), else <see cref="slaveIp"/>.
        /// Null while the server has no address.
        /// </summary>
        public string GetJoinHost()
        {
            if (connection != null && !string.IsNullOrEmpty(connection.host))
                return connection.host;
            return slaveIp;
        }

        /// <summary>
        /// The port players join on. With connection details (<see cref="connection"/>) it is
        /// <c>connection.primaryPort</c>: the session's room port for games launched with <c>{{slavePort}}</c> or
        /// <c>{{port}}</c>, otherwise the game's configured port (for example 25565 for Minecraft Java). Without them
        /// (an API that does not send them) it is <see cref="slavePort"/>.
        /// Null while the port is not known yet: a game that joins on the room port has none until the server has
        /// registered the room (a server still booting, or a pool server just claimed), so read the session again a
        /// little later. Also null when the game declares no port.
        /// </summary>
        public int? GetJoinPort()
        {
            if (connection != null)
                return connection.primaryPort;
            return slavePort;
        }

        /// <summary>
        /// Browser games: the secure WebSocket address players connect to (<c>connection.url</c>, for example
        /// <c>wss://203.0.113.10:8100</c>), or null. Present only when the game has Browser players (secure
        /// WebSockets) on and the server holds a valid certificate; null on an older API, while the server is still
        /// getting its certificate, and for every other game. A Unity WebGL client can only open <c>wss://</c>
        /// connections from an https page: hand it this address from your backend (never the API key). The same as
        /// <see cref="SessionConnectionInfo.GetBrowserUrl"/> on <see cref="connection"/>.
        /// </summary>
        public string GetBrowserUrl() => connection != null ? connection.GetBrowserUrl() : null;

        /// <summary>
        /// The port players join on (<see cref="GetJoinPort"/>), or 8100 while it is not known. Kept so existing code
        /// compiles; the 8100 is only a guess and can be wrong.
        /// </summary>
        [Obsolete("Use GetJoinPort(): it gives the port players join on (connection.primaryPort), and null instead of a guessed 8100 while that port is not known yet.")]
        public int GetServerPort() => GetJoinPort() ?? 8100;

        internal static DateTime? ParseUtcTimestamp(string value)
        {
            if (string.IsNullOrEmpty(value)) return null;
            DateTime parsed;
            if (DateTime.TryParse(value, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out parsed))
                return parsed;
            return null;
        }

        /// <summary>
        /// The API's message from a schedule cancel (such as "Schedule cancelled"), set only on the session the
        /// CancelCreditSessionScheduleAsync and CancelSubscriptionSessionScheduleAsync calls return; null otherwise and never sent.
        /// </summary>
        [NonSerialized, JsonIgnore]
        public string cancelScheduleMessage;
    }

    /// <summary>
    /// A structured launch argument definition from the game config.
    /// Returned by GetConfigurableArgsAsync() — use these to build
    /// dynamic UI for game-specific options.
    /// </summary>
    [Serializable]
    public class StructuredLaunchArg
    {
        /// <summary>The argument flag (e.g., "-maxPlayers", "-mstRoomMode")</summary>
        public string flag;

        /// <summary>Default value or interpolation template (e.g., "{{maxPlayers}}")</summary>
        public string value;

        /// <summary>Argument type: "text", "number", "boolean", "select", "hidden"</summary>
        public string type;

        /// <summary>Whether this arg is shown in session creation UI</summary>
        public bool userConfigurable;

        /// <summary>Display label (e.g., "Max Players")</summary>
        public string label;

        /// <summary>Help text / description</summary>
        public string description;

        /// <summary>Whether a value must be provided</summary>
        public bool required;

        /// <summary>Available options for type="select"</summary>
        public List<SelectOption> options;

        /// <summary>Minimum value for type="number"</summary>
        public float? min;

        /// <summary>Maximum value for type="number"</summary>
        public float? max;

        /// <summary>Value when enabled for type="boolean"</summary>
        public string trueValue;

        /// <summary>Value when disabled for type="boolean" (null = omit flag)</summary>
        public string falseValue;

        /// <summary>Regex pattern for type="text" validation</summary>
        public string pattern;

        /// <summary>Semantic hint: "mode", "password", "serverName"</summary>
        public string semantic;

        /// <summary>When true, this arg is omitted for public sessions</summary>
        public bool excludeWhenPublic;
    }

    /// <summary>
    /// Option for select-type launch arguments
    /// </summary>
    [Serializable]
    public class SelectOption
    {
        public string label;
        public string value;
    }

    /// <summary>
    /// Server size info returned as a nested object on session responses
    /// </summary>
    [Serializable]
    public class ServerSizeInfo
    {
        public int id;
        public string friendlyName;
        /// <summary>
        /// The rate the payer is billed, in credits per minute: for a server an organization pays for, after the
        /// organization's discount on this game (<see cref="listCreditsPerMinute"/> is the rate before it).
        /// </summary>
        public float creditsPerMinute;
        /// <summary>
        /// The size's rate before the paying organization's discount, in credits per minute. Sent only when an
        /// organization pays for the server; null otherwise.
        /// </summary>
        public float? listCreditsPerMinute;
        /// <summary>
        /// The paying organization's discount on this game, in percent (0 when it has none). Sent only when an
        /// organization pays for the server; null otherwise.
        /// </summary>
        public float? discountPercent;
    }

    /// <summary>
    /// Result from stopping a credit-based session
    /// </summary>
    [Serializable]
    public class StopSessionResult
    {
        public GameSession session;
        public float totalHours;
        public float totalCost;
    }

    /// <summary>
    /// Credit balance information
    /// </summary>
    [Serializable]
    public class CreditBalance
    {
        public int id;
        public float balance;
        public float subscriptionBalance;
        public float adHocBalance;
        public bool subscriptionCreditsFrozen;
        public bool isInGracePeriod;
        public float totalPurchased;
        public float totalUsed;
        public bool alertsEnabled;
        public float alertThreshold;
        public string lastAlertSent;
        public string createdAt;
        public string updatedAt;

        /// <summary>
        /// Credits that can be spent now, as the API works it out (GET /credits). Null on an answer without it.
        /// <see cref="GetAvailableBalance"/> reads this first.
        /// </summary>
        public float? availableBalance;

        /// <summary>When the grace period of frozen subscription credits ends (ISO 8601), else null.</summary>
        public string graceExpiresAt;

        /// <summary>Credits that can be spent now: the API's <see cref="availableBalance"/> when it sent one, else worked out here.</summary>
        public float GetAvailableBalance()
        {
            if (availableBalance.HasValue)
                return availableBalance.Value;
            if (subscriptionCreditsFrozen)
                return adHocBalance;
            return subscriptionBalance + adHocBalance;
        }

        public float GetBalanceInHours(float creditsPerMinute)
        {
            if (creditsPerMinute <= 0) return 0;
            return GetAvailableBalance() / creditsPerMinute / 60f;
        }

        public bool HasEnoughCredits(float minutes, float creditsPerMinute)
        {
            return GetAvailableBalance() >= minutes * creditsPerMinute;
        }
    }

    [Serializable]
    public class CreditStats
    {
        public float balance;
        public float subscriptionBalance;
        public float adHocBalance;
        public bool subscriptionCreditsFrozen;
        public bool canStartSession;
        public float totalPurchased;
        public float totalUsed;
        public float monthlyUsage;
        public List<CreditTransaction> recentTransactions;
    }

    [Serializable]
    public class CreditTransaction
    {
        public int id;
        public float amount;
        public string type;
        public string description;
        public string createdAt;
    }

    [Serializable]
    public class ApiResponse<T>
    {
        public T data;
        public string message;
        public string name;
        public int status;
        public List<string> errors;
    }

    [Serializable]
    public class ApiError
    {
        public string name;
        public string message;
        public int status;
        public List<string> errors;
    }

    [Serializable]
    public class Subscription
    {
        public int id;
        public string tier;
        public string status;
        /// <summary>Never sent by the API, so always null. Kept so existing code compiles; use <see cref="periodEnd"/>.</summary>
        [Obsolete("The API never sends periodStart, so it is always null. Use periodEnd.")]
        public string periodStart;
        public string periodEnd;
        public int monthlyCredits;
        public int currentInstances;
    }

    [Serializable]
    public class SubscriptionDetails
    {
        public Subscription current;
        public List<Subscription> all;

        /// <summary>The Stripe subscription history, as sent; only with GetSubscriptionAsync(includeStripeHistory: true), else null.</summary>
        public JArray history;

        /// <summary>The Stripe invoices, as sent; only with GetSubscriptionAsync(includeStripeHistory: true), else null.</summary>
        public JArray invoices;
    }

    [Serializable]
    public class UsageStats
    {
        public int currentInstances;
        public int maxInstances;
        public float creditBalance;
        public float creditHours;
        public int monthlyCredits;
        public int totalSessions;
        public int activeSessionsThisMonth;
    }

    [Serializable]
    public class OrgCreditStats
    {
        public float balance;
        /// <summary>
        /// Credits the organization can spend now, as the API works it out: subscription credits are left out while
        /// they are frozen. Null only on an API too old to send it. <see cref="GetAvailableBalance"/> reads this.
        /// </summary>
        public float? availableBalance;
        public float subscriptionBalance;
        public float adHocBalance;
        /// <summary>True while the subscription credits cannot be spent (for example, the subscription payment failed).</summary>
        public bool subscriptionCreditsFrozen;
        public float totalPurchased;
        public float totalUsed;
        /// <summary>Whether the organization has a subscription (auto-buy then buys the subscriber pack).</summary>
        public bool hasSubscription;
        public bool autoBuyEnabled;
        public float? autoBuyThreshold;
        /// <summary>The pack auto-buy purchases when the balance drops to <see cref="autoBuyThreshold"/>.</summary>
        public AutoBuyPack autoBuyPack;
        /// <summary>
        /// The API never sent this field: it sends <see cref="autoBuyPack"/>. The client fills it from
        /// <c>autoBuyPack.credits</c> after reading, so existing code keeps working.
        /// </summary>
        [Obsolete("The API sends autoBuyPack ({ credits, price }); use autoBuyPack.credits.")]
        public float? autoBuyCreditAmount;

        /// <summary>
        /// Credits the organization can spend now. Uses the API's <see cref="availableBalance"/>; on an older API
        /// it leaves out frozen subscription credits the same way.
        /// </summary>
        public float GetAvailableBalance()
        {
            if (availableBalance.HasValue)
                return availableBalance.Value;
            if (subscriptionCreditsFrozen)
                return adHocBalance;
            return subscriptionBalance + adHocBalance;
        }

        /// <summary>Fills the obsolete fields from the ones the API sends. Called by the client after reading.</summary>
        internal void FillLegacyFields()
        {
#pragma warning disable CS0618 // autoBuyCreditAmount is obsolete, and filled here for code that still reads it
            if (autoBuyCreditAmount == null && autoBuyPack != null)
                autoBuyCreditAmount = autoBuyPack.credits;
#pragma warning restore CS0618
        }
    }

    /// <summary>The credit pack that auto-buy purchases.</summary>
    [Serializable]
    public class AutoBuyPack
    {
        /// <summary>Credits in the pack.</summary>
        public float credits;
        /// <summary>Price in US dollars.</summary>
        public float price;
    }

    [Serializable]
    public class OrgSubscriptionInfo
    {
        /// <summary>The active subscription, else the newest one; null when the organization never had one.</summary>
        public Subscription current;
        /// <summary>All of the organization's subscriptions, newest first.</summary>
        public List<Subscription> all;
    }

    [Serializable]
    public class CancelScheduleResult
    {
        public string message;
        public GameSession session;
    }

    /// <summary>
    /// Result of <see cref="SplatterVaultClient.DeletePendingSessionAsync"/> (DELETE /subscriptions/sessions/{sessionId}):
    /// the deleted session, now Not Active.
    /// </summary>
    [Serializable]
    public class DeleteSessionResult
    {
        /// <summary>A confirmation sentence.</summary>
        public string message;
        /// <summary>The deleted session.</summary>
        public GameSession session;
    }

    /// <summary>
    /// Request for <see cref="SplatterVaultClient.ClaimPoolServerAsync"/> (POST /server-pools/{id}/claim).
    /// Every field is optional: an empty request claims a server with the pool's own settings.
    /// The pool fixes the game, region, server size and build, so only these per-session settings can be set.
    /// </summary>
    [Serializable]
    public class ClaimPoolServerRequest
    {
        /// <summary>Display name for the new session.</summary>
        public string friendlyName;

        /// <summary>Game mode handed to the server. The API uses "default" when this is left out.</summary>
        public string mode;

        /// <summary>
        /// Launch argument overrides, keyed by the arg flag (e.g. "-maxPlayers"), the same keys as
        /// <see cref="CreateSessionRequest.customVariables"/>. Sent to the API as "argOverrides".
        /// On a claim, values are always checked against the game's launch-argument schema, also with the
        /// game owner's key; an invalid value fails the claim with 400 and the server goes back to the pool.
        /// </summary>
        [JsonProperty("argOverrides")]
        public Dictionary<string, object> customVariables;

        /// <summary>
        /// Stop the session after this many minutes with no network connections (5-1440); the server then
        /// goes back to its pool. Null = never idle-stopped. Any other value fails the claim with 400.
        /// </summary>
        [JsonProperty("idleTimeoutMinutes", NullValueHandling = NullValueHandling.Ignore)]
        public int? idleTimeoutMinutes;

        /// <summary>
        /// Stop the session when the game server process exits. Null = the game's default.
        /// </summary>
        [JsonProperty("autoDestroyOnProcessExit", NullValueHandling = NullValueHandling.Ignore)]
        public bool? autoDestroyOnProcessExit;

        /// <summary>Auto-stop time (ISO 8601). Use <see cref="SetScheduledEndTime"/>.</summary>
        public string scheduledEndTime;

        /// <summary>A launch preset of the game to start from (404 / 403 / 400 when unknown, not yours or of another game). Null: left out.</summary>
        public int? presetId;

        /// <summary>Config file values, <c>{ templateId: { fieldKey: value } }</c>, each value one line. Null: left out.</summary>
        public Dictionary<string, Dictionary<string, string>> configFileOverrides;

        /// <summary>List the session as live (spectators can find it). Null: left out.</summary>
        public bool? isLive;

        /// <summary>Show how to join to anyone who can see the session while it is live. Null: left out.</summary>
        public bool? shareConnectionInfo;

        /// <summary>A stream link shown with a live session. Null: left out.</summary>
        public string streamUrl;

        /// <summary>Used by Json.NET: an empty string (Unity's serializer turns null into "") is not sent.</summary>
        public bool ShouldSerializestreamUrl() { return !string.IsNullOrEmpty(streamUrl); }

        /// <summary>Used by Json.NET: sent only when it holds at least one id.</summary>
        public bool ShouldSerializeshareTargets()
        {
            return shareTargets != null && ((shareTargets.groupIds != null && shareTargets.groupIds.Count > 0)
                || (shareTargets.teamIds != null && shareTargets.teamIds.Count > 0)
                || (shareTargets.userIds != null && shareTargets.userIds.Count > 0));
        }

        /// <summary>Share the session (read only) once it starts. Best effort; ignored for an organization API key. Null: left out.</summary>
        public PoolClaimShareTargets shareTargets;

        /// <summary>For a person claiming from an organization's pool: the organization the preset check runs in (ignored for an organization key). Null: left out.</summary>
        public int? organizationId;

        /// <summary>How long (seconds) the server stays reserved while the claim runs (API default 3600); it never limits a match. Null: left out.</summary>
        public int? ttlSeconds;

        /// <summary>Set the auto-stop time from a DateTime.</summary>
        public void SetScheduledEndTime(DateTime dateTime)
        {
            scheduledEndTime = dateTime.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
        }

        /// <summary>Stop the session after this many minutes with no connections (5-1440).</summary>
        public void SetIdleTimeoutMinutes(int minutes)
        {
            idleTimeoutMinutes = minutes;
        }

        /// <summary>Stop (true) or keep (false) the session when the game process exits.</summary>
        public void SetAutoDestroyOnProcessExit(bool value)
        {
            autoDestroyOnProcessExit = value;
        }

        /// <summary>Add a launch argument override (see <see cref="customVariables"/>).</summary>
        public void AddCustomVariable(string flag, object value)
        {
            if (customVariables == null)
                customVariables = new Dictionary<string, object>();
            customVariables[flag] = value;
        }

        /// <summary>Set all launch argument overrides at once.</summary>
        public void SetCustomVariables(Dictionary<string, object> variables)
        {
            customVariables = variables;
        }

        /// <summary>Remove all launch argument overrides.</summary>
        public void ClearCustomVariables()
        {
            customVariables = null;
        }
    }

    /// <summary>Who a claimed session is shared with (read only): share groups, teams and users.</summary>
    [Serializable]
    public class PoolClaimShareTargets
    {
        /// <summary>Share group ids.</summary>
        public List<int> groupIds;
        /// <summary>Team ids.</summary>
        public List<int> teamIds;
        /// <summary>User ids.</summary>
        public List<int> userIds;
    }

    /// <summary>Filters of <see cref="SplatterVaultClient.ListCreditSessionsAsync"/> and <see cref="SplatterVaultClient.ListSubscriptionSessionsAsync"/> (GET /credits/sessions, /subscriptions/sessions).</summary>
    public class ListSessionsQuery
    {
        /// <summary>An organization's sessions; 0 is personal sessions only. Null: not sent.</summary>
        public int? organizationId;
        /// <summary>Comma-separated statuses, such as "Active,Pending". Null: not sent.</summary>
        public string status;
    }

    /// <summary>Filters of <see cref="SplatterVaultClient.ListMySessionsAsync"/> (GET /game-sessions/my-sessions).</summary>
    public class ListMySessionsQuery
    {
        /// <summary>Only this game type. Null: not sent.</summary>
        public string gameType;
        /// <summary>Only this status, such as "Active". Null: not sent.</summary>
        public string status;
    }

    /// <summary>
    /// Answer from POST /server-pools/{id}/claim: the new session bound to a warm pool server, and how
    /// players connect to it.
    /// </summary>
    [Serializable]
    public class PoolClaimResponse
    {
        /// <summary>
        /// The new session. Use it with GetSessionAsync, WaitForServerReady (SplatterVault.MST) and
        /// StopCreditSessionAsync; stopping it returns the server to its pool.
        /// </summary>
        public int sessionId;

        /// <summary>The warm server instance that was claimed.</summary>
        public int serverInstanceId;

        /// <summary>
        /// How players connect. Null when the server has no address yet. For a game that joins on the room port,
        /// <c>primaryPort</c> is null here until the game server has registered the room: wait for the session
        /// (WaitForServerReady in SplatterVault.MST) and use <see cref="GameSession.GetJoinPort"/> on it.
        /// </summary>
        public SessionConnectionInfo connection;
    }

    /// <summary>
    /// Player-facing connection details for a session, as the API builds them for the website's connection card.
    /// Sent on <see cref="GameSession.connection"/> (session reads and lists) and in pool claim answers.
    /// </summary>
    [Serializable]
    public class SessionConnectionInfo
    {
        /// <summary>Address players connect to (host name or IP).</summary>
        public string host;

        /// <summary>
        /// The port players join on: the session's room port (<see cref="GameSession.slavePort"/>) for games launched
        /// with <c>{{slavePort}}</c> or <c>{{port}}</c> in a launch argument, otherwise the game's configured "game"
        /// port (the first listed port when none has that id), for example 25565 for Minecraft Java. Null while it is
        /// not known (a game that joins on the room port, before the server has registered the room) and when the
        /// game declares no port.
        /// </summary>
        public int? primaryPort;

        /// <summary>
        /// Every port the game shows to players. For a game that joins on the room port, its "game" entry carries
        /// the room port and is listed once the server has registered the room.
        /// </summary>
        public List<SessionConnectionPort> ports;

        /// <summary>Password players type to join (the session code), or null.</summary>
        public string password;

        /// <summary>Game build version, when known.</summary>
        public string version;

        /// <summary>Platform hint from the game's connection instructions, when set.</summary>
        public string platform;

        /// <summary>
        /// How players join: "direct_ip", "launch_url", "server_browser" or "code_only".
        /// </summary>
        public string connectionMode;

        /// <summary>Deep link that launches the game client straight into this server, or null.</summary>
        public string launchUrl;

        /// <summary>Whether to show host and port to players.</summary>
        public bool showHost;

        /// <summary>Whether to show the password or code to players.</summary>
        public bool showPassword;

        /// <summary>Session join code.</summary>
        public string code;

        /// <summary>Server name, for games where players find the server in an in-game list.</summary>
        public string serverName;

        /// <summary>The game's connection instructions with live values filled in, or null.</summary>
        public SessionConnectionInstructions instructions;

        /// <summary>
        /// Browser games: the secure WebSocket address players connect to, <c>wss://&lt;server IP&gt;:&lt;primaryPort&gt;</c>.
        /// Sent only while the server holds a valid certificate for its address, for a game with Browser players
        /// (secure WebSockets) turned on; null otherwise (and on an older API, which does not send it). The game
        /// server serves wss on that port with the certificate files <c>SV_TLS_CERT_FILE</c> and
        /// <c>SV_TLS_KEY_FILE</c> name. Unity WebGL clients need a <c>wss://</c> address: this is the one.
        /// </summary>
        public string url;

        /// <summary>
        /// When the server's current certificate expires (ISO 8601, UTC), sent with <see cref="url"/>; null without it.
        /// The server renews its certificate by itself well before then, so a client does not act on it.
        /// </summary>
        public string tlsExpiresAt;

        /// <summary><see cref="tlsExpiresAt"/> as a UTC DateTime, or null.</summary>
        public DateTime? GetTlsExpiresAt() => GameSession.ParseUtcTimestamp(tlsExpiresAt);

        /// <summary>
        /// The <c>wss://</c> address browsers connect to (<see cref="url"/>, for example <c>wss://203.0.113.10:8100</c>), or null
        /// while the connection has none: the Node SDK's <c>connectionUrl(connection)</c>. Only the address the API sent: it
        /// is never built from <see cref="host"/> and <see cref="primaryPort"/>, because the certificate is for the address
        /// SplatterVault gives and a URL it did not give would fail the browser's certificate check. To wait for it, use
        /// <see cref="SplatterVaultClient.WaitUntilReadyAsync"/> with <see cref="WaitUntilReadyOptions.RequireSecureUrl"/>.
        /// </summary>
        public string GetBrowserUrl() => string.IsNullOrEmpty(url) ? null : url;
    }

    /// <summary>
    /// One player-visible port of a session.
    /// </summary>
    [Serializable]
    public class SessionConnectionPort
    {
        /// <summary>Port id from the game config, e.g. "game" or "query".</summary>
        public string id;
        public string label;

        /// <summary>The port number players use (for the "game" entry, the same as <c>primaryPort</c>).</summary>
        public int port;

        /// <summary>"tcp", "udp", "both", or null when the game does not say.</summary>
        public string protocol;

        /// <summary>
        /// Browser games: the <c>wss://</c> address of this port, on the primary entry only (the same as
        /// <see cref="SessionConnectionInfo.url"/>); null on every other entry and whenever the connection has no url.
        /// </summary>
        public string url;
    }

    /// <summary>
    /// Connection instructions for players.
    /// </summary>
    [Serializable]
    public class SessionConnectionInstructions
    {
        public string summary;
        public List<string> steps;
    }

    /// <summary>
    /// Answer from GET /regions/areas (<see cref="SplatterVaultClient.GetRegionAreasAsync"/>): the areas a session's
    /// region (or, with forPools, a server pool's region) may name, in display order.
    /// </summary>
    [Serializable]
    public class RegionAreasResponse
    {
        /// <summary>The areas, in display order. An area with no region to use is left out.</summary>
        public List<RegionAreaInfo> areas;
    }

    /// <summary>
    /// Answer from POST /regions/player-areas (<see cref="SplatterVaultClient.GetPlayerAreasAsync"/>): one entry per
    /// address asked about, in request order.
    /// </summary>
    [Serializable]
    public class PlayerAreasResponse
    {
        /// <summary>One entry per address, in request order. Never null from the client.</summary>
        public List<PlayerAreaInfo> players;
    }

    /// <summary>Where one player's address was placed.</summary>
    [Serializable]
    public class PlayerAreaInfo
    {
        /// <summary>The address as sent.</summary>
        public string ip;

        /// <summary>
        /// False when the address could not be placed (private, reserved or unknown). A malformed address gets no entry:
        /// the whole call is refused with 400.
        /// </summary>
        public bool located;

        /// <summary>The area to queue the player in. An unplaced address gets the first area listed (us-east when none).</summary>
        public string area;

        /// <summary>
        /// The area's nearest DigitalOcean region code to the player, such as "NYC3", or null when not located. For
        /// Latin America (latam), which has no DigitalOcean region, it is a Vultr city ("VSAO", "VMEX" or "VSCL").
        /// </summary>
        public string region;

        /// <summary>Two-letter country code, or null when not located.</summary>
        public string countryCode;

        /// <summary>
        /// True when the address belongs to a network on SplatterVault's list of VPN providers, hosting and cloud
        /// networks and some Tor networks. It is a hint, not proof: some home and business connections on those networks
        /// answer true; false only means the network is not on the list or the address cannot be checked (a private
        /// address, for one); and the list may change. Do not block or kick a player on it alone. It is reported on its
        /// own, whatever <see cref="located"/> says. A player on a VPN is placed by the VPN's exit, so their area may not
        /// be where they are. Send each player's own address, never a proxy's, relay's or load balancer's: those answer
        /// true, in the proxy's area. False from an older API that does not send it.
        /// </summary>
        public bool vpn;
    }

    /// <summary>
    /// One region area, such as US East, with the regions it may use.
    /// </summary>
    [Serializable]
    public class RegionAreaInfo
    {
        /// <summary>
        /// What to send as a session's region (<see cref="CreateSessionRequest.SetRegionArea"/>) or a pool's region,
        /// for the best available region in this area. Lower case with hyphens, such as "us-east" (see
        /// <see cref="RegionArea"/>); new areas may be added, so treat it as any string.
        /// </summary>
        public string id;

        /// <summary>The area's name to show, such as "US East".</summary>
        public string label;

        /// <summary>
        /// The region codes the area may use, such as "NYC3", in the area's own order (the order used when no player
        /// can be placed). A session or pool server of this area always runs in one of them.
        /// </summary>
        public List<string> regions;
    }

    /// <summary>
    /// Answer from POST /regions/nearest (<see cref="SplatterVaultClient.GetNearestRegionsAsync"/>): the regions ranked for
    /// a group of players, best first, by the rule of a session's region "AUTO".
    /// </summary>
    [Serializable]
    public class NearestRegionsAnswer
    {
        /// <summary>
        /// Every region region "AUTO" may pick, best first: the smallest mean distance to the players placed, ties broken
        /// by the smaller distance to the farthest one. Only the order is given (no distances). Never null from the client.
        /// </summary>
        public List<NearestRegion> regions;

        /// <summary>
        /// "players" (ranked for the players placed), "requester" (none placed: ranked for your server's own address) or
        /// "none" (neither placed: the regions' list order).
        /// </summary>
        public string basis;

        /// <summary>How many of the addresses sent were placed.</summary>
        public int playersLocated;
    }

    /// <summary>One region of <see cref="NearestRegionsAnswer.regions"/>.</summary>
    [Serializable]
    public class NearestRegion
    {
        /// <summary>The region code to send as a session's region, such as "NYC3".</summary>
        public string slug;

        /// <summary>The region's name to show, such as "New York 3".</summary>
        public string name;

        /// <summary>The region's area id (see <see cref="SplatterVaultClient.GetRegionAreasAsync"/>), such as "us-east"; null for a region in none.</summary>
        public string area;
    }

    /// <summary>
    /// Which game <see cref="SplatterVaultClient.GetReadyTimesAsync"/> answers for (<see cref="gameKey"/> or
    /// <see cref="gameTypeConfigId"/>), and how. Null fields are not sent.
    /// </summary>
    public class ReadyTimesGame
    {
        /// <summary>The game's id (one of this or <see cref="gameKey"/>): a positive number.</summary>
        public int? gameTypeConfigId;

        /// <summary>The game's key (one of this or <see cref="gameTypeConfigId"/>): not empty.</summary>
        public string gameKey;

        /// <summary>The scope the session would be created in (an organization key reads its own): a positive number.</summary>
        public int? organizationId;

        /// <summary>The server size: a positive number; null for the game's default size.</summary>
        public int? serverSizeId;

        /// <summary>False skips the "server waiting now" check, for a session that starts later. Null: not sent (checked).</summary>
        public bool? live;
    }

    /// <summary>
    /// Answer from GET /regions/ready-times (<see cref="SplatterVaultClient.GetReadyTimesAsync"/>): the typical time from
    /// starting a session to the game being ready, per region, for one game.
    /// </summary>
    [Serializable]
    public class ReadyTimesAnswer
    {
        /// <summary>The window the medians cover, in days (14).</summary>
        public double windowDays;

        /// <summary>The fewest sessions a region needs before its medians are reported (5).</summary>
        public double minSessions;

        /// <summary>When the history figures were computed (ISO 8601), or null when none could be yet.</summary>
        public string computedAt;

        /// <summary>One entry per region. Never null from the client.</summary>
        public List<RegionReadyTime> regions;
    }

    /// <summary>
    /// One region of <see cref="ReadyTimesAnswer.regions"/>: medians (null without enough data), whether a server is
    /// waiting now, and for a region still without enough data that is not DigitalOcean's (the Latin America cities) an
    /// estimate. Show <c>medianSeconds ?? estimatedSeconds</c>, and say "about" for an estimate.
    /// </summary>
    [Serializable]
    public class RegionReadyTime
    {
        /// <summary>The region code, such as "NYC3".</summary>
        public string region;

        /// <summary>The region's area id, such as "us-east", or null for a region in none.</summary>
        public string area;

        /// <summary>At least <see cref="ReadyTimesAnswer.minSessions"/> of the game's sessions became ready here in the window.</summary>
        public bool enoughData;

        /// <summary>Median seconds from start to ready, unrounded; null without enough data.</summary>
        public double? medianSeconds;

        /// <summary>Median of the sessions served from a warm server; null without enough data.</summary>
        public double? warmMedianSeconds;

        /// <summary>Median of the cold-started sessions; null without enough data.</summary>
        public double? coldMedianSeconds;

        /// <summary>A server your next session here would start on is running and free right now.</summary>
        public bool serverWaitingNow;

        /// <summary>Only on a region without enough data that is not DigitalOcean's: a typical seconds to ready (an estimate, not a measurement).</summary>
        public double? estimatedSeconds;

        /// <summary>True exactly when <see cref="estimatedSeconds"/> is there; null otherwise.</summary>
        public bool? estimated;
    }

    /// <summary>
    /// A server pool (GET /server-pools, <see cref="SplatterVaultClient.ListServerPoolsAsync"/>): warm servers of one game
    /// in one region or one area, claimed with <see cref="SplatterVaultClient.ClaimPoolServerAsync"/>. The API may send
    /// other fields too.
    /// </summary>
    [Serializable]
    public class ServerPool
    {
        public int id;
        public string name;
        public string description;

        /// <summary>Who created the pool.</summary>
        public int? ownerUserId;

        /// <summary>The organization that owns (and pays for) the pool; null for a personal pool.</summary>
        public int? ownerOrganizationId;

        /// <summary>The pool's game.</summary>
        public int gameTypeConfigId;

        /// <summary>
        /// The region code its servers run in (one started while that region had no capacity runs in a nearby region), or
        /// an area id such as "us-east": each warm server then runs in the best available region of that area. A claimed
        /// session's region always says where its server runs.
        /// </summary>
        public string region;

        /// <summary>Its servers' size; null: the game's default size.</summary>
        public int? serverSizeId;

        /// <summary>"draft", "active", "paused", "budget_exhausted" or "archived". Only an active pool can be claimed from.</summary>
        public string status;

        /// <summary>"live" (real servers) or "dry_run" (simulated: no server to claim).</summary>
        public string provisioningMode;

        /// <summary>"fixed" (<see cref="fixedCount"/> warm servers) or "autoscale" (between <see cref="minInstances"/> and <see cref="maxInstances"/>).</summary>
        public string sizingMode;

        public int? fixedCount;
        public int? minInstances;
        public int? maxInstances;

        /// <summary>
        /// A session create for this game and size takes a warm server from this pool when one is free (a region pool for a
        /// create naming its region or that region's area, or AUTO picking it; an area pool for its area or one of its regions).
        /// </summary>
        public bool autoClaim;

        /// <summary>Other accounts may claim this pool's warm servers (the claimer pays while claimed).</summary>
        public bool shared;

        /// <summary>Warm servers keep the game running, ready for an instant claim.</summary>
        public bool warmStart;

        /// <summary>The build its servers run, when pinned.</summary>
        public int? buildId;

        /// <summary>Credits per minute the pool's running servers cost right now.</summary>
        public double? liveBurnPerMinute;

        /// <summary>ISO 8601.</summary>
        public string createdAt;

        /// <summary>ISO 8601.</summary>
        public string updatedAt;
    }

    /// <summary>
    /// Authentication context returned by GET /auth/me.
    /// Describes the caller's identity and, for org API keys, the resolved organization.
    /// </summary>
    [Serializable]
    public class AuthContext
    {
        /// <summary>"org_api_key", "user_api_key", or "user"</summary>
        public string type;
        public int? organizationId;
        public string[] permissions;
        public int? userId;
        public string email;
        public string displayName;
        public string organizationName;
    }

    /// <summary>
    /// Meta account link status for the authenticated user
    /// </summary>
    [Serializable]
    public class MetaLinkStatus
    {
        public bool linked;
        public string metaUsername;
        public string orgScopedId;
    }

    /// <summary>
    /// Response from POST /auth/meta/login
    /// </summary>
    [Serializable]
    public class MetaLoginResponse
    {
        public bool success;
        public string token;
        public string refreshToken;
        public string error;
        public MetaLoginUser user;
    }

    /// <summary>
    /// User info returned in the Meta login response
    /// </summary>
    [Serializable]
    public class MetaLoginUser
    {
        public int id;
        public string email;
        public string displayName;
    }

    /// <summary>
    /// Response from POST /auth/refresh-token
    /// </summary>
    [Serializable]
    public class TokenRefreshResponse
    {
        public bool success;
        public string error;
        public TokenRefreshData data;
    }

    /// <summary>
    /// Nested data object in the token refresh response
    /// </summary>
    [Serializable]
    public class TokenRefreshData
    {
        public string token;
        public string refreshToken;
    }

    // ---------------------------------------------------------------------------------------------------------------
    // Player servers (studio backend, organization API key only): connect a player of your game to a SplatterVault
    // account, then start, list and stop servers that the player pays for. Server code only: never a game build.
    // ---------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// What the player-server calls check and send (kept free of UnityEngine so the unit tests check it). Every check
    /// mirrors the API's own limits and throws <see cref="ArgumentException"/> before anything is sent.
    /// </summary>
    internal static class PlayerServersRequest
    {
        internal const int MinStateLength = 16;
        internal const int MaxStateLength = 512;
        internal const int MaxNameLength = 64;
        internal const int MinMonthlyLimit = 25;
        internal const int MaxMonthlyLimit = 100000;
        internal const int MinIdleTimeoutMinutes = 5;
        internal const int MaxIdleTimeoutMinutes = 1440;

        internal const string ConnectPath = "/studio/player-connect";
        internal const string ExchangePath = "/studio/player-connect/exchange";

        private static void RequireText(string value, string name)
        {
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException(name + " is required", name);
        }

        private static void RequireGameId(int gameId)
        {
            if (gameId <= 0)
                throw new ArgumentException("gameId must be your game's id (a positive number)", nameof(gameId));
        }

        private static void RequireName(string value, string name)
        {
            if (value.Trim().Length > MaxNameLength)
                throw new ArgumentException(name + " is at most " + MaxNameLength + " characters", name);
        }

        /// <summary>POST /studio/player-connect body; <c>suggestedMonthlyLimit</c> is left out when null.</summary>
        internal static string ConnectJson(int gameId, string playerId, string playerDisplayName, string redirectUri,
            string state, int? suggestedMonthlyLimit)
        {
            RequireGameId(gameId);
            RequireText(playerId, nameof(playerId));
            RequireText(playerDisplayName, nameof(playerDisplayName));
            RequireName(playerDisplayName, nameof(playerDisplayName));
            RequireText(redirectUri, nameof(redirectUri));
            RequireText(state, nameof(state));
            if (state.Length < MinStateLength || state.Length > MaxStateLength)
                throw new ArgumentException("state is " + MinStateLength + " to " + MaxStateLength +
                    " characters: a random value for each link, tied to the player's browser session", nameof(state));
            if (suggestedMonthlyLimit.HasValue &&
                (suggestedMonthlyLimit.Value < MinMonthlyLimit || suggestedMonthlyLimit.Value > MaxMonthlyLimit))
                throw new ArgumentException("suggestedMonthlyLimit is " + MinMonthlyLimit + " to " + MaxMonthlyLimit +
                    " credits (or leave it null)", nameof(suggestedMonthlyLimit));

            var body = new JObject
            {
                ["gameId"] = gameId,
                ["playerId"] = playerId,
                ["playerDisplayName"] = playerDisplayName,
                ["redirectUri"] = redirectUri,
                ["state"] = state
            };
            if (suggestedMonthlyLimit.HasValue)
                body["suggestedMonthlyLimit"] = suggestedMonthlyLimit.Value;
            return body.ToString(Formatting.None);
        }

        /// <summary>POST /studio/player-connect/exchange body.</summary>
        internal static string ExchangeJson(string code, string redirectUri)
        {
            RequireText(code, nameof(code));
            RequireText(redirectUri, nameof(redirectUri));
            return new JObject { ["code"] = code, ["redirectUri"] = redirectUri }.ToString(Formatting.None);
        }

        private static string PlayerPath(string playerId)
        {
            RequireText(playerId, nameof(playerId));
            return "/studio/players/" + Uri.EscapeDataString(playerId);
        }

        /// <summary>GET /studio/players/{playerId}/connection?gameId=.</summary>
        internal static string ConnectionPath(string playerId, int gameId)
        {
            RequireGameId(gameId);
            return PlayerPath(playerId) + "/connection?gameId=" + gameId.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>POST /studio/players/{playerId}/servers (start).</summary>
        internal static string ServersPath(string playerId) => PlayerPath(playerId) + "/servers";

        /// <summary>GET /studio/players/{playerId}/servers?gameId=.</summary>
        internal static string ListPath(string playerId, int gameId)
        {
            RequireGameId(gameId);
            return ServersPath(playerId) + "?gameId=" + gameId.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>POST /studio/players/{playerId}/servers/{sessionId}/stop.</summary>
        internal static string StopPath(string playerId, int sessionId)
        {
            if (sessionId <= 0)
                throw new ArgumentException("sessionId must be the server's id from the start (a positive number)", nameof(sessionId));
            return ServersPath(playerId) + "/" + sessionId.ToString(CultureInfo.InvariantCulture) + "/stop";
        }

        /// <summary>POST /studio/players/{playerId}/servers body; the optional fields are left out when null.</summary>
        internal static string StartJson(int gameId, int serverSizeId, string requestedArea, string friendlyName,
            IDictionary<string, string> launchArgs, int? idleTimeoutMinutes)
        {
            RequireGameId(gameId);
            if (serverSizeId <= 0)
                throw new ArgumentException("serverSizeId must be one of the game's server sizes (a positive number)", nameof(serverSizeId));
            if (requestedArea != null && requestedArea.Trim().Length == 0)
                throw new ArgumentException("requestedArea must be an area id such as \"us-east\" (or leave it null)", nameof(requestedArea));
            if (friendlyName != null)
            {
                RequireText(friendlyName, nameof(friendlyName));
                RequireName(friendlyName, nameof(friendlyName));
            }
            if (idleTimeoutMinutes.HasValue &&
                (idleTimeoutMinutes.Value < MinIdleTimeoutMinutes || idleTimeoutMinutes.Value > MaxIdleTimeoutMinutes))
                throw new ArgumentException("idleTimeoutMinutes is " + MinIdleTimeoutMinutes + " to " +
                    MaxIdleTimeoutMinutes + " (or leave it null)", nameof(idleTimeoutMinutes));

            var body = new JObject { ["gameId"] = gameId, ["serverSizeId"] = serverSizeId };
            if (requestedArea != null) body["requestedArea"] = requestedArea;
            if (friendlyName != null) body["friendlyName"] = friendlyName;
            if (launchArgs != null && launchArgs.Count > 0)
            {
                var args = new JObject();
                foreach (var pair in launchArgs)
                {
                    if (string.IsNullOrWhiteSpace(pair.Key))
                        throw new ArgumentException("launchArgs must not hold a blank flag", nameof(launchArgs));
                    args[pair.Key] = pair.Value;
                }
                body["launchArgs"] = args;
            }
            if (idleTimeoutMinutes.HasValue) body["idleTimeoutMinutes"] = idleTimeoutMinutes.Value;
            return body.ToString(Formatting.None);
        }
    }

    /// <summary>
    /// Makes the exception <see cref="SplatterVaultClient"/> throws for a refused request (kept free of UnityEngine so
    /// the unit tests check it). It is a <see cref="SvApiException"/>: <c>ErrorCode</c> is the API's <c>error</c>
    /// (<c>insufficient_credits</c>, <c>spending_off</c>, <c>not_connected</c>, ...), <c>Status</c> the HTTP status and
    /// <c>BuyUrl</c> the page where a player buys credits when the answer names one. The message keeps the
    /// "API Error: ..." text older code logged.
    /// </summary>
    internal static class ApiFailure
    {
        internal static SvApiException From(int status, string body, string transportError)
        {
            var answer = new SvHttpResponse(status, body);
            string errorMessage = transportError;
            if (!string.IsNullOrEmpty(body))
            {
                try
                {
                    ApiError error = SplatterVaultClient.LegacyRead<ApiError>(body);
                    if (error != null && !string.IsNullOrEmpty(error.message))
                        errorMessage = string.IsNullOrEmpty(error.name) ? error.message : error.name + ": " + error.message;
                }
                catch
                {
                    errorMessage = body;
                }
            }

            SvApiException parsed = SvApiException.FromResponse(answer, DateTimeOffset.UtcNow);
            return new SvApiException(status, parsed.ErrorCode, "API Error: " + errorMessage, parsed.Details,
                parsed.RetryAfter, parsed.ErrorName, parsed.Errors, buyUrl: parsed.BuyUrl);
        }

        /// <summary>
        /// The exception the client throws for an error of its sender (<see cref="SvServerHttp"/>): everything the sender read
        /// (status, code, details, Retry-After, buyUrl, operation, path, request id, attempts, outcome unknown), with the
        /// message <see cref="From"/> built for the same answer: "API Error: " and the answer's <c>message</c>, its
        /// <c>name</c> first when it has one, or the whole answer when it does not read as <see cref="ApiError"/>; a redirect
        /// keeps the client's old sentence. An answer with no message, and a request with no answer, say what the sender says
        /// (the transport's own words after it).
        /// </summary>
        internal static SvApiException FromSender(SvApiException error)
        {
            string errorMessage = error.Message;
            JObject body = error.Answer;
            if (error.Is(SvApiException.RedirectNotFollowedCode))
            {
                // The sentence the client always threw for a redirect.
                errorMessage = "the API answered with a redirect (HTTP " + error.Status.ToString(CultureInfo.InvariantCulture) +
                               "). The client never follows redirects (the API key must not travel to another address): check baseUrl.";
            }
            else if (body != null && error.ErrorCode != SvApiException.OutcomeUnknownCode)
            {
                try
                {
                    ApiError parsed = body.ToObject<ApiError>(SplatterVaultClient.LegacySerializer());
                    if (parsed != null && !string.IsNullOrEmpty(parsed.message))
                        errorMessage = string.IsNullOrEmpty(parsed.name) ? parsed.message : parsed.name + ": " + parsed.message;
                }
                catch
                {
                    errorMessage = body.ToString(Formatting.None);
                }
            }
            else if (error.Status == 0 && error.InnerException is SvTransportException failure && !string.IsNullOrEmpty(failure.Message))
            {
                errorMessage = error.Message + " " + failure.Message;
            }

            return new SvApiException(error.Status, error.ErrorCode, "API Error: " + errorMessage, error.Details,
                error.RetryAfter, error.ErrorName, error.Errors, error.InnerException, error.BuyUrl)
            {
                Answer = error.Answer,
                OperationId = error.OperationId,
                Method = error.Method,
                Path = error.Path,
                RequestId = error.RequestId,
                Attempts = error.Attempts,
                IsOutcomeUnknown = error.IsOutcomeUnknown,
                IsPending = error.IsPending,
                IdempotencyKey = error.IdempotencyKey
            };
        }
    }

    /// <summary>Answer from POST /studio/player-connect: send the player's browser to <see cref="authorizeUrl"/>.</summary>
    [Serializable]
    public class PlayerConnectStart
    {
        /// <summary>The SplatterVault page where the player approves. Works once, for <see cref="expiresIn"/> seconds.</summary>
        public string authorizeUrl;

        /// <summary>Seconds the link works (10 minutes).</summary>
        public int expiresIn;
    }

    /// <summary>A player's spending on SplatterVault servers this month, in credits.</summary>
    [Serializable]
    public class PlayerSpending
    {
        /// <summary>False when the player turned starting servers on their account off.</summary>
        public bool enabled;

        /// <summary>The monthly limit the player chose; null when they set none.</summary>
        public double? monthlyLimit;

        public double spentThisMonth;

        /// <summary>What is left of the monthly limit this month.</summary>
        public double remaining;
    }

    /// <summary>
    /// A player's connection to your game: the answer of the code exchange and of
    /// <c>SplatterVaultClient.GetPlayerConnectionAsync</c>. The player's balance is never told.
    /// </summary>
    [Serializable]
    public class PlayerConnection
    {
        public string playerId;

        /// <summary>False for a player who never connected or disconnected (not an error).</summary>
        public bool connected;

        public PlayerSpending spending;

        /// <summary>
        /// True when a server can start now: connected, spending on, and the monthly limit and the way to pay both
        /// cover a few minutes of the game's cheapest size. Only in the connection answer, not the exchange's.
        /// </summary>
        public bool canStart;

        /// <summary>
        /// A SplatterVault page where the player buys credits and is sent back to your game's registered address;
        /// set when <see cref="needsCredits"/> is true, else null.
        /// </summary>
        public string buyUrl;

        /// <summary>True when the player cannot start a server because their credits do not cover it: offer <see cref="buyUrl"/>.</summary>
        public bool needsCredits;
    }

    /// <summary>Answer from POST /studio/players/{playerId}/servers.</summary>
    [Serializable]
    public class StartedPlayerServer
    {
        /// <summary>The server's session id: use it to stop the server.</summary>
        public int id;

        /// <summary>The join code players type in, when there is one.</summary>
        public string code;

        /// <summary>"Pending" while a new server starts, then "Active".</summary>
        public string status;

        public string friendlyName;

        /// <summary>How players join; null while a new server has no address yet (poll <c>SplatterVaultClient.ListPlayerServersAsync</c>).</summary>
        public SessionConnectionInfo connection;
    }

    /// <summary>One server of <c>SplatterVaultClient.ListPlayerServersAsync</c>.</summary>
    [Serializable]
    public class PlayerServerSummary
    {
        public int id;
        public string code;
        public string status;
        public string friendlyName;
        public string createdAt;

        /// <summary>When it stopped; null while it runs.</summary>
        public string stoppedAt;

        /// <summary>Why it stopped; null while it runs.</summary>
        public string stopReason;

        /// <summary>How players join; null while a new server starts and once it stopped.</summary>
        public SessionConnectionInfo connection;
    }

    /// <summary>Answer from POST /studio/players/{playerId}/servers/{sessionId}/stop.</summary>
    [Serializable]
    public class StopPlayerServerResult
    {
        public int id;
        public string status;
    }
}
