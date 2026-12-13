using System;
using System.Linq;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class RetryTests
    {
        [TestCase(0)]
        [TestCase(408)]
        [TestCase(429)]
        [TestCase(500)]
        [TestCase(503)]
        [TestCase(599)]
        public void RetryableAnswersAreSentAgainAfterABackoff(int status)
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(status));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Events, Has.Count.EqualTo(2));
            Assert.That(h.Backoffs, Has.Count.EqualTo(1));
            Assert.That(h.Backoffs[0], Is.InRange(0, 2000));
            Assert.That(h.Client.Stats.Accepted, Is.EqualTo(1));
        }

        [Test]
        public void BackoffIsBoundedByBaseTimesTwoToTheFailureCountAndSixtySeconds()
        {
            var h = Harness.Started();
            h.Platform.ReplyTimes(Paths.Events, 8, () => Answer.Of(503));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));
            var waits = h.Backoffs;
            Assert.That(waits, Has.Count.EqualTo(7));
            for (var k = 1; k <= 7; k++) Assert.That(waits[k - 1], Is.InRange(0, Math.Min(60000, 1000 << k)), "wait " + k);
        }

        [Test]
        public void BackoffIsRandom()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 60000);
            h.Platform.ReplyTimes(Paths.Events, 8, () => Answer.Of(503));
            h.Client.Track("a");

            h.Run(h.Client.Flush());
            var waits = h.Backoffs;
            Assert.That(waits, Has.Count.EqualTo(7));
            Assert.That(waits.Max(), Is.LessThanOrEqualTo(60000));
            Assert.That(waits.Distinct().Count(), Is.GreaterThan(1));
        }

        [TestCase(0)]
        [TestCase(-5)]
        public void ARetryBaseBelowOneIsRaisedToOne(int retryBase)
        {
            var h = Harness.Started(o => o.RetryBaseMs = retryBase);
            h.Platform.ReplyTimes(Paths.Events, 8, () => Answer.Of(503));
            h.Client.Track("a");

            h.Run(h.Client.Flush());
            var waits = h.Backoffs;
            for (var k = 1; k <= 7; k++) Assert.That(waits[k - 1], Is.InRange(0, 1 << k));
        }

        [Test]
        public void TheFailureCountRunsAcrossFlushesAndResetsWhenABatchIsAccepted()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.ReplyTimes(Paths.Events, 16, () => Answer.Of(503));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));
            var firstFlush = h.Backoffs.Count;
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));
            var secondFlush = h.Backoffs.Skip(firstFlush).ToList();
            Assert.That(secondFlush, Has.Count.EqualTo(7));
            for (var k = 0; k < 7; k++) Assert.That(secondFlush[k], Is.InRange(0, 1 << (8 + k)));
            Assert.That(secondFlush.Max(), Is.GreaterThan(128));

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            var beforeReset = h.Backoffs.Count;
            h.Platform.Reply(Paths.Events, Answer.Of(503));
            h.Client.Track("b");
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Backoffs.Skip(beforeReset).Single(), Is.InRange(0, 2));
        }

        [Test]
        public void AHugeRetryBaseNeverOverflowsTheSixtySecondCap()
        {
            var h = Harness.Started(o => o.RetryBaseMs = int.MaxValue);
            h.Platform.ReplyTimes(Paths.Events, 24, () => Answer.Of(503));
            h.Client.Track("a");

            for (var i = 0; i < 3; i++) h.Run(h.Client.Flush());

            Assert.That(h.Backoffs, Has.Count.EqualTo(21));
            foreach (var wait in h.Backoffs) Assert.That(wait, Is.InRange(0, 60000));
        }

        [Test]
        public void RetryAfterRaisesTheWait()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.Reply(Paths.Events, Answer.Of(429, null, "3"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Backoffs, Is.EqualTo(new[] { 3000 }));
        }

        [TestCase("120")]
        [TestCase("86400")]
        public void RetryAfterIsCappedAtSixtySeconds(string retryAfter)
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.Reply(Paths.Events, Answer.Of(503, null, retryAfter));
            h.Client.Track("a");

            h.Run(h.Client.Flush());
            Assert.That(h.Backoffs, Is.EqualTo(new[] { 60000 }));
        }

        [TestCase("abc")]
        [TestCase("1.5")]
        [TestCase("-2")]
        [TestCase(" 5")]
        [TestCase("")]
        [TestCase("Wed, 21 Oct 2026 07:28:00 GMT")]
        public void AnUnreadableRetryAfterIsIgnored(string retryAfter)
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.Reply(Paths.Events, Answer.Of(429, null, retryAfter));
            h.Client.Track("a");

            h.Run(h.Client.Flush());
            Assert.That(h.Backoffs.Single(), Is.InRange(0, 2));
        }

        [Test]
        public void TheRetryAfterOfAFlushsLastAttemptIsWaitedAtTheStartOfTheNextFlush()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.ReplyTimes(Paths.Events, 7, () => Answer.Of(503));
            h.Platform.Reply(Paths.Events, Answer.Of(503, null, "7"));
            h.Client.Track("a");
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));
            var waitsSoFar = h.Backoffs.Count;

            var next = h.Client.Flush();

            Assert.That(next.IsCompleted, Is.False);
            Assert.That(h.Events, Has.Count.EqualTo(8));
            Assert.That(h.Backoffs.Skip(waitsSoFar), Is.EqualTo(new[] { 7000 }));
            h.Platform.Advance(6999);
            Assert.That(h.Events, Has.Count.EqualTo(8));
            h.Platform.Advance(1);
            Assert.That(h.Run(next), Is.Null);
            Assert.That(h.Events, Has.Count.EqualTo(9));
        }

        [Test]
        public void ARetryAfterOnTheGuestCallIsHonored()
        {
            var h = new Harness(o => o.RetryBaseMs = 1);
            h.Platform.Reply(Paths.Guest, Answer.Code(429, "rate_limited", "4"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest, Paths.Guest, Paths.Events }));
            Assert.That(h.Backoffs, Is.EqualTo(new[] { 4000 }));
        }

        [Test]
        public void ARetryAfterOnTheRefreshCallIsHonored()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Platform.Reply(Paths.Refresh, Answer.Of(503, null, "6"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Skip(1).Select(r => r.Path), Is.EqualTo(new[] { Paths.Events, Paths.Refresh, Paths.Events }));
            Assert.That(h.Backoffs, Is.EqualTo(new[] { 6000 }));
            Assert.That(h.Events.Last().Header("Authorization"), Is.EqualTo("Bearer at-1"));
        }

        [Test]
        public void AFlushMakesEightAttemptsThenTheBatchWaitsWithItsRequestIdAndAttempt()
        {
            var h = Harness.Started();
            h.Platform.ReplyTimes(Paths.Events, 9, () => Answer.Code(503, "unavailable"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("unavailable"));
            Assert.That(h.Events, Has.Count.EqualTo(8));
            Assert.That(h.Client.Queued, Is.EqualTo(1));
            Assert.That(h.Platform.PendingDelays, Is.EqualTo(1));

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            var events = h.Events;
            Assert.That(events, Has.Count.EqualTo(10));
            Assert.That(events.Select(e => e.Header("PlayToken-Attempt")), Is.EqualTo(Enumerable.Range(1, 10).Select(i => i.ToString())));
            Assert.That(events.Select(e => e.Header("PlayToken-Request-Id")).Distinct().Count(), Is.EqualTo(1));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
        }

        [Test]
        public void AFailedBatchIsRetriedByTheTimer()
        {
            var h = Harness.Started(o => { o.FlushIntervalMs = 5000; o.RetryBaseMs = 1; });
            h.Platform.ReplyTimes(Paths.Events, 8, () => Answer.Of(503));
            h.Client.Track("a");
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));

            for (var i = 0; i < 20 && h.Client.Queued > 0; i++) h.Platform.AdvanceToNextDelay();

            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Events, Has.Count.EqualTo(9));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("events answered 200 for 1 events, attempt 9"));
        }

        [TestCase(400, "invalid_request", "invalid_request")]
        [TestCase(403, null, "http_403")]
        [TestCase(404, "not_found", "not_found")]
        [TestCase(413, null, "http_413")]
        [TestCase(422, "invalid_events", "invalid_events")]
        public void AnotherClientErrorDropsTheBatchReturnsItsCodeAndLeavesTheRestQueued(int status, string code, string expected)
        {
            var h = Harness.Started(o => o.FlushAt = 2);
            var held = h.Platform.Hold(Paths.Events);
            var ids = h.Track(3);

            var flush = h.Client.Flush();
            held.Release(code == null ? Answer.Of(status) : Answer.Code(status, code));

            Assert.That(h.Run(flush), Is.EqualTo(expected));
            Assert.That(h.Events, Has.Count.EqualTo(1));
            Assert.That(h.Client.Queued, Is.EqualTo(1));
            Assert.That(h.Backoffs, Is.Empty);
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Events.Last().EventIds, Is.EqualTo(new[] { ids[2] }));
        }

        [Test]
        public void UpgradeRequiredStopsTheSdkAndDropsEverything()
        {
            var h = Harness.Started(o => o.FlushAt = 2);
            var held = h.Platform.Hold(Paths.Events);
            h.Track(5);

            var flush = h.Client.Flush();
            held.Release(Answer.Code(426, "whatever"));

            Assert.That(h.Run(flush), Is.EqualTo("sdk_upgrade_required"));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Client.Track("later"), Is.Null);
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("disabled"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("disabled"));
            Assert.That(h.Run(h.Client.Start()), Is.Null);
            h.Platform.Advance(Harness.LongInterval * 2L);
            Assert.That(h.Platform.Requests, Has.Count.EqualTo(2));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("stopped sending for this run: sdk_upgrade_required"));
        }

        [Test]
        public void UpgradeRequiredOnTheGuestCallStops()
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Of(426));

            Assert.That(h.Run(h.Client.Start()), Is.EqualTo("sdk_upgrade_required"));
            Assert.That(h.Client.Track("a"), Is.Null);
        }

        [TestCase(400)]
        [TestCase(401)]
        [TestCase(403)]
        [TestCase(404)]
        public void ARefusedGuestCallStopsTheSdk(int status)
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Code(status, "invalid_key"));

            Assert.That(h.Run(h.Client.Start()), Is.EqualTo("invalid_key"));
            Assert.That(h.Client.Track("a"), Is.Null);
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("disabled"));
            Assert.That(h.Platform.Requests, Has.Count.EqualTo(1));
        }

        [TestCase(0, "network_error")]
        [TestCase(408, "http_408")]
        [TestCase(429, "http_429")]
        [TestCase(502, "http_502")]
        public void ARetryableGuestFailureAtStartLeavesTheSdkRunning(int status, string expected)
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Of(status));

            Assert.That(h.Run(h.Client.Start()), Is.EqualTo(expected));
            Assert.That(h.Client.Track("a"), Is.Not.Null);
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest, Paths.Guest, Paths.Events }));
        }

        [Test]
        public void ASessionAnswerWithoutTokensIsAFailureThatIsRetried()
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Of(201, "{\"playerId\":\"p\"}"));

            Assert.That(h.Run(h.Client.Start()), Is.EqualTo("invalid_session_answer"));
            Assert.That(h.Client.PlayerId, Is.Null);
            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
        }

        [Test]
        public void AGuestThatKeepsFailingUsesUpTheFlushAttempts()
        {
            var h = new Harness(o => o.RetryBaseMs = 1);
            h.Platform.ReplyTimes(Paths.Guest, 8, () => Answer.Of(503));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));
            Assert.That(h.Platform.RequestsTo(Paths.Guest), Has.Count.EqualTo(8));
            Assert.That(h.Events, Is.Empty);
            Assert.That(h.Client.Queued, Is.EqualTo(1));
        }

        [Test]
        public void AGuestRefusedDuringAFlushStopsAndReturnsItsCode()
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Code(403, "key_revoked"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("key_revoked"));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
        }
    }
}
