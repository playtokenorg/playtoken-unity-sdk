using System.Linq;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class BatchingTests
    {
        [TestCase(-3, 1)]
        [TestCase(0, 1)]
        [TestCase(1, 1)]
        [TestCase(5, 5)]
        [TestCase(50, 50)]
        [TestCase(51, 50)]
        [TestCase(1000, 50)]
        public void FlushAtIsClampedToOneThroughFiftyAndAFullBatchSendsAtOnce(int flushAt, int effective)
        {
            var h = Harness.Started(o => o.FlushAt = flushAt);

            h.Track(effective - 1);
            Assert.That(h.Events, Is.Empty);
            h.Track(1, "last");

            Assert.That(h.Events, Has.Count.EqualTo(1));
            Assert.That(h.Events.Single().EventCount, Is.EqualTo(effective));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
        }

        [Test]
        public void TheTimerSendsAfterTheIntervalAndALaterTrackDoesNotRestartIt()
        {
            var h = Harness.Started(o => o.FlushIntervalMs = 5000);
            var first = h.Client.Track("a");
            h.Platform.Advance(3000);
            var second = h.Client.Track("b");
            h.Platform.Advance(1999);
            Assert.That(h.Events, Is.Empty);

            h.Platform.Advance(1);

            Assert.That(h.Events.Single().EventIds, Is.EqualTo(new[] { first, second }));
            Assert.That(h.Platform.Delays, Is.EqualTo(new[] { 5000 }));
            Assert.That(h.Platform.PendingDelays, Is.EqualTo(0));
        }

        [TestCase(0)]
        [TestCase(-10)]
        public void AnIntervalOfZeroOrLessSendsOnTheNextTick(int interval)
        {
            var h = Harness.Started(o => o.FlushIntervalMs = interval);
            h.Client.Track("a");
            Assert.That(h.Events, Is.Empty);

            h.Platform.Advance(0);

            Assert.That(h.Events, Has.Count.EqualTo(1));
            Assert.That(h.Platform.Delays, Is.EqualTo(new[] { 0 }));
        }

        [Test]
        public void AnIdleClientArmsNoTimerAndSendsNothing()
        {
            var h = Harness.Started(o => o.FlushIntervalMs = 5000);
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            h.Platform.Advance(1_000_000);

            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest }));
            Assert.That(h.Platform.Delays, Is.Empty);

            h.Client.Track("a");
            h.Platform.Advance(5000);
            h.Platform.Advance(1_000_000);
            Assert.That(h.Events, Has.Count.EqualTo(1));
            Assert.That(h.Platform.Delays, Is.EqualTo(new[] { 5000 }));
        }

        [Test]
        public void AFlushDrainsTheQueueInBatchesOfFlushAt()
        {
            var h = Harness.Started(o => o.FlushAt = 3);
            var held = h.Platform.Hold(Paths.Events);
            var ids = h.Track(10);
            Assert.That(held.Started, Is.True);
            Assert.That(h.Client.Queued, Is.EqualTo(10));

            var flush = h.Client.Flush();
            Assert.That(flush.IsCompleted, Is.False);
            held.Release();

            Assert.That(h.Run(flush), Is.Null);
            Assert.That(h.Events.Select(e => e.EventCount), Is.EqualTo(new[] { 3, 3, 3, 1 }));
            Assert.That(h.SentIds, Is.EqualTo(ids));
            Assert.That(h.Platform.MaxEventsInFlight, Is.EqualTo(1));
        }

        [Test]
        public void AFlushDuringAFlushJoinsIt()
        {
            var h = Harness.Started();
            var held = h.Platform.Hold(Paths.Events);
            h.Track(2);

            var first = h.Client.Flush();
            var second = h.Client.Flush();
            held.Release();

            Assert.That(h.Run(first), Is.Null);
            Assert.That(h.Run(second), Is.Null);
            Assert.That(h.Events, Has.Count.EqualTo(1));
        }

        [Test]
        public void OrderIsKeptAcrossBatchesRetriesAndPerEventRetries()
        {
            var h = Harness.Started(o => { o.FlushAt = 4; o.RetryBaseMs = 1; });
            var held = h.Platform.Hold(Paths.Events);
            var ids = h.Track(10, "n");
            h.Platform.Reply(Paths.Events, Answer.Results("accepted"), Answer.Of(503));

            var flush = h.Client.Flush();
            held.Release(Answer.Results("accepted", "retry", "accepted", "accepted"));

            Assert.That(h.Run(flush), Is.Null);
            var batches = h.Events.Select(e => e.EventIds).ToList();
            Assert.That(batches, Has.Count.EqualTo(5));
            Assert.That(batches[0], Is.EqualTo(ids.Take(4)));
            Assert.That(batches[1], Is.EqualTo(new[] { ids[1] }));
            Assert.That(batches[2], Is.EqualTo(ids.Skip(4).Take(4)));
            Assert.That(batches[3], Is.EqualTo(ids.Skip(4).Take(4)));
            Assert.That(batches[4], Is.EqualTo(ids.Skip(8)));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void AFullQueueDropsTheOldestEvent(bool debug)
        {
            var h = Harness.Started(o => { o.FlushAt = 50; o.Debug = debug; });
            var held = h.Platform.Hold(Paths.Events);
            var ids = h.Track(1051);

            Assert.That(h.Client.Queued, Is.EqualTo(1050));
            Assert.That(h.Platform.Logs.Any(l => l.StartsWith("the queue is full")), Is.EqualTo(debug));

            var flush = h.Client.Flush();
            held.Release();
            Assert.That(h.Run(flush), Is.Null);

            var expected = ids.Take(50).Concat(ids.Skip(51)).ToList();
            Assert.That(h.SentIds, Is.EqualTo(expected));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
        }

        [Test]
        public void AFlushWithAnEmptyQueueSendsNothing()
        {
            var h = Harness.Started();

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Events, Is.Empty);
        }

        [Test]
        public void TrackBeforeStartIsQueuedAndSentAfterTheGuestCall()
        {
            var h = new Harness();
            var id = h.Client.Track("early");

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest, Paths.Events }));
            Assert.That(h.SentIds, Is.EqualTo(new[] { id }));
        }

        [Test]
        public void AFlushWithoutStartCreatesTheSession()
        {
            var h = new Harness();
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest, Paths.Events }));
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
        }
    }
}
