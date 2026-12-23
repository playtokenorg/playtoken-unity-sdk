using System.Collections;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlayTokenSdkTests
{
    [Timeout(60000)]
    public sealed class PlayerCallsTests : ScriptedTest
    {
        const string PointsRewards = "{\"mode\":\"points\",\"isGuest\":true,\"points\":\"120\",\"earned\":\"0\",\"pending\":\"0\",\"claimable\":\"0\",\"withdrawn\":\"0\",\"decimals\":0,\"portalUrl\":\"http://portal.test/p\"}";
        const string TokenRewards = "{\"mode\":\"token\",\"isGuest\":false,\"points\":\"0\",\"earned\":\"70000000000000000000\",\"pending\":\"20000000000000000000\",\"claimable\":\"50000000000000000000\",\"withdrawn\":\"1\",\"decimals\":18,\"nextPayoutAt\":\"2026-12-12T00:00:00Z\"}";

        [UnityTest]
        public IEnumerator LinkedModeUsesThePlayerApprovedByTheHostedFlow()
        {
            const string signIn = "POST /v1/sdk/sign-in";
            const string poll = "POST /v1/sdk/sign-in/poll";
            const string signOut = "POST /v1/sdk/sign-out";
            server.On(signIn, Reply.Json(200, "{\"code\":\"AAAA000000\",\"verificationUrl\":\"https://example.test/connect\",\"pollToken\":\"private\",\"intervalSeconds\":3}"));
            server.On(poll, Reply.Json(200, "{\"playerId\":\"verified\",\"tokens\":{\"accessToken\":\"linked-access\",\"refreshToken\":\"linked-refresh\"}}"));
            server.On(signOut, Reply.Json(200, "{}"));
            var options = Options();
            options.Mode = PlayTokenMode.Linked;
            PlayToken.Init(apiKey, options);
            Assert.IsNull(PlayToken.Track("before_sign_in"));

            var starting = PlayToken.BeginSignIn();
            yield return Finish(starting);
            var request = Sdk.Done(starting, "BeginSignIn");
            Assert.IsNull(request.Error);
            Assert.AreEqual("AAAA000000", request.Code);
            Assert.AreEqual(3, request.IntervalSeconds);

            var completing = PlayToken.CompleteSignIn();
            yield return Finish(completing);
            Assert.IsNull(Sdk.Done(completing, "CompleteSignIn"));
            Assert.AreEqual("verified", PlayToken.PlayerId);
            server.On(ScriptedServer.Rewards, Reply.Json(200, TokenRewards));
            var asking = PlayToken.GetAccessToken();
            yield return Finish(asking);
            var access = Sdk.Done(asking, "GetAccessToken");
            Assert.IsNull(access.Error);
            Assert.AreEqual("linked-access", access.Token);
            Assert.IsNotNull(PlayToken.Track("after_sign_in"));
            var flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            Assert.AreEqual("Bearer linked-access", server.To(ScriptedServer.Events)[0].Header("Authorization"));

            var signingOut = PlayToken.SignOut();
            yield return Finish(signingOut);
            Assert.IsNull(Sdk.Done(signingOut, "SignOut"));
            asking = PlayToken.GetAccessToken();
            yield return Finish(asking);
            access = Sdk.Done(asking, "GetAccessToken");
            Assert.AreEqual("invalid_session_state", access.Error);
            Assert.IsNull(access.Token);
            Assert.IsNull(PlayToken.Track("signed_out"));
            Assert.AreEqual(0, server.Count(ScriptedServer.Guest));
        }

        [UnityTest]
        public IEnumerator CaptureModeRoutesThroughItsOwnEndpoint()
        {
            const string pairing = "POST /v1/sdk/capture/pair";
            const string capturing = "POST /v1/sdk/capture/events";
            server.On(pairing, Reply.Json(200, "{\"accessToken\":\"capture-access\",\"runId\":\"capture-run\"}"));
            server.On(capturing, request => Reply.Results(request));
            var options = Options();
            options.Mode = PlayTokenMode.Capture;
            PlayToken.Init(apiKey, options);
            Assert.IsNull(PlayToken.Track("before_capture"));

            var starting = PlayToken.StartTestCapture("0000AAAA0000AAAA");
            yield return Finish(starting);
            Assert.IsNull(Sdk.Done(starting, "StartTestCapture"));
            Assert.IsNotNull(PlayToken.Track("during_capture"));
            var flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            Assert.AreEqual("Bearer capture-access", server.To(capturing)[0].Header("Authorization"));
            Assert.AreEqual(0, server.Count(ScriptedServer.Events));

            PlayToken.StopTestCapture();
            Assert.IsNull(PlayToken.Track("after_capture"));
        }

        [UnityTest]
        public IEnumerator GetRewardsMapsPointsAndTokenAnswers()
        {
            server.On(ScriptedServer.Rewards, Reply.Json(200, PointsRewards), Reply.Json(200, TokenRewards));
            PlayToken.Init(apiKey, Options());

            var asking = PlayToken.GetRewards();
            yield return Finish(asking);
            var points = Sdk.Done(asking, "GetRewards");
            Assert.IsNull(points.Error);
            Assert.AreEqual("points", points.Mode);
            Assert.AreEqual("120", points.Points);
            Assert.AreEqual("0", points.Earned);
            Assert.AreEqual(0, points.Decimals);
            Assert.IsTrue(points.IsGuest);
            Assert.AreEqual("http://portal.test/p", points.PortalUrl);
            Assert.IsNull(points.NextPayoutAt);

            asking = PlayToken.GetRewards();
            yield return Finish(asking);
            var token = Sdk.Done(asking, "GetRewards");
            Assert.IsNull(token.Error);
            Assert.AreEqual("token", token.Mode);
            Assert.AreEqual("70000000000000000000", token.Earned);
            Assert.AreEqual("20000000000000000000", token.Pending);
            Assert.AreEqual("50000000000000000000", token.Claimable);
            Assert.AreEqual("1", token.Withdrawn);
            Assert.AreEqual(18, token.Decimals);
            Assert.AreEqual("2026-12-12T00:00:00Z", token.NextPayoutAt);
            Assert.IsFalse(token.IsGuest);
            Assert.IsNull(token.PortalUrl);

            var calls = server.To(ScriptedServer.Rewards);
            Assert.AreEqual(2, calls.Count);
            Assert.AreEqual("Bearer access-1", calls[0].Header("Authorization"));
            Assert.AreEqual("1", calls[0].Header("PlayToken-Attempt"));
            Assert.IsNull(calls[0].Header("Content-Type"));
            Assert.AreEqual("", calls[0].Body);
            Assert.AreNotEqual(calls[0].Header("PlayToken-Request-Id"), calls[1].Header("PlayToken-Request-Id"));
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
        }

        [UnityTest]
        public IEnumerator PlayerCallsFromAWorkerThreadAreAnswered()
        {
            server.On(ScriptedServer.Rewards, Reply.Json(200, PointsRewards));
            server.On(ScriptedServer.Spend, Reply.Json(200, "{\"balance\":\"5\",\"debitId\":1,\"duplicate\":false}"));
            yield return Started();
            System.Threading.Tasks.Task<PlayTokenRewards> rewards = null;
            System.Threading.Tasks.Task<PlayTokenSpend> spend = null;
            var worker = new System.Threading.Thread(() =>
            {
                rewards = PlayToken.GetRewards();
                spend = PlayToken.SpendPoints("5", "worker", "order-worker");
            });
            worker.Start();
            yield return Sdk.Until(() => !worker.IsAlive);
            yield return Sdk.Until(() => rewards.IsCompleted && spend.IsCompleted);

            Assert.AreEqual("120", Sdk.Done(rewards, "GetRewards").Points);
            Assert.AreEqual("5", Sdk.Done(spend, "SpendPoints").Balance);
        }

        [UnityTest]
        public IEnumerator GetRewardsReturnsErrorCodesAndNeverRetries()
        {
            server.On(ScriptedServer.Rewards, Reply.Error(404, "player_not_found"), new Reply { Status = 500 }, Reply.Json(200, "{}"), Reply.Unavailable("1"));
            yield return Started();

            foreach (var expected in new[] { "player_not_found", "http_500", "invalid_answer", "unavailable" })
            {
                var asking = PlayToken.GetRewards();
                yield return Finish(asking);
                Assert.AreEqual(expected, Sdk.Done(asking, "GetRewards").Error);
            }
            Assert.AreEqual(4, server.Count(ScriptedServer.Rewards));

            server.Always(ScriptedServer.Rewards, Reply.Dropped());
            var dropped = PlayToken.GetRewards();
            yield return Finish(dropped);
            Assert.AreEqual("network_error", Sdk.Done(dropped, "GetRewards").Error);

            server.Stop();
            var offline = PlayToken.GetRewards();
            yield return Finish(offline);
            Assert.AreEqual("network_error", Sdk.Done(offline, "GetRewards").Error);
        }

        [UnityTest]
        public IEnumerator A401OnAPlayerCallRefreshesOnceAndRetriesWithTheSameRequestId()
        {
            server.On(ScriptedServer.Rewards, Reply.Error(401, "unauthorized"), Reply.Json(200, PointsRewards), Reply.Error(401, "unauthorized"), Reply.Error(401, "unauthorized"));
            yield return Started();

            var asking = PlayToken.GetRewards();
            yield return Finish(asking);
            Assert.IsNull(Sdk.Done(asking, "GetRewards").Error);
            var calls = server.To(ScriptedServer.Rewards);
            Assert.AreEqual(2, calls.Count);
            Assert.AreEqual(calls[0].Header("PlayToken-Request-Id"), calls[1].Header("PlayToken-Request-Id"));
            Assert.AreEqual("2", calls[1].Header("PlayToken-Attempt"));
            Assert.AreEqual("Bearer access-1", calls[0].Header("Authorization"));
            Assert.AreEqual("Bearer access-2", calls[1].Header("Authorization"));
            Assert.AreEqual(1, server.Count(ScriptedServer.Refresh));

            asking = PlayToken.GetRewards();
            yield return Finish(asking);
            Assert.AreEqual("unauthorized", Sdk.Done(asking, "GetRewards").Error);
            Assert.AreEqual(4, server.Count(ScriptedServer.Rewards));
            Assert.AreEqual(2, server.Count(ScriptedServer.Refresh));
        }

        [UnityTest]
        public IEnumerator ARefreshAnswering401CreatesANewGuest()
        {
            server.On(ScriptedServer.Rewards, Reply.Error(401, "unauthorized"));
            server.On(ScriptedServer.Refresh, Reply.Error(401, "invalid_refresh_token"));
            server.On(ScriptedServer.Guest, Reply.Session("player-1", "access-1", "refresh-1"), Reply.Session("player-2", "access-3", "refresh-3"));
            server.Always(ScriptedServer.Rewards, Reply.Json(200, PointsRewards));
            yield return Started();

            var asking = PlayToken.GetRewards();
            yield return Finish(asking);

            Assert.IsNull(Sdk.Done(asking, "GetRewards").Error);
            Assert.AreEqual("player-2", PlayToken.PlayerId);
            Assert.AreEqual(2, server.Count(ScriptedServer.Guest));
            Assert.AreEqual("Bearer access-3", server.To(ScriptedServer.Rewards)[1].Header("Authorization"));
            StringAssert.Contains("\"playerId\":\"player-2\"", Prefs(SessionKey));
        }

        [UnityTest]
        public IEnumerator ARefusedRefreshStopsTheSdkAndKeepsTheStoredSession()
        {
            server.On(ScriptedServer.Rewards, Reply.Error(401, "unauthorized"));
            server.On(ScriptedServer.Refresh, Reply.Error(403, "player_blocked"));
            yield return Started();
            var stored = Prefs(SessionKey);

            var asking = PlayToken.GetRewards();
            yield return Finish(asking);

            Assert.AreEqual("player_blocked", Sdk.Done(asking, "GetRewards").Error);
            Assert.IsNull(PlayToken.Track("after_block"));
            Assert.AreEqual(stored, Prefs(SessionKey));
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
        }

        [UnityTest]
        public IEnumerator A426OnAPlayerCallStopsTheSdk()
        {
            server.On(ScriptedServer.Rewards, Reply.Error(426, "sdk_upgrade_required"));
            yield return Started();

            var asking = PlayToken.GetRewards();
            yield return Finish(asking);

            Assert.AreEqual("sdk_upgrade_required", Sdk.Done(asking, "GetRewards").Error);
            Assert.IsNull(PlayToken.Track("after_426"));
            Assert.AreEqual("disabled", Sdk.Done(PlayToken.GetPortalLink(), "GetPortalLink").Error);
            Assert.AreEqual("disabled", Sdk.Done(PlayToken.SpendPoints("1", "r", "k"), "SpendPoints").Error);
        }

        [UnityTest]
        public IEnumerator GetPortalLinkMapsTheLinkAndErrors()
        {
            server.On(ScriptedServer.Handoff, Reply.Json(200, "{\"url\":\"http://portal.test/handoff/abc\",\"expiresAt\":\"2026-12-11T15:00:00Z\"}"), Reply.Error(403, "links_disabled"), Reply.Json(200, "{\"expiresAt\":\"x\"}"));
            yield return Started();

            var linking = PlayToken.GetPortalLink();
            yield return Finish(linking);
            var link = Sdk.Done(linking, "GetPortalLink");
            Assert.IsNull(link.Error);
            Assert.AreEqual("http://portal.test/handoff/abc", link.Url);
            Assert.AreEqual("2026-12-11T15:00:00Z", link.ExpiresAt);
            var call = server.To(ScriptedServer.Handoff)[0];
            Assert.AreEqual("Bearer access-1", call.Header("Authorization"));
            Assert.AreEqual("", call.Body);

            linking = PlayToken.GetPortalLink();
            yield return Finish(linking);
            link = Sdk.Done(linking, "GetPortalLink");
            Assert.AreEqual("links_disabled", link.Error);
            Assert.IsNull(link.Url);

            linking = PlayToken.GetPortalLink();
            yield return Finish(linking);
            Assert.AreEqual("invalid_answer", Sdk.Done(linking, "GetPortalLink").Error);
        }

        [UnityTest]
        public IEnumerator OpenPortalWithAFailedLinkOpensNothingAndDoesNotThrow()
        {
            server.On(ScriptedServer.Handoff, new Reply { Status = 500 });
            yield return Started();
            LogAssert.Expect(LogType.Log, "[PlayToken] portal link failed: http_500");

            PlayToken.OpenPortal();
            yield return Sdk.Until(() => server.Count(ScriptedServer.Handoff) == 1);
            yield return Sdk.Seconds(0.2f);

            Assert.AreEqual(1, server.Count(ScriptedServer.Handoff));
        }

        [UnityTest]
        public IEnumerator SpendPointsSendsTheBodyAndMapsTheAnswer()
        {
            server.On(ScriptedServer.Spend,
                Reply.Json(200, "{\"balance\":\"70\",\"debitId\":5,\"duplicate\":false}"),
                Reply.Json(200, "{\"balance\":\"70\",\"debitId\":5,\"duplicate\":true}"),
                Reply.Error(409, "insufficient_points"));
            yield return Started();

            var spending = PlayToken.SpendPoints("50", "shop.sword", "order-81");
            yield return Finish(spending);
            var spent = Sdk.Done(spending, "SpendPoints");
            Assert.IsNull(spent.Error);
            Assert.AreEqual("70", spent.Balance);
            Assert.IsFalse(spent.Duplicate);
            var call = server.To(ScriptedServer.Spend)[0];
            Assert.AreEqual("{\"amount\":\"50\",\"reason\":\"shop.sword\",\"idempotencyKey\":\"order-81\"}", call.Body);
            Assert.AreEqual("application/json", call.Header("Content-Type"));
            Assert.AreEqual("Bearer access-1", call.Header("Authorization"));

            spending = PlayToken.SpendPoints("50", null, "order-81");
            yield return Finish(spending);
            spent = Sdk.Done(spending, "SpendPoints");
            Assert.IsNull(spent.Error);
            Assert.IsTrue(spent.Duplicate);
            Assert.AreEqual("{\"amount\":\"50\",\"reason\":\"\",\"idempotencyKey\":\"order-81\"}", server.To(ScriptedServer.Spend)[1].Body);

            spending = PlayToken.SpendPoints("1000000", "shop.castle", "order-82");
            yield return Finish(spending);
            spent = Sdk.Done(spending, "SpendPoints");
            Assert.AreEqual("insufficient_points", spent.Error);
            Assert.IsNull(spent.Balance);
        }

        [UnityTest]
        public IEnumerator SpendPointsWithBadInputSendsNothing()
        {
            yield return Started();
            var bad = new[] { (amount: "", key: "k"), (amount: (string)null, key: "k"), (amount: "5a", key: "k"), (amount: "-5", key: "k"), (amount: "1.5", key: "k"), (amount: "5", key: ""), (amount: "5", key: (string)null) };
            foreach (var (amount, key) in bad)
                Assert.AreEqual("invalid_input", Sdk.Done(PlayToken.SpendPoints(amount, "r", key), "SpendPoints").Error, "amount " + amount + " key " + key);
            yield return Sdk.Seconds(0.2f);
            Assert.AreEqual(0, server.Count(ScriptedServer.Spend));
        }
    }
}
