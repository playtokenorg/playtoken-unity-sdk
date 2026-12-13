using System.Linq;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class CallsTests
    {
        [Test]
        public void RewardsMapsEveryFieldOfATokenChannel()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Rewards, Answer.Of(200, "{\"mode\":\"token\",\"points\":null,\"earned\":\"1000000000000000000000\",\"pending\":\"200\",\"claimable\":\"300\"," +
                "\"withdrawn\":\"500\",\"nextPayoutAt\":\"2026-12-12T00:00:00Z\",\"portalUrl\":\"https://portal.test/p\",\"isGuest\":false,\"decimals\":18,\"extra\":{\"a\":[1,2]}}"));

            var rewards = h.Run(h.Client.Rewards());

            Assert.That(rewards.Error, Is.Null);
            Assert.That(rewards.Mode, Is.EqualTo("token"));
            Assert.That(rewards.Points, Is.Null);
            Assert.That(rewards.Earned, Is.EqualTo("1000000000000000000000"));
            Assert.That(rewards.Pending, Is.EqualTo("200"));
            Assert.That(rewards.Claimable, Is.EqualTo("300"));
            Assert.That(rewards.Withdrawn, Is.EqualTo("500"));
            Assert.That(rewards.NextPayoutAt, Is.EqualTo("2026-12-12T00:00:00Z"));
            Assert.That(rewards.PortalUrl, Is.EqualTo("https://portal.test/p"));
            Assert.That(rewards.IsGuest, Is.False);
            Assert.That(rewards.Decimals, Is.EqualTo(18));
            var request = h.Platform.RequestsTo(Paths.Rewards).Single();
            Assert.That(request.Method, Is.EqualTo("GET"));
            Assert.That(request.Body, Is.Null);
            Assert.That(request.Header("Authorization"), Is.EqualTo("Bearer at-1"));
        }

        [Test]
        public void RewardsOfAPointsChannelLeaveTokenFieldsNull()
        {
            var h = Harness.Started();

            var rewards = h.Run(h.Client.Rewards());

            Assert.That(rewards.Error, Is.Null);
            Assert.That(rewards.Mode, Is.EqualTo("points"));
            Assert.That(rewards.Points, Is.EqualTo("100"));
            Assert.That(rewards.IsGuest, Is.True);
            Assert.That(rewards.Decimals, Is.EqualTo(0));
            Assert.That(new[] { rewards.Earned, rewards.Pending, rewards.Claimable, rewards.Withdrawn, rewards.NextPayoutAt, rewards.PortalUrl }, Is.All.Null);
        }

        [TestCase("{\"points\":\"1\"}")]
        [TestCase("not json")]
        [TestCase("")]
        [TestCase(null)]
        public void ARewardsSuccessWithoutModeIsAnInvalidAnswer(string body)
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Rewards, Answer.Of(200, body));

            var rewards = h.Run(h.Client.Rewards());

            Assert.That(rewards.Error, Is.EqualTo("invalid_answer"));
        }

        [TestCase(404, "{\"code\":\"not_found\"}", "not_found")]
        [TestCase(500, null, "http_500")]
        [TestCase(503, "<html>busy</html>", "http_503")]
        [TestCase(429, "{\"code\":\"rate_limited\"}", "rate_limited")]
        [TestCase(0, null, "network_error")]
        public void ACallErrorReturnsItsCodeAfterOneAttempt(int status, string body, string expected)
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Rewards, Answer.Of(status, body, "1"));
            h.Platform.Reply(Paths.Handoff, Answer.Of(status, body));
            h.Platform.Reply(Paths.Spend, Answer.Of(status, body));

            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo(expected));
            Assert.That(h.Run(h.Client.PortalLink()).Error, Is.EqualTo(expected));
            Assert.That(h.Run(h.Client.SpendPoints("1", "r", "k")).Error, Is.EqualTo(expected));
            Assert.That(h.Platform.Requests.Skip(1).Select(r => r.Path), Is.EqualTo(new[] { Paths.Rewards, Paths.Handoff, Paths.Spend }));
            Assert.That(h.Platform.Delays, Is.Empty);
        }

        [Test]
        public void ACall401RefreshesOnceAndResendsWithTheSameRequestId()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Handoff, Answer.Code(401, "unauthorized"));

            var link = h.Run(h.Client.PortalLink());

            Assert.That(link.Error, Is.Null);
            Assert.That(h.Platform.Requests.Skip(1).Select(r => r.Path), Is.EqualTo(new[] { Paths.Handoff, Paths.Refresh, Paths.Handoff }));
            var calls = h.Platform.RequestsTo(Paths.Handoff);
            Assert.That(calls[1].Header("PlayToken-Request-Id"), Is.EqualTo(calls[0].Header("PlayToken-Request-Id")));
            Assert.That(calls.Select(c => c.Header("PlayToken-Attempt")), Is.EqualTo(new[] { "1", "2" }));
            Assert.That(calls[1].Header("Authorization"), Is.EqualTo("Bearer at-r-1"));
        }

        [Test]
        public void ASecondCall401IsReturned()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Rewards, Answer.Code(401, "unauthorized"), Answer.Code(401, "unauthorized"));

            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("unauthorized"));
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Has.Count.EqualTo(1));
            Assert.That(h.Platform.RequestsTo(Paths.Rewards), Has.Count.EqualTo(2));
            Assert.That(h.Client.Track("still-running"), Is.Not.Null);
        }

        [Test]
        public void ACallWhoseRefreshAnswers401GetsANewGuest()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Rewards, Answer.Of(401));
            h.Platform.Reply(Paths.Refresh, Answer.Of(401));

            Assert.That(h.Run(h.Client.Rewards()).Error, Is.Null);
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-2"));
        }

        [Test]
        public void ACallWhoseRefreshIsRefusedStopsTheSdk()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Rewards, Answer.Of(401));
            h.Platform.Reply(Paths.Refresh, Answer.Code(403, "refresh_refused"));

            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("refresh_refused"));
            Assert.That(h.Client.Track("a"), Is.Null);
        }

        [Test]
        public void ACallWhoseRefreshFailsOnTheNetworkKeepsTheSdkRunning()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Rewards, Answer.Of(401));
            h.Platform.Reply(Paths.Refresh, Answer.NoAnswer);

            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("network_error"));
            Assert.That(h.Client.Track("a"), Is.Not.Null);
        }

        [Test]
        public void ACall426StopsTheSdk()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Spend, Answer.Of(426));

            Assert.That(h.Run(h.Client.SpendPoints("1", "r", "k")).Error, Is.EqualTo("sdk_upgrade_required"));
            Assert.That(h.Client.Track("a"), Is.Null);
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("disabled"));
        }

        [Test]
        public void ACallWithoutStartCreatesTheSessionFirst()
        {
            var h = new Harness();

            Assert.That(h.Run(h.Client.Rewards()).Error, Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest, Paths.Rewards }));
        }

        [Test]
        public void ACallWhoseSessionCannotBeCreatedReturnsThatCode()
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Of(503));

            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("http_503"));
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest }));
        }

        [Test]
        public void ACallWhoseGuestIsRefusedStopsAndReturnsThatCode()
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Code(401, "invalid_key"));

            Assert.That(h.Run(h.Client.PortalLink()).Error, Is.EqualTo("invalid_key"));
            Assert.That(h.Run(h.Client.PortalLink()).Error, Is.EqualTo("disabled"));
        }

        [Test]
        public void ACallDisabledWhileItsSessionIsCreatedReturnsDisabled()
        {
            var h = new Harness();
            var guest = h.Platform.Hold(Paths.Guest);
            var rewards = h.Client.Rewards();
            h.Client.Enabled = false;
            guest.Release(Answer.Of(503));

            Assert.That(h.Run(rewards).Error, Is.EqualTo("disabled"));
        }

        [Test]
        public void PortalLinkMapsUrlAndExpiry()
        {
            var h = Harness.Started();

            var link = h.Run(h.Client.PortalLink());

            Assert.That(link.Error, Is.Null);
            Assert.That(link.Url, Is.EqualTo("https://portal.test/h/abc"));
            Assert.That(link.ExpiresAt, Is.EqualTo("2026-12-11T13:05:00Z"));
            var request = h.Platform.RequestsTo(Paths.Handoff).Single();
            Assert.That(request.Method, Is.EqualTo("POST"));
            Assert.That(request.Body, Is.Null);
        }

        [Test]
        public void APortalLinkWithoutUrlIsAnInvalidAnswer()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Handoff, Answer.Of(200, "{\"expiresAt\":\"x\"}"));

            Assert.That(h.Run(h.Client.PortalLink()).Error, Is.EqualTo("invalid_answer"));
        }

        [Test]
        public void SpendPointsSendsAmountReasonAndKeyAndMapsTheBalance()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Spend, Answer.Of(200, "{\"balance\":\"950\",\"duplicate\":false}"), Answer.Of(200, "{\"balance\":\"950\",\"duplicate\":true}"));

            var spent = h.Run(h.Client.SpendPoints("50", "shop.sword", "order-81"));
            var again = h.Run(h.Client.SpendPoints("50", "shop.sword", "order-81"));

            Assert.That(spent.Error, Is.Null);
            Assert.That(spent.Balance, Is.EqualTo("950"));
            Assert.That(spent.Duplicate, Is.False);
            Assert.That(again.Duplicate, Is.True);
            var request = h.Platform.RequestsTo(Paths.Spend).First();
            Assert.That(request.Method, Is.EqualTo("POST"));
            Assert.That(request.Json.ToJsonString(), Is.EqualTo("{\"amount\":\"50\",\"reason\":\"shop.sword\",\"idempotencyKey\":\"order-81\"}"));
        }

        [Test]
        public void ANullReasonIsSentAsAnEmptyString()
        {
            var h = Harness.Started();

            h.Run(h.Client.SpendPoints("007", null, "k\"\\"));

            var body = h.Platform.RequestsTo(Paths.Spend).Single().Json;
            Assert.That((string)body["reason"], Is.EqualTo(""));
            Assert.That((string)body["amount"], Is.EqualTo("007"));
            Assert.That((string)body["idempotencyKey"], Is.EqualTo("k\"\\"));
        }

        [TestCase(null, "k")]
        [TestCase("", "k")]
        [TestCase("12a", "k")]
        [TestCase("-5", "k")]
        [TestCase("1.5", "k")]
        [TestCase(" 5", "k")]
        [TestCase("５", "k")]
        [TestCase("5", null)]
        [TestCase("5", "")]
        public void SpendPointsRefusesBadInputWithoutARequest(string amount, string key)
        {
            var h = Harness.Started();

            Assert.That(h.Run(h.Client.SpendPoints(amount, "r", key)).Error, Is.EqualTo("invalid_input"));
            Assert.That(h.Platform.RequestsTo(Paths.Spend), Is.Empty);
        }

        [Test]
        public void AServerSpendErrorIsReturned()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Spend, Answer.Code(409, "insufficient_points"));

            Assert.That(h.Run(h.Client.SpendPoints("5000", "r", "k")).Error, Is.EqualTo("insufficient_points"));
            Assert.That(h.Client.Track("a"), Is.Not.Null);
        }

        [Test]
        public void ASpendSuccessWithoutBalanceIsAnInvalidAnswer()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Spend, Answer.Of(200, "{\"duplicate\":true}"));

            Assert.That(h.Run(h.Client.SpendPoints("5", "r", "k")).Error, Is.EqualTo("invalid_answer"));
        }
    }

    public class AnswerParsingTests
    {
        static PlayTokenSdk.PlayTokenRewards RewardsFor(string body)
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Rewards, Answer.Of(200, body));
            return h.Run(h.Client.Rewards());
        }

        [Test]
        public void EscapesInAnswersAreDecoded()
        {
            var rewards = RewardsFor("{\"mode\":\"p\\u006fints\",\"portalUrl\":\"https:\\/\\/portal.test\\/a\\nb\\tc\\\\d\\\"e\\b\\f\\r\",\"nextPayoutAt\":\"x\\qy\"}");

            Assert.That(rewards.Error, Is.Null);
            Assert.That(rewards.Mode, Is.EqualTo("points"));
            Assert.That(rewards.PortalUrl, Is.EqualTo("https://portal.test/a\nb\tc\\d\"e\b\f\r"));
            Assert.That(rewards.NextPayoutAt, Is.EqualTo("xqy"));
        }

        [Test]
        public void WhitespaceAroundTokensIsSkipped()
        {
            var rewards = RewardsFor("\n{ \"mode\" :\t\"points\" ,\r\n \"points\" : \"5\" , \"decimals\" : -2 }\n");

            Assert.That(rewards.Error, Is.Null);
            Assert.That(rewards.Points, Is.EqualTo("5"));
            Assert.That(rewards.Decimals, Is.EqualTo(-2));
        }

        [TestCase("{\"mode\":\"\\u12\"}")]
        [TestCase("{\"mode\":\"\\uzzzz\"}")]
        [TestCase("{\"mode\":\"points")]
        [TestCase("{\"mode\":\"points\\")]
        [TestCase("{\"mode\":}")]
        [TestCase("{\"mode\" \"points\"}")]
        [TestCase("{mode:\"points\"}")]
        [TestCase("{\"mode\":\"points\",\"x\":[1:2]}")]
        [TestCase("{\"mode\":\"points\",\"x\":[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[[]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]]}")]
        public void AMalformedAnswerIsAnInvalidAnswer(string body)
        {
            Assert.That(RewardsFor(body).Error, Is.EqualTo("invalid_answer"));
        }

        [Test]
        public void NestingUpToTheDepthLimitIsRead()
        {
            var rewards = RewardsFor("{\"mode\":\"points\",\"x\":" + new string('[', 30) + new string(']', 30) + "}");

            Assert.That(rewards.Mode, Is.EqualTo("points"));
        }

        [Test]
        public void AGuestAnswerWithoutAPlayerIdStillGivesASession()
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Of(201, "{\"accessToken\":\"a\",\"refreshToken\":\"r\"}"));

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Client.PlayerId, Is.Null);
            Assert.That(h.Platform.Store[Harness.SessionKey], Is.EqualTo("{\"playerId\":null,\"accessToken\":\"a\",\"refreshToken\":\"r\"}"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.Null);
        }
    }
}
