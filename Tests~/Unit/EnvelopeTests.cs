using System;
using System.Globalization;
using System.Linq;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class EnvelopeTests
    {
        const string RequestIdPattern = "^[0-9a-f]{32}$";
        const string SentAtPattern = @"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$";
        const string TraceparentPattern = "^00-[0-9a-f]{32}-[0-9a-f]{16}-01$";

        [Test]
        public void EveryRequestCarriesTheClientRequestIdAttemptSentAtAndTraceparent()
        {
            var before = DateTime.UtcNow.AddSeconds(-1);
            var h = Harness.Started();
            h.Client.Track("level_complete");
            h.Run(h.Client.Flush());
            h.Run(h.Client.Rewards());
            h.Run(h.Client.PortalLink());
            h.Run(h.Client.SpendPoints("5", "shop", "order-1"));
            var after = DateTime.UtcNow.AddSeconds(1);

            var requests = h.Platform.Requests;
            Assert.That(requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest, Paths.Events, Paths.Rewards, Paths.Handoff, Paths.Spend }));
            foreach (var request in requests)
            {
                Assert.That(request.Header("PlayToken-Client"), Is.EqualTo("unit/1.0; platform=Test"));
                Assert.That(request.Header("PlayToken-Request-Id"), Does.Match(RequestIdPattern));
                Assert.That(request.Header("PlayToken-Attempt"), Is.EqualTo("1"));
                Assert.That(request.Header("PlayToken-Sent-At"), Does.Match(SentAtPattern));
                var sentAt = DateTime.ParseExact(request.Header("PlayToken-Sent-At"), "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                Assert.That(sentAt, Is.InRange(before, after));
                Assert.That(request.Header("traceparent"), Does.Match(TraceparentPattern));
                Assert.That(request.Url, Is.EqualTo(ScriptedPlatform.ApiUrl + request.Path));
            }
            Assert.That(requests.Select(r => r.Header("traceparent")), Is.Unique);
            Assert.That(requests.Select(r => r.Header("PlayToken-Request-Id")), Is.Unique);
            Assert.That(requests.Select(r => r.Method), Is.EqualTo(new[] { "POST", "POST", "GET", "POST", "POST" }));
        }

        [Test]
        public void ContentTypeIsSentOnlyWithABody()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Client.Track("a");
            h.Run(h.Client.Flush());
            h.Run(h.Client.Rewards());
            h.Run(h.Client.PortalLink());
            h.Run(h.Client.SpendPoints("5", null, "k"));

            foreach (var request in h.Platform.Requests)
            {
                if (request.Body == null) Assert.That(request.Headers.ContainsKey("Content-Type"), Is.False, request.Path);
                else Assert.That(request.Header("Content-Type"), Is.EqualTo("application/json"), request.Path);
            }
            Assert.That(h.Platform.Requests.Where(r => r.Body != null).Select(r => r.Path).Distinct(), Is.EquivalentTo(new[] { Paths.Events, Paths.Refresh, Paths.Spend }));
        }

        [Test]
        public void TheKeyGoesOnlyOnTheGuestCallAndTheBearerOnEveryGameCall()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Client.Track("a");
            h.Run(h.Client.Flush());
            h.Run(h.Client.Rewards());

            var guest = h.Platform.RequestsTo(Paths.Guest).Single();
            Assert.That(guest.Header("PlayToken-Key"), Is.EqualTo(Harness.Key));
            Assert.That(guest.Headers.ContainsKey("Authorization"), Is.False);
            Assert.That(guest.Body, Is.Null);

            var refresh = h.Platform.RequestsTo(Paths.Refresh).Single();
            Assert.That(refresh.Headers.ContainsKey("Authorization"), Is.False);
            Assert.That(refresh.Headers.ContainsKey("PlayToken-Key"), Is.False);
            Assert.That((string)refresh.Json["refreshToken"], Is.EqualTo("rt-1"));

            var events = h.Events;
            Assert.That(events.Select(e => e.Header("Authorization")), Is.EqualTo(new[] { "Bearer at-1", "Bearer at-r-1" }));
            Assert.That(h.Platform.RequestsTo(Paths.Rewards).Single().Header("Authorization"), Is.EqualTo("Bearer at-r-1"));
            foreach (var request in h.Platform.Requests.Where(r => r.Path != Paths.Guest))
                Assert.That(request.Headers.ContainsKey("PlayToken-Key"), Is.False, request.Path);
        }

        [Test]
        public void RetriesOfOneBatchKeepTheRequestIdAndCountTheAttempt()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(503), Answer.Of(503));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);

            var events = h.Events;
            Assert.That(events, Has.Count.EqualTo(3));
            Assert.That(events.Select(e => e.Header("PlayToken-Request-Id")).Distinct().Count(), Is.EqualTo(1));
            Assert.That(events.Select(e => e.Header("PlayToken-Attempt")), Is.EqualTo(new[] { "1", "2", "3" }));
            Assert.That(events.Select(e => e.Header("traceparent")), Is.Unique);
            Assert.That(events.Select(e => e.Body).Distinct().Count(), Is.EqualTo(1));
        }

        [Test]
        public void EachBatchGetsItsOwnRequestIdAndSessionCallsAlwaysSendAttemptOne()
        {
            var h = Harness.Started(o => o.FlushAt = 2);
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Track(4);

            var events = h.Events;
            Assert.That(events, Has.Count.EqualTo(3));
            Assert.That(events[0].Header("PlayToken-Request-Id"), Is.EqualTo(events[1].Header("PlayToken-Request-Id")));
            Assert.That(events[2].Header("PlayToken-Request-Id"), Is.Not.EqualTo(events[0].Header("PlayToken-Request-Id")));
            Assert.That(events.Select(e => e.Header("PlayToken-Attempt")), Is.EqualTo(new[] { "1", "2", "1" }));
            var refresh = h.Platform.RequestsTo(Paths.Refresh).Single();
            Assert.That(refresh.Header("PlayToken-Attempt"), Is.EqualTo("1"));
            Assert.That(refresh.Header("PlayToken-Request-Id"), Is.Not.EqualTo(events[0].Header("PlayToken-Request-Id")));
        }

        [Test]
        public void ATrailingSlashOnTheApiUrlIsRemoved()
        {
            var platform = new ScriptedPlatform { BaseUrl = "https://api.test/base" };
            var h = Harness.Started(o => o.ApiUrl = "https://api.test/base//", platform);

            Assert.That(h.Platform.Requests.Single().Url, Is.EqualTo("https://api.test/base/v1/sdk/players/guest"));
        }

        [Test]
        public void TheEventsBodyHoldsOnlyTheEventsArray()
        {
            var h = Harness.Started();
            var id = h.Client.Track("a");
            h.Run(h.Client.Flush());

            var body = h.Events.Single().Json.AsObject();
            Assert.That(body.Select(p => p.Key), Is.EqualTo(new[] { "events" }));
            var item = body["events"].AsArray().Single().AsObject();
            Assert.That(item.Select(p => p.Key), Is.EqualTo(new[] { "id", "name", "timestamp" }));
            Assert.That((string)item["id"], Is.EqualTo(id));
            Assert.That((string)item["name"], Is.EqualTo("a"));
        }
    }
}
