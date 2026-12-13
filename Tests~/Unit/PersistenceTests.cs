using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class PersistenceTests
    {
        const int MaxSavedChars = 262144;
        const string StoredSession = "{\"playerId\":\"stored\",\"accessToken\":\"at-s\",\"refreshToken\":\"rt-s\"}";

        static ScriptedPlatform NewPlatform(Dictionary<string, string> store = null)
        {
            var platform = new ScriptedPlatform(store);
            platform.Store[Harness.SessionKey] = StoredSession;
            return platform;
        }

        static Harness Relaunch(Harness previous, System.Action<PlayTokenSdk.PlayTokenOptions> configure = null) =>
            new Harness(configure, new ScriptedPlatform(previous.Platform.Store));

        static string EventJson(string id, string name) => "{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"timestamp\":\"2026-12-11T12:00:00.000Z\"}";

        static string Saved(params string[] items) => new JsonArray(items.Select(i => (JsonNode)JsonValue.Create(i)).ToArray()).ToJsonString();

        [Test]
        public void PersistedEventsComeBackInOrderInAFreshClient()
        {
            var first = Harness.Started(platform: NewPlatform());
            var ids = first.Track(3);

            first.Client.Persist();

            Assert.That(first.SavedQueue().Select(Harness.IdOf), Is.EqualTo(ids));
            var second = Relaunch(first);
            Assert.That(second.Run(second.Client.Start()), Is.Null);
            Assert.That(second.Client.Queued, Is.EqualTo(3));
            Assert.That(second.Platform.Requests, Is.Empty);
            Assert.That(second.Platform.Logs, Has.Some.EqualTo("restored 3 events saved by an earlier run"));

            Assert.That(second.Run(second.Client.Flush()), Is.Null);
            Assert.That(second.SentIds, Is.EqualTo(ids));
            Assert.That(second.Platform.Store[Harness.QueueKey], Is.Empty);
        }

        [Test]
        public void PersistSavesTheBatchBeingSentBeforeTheQueue()
        {
            var h = Harness.Started(o => o.FlushAt = 2);
            var held = h.Platform.Hold(Paths.Events);
            var ids = h.Track(3);

            h.Client.Persist();

            Assert.That(h.SavedQueue().Select(Harness.IdOf), Is.EqualTo(ids));
            held.Release();
        }

        [Test]
        public void PersistOverwritesTheEarlierCopy()
        {
            var h = Harness.Started();
            var first = h.Track(2, "a");
            h.Client.Persist();
            var second = h.Track(1, "b");

            h.Client.Persist();

            Assert.That(h.SavedQueue().Select(Harness.IdOf), Is.EqualTo(first.Concat(second)));
        }

        [Test]
        public void RestoredEventsComeBeforeEventsTrackedBeforeStart()
        {
            var platform = NewPlatform();
            platform.Store[Harness.QueueKey] = Saved(EventJson("01", "old1"), EventJson("02", "old2"));
            var h = new Harness(platform: platform);
            var id = h.Client.Track("new");

            h.Run(h.Client.Start());
            h.Run(h.Client.Flush());

            Assert.That(h.SentIds, Is.EqualTo(new[] { "01", "02", id }));
        }

        [Test]
        public void RestoredEventsAreSentByTheTimer()
        {
            var platform = NewPlatform();
            platform.Store[Harness.QueueKey] = Saved(EventJson("01", "old1"));
            var h = new Harness(o => o.FlushIntervalMs = 5000, platform);

            h.Run(h.Client.Start());
            Assert.That(h.Events, Is.Empty);
            h.Platform.Advance(5000);

            Assert.That(h.SentIds, Is.EqualTo(new[] { "01" }));
            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
        }

        [Test]
        public void AFlushThatFailsKeepsTheSavedCopy()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            var ids = h.Track(2);
            h.Client.Persist();
            h.Platform.ReplyTimes(Paths.Events, 8, () => Answer.Of(503));

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));

            Assert.That(h.SavedQueue().Select(Harness.IdOf), Is.EqualTo(ids));
        }

        [Test]
        public void ADrainedFlushClearsTheSavedCopy()
        {
            var h = Harness.Started();
            h.Track(2);
            h.Client.Persist();
            var saves = h.Platform.Saves;

            Assert.That(h.Run(h.Client.Flush()), Is.Null);

            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
            Assert.That(h.Platform.Saves, Is.EqualTo(saves + 1));
            h.Track(1);
            h.Run(h.Client.Flush());
            Assert.That(h.Platform.Saves, Is.EqualTo(saves + 1));
        }

        [Test]
        public void DisablingClearsTheSavedCopy()
        {
            var h = Harness.Started();
            h.Track(2);
            h.Client.Persist();

            h.Client.Enabled = false;

            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
            h.Client.Persist();
            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
        }

        [Test]
        public void DisablingWithNothingSavedWritesNothing()
        {
            var h = Harness.Started();
            h.Track(2);
            var saves = h.Platform.Saves;

            h.Client.Enabled = false;

            Assert.That(h.Platform.Saves, Is.EqualTo(saves));
            Assert.That(h.Platform.Store.ContainsKey(Harness.QueueKey), Is.False);
        }

        [Test]
        public void ASavedCopyFoundWhileDisabledIsDropped()
        {
            var platform = NewPlatform();
            platform.Store[Harness.QueueKey] = Saved(EventJson("01", "old"));
            var h = new Harness(platform: platform);
            h.Client.Enabled = false;

            h.Run(h.Client.Start());

            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
            h.Client.Enabled = true;
            h.Run(h.Client.Flush());
            Assert.That(h.Events, Is.Empty);
        }

        [Test]
        public void CorruptOrForeignEntriesAreSkipped()
        {
            var platform = NewPlatform();
            platform.Store[Harness.QueueKey] = "[\"not json\",5,null,\"{\\\"name\\\":\\\"no id\\\"}\",\"[1]\",{\"id\":\"object\"}," + JsonValue.Create(EventJson("01", "good")).ToJsonString() + "]";
            var h = new Harness(platform: platform);

            h.Run(h.Client.Start());

            Assert.That(h.Client.Queued, Is.EqualTo(1));
            h.Run(h.Client.Flush());
            Assert.That(h.SentIds, Is.EqualTo(new[] { "01" }));
        }

        [TestCase("garbage")]
        [TestCase("{\"events\":[]}")]
        [TestCase("[]")]
        [TestCase("[1,2")]
        [TestCase("\"[]\"")]
        public void AnUnreadableSavedCopyIsClearedAndNothingIsRestored(string saved)
        {
            var platform = NewPlatform();
            platform.Store[Harness.QueueKey] = saved;
            var h = new Harness(platform: platform);

            h.Run(h.Client.Start());

            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
        }

        [Test]
        public void AnEmptySavedCopyIsNotWrittenAgain()
        {
            var platform = NewPlatform();
            platform.Store[Harness.QueueKey] = "";
            var h = new Harness(platform: platform);

            h.Run(h.Client.Start());

            Assert.That(h.Platform.Saves, Is.EqualTo(0));
        }

        [Test]
        public void PersistWithNothingQueuedAndNothingSavedWritesNothing()
        {
            var h = Harness.Started();
            var saves = h.Platform.Saves;

            h.Client.Persist();

            Assert.That(h.Platform.Saves, Is.EqualTo(saves));
            Assert.That(h.Platform.Store.ContainsKey(Harness.QueueKey), Is.False);
        }

        [Test]
        public void PersistAfterTheSavedEventsWereDroppedClearsTheSavedCopy()
        {
            var h = Harness.Started();
            h.Track(2);
            h.Client.Persist();
            h.Platform.Reply(Paths.Events, Answer.Code(400, "invalid_request"));
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("invalid_request"));
            Assert.That(h.SavedQueue(), Has.Count.EqualTo(2));

            h.Client.Persist();

            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
        }

        [Test]
        public void TheSavedCopyKeepsTheNewestEventsWithinTheCharacterCap()
        {
            var h = Harness.Started(o => o.FlushAt = 50);
            var properties = new Dictionary<string, object> { ["p"] = new string('x', 8000) };
            var ids = Enumerable.Range(0, 40).Select(i => h.Client.Track("big" + i.ToString("00"), properties)).ToList();

            h.Client.Persist();

            var saved = h.SavedQueue();
            var length = saved[0].Length;
            Assert.That(saved.Select(s => s.Length).Distinct(), Is.EqualTo(new[] { length }));
            Assert.That(saved, Has.Count.EqualTo(MaxSavedChars / length));
            Assert.That(saved.Select(Harness.IdOf), Is.EqualTo(ids.Skip(ids.Count - saved.Count)));
        }

        [Test]
        public void TheSavedValueStaysWithinTheCharacterCap()
        {
            var h = Harness.Started(o => o.FlushAt = 50);
            var properties = new Dictionary<string, object> { ["p"] = new string('"', 4000) };
            h.Track(40, "quotes", properties);

            h.Client.Persist();

            Assert.That(h.Platform.Store[Harness.QueueKey].Length, Is.LessThanOrEqualTo(MaxSavedChars));
        }

        [Test]
        public void RestoredAndNewEventsShareTheQueueCapAndTheOldestGo()
        {
            var platform = NewPlatform();
            platform.Store[Harness.QueueKey] = Saved(Enumerable.Range(0, 1000).Select(i => EventJson("old" + i, "old")).ToArray());
            var h = new Harness(platform: platform);
            var fresh = h.Track(5, "new");

            h.Run(h.Client.Start());

            Assert.That(h.Client.Queued, Is.EqualTo(1000));
            h.Run(h.Client.Flush());
            var sent = h.SentIds;
            Assert.That(sent.Take(2), Is.EqualTo(new[] { "old5", "old6" }));
            Assert.That(sent.Skip(995), Is.EqualTo(fresh));
        }

        [Test]
        public void RestoringMoreThanTheQueueCapKeepsTheNewestEvents()
        {
            var first = Harness.Started(platform: NewPlatform(), configure: o => o.FlushAt = 50);
            var held = first.Platform.Hold(Paths.Events);
            var ids = first.Track(1050);
            Assert.That(first.Client.Queued, Is.EqualTo(1050));
            first.Client.Persist();
            Assert.That(first.SavedQueue(), Has.Count.EqualTo(1050));

            var second = Relaunch(first);
            second.Run(second.Client.Start());
            second.Run(second.Client.Flush());

            Assert.That(second.SentIds, Is.EqualTo(ids.Skip(50)));
        }

        [Test]
        public void ThePersistKeyIsPerApiKey()
        {
            var h = Harness.Started();
            h.Track(1);

            h.Client.Persist();

            Assert.That(h.Platform.Store.Keys, Is.EquivalentTo(new[] { Harness.SessionKey, "playtoken.queue.pt_pk_test_unit" }));
        }
    }
}
