using SplatterVault.Core;
using SplatterVault.Players.Unity;

namespace SplatterVault
{
    public partial class SplatterVaultClient
    {
        /// <summary>
        /// The transport of a client whose options name none: UnityWebRequest (redirects never followed, the timeout of each
        /// send set). In a WebGL build the client is still made, as before, and each call fails at once (one send, no wait
        /// to send again): browsers block the SplatterVault API (CORS).
        /// </summary>
        static partial void UseDefaultTransport(SvClientOptions settings)
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            UseUnsupportedPlatform(settings,
                "WebGL builds cannot call the SplatterVault API: browsers block it (CORS). Use this client in a server build.");
#else
            settings.Transport = new UnityWebRequestTransport();
#endif
        }
    }
}
