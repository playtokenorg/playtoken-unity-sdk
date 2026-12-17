using System.Linq;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class BatchingTests
    {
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
        }

        [Test]
        public void ConcurrentFlushesKeepBatchOrderAcrossRetries()
        {
            var h = Harness.Started(o => { o.FlushAt = 4; o.RetryBaseMs = 1; });
            var held = h.Platform.Hold(Paths.Events);
            var ids = h.Track(10, "n");
            h.Platform.Reply(Paths.Events, Answer.Results("accepted"), Answer.Of(503));

            var flush = h.Client.Flush();
            var joined = h.Client.Flush();
            Assert.That(joined.IsCompleted, Is.False);
            held.Release(Answer.Results("accepted", "retry", "accepted", "accepted"));

            Assert.That(h.Run(flush), Is.Null);
            Assert.That(h.Run(joined), Is.Null);
            Assert.That(h.Platform.MaxEventsInFlight, Is.EqualTo(1));
            var batches = h.Events.Select(e => e.EventIds).ToList();
            Assert.That(batches, Has.Count.EqualTo(5));
            Assert.That(batches[0], Is.EqualTo(ids.Take(4)));
            Assert.That(batches[1], Is.EqualTo(new[] { ids[1] }));
            Assert.That(batches[2], Is.EqualTo(ids.Skip(4).Take(4)));
            Assert.That(batches[3], Is.EqualTo(ids.Skip(4).Take(4)));
            Assert.That(batches[4], Is.EqualTo(ids.Skip(8)));
        }
    }
}
