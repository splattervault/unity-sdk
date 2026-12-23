using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json.Linq;
using SplatterVault.Core;

namespace SplatterVault.Core.Tests
{
    /// <summary>
    /// The Voice Server sample's own grant request (Samples~/VoiceServer/VoiceMatchServer.cs: GrantPlayerAsync, with the player's
    /// device key) against the Tools~/sdk-mock mock with its default voice settings, over real HTTP. Needs `node` on the PATH;
    /// inconclusive without it.
    /// </summary>
    [TestClass]
    public class MockVoiceTests
    {
        private sealed class HttpTransport : ISvHttpTransport
        {
            private readonly HttpClient _http = new HttpClient();

            public async Task<SvHttpResponse> SendAsync(SvHttpRequest request, CancellationToken cancellationToken)
            {
                var message = new HttpRequestMessage(new HttpMethod(request.Method), request.Url);
                if (request.Body != null) message.Content = new StringContent(request.Body, Encoding.UTF8, "application/json");
                foreach (var h in request.Headers)
                    if (!message.Headers.TryAddWithoutValidation(h.Key, h.Value)) message.Content?.Headers.TryAddWithoutValidation(h.Key, h.Value);
                var response = await _http.SendAsync(message, cancellationToken);
                var headers = response.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value));
                return new SvHttpResponse((int)response.StatusCode, await response.Content.ReadAsStringAsync(), headers);
            }
        }

        private static string FindMock()
        {
            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            {
                var candidate = System.IO.Path.Combine(dir.FullName, "Tools~", "sdk-mock", "server.mjs");
                if (File.Exists(candidate)) return candidate;
            }
            throw new FileNotFoundException("Tools~/sdk-mock/server.mjs");
        }

        /// <summary>Starts the mock (default settings, free port) and returns its REST base URL.</summary>
        private static Process StartMock(out string restBase)
        {
            var info = new ProcessStartInfo("node", "\"" + FindMock() + "\" --port 0 --host 127.0.0.1 --exit-on-stdin-close")
            {
                RedirectStandardOutput = true,
                RedirectStandardInput = true,
                UseShellExecute = false
            };
            var process = Process.Start(info);
            var line = process.StandardOutput.ReadLine() ?? "";
            var at = line.IndexOf("listening on ", StringComparison.Ordinal);
            if (at < 0) throw new InvalidOperationException("The mock did not start: " + line);
            restBase = line.Substring(at + "listening on ".Length).Split(' ')[0];
            return process;
        }

        private static string NewDeviceKey()
        {
            var bytes = new byte[32];
            new Random(7).NextBytes(bytes);
            return Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        [TestMethod]
        public async Task SampleGrantRequestWorksAgainstDefaultVoiceSettings()
        {
            Process mock;
            string rest;
            try
            {
                mock = StartMock(out rest);
            }
            catch (System.ComponentModel.Win32Exception)
            {
                Assert.Inconclusive("node is not installed.");
                return;
            }
            try
            {
                var key = "sv_org_mock_key";
                var transport = new HttpTransport();
                var options = new SvClientOptions { BaseUrl = rest, Transport = transport };
                var client = new SplatterVaultClient(key, options) { OrganizationId = 77 };

                // A live session of the mock's game (created, then polled until it is Active).
                var raw = new HttpClient();
                raw.DefaultRequestHeaders.Add("X-API-Key", key);
                var created = await raw.PostAsync(rest + "/credits/sessions", new StringContent(
                    "{\"gameTypeConfigKey\":\"org_SvMockGame_1763164800000_5eed0001\",\"region\":\"us-east\"}", Encoding.UTF8, "application/json"));
                Assert.AreEqual(201, (int)created.StatusCode);
                var sessionId = (int)JObject.Parse(await created.Content.ReadAsStringAsync())["id"];
                await raw.GetAsync(rest + "/game-sessions/" + sessionId + "?slim=true");

                // The sample's request: the player's own device key, and the answer's refused players read.
                var answer = await client.StudioVoice.GrantAsync(sessionId, new VoiceGrantRequest
                {
                    players = new List<VoiceGrantPlayer>
                    {
                        new VoiceGrantPlayer { externalId = "user-981", displayName = "Nova", gameRef = "user-981", team = "red", devicePublicKey = NewDeviceKey() }
                    }
                });
                Assert.IsTrue(answer.grants[0].ok, answer.grants[0].error);
                Assert.AreEqual(16, answer.grants[0].participantId.Length);
                Assert.IsNotNull(answer.grants[0].grant);

                // Without the key a player is refused in the answer; the call itself succeeds.
                var refused = await client.StudioVoice.GrantAsync(sessionId, new VoiceGrantRequest
                {
                    players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "user-982", displayName = "Ace" } }
                });
                Assert.IsFalse(refused.grants[0].ok);
                Assert.AreEqual("device_key_required", refused.grants[0].error);

                var muted = await client.StudioVoice.MuteAsync(sessionId, answer.grants[0].participantId);
                CollectionAssert.IsSubsetOf(new[] { "session", "team" }, muted.mutedScopes.ToArray());
            }
            finally
            {
                try { mock.StandardInput.Close(); } catch (Exception) { }
                if (!mock.WaitForExit(3000)) mock.Kill();
            }
        }
    }
}
