using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SplatterVault.Core.Tests
{
    /// <summary>The voice calls (<c>client.StudioVoice</c>, Node <c>sv.voice</c>), against a fake transport.</summary>
    [TestClass]
    public class StudioVoiceTests
    {
        private const string Key = "sv_org_test_0123456789abcdef";
        private const string Pid = "0123456789abcdef";

        private sealed class Rig
        {
            public readonly FakeTransport Transport = new FakeTransport();
            public readonly SplatterVaultClient Client;

            public Rig(int? orgId = 7)
            {
                var options = new SvClientOptions { BaseUrl = FakeTransport.Base, Transport = Transport, Delay = (wait, ct) => Task.CompletedTask };
                options.Retry.Jitter = 0;
                Client = new SplatterVaultClient(Key, options);
                if (orgId.HasValue) Client.OrganizationId = orgId;
            }

            public Rig Answers(params SvHttpResponse[] answers)
            {
                Transport.Handler = r => Task.FromResult(answers[Math.Min(Transport.Requests.Count - 1, answers.Length - 1)]);
                return this;
            }

            public Rig Answer(JToken body, int status = 200) => Answers(Http.Json(status, body));

            public List<SvHttpRequest> Sent => Transport.Requests;
        }

        private static async Task<T> Fails<T>(Task task) where T : Exception
        {
            try
            {
                await task;
            }
            catch (T e)
            {
                return e;
            }
            Assert.Fail("Expected " + typeof(T).Name + ", but the call succeeded.");
            return null;
        }

        private static JObject Json(SvHttpRequest r) => (JObject)SvJson.Parse(r.Body);

        private static readonly JObject Muted = new JObject { ["participantId"] = Pid, ["mutedScopes"] = new JArray("session") };

        [TestMethod]
        public async Task GrantPostsToTheOrgSessionPath()
        {
            var rig = new Rig().Answer(new JObject { ["sessionId"] = 4211, ["trustLevel"] = "standard", ["grants"] = new JArray() });
            var answer = await rig.Client.StudioVoice.GrantAsync(4211, new VoiceGrantRequest
            {
                players = new List<VoiceGrantPlayer>
                {
                    new VoiceGrantPlayer
                    {
                        externalId = "p1", displayName = "Nova", team = "red", platform = "web", spectator = true,
                        channels = new List<VoiceChannelRight> { new VoiceChannelRight { scope = "team", speak = true } }
                    }
                }
            });
            var r = rig.Sent.Single();
            Assert.AreEqual("POST", r.Method);
            Assert.AreEqual(FakeTransport.Base + "/organizations/7/voice/sessions/4211/grants", r.Url);
            Assert.AreEqual(Key, r.Headers["X-API-Key"]);
            var expected = new JObject
            {
                ["players"] = new JArray(new JObject
                {
                    ["externalId"] = "p1", ["displayName"] = "Nova", ["team"] = "red", ["platform"] = "web", ["spectator"] = true,
                    ["channels"] = new JArray(new JObject { ["scope"] = "team", ["speak"] = true })
                })
            };
            Assert.IsTrue(JToken.DeepEquals(expected, Json(r)), r.Body);
            Assert.AreEqual(4211, answer.sessionId);
            Assert.AreEqual("standard", answer.trustLevel);
        }

        [TestMethod]
        public async Task ExplicitOrgIdWins()
        {
            var rig = new Rig().Answer(new JObject { ["revoked"] = 1 });
            var result = await rig.Client.StudioVoice.RevokeAsync(9, Pid, orgId: 12);
            Assert.AreEqual(1, result.revoked);
            Assert.AreEqual("DELETE", rig.Sent.Single().Method);
            Assert.AreEqual(FakeTransport.Base + "/organizations/12/voice/sessions/9/participants/" + Pid, rig.Sent[0].Url);
        }

        [TestMethod]
        public async Task NoOrgIdThrowsInvalidOperation()
        {
            var rig = new Rig(orgId: null).Answer(Muted);
            string seen = null;
            var e = await Fails<InvalidOperationException>(rig.Client.StudioVoice.MuteAsync(1, Pid, onError: m => seen = m));
            Assert.AreEqual("Organization ID required. Use CreateAsync() to auto-resolve, set OrganizationId, or pass orgId explicitly.", e.Message);
            Assert.AreEqual(e.Message, seen);
            Assert.AreEqual(0, rig.Sent.Count);
        }

        [TestMethod]
        public async Task MuteWithEmptyScopesSendsEmptyObject()
        {
            var rig = new Rig().Answer(Muted);
            await rig.Client.StudioVoice.MuteAsync(5, Pid);
            await rig.Client.StudioVoice.MuteAsync(5, Pid, null);
            await rig.Client.StudioVoice.UnmuteAsync(5, Pid);
            Assert.IsTrue(rig.Sent.All(r => r.Body == "{}"), string.Join("|", rig.Sent.Select(r => r.Body)));
            // An empty list is sent as given (the API refuses it): it never means every room.
            await rig.Client.StudioVoice.MuteAsync(5, Pid, new List<string>());
            await rig.Client.StudioVoice.UnmuteAsync(5, Pid, new string[0]);
            Assert.AreEqual("{\"scopes\":[]}", rig.Sent[3].Body);
            Assert.AreEqual("{\"scopes\":[]}", rig.Sent[4].Body);
            Assert.AreEqual(FakeTransport.Base + "/organizations/7/voice/sessions/5/participants/" + Pid + "/mute", rig.Sent[0].Url);
            Assert.AreEqual(FakeTransport.Base + "/organizations/7/voice/sessions/5/participants/" + Pid + "/unmute", rig.Sent[2].Url);

            var scoped = new Rig().Answer(Muted);
            var result = await scoped.Client.StudioVoice.MuteAsync(5, Pid, new[] { "team" });
            Assert.AreEqual("{\"scopes\":[\"team\"]}", scoped.Sent.Single().Body);
            CollectionAssert.AreEqual(new[] { "session" }, result.mutedScopes);
        }

        [TestMethod]
        public async Task KickSendsTheReasonOnlyWhenGiven()
        {
            var rig = new Rig().Answer(new JObject { ["participantId"] = Pid, ["kicked"] = true });
            var result = await rig.Client.StudioVoice.KickAsync(5, Pid);
            await rig.Client.StudioVoice.KickAsync(5, Pid, "abuse");
            Assert.IsTrue(result.kicked);
            Assert.AreEqual("{}", rig.Sent[0].Body);
            Assert.AreEqual("{\"reason\":\"abuse\"}", rig.Sent[1].Body);
            Assert.IsTrue(rig.Sent[0].Url.EndsWith("/kick"));
        }

        [TestMethod]
        public async Task UpdateWithClearTeamSendsTeamNull()
        {
            var rig = new Rig().Answer(new JObject { ["participantId"] = Pid, ["ver"] = 3, ["team"] = null, ["observer"] = false, ["channels"] = new JArray() });
            var updated = await rig.Client.StudioVoice.UpdateAsync(5, Pid, new VoiceParticipantUpdate { clearTeam = true });
            await rig.Client.StudioVoice.UpdateAsync(5, Pid, new VoiceParticipantUpdate { team = "blue" });
            await rig.Client.StudioVoice.UpdateAsync(5, Pid, new VoiceParticipantUpdate { clearChannels = true });
            await rig.Client.StudioVoice.UpdateAsync(5, Pid, new VoiceParticipantUpdate { observer = true });
            Assert.AreEqual("PATCH", rig.Sent[0].Method);
            Assert.AreEqual(FakeTransport.Base + "/organizations/7/voice/sessions/5/participants/" + Pid, rig.Sent[0].Url);
            Assert.AreEqual("{\"team\":null}", rig.Sent[0].Body);
            Assert.AreEqual("{\"team\":\"blue\"}", rig.Sent[1].Body);
            Assert.AreEqual("{\"channels\":null}", rig.Sent[2].Body);
            Assert.AreEqual("{\"observer\":true}", rig.Sent[3].Body);
            Assert.AreEqual(3, updated.ver);
            Assert.IsNull(updated.team);

            await Fails<ArgumentException>(rig.Client.StudioVoice.UpdateAsync(5, Pid, new VoiceParticipantUpdate { team = "a", clearTeam = true }));
            Assert.AreEqual(4, rig.Sent.Count);
        }

        [TestMethod]
        public async Task MalformedParticipantIdSendsNothing()
        {
            var rig = new Rig().Answer(new JObject());
            foreach (var bad in new[] { "0123456789ABCDEF", "0123456789abcde", "../x", "", null, "0123456789abcdef\n", "0123456789abcdef0" })
                await Fails<ArgumentException>(rig.Client.StudioVoice.KickAsync(5, bad));
            await Fails<ArgumentException>(rig.Client.StudioVoice.RevokeAsync(5, "zz"));
            await Fails<ArgumentException>(rig.Client.StudioVoice.MuteAsync(5, "zz"));
            await Fails<ArgumentException>(rig.Client.StudioVoice.UnmuteAsync(5, "zz"));
            await Fails<ArgumentException>(rig.Client.StudioVoice.UpdateAsync(5, "zz", new VoiceParticipantUpdate { observer = true }));
            Assert.AreEqual(0, rig.Sent.Count);
        }

        [TestMethod]
        public async Task SessionIdAndOpsAreCheckedBeforeSending()
        {
            var rig = new Rig().Answer(new JObject());
            await Fails<ArgumentException>(rig.Client.StudioVoice.KickAsync(0, Pid));
            await Fails<ArgumentException>(rig.Client.StudioVoice.GrantAsync(-1, new VoiceGrantRequest()));
            await Fails<ArgumentException>(rig.Client.StudioVoice.BatchAsync(0, new[] { new VoiceBatchOp { participantId = Pid, op = "kick" } }));
            await Fails<ArgumentException>(rig.Client.StudioVoice.BatchAsync(5, null));
            await Fails<ArgumentException>(rig.Client.StudioVoice.BatchAsync(5, new VoiceBatchOp[0]));
            var tooMany = Enumerable.Range(0, 65).Select(i => new VoiceBatchOp { participantId = Pid, op = "mute" }).ToList();
            await Fails<ArgumentException>(rig.Client.StudioVoice.BatchAsync(5, tooMany));
            Assert.AreEqual(0, rig.Sent.Count);

            rig.Answer(new JObject { ["results"] = new JArray() });
            await rig.Client.StudioVoice.BatchAsync(5, tooMany.Take(64).ToList());
            Assert.AreEqual(64, ((JArray)Json(rig.Sent.Single())["ops"]).Count);
        }

        [TestMethod]
        public async Task BatchBodyCarriesEachOpsFieldsAndNullsOnlyForClearFlags()
        {
            var rig = new Rig().Answer(new JObject { ["results"] = new JArray() });
            await rig.Client.StudioVoice.BatchAsync(5, new List<VoiceBatchOp>
            {
                new VoiceBatchOp { participantId = Pid, op = "mute", scopes = new List<string>() },
                new VoiceBatchOp { participantId = Pid, op = "kick", reason = "x" },
                new VoiceBatchOp { participantId = Pid, op = "update", clearTeam = true, clearChannels = true, observer = false }
            });
            var r = rig.Sent.Single();
            Assert.AreEqual(FakeTransport.Base + "/organizations/7/voice/sessions/5/participants/batch", r.Url);
            Assert.AreEqual("{\"ops\":[{\"participantId\":\"" + Pid + "\",\"op\":\"mute\",\"scopes\":[]},{\"participantId\":\"" + Pid + "\",\"op\":\"kick\",\"reason\":\"x\"},"
                + "{\"participantId\":\"" + Pid + "\",\"op\":\"update\",\"team\":null,\"observer\":false,\"channels\":null}]}", r.Body);
        }

        [TestMethod]
        public async Task VoiceRefusalCodeComesFromErrorsArray()
        {
            var body = new JObject
            {
                ["name"] = "BAD_REQUEST", ["message"] = "Too many ops", ["status"] = 400,
                ["errors"] = new JArray(new JObject { ["code"] = "too_many_ops" })
            };
            var rig = new Rig().Answer(body, 400);
            var e = await Fails<SvApiException>(rig.Client.StudioVoice.KickAsync(5, Pid));
            Assert.AreEqual(400, e.Status);
            Assert.AreEqual("too_many_ops", e.ErrorCode);
            Assert.AreEqual("BAD_REQUEST", e.ErrorName);
        }

        [TestMethod]
        public async Task ErrorsCodeIsIgnoredWhenTheBodyHasAStringError()
        {
            var body = new JObject
            {
                ["error"] = "api_key_game_not_allowed", ["message"] = "No",
                ["errors"] = new JArray(new JObject { ["code"] = "not_game_owner" })
            };
            var e = await Fails<SvApiException>(new Rig().Answer(body, 403).Client.StudioVoice.KickAsync(5, Pid));
            Assert.AreEqual("api_key_game_not_allowed", e.ErrorCode);

            // A code that is not a lowercase identifier is not taken.
            var odd = new JObject { ["name"] = "BAD_REQUEST", ["errors"] = new JArray(new JObject { ["code"] = "Not A Code" }) };
            var e2 = await Fails<SvApiException>(new Rig().Answer(odd, 400).Client.StudioVoice.KickAsync(5, Pid));
            Assert.IsNull(e2.ErrorCode);
        }

        [TestMethod]
        public async Task CrossOrgForbiddenWithEmptyErrorsHasNoCode()
        {
            // A caller from another organization: 403 with errors [] (no code to read, and nothing to throw on).
            var body = new JObject { ["name"] = "FORBIDDEN", ["message"] = "Forbidden", ["status"] = 403, ["errors"] = new JArray() };
            var e = await Fails<SvApiException>(new Rig().Answer(body, 403).Client.StudioVoice.KickAsync(5, Pid));
            Assert.AreEqual(403, e.Status);
            Assert.IsNull(e.ErrorCode);
            Assert.AreEqual("FORBIDDEN", e.ErrorName);
            StringAssert.Contains(e.Message, "Forbidden");
            Assert.IsFalse(e.IsOutcomeUnknown);
        }

        [TestMethod]
        public async Task ErrorsEntryWithoutMessageStillGivesTheCode()
        {
            // The exact voice error body: { name, message, status, errors: [{ code }] }, no top-level code, no errors[0].message.
            var body = new JObject
            {
                ["name"] = "NOT_FOUND", ["message"] = "Participant not found", ["status"] = 404,
                ["errors"] = new JArray(new JObject { ["code"] = "participant_not_found" })
            };
            var e = await Fails<SvApiException>(new Rig().Answer(body, 404).Client.StudioVoice.RevokeAsync(5, Pid));
            Assert.AreEqual("participant_not_found", e.ErrorCode);
            Assert.IsTrue(e.Is("participant_not_found"));
            StringAssert.Contains(e.Message, "Participant not found");
            Assert.AreEqual(1, ((JArray)e.Errors).Count);
        }

        [TestMethod]
        public async Task BatchKeepsFailedOpsInOrder()
        {
            var rig = new Rig().Answer(new JObject
            {
                ["results"] = new JArray(
                    new JObject { ["participantId"] = Pid, ["ok"] = true, ["result"] = new JObject { ["kicked"] = true } },
                    new JObject
                    {
                        ["participantId"] = "fedcba9876543210", ["ok"] = false,
                        ["error"] = new JObject { ["code"] = "participant_not_found", ["message"] = "No such player" }
                    })
            });
            var answer = await rig.Client.StudioVoice.BatchAsync(5, new[]
            {
                new VoiceBatchOp { participantId = Pid, op = "kick" },
                new VoiceBatchOp { participantId = "fedcba9876543210", op = "kick" }
            });
            Assert.AreEqual(2, answer.results.Count);
            Assert.IsTrue(answer.results[0].ok);
            Assert.AreEqual(true, (bool)answer.results[0].result["kicked"]);
            Assert.IsFalse(answer.results[1].ok);
            Assert.AreEqual("participant_not_found", answer.results[1].error.code);
            Assert.AreEqual("No such player", answer.results[1].error.message);
        }

        [TestMethod]
        public async Task RetryModes()
        {
            Func<Rig> bad = () => new Rig().Answers(Http.Error(502, "bad_gateway"), Http.Json(200, Muted));
            Func<Rig> badUpdate = () => new Rig().Answers(Http.Error(502, "bad_gateway"),
                Http.Json(200, new JObject { ["participantId"] = Pid, ["ver"] = 1, ["observer"] = true, ["channels"] = new JArray() }));

            var mute = bad();
            await mute.Client.StudioVoice.MuteAsync(5, Pid);
            Assert.AreEqual(2, mute.Sent.Count);
            var unmute = bad();
            await unmute.Client.StudioVoice.UnmuteAsync(5, Pid);
            Assert.AreEqual(2, unmute.Sent.Count);
            var update = badUpdate();
            await update.Client.StudioVoice.UpdateAsync(5, Pid, new VoiceParticipantUpdate { observer = true });
            Assert.AreEqual(2, update.Sent.Count);

            var grant = bad();
            var g = await Fails<SvApiException>(grant.Client.StudioVoice.GrantAsync(5, new VoiceGrantRequest { players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "a" } } }));
            Assert.AreEqual(1, grant.Sent.Count);
            Assert.IsTrue(g.IsOutcomeUnknown);
            var revoke = bad();
            Assert.IsTrue((await Fails<SvApiException>(revoke.Client.StudioVoice.RevokeAsync(5, Pid))).IsOutcomeUnknown);
            Assert.AreEqual(1, revoke.Sent.Count);
            var kick = bad();
            Assert.IsTrue((await Fails<SvApiException>(kick.Client.StudioVoice.KickAsync(5, Pid))).IsOutcomeUnknown);
            Assert.AreEqual(1, kick.Sent.Count);
            var batch = bad();
            Assert.IsTrue((await Fails<SvApiException>(batch.Client.StudioVoice.BatchAsync(5, new[] { new VoiceBatchOp { participantId = Pid, op = "kick" } }))).IsOutcomeUnknown);
            Assert.AreEqual(1, batch.Sent.Count);
        }

        [TestMethod]
        public async Task GrantResultKeepsGrantJsonVerbatim()
        {
            var grantJson = new JObject { ["url"] = "wss://voice.example/x", ["token"] = "opaque.value", ["extra"] = new JObject { ["n"] = 1.5, ["at"] = "2026-12-21T10:00:00.000Z" } };
            var rig = new Rig().Answer(new JObject
            {
                ["sessionId"] = 5, ["trustLevel"] = "standard",
                ["grants"] = new JArray(
                    new JObject { ["externalId"] = "a", ["ok"] = true, ["participantId"] = Pid, ["team"] = "red", ["ageCategory"] = "adult", ["spectator"] = true, ["grant"] = grantJson },
                    new JObject { ["externalId"] = "b", ["ok"] = false, ["error"] = "spectators_full" })
            });
            var answer = await rig.Client.StudioVoice.GrantAsync(5, new VoiceGrantRequest { players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "a" }, new VoiceGrantPlayer { externalId = "b" } } });
            var first = answer.grants[0];
            Assert.IsTrue(first.ok);
            Assert.AreEqual(Pid, first.participantId);
            Assert.AreEqual("red", first.team);
            Assert.AreEqual("adult", first.ageCategory);
            Assert.IsTrue(first.spectator);
            Assert.AreEqual(grantJson.ToString(Formatting.None), first.grant.ToString(Formatting.None));
            Assert.IsFalse(answer.grants[1].ok);
            Assert.AreEqual("spectators_full", answer.grants[1].error);
            Assert.IsNull(answer.grants[1].grant);
        }

        [TestMethod]
        public async Task OnSuccessAndOnErrorCallbacksRun()
        {
            var rig = new Rig().Answer(new JObject { ["revoked"] = 2 });
            VoiceRevokeResult seen = null;
            await rig.Client.StudioVoice.RevokeAsync(5, Pid, onSuccess: r => seen = r);
            Assert.AreEqual(2, seen.revoked);

            var fail = new Rig().Answer(new JObject { ["name"] = "NOT_FOUND", ["message"] = "gone", ["errors"] = new JArray(new JObject { ["code"] = "participant_not_found" }) }, 404);
            string message = null;
            await Fails<SvApiException>(fail.Client.StudioVoice.KickAsync(5, Pid, onError: m => message = m));
            StringAssert.StartsWith(message, "API Error: ");
        }

        [TestMethod]
        public async Task NullRequestAndNullOpSendNothing()
        {
            var rig = new Rig().Answer(new JObject());
            string seen = null;
            await Fails<ArgumentNullException>(rig.Client.StudioVoice.GrantAsync(5, null, onError: m => seen = m));
            Assert.IsNotNull(seen);
            await Fails<ArgumentException>(rig.Client.StudioVoice.BatchAsync(5, new List<VoiceBatchOp> { new VoiceBatchOp { participantId = Pid, op = "mute" }, null }));
            await Fails<ArgumentNullException>(rig.Client.StudioVoice.UpdateAsync(5, Pid, null));
            Assert.AreEqual(0, rig.Sent.Count);
        }

        [TestMethod]
        public async Task SpectatorAndTeamLeftNullAreNotSent()
        {
            var rig = new Rig().Answer(new JObject { ["sessionId"] = 5, ["trustLevel"] = "studio", ["grants"] = new JArray() });
            await rig.Client.StudioVoice.GrantAsync(5, new VoiceGrantRequest { players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "a", displayName = "A", spectator = null, team = null } } });
            Assert.AreEqual("{\"players\":[{\"externalId\":\"a\",\"displayName\":\"A\"}]}", rig.Sent.Single().Body);
        }

        [TestMethod]
        public async Task BatchOpParticipantIdIsNotCheckedHere()
        {
            var results = new JArray(new JObject
            {
                ["participantId"] = "NOPE", ["ok"] = false,
                ["error"] = new JObject { ["code"] = "invalid_participant_id", ["message"] = "participantId must be 16 hex characters" }
            });
            var rig = new Rig().Answer(new JObject { ["results"] = results });
            var answer = await rig.Client.StudioVoice.BatchAsync(5, new[] { new VoiceBatchOp { participantId = "NOPE", op = "mute" } });
            Assert.AreEqual(1, rig.Sent.Count);
            Assert.AreEqual("invalid_participant_id", answer.results.Single().error.code);
        }

        [TestMethod]
        public async Task RateLimitedIsNotSentAgainAndKeepsItsCodeAndWait()
        {
            var body = new JObject
            {
                ["name"] = "TOO_MANY_REQUESTS", ["message"] = "At most 240 players a minute per key", ["status"] = 429,
                ["errors"] = new JArray(new JObject { ["code"] = "rate_limited" })
            };
            var calls = new Dictionary<string, Func<StudioVoiceClient, Task>>
            {
                ["grant"] = v => v.GrantAsync(5, new VoiceGrantRequest { players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "a" } } }),
                ["revoke"] = v => v.RevokeAsync(5, Pid),
                ["kick"] = v => v.KickAsync(5, Pid),
                ["batch"] = v => v.BatchAsync(5, new[] { new VoiceBatchOp { participantId = Pid, op = "kick" } })
            };
            foreach (var call in calls)
            {
                var rig = new Rig().Answers(Http.Json(429, body, ("Retry-After", "7")), Http.Json(200, new JObject()));
                var e = await Fails<SvApiException>(call.Value(rig.Client.StudioVoice));
                Assert.AreEqual(429, e.Status, call.Key);
                Assert.AreEqual("rate_limited", e.ErrorCode, call.Key);
                Assert.AreEqual(TimeSpan.FromSeconds(7), e.RetryAfter, call.Key);
                Assert.IsFalse(e.IsOutcomeUnknown, call.Key);
                Assert.AreEqual(1, rig.Sent.Count, call.Key);
            }
        }

        [TestMethod]
        public async Task NeverResentCallsSayTheOutcomeIsUnknownAfterAConnectionResetOrANonJsonAnswer()
        {
            var calls = new Dictionary<string, Func<StudioVoiceClient, Task>>
            {
                ["grant"] = v => v.GrantAsync(5, new VoiceGrantRequest { players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "a" } } }),
                ["revoke"] = v => v.RevokeAsync(5, Pid),
                ["kick"] = v => v.KickAsync(5, Pid),
                ["batch"] = v => v.BatchAsync(5, new[] { new VoiceBatchOp { participantId = Pid, op = "kick" } })
            };
            foreach (var call in calls)
            {
                var reset = new Rig();
                reset.Transport.Handler = r => Http.NetworkFailure();
                var lost = await Fails<SvApiException>(call.Value(reset.Client.StudioVoice));
                Assert.IsTrue(lost.IsNetworkError, call.Key);
                Assert.IsTrue(lost.IsOutcomeUnknown, call.Key);
                Assert.AreEqual(1, reset.Sent.Count, call.Key);

                var page = new Rig().Answers(new SvHttpResponse(200, "<html>captive portal</html>", new Dictionary<string, string>()));
                var broken = await Fails<SvApiException>(call.Value(page.Client.StudioVoice));
                Assert.AreEqual(SvApiException.InvalidResponseCode, broken.ErrorCode, call.Key);
                Assert.IsTrue(broken.IsOutcomeUnknown, call.Key);
                Assert.AreEqual(1, page.Sent.Count, call.Key);
            }
        }

        [TestMethod]
        public async Task MuteAndUpdateAreSentAgainAfterARateLimitOrAConnectionReset()
        {
            var limited = Http.Json(429, new JObject { ["name"] = "TOO_MANY_REQUESTS", ["message"] = "x", ["status"] = 429, ["errors"] = new JArray(new JObject { ["code"] = "rate_limited" }) }, ("Retry-After", "0"));
            var again = new Rig().Answers(limited, Http.Json(200, Muted));
            await again.Client.StudioVoice.MuteAsync(5, Pid);
            Assert.AreEqual(2, again.Sent.Count);

            var reset = new Rig();
            reset.Transport.Handler = r => reset.Transport.Requests.Count == 1 ? Http.NetworkFailure() : Http.Done(Http.Json(200, new JObject { ["participantId"] = Pid, ["ver"] = 1, ["observer"] = true, ["channels"] = new JArray() }));
            await reset.Client.StudioVoice.UpdateAsync(5, Pid, new VoiceParticipantUpdate { observer = true });
            Assert.AreEqual(2, reset.Sent.Count);
        }

        [TestMethod]
        public async Task CancellingWhileAGrantIsOutSaysTheOutcomeIsUnknown()
        {
            var cts = new CancellationTokenSource();
            var rig = new Rig();
            rig.Transport.Handler = r =>
            {
                cts.Cancel();
                return Task.FromCanceled<SvHttpResponse>(cts.Token);
            };
            string seen = null;
            var e = await Fails<OperationCanceledException>(rig.Client.StudioVoice.GrantAsync(5,
                new VoiceGrantRequest { players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "a" } } }, onError: m => seen = m, cancellationToken: cts.Token));
            var inner = (SvApiException)e.InnerException;
            Assert.IsTrue(inner.IsOutcomeUnknown);
            Assert.AreEqual(SvApiException.AbortedCode, inner.ErrorCode);
            Assert.AreEqual(1, rig.Sent.Count);
            Assert.IsNotNull(seen);

            // Cancelled before anything was sent: nothing went out, so nothing is unknown.
            var none = new Rig().Answer(new JObject());
            var before = await Fails<OperationCanceledException>(none.Client.StudioVoice.KickAsync(5, Pid, cancellationToken: new CancellationToken(true)));
            Assert.IsFalse(((SvApiException)before.InnerException).IsOutcomeUnknown);
            Assert.AreEqual(0, none.Sent.Count);
        }

        [TestMethod]
        public async Task EmptyOrWrongShapedAnswerIsInvalidResponseWithAnUnknownOutcome()
        {
            var calls = new Dictionary<string, Func<StudioVoiceClient, Task>>
            {
                ["grant"] = v => v.GrantAsync(5, new VoiceGrantRequest { players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "a" } } }),
                ["revoke"] = v => v.RevokeAsync(5, Pid),
                ["mute"] = v => v.MuteAsync(5, Pid),
                ["unmute"] = v => v.UnmuteAsync(5, Pid),
                ["kick"] = v => v.KickAsync(5, Pid),
                ["update"] = v => v.UpdateAsync(5, Pid, new VoiceParticipantUpdate { observer = true }),
                ["batch"] = v => v.BatchAsync(5, new[] { new VoiceBatchOp { participantId = Pid, op = "kick" } })
            };
            var bodies = new SvHttpResponse[]
            {
                new SvHttpResponse(200, "", new Dictionary<string, string>()),
                new SvHttpResponse(204, "", new Dictionary<string, string>()),
                Http.Json(200, new JObject()),
                Http.Json(200, new JArray()),
                Http.Json(200, JValue.CreateNull()),
                Http.Json(200, new JObject { ["grants"] = new JArray(JValue.CreateNull()), ["results"] = new JArray(1), ["revoked"] = 1, ["participantId"] = Pid, ["mutedScopes"] = new JArray(), ["kicked"] = true, ["ver"] = 1, ["channels"] = new JArray() }),
                Http.Json(200, new JObject { ["grants"] = "x", ["revoked"] = "x", ["participantId"] = 5, ["results"] = 1, ["kicked"] = "yes", ["ver"] = "x", ["channels"] = 1, ["mutedScopes"] = 2 })
            };
            foreach (var call in calls)
                foreach (var body in bodies)
                {
                    // The body with a null entry is a right answer for every call that has no entries.
                    if (body.Body.Contains("[null]") && call.Key != "grant" && call.Key != "batch") continue;
                    var rig = new Rig().Answers(body);
                    var e = await Fails<SvApiException>(call.Value(rig.Client.StudioVoice));
                    Assert.AreEqual(SvApiException.InvalidResponseCode, e.ErrorCode, call.Key + " " + body.Body);
                    Assert.IsTrue(e.IsOutcomeUnknown, call.Key + " " + body.Body);
                    Assert.AreEqual(1, rig.Sent.Count, call.Key);
                    // The error is the request's own: real status, attempts, method and path, as for any other failure.
                    Assert.AreEqual(body.Status, e.Status, call.Key);
                    Assert.AreEqual(1, e.Attempts, call.Key);
                    Assert.IsNotNull(e.OperationId, call.Key);
                    Assert.IsNotNull(e.Method, call.Key);
                    StringAssert.Contains(e.Path, "/organizations/7/voice/sessions/5", call.Key);
                }
        }

        [TestMethod]
        public async Task GrantWithADeviceKeySendsIt()
        {
            var rig = new Rig().Answer(new JObject { ["sessionId"] = 5, ["trustLevel"] = "studio", ["grants"] = new JArray() });
            var key = new string('A', 43);
            await rig.Client.StudioVoice.GrantAsync(5, new VoiceGrantRequest { players = new List<VoiceGrantPlayer> { new VoiceGrantPlayer { externalId = "a", displayName = "A", devicePublicKey = key } } });
            Assert.AreEqual("{\"players\":[{\"externalId\":\"a\",\"displayName\":\"A\",\"devicePublicKey\":\"" + key + "\"}]}", rig.Sent.Single().Body);
        }

        [TestMethod]
        public void StudioVoiceIsOneObjectPerClient()
        {
            var rig = new Rig();
            Assert.AreSame(rig.Client.StudioVoice, rig.Client.StudioVoice);
        }
    }
}
