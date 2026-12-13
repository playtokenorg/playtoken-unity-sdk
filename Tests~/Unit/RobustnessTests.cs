using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PlayTokenSdk;

namespace PlayTokenUnitTests
{
    public class CreateTests
    {
        static PlayTokenOptions Options(string url) => new PlayTokenOptions { ApiUrl = url };

        [TestCase(null)]
        [TestCase("")]
        [TestCase("pe pk")]
        [TestCase("pé")]
        [TestCase("\tkey")]
        [TestCase("key\n")]
        [TestCase("key\u007f")]
        public void ABadKeyGivesNoClient(string key)
        {
            Assert.That(PlayTokenClient.Create(key, Options("http://api.test"), new ScriptedPlatform()), Is.Null);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("ftp://api.test")]
        [TestCase("localhost:8080")]
        [TestCase("/v1")]
        [TestCase("api.test")]
        [TestCase("http://")]
        [TestCase("mailto:a@b.test")]
        [TestCase("file:///tmp/x")]
        public void ABadApiUrlGivesNoClient(string url)
        {
            Assert.That(PlayTokenClient.Create(Harness.Key, Options(url), new ScriptedPlatform()), Is.Null);
        }

        [Test]
        public void MissingOptionsOrPlatformGiveNoClient()
        {
            Assert.That(PlayTokenClient.Create(Harness.Key, null, new ScriptedPlatform()), Is.Null);
            Assert.That(PlayTokenClient.Create(Harness.Key, Options("http://api.test"), null), Is.Null);
        }

        [TestCase("http://localhost:8080")]
        [TestCase("https://api.test/")]
        [TestCase("HTTPS://API.TEST")]
        public void AValidKeyAndUrlGiveAClient(string url)
        {
            Assert.That(PlayTokenClient.Create("pt_pk_test_~!", Options(url), new ScriptedPlatform()), Is.Not.Null);
        }

        [Test]
        public void TheDefaultsMatchTheReadme()
        {
            var options = new PlayTokenOptions();

            Assert.That(options.FlushAt, Is.EqualTo(20));
            Assert.That(options.FlushIntervalMs, Is.EqualTo(5000));
            Assert.That(options.RetryBaseMs, Is.EqualTo(1000));
            Assert.That(options.Debug, Is.False);
            Assert.That(options.ApiUrl, Is.Null);
        }

        [Test]
        public void TheVersionMatchesPackageJson()
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            string path = null;
            for (; directory != null && path == null; directory = directory.Parent)
            {
                var candidate = Path.Combine(directory.FullName, "package.json");
                if (File.Exists(candidate) && (string)JsonNode.Parse(File.ReadAllText(candidate))["name"] == "com.playtoken.sdk") path = candidate;
            }

            Assert.That(path, Is.Not.Null, "packages/sdk-unity/package.json not found above " + AppContext.BaseDirectory);
            Assert.That(PlayTokenClient.Version, Is.EqualTo((string)JsonNode.Parse(File.ReadAllText(path))["version"]));
        }
    }

    public class ConcurrencyTests
    {
        [Test]
        public void TrackFromManyThreadsAtOnceLosesNothingAndNeverThrows()
        {
            const int threads = 8, perThread = 125;
            var h = Harness.Started(o => o.FlushAt = 50);
            var ids = new List<string>[threads];
            var errors = new ConcurrentQueue<Exception>();
            var start = new Barrier(threads);
            var workers = Enumerable.Range(0, threads).Select(t => new Thread(() =>
            {
                var mine = ids[t] = new List<string>();
                start.SignalAndWait();
                for (var i = 0; i < perThread; i++)
                {
                    try { mine.Add(h.Client.Track("t" + t, new Dictionary<string, object> { ["i"] = i, ["t"] = t })); }
                    catch (Exception e) { errors.Enqueue(e); }
                }
            })).ToList();

            workers.ForEach(w => w.Start());
            workers.ForEach(w => w.Join());
            Assert.That(h.Run(h.Client.Flush()), Is.Null);

            Assert.That(errors, Is.Empty);
            var all = ids.SelectMany(l => l).ToList();
            Assert.That(all, Has.Count.EqualTo(threads * perThread));
            Assert.That(all.Contains(null), Is.False);
            var sent = h.SentIds;
            Assert.That(sent, Is.EquivalentTo(all));
            Assert.That(sent, Is.Unique);
            var position = sent.Select((id, index) => (id, index)).ToDictionary(p => p.id, p => p.index);
            foreach (var mine in ids) Assert.That(mine.Select(id => position[id]), Is.Ordered);
            Assert.That(h.Platform.MaxEventsInFlight, Is.EqualTo(1));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Client.Stats.Accepted, Is.EqualTo(threads * perThread));
        }

        [Test]
        public void TrackWhileAnotherThreadTogglesEnabledAndPersistsNeverThrows()
        {
            var h = Harness.Started(o => o.FlushAt = 50);
            var errors = new ConcurrentQueue<Exception>();
            var running = true;
            var tracker = new Thread(() =>
            {
                for (var count = 0; count < 20000 && Volatile.Read(ref running); count++)
                {
                    try { h.Client.Track("busy"); _ = h.Client.Queued; _ = h.Client.Stats; }
                    catch (Exception e) { errors.Enqueue(e); }
                }
            });

            tracker.Start();
            for (var i = 0; i < 300; i++)
            {
                try { h.Client.Enabled = i % 2 == 0; h.Client.Persist(); Assert.That(h.Client.Queued, Is.LessThanOrEqualTo(1050)); }
                catch (Exception e) { errors.Enqueue(e); }
            }
            Volatile.Write(ref running, false);
            tracker.Join();
            h.Client.Enabled = true;

            Assert.That(errors, Is.Empty);
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(0));
        }
    }

    public class PlatformFaultTests
    {
        static void Exercise(Harness h, string expectedCode, bool expectSent)
        {
            string startCode = null;
            Assert.DoesNotThrow(() => startCode = h.Run(h.Client.Start()));
            Assert.DoesNotThrow(() => h.Client.Track("a", new Dictionary<string, object> { ["v"] = 1 }));
            string flushCode = null;
            Assert.DoesNotThrow(() => flushCode = h.Run(h.Client.Flush()));
            PlayTokenRewards rewards = null;
            Assert.DoesNotThrow(() => rewards = h.Run(h.Client.Rewards()));
            Assert.DoesNotThrow(() => h.Run(h.Client.PortalLink()));
            Assert.DoesNotThrow(() => h.Run(h.Client.SpendPoints("1", "r", "k")));
            Assert.DoesNotThrow(() => h.Client.Persist());
            Assert.DoesNotThrow(() => h.Client.Enabled = false);
            Assert.DoesNotThrow(() => h.Client.Stop());
            Assert.That(startCode, Is.EqualTo(expectedCode));
            Assert.That(flushCode, Is.EqualTo(expectedCode));
            Assert.That(rewards.Error, Is.EqualTo(expectedCode));
            Assert.That(h.Platform.Requests.Any(), Is.EqualTo(expectSent));
        }

        [TestCase(Fault.Throw)]
        [TestCase(Fault.NullTask)]
        [TestCase(Fault.NullResult)]
        [TestCase(Fault.Faulted)]
        public void ASendThatFailsIsANetworkError(Fault fault)
        {
            var h = new Harness(o => o.RetryBaseMs = 1);
            foreach (var path in new[] { Paths.Guest, Paths.Events, Paths.Rewards, Paths.Handoff, Paths.Spend })
                h.Platform.ReplyTimes(path, 20, () => Answer.With(fault));

            Exercise(h, "network_error", true);
            Assert.That(h.Platform.Logs.Any(l => l.StartsWith("send failed") || l.StartsWith("guest answered 0")), Is.True);
        }

        [Test]
        public void AClientNameThatThrowsIsANetworkError()
        {
            var h = new Harness(o => o.RetryBaseMs = 1);
            h.Platform.ThrowOnClient = true;

            Exercise(h, "network_error", false);
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("send failed: client"));
        }

        [TestCase(DelayFault.Throw)]
        [TestCase(DelayFault.NullTask)]
        [TestCase(DelayFault.Faulted)]
        public void ADelayThatFailsRetriesWithoutWaiting(DelayFault fault)
        {
            var h = Harness.Started(o => o.FlushIntervalMs = 5000);
            h.Platform.DelayFault = fault;
            h.Platform.ReplyTimes(Paths.Events, 3, () => Answer.Of(503));

            Assert.DoesNotThrow(() => h.Client.Track("a"));
            var flush = h.Client.Flush();

            Assert.That(flush.IsCompleted, Is.True);
            Assert.That(flush.Result, Is.Null);
            Assert.That(h.Events, Has.Count.EqualTo(4));
            if (fault != DelayFault.NullTask) Assert.That(h.Platform.Logs, Has.Some.StartsWith("delay failed"));
        }

        [Test]
        public void ATimerWhoseDelayFailsFlushesAtOnce()
        {
            var h = Harness.Started(o => o.FlushIntervalMs = 5000);
            h.Platform.DelayFault = DelayFault.Throw;

            h.Client.Track("a");

            Assert.That(h.Events, Has.Count.EqualTo(1));
        }

        [Test]
        public void ALoadThatThrowsMeansNoStoredSessionAndNoSavedQueue()
        {
            var platform = new ScriptedPlatform();
            platform.Store[Harness.SessionKey] = "{\"playerId\":\"p\",\"accessToken\":\"a\",\"refreshToken\":\"r\"}";
            platform.Store[Harness.QueueKey] = "[\"{\\\"id\\\":\\\"01\\\"}\"]";
            platform.ThrowOnLoad = true;
            var h = new Harness(platform: platform);

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest }));
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("load failed: load"));
        }

        [Test]
        public void ASaveThatThrowsKeepsTheSessionInMemory()
        {
            var h = new Harness();
            h.Platform.ThrowOnSave = true;

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            h.Client.Track("a");
            Assert.DoesNotThrow(() => h.Client.Persist());
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
            Assert.That(h.Platform.Store, Is.Empty);
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("save failed: save"));
        }

        [Test]
        public void ALogThatThrowsIsIgnored()
        {
            var h = new Harness();
            h.Platform.ThrowOnLog = true;

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Client.Track(""), Is.Null);
            Assert.That(h.Client.Track("a"), Is.Not.Null);
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
        }

        [Test]
        public void NothingIsLoggedWhenDebugIsOff()
        {
            var h = new Harness(o => o.Debug = false);
            h.Platform.Reply(Paths.Events, Answer.Of(503));

            h.Run(h.Client.Start());
            h.Client.Track("");
            h.Client.Track("a");
            h.Run(h.Client.Flush());

            Assert.That(h.Platform.Logs, Is.Empty);
        }

        [Test]
        public void LogsNeverHoldTheKeyTokensOrBodies()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(401));
            h.Client.Track("secret_event_name", new Dictionary<string, object> { ["p"] = "secret-value" });
            h.Run(h.Client.Flush());
            h.Run(h.Client.SpendPoints("1", "secret-reason", "secret-key"));

            foreach (var line in h.Platform.Logs)
            {
                Assert.That(line, Does.Not.Contain(Harness.Key));
                Assert.That(line, Does.Not.Contain("at-"));
                Assert.That(line, Does.Not.Contain("rt-"));
                Assert.That(line, Does.Not.Contain("secret"));
            }
        }
    }

    public class PlatformContextTests
    {
        static T Drive<T>(Harness h, ManualContext context, Task<T> task)
        {
            for (var steps = 0; steps < 1000 && !task.IsCompleted; steps++)
            {
                context.Pump();
                if (!task.IsCompleted && context.Waiting == 0) h.Platform.AdvanceToNextDelay();
            }
            Assert.That(task.IsCompleted, Is.True);
            return task.Result;
        }

        [Test]
        public void CallsFromAnotherThreadRunOnThePlatformContext()
        {
            var context = new ManualContext();
            var h = new Harness(o => { o.FlushAt = 2; o.RetryBaseMs = 1; }, context: context);
            h.Platform.Wake = context.Pump;

            var start = h.Client.Start();
            Assert.That(start.IsCompleted, Is.False);
            Assert.That(h.Platform.Requests, Is.Empty);
            Assert.That(Drive(h, context, start), Is.Null);

            h.Platform.Reply(Paths.Events, Answer.Of(503));
            h.Client.Track("a");
            h.Client.Track("b");
            Assert.That(h.Events, Is.Empty);
            context.Pump();
            Assert.That(h.Events, Has.Count.EqualTo(1));
            Assert.That(Drive(h, context, h.Client.Flush()), Is.Null);
            Assert.That(h.Events, Has.Count.EqualTo(2));

            Assert.That(Drive(h, context, h.Client.Rewards()).Error, Is.Null);
            foreach (var request in h.Platform.Requests) Assert.That(request.Context, Is.SameAs(context), request.Path);

            h.Client.Track("c");
            h.Client.Persist();
            Assert.That(h.SavedQueue(), Has.Count.EqualTo(1));
            h.Client.Enabled = false;
            Assert.That(h.SavedQueue(), Has.Count.EqualTo(1));
            context.Pump();
            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
        }

        [Test]
        public void ACallMadeOnThePlatformContextRunsInline()
        {
            var context = new ManualContext();
            var h = new Harness(context: context);
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var start = h.Client.Start();
                Assert.That(start.IsCompleted, Is.True);
                Assert.That(h.Platform.Requests, Has.Count.EqualTo(1));
            }
            finally { SynchronizationContext.SetSynchronizationContext(h.TestThread); }
        }

        [Test]
        public void APlatformThatRefusesToScheduleRestoredEventsReturnsAnError()
        {
            var earlier = Harness.Started();
            var id = earlier.Client.Track("saved");
            earlier.Client.Persist();
            var context = new ManualContext { RejectNextSchedule = true };
            var h = new Harness(platform: new ScriptedPlatform(earlier.Platform.Store), context: context);

            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                Assert.That(h.Run(h.Client.Start()), Is.EqualTo("internal_error"));
                Assert.That(h.Events, Is.Empty);
                Assert.That(h.SavedQueue().Select(Harness.IdOf), Is.EqualTo(new[] { id }));
            }
            finally { SynchronizationContext.SetSynchronizationContext(h.TestThread); }
        }

        [Test]
        public void APlatformThatRefusesTheAutomaticRetryTimerKeepsTheUnsentEvent()
        {
            var context = new ManualContext();
            var h = new Harness(o => { o.FlushAt = 1; o.RetryBaseMs = 1; }, context: context);
            h.Platform.Wake = context.Pump;
            Assert.That(Drive(h, context, h.Client.Start()), Is.Null);
            h.Platform.ReplyTimes(Paths.Events, 8, () => Answer.Of(503));
            h.Platform.OnLog = message =>
            {
                if (message == "events answered 503 for 1 events, attempt 8") context.RejectNextSchedule = true;
            };

            var id = h.Client.Track("retry_manually");
            context.Pump();
            while (h.Events.Count < 8) Assert.That(h.Platform.AdvanceToNextDelay(), Is.True);
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("automatic flush failed: the platform stopped accepting queued callbacks"));
            Assert.That(h.Client.Queued, Is.EqualTo(1));
            Assert.That(Drive(h, context, h.Client.Flush()), Is.Null);
            Assert.That(h.Events.Last().EventIds, Is.EqualTo(new[] { id }));
        }

        [Test]
        public void TheTimerIsPostedToThePlatformContext()
        {
            var context = new ManualContext();
            var h = new Harness(o => o.FlushIntervalMs = 5000, context: context);
            h.Platform.Wake = context.Pump;
            Drive(h, context, h.Client.Start());

            h.Client.Track("a");
            Assert.That(h.Platform.PendingDelays, Is.EqualTo(0));
            context.Pump();
            Assert.That(h.Platform.PendingDelays, Is.EqualTo(1));
            h.Platform.Advance(5000);
            context.Pump();

            Assert.That(h.Events, Has.Count.EqualTo(1));
            Assert.That(h.Events.Single().Context, Is.SameAs(context));
        }
    }
}
