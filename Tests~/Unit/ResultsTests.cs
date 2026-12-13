using System.Linq;
using System.Text.Json;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class ResultsTests
    {
        [Test]
        public void PerEventResultsDecideWhichEventsStayInTheBatch()
        {
            var h = Harness.Started(o => o.FlushAt = 50);
            h.Platform.Reply(Paths.Events, Answer.Results("accepted", "duplicate", "rejected:invalid_name", "retry"));
            var ids = h.Track(4);

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            var events = h.Events;
            Assert.That(events, Has.Count.EqualTo(2));
            Assert.That(events[0].EventIds, Is.EqualTo(ids));
            Assert.That(events[1].EventIds, Is.EqualTo(new[] { ids[3] }));
            Assert.That(events[1].Header("PlayToken-Request-Id"), Is.EqualTo(events[0].Header("PlayToken-Request-Id")));
            Assert.That(events[1].Header("PlayToken-Attempt"), Is.EqualTo("2"));
            var stats = h.Client.Stats;
            Assert.That(stats.Accepted, Is.EqualTo(2));
            Assert.That(stats.Duplicate, Is.EqualTo(1));
            Assert.That(stats.Rejected, Is.EqualTo(1));
            Assert.That(stats.Retry, Is.EqualTo(1));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("event rejected: invalid_name"));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
        }

        [TestCase("{\"results\":[{\"status\":\"accepted\"}]}")]
        [TestCase("{\"results\":[{\"status\":\"accepted\"},{\"status\":\"accepted\"},{\"status\":\"accepted\"}]}")]
        [TestCase("<html>Wi-Fi login</html>")]
        [TestCase("{}")]
        [TestCase("{\"results\":\"none\"}")]
        [TestCase("")]
        [TestCase(null)]
        public void ASuccessWhoseResultsDoNotMatchTheBatchKeepsItAndTriesAgain(string body)
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(200, body));
            var ids = h.Track(2);

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            var events = h.Events;
            Assert.That(events, Has.Count.EqualTo(2));
            Assert.That(events[1].EventIds, Is.EqualTo(ids));
            Assert.That(events[1].Header("PlayToken-Request-Id"), Is.EqualTo(events[0].Header("PlayToken-Request-Id")));
            Assert.That(h.Backoffs, Has.Count.EqualTo(1));
            Assert.That(h.Client.Stats.Accepted, Is.EqualTo(2));
            Assert.That(h.Platform.Logs, Has.Some.StartsWith("kept 2 events because the answer had"));
        }

        [TestCase("missing ID")]
        [TestCase("duplicate ID")]
        [TestCase("unknown ID")]
        [TestCase("unknown status")]
        public void SameLengthMalformedResultsKeepEveryEventAndLeaveStatsUnchanged(string variant)
        {
            var h = Harness.Started();
            var ids = h.Track(2);
            var secondId = variant switch
            {
                "missing ID" => null,
                "duplicate ID" => ids[0],
                "unknown ID" => "unrelated-event",
                _ => ids[1],
            };
            var status = variant == "unknown status" ? "bogus" : "accepted";
            var answer = JsonSerializer.Serialize(new
            {
                results = new[] { new { id = ids[0], status = "rejected" }, new { id = secondId, status } },
            });
            h.Platform.Reply(Paths.Events, Answer.Of(202, answer));
            var retry = h.Platform.Hold(Paths.Events);
            var sending = h.Client.Flush();

            Assert.That(h.Client.Queued, Is.EqualTo(2));
            Assert.That(h.Client.Stats.Rejected, Is.Zero);
            Assert.That(h.Client.Stats.Accepted, Is.Zero);
            Assert.That(h.Platform.AdvanceToNextDelay(), Is.True);
            Assert.That(retry.Started, Is.True);
            Assert.That(retry.Request.EventIds, Is.EqualTo(ids));
            Assert.That(retry.Request.Header("PlayToken-Request-Id"), Is.EqualTo(h.Events[0].Header("PlayToken-Request-Id")));

            retry.Release();
            Assert.That(h.Run(sending), Is.Null);
            Assert.That(h.Client.Stats.Accepted, Is.EqualTo(2));
            Assert.That(h.Client.Stats.Rejected, Is.Zero);
            Assert.That(h.Client.Queued, Is.Zero);
        }

        [Test]
        public void ReorderedResultsSettleTheCorrespondingIds()
        {
            var h = Harness.Started();
            var ids = h.Track(2);
            var answer = JsonSerializer.Serialize(new
            {
                results = new[] { new { id = ids[1], status = "retry" }, new { id = ids[0], status = "accepted" } },
            });
            h.Platform.Reply(Paths.Events, Answer.Of(202, answer));

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Events[1].EventIds, Is.EqualTo(new[] { ids[1] }));
            Assert.That(h.Client.Stats.Accepted, Is.EqualTo(2));
            Assert.That(h.Client.Stats.Retry, Is.EqualTo(1));
        }

        [Test]
        public void OptingOutWhileTheReceiptIsReportedLeavesCountersUnchanged()
        {
            var h = Harness.Started();
            h.Client.Track("a");
            h.Platform.OnLog = message =>
            {
                if (message.StartsWith("events answered ", System.StringComparison.Ordinal))
                    h.Client.Enabled = false;
            };

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("disabled"));
            Assert.That(h.Events, Has.Count.EqualTo(1));
            Assert.That(h.Client.Stats.Accepted, Is.Zero);
            Assert.That(h.Client.Queued, Is.Zero);
        }

        [Test]
        public void ABatchTheServerKeepsAskingToRetryEndsTheFlushWithRetry()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.ReplyTimes(Paths.Events, 8, () => Answer.Results("retry"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("retry"));
            Assert.That(h.Client.Stats.Retry, Is.EqualTo(8));
            Assert.That(h.Client.Queued, Is.EqualTo(1));
        }

        [Test]
        public void AnyTwoHundredStatusCountsAsSuccess()
        {
            var h = Harness.Started();
            var id = h.Client.Track("a");
            h.Platform.Reply(Paths.Events, Answer.Of(207, $"{{\"results\":[{{\"id\":\"{id}\",\"status\":\"accepted\"}}]}}"));

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Events, Has.Count.EqualTo(1));
        }

        [Test]
        public void StatsAddUpAcrossBatchesAndStartAtZero()
        {
            var h = Harness.Started(o => o.FlushAt = 2);
            var empty = h.Client.Stats;
            Assert.That(new[] { empty.Accepted, empty.Duplicate, empty.Rejected, empty.Retry }, Is.All.EqualTo(0));
            h.Platform.Reply(Paths.Events, Answer.Results("accepted", "duplicate"), Answer.Results("rejected", "accepted"));
            h.Track(4);

            var stats = h.Client.Stats;
            Assert.That(stats.Accepted, Is.EqualTo(2));
            Assert.That(stats.Duplicate, Is.EqualTo(1));
            Assert.That(stats.Rejected, Is.EqualTo(1));
            Assert.That(stats.Retry, Is.EqualTo(0));
            Assert.That(h.Client.Stats, Is.Not.SameAs(stats));
        }
    }

    public class EnabledTests
    {
        [Test]
        public void DisablingDropsTheQueueIgnoresTrackAndReEnablingResumesWithNewEventsOnly()
        {
            var h = Harness.Started();
            h.Track(3);
            Assert.That(h.Client.Enabled, Is.True);

            h.Client.Enabled = false;

            Assert.That(h.Client.Enabled, Is.False);
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Client.Track("ignored"), Is.Null);
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("disabled"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("disabled"));
            Assert.That(h.Run(h.Client.PortalLink()).Error, Is.EqualTo("disabled"));
            Assert.That(h.Run(h.Client.SpendPoints("1", "r", "k")).Error, Is.EqualTo("disabled"));
            Assert.That(h.Events, Is.Empty);

            h.Client.Enabled = true;
            var id = h.Client.Track("new");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.SentIds, Is.EqualTo(new[] { id }));
        }

        [Test]
        public void DisablingDuringASendIgnoresItsAnswerAndDropsThePendingBatch()
        {
            var h = Harness.Started();
            var held = h.Platform.Hold(Paths.Events);
            h.Track(2);
            var flush = h.Client.Flush();
            Assert.That(h.Client.Queued, Is.EqualTo(2));

            h.Client.Enabled = false;
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            held.Release();

            Assert.That(h.Run(flush), Is.EqualTo("disabled"));
            Assert.That(h.Client.Stats.Accepted, Is.EqualTo(0));
            Assert.That(h.Events, Has.Count.EqualTo(1));
        }

        [Test]
        public void DisablingDuringABackoffEndsTheFlush()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(503));
            h.Client.Track("a");
            var flush = h.Client.Flush();
            Assert.That(flush.IsCompleted, Is.False);

            h.Client.Enabled = false;

            Assert.That(h.Run(flush), Is.EqualTo("disabled"));
            Assert.That(h.Events, Has.Count.EqualTo(1));
        }

        [Test]
        public void DisablingDuringARefreshEndsTheFlush()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(401));
            var refresh = h.Platform.Hold(Paths.Refresh);
            h.Client.Track("a");
            var flush = h.Client.Flush();

            h.Client.Enabled = false;
            refresh.Release();

            Assert.That(h.Run(flush), Is.EqualTo("disabled"));
            Assert.That(h.Events, Has.Count.EqualTo(1));
        }

        [Test]
        public void TheTimerOfADisabledClientSendsNothing()
        {
            var h = Harness.Started(o => o.FlushIntervalMs = 5000);
            h.Client.Track("a");
            h.Client.Enabled = false;

            h.Platform.Advance(10000);

            Assert.That(h.Events, Is.Empty);
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("automatic flush failed: disabled"));
        }

        [Test]
        public void AnEventWhoseWritingTurnsTheSdkOffIsNotQueued()
        {
            var h = Harness.Started();
            var disable = new System.Collections.Generic.Dictionary<string, object> { ["v"] = new SideEffect(() => h.Client.Enabled = false) };
            var stop = new System.Collections.Generic.Dictionary<string, object> { ["v"] = new SideEffect(() => h.Client.Stop()) };

            Assert.That(h.Client.Track("a", disable), Is.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            h.Client.Enabled = true;
            Assert.That(h.Client.Track("b", stop), Is.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(0));
        }

        [Test]
        public void StopIsPermanent()
        {
            var h = Harness.Started();
            h.Track(2);

            h.Client.Stop();
            h.Client.Enabled = true;

            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Client.Track("a"), Is.Null);
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("disabled"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("disabled"));
            Assert.That(h.Platform.Requests, Has.Count.EqualTo(1));
        }
    }
}
