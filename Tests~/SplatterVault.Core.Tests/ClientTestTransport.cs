using System;
using System.Threading;
using SplatterVault.Core;

namespace SplatterVault
{
    /// <summary>
    /// The test project's default transport for clients whose options name none (the Unity package's is UnityWebRequest, in
    /// Runtime/SplatterVaultClient.Unity.cs, which the tests do not compile).
    /// </summary>
    public partial class SplatterVaultClient
    {
        private static readonly AsyncLocal<Action<SvClientOptions>> TestDefault = new AsyncLocal<Action<SvClientOptions>>();

        /// <summary>Makes <paramref name="transport"/> the default transport of clients made later on this async flow.</summary>
        internal static void UseTestTransport(ISvHttpTransport transport)
        {
            UseTestDefault(settings => settings.Transport = transport);
        }

        /// <summary>Sets up the default of clients made later on this async flow, as a platform's part of the class does.</summary>
        internal static void UseTestDefault(Action<SvClientOptions> setup)
        {
            TestDefault.Value = setup;
        }

        static partial void UseDefaultTransport(SvClientOptions settings)
        {
            TestDefault.Value?.Invoke(settings);
        }
    }
}
