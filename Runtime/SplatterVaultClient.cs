using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;

namespace SplatterVault
{
    /// <summary>
    /// Main client for interacting with the SplatterVault API
    /// <para>Every call goes through one sender, with the Node SDK's rules: the API key on every keyed call and never on a
    /// public one, a timeout per send (30 s by default; 60 s for creating, stopping or claiming a server), and a read sent
    /// again after a failure that may pass (no answer, 408, 429, 500, 502, 503, 504). Creating, stopping, claiming, renaming
    /// or rescheduling is never sent again by the client: when its outcome is unknown (no answer, 500, 502, 504) the error's
    /// <see cref="SvApiException.IsOutcomeUnknown"/> says so. A refusal, or a request with no answer, throws an
    /// <see cref="SvApiException"/> whose message starts "API Error: " (each call's <c>onError</c> gets that message first).
    /// A cancelled <c>cancellationToken</c> throws an <see cref="OperationCanceledException"/> (onError gets its message
    /// too) whose InnerException is an <see cref="SvApiException"/> with code <c>aborted</c>.</para>
    /// </summary>
    public partial class SplatterVaultClient
    {
        private readonly bool isOrgKey;
        private int? organizationId;
        private bool _isInitialized;
        private AuthContext _authContext;

        // Whether the base URL may be plain http on any host (development): the player-token verifier gets the same setting.
        private readonly bool _insecureHttp;
        private readonly object _verifierGate = new object();
        private PlayerTokenVerifier _verifier;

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

        /// <summary>The keyed sender every call of this client goes through.</summary>
        internal SvServerHttp Http { get; }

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
            RequireApiKey(apiKey);
            Http = NewSender(apiKey, new SvClientOptions(), CheckBaseUrl(baseUrl, allowInsecureHttp, false));
            isOrgKey = IsOrgApiKey(apiKey);
            _insecureHttp = allowInsecureHttp;
        }

        /// <summary>
        /// Initialize the SplatterVault client with options: the API address, the timeout per send, when a failed request is
        /// sent again, and the HTTP transport (UnityWebRequest when <see cref="SvClientOptions.Transport"/> is null). The
        /// options are read now: later changes to them do not reach the client.
        /// </summary>
        /// <param name="apiKey">Your SplatterVault API key (sv_... or sv_org_...)</param>
        /// <param name="options">How requests are sent. <see cref="SvClientOptions.BaseUrl"/> is https only (http for localhost, 127.0.0.1 or [::1], or with <see cref="SvClientOptions.DangerouslyAllowInsecureHttp"/>), with no user name, password, query or fragment.</param>
        /// <param name="organizationId">Optional: the organization ID this key belongs to, as the (apiKey, organizationId) constructor takes it; null leaves it to <see cref="InitializeAsync"/> or <see cref="OrganizationId"/>.</param>
        public SplatterVaultClient(string apiKey, SvClientOptions options, int? organizationId = null)
        {
            // The optional organizationId also keeps new SplatterVaultClient(key, null) binding the (apiKey, baseUrl)
            // constructor, as it always did: a candidate that needs no default wins over one that does.
            RequireApiKey(apiKey);
            if (options == null)
                throw new ArgumentNullException(nameof(options));
            Http = NewSender(apiKey, options, CheckBaseUrl(options.BaseUrl, options.DangerouslyAllowInsecureHttp, true));
            isOrgKey = IsOrgApiKey(apiKey);
            _insecureHttp = options.DangerouslyAllowInsecureHttp;
            this.organizationId = organizationId;
        }

        private static void RequireApiKey(string apiKey)
        {
            if (string.IsNullOrEmpty(apiKey))
                throw new ArgumentException("API key is required");
        }

        private static bool IsOrgApiKey(string apiKey)
        {
            return apiKey.StartsWith("sv_org_", StringComparison.Ordinal);
        }

        /// <summary>
        /// The sender, from a copy of <paramref name="options"/> with the checked <paramref name="baseUrl"/> and the transport
        /// (the default one when the options name none): the caller's object is not changed.
        /// </summary>
        private static SvServerHttp NewSender(string apiKey, SvClientOptions options, string baseUrl)
        {
            var settings = new SvClientOptions
            {
                BaseUrl = baseUrl,
                DangerouslyAllowInsecureHttp = options.DangerouslyAllowInsecureHttp,
                Timeout = options.Timeout,
                Retry = options.Retry,
                Transport = options.Transport,
                Clock = options.Clock,
                Delay = options.Delay
            };
            if (settings.Transport == null)
                UseDefaultTransport(settings);
            if (settings.Transport == null)
                throw new InvalidOperationException("No HTTP transport: pass SvClientOptions with a Transport.");
            return new SvServerHttp(apiKey, settings);
        }

        /// <summary>
        /// Sets the transport of a client whose options name none (and, where it needs one, its retry policy): UnityWebRequest
        /// in the Unity package (SplatterVaultClient.Unity.cs).
        /// </summary>
        static partial void UseDefaultTransport(SvClientOptions settings);

        /// <summary>
        /// For a platform the client cannot reach the API from (WebGL: browsers block it): a transport that fails every send
        /// at once with <paramref name="reason"/> (as a request with no answer), and one send per call, so a call fails at
        /// once instead of waiting to send again.
        /// </summary>
        internal static void UseUnsupportedPlatform(SvClientOptions settings, string reason)
        {
            settings.Transport = new UnsupportedPlatformTransport(reason);
            settings.Retry = new SvRetryPolicy { MaxAttempts = 1 };
        }

        private sealed class UnsupportedPlatformTransport : ISvHttpTransport
        {
            private readonly string _reason;

            public UnsupportedPlatformTransport(string reason)
            {
                _reason = reason;
            }

            public Task<SvHttpResponse> SendAsync(SvHttpRequest request, CancellationToken cancellationToken)
            {
                return Task.FromException<SvHttpResponse>(new SvTransportException(SvTransportFailure.Network, _reason));
            }
        }

        /// <summary>
        /// The base URL, trimmed: an absolute https URL, or http for a loopback host (or any host with
        /// <paramref name="allowInsecure"/>, for development). The API key travels on every request.
        /// <para>From <see cref="SvClientOptions"/> (<paramref name="fromOptions"/>) it is checked as Node's checkServiceUrl
        /// does: no user name, password, query or fragment either. The string constructors stay as lenient as before. Each
        /// refusal names the setting the caller has: allowInsecureHttp, or DangerouslyAllowInsecureHttp.</para>
        /// </summary>
        private static string CheckBaseUrl(string baseUrl, bool allowInsecure, bool fromOptions)
        {
            string name = fromOptions ? "BaseUrl" : "baseUrl";
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException(name + " is required");
            string trimmed = baseUrl.Trim();
            if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || (uri.Scheme != "https" && uri.Scheme != "http"))
                throw new ArgumentException(name + " must be an absolute http(s) URL, such as https://splattervault.com/rest");
            if (fromOptions)
            {
                if (!string.IsNullOrEmpty(uri.UserInfo))
                    throw new ArgumentException("BaseUrl must not hold a user name or password");
                if (trimmed.IndexOf('?') >= 0 || trimmed.IndexOf('#') >= 0)
                    throw new ArgumentException("BaseUrl must not have a query or a fragment");
            }
            if (uri.Scheme == "http" && !allowInsecure && !uri.IsLoopback)
                throw new ArgumentException(fromOptions
                    ? "BaseUrl must use https: the API key travels on it (http:// only for localhost, 127.0.0.1 or [::1], or with " +
                      "DangerouslyAllowInsecureHttp for a development server you trust)."
                    : "baseUrl must use https: the API key travels on it (http:// only for localhost, or with allowInsecureHttp for development).");
            return trimmed.TrimEnd('/');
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
        /// Initialize the client by resolving auth context from the server (GET /auth/me).
        /// For org API keys, this auto-resolves the organization ID so you never need to provide it.
        /// </summary>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException).</param>
        public async Task<AuthContext> InitializeAsync(CancellationToken cancellationToken = default)
        {
            _authContext = Read<AuthContext>(await SendAsync(SvServerOperations.AuthMe, null, cancellationToken));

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
        /// Create and initialize a client with options in one step (see <see cref="SplatterVaultClient(string, SvClientOptions, int?)"/>).
        /// For org API keys, the organization ID is auto-resolved — no need to provide it.
        /// </summary>
        /// <param name="apiKey">Your SplatterVault API key (sv_... or sv_org_...)</param>
        /// <param name="options">How requests are sent (read now).</param>
        /// <param name="cancellationToken">Stops waiting for GET /auth/me (throws OperationCanceledException).</param>
        public static async Task<SplatterVaultClient> CreateAsync(string apiKey, SvClientOptions options,
            CancellationToken cancellationToken = default)
        {
            var client = new SplatterVaultClient(apiKey, options);
            await client.InitializeAsync(cancellationToken);
            return client;
        }

        /// <summary>
        /// Create a game session, routing to the correct endpoint based on serverType.
        /// Defaults to credit-based sessions.
        /// </summary>
        /// <param name="request">Session creation parameters</param>
        /// <param name="serverType">"Credit" or "Subscription"</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException); a create already sent may still happen.</param>
        public async Task<GameSession> CreateSessionAsync(
            CreateSessionRequest request,
            string serverType = "Credit",
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            if (serverType == "Subscription")
                return await CreateSubscriptionSessionAsync(request, onSuccess, onError, cancellationToken);
            return await CreateCreditSessionAsync(request, onSuccess, onError, cancellationToken);
        }

        #region Session Management

        /// <summary>
        /// Create a new credit-based game session
        /// </summary>
        public async Task<GameSession> CreateCreditSessionAsync(
            CreateSessionRequest request,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.createCredit", Call(Body(WithOrganization(request))), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.createSubscription", Call(Body(WithOrganization(request))), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
        /// Get details of a specific session, optionally <paramref name="slim"/> (GET /game-sessions/{id}?slim=true leaves
        /// out its matches, as the Node SDK's <c>sessions.get(id, { slim: true })</c>).
        /// </summary>
        public async Task<GameSession> GetSessionAsync(
            int sessionId,
            bool slim,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                SvServerCall call = At("id", sessionId);
                if (slim)
                    call.Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("slim", "true") };
                GameSession session = Read<GameSession>(await SendAsync("sessions.get", call, cancellationToken));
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.get", At("id", sessionId), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                List<GameSession> sessions;

                if (isOrgKey)
                {
                    // Org API keys: fetch from credit and subscription session endpoints
                    // which properly scope by organization via the middleware
                    var creditSessions = Read<List<GameSession>>(await SendAsync("sessions.listCredit", null, cancellationToken))
                        ?? new List<GameSession>();

                    var subSessions = Read<List<GameSession>>(await SendAsync("sessions.listSubscription", null, cancellationToken))
                        ?? new List<GameSession>();

                    sessions = new List<GameSession>();
                    sessions.AddRange(creditSessions);
                    sessions.AddRange(subSessions);
                }
                else
                {
                    sessions = Read<List<GameSession>>(await SendAsync("sessions.listMine", null, cancellationToken));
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
        /// The credit sessions, as the Node SDK's <c>sessions.list</c> (GET /credits/sessions): optionally of one
        /// organization (0: personal only) and of some statuses (<c>"Active,Pending"</c>). Unlike
        /// <see cref="GetMySessionsAsync"/> it makes one call and merges nothing.
        /// </summary>
        public async Task<List<GameSession>> ListCreditSessionsAsync(
            ListSessionsQuery query = null,
            Action<List<GameSession>> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return await ListAsync("sessions.listCredit", SessionsQuery(query), onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// The subscription sessions, as the Node SDK's <c>sessions.subscription.list</c> (GET /subscriptions/sessions),
        /// optionally of one organization (0: personal only) and of some statuses.
        /// </summary>
        public async Task<List<GameSession>> ListSubscriptionSessionsAsync(
            ListSessionsQuery query = null,
            Action<List<GameSession>> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            return await ListAsync("sessions.listSubscription", SessionsQuery(query), onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// The sessions this key (or account) created, as the Node SDK's <c>sessions.listMine</c>
        /// (GET /game-sessions/my-sessions), optionally of one game type and status. Works with any key, org keys included.
        /// </summary>
        public async Task<List<GameSession>> ListMySessionsAsync(
            ListMySessionsQuery query = null,
            Action<List<GameSession>> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            List<KeyValuePair<string, string>> entries = null;
            if (query != null)
                entries = new List<KeyValuePair<string, string>>
                {
                    new KeyValuePair<string, string>("gameType", query.gameType),
                    new KeyValuePair<string, string>("status", query.status)
                };
            return await ListAsync("sessions.listMine", entries, onSuccess, onError, cancellationToken);
        }

        private static List<KeyValuePair<string, string>> SessionsQuery(ListSessionsQuery query)
        {
            if (query == null) return null;
            return new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("organizationId", query.organizationId.HasValue ? Id(query.organizationId.Value) : null),
                new KeyValuePair<string, string>("status", query.status)
            };
        }

        private async Task<List<GameSession>> ListAsync(string operationId, List<KeyValuePair<string, string>> query,
            Action<List<GameSession>> onSuccess, Action<string> onError, CancellationToken cancellationToken)
        {
            try
            {
                var call = new SvServerCall { Query = query };
                List<GameSession> sessions = Read<List<GameSession>>(await SendAsync(operationId, call, cancellationToken))
                    ?? new List<GameSession>();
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.stopCredit", At("sessionId", sessionId, new JObject()), cancellationToken);
                StopSessionResult result = Read<StopSessionResult>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.stopSubscription", At("sessionId", sessionId, new JObject()), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));

            if (session.serverType == "Subscription")
            {
                var stoppedSession = await StopSubscriptionSessionAsync(session.id, onError: onError, cancellationToken: cancellationToken);
                var result = new StopSessionResult { session = stoppedSession };
                onSuccess?.Invoke(result);
                return result;
            }

            return await StopCreditSessionAsync(session.id, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Delete a session that has not started yet: status Pending (its server is still starting) or Scheduled, of any
        /// type (credit or subscription). Use it to clean up a session you no longer need before it is Active: the stop
        /// calls refuse a session that is not Active with 400 ("Can only stop active sessions"). The session ends Not
        /// Active and SplatterVault releases its server; nothing ran for a Scheduled session. For a Scheduled session,
        /// <see cref="CancelSessionScheduleAsync"/> (or <see cref="CancelCreditSessionScheduleAsync"/> /
        /// <see cref="CancelSubscriptionSessionScheduleAsync"/>) is the alternative.
        /// DELETE /subscriptions/sessions/{sessionId} (sessions.deletePending), whatever the session's type.
        /// </summary>
        /// <remarks>
        /// Fails with 400 ("Can only delete pending or scheduled sessions") when the session is no longer Pending or
        /// Scheduled: read it (<c>GetSessionAsync</c>) to see why. Active: stop it instead. Not Active: it already
        /// ended (for example an earlier delete whose answer was lost). 403 when the caller may not stop it (an
        /// organization key needs Stop own sessions, <c>org:stop_own_sessions</c>, for its own sessions, or Stop sessions,
        /// <c>org:stop_sessions</c>) and 404 for an unknown id.
        /// Never sent again by the client: after an unknown outcome <see cref="SvApiException.IsOutcomeUnknown"/> is true.
        /// </remarks>
        public async Task<DeleteSessionResult> DeletePendingSessionAsync(
            int sessionId,
            Action<DeleteSessionResult> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.deletePending", At("sessionId", sessionId), cancellationToken);
                DeleteSessionResult result = Read<DeleteSessionResult>(answer);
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
        /// Update the friendly name of a credit-based session
        /// </summary>
        public async Task<GameSession> UpdateCreditSessionFriendlyNameAsync(
            int sessionId,
            string friendlyName,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.renameCredit", At("sessionId", sessionId, FriendlyNameBody(friendlyName)), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
        private static JObject FriendlyNameBody(string friendlyName)
        {
            var body = new JObject();
            if (friendlyName != null) body["friendlyName"] = friendlyName;
            return body;
        }

        /// <summary>
        /// Update the friendly name of a subscription-based session
        /// </summary>
        public async Task<GameSession> UpdateSubscriptionSessionFriendlyNameAsync(
            int sessionId,
            string friendlyName,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.renameSubscription", At("sessionId", sessionId, FriendlyNameBody(friendlyName)), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));

            if (session.serverType == "Subscription")
                return await UpdateSubscriptionSessionFriendlyNameAsync(session.id, friendlyName, onSuccess, onError, cancellationToken);

            return await UpdateCreditSessionFriendlyNameAsync(session.id, friendlyName, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Update the schedule for a credit-based session
        /// </summary>
        public async Task<GameSession> UpdateCreditSessionScheduleAsync(
            int sessionId,
            DateTime? scheduledStartTime = null,
            DateTime? scheduledEndTime = null,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.rescheduleCredit",
                    At("sessionId", sessionId, ScheduleBody(scheduledStartTime, scheduledEndTime)), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
        /// Update the schedule for a credit session, and with <paramref name="clearEndTime"/> true remove the scheduled end
        /// (sends <c>"scheduledEndTime": null</c>, as the Node SDK can; leaving the end time null on the other overload
        /// leaves it unchanged). Give either <paramref name="scheduledEndTime"/> or <paramref name="clearEndTime"/>, not both.
        /// </summary>
        public async Task<GameSession> UpdateCreditSessionScheduleAsync(
            int sessionId,
            DateTime? scheduledStartTime,
            DateTime? scheduledEndTime,
            bool clearEndTime,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.rescheduleCredit",
                    At("sessionId", sessionId, ScheduleBody(scheduledStartTime, scheduledEndTime, clearEndTime)), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.cancelScheduledCredit", At("sessionId", sessionId, new JObject()), cancellationToken);
                CancelScheduleResult result = Read<CancelScheduleResult>(answer);
                if (result.session != null) result.session.cancelScheduleMessage = result.message;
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.rescheduleSubscription",
                    At("sessionId", sessionId, ScheduleBody(scheduledStartTime, scheduledEndTime)), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
        /// Update the schedule for a subscription session, and with <paramref name="clearEndTime"/> true remove the scheduled end
        /// (sends <c>"scheduledEndTime": null</c>, as the Node SDK can; leaving the end time null on the other overload
        /// leaves it unchanged). Give either <paramref name="scheduledEndTime"/> or <paramref name="clearEndTime"/>, not both.
        /// </summary>
        public async Task<GameSession> UpdateSubscriptionSessionScheduleAsync(
            int sessionId,
            DateTime? scheduledStartTime,
            DateTime? scheduledEndTime,
            bool clearEndTime,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.rescheduleSubscription",
                    At("sessionId", sessionId, ScheduleBody(scheduledStartTime, scheduledEndTime, clearEndTime)), cancellationToken);
                GameSession session = Read<GameSession>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken answer = await SendAsync("sessions.cancelScheduledSubscription", At("sessionId", sessionId, new JObject()), cancellationToken);
                CancelScheduleResult result = Read<CancelScheduleResult>(answer);
                if (result.session != null) result.session.cancelScheduleMessage = result.message;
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));

            if (session.serverType == "Subscription")
                return await UpdateSubscriptionSessionScheduleAsync(session.id, scheduledStartTime, scheduledEndTime, onSuccess, onError, cancellationToken);

            return await UpdateCreditSessionScheduleAsync(session.id, scheduledStartTime, scheduledEndTime, onSuccess, onError, cancellationToken);
        }

        /// <summary>
        /// Cancel a scheduled session, automatically routing based on serverType.
        /// </summary>
        public async Task<GameSession> CancelSessionScheduleAsync(
            GameSession session,
            Action<GameSession> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            if (session == null)
                throw new ArgumentNullException(nameof(session));

            if (session.serverType == "Subscription")
                return await CancelSubscriptionSessionScheduleAsync(session.id, onSuccess, onError, cancellationToken);

            return await CancelCreditSessionScheduleAsync(session.id, onSuccess, onError, cancellationToken);
        }

        #endregion

        #region Waiting for a session

        private const int MaxPollIntervalMs = 10000;
        private const int MaxConsecutivePollFailures = 3;

        /// <summary>
        /// Waits until a session is ready for players and answers it, as the Node SDK's <c>sessions.waitUntilReady</c>: reads
        /// the session (GET /game-sessions/{id}?slim=true) with a growing interval, from <see cref="WaitUntilReadyOptions.IntervalMs"/>
        /// (2 s) up by half each time to 10 s. "Ready" is status Active and, by default, the game's own ready signal
        /// (<see cref="GameSession.ready"/> true); a game with no ready signal is returned once its
        /// <see cref="GameSession.readyDeadlineAt"/> (server up + 300 s) has passed, with ready false. An answer without
        /// readiness fields (an older API) counts Active as ready.
        /// <para><see cref="WaitUntilReadyOptions.WaitForConnection"/> also waits until the session's connection has the host and
        /// port players join on (a claimed pool server running a room-port game learns its port after the claim), and
        /// <see cref="WaitUntilReadyOptions.RequireSecureUrl"/> until it has the <c>wss://</c> url browsers connect to
        /// (<see cref="SessionConnectionInfo.GetBrowserUrl"/>; a game with Browser players turned on).</para>
        /// <para>Throws <see cref="SessionWaitException"/>: <see cref="SessionWaitException.SessionEndedCode"/> as soon as the
        /// session is "Not Active" (see its StopReason), or <see cref="SessionWaitException.WaitTimeoutCode"/> after
        /// <see cref="WaitUntilReadyOptions.TimeoutMs"/> (default five minutes; the message says what was still missing). A
        /// read that fails transiently (no answer, 408, 429, 500, 502, 503, 504, after the client's own retries) is tolerated
        /// twice in a row; any other refusal (such as 404) throws its <see cref="SvApiException"/> at once. A cancelled
        /// <paramref name="cancellationToken"/> throws an <see cref="OperationCanceledException"/> whose InnerException is an
        /// <see cref="SvApiException"/> with code <c>aborted</c>.</para>
        /// <para>The documented way to wait for a session. <c>WaitForServerReady</c> (SplatterVault.MST) keeps its own
        /// defaults: Active only, reads every 5 s, a TimeoutException when the session never became Active in time (an Active
        /// session whose game did not say it is ready is returned as it is when its waitForGameReady is set).</para>
        /// </summary>
        /// <param name="sessionId">The session to wait for.</param>
        /// <param name="options">How long and for what to wait; null for the defaults.</param>
        /// <param name="cancellationToken">Stops waiting, during a read or between reads.</param>
        /// <exception cref="ArgumentOutOfRangeException">TimeoutMs below 1, or IntervalMs outside 250 to 60,000 (nothing is read).</exception>
        public async Task<GameSession> WaitUntilReadyAsync(
            int sessionId,
            WaitUntilReadyOptions options = null,
            CancellationToken cancellationToken = default)
        {
            options = options ?? new WaitUntilReadyOptions();
            int timeoutMs = options.TimeoutMs;
            if (timeoutMs < 1)
                throw new ArgumentOutOfRangeException(nameof(options), timeoutMs, "TimeoutMs must be 1 to 2147483647 ms.");
            int interval = options.IntervalMs;
            if (interval < 250 || interval > 60000)
                throw new ArgumentOutOfRangeException(nameof(options), interval, "IntervalMs must be 250 to 60000 ms.");
            int maxInterval = Math.Max(MaxPollIntervalMs, interval);
            bool requireSecureUrl = options.RequireSecureUrl;
            bool waitForGameReady = options.WaitForGameReady;
            bool waitForConnection = options.WaitForConnection || requireSecureUrl;
            Action<GameSession> onPoll = options.OnPoll;

            DateTimeOffset giveUpAt = Http.Now().AddMilliseconds(timeoutMs);
            GameSession last = null;
            string lastMissing = null;
            int failures = 0;
            while (true)
            {
                JToken answer = null;
                bool read = false;
                try
                {
                    var call = At("id", sessionId);
                    call.Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("slim", "true") };
                    call.Timeout = PollTimeout(giveUpAt - Http.Now());
                    answer = await SendAsync("sessions.get", call, cancellationToken);
                    read = true;
                }
                catch (SvApiException e) when (!e.Is(SvApiException.AbortedCode))
                {
                    // A transient failure (after the client's own retries) is tolerated a couple of times; anything else is real.
                    if (!e.IsTransient || ++failures >= MaxConsecutivePollFailures || Http.Now() >= giveUpAt) throw;
                }

                if (read)
                {
                    failures = 0;
                    GameSession session = Read<GameSession>(answer);
                    if (session == null)
                        throw new SvApiException(200, SvApiException.InvalidResponseCode,
                            "API Error: the API answered no session " + Id(sessionId) + ".");
                    last = session;
                    onPoll?.Invoke(session);
                    if (session.status == "Not Active")
                    {
                        string reason = string.IsNullOrEmpty(session.stopReason) ? "" : " (stop reason: " + session.stopReason + ")";
                        throw new SessionWaitException(SessionWaitException.SessionEndedCode, sessionId, session,
                            "session " + Id(sessionId) + " ended before it was ready" + reason);
                    }
                    lastMissing = StillWaitingFor(session, answer, waitForGameReady, waitForConnection, requireSecureUrl, Http.Now());
                    if (lastMissing == null) return session;
                }

                TimeSpan left = giveUpAt - Http.Now();
                if (left <= TimeSpan.Zero)
                {
                    string detail = last != null && last.status == "Active" && lastMissing != null ? ", " + lastMissing : "";
                    string state = last != null ? " (last status: " + (last.status ?? "null") + detail + ")" : "";
                    throw new SessionWaitException(SessionWaitException.WaitTimeoutCode, sessionId, last,
                        "session " + Id(sessionId) + " was not ready within " + Id(timeoutMs) + " ms" + state);
                }
                TimeSpan wait = TimeSpan.FromMilliseconds(interval);
                try
                {
                    await Http.DelayAsync(wait < left ? wait : left, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw WaitCancelled(sessionId, cancellationToken);
                }
                // JavaScript's Math.round (half up), as Node.
                interval = (int)Math.Min(Math.Floor(interval * 1.5 + 0.5), maxInterval);
            }
        }

        /// <summary>One read's timeout: the client's own, or what is left of the wait when that is shorter (at least 1 ms).</summary>
        private TimeSpan PollTimeout(TimeSpan remaining)
        {
            TimeSpan timeout = remaining < Http.DefaultTimeout ? remaining : Http.DefaultTimeout;
            return timeout < TimeSpan.FromMilliseconds(1) ? TimeSpan.FromMilliseconds(1) : timeout;
        }

        /// <summary>What the session still lacks to be handed to players; null when nothing (it is ready).</summary>
        private static string StillWaitingFor(GameSession session, JToken answer, bool waitForGameReady, bool waitForConnection,
            bool requireSecureUrl, DateTimeOffset now)
        {
            if (session.status != "Active") return "not Active yet";
            if (waitForGameReady && !GameReady(session, answer, now)) return "game not ready yet";
            SessionConnectionInfo connection = session.connection;
            if (waitForConnection && (connection == null || connection.host == null || !connection.primaryPort.HasValue))
                return "no connection port yet";
            if (requireSecureUrl && (connection == null || connection.GetBrowserUrl() == null))
                return "no wss:// url yet: is Browser players (secure WebSockets) turned on for this game?";
            return null;
        }

        /// <summary>The game said ready, or the answer has no readiness field (an older API), or its ready deadline passed.</summary>
        private static bool GameReady(GameSession session, JToken answer, DateTimeOffset now)
        {
            if (session.ready == true) return true;
            // Node's "ready === undefined": the field is absent. A "ready": null is not that, and waits for the deadline.
            if (!(answer is JObject fields) || !fields.ContainsKey("ready")) return true;
            DateTime? deadline = session.GetReadyDeadlineAt();
            return deadline.HasValue && now.UtcDateTime >= deadline.Value;
        }

        /// <summary>The cancellation of a wait between two reads, as the sender reports one during a read.</summary>
        private static OperationCanceledException WaitCancelled(int sessionId, CancellationToken cancellationToken)
        {
            SvServerOperation op = SvServerOperations.Get("sessions.get");
            var inner = new SvApiException(0, SvApiException.AbortedCode, "The call was cancelled by its CancellationToken.")
            {
                OperationId = op.Id,
                Method = op.Method,
                Path = SvServerHttp.FillPath(op.Path, new Dictionary<string, string> { ["id"] = Id(sessionId) })
            };
            return new OperationCanceledException("The SplatterVault call was cancelled.", inner, cancellationToken);
        }

        #endregion

        #region Server Pools

        /// <summary>
        /// Your server pools, newest first (GET /server-pools, the Node SDK's <c>serverPools.list</c>): with an organization
        /// key (which needs org:view_pools) its organization's pools; with a person's key their personal pools, or one of
        /// their organizations' with <paramref name="organizationId"/>. Each pool's game (<c>gameTypeConfigId</c>),
        /// <c>region</c> (a region code, or an area id such as "us-east": its servers run in that area's regions),
        /// <c>status</c> (only an "active" pool can be claimed from) and <c>autoClaim</c> (a session create for that game,
        /// size and region or area takes a warm server from it by itself). To claim for players, rank the regions with
        /// <see cref="GetNearestRegionsAsync"/> and, best region first, take a pool in that region or a pool whose area is
        /// that region's area. A claimed session's region says where its server runs.
        /// </summary>
        /// <param name="organizationId">For a person's key: one of your organizations. An organization key reads its own (another organization's id is 403).</param>
        /// <param name="onSuccess">Optional callback with the pools.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<List<ServerPool>> ListServerPoolsAsync(
            int? organizationId = null,
            Action<List<ServerPool>> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                List<ServerPool> pools = Read<List<ServerPool>>(await SendAsync("serverPools.list", KeyOrgCall(organizationId), cancellationToken))
                    ?? new List<ServerPool>();
                onSuccess?.Invoke(pools);
                return pools;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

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
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a claim already sent may still happen.</param>
        public async Task<PoolClaimResponse> ClaimPoolServerAsync(
            int poolId,
            ClaimPoolServerRequest request = null,
            Action<PoolClaimResponse> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                JToken body = request == null ? new JObject() : Body(request);
                JToken answer = await SendAsync("serverPools.claim", At("id", poolId, body), cancellationToken);
                PoolClaimResponse result = Read<PoolClaimResponse>(answer);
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
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<RegionAreasResponse> GetRegionAreasAsync(
            string gameKey = null,
            bool forPools = false,
            Action<RegionAreasResponse> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                // Refuses a blank gameKey before anything is sent, as before (the sender builds the query itself).
                RegionAreasRequest.Path(gameKey, forPools);
                var call = new SvServerCall
                {
                    Query = new List<KeyValuePair<string, string>>
                    {
                        new KeyValuePair<string, string>("gameKey", gameKey),
                        new KeyValuePair<string, string>("for", forPools ? "pools" : null)
                    },
                    WithKey = RegionAreasRequest.SendsApiKey(gameKey, forPools)
                };
                JToken answer = await SendAsync("regions.areas", call, cancellationToken);
                RegionAreasResponse result = Read<RegionAreasResponse>(answer) ?? new RegionAreasResponse();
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

        /// <summary>The most player addresses <see cref="GetNearestRegionsAsync"/> (and a session create's playerIps) takes.</summary>
        public const int MaxPlayerIps = 32;

        /// <summary>
        /// Ranks the regions for a group of players, best first (POST /regions/nearest, the Node SDK's <c>regions.nearest</c>),
        /// by the rule of a session's region "AUTO": the smallest mean distance to the players (by GeoIP), ties broken by the
        /// distance to the farthest one. Send the players' public addresses as your server sees them (IPv4 or IPv6, at most
        /// <see cref="MaxPlayerIps"/>; used to rank, never stored); null (or an empty list): ranked from your server's own
        /// address. <see cref="NearestRegionsAnswer.basis"/> says which, and <see cref="NearestRegionsAnswer.playersLocated"/>
        /// how many were placed.
        /// <para>Use it to pick the pool to claim from (<see cref="ListServerPoolsAsync"/>, by region). To start a session,
        /// region "AUTO" with playerIps does the same ranking for you (and also skips regions that do not sell your server
        /// size, so treat the first region here as a preference).</para>
        /// <para>A public route: sent WITHOUT your API key. Rate limited to 120 requests a minute per calling address (429
        /// then, with RetryAfter; the client sends it again like any read when the wait is 10 s or less).</para>
        /// </summary>
        /// <param name="playerIps">0 to 32 addresses, or null.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        /// <exception cref="ArgumentException">More than 32 addresses, or a null one (nothing is sent).</exception>
        public async Task<NearestRegionsAnswer> GetNearestRegionsAsync(
            IList<string> playerIps = null,
            Action<NearestRegionsAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var body = new JObject();
                if (playerIps != null)
                {
                    if (playerIps.Count > MaxPlayerIps)
                        throw new ArgumentOutOfRangeException(nameof(playerIps), playerIps.Count,
                            "playerIps holds at most " + Id(MaxPlayerIps) + " addresses (got " + Id(playerIps.Count) + ")");
                    var list = new JArray();
                    foreach (string ip in playerIps)
                    {
                        if (ip == null) throw new ArgumentException("playerIps must hold IP address strings, not null", nameof(playerIps));
                        list.Add(ip);
                    }
                    body["playerIps"] = list;
                }
                NearestRegionsAnswer result = Read<NearestRegionsAnswer>(await SendAsync("regions.nearest", Call(body), cancellationToken))
                    ?? new NearestRegionsAnswer();
                if (result.regions == null)
                    result.regions = new List<NearestRegion>();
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
        /// Typical time from starting a session to the game being ready, per region, for one game (GET /regions/ready-times,
        /// the Node SDK's <c>regions.readyTimes</c>): show it next to each region in a picker. Name the game by
        /// <see cref="ReadyTimesGame.gameTypeConfigId"/> or <see cref="ReadyTimesGame.gameKey"/>. Each region has medians over
        /// the last <see cref="ReadyTimesAnswer.windowDays"/> days of the game's sessions (null while
        /// <see cref="RegionReadyTime.enoughData"/> is false), and <see cref="RegionReadyTime.serverWaitingNow"/>: a server
        /// your next session there would start on is already running and free (<see cref="ReadyTimesGame.live"/> false skips
        /// that check, for a session that starts later). A region that is not DigitalOcean's (the Latin America cities) with
        /// too little data carries <see cref="RegionReadyTime.estimatedSeconds"/> instead: a typical figure, not a measurement.
        /// <para>Sent with your API key. The game must be one your key may start sessions on (else 404). Never cached; rate
        /// limited to 60 requests a minute per caller.</para>
        /// </summary>
        /// <param name="game">The game, and optionally the organization, the server size and live.</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        /// <exception cref="ArgumentException">No game named, an empty gameKey, or an id below 1 (nothing is sent).</exception>
        public async Task<ReadyTimesAnswer> GetReadyTimesAsync(
            ReadyTimesGame game,
            Action<ReadyTimesAnswer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = new SvServerCall { Query = ReadyTimesQuery(game) };
                ReadyTimesAnswer result = Read<ReadyTimesAnswer>(await SendAsync("regions.readyTimes", call, cancellationToken))
                    ?? new ReadyTimesAnswer();
                if (result.regions == null)
                    result.regions = new List<RegionReadyTime>();
                onSuccess?.Invoke(result);
                return result;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>The query of <see cref="GetReadyTimesAsync"/>, in Node's order; refuses what Node refuses (before sending).</summary>
        private static List<KeyValuePair<string, string>> ReadyTimesQuery(ReadyTimesGame game)
        {
            if (game == null)
                throw new ArgumentNullException(nameof(game), "Name the game: gameKey or gameTypeConfigId.");
            if (game.gameKey == null && !game.gameTypeConfigId.HasValue)
                throw new ArgumentException("Name the game: gameKey or gameTypeConfigId.", nameof(game));
            if (game.gameKey != null && game.gameKey.Trim().Length == 0)
                throw new ArgumentException("gameKey must be your game's key (not empty).", nameof(game));
            return new List<KeyValuePair<string, string>>
            {
                new KeyValuePair<string, string>("gameTypeConfigId", PositiveId(game.gameTypeConfigId, "gameTypeConfigId")),
                new KeyValuePair<string, string>("gameKey", game.gameKey),
                new KeyValuePair<string, string>("organizationId", PositiveId(game.organizationId, "organizationId")),
                new KeyValuePair<string, string>("serverSizeId", PositiveId(game.serverSizeId, "serverSizeId")),
                new KeyValuePair<string, string>("live", game.live.HasValue ? (game.live.Value ? "true" : "false") : null)
            };
        }

        /// <summary>The id as query text, null when not given; throws when it is not a positive number.</summary>
        private static string PositiveId(int? value, string name)
        {
            if (!value.HasValue) return null;
            if (value.Value < 1) throw new ArgumentException(name + " must be a positive integer", name);
            return Id(value.Value);
        }

        /// <summary>
        /// Place players' IP addresses in region areas (POST /regions/player-areas, sent with the API key), to queue
        /// them by area. For a server or matchmaker with an org key, never a game build: the key must not ship in a
        /// client. Answers one entry per address, in request order; an address that cannot be placed has
        /// <c>located</c> false, the first listed area (us-east when none) and null region and country. <c>vpn</c> is
        /// true when the address's network is on SplatterVault's list of VPN providers, hosting and cloud networks and
        /// some Tor networks, whatever <c>located</c> says. It is a hint, not proof (some home and business connections
        /// answer true; false only means not on the list or not checkable; the list may change): do not block or kick a
        /// player on it alone. A player on a VPN is placed by the VPN's exit, so their area may not be where they are.
        /// Send each player's own address, never a proxy's, relay's or load balancer's: those answer true, in the
        /// proxy's area. False from an older API.
        /// Rate limited to 500 requests a minute per caller (your key's organization, or your account), from any
        /// address: one call per player caps a matchmaker at about 8 lookups a second, so batch up to 100 addresses in
        /// one call.
        /// </summary>
        /// <param name="playerIps">1 to 100 addresses (never stored).</param>
        /// <param name="areas">Optional 1 to 8 area ids (one per <see cref="RegionArea.All"/> entry) to choose from; null for all areas (latam only while one of its cities is switched on).</param>
        /// <param name="onSuccess">Optional callback with the answer.</param>
        /// <param name="onError">Optional callback with the error message (the exception is still thrown).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        /// <exception cref="ArgumentException">The input is outside those limits (nothing is sent).</exception>
        public async Task<PlayerAreasResponse> GetPlayerAreasAsync(
            IList<string> playerIps,
            IList<string> areas = null,
            Action<PlayerAreasResponse> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                PlayerAreasRequest.Validate(playerIps, areas);
                JToken answer = await SendAsync("regions.playerAreas", Call(SvJson.Parse(PlayerAreasRequest.ToJson(playerIps, areas))), cancellationToken);
                PlayerAreasResponse result = Read<PlayerAreasResponse>(answer) ?? new PlayerAreasResponse();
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                PlayerAreasResponse answer = await GetPlayerAreasAsync(new[] { playerIp }, areas, cancellationToken: cancellationToken);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                CreditBalance balance = Read<CreditBalance>(await SendAsync("billing.getCredits", null, cancellationToken));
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
        /// Get detailed credit statistics of organization <paramref name="organizationId"/> (GET /credits/stats?organizationId=,
        /// as the Node SDK's <c>billing.getCreditStats({ organizationId })</c>).
        /// </summary>
        public async Task<CreditStats> GetCreditStatsAsync(
            int organizationId,
            Action<CreditStats> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = new SvServerCall { Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("organizationId", Id(organizationId)) } };
                CreditStats stats = Read<CreditStats>(await SendAsync("billing.getCreditStats", call, cancellationToken));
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
        /// Get detailed credit statistics
        /// </summary>
        public async Task<CreditStats> GetCreditStatsAsync(
            Action<CreditStats> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                CreditStats stats = Read<CreditStats>(await SendAsync("billing.getCreditStats", null, cancellationToken));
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
        /// The subscription answer: <c>current</c> and <c>all</c> read as before, <c>history</c> and <c>invoices</c> taken from the
        /// answer as sent (read with <see cref="SvJson"/>), so an ISO date in them stays the text the API sent instead of
        /// becoming a DateTime.
        /// </summary>
        private static SubscriptionDetails ReadSubscription(JToken answer)
        {
            SubscriptionDetails details = Read<SubscriptionDetails>(answer);
            if (details != null && answer is JObject raw)
            {
                details.history = raw["history"] is JArray history ? (JArray)history.DeepClone() : null;
                details.invoices = raw["invoices"] is JArray invoices ? (JArray)invoices.DeepClone() : null;
            }
            return details;
        }

        /// <summary>
        /// Get current subscription details (returns wrapper with current, all subscriptions)
        /// </summary>
        public async Task<SubscriptionDetails> GetSubscriptionAsync(
            Action<SubscriptionDetails> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                SubscriptionDetails details = ReadSubscription(await SendAsync("billing.getSubscriptions", null, cancellationToken));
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
        /// Get current subscription details, with <paramref name="includeStripeHistory"/> true also the Stripe <c>history</c> and <c>invoices</c> arrays (read as JArray)
        /// (GET /subscriptions?includeStripeHistory=true, as the Node SDK's <c>billing.getSubscriptions</c>).
        /// </summary>
        public async Task<SubscriptionDetails> GetSubscriptionAsync(
            bool includeStripeHistory,
            Action<SubscriptionDetails> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var call = new SvServerCall();
                if (includeStripeHistory)
                    call.Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("includeStripeHistory", "true") };
                SubscriptionDetails details = ReadSubscription(await SendAsync("billing.getSubscriptions", call, cancellationToken));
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                UsageStats stats = Read<UsageStats>(await SendAsync("billing.getUsage", null, cancellationToken));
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
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<OrgCreditStats> GetOrgCreditBalanceAsync(
            int? orgId = null,
            Action<OrgCreditStats> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                int? resolved = orgId ?? organizationId;
                JToken answer;
                if (resolved.HasValue)
                    answer = await SendAsync("billing.getOrgCredits", At("orgId", resolved.Value), cancellationToken);
                else if (isOrgKey)
                    answer = await SendAsync("billing.getKeyOrgCredits", null, cancellationToken);
                else
                    throw new InvalidOperationException(
                        "Organization ID required. Use CreateAsync() to auto-resolve, set OrganizationId, or pass orgId explicitly.");
                OrgCreditStats stats = Read<OrgCreditStats>(answer);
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
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<OrgSubscriptionInfo> GetOrgSubscriptionAsync(
            int? orgId = null,
            Action<OrgSubscriptionInfo> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                int? resolved = orgId ?? organizationId;
                JToken answer;
                if (resolved.HasValue)
                    answer = await SendAsync("billing.getOrgSubscription", At("orgId", resolved.Value), cancellationToken);
                else if (isOrgKey)
                    answer = await SendAsync("billing.getKeyOrgSubscriptions", null, cancellationToken);
                else
                    throw new InvalidOperationException(
                        "Organization ID required. Use CreateAsync() to auto-resolve, set OrganizationId, or pass orgId explicitly.");
                OrgSubscriptionInfo info = ParseOrgSubscriptionInfo(answer);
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
        /// The credits of the organization the API key belongs to (GET /org/credits, the Node SDK's
        /// <c>billing.getOrgCredits</c>), always by the key: <see cref="GetOrgCreditBalanceAsync"/> goes by organization id
        /// once one is known. <paramref name="organizationId"/> is for a person's key: which of their organizations.
        /// </summary>
        public async Task<OrgCreditStats> GetKeyOrgCreditsAsync(
            int? organizationId = null,
            Action<OrgCreditStats> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                OrgCreditStats stats = Read<OrgCreditStats>(await SendAsync("billing.getKeyOrgCredits", KeyOrgCall(organizationId), cancellationToken));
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
        /// Every subscription of the organization the API key belongs to, newest first (GET /org/subscription, the Node
        /// SDK's <c>billing.getOrgSubscriptions</c>), always by the key. <paramref name="organizationId"/> is for a person's key.
        /// </summary>
        public async Task<List<Subscription>> GetKeyOrgSubscriptionsAsync(
            int? organizationId = null,
            Action<List<Subscription>> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                List<Subscription> all = Read<List<Subscription>>(await SendAsync("billing.getKeyOrgSubscriptions", KeyOrgCall(organizationId), cancellationToken))
                    ?? new List<Subscription>();
                onSuccess?.Invoke(all);
                return all;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        private static SvServerCall KeyOrgCall(int? organizationId)
        {
            var call = new SvServerCall();
            if (organizationId.HasValue)
                call.Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("organizationId", Id(organizationId.Value)) };
            return call;
        }

        /// <summary>
        /// GET /organizations/{id}/subscription answers { current, all }, but GET /org/subscription answers the bare
        /// list (newest first). Read either, and pick current the way the server does: the first active one, else
        /// the newest.
        /// </summary>
        private static OrgSubscriptionInfo ParseOrgSubscriptionInfo(JToken answer)
        {
            if (answer == null || answer.Type != JTokenType.Array)
                return Read<OrgSubscriptionInfo>(answer);

            List<Subscription> all = Read<List<Subscription>>(answer) ?? new List<Subscription>();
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
        /// <param name="gameKey">Game config key (e.g., "sys_1774636058786_30e0fc4d"); URL-escaped. Null or empty is refused (nothing sent).</param>
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<List<StructuredLaunchArg>> GetConfigurableArgsAsync(
            string gameKey,
            Action<List<StructuredLaunchArg>> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                if (string.IsNullOrEmpty(gameKey))
                    throw new ArgumentException("gameKey is required", nameof(gameKey));
                JToken answer = await SendAsync("games.getConfigurableArgs", At("id", gameKey), cancellationToken);
                List<StructuredLaunchArg> args = Read<List<StructuredLaunchArg>>(answer) ?? new List<StructuredLaunchArg>();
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

        #region Player tokens

        /// <summary>
        /// Verifies a player's token offline and answers its claims, as the Node SDK's <c>sv.verifyPlayerToken</c>:
        /// Ed25519, against GET /player-auth/keys of this client's base URL (fetched over this client's transport, WITHOUT
        /// the API key, and kept as long as the answer's Cache-Control allows). One <see cref="PlayerTokenVerifier"/> per
        /// client, made on the first call, so every call shares its key cache. <c>claims.Sub</c> is the player's id.
        /// Throws <see cref="PlayerTokenException"/>: token_invalid (its <c>Reason</c> says which check, such as
        /// "audience" for another game's token), token_expired or keys_unavailable. Key-free: compiled in every build.
        /// </summary>
        /// <param name="token">The token the player's client sent.</param>
        /// <param name="gameId">The game whose tokens to accept.</param>
        /// <param name="cancellationToken">Stops waiting for the key fetch.</param>
        public Task<PlayerTokenClaims> VerifyPlayerTokenAsync(string token, int gameId, CancellationToken cancellationToken = default)
        {
            return Verifier().VerifyAsync(token, gameId, cancellationToken);
        }

        /// <summary>
        /// Verifies a player's token for one of <paramref name="gameIds"/> (see
        /// <see cref="VerifyPlayerTokenAsync(string, int, CancellationToken)"/>). Name at least one game: null or none
        /// throws ArgumentException, as the client's verifier has no game of its own.
        /// </summary>
        /// <param name="token">The token the player's client sent.</param>
        /// <param name="gameIds">The games whose tokens to accept.</param>
        /// <param name="cancellationToken">Stops waiting for the key fetch.</param>
        public Task<PlayerTokenClaims> VerifyPlayerTokenAsync(string token, IReadOnlyList<int> gameIds = null, CancellationToken cancellationToken = default)
        {
            return Verifier().VerifyAsync(token, gameIds, cancellationToken);
        }

        /// <summary>This client's verifier, made once (Node's <c>this.#verifier ??= new PlayerTokenVerifier(...)</c>).</summary>
        private PlayerTokenVerifier Verifier()
        {
            lock (_verifierGate)
            {
                if (_verifier == null)
                    _verifier = new PlayerTokenVerifier(new PlayerTokenVerifierOptions
                    {
                        BaseUrl = Http.BaseUrl,
                        Transport = Http.Transport,
                        DangerouslyAllowInsecureHttp = _insecureHttp
                    });
                return _verifier;
            }
        }

        #endregion

#if UNITY_SERVER || UNITY_EDITOR || SPLATTERVAULT_STUDIO
        // The studio calls (spec goal 5): compiled only in server builds (UNITY_SERVER), the editor, or with the
        // SPLATTERVAULT_STUDIO define that a studio sets for a backend or tool built otherwise. They need an organization
        // key, which must never ship in a game client or sit on a match room. Their request and answer models stay in every
        // build: plain data, no key.

        #region Studio players

        private StudioPlayersClient _studioPlayers;

        /// <summary>
        /// Studio player sign-in from your backend (the Node SDK's <c>sv.players</c>): sign players in with your own ids,
        /// import players, erase players. One object per client. Server builds, the editor and SPLATTERVAULT_STUDIO only.
        /// </summary>
        public StudioPlayersClient StudioPlayers
        {
            get { return LazyInitializer.EnsureInitialized(ref _studioPlayers, () => new StudioPlayersClient(this)); }
        }

        private StudioVoiceClient _studioVoice;

        /// <summary>
        /// Voice chat from your backend (the Node SDK's <c>sv.voice</c>): grant voice keys to a live session's players, then
        /// mute, unmute, kick, revoke or change them. One object per client. Server builds, the editor and SPLATTERVAULT_STUDIO only.
        /// </summary>
        public StudioVoiceClient StudioVoice
        {
            get { return LazyInitializer.EnsureInitialized(ref _studioVoice, () => new StudioVoiceClient(this)); }
        }

        private StudioDataClient _studioData;

        /// <summary>
        /// Player data from your backend (the Node SDK's <c>sv.playerData</c>): each player's stores and the game's own data,
        /// with versions for safe concurrent changes. One object per client. Server builds, the editor and SPLATTERVAULT_STUDIO only.
        /// </summary>
        public StudioDataClient StudioData
        {
            get { return LazyInitializer.EnsureInitialized(ref _studioData, () => new StudioDataClient(this)); }
        }

        private StudioStoreClient _studioStore;

        /// <summary>
        /// Your organization's store from your backend (the Node SDK's <c>sv.store</c>): currencies and items, players' holdings, and
        /// server-side grants, consumes, purchases and reversals, each applied once per Idempotency-Key. One object per client.
        /// Server builds, the editor and SPLATTERVAULT_STUDIO only.
        /// </summary>
        public StudioStoreClient StudioStore
        {
            get { return LazyInitializer.EnsureInitialized(ref _studioStore, () => new StudioStoreClient(this)); }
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
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError).</param>
        public async Task<PlayerConnectStart> StartPlayerConnectAsync(
            int gameId,
            string playerId,
            string playerDisplayName,
            string redirectUri,
            string state,
            int? suggestedMonthlyLimit = null,
            Action<PlayerConnectStart> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                string json = PlayerServersRequest.ConnectJson(gameId, playerId, playerDisplayName, redirectUri, state, suggestedMonthlyLimit);
                JToken answer = await SendAsync("playerServers.connect.start", Call(SvJson.Parse(json)), cancellationToken);
                PlayerConnectStart result = Read<PlayerConnectStart>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                string json = PlayerServersRequest.ExchangeJson(code, redirectUri);
                JToken answer = await SendAsync("playerServers.connect.exchange", Call(SvJson.Parse(json)), cancellationToken);
                PlayerConnection result = Read<PlayerConnection>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                // The same checks as before, before anything is sent (the sender builds the path itself).
                PlayerServersRequest.ConnectionPath(playerId, gameId);
                JToken answer = await SendAsync("playerServers.connection", ForPlayer(playerId, gameId), cancellationToken);
                PlayerConnection result = Read<PlayerConnection>(answer);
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
        /// <param name="cancellationToken">Stops waiting (throws OperationCanceledException, after onError); a start already sent may still happen.</param>
        public async Task<StartedPlayerServer> StartPlayerServerAsync(
            string playerId,
            int gameId,
            int serverSizeId,
            string friendlyName = null,
            IDictionary<string, string> launchArgs = null,
            int? idleTimeoutMinutes = null,
            string requestedArea = null,
            Action<StartedPlayerServer> onSuccess = null,
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                string json = PlayerServersRequest.StartJson(gameId, serverSizeId, requestedArea, friendlyName, launchArgs, idleTimeoutMinutes);
                PlayerServersRequest.ServersPath(playerId); // the playerId check, as before
                var call = ForPlayer(playerId, null);
                call.Body = SvJson.Parse(json);
                JToken answer = await SendAsync("playerServers.start", call, cancellationToken);
                StartedPlayerServer result = Read<StartedPlayerServer>(answer);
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                PlayerServersRequest.ListPath(playerId, gameId); // the same checks as before
                JToken answer = await SendAsync("playerServers.list", ForPlayer(playerId, gameId), cancellationToken);
                List<PlayerServerSummary> result = Read<List<PlayerServerSummary>>(answer) ?? new List<PlayerServerSummary>();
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
            Action<string> onError = null,
            CancellationToken cancellationToken = default)
        {
            try
            {
                PlayerServersRequest.StopPath(playerId, sessionId); // the same checks as before
                var call = ForPlayer(playerId, null);
                call.Path["sessionId"] = Id(sessionId);
                call.Body = new JObject();
                JToken answer = await SendAsync("playerServers.stop", call, cancellationToken);
                StopPlayerServerResult result = Read<StopPlayerServerResult>(answer);
                onSuccess?.Invoke(result);
                return result;
            }
            catch (Exception ex)
            {
                onError?.Invoke(ex.Message);
                throw;
            }
        }

        /// <summary>A call on <c>/studio/players/{playerId}</c>, with <c>?gameId=</c> when <paramref name="gameId"/> has a value.</summary>
        private static SvServerCall ForPlayer(string playerId, int? gameId)
        {
            var call = At("playerId", playerId);
            if (gameId.HasValue)
                call.Query = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("gameId", Id(gameId.Value)) };
            return call;
        }

        #endregion
#endif

        #region Sending

        /// <summary>
        /// Sends operation <paramref name="operationId"/> (see <see cref="SendAsync(SvServerOperation, SvServerCall, CancellationToken)"/>).
        /// The studio sub-clients send through it too, so their errors read as every other call's ("API Error: ...").
        /// </summary>
        internal Task<JToken> SendAsync(string operationId, SvServerCall call, CancellationToken cancellationToken)
        {
            return SendAsync(SvServerOperations.Get(operationId), call, cancellationToken);
        }

        /// <summary>
        /// Sends <paramref name="op"/> through the sender and hands back the answer's JSON (null for no content). Its errors
        /// come back as before: an <see cref="SvApiException"/> whose message starts "API Error: " (<see cref="ApiFailure.FromSender"/>).
        /// </summary>
        private async Task<JToken> SendAsync(SvServerOperation op, SvServerCall call, CancellationToken cancellationToken)
        {
            try
            {
                return await Http.SendAsync(op, call, cancellationToken);
            }
            catch (SvApiException e)
            {
                throw ApiFailure.FromSender(e);
            }
        }

        /// <summary>
        /// The request to send: for an org key with a known organization and none on the request, a copy with the
        /// organization id added (the caller's request is never changed).
        /// </summary>
        private CreateSessionRequest WithOrganization(CreateSessionRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!(isOrgKey && organizationId.HasValue && !request.organizationId.HasValue))
                return request;
            CreateSessionRequest copy = request.Copy();
            copy.organizationId = organizationId.Value;
            return copy;
        }

        private static SvServerCall Call(JToken body)
        {
            return new SvServerCall { Body = body };
        }

        /// <summary>A call on the path value <paramref name="name"/> (escaped by the sender; a missing one is refused before sending).</summary>
        internal static SvServerCall At(string name, string value, JToken body = null)
        {
            return new SvServerCall { Path = new Dictionary<string, string> { [name] = value }, Body = body };
        }

        private static SvServerCall At(string name, int value, JToken body = null)
        {
            return At(name, Id(value), body);
        }

        private static string Id(int value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The body of a schedule change: only the times given, in UTC ISO 8601 ("o"), as before.</summary>
        private static JObject ScheduleBody(DateTime? scheduledStartTime, DateTime? scheduledEndTime, bool clearEndTime = false)
        {
            var body = new JObject();
            if (clearEndTime && scheduledEndTime.HasValue)
                throw new ArgumentException("Give a scheduledEndTime or clearEndTime, not both.", nameof(clearEndTime));
            if (scheduledStartTime.HasValue)
                body["scheduledStartTime"] = scheduledStartTime.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            if (scheduledEndTime.HasValue)
                body["scheduledEndTime"] = scheduledEndTime.Value.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            else if (clearEndTime)
                body["scheduledEndTime"] = JValue.CreateNull();
            return body;
        }

        /// <summary>
        /// A model as a request body for the studio calls: written with the SDK's own serializer (<see cref="SplatterVault.Core.SvJson"/>),
        /// so a game's <c>JsonConvert.DefaultSettings</c> cannot change the wire format and date-like strings stay as given.
        /// </summary>
        internal static JToken StudioBody(object model)
        {
            return JToken.FromObject(model, SplatterVault.Core.SvJson.Serializer);
        }

        /// <summary>
        /// An answer as <typeparamref name="T"/> for the studio calls: read with <see cref="SplatterVault.Core.SvJson"/> (dates stay
        /// strings, also inside values), so what the API sent is what a later write sends back.
        /// </summary>
        internal static T StudioRead<T>(JToken answer)
        {
            return SplatterVault.Core.SvJson.ToObject<T>(answer);
        }

        /// <summary>
        /// A model as a request body, written exactly as before (Json.NET with <see cref="SerializerSettings"/>), by a serializer
        /// of its own: a game's <c>JsonConvert.DefaultSettings</c> cannot change it.
        /// </summary>
        internal static JToken Body(object model)
        {
            JsonSerializer serializer = LegacySerializer();
            var text = new System.IO.StringWriter(new System.Text.StringBuilder(256), CultureInfo.InvariantCulture);
            using (var writer = new JsonTextWriter(text))
            {
                writer.Formatting = serializer.Formatting;
                serializer.Serialize(writer, model, null);
            }
            return SvJson.Parse(text.ToString());
        }

        /// <summary>
        /// Shared serializer settings for consistent JSON handling. Only ever used through <see cref="LegacySerializer"/>
        /// (<c>JsonSerializer.Create</c>, never <c>JsonConvert</c>), so <c>JsonConvert.DefaultSettings</c> never adds to them.
        /// </summary>
        private static readonly JsonSerializerSettings SerializerSettings = new JsonSerializerSettings
        {
            NullValueHandling = NullValueHandling.Ignore,
            FloatParseHandling = FloatParseHandling.Double,
            // Stated, not left to defaults: a $type in an answer never picks the type that is made.
            TypeNameHandling = TypeNameHandling.None,
            MetadataPropertyHandling = MetadataPropertyHandling.Ignore,
            // What JsonConvert.DeserializeObject set: text after the value is an error.
            CheckAdditionalContent = true
        };

        /// <summary>
        /// A new serializer with <see cref="SerializerSettings"/> only (<c>JsonSerializer.Create</c> ignores
        /// <c>JsonConvert.DefaultSettings</c>): the legacy calls' bodies, answers and error answers.
        /// </summary>
        internal static JsonSerializer LegacySerializer()
        {
            return JsonSerializer.Create(SerializerSettings);
        }

        /// <summary>
        /// The answer as <typeparamref name="T"/>, read exactly as before: from its JSON text with
        /// <see cref="SerializerSettings"/> (so values inside object-typed fields come out as they did), by a serializer of its
        /// own (<see cref="LegacySerializer"/>). No content reads as the default.
        /// </summary>
        internal static T Read<T>(JToken answer)
        {
            return answer == null ? default(T) : LegacyRead<T>(SvJson.Serialize(answer));
        }

        /// <summary>JSON text as <typeparamref name="T"/> with <see cref="LegacySerializer"/> (as JsonConvert.DeserializeObject did with <see cref="SerializerSettings"/>).</summary>
        internal static T LegacyRead<T>(string json)
        {
            using (var reader = new JsonTextReader(new System.IO.StringReader(json)))
                return (T)LegacySerializer().Deserialize(reader, typeof(T));
        }

        #endregion
    }
}
