using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;
using SplatterVault.Core;
using UnityEngine;
using UnityEngine.Networking;

namespace SplatterVault
{
    /// <summary>
    /// Main client for interacting with the SplatterVault API
    /// </summary>
    public class SplatterVaultClient
    {
        private readonly string apiKey;
        private readonly string baseUrl;
        private readonly bool isOrgKey;
        private int? organizationId;
        private bool _isInitialized;
        private AuthContext _authContext;

        /// <summary>
        /// Whether this client is using an organization API key (sv_org_ prefix)
        /// </summary>
        public bool IsOrganizationKey => isOrgKey;

        /// <summary>
        /// The organization ID for org-scoped endpoints (credit balance, subscription info).
        /// Automatically used when creating sessions with org API keys.
        /// </summary>
        public int? OrganizationId
        {
            get => organizationId;
            set => organizationId = value;
        }

        /// <summary>
        /// The resolved authentication context (available after InitializeAsync or CreateAsync).
        /// </summary>
        public AuthContext AuthContext => _authContext;

        /// <summary>
        /// Initialize the SplatterVault client
        /// </summary>
        /// <param name="apiKey">Your SplatterVault API key (sv_... or sv_org_...)</param>
        /// <param name="baseUrl">The API, /rest included. https only, except loopback hosts (localhost, 127.0.0.1, ::1).</param>
        public SplatterVaultClient(string apiKey, string baseUrl = "https://splattervault.com/rest")
            : this(apiKey, baseUrl, false)
        {
            // The 3.7 signature, kept so code built against 3.7 still binds to it.
        }

        /// <summary>
        /// Initialize the SplatterVault client, optionally allowing a plain-http development server.
        /// </summary>
        /// <param name="apiKey">Your SplatterVault API key (sv_... or sv_org_...)</param>
        /// <param name="baseUrl">The API, /rest included. https only, except loopback hosts (localhost, 127.0.0.1, ::1).</param>
        /// <param name="allowInsecureHttp">DEVELOPMENT ONLY: allow an http:// baseUrl whose host is not loopback (the API key travels on it).</param>
        public SplatterVaultClient(string apiKey, string baseUrl, bool allowInsecureHttp)
        {
            if (string.IsNullOrEmpty(apiKey))
                throw new ArgumentException("API key is required");

            this.apiKey = apiKey;
            this.baseUrl = CheckBaseUrl(baseUrl, allowInsecureHttp);
            this.isOrgKey = apiKey.StartsWith("sv_org_", StringComparison.Ordinal);
        }

        /// <summary>
        /// The base URL, trimmed: an absolute https URL, or http for a loopback host (or any host with
        /// <paramref name="allowInsecure"/>, for development). The API key travels on every request.
        /// </summary>
        private static string CheckBaseUrl(string baseUrl, bool allowInsecure)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("baseUrl is required");
            if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
                throw new ArgumentException("baseUrl must be an absolute http(s) URL, such as https://splattervault.com/rest");
            if (uri.Scheme == "http" && !allowInsecure && !uri.IsLoopback)
                throw new ArgumentException("baseUrl must use https: the API key travels on it (http:// only for localhost, or with allowInsecureHttp for development).");
            return baseUrl.Trim().TrimEnd('/');
        }

        /// <summary>
        /// Initialize the SplatterVault client with an organization API key and explicit org ID.
        /// The org ID is required for org-specific endpoints like credit balance and subscription info.
        /// </summary>
        /// <param name="apiKey">Your organization API key (sv_org_...)</param>
        /// <param name="organizationId">The organization ID this key belongs to</param>
        public SplatterVaultClient(string apiKey, int organizationId, string baseUrl = "https://splattervault.com/rest")
            : this(apiKey, organizationId, baseUrl, false)
        {
            // The 3.7 signature, kept so code built against 3.7 still binds to it.
        }

        /// <summary>
        /// Initialize the SplatterVault client with an organization API key and explicit org ID, optionally allowing a
        /// plain-http development server (<paramref name="allowInsecureHttp"/>, development only).
        /// </summary>
        public SplatterVaultClient(string apiKey, int organizationId, string baseUrl, bool allowInsecureHttp)
            : this(apiKey, baseUrl, allowInsecureHttp)
        {
            this.organizationId = organizationId;
        }

        /// <summary>
        /// Initialize the client by resolving auth context from the server.
        /// For org API keys, this auto-resolves the organization ID so you never need to provide it.
        /// </summary>
        public async Task<AuthContext> InitializeAsync()
        {
            string response = await GetAsync("/auth/me");
            _authContext = Deserialize<AuthContext>(response);

            if (_authContext.organizationId.HasValue && !organizationId.HasValue)
                organizationId = _authContext.organizationId.Value;

            _isInitialized = true;
            return _authContext;
        }

        /// <summary>
        /// Create and initialize a SplatterVault client in one step.
        /// For org API keys, the organization ID is auto-resolved — no need to provide it.
        /// </summary>
        public static Task<SplatterVaultClient> CreateAsync(
            string apiKey,
            string baseUrl = "https://splattervault.com/rest")
        {
            // The 3.7 signature, kept so code built against 3.7 still binds to it.
            return CreateAsync(apiKey, baseUrl, false);
        }

        /// <summary>
        /// Create and initialize a client in one step, optionally allowing a plain-http development server
        /// (<paramref name="allowInsecureHttp"/>, development only).
        /// </summary>
        public static async Task<SplatterVaultClient> CreateAsync(string apiKey, string baseUrl, bool allowInsecureHttp)
        {
            var client = new SplatterVaultClient(apiKey, baseUrl, allowInsecureHttp);
            await client.InitializeAsync();
            return client;
        }

        /// <summary>
        /// Create a game session, routing to the correct endpoint based on serverType.
        /// Defaults to credit-based sessions.
        /// </summary>
        /// <param name="request">Session creation parameters</param>
        /// <param name="serverType">"Credit" or "Subscription"</param>
        public async Task<GameSession> CreateSessionAsync(
            CreateSessionRequest request,
            string serverType = "Credit",
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            if (serverType == "Subscription")
                return await CreateSubscriptionSessionAsync(request, onSuccess, onError);
            return await CreateCreditSessionAsync(request, onSuccess, onError);
        }

        #region Session Management

        /// <summary>
        /// Create a new credit-based game session
        /// </summary>
        public async Task<GameSession> CreateCreditSessionAsync(
            CreateSessionRequest request,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                // Auto-inject organizationId for org API keys
                if (isOrgKey && organizationId.HasValue && !request.organizationId.HasValue)
                    request.organizationId = organizationId.Value;

                string json = JsonConvert.SerializeObject(request, SerializerSettings);
                string response = await PostAsync("/credits/sessions", json);
                GameSession session = Deserialize<GameSession>(response);
                onSuccess?.Invoke(session);
                return session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Create a new subscription-based game session
        /// </summary>
        public async Task<GameSession> CreateSubscriptionSessionAsync(
            CreateSessionRequest request,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                // Auto-inject organizationId for org API keys
                if (isOrgKey && organizationId.HasValue && !request.organizationId.HasValue)
                    request.organizationId = organizationId.Value;

                string json = JsonConvert.SerializeObject(request, SerializerSettings);
                string response = await PostAsync("/subscriptions/sessions", json);
                GameSession session = Deserialize<GameSession>(response);
                onSuccess?.Invoke(session);
                return session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Get details of a specific session
        /// </summary>
        public async Task<GameSession> GetSessionAsync(
            int sessionId,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await GetAsync($"/game-sessions/{sessionId}");
                GameSession session = Deserialize<GameSession>(response);
                onSuccess?.Invoke(session);
                return session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Get all sessions for the authenticated user or organization.
        /// For org API keys, fetches org-scoped sessions from credit and subscription endpoints.
        /// </summary>
        public async Task<List<GameSession>> GetMySessionsAsync(
            Action<List<GameSession>> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                List<GameSession> sessions;

                if (isOrgKey)
                {
                    // Org API keys: fetch from credit and subscription session endpoints
                    // which properly scope by organization via the middleware
                    string creditResponse = await GetAsync("/credits/sessions");
                    var creditSessions = JsonConvert.DeserializeObject<List<GameSession>>(creditResponse, SerializerSettings)
                        ?? new List<GameSession>();

                    string subResponse = await GetAsync("/subscriptions/sessions");
                    var subSessions = JsonConvert.DeserializeObject<List<GameSession>>(subResponse, SerializerSettings)
                        ?? new List<GameSession>();

                    sessions = new List<GameSession>();
                    sessions.AddRange(creditSessions);
                    sessions.AddRange(subSessions);
                }
                else
                {
                    string response = await GetAsync("/game-sessions/my-sessions");
                    sessions = JsonConvert.DeserializeObject<List<GameSession>>(response, SerializerSettings);
                }

                onSuccess?.Invoke(sessions);
                return sessions;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Stop a credit-based game session
        /// </summary>
        public async Task<StopSessionResult> StopCreditSessionAsync(
            int sessionId,
            Action<StopSessionResult> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await PostAsync($"/credits/sessions/{sessionId}/stop", "{}");
                StopSessionResult result = Deserialize<StopSessionResult>(response);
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
        /// Stop a subscription-based game session
        /// </summary>
        public async Task<GameSession> StopSubscriptionSessionAsync(
            int sessionId,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await PostAsync($"/subscriptions/sessions/{sessionId}/stop", "{}");
                GameSession session = Deserialize<GameSession>(response);
                onSuccess?.Invoke(session);
                return session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Stop a game session, automatically routing to the correct endpoint based on serverType.
        /// Requires the session's serverType to be known (fetch with GetSessionAsync first if needed).
        /// </summary>
        public async Task<StopSessionResult> StopSessionAsync(
            GameSession session,
            Action<StopSessionResult> onSuccess = null,
            Action<string> onError = null)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));

            if (session.serverType == "Subscription")
            {
                var stoppedSession = await StopSubscriptionSessionAsync(session.id, onError: onError);
                var result = new StopSessionResult { session = stoppedSession };
                onSuccess?.Invoke(result);
                return result;
            }

            return await StopCreditSessionAsync(session.id, onSuccess, onError);
        }

        /// <summary>
        /// Update the friendly name of a credit-based session
        /// </summary>
        public async Task<GameSession> UpdateCreditSessionFriendlyNameAsync(
            int sessionId,
            string friendlyName,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string json = FriendlyNameBody(friendlyName);
                string response = await PutAsync($"/credits/sessions/{sessionId}/friendly-name", json);
                GameSession session = Deserialize<GameSession>(response);
                onSuccess?.Invoke(session);
                return session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// The body of a friendly-name change, built without reflection: an anonymous type's getters are read only
        /// by reflection, so IL2CPP code stripping could remove them and send <c>{}</c>. Same JSON as before
        /// (<c>{"friendlyName":"..."}</c>, or <c>{}</c> for null, as NullValueHandling.Ignore wrote it).
        /// </summary>
        private static string FriendlyNameBody(string friendlyName)
        {
            var body = new Newtonsoft.Json.Linq.JObject();
            if (friendlyName != null) body["friendlyName"] = friendlyName;
            return body.ToString(Formatting.None);
        }

        /// <summary>
        /// Update the friendly name of a subscription-based session
        /// </summary>
        public async Task<GameSession> UpdateSubscriptionSessionFriendlyNameAsync(
            int sessionId,
            string friendlyName,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string json = FriendlyNameBody(friendlyName);
                string response = await PutAsync($"/subscriptions/sessions/{sessionId}/friendly-name", json);
                GameSession session = Deserialize<GameSession>(response);
                onSuccess?.Invoke(session);
                return session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Update the friendly name of a session, automatically routing based on serverType.
        /// </summary>
        public async Task<GameSession> UpdateSessionFriendlyNameAsync(
            GameSession session,
            string friendlyName,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));

            if (session.serverType == "Subscription")
                return await UpdateSubscriptionSessionFriendlyNameAsync(session.id, friendlyName, onSuccess, onError);

            return await UpdateCreditSessionFriendlyNameAsync(session.id, friendlyName, onSuccess, onError);
        }

        /// <summary>
        /// Update the schedule for a credit-based session
        /// </summary>
        public async Task<GameSession> UpdateCreditSessionScheduleAsync(
            int sessionId,
            DateTime? scheduledStartTime = null,
            DateTime? scheduledEndTime = null,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                var body = new Dictionary<string, object>();
                if (scheduledStartTime.HasValue)
                    body["scheduledStartTime"] = scheduledStartTime.Value.ToUniversalTime().ToString("o");
                if (scheduledEndTime.HasValue)
                    body["scheduledEndTime"] = scheduledEndTime.Value.ToUniversalTime().ToString("o");

                string json = JsonConvert.SerializeObject(body, SerializerSettings);
                string response = await PutAsync($"/credits/sessions/{sessionId}/schedule", json);
                GameSession session = Deserialize<GameSession>(response);
                onSuccess?.Invoke(session);
                return session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Cancel a scheduled credit session
        /// </summary>
        public async Task<GameSession> CancelCreditSessionScheduleAsync(
            int sessionId,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await PostAsync($"/credits/sessions/{sessionId}/cancel-schedule", "{}");
                CancelScheduleResult result = Deserialize<CancelScheduleResult>(response);
                onSuccess?.Invoke(result.session);
                return result.session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Update the schedule for a subscription-based session
        /// </summary>
        public async Task<GameSession> UpdateSubscriptionSessionScheduleAsync(
            int sessionId,
            DateTime? scheduledStartTime = null,
            DateTime? scheduledEndTime = null,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                var body = new Dictionary<string, object>();
                if (scheduledStartTime.HasValue)
                    body["scheduledStartTime"] = scheduledStartTime.Value.ToUniversalTime().ToString("o");
                if (scheduledEndTime.HasValue)
                    body["scheduledEndTime"] = scheduledEndTime.Value.ToUniversalTime().ToString("o");

                string json = JsonConvert.SerializeObject(body, SerializerSettings);
                string response = await PutAsync($"/subscriptions/sessions/{sessionId}/schedule", json);
                GameSession session = Deserialize<GameSession>(response);
                onSuccess?.Invoke(session);
                return session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Cancel a scheduled subscription session
        /// </summary>
        public async Task<GameSession> CancelSubscriptionSessionScheduleAsync(
            int sessionId,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await PostAsync($"/subscriptions/sessions/{sessionId}/cancel-schedule", "{}");
                CancelScheduleResult result = Deserialize<CancelScheduleResult>(response);
                onSuccess?.Invoke(result.session);
                return result.session;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Update the schedule for a session, automatically routing based on serverType.
        /// </summary>
        public async Task<GameSession> UpdateSessionScheduleAsync(
            GameSession session,
            DateTime? scheduledStartTime = null,
            DateTime? scheduledEndTime = null,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));

            if (session.serverType == "Subscription")
                return await UpdateSubscriptionSessionScheduleAsync(session.id, scheduledStartTime, scheduledEndTime, onSuccess, onError);

            return await UpdateCreditSessionScheduleAsync(session.id, scheduledStartTime, scheduledEndTime, onSuccess, onError);
        }

        /// <summary>
        /// Cancel a scheduled session, automatically routing based on serverType.
        /// </summary>
        public async Task<GameSession> CancelSessionScheduleAsync(
            GameSession session,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));

            if (session.serverType == "Subscription")
                return await CancelSubscriptionSessionScheduleAsync(session.id, onSuccess, onError);

            return await CancelCreditSessionScheduleAsync(session.id, onSuccess, onError);
        }

        #endregion

        #region Server Pools

        /// <summary>
        /// Claim a warm server from one of your server pools and start a session on it
        /// (POST /server-pools/{poolId}/claim). Much faster than creating a session, because the
        /// server is already running.
        ///
        /// Who may claim: the owner of a personal pool, or for an organization's pool an org API key or
        /// member with the org:manage_pools permission. The session is billed through the pool, not per
        /// session, so stopping it reports no cost; stopping it (StopCreditSessionAsync) returns the
        /// server to the pool.
        ///
        /// Fails with 409 when the pool has no warm server free right now (create a session instead,
        /// or retry), and with 400 when the pool is not active or an override is invalid.
        /// </summary>
        /// <param name="poolId">ID of the server pool to claim from (see your dashboard).</param>
        /// <param name="request">Optional per-session settings; null claims with the pool's own settings.</param>
        /// <param name="onSuccess">Optional callback with the claim answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        public async Task<PoolClaimResponse> ClaimPoolServerAsync(
            int poolId,
            ClaimPoolServerRequest request = null,
            Action<PoolClaimResponse> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string json = request == null ? "{}" : JsonConvert.SerializeObject(request, SerializerSettings);
                string response = await PostAsync($"/server-pools/{poolId}/claim", json);
                PoolClaimResponse result = Deserialize<PoolClaimResponse>(response);
                onSuccess?.Invoke(result);
                return result;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        #endregion

        #region Regions

        /// <summary>
        /// List the region areas (GET /regions/areas): "us-east", "europe", ... each with its label and region codes,
        /// in display order. Send an area's id as a session's region (<see cref="CreateSessionRequest.SetRegionArea"/>)
        /// to start in the best available region of that area, never outside it.
        ///
        /// A public route, rate limited to 120 requests a minute per calling address; the answer may be kept for 5
        /// minutes. The API key is sent only with a <paramref name="gameKey"/> (and not for pools): games are private
        /// by default, and with the key the list shows the regions your game may use, such as the Vultr cities
        /// switched on for it. Without a gameKey no key is sent and the list is the one for every game.
        /// </summary>
        /// <param name="gameKey">Optional: your game's key (or id), for that game's own regions. Must not be empty.</param>
        /// <param name="forPools">True for the areas a server pool's region may name instead (no game, never with the key).</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        public async Task<RegionAreasResponse> GetRegionAreasAsync(
            string gameKey = null,
            bool forPools = false,
            Action<RegionAreasResponse> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string path = RegionAreasRequest.Path(gameKey, forPools);
                string response = await GetAsync(path, RegionAreasRequest.SendsApiKey(gameKey, forPools));
                RegionAreasResponse result = Deserialize<RegionAreasResponse>(response) ?? new RegionAreasResponse();
                if (result.areas == null)
                    result.areas = new List<RegionAreaInfo>();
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
        /// Place players' IP addresses in region areas (POST /regions/player-areas, sent with the API key), to queue
        /// them by area. For a server or matchmaker with an org key, never a game build: the key must not ship in a
        /// client. Answers one entry per address, in request order; an address that cannot be placed has
        /// <c>located</c> false, the first listed area (us-east when none) and null region and country.
        /// Rate limited to 500 requests a minute per caller (your key's organization, or your account), from any
        /// address: one call per player caps a matchmaker at about 8 lookups a second, so batch up to 100 addresses in
        /// one call.
        /// </summary>
        /// <param name="playerIps">1 to 100 addresses (never stored).</param>
        /// <param name="areas">Optional 1 to 8 area ids (one per <see cref="RegionArea.All"/> entry) to choose from; null for all areas (latam only while one of its cities is switched on).</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <exception cref="ArgumentException">The input is outside those limits (nothing is sent).</exception>
        public async Task<PlayerAreasResponse> GetPlayerAreasAsync(
            IList<string> playerIps,
            IList<string> areas = null,
            Action<PlayerAreasResponse> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                PlayerAreasRequest.Validate(playerIps, areas);
                string response = await PostAsync("/regions/player-areas", PlayerAreasRequest.ToJson(playerIps, areas));
                PlayerAreasResponse result = Deserialize<PlayerAreasResponse>(response) ?? new PlayerAreasResponse();
                if (result.players == null)
                    result.players = new List<PlayerAreaInfo>();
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
        /// Place one player's IP address in a region area: <see cref="GetPlayerAreasAsync"/> for a single address.
        /// For a server or matchmaker with an org key, never a game build. The same limit applies (500 requests a minute
        /// per caller): one call per player caps a matchmaker at about 8 lookups a second, so batch up to 100 addresses
        /// with <see cref="GetPlayerAreasAsync"/>.
        /// </summary>
        public async Task<PlayerAreaInfo> GetPlayerAreaAsync(
            string playerIp,
            IList<string> areas = null,
            Action<PlayerAreaInfo> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                PlayerAreasResponse answer = await GetPlayerAreasAsync(new[] { playerIp }, areas);
                if (answer.players.Count == 0)
                    throw new Exception("The API answered no entry for the address");
                PlayerAreaInfo result = answer.players[0];
                onSuccess?.Invoke(result);
                return result;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        #endregion

        #region Credits

        /// <summary>
        /// Get the current credit balance
        /// </summary>
        public async Task<CreditBalance> GetCreditBalanceAsync(
            Action<CreditBalance> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await GetAsync("/credits");
                CreditBalance balance = Deserialize<CreditBalance>(response);
                onSuccess?.Invoke(balance);
                return balance;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Get detailed credit statistics
        /// </summary>
        public async Task<CreditStats> GetCreditStatsAsync(
            Action<CreditStats> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await GetAsync("/credits/stats");
                CreditStats stats = Deserialize<CreditStats>(response);
                onSuccess?.Invoke(stats);
                return stats;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        #endregion

        #region Subscription

        /// <summary>
        /// Get current subscription details (returns wrapper with current, all subscriptions)
        /// </summary>
        public async Task<SubscriptionDetails> GetSubscriptionAsync(
            Action<SubscriptionDetails> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await GetAsync("/subscriptions");
                SubscriptionDetails details = Deserialize<SubscriptionDetails>(response);
                onSuccess?.Invoke(details);
                return details;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Get subscription usage statistics
        /// </summary>
        public async Task<UsageStats> GetUsageStatsAsync(
            Action<UsageStats> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await GetAsync("/subscriptions/usage");
                UsageStats stats = Deserialize<UsageStats>(response);
                onSuccess?.Invoke(stats);
                return stats;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        #endregion

        #region Organization

        /// <summary>
        /// Get the organization's credit balance and stats.
        /// Requires an org API key or OrganizationId to be set.
        /// </summary>
        /// <param name="orgId">Optional org ID override. Falls back to OrganizationId property.</param>
        public async Task<OrgCreditStats> GetOrgCreditBalanceAsync(
            int? orgId = null,
            Action<OrgCreditStats> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                int? resolved = orgId ?? organizationId;
                string response;
                if (resolved.HasValue)
                    response = await GetAsync($"/organizations/{resolved.Value}/credits");
                else if (isOrgKey)
                    response = await GetAsync("/org/credits");
                else
                    throw new InvalidOperationException(
                        "Organization ID required. Use CreateAsync() to auto-resolve, set OrganizationId, or pass orgId explicitly.");
                OrgCreditStats stats = Deserialize<OrgCreditStats>(response);
                stats?.FillLegacyFields();
                onSuccess?.Invoke(stats);
                return stats;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// Get the organization's subscription info.
        /// Requires an org API key or OrganizationId to be set.
        /// </summary>
        /// <param name="orgId">Optional org ID override. Falls back to OrganizationId property.</param>
        public async Task<OrgSubscriptionInfo> GetOrgSubscriptionAsync(
            int? orgId = null,
            Action<OrgSubscriptionInfo> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                int? resolved = orgId ?? organizationId;
                string response;
                if (resolved.HasValue)
                    response = await GetAsync($"/organizations/{resolved.Value}/subscription");
                else if (isOrgKey)
                    response = await GetAsync("/org/subscription");
                else
                    throw new InvalidOperationException(
                        "Organization ID required. Use CreateAsync() to auto-resolve, set OrganizationId, or pass orgId explicitly.");
                OrgSubscriptionInfo info = ParseOrgSubscriptionInfo(response);
                onSuccess?.Invoke(info);
                return info;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>
        /// GET /organizations/{id}/subscription answers { current, all }, but GET /org/subscription answers the bare
        /// list (newest first). Read either, and pick current the way the server does: the first active one, else
        /// the newest.
        /// </summary>
        private OrgSubscriptionInfo ParseOrgSubscriptionInfo(string json)
        {
            string trimmed = json == null ? "" : json.TrimStart();
            if (trimmed.Length == 0 || trimmed[0] != '[')
                return Deserialize<OrgSubscriptionInfo>(json);

            List<Subscription> all = Deserialize<List<Subscription>>(json) ?? new List<Subscription>();
            Subscription current = all.Find(s => s != null && s.status == "active");
            if (current == null && all.Count > 0)
                current = all[0];
            return new OrgSubscriptionInfo { current = current, all = all };
        }

        private int ResolveOrgId(int? orgId)
        {
            int? resolved = orgId ?? organizationId;
            if (!resolved.HasValue)
                throw new InvalidOperationException(
                    "Organization ID not resolved. Use CreateAsync() to auto-resolve, set OrganizationId, or pass orgId explicitly.");
            return resolved.Value;
        }

        #endregion

        #region Game Configuration

        /// <summary>
        /// Get the user-configurable launch arguments for a game.
        /// Use this to build dynamic UI for game-specific options (mode, max players, etc.).
        /// </summary>
        /// <param name="gameKey">Game config key (e.g., "sys_1774636058786_30e0fc4d")</param>
        public async Task<List<StructuredLaunchArg>> GetConfigurableArgsAsync(
            string gameKey,
            Action<List<StructuredLaunchArg>> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await GetAsync($"/game-types/{gameKey}/configurable-args");
                List<StructuredLaunchArg> args = JsonConvert.DeserializeObject<List<StructuredLaunchArg>>(response, SerializerSettings)
                    ?? new List<StructuredLaunchArg>();
                onSuccess?.Invoke(args);
                return args;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        #endregion

        #region Player Servers

        // Server or backend code only, with an ORGANIZATION key that holds "Start servers for connected players". A
        // game client must never hold that key. Every call below throws SvApiException on a refusal: ErrorCode is the
        // API's code (insufficient_credits, spending_off, not_connected, too_many_servers, ...), Status the HTTP status
        // and BuyUrl the page where the player buys credits (insufficient_credits).

        /// <summary>
        /// Start connecting one of your players to a SplatterVault account (POST /studio/player-connect). Send the
        /// player's browser to <see cref="PlayerConnectStart.authorizeUrl"/> (it works once, for 10 minutes); the
        /// player approves and comes back to <paramref name="redirectUri"/> with a <c>code</c> and your <c>state</c>.
        /// </summary>
        /// <param name="gameId">Your game's id.</param>
        /// <param name="playerId">The player's SplatterVault player id (the <c>sub</c> of their player token).</param>
        /// <param name="playerDisplayName">Shown on the approval page, 1 to 64 characters.</param>
        /// <param name="redirectUri">One of the game's registered player-servers addresses.</param>
        /// <param name="state">16 to 512 characters, random for each link and tied to the player's browser session on your site (a cookie or server-side session): when the player returns, refuse a <c>state</c> that is not theirs before you exchange the code.</param>
        /// <param name="suggestedMonthlyLimit">Prefills the monthly limit the player chooses, 25 to 100000 credits (default 500).</param>
        public async Task<PlayerConnectStart> StartPlayerConnectAsync(
            int gameId,
            string playerId,
            string playerDisplayName,
            string redirectUri,
            string state,
            int? suggestedMonthlyLimit = null,
            Action<PlayerConnectStart> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string json = PlayerServersRequest.ConnectJson(gameId, playerId, playerDisplayName, redirectUri, state, suggestedMonthlyLimit);
                string response = await PostAsync(PlayerServersRequest.ConnectPath, json);
                PlayerConnectStart result = Deserialize<PlayerConnectStart>(response);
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
        /// Trade the <c>code</c> the player came back with (POST /studio/player-connect/exchange). A code works once,
        /// within 60 seconds, so exchange it as soon as you have checked <c>state</c>. Only now is the player
        /// connected, with spending on and the monthly limit they chose. <paramref name="redirectUri"/> is the same
        /// address as in <see cref="StartPlayerConnectAsync"/>.
        /// </summary>
        public async Task<PlayerConnection> ExchangePlayerConnectAsync(
            string code,
            string redirectUri,
            Action<PlayerConnection> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string json = PlayerServersRequest.ExchangeJson(code, redirectUri);
                string response = await PostAsync(PlayerServersRequest.ExchangePath, json);
                PlayerConnection result = Deserialize<PlayerConnection>(response);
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
        /// Whether a player is connected, their spending this month and whether a server can start now
        /// (GET /studio/players/{playerId}/connection). A player who is not connected answers
        /// <c>connected</c> false (not an error). When <see cref="PlayerConnection.needsCredits"/> is true, send the
        /// player to <see cref="PlayerConnection.buyUrl"/>. Keeps working while player servers are switched off.
        /// </summary>
        public async Task<PlayerConnection> GetPlayerConnectionAsync(
            string playerId,
            int gameId,
            Action<PlayerConnection> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await GetAsync(PlayerServersRequest.ConnectionPath(playerId, gameId));
                PlayerConnection result = Deserialize<PlayerConnection>(response);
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
        /// Start a server for a connected player, paid from the player's SplatterVault account
        /// (POST /studio/players/{playerId}/servers). It goes on a free warm server when one is ready, else a new one
        /// starts (<c>status</c> "Pending", <c>connection</c> null until it has an address: poll
        /// <see cref="ListPlayerServersAsync"/>). At most 2 running servers per player and game. Refusals:
        /// <c>insufficient_credits</c> (402, with <c>BuyUrl</c>), <c>not_connected</c>, <c>spending_off</c>,
        /// <c>spending_limit_reached</c>, <c>too_many_servers</c> (409), <c>bad_launch_args</c>, <c>rate_limited</c> (429).
        /// </summary>
        /// <param name="playerId">The player's SplatterVault player id.</param>
        /// <param name="gameId">Your game's id.</param>
        /// <param name="serverSizeId">One of the game's server sizes.</param>
        /// <param name="friendlyName">1 to 64 characters (default: the game's name followed by lobby).</param>
        /// <param name="launchArgs">Only the launch arguments the game lets players set, as flag to value (anything else is <c>bad_launch_args</c>).</param>
        /// <param name="idleTimeoutMinutes">Stops the server after this many minutes with nobody connected, 5 to 1440 (it cannot be turned off).</param>
        /// <param name="requestedArea">An area id such as "us-east" (see <see cref="RegionArea"/>); default: the usual default.</param>
        public async Task<StartedPlayerServer> StartPlayerServerAsync(
            string playerId,
            int gameId,
            int serverSizeId,
            string friendlyName = null,
            IDictionary<string, string> launchArgs = null,
            int? idleTimeoutMinutes = null,
            string requestedArea = null,
            Action<StartedPlayerServer> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string json = PlayerServersRequest.StartJson(gameId, serverSizeId, requestedArea, friendlyName, launchArgs, idleTimeoutMinutes);
                string response = await PostAsync(PlayerServersRequest.ServersPath(playerId), json);
                StartedPlayerServer result = Deserialize<StartedPlayerServer>(response);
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
        /// A player's servers that you started for the game: every running one and the newest 20, newest first
        /// (GET /studio/players/{playerId}/servers). A server's <c>connection</c> is null while a new one starts and
        /// once it stopped. Keeps working while player servers are switched off.
        /// </summary>
        public async Task<List<PlayerServerSummary>> ListPlayerServersAsync(
            string playerId,
            int gameId,
            Action<List<PlayerServerSummary>> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await GetAsync(PlayerServersRequest.ListPath(playerId, gameId));
                List<PlayerServerSummary> result = Deserialize<List<PlayerServerSummary>>(response) ?? new List<PlayerServerSummary>();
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
        /// Stop a server you started for the player (POST /studio/players/{playerId}/servers/{sessionId}/stop). A
        /// running server is stopped and charged up to the stop; one still starting is cancelled; one already stopped
        /// answers its status. Keeps working while player servers are switched off.
        /// </summary>
        public async Task<StopPlayerServerResult> StopPlayerServerAsync(
            string playerId,
            int sessionId,
            Action<StopPlayerServerResult> onSuccess = null,
            Action<string> onError = null)
        {
            try
            {
                string response = await PostAsync(PlayerServersRequest.StopPath(playerId, sessionId), "{}");
                StopPlayerServerResult result = Deserialize<StopPlayerServerResult>(response);
                onSuccess?.Invoke(result);
                return result;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        #endregion

        #region HTTP Methods

        private Task<string> GetAsync(string endpoint)
        {
            return GetAsync(endpoint, true);
        }

        /// <summary>
        /// GET with the API key, or without it (<paramref name="sendApiKey"/> false) for a public route whose answer the
        /// key does not change: the key goes nowhere it is not needed.
        /// </summary>
        private async Task<string> GetAsync(string endpoint, bool sendApiKey)
        {
            using (UnityWebRequest request = UnityWebRequest.Get(baseUrl + endpoint))
            {
                if (sendApiKey)
                    request.SetRequestHeader("X-API-Key", apiKey);
                await SendRequest(request);
                return request.downloadHandler.text;
            }
        }

        private async Task<string> PostAsync(string endpoint, string json)
        {
            using (UnityWebRequest request = new UnityWebRequest(baseUrl + endpoint, "POST"))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(json);
                request.uploadHandler = new UploadHandlerRaw(bodyRaw);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.SetRequestHeader("X-API-Key", apiKey);
                await SendRequest(request);
                return request.downloadHandler.text;
            }
        }

        private async Task<string> PutAsync(string endpoint, string json)
        {
            using (UnityWebRequest request = new UnityWebRequest(baseUrl + endpoint, "PUT"))
            {
                byte[] bodyRaw = Encoding.UTF8.GetBytes(json);
                request.uploadHandler = new UploadHandlerRaw(bodyRaw);
                request.downloadHandler = new DownloadHandlerBuffer();
                request.SetRequestHeader("Content-Type", "application/json");
                request.SetRequestHeader("X-API-Key", apiKey);
                await SendRequest(request);
                return request.downloadHandler.text;
            }
        }

        private async Task DeleteAsync(string endpoint)
        {
            using (UnityWebRequest request = UnityWebRequest.Delete(baseUrl + endpoint))
            {
                request.SetRequestHeader("X-API-Key", apiKey);
                await SendRequest(request);
            }
        }

        private async Task SendRequest(UnityWebRequest request)
        {
            // Never follow a redirect: it would carry the X-API-Key header to another address (UnityWebRequest follows
            // up to 32 by default). A 3xx is an error.
            request.redirectLimit = 0;
            var operation = request.SendWebRequest();

            while (!operation.isDone)
            {
                await Task.Yield();
            }

            if (request.responseCode >= 300 && request.responseCode < 400)
                throw new Exception("API Error: the API answered with a redirect (HTTP " + request.responseCode +
                                    "). The client never follows redirects (the API key must not travel to another address): check baseUrl.");

            if (request.result != UnityWebRequest.Result.Success)
            {
                // An SvApiException (still an Exception, with the same "API Error: ..." message): ErrorCode, Status and
                // BuyUrl come from the API's { error, message, buyUrl? } answer.
                throw ApiFailure.From((int)request.responseCode, request.downloadHandler?.text, request.error);
            }
        }

        /// <summary>
        /// Shared serializer settings for consistent JSON handling
        /// </summary>
        private static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            FloatParseHandling = FloatParseHandling.Double
        };

        private T Deserialize<T>(string json)
        {
            return JsonConvert.DeserializeObject<T>(json, SerializerSettings);
        }

        #endregion
    }
}
