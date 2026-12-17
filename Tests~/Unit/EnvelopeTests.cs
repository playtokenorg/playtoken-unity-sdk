using System.Linq;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class EnvelopeTests
    {
        [Test]
        public void CredentialsAndContentTypeMatchTheRequestAcrossRefresh()
        {
            var platform = new ScriptedPlatform { BaseUrl = "https://api.test/base" };
            var h = Harness.Started(o => o.ApiUrl = platform.BaseUrl + "//", platform);
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Client.Track("a");
            h.Run(h.Client.Flush());
            h.Run(h.Client.Rewards());
            h.Run(h.Client.PortalLink());
            h.Run(h.Client.SpendPoints("5", null, "k"));

            foreach (var request in h.Platform.Requests)
            {
                Assert.That(request.Url, Is.EqualTo(platform.BaseUrl + request.Path));
                if (request.Body == null) Assert.That(request.Headers.ContainsKey("Content-Type"), Is.False, request.Path);
                else Assert.That(request.Header("Content-Type"), Is.EqualTo("application/json"), request.Path);
            }
            Assert.That(h.Platform.Requests.Where(r => r.Body != null).Select(r => r.Path).Distinct(), Is.EquivalentTo(new[] { Paths.Events, Paths.Refresh, Paths.Spend }));

            var guest = h.Platform.RequestsTo(Paths.Guest).Single();
            Assert.That(guest.Header("PlayToken-Key"), Is.EqualTo(Harness.Key));
            Assert.That(guest.Headers.ContainsKey("Authorization"), Is.False);
            Assert.That(guest.Body, Is.Null);

            var refresh = h.Platform.RequestsTo(Paths.Refresh).Single();
            Assert.That(refresh.Headers.ContainsKey("Authorization"), Is.False);
            Assert.That(refresh.Headers.ContainsKey("PlayToken-Key"), Is.False);
            Assert.That((string)refresh.Json["refreshToken"], Is.EqualTo("rt-1"));

            var events = h.Events;
            Assert.That(events[0].Json.AsObject().Select(p => p.Key), Is.EqualTo(new[] { "events" }));
            Assert.That(events[0].Events.Single().AsObject().Select(p => p.Key), Is.EqualTo(new[] { "id", "name", "timestamp" }));
            Assert.That(events.Select(e => e.Header("PlayToken-Attempt")), Is.EqualTo(new[] { "1", "2" }));
            Assert.That(events[1].Header("PlayToken-Request-Id"), Is.EqualTo(events[0].Header("PlayToken-Request-Id")));
            Assert.That(events.Select(e => e.Header("traceparent")), Is.Unique);
            Assert.That(events.Select(e => e.Header("Authorization")), Is.EqualTo(new[] { "Bearer at-1", "Bearer at-r-1" }));
            foreach (var request in h.Platform.Requests.Where(r => r.Path == Paths.Rewards || r.Path == Paths.Handoff || r.Path == Paths.Spend))
                Assert.That(request.Header("Authorization"), Is.EqualTo("Bearer at-r-1"), request.Path);
            foreach (var request in h.Platform.Requests.Where(r => r.Path != Paths.Guest))
                Assert.That(request.Headers.ContainsKey("PlayToken-Key"), Is.False, request.Path);
        }
    }
}
