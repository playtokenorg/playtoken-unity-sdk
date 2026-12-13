using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class SessionTests
    {
        static ScriptedPlatform WithStoredSession(string json)
        {
            var platform = new ScriptedPlatform();
            platform.Store[Harness.SessionKey] = json;
            return platform;
        }

        static JsonNode StoredSession(Harness h) => JsonNode.Parse(h.Platform.Store[Harness.SessionKey]);

        [Test]
        public void TheGuestSessionIsSavedAtOnce()
        {
            var h = Harness.Started();

            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
            var stored = StoredSession(h);
            Assert.That((string)stored["playerId"], Is.EqualTo("player-1"));
            Assert.That((string)stored["accessToken"], Is.EqualTo("at-1"));
            Assert.That((string)stored["refreshToken"], Is.EqualTo("rt-1"));
            Assert.That(stored.AsObject().Count, Is.EqualTo(3));
        }

        [Test]
        public void TokensNestedUnderTokensAreRead()
        {
            var h = new Harness();
            h.Platform.Reply(Paths.Guest, Answer.Of(201, "{\"playerId\":\"p9\",\"tokens\":{\"accessToken\":\"a9\",\"refreshToken\":\"r9\"}}"));
            h.Run(h.Client.Start());
            h.Client.Track("a");
            h.Run(h.Client.Flush());

            Assert.That(h.Client.PlayerId, Is.EqualTo("p9"));
            Assert.That(h.Events.Single().Header("Authorization"), Is.EqualTo("Bearer a9"));
        }

        [Test]
        public void AStoredSessionIsReusedWithoutAGuestCall()
        {
            var h = new Harness(platform: WithStoredSession("{\"playerId\":\"stored\",\"accessToken\":\"at-s\",\"refreshToken\":\"rt-s\"}"));

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Platform.Requests, Is.Empty);
            Assert.That(h.Client.PlayerId, Is.EqualTo("stored"));
            h.Client.Track("a");
            h.Run(h.Client.Flush());
            Assert.That(h.Platform.Requests.Single().Header("Authorization"), Is.EqualTo("Bearer at-s"));
        }

        [TestCase("not json")]
        [TestCase("{}")]
        [TestCase("[1,2]")]
        [TestCase("")]
        [TestCase("{\"playerId\":\"p\",\"accessToken\":\"a\"}")]
        [TestCase("{\"playerId\":\"p\",\"refreshToken\":\"r\"}")]
        [TestCase("{\"playerId\":\"p\",\"accessToken\":\"a\",\"refreshToken\":\"r\"")]
        public void ACorruptStoredSessionLeadsToAGuestCall(string stored)
        {
            var h = new Harness(platform: WithStoredSession(stored));

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest }));
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
            Assert.That((string)StoredSession(h)["accessToken"], Is.EqualTo("at-1"));
        }

        [Test]
        public void SessionsAreStoredPerApiKey()
        {
            var platform = WithStoredSession("{\"playerId\":\"other\",\"accessToken\":\"a\",\"refreshToken\":\"r\"}");
            platform.Store["playtoken.session.pt_pk_other"] = platform.Store[Harness.SessionKey];
            platform.Store.Remove(Harness.SessionKey);
            var h = new Harness(platform: platform);

            h.Run(h.Client.Start());
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest }));
        }

        [Test]
        public void A401RefreshesTheSessionAndResendsAtOnce()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest, Paths.Events, Paths.Refresh, Paths.Events }));
            var events = h.Events;
            Assert.That(events[1].Header("PlayToken-Request-Id"), Is.EqualTo(events[0].Header("PlayToken-Request-Id")));
            Assert.That(events[1].Header("PlayToken-Attempt"), Is.EqualTo("2"));
            Assert.That(events[1].Header("Authorization"), Is.EqualTo("Bearer at-r-1"));
            Assert.That((string)h.Platform.RequestsTo(Paths.Refresh).Single().Json["refreshToken"], Is.EqualTo("rt-1"));
            Assert.That(h.Backoffs, Is.Empty);
            var stored = StoredSession(h);
            Assert.That((string)stored["playerId"], Is.EqualTo("player-1"));
            Assert.That((string)stored["accessToken"], Is.EqualTo("at-r-1"));
            Assert.That((string)stored["refreshToken"], Is.EqualTo("rt-r-1"));
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
        }

        [Test]
        public void ARefreshAnswerWithAPlayerIdReplacesIt()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(401));
            h.Platform.Reply(Paths.Refresh, Answer.Of(200, "{\"playerId\":\"p2\",\"accessToken\":\"a2\",\"refreshToken\":\"r2\"}"));
            h.Client.Track("a");
            h.Run(h.Client.Flush());

            Assert.That(h.Client.PlayerId, Is.EqualTo("p2"));
        }

        [Test]
        public void ARefreshThatAnswers401StartsANewGuest()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Platform.Reply(Paths.Refresh, Answer.Code(401, "unauthorized"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest, Paths.Events, Paths.Refresh, Paths.Guest, Paths.Events }));
            Assert.That(h.Events.Last().Header("Authorization"), Is.EqualTo("Bearer at-2"));
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-2"));
            Assert.That((string)StoredSession(h)["playerId"], Is.EqualTo("player-2"));
        }

        [TestCase(400)]
        [TestCase(403)]
        [TestCase(404)]
        public void ARefreshRefusedWithAnotherClientErrorStopsAndKeepsTheStoredSession(int status)
        {
            var h = Harness.Started();
            var before = h.Platform.Store[Harness.SessionKey];
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Platform.Reply(Paths.Refresh, Answer.Code(status, "refresh_refused"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("refresh_refused"));
            Assert.That(h.Client.Track("b"), Is.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Platform.Store[Harness.SessionKey], Is.EqualTo(before));
            Assert.That(h.Platform.RequestsTo(Paths.Guest), Has.Count.EqualTo(1));
        }

        [Test]
        public void ARefreshUpgradeRequiredStops()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(401));
            h.Platform.Reply(Paths.Refresh, Answer.Of(426));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("sdk_upgrade_required"));
            Assert.That(h.Client.Track("b"), Is.Null);
        }

        [Test]
        public void ARetryableRefreshFailureKeepsTheSessionAndBacksOff()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            h.Platform.Reply(Paths.Refresh, Answer.Of(503));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Skip(1).Select(r => r.Path), Is.EqualTo(new[] { Paths.Events, Paths.Refresh, Paths.Events }));
            Assert.That(h.Events.Last().Header("Authorization"), Is.EqualTo("Bearer at-1"));
            Assert.That(h.Backoffs, Has.Count.EqualTo(1));
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
        }

        [Test]
        public void ARefreshAnswerWithoutTokensIsRetriedWithBackoff()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Of(401));
            h.Platform.Reply(Paths.Refresh, Answer.Of(200, "{}"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Skip(1).Select(r => r.Path), Is.EqualTo(new[] { Paths.Events, Paths.Refresh, Paths.Events }));
            Assert.That(h.Backoffs, Has.Count.EqualTo(1));
        }

        [Test]
        public void ASecond401AfterARefreshIsRetriedWithBackoffAndNoSecondRefresh()
        {
            var h = Harness.Started();
            h.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"), Answer.Code(401, "unauthorized"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.Requests.Skip(1).Select(r => r.Path), Is.EqualTo(new[] { Paths.Events, Paths.Refresh, Paths.Events, Paths.Events }));
            Assert.That(h.Backoffs, Has.Count.EqualTo(1));
        }

        [Test]
        public void Repeated401sUseTheFlushAttemptsAndTheNextFlushRefreshesAgain()
        {
            var h = Harness.Started(o => o.RetryBaseMs = 1);
            h.Platform.ReplyTimes(Paths.Events, 9, () => Answer.Code(401, "unauthorized"));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("unauthorized"));
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Has.Count.EqualTo(1));
            Assert.That(h.Events, Has.Count.EqualTo(8));

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Has.Count.EqualTo(2));
            Assert.That(h.Events, Has.Count.EqualTo(10));
        }

        [Test]
        public void AnEventsCallUsesATokenAnotherCallAlreadyRefreshedWithoutRefreshingAgain()
        {
            var h = Harness.Started();
            var held = h.Platform.Hold(Paths.Events);
            h.Client.Track("a");
            var flush = h.Client.Flush();
            h.Platform.Reply(Paths.Rewards, Answer.Of(401));

            var rewards = h.Run(h.Client.Rewards());
            Assert.That(rewards.Error, Is.Null);
            held.Release(Answer.Of(401));

            Assert.That(h.Run(flush), Is.Null);
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Has.Count.EqualTo(1));
            Assert.That(h.Events.Select(e => e.Header("Authorization")), Is.EqualTo(new[] { "Bearer at-1", "Bearer at-r-1" }));
            Assert.That(h.Backoffs, Is.Empty);
        }

        [Test]
        public void ACallUsesATokenAFlushAlreadyRefreshedWithoutRefreshingAgain()
        {
            var h = Harness.Started();
            var held = h.Platform.Hold(Paths.Rewards);
            var rewards = h.Client.Rewards();
            h.Platform.Reply(Paths.Events, Answer.Of(401));
            h.Client.Track("a");

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            held.Release(Answer.Of(401));

            Assert.That(h.Run(rewards).Error, Is.Null);
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Has.Count.EqualTo(1));
            var calls = h.Platform.RequestsTo(Paths.Rewards);
            Assert.That(calls.Select(c => c.Header("Authorization")), Is.EqualTo(new[] { "Bearer at-1", "Bearer at-r-1" }));
            Assert.That(calls.Select(c => c.Header("PlayToken-Attempt")), Is.EqualTo(new[] { "1", "2" }));
            Assert.That(calls[1].Header("PlayToken-Request-Id"), Is.EqualTo(calls[0].Header("PlayToken-Request-Id")));
        }

        [Test]
        public void ARequestWaitsForGuestCreationWhenAnotherRequestLostTheSession()
        {
            var h = Harness.Started();
            var rewards = h.Platform.Hold(Paths.Rewards);
            var reading = h.Client.Rewards();
            h.Platform.Reply(Paths.Events, Answer.Of(401));
            h.Platform.Reply(Paths.Refresh, Answer.Of(401));
            var guest = h.Platform.Hold(Paths.Guest);
            var eventId = h.Client.Track("pending");
            var flushing = h.Client.Flush();
            Assert.That(guest.Started, Is.True);
            Assert.That(h.Client.PlayerId, Is.Null);

            rewards.Release(Answer.Of(401));
            Assert.That(reading.IsCompleted, Is.False);
            guest.Release();

            Assert.That(h.Run(flushing), Is.Null);
            Assert.That(h.Run(reading).Error, Is.Null);
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Has.Count.EqualTo(1));
            Assert.That(h.Platform.RequestsTo(Paths.Guest), Has.Count.EqualTo(2));
            Assert.That(h.Platform.RequestsTo(Paths.Rewards).Last().Header("Authorization"), Is.EqualTo("Bearer at-2"));
            Assert.That(h.Events.Last().EventIds, Is.EqualTo(new[] { eventId }));
        }

        [Test]
        public void ConcurrentRefreshesShareOneRequest()
        {
            var h = Harness.Started();
            var refresh = h.Platform.Hold(Paths.Refresh);
            h.Platform.Reply(Paths.Events, Answer.Of(401));
            h.Platform.Reply(Paths.Rewards, Answer.Of(401));
            h.Client.Track("a");
            var flush = h.Client.Flush();
            var rewards = h.Client.Rewards();
            Assert.That(refresh.Started, Is.True);

            refresh.Release();

            Assert.That(h.Run(flush), Is.Null);
            Assert.That(h.Run(rewards).Error, Is.Null);
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Has.Count.EqualTo(1));
            Assert.That(h.Events.Last().Header("Authorization"), Is.EqualTo("Bearer at-r-1"));
            Assert.That(h.Platform.RequestsTo(Paths.Rewards).Last().Header("Authorization"), Is.EqualTo("Bearer at-r-1"));
        }

        [Test]
        public void GuestCreationIsSingleFlight()
        {
            var h = new Harness();
            var guest = h.Platform.Hold(Paths.Guest);
            h.Client.Track("a");
            var start = h.Client.Start();
            var flush = h.Client.Flush();
            var rewards = h.Client.Rewards();

            guest.Release();

            Assert.That(h.Run(start), Is.Null);
            Assert.That(h.Run(flush), Is.Null);
            Assert.That(h.Run(rewards).Error, Is.Null);
            Assert.That(h.Platform.RequestsTo(Paths.Guest), Has.Count.EqualTo(1));
        }

        [Test]
        public void ADisabledClientCreatesNoGuest()
        {
            var h = new Harness();
            h.Client.Enabled = false;

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("disabled"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("disabled"));
            Assert.That(h.Platform.Requests, Is.Empty);
            Assert.That(h.Client.PlayerId, Is.Null);
        }

        [Test]
        public void AGuestFailureAfterDisablingIsNotReported()
        {
            var h = new Harness();
            var guest = h.Platform.Hold(Paths.Guest);
            var start = h.Client.Start();
            h.Client.Enabled = false;
            guest.Release(Answer.Of(503));

            Assert.That(h.Run(start), Is.Null);
            Assert.That(h.Platform.Requests, Has.Count.EqualTo(1));
            Assert.That(h.Client.PlayerId, Is.Null);
        }

        [Test]
        public void AGuestCallAlreadyOnTheWayWhenDisablingStillFinishes()
        {
            var h = new Harness();
            var guest = h.Platform.Hold(Paths.Guest);
            var start = h.Client.Start();
            h.Client.Enabled = false;
            guest.Release();

            Assert.That(h.Run(start), Is.Null);
            Assert.That(h.Client.PlayerId, Is.EqualTo("player-1"));
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("disabled"));
            Assert.That(h.Platform.Requests, Has.Count.EqualTo(1));
        }
    }
}
