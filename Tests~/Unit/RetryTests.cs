using System.Linq;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class RetryTests
    {
        [Test]
        public void RetryAfterRaisesTheWaitUpToSixtySeconds()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.Reply(Paths.Events, Answer.Of(429, null, "3"), Answer.Of(503, null, "86400"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Backoffs, Is.EqualTo(new[] { 3000, 60000 }));
        }

        [Test]
        public void RetryAfterSurvivesExhaustingTheFlushBudget()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.ReplyTimes(Paths.Events, 7, () => Answer.Of(408));
            h.Platform.Reply(Paths.Events, Answer.Of(503, null, "7"));
            h.Client.Track("a");
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));
            var waits = h.Backoffs;
            Assert.That(waits, Has.Count.EqualTo(7));
            for (var i = 0; i < waits.Count; i++) Assert.That(waits[i], Is.InRange(0, 2 << i));

            var next = h.Client.Flush();

            Assert.That(next.IsCompleted, Is.False);
            Assert.That(h.Events, Has.Count.EqualTo(8));
            Assert.That(h.Backoffs.Skip(waits.Count), Is.EqualTo(new[] { 7000 }));
            h.Platform.Advance(6999);
            Assert.That(h.Events, Has.Count.EqualTo(8));
            h.Platform.Advance(1);
            Assert.That(h.Run(next), Is.Null);
            Assert.That(h.Events, Has.Count.EqualTo(9));
            Assert.That(h.Events.Select(e => e.Header("PlayToken-Request-Id")).Distinct().Count(), Is.EqualTo(1));
            Assert.That(h.Events.Last().Header("PlayToken-Attempt"), Is.EqualTo("9"));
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
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
            Assert.That(h.Events.Last().Header("Authorization"), Is.EqualTo("Bearer at-1"));
        }

        [Test]
        public void AnotherClientErrorDropsTheBatchReturnsItsCodeAndLeavesTheRestQueued()
        {
            var h = Harness.Started(o => o.FlushAt = 2);
            var held = h.Platform.Hold(Paths.Events);
            var ids = h.Track(3);

            var flush = h.Client.Flush();
            held.Release(Answer.Code(422, "invalid_events"));

            Assert.That(h.Run(flush), Is.EqualTo("invalid_events"));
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
        public void AGuestRefusedDuringAFlushStopsAndReturnsItsCode()
        {
            var h = new Harness(o => o.RetryBaseMs = 1);
            h.Platform.Reply(Paths.Guest, Answer.Code(429, "rate_limited", "4"), Answer.Code(403, "key_revoked"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("key_revoked"));
            Assert.That(h.Backoffs, Is.EqualTo(new[] { 4000 }));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
        }
    }
}
