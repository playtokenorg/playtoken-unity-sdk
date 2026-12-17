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

        static ScriptedPlatform NewPlatform()
        {
            var platform = new ScriptedPlatform();
            platform.Store[Harness.SessionKey] = StoredSession;
            return platform;
        }

        static Harness Relaunch(Harness previous, System.Action<PlayTokenSdk.PlayTokenOptions> configure = null) =>
            new Harness(configure, new ScriptedPlatform(previous.Platform.Store));

        static string EventJson(string id, string name) => "{\"id\":\"" + id + "\",\"name\":\"" + name + "\",\"timestamp\":\"2026-12-11T12:00:00.000Z\"}";

        static string Saved(params string[] items) => new JsonArray(items.Select(i => (JsonNode)JsonValue.Create(i)).ToArray()).ToJsonString();

        [Test]
        public void RestartSendsTheLatestSavedQueueInOrderOnTheTimer()
        {
            var first = Harness.Started(platform: NewPlatform());
            var ids = first.Track(2);
            first.Client.Persist();
            ids.Add(first.Client.Track("latest"));
            first.Client.Persist();

            Assert.That(first.Platform.Store.Keys, Is.EquivalentTo(new[] { Harness.SessionKey, Harness.QueueKey }));
            Assert.That(first.SavedQueue().Select(Harness.IdOf), Is.EqualTo(ids));
            var second = Relaunch(first, o => o.FlushIntervalMs = 5000);
            Assert.That(second.Run(second.Client.Start()), Is.Null);
            Assert.That(second.Client.PlayerId, Is.EqualTo("stored"));
            Assert.That(second.Client.Queued, Is.EqualTo(3));
            Assert.That(second.Platform.Requests, Is.Empty);
            Assert.That(second.Platform.Logs, Has.Some.EqualTo("restored 3 events saved by an earlier run"));

            second.Platform.Advance(5000);
            Assert.That(second.Platform.Requests.Single().Header("Authorization"), Is.EqualTo("Bearer at-s"));
            Assert.That(second.SentIds, Is.EqualTo(ids));
            Assert.That(second.Platform.Store[Harness.QueueKey], Is.Empty);
        }

        [Test]
        public void TheSavedCopySurvivesFailureUntilTheTimerRetriesIt()
        {
            var h = Harness.Started(o => { o.FlushIntervalMs = 5000; o.RetryBaseMs = 1; });
            var ids = h.Track(2);
            h.Client.Persist();
            h.Platform.ReplyTimes(Paths.Events, 8, () => Answer.Of(503));

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("http_503"));
            Assert.That(h.SavedQueue().Select(Harness.IdOf), Is.EqualTo(ids));
            h.Platform.Advance(5000);
            Assert.That(h.Events.Last().Header("PlayToken-Attempt"), Is.EqualTo("9"));
            Assert.That(h.Events.Last().EventIds, Is.EqualTo(ids));
            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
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

        [Test]
        public void ATruncatedQueueIsClearedAndNothingIsRestored()
        {
            var platform = NewPlatform();
            platform.Store[Harness.QueueKey] = "[1,2";
            var h = new Harness(platform: platform);

            h.Run(h.Client.Start());

            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Platform.Store[Harness.QueueKey], Is.Empty);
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
            var properties = new Dictionary<string, object> { ["p"] = new string('"', 4000) };
            var ids = Enumerable.Range(0, 40).Select(i => h.Client.Track("big" + i.ToString("00"), properties)).ToList();

            h.Client.Persist();

            var saved = h.SavedQueue();
            var length = h.Platform.Store[Harness.QueueKey].Length;
            Assert.That(length, Is.LessThanOrEqualTo(MaxSavedChars));
            Assert.That(saved, Is.Not.Empty);
            var charsPerEventWithSeparator = (length - 1) / saved.Count;
            Assert.That(length + charsPerEventWithSeparator, Is.GreaterThan(MaxSavedChars));
            Assert.That(saved.Select(Harness.IdOf), Is.EqualTo(ids.Skip(ids.Count - saved.Count)));
        }

        [Test]
        public void RestoredAndNewEventsShareTheQueueCapAndTheOldestGo()
        {
            var first = Harness.Started(platform: NewPlatform(), configure: o => o.FlushAt = 51);
            first.Platform.Hold(Paths.Events);
            var ids = first.Track(1051);
            Assert.That(first.Events.Single().EventCount, Is.EqualTo(50));
            Assert.That(first.Client.Queued, Is.EqualTo(1050));
            first.Client.Persist();
            Assert.That(first.SavedQueue().Select(Harness.IdOf), Is.EqualTo(ids.Take(50).Concat(ids.Skip(51))));

            var second = Relaunch(first);
            var fresh = second.Track(5, "new");
            second.Run(second.Client.Start());
            Assert.That(second.Client.Queued, Is.EqualTo(1000));
            second.Run(second.Client.Flush());

            Assert.That(second.SentIds, Is.EqualTo(ids.Skip(56).Concat(fresh)));
        }
    }
}
