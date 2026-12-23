using System.Linq;
using System.Threading;
using NUnit.Framework;
using PlayTokenSdk;

namespace PlayTokenUnitTests
{
    public class LinkedCaptureTests
    {
        const string Begin = "/v1/sdk/sign-in", Poll = "/v1/sdk/sign-in/poll", Out = "/v1/sdk/sign-out", Pair = "/v1/sdk/capture/pair", Capture = "/v1/sdk/capture/events";
        const string Request = "{\"pollToken\":\"poll\",\"code\":\"ABC0123456\",\"verificationUrl\":\"https://pay.example/connect\",\"expiresAt\":\"2026-12-12T00:00:00Z\",\"intervalSeconds\":3}";
        const string Session = "{\"playerId\":\"verified\",\"tokens\":{\"accessToken\":\"linked\",\"refreshToken\":\"rotate\"}}";
        const string CaptureSession = "{\"runId\":\"run\",\"accessToken\":\"capture\"}";

        static Harness Linked() => Harness.Started(o => o.Mode = PlayTokenMode.Linked);
        static Harness Capturing() => Harness.Started(o => o.Mode = PlayTokenMode.Capture);

        static void Connect(Harness h)
        {
            h.Platform.Reply(Begin, Answer.Of(200, Request));
            h.Platform.Reply(Poll, Answer.Of(200, Session));
            var request = h.Run(h.Client.BeginSignIn());
            Assert.That(request.Error, Is.Null);
            Assert.That(h.Run(h.Client.CompleteSignIn()), Is.Null);
            Assert.That(h.Client.PlayerId, Is.EqualTo("verified"));
        }

        [Test]
        public void AccessTokenIsCheckedWithTheServerFirst()
        {
            var h = Linked();
            Connect(h);

            var token = h.Run(h.Client.AccessToken());

            Assert.That(token.Error, Is.Null);
            Assert.That(token.Token, Is.EqualTo("linked"));
            Assert.That(h.Platform.RequestsTo(Paths.Rewards).Single().Header("Authorization"), Is.EqualTo("Bearer linked"));
        }

        [Test]
        public void AccessTokenReplacesAnExpiredOne()
        {
            var h = Linked();
            Connect(h);
            h.Platform.Reply(Paths.Rewards, Answer.Code(401, "unauthorized"));

            var token = h.Run(h.Client.AccessToken());

            Assert.That(token.Error, Is.Null);
            Assert.That(token.Token, Is.Not.EqualTo("linked"));
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Has.Count.EqualTo(1));
            Assert.That(h.Platform.RequestsTo(Paths.Rewards).Last().Header("Authorization"), Is.EqualTo("Bearer " + token.Token));
        }

        [Test]
        public void AccessTokenReportsWhyThereIsNone()
        {
            var signedOut = Linked();
            Assert.That(signedOut.Run(signedOut.Client.AccessToken()).Error, Is.EqualTo("invalid_session_state"));

            var guest = Harness.Started();
            Assert.That(guest.Run(guest.Client.AccessToken()).Error, Is.EqualTo("invalid_session_state"));

            var revoked = Linked();
            Connect(revoked);
            revoked.Platform.Reply(Paths.Rewards, Answer.Code(401, "unauthorized"));
            revoked.Platform.Reply(Paths.Refresh, Answer.Code(401, "unauthorized"));
            var refused = revoked.Run(revoked.Client.AccessToken());
            Assert.That(refused.Error, Is.EqualTo("unauthorized"));
            Assert.That(refused.Token, Is.Null);
            Assert.That(revoked.Client.PlayerId, Is.Null);

            var offline = Linked();
            Connect(offline);
            offline.Platform.Reply(Paths.Rewards, Answer.Of(503));
            Assert.That(offline.Run(offline.Client.AccessToken()).Error, Is.EqualTo("http_503"));
        }

        [Test]
        public void AnUnsetModeIsLinkedAndStartsNoGuest()
        {
            Assert.That(new PlayTokenOptions().Mode, Is.EqualTo(PlayTokenMode.Linked));
            var h = Harness.Started(o => o.Mode = new PlayTokenOptions().Mode);
            Assert.That(h.Platform.RequestsTo("/v1/sdk/players/guest"), Is.Empty);
            Assert.That(h.Client.PlayerId, Is.Null);
            Assert.That(h.Client.Track("before_sign_in"), Is.Null);
            Assert.That(h.Platform.Saves, Is.Zero);
            Connect(h);
        }

        [Test]
        public void OnlyVerifiedSessionsCanTrackAndSignOutClearsQueuedEvents()
        {
            var h = Linked();
            Assert.That(h.Client.Track("guest"), Is.Null);
            h.Client.Persist();
            h.Client.StopTestCapture();
            Assert.That(h.Platform.Saves, Is.Zero);
            Assert.That(h.Run(h.Client.CompleteSignIn()), Is.EqualTo("invalid_session_state"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("invalid_session_state"));
            Assert.That(h.Run(h.Client.SignOut()), Is.Null);
            Connect(h);
            Assert.That(h.Run(h.Client.BeginSignIn()).Error, Is.EqualTo("invalid_session_state"));
            Assert.That(h.Run(h.Client.CompleteSignIn()), Is.EqualTo("invalid_session_state"));
            h.Track(1);
            h.Client.Persist();
            Assert.That(h.Platform.Store.Keys, Is.EquivalentTo(new[] { Harness.LinkedSessionKey, Harness.QueueKey + ".verified.verified" }));
            var held = h.Platform.Hold(Out);
            var leaving = h.Client.SignOut();
            Assert.That(h.Client.PlayerId, Is.Null);
            Assert.That(h.Client.Queued, Is.Zero);
            Assert.That(h.Client.Track("signed.out"), Is.Null);
            Assert.That(h.Run(h.Client.SignOut()), Is.EqualTo("invalid_session_state"));
            held.Release(Answer.Of(204));
            Assert.That(h.Run(leaving), Is.Null);
            Assert.That(h.Platform.RequestsTo(Out).Single().Json["refreshToken"].ToString(), Is.EqualTo("rotate"));
        }

        [Test]
        public void ARestartRestoresOnlyEventsBelongingToTheVerifiedPlayer()
        {
            var h = Linked();
            Connect(h);
            var ids = h.Track(1);
            h.Client.Persist();
            h.Client.Stop();

            var restored = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(h.Platform.Store));
            Assert.That(restored.Client.Queued, Is.EqualTo(1));
            restored.Platform.Reply(Paths.Events, Answer.Code(401, "unauthorized"));
            restored.Platform.Reply(Paths.Refresh, Answer.Code(401, "unauthorized"));
            restored.Run(restored.Client.Flush());
            Assert.That(restored.Client.PlayerId, Is.Null);
            Assert.That(restored.Platform.Store[Harness.LinkedSessionKey], Is.Empty);
            restored.Platform.Reply(Begin, Answer.Of(200, Request));
            restored.Platform.Reply(Poll, Answer.Of(200, Session.Replace("verified", "another-player")));
            Assert.That(restored.Run(restored.Client.BeginSignIn()).Error, Is.Null);
            Assert.That(restored.Run(restored.Client.CompleteSignIn()), Is.Null);
            Assert.That(restored.Client.Queued, Is.Zero);
            restored.Platform.Reply(Out, Answer.Of(204));
            Assert.That(restored.Run(restored.Client.SignOut()), Is.Null);
            restored.Client.Stop();

            var original = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(h.Platform.Store));
            Assert.That(original.Client.PlayerId, Is.Null);
            Connect(original);
            Assert.That(original.Client.Queued, Is.EqualTo(1));
            Assert.That(original.Run(original.Client.Flush()), Is.Null);
            Assert.That(original.SentIds, Is.EqualTo(ids));
        }

        [Test]
        public void AStaleLinkedInstanceCannotOverwriteQueuesSavedAfterOptOut()
        {
            var old = Linked();
            Connect(old);
            old.Client.Track("stale");
            old.Client.Persist();
            var newer = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(old.Platform.Store));
            Assert.That(newer.Client.Queued, Is.EqualTo(1));
            newer.Client.Enabled = false;
            newer.Client.Enabled = true;
            Assert.That(newer.Client.PlayerId, Is.EqualTo("verified"));
            Assert.That(newer.Client.Queued, Is.Zero);
            var fresh = newer.Client.Track("current");
            newer.Client.Persist();
            old.Client.Persist();

            var restored = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(old.Platform.Store));
            Assert.That(restored.Client.PlayerId, Is.EqualTo("verified"));
            Assert.That(restored.Run(restored.Client.Flush()), Is.Null);
            Assert.That(restored.SentIds, Is.EqualTo(new[] { fresh }));
        }

        [Test]
        public void ALinkedQueueStaysInMemoryWhenConsentCannotBeRead()
        {
            var h = Linked();
            Connect(h);
            h.Client.Track("unsent");
            h.Platform.ThrowOnLoad = true;
            h.Client.Persist();
            Assert.That(h.Platform.Store.Keys, Is.EqualTo(new[] { Harness.LinkedSessionKey }));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("load failed: load"));
            h.Platform.ThrowOnLoad = false;
            h.Client.Persist();
            var key = Harness.QueueKey + ".verified.verified";
            Assert.That(h.Platform.Store[key], Is.Not.Empty);
            h.Client.Enabled = false;
            Assert.That(h.Platform.Store[key], Is.Empty);
        }

        [Test]
        public void OptOutOnThePlatformContextPersistsBeforeTheGameContinues()
        {
            var context = new ManualContext();
            var h = new Harness(o => o.Mode = PlayTokenMode.Linked, context: context);
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                h.Client.Enabled = false;
                Assert.That(h.Platform.Store[Harness.QueueKey + ".consent"], Is.Not.Empty);
                Assert.That(context.Waiting, Is.Zero);
                h.Client.Stop();
                h.Client.Enabled = false;
                Assert.That(h.Platform.Saves, Is.EqualTo(1));
            }
            finally { SynchronizationContext.SetSynchronizationContext(h.TestThread); }
        }

        [Test]
        public void StoppingACaptureDuringPairingDiscardsTheLateCredential()
        {
            var h = Capturing();
            var held = h.Platform.Hold(Pair);
            var pairing = h.Client.StartTestCapture("code");
            h.Client.StopTestCapture();
            held.Release(Answer.Of(200, CaptureSession));

            Assert.That(h.Run(pairing), Is.EqualTo("invalid_session_state"));
            Assert.That(h.Client.Track("stopped.capture"), Is.Null);
            Assert.That(h.Platform.RequestsTo(Capture), Is.Empty);

            h.Platform.Reply(Pair, Answer.Of(200, CaptureSession));
            Assert.That(h.Run(h.Client.StartTestCapture("another-code")), Is.Null);
            Assert.That(h.Client.Track("new.capture"), Is.Not.Null);
        }

        [Test]
        public void PendingApprovalAndServerFailuresReachTheGame()
        {
            var h = Linked();
            h.Platform.Reply(Begin, Answer.Code(429, "rate_limited"), Answer.Of(200, Request));
            h.Platform.Reply(Poll, Answer.Code(409, "authorization_pending"), Answer.Of(200, "{}"));
            Assert.That(h.Run(h.Client.BeginSignIn()).Error, Is.EqualTo("rate_limited"));
            var request = h.Run(h.Client.BeginSignIn());
            Assert.That(request.Code, Is.EqualTo("ABC0123456"));
            Assert.That(request.IntervalSeconds, Is.EqualTo(3));
            Assert.That(request.VerificationUrl, Is.EqualTo("https://pay.example/connect"));
            Assert.That(request.ExpiresAt, Is.EqualTo("2026-12-12T00:00:00Z"));
            Assert.That(h.Run(h.Client.CompleteSignIn()), Is.EqualTo("authorization_pending"));
            Assert.That(h.Run(h.Client.CompleteSignIn()), Is.EqualTo("invalid_session_answer"));
            Connect(h);
            h.Platform.Reply(Out, Answer.Code(500, "internal"));
            Assert.That(h.Run(h.Client.SignOut()), Is.EqualTo("internal"));
            Assert.That(h.Client.PlayerId, Is.Null);
        }

        [Test]
        public void AnUnsupportedLinkedClientCannotStartAnotherSession()
        {
            var h = Linked();
            h.Platform.Reply(Begin, Answer.Code(426, "sdk_upgrade_required"));
            Assert.That(h.Run(h.Client.BeginSignIn()).Error, Is.EqualTo("sdk_upgrade_required"));
            Assert.That(h.Run(h.Client.BeginSignIn()).Error, Is.EqualTo("invalid_session_state"));
        }

        [Test]
        public void CaptureHasItsOwnRouteAndLosesAccessOnExpiry()
        {
            var h = Capturing();
            Assert.That(h.Run(h.Client.BeginSignIn()).Error, Is.EqualTo("invalid_session_state"));
            Assert.That(h.Run(h.Client.StartTestCapture(" ")), Is.EqualTo("invalid_input"));
            h.Platform.Reply(Pair, Answer.Code(401, "unauthorized"), Answer.Of(200, "{}"), Answer.Of(200, CaptureSession));
            Assert.That(h.Run(h.Client.StartTestCapture("code")), Is.EqualTo("unauthorized"));
            Assert.That(h.Run(h.Client.StartTestCapture("code")), Is.EqualTo("invalid_session_answer"));
            Assert.That(h.Run(h.Client.StartTestCapture(" code ")), Is.Null);
            Assert.That(h.Run(h.Client.StartTestCapture("code")), Is.EqualTo("invalid_session_state"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("invalid_session_state"));
            Assert.That(h.Platform.RequestsTo(Pair).Last().Json["code"].ToString(), Is.EqualTo("code"));
            h.Platform.Reply(Capture, Answer.Code(401, "unauthorized"));
            h.Track(1);
            h.Client.Persist();
            Assert.That(h.Platform.Saves, Is.Zero);
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("unauthorized"));
            Assert.That(h.Platform.RequestsTo(Capture).Single().Header("Authorization"), Is.EqualTo("Bearer capture"));
            Assert.That(h.Client.Track("expired"), Is.Null);
            Assert.That(h.Events, Is.Empty);
        }

        [TestCase(PlayTokenMode.Linked)]
        [TestCase(PlayTokenMode.Capture)]
        public void StoppingDuringPairingOrSignInLeavesTheSdkWithoutASession(PlayTokenMode mode)
        {
            var h = Harness.Started(o => o.Mode = mode);
            if (mode == PlayTokenMode.Linked)
            {
                var begin = h.Platform.Hold(Begin);
                var requested = h.Client.BeginSignIn();
                Assert.That(h.Run(h.Client.BeginSignIn()).Error, Is.EqualTo("invalid_session_state"));
                h.Client.Enabled = false;
                begin.Release(Answer.Of(200, Request));
                Assert.That(h.Run(requested).Error, Is.EqualTo("disabled"));
            }
            else
            {
                var pair = h.Platform.Hold(Pair);
                var requested = h.Client.StartTestCapture("code");
                h.Client.StopTestCapture();
                h.Client.Enabled = false;
                pair.Release(Answer.Of(200, CaptureSession));
                Assert.That(h.Run(requested), Is.EqualTo("disabled"));
            }
        }

        [Test]
        public void TurningOffDuringApprovalDiscardsTheReturnedSession()
        {
            var h = Linked();
            h.Platform.Reply(Begin, Answer.Of(200, Request));
            Assert.That(h.Run(h.Client.BeginSignIn()).Error, Is.Null);
            var poll = h.Platform.Hold(Poll);
            var checking = h.Client.CompleteSignIn();
            h.Client.Enabled = false;
            poll.Release(Answer.Of(200, Session));
            Assert.That(h.Run(checking), Is.EqualTo("disabled"));
        }

        [Test]
        public void UnauthorizedSessionRefreshDoesNotBecomeAGuest()
        {
            var h = Linked();
            Connect(h);
            h.Track(1);
            h.Platform.Reply(Paths.Rewards, Answer.Code(401, "unauthorized"));
            h.Platform.Reply(Paths.Refresh, Answer.Code(401, "unauthorized"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("unauthorized"));
            Assert.That(h.Client.PlayerId, Is.Null);
            Assert.That(h.Platform.Store[Harness.LinkedSessionKey], Is.Empty);
            Assert.That(h.Platform.RequestsTo(Paths.Guest), Is.Empty);
            var saved = Harness.QueueKey + ".verified.verified";
            Assert.That(h.Platform.Store[saved], Is.Not.Empty);
            Assert.That(h.Run(h.Client.SignOut()), Is.Null);
            Assert.That(h.Platform.Store[saved], Is.Empty);
        }

        [Test]
        public void SignOutWhileRefreshingDiscardsTheRotatedSession()
        {
            var h = Linked();
            Connect(h);
            h.Platform.Reply(Paths.Rewards, Answer.Code(401, "unauthorized"));
            var refresh = h.Platform.Hold(Paths.Refresh);
            var rewards = h.Client.Rewards();
            h.Platform.Reply(Out, Answer.Of(204));
            Assert.That(h.Run(h.Client.SignOut()), Is.Null);
            refresh.Release(Answer.Of(200, Session));
            Assert.That(h.Run(rewards).Error, Is.EqualTo("invalid_session_state"));
            Assert.That(h.Client.PlayerId, Is.Null);
            Assert.That(h.Platform.Store[Harness.LinkedSessionKey], Is.Empty);
        }

        [Test]
        public void ASignedInPlayerAndTheirSavedEventsSurviveARestartWithoutANewSignIn()
        {
            var h = Linked();
            Connect(h);
            var ids = h.Track(2);
            h.Client.Persist();
            h.Client.Stop();

            var restarted = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(h.Platform.Store));
            Assert.That(restarted.Client.PlayerId, Is.EqualTo("verified"));
            Assert.That(restarted.Client.Queued, Is.EqualTo(2));
            Assert.That(restarted.Run(restarted.Client.BeginSignIn()).Error, Is.EqualTo("invalid_session_state"));
            ids.Add(restarted.Client.Track("after.restart"));
            Assert.That(restarted.Run(restarted.Client.Flush()), Is.Null);
            Assert.That(restarted.SentIds, Is.EqualTo(ids));
            Assert.That(restarted.Events.Single().Header("Authorization"), Is.EqualTo("Bearer linked"));
            Assert.That(restarted.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Events }));
            Assert.That(h.Platform.Store.ContainsKey(Harness.SessionKey), Is.False);
        }

        [Test]
        public void OptingOutBeforeStartKeepsThePlayerAndErasesTheQueueAnEarlierRunSaved()
        {
            var h = Linked();
            Connect(h);
            h.Track(1);
            h.Client.Persist();
            h.Client.Stop();

            var next = new Harness(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(h.Platform.Store));
            next.Client.Enabled = false;
            Assert.That(next.Run(next.Client.Start()), Is.Null);
            Assert.That(next.Client.PlayerId, Is.EqualTo("verified"));
            Assert.That(next.Platform.Store[Harness.QueueKey + ".verified.verified"], Is.Empty);
            next.Client.Enabled = true;
            Assert.That(next.Client.Queued, Is.Zero);
            Assert.That(next.Run(next.Client.Flush()), Is.Null);
            Assert.That(next.Events, Is.Empty);
        }

        [Test]
        public void ARefreshedLinkedSessionIsSavedForTheNextLaunch()
        {
            var h = Linked();
            Connect(h);
            Assert.That(h.Platform.Store[Harness.LinkedSessionKey], Is.EqualTo("{\"playerId\":\"verified\",\"accessToken\":\"linked\",\"refreshToken\":\"rotate\"}"));
            h.Platform.Reply(Paths.Rewards, Answer.Code(401, "unauthorized"));
            Assert.That(h.Run(h.Client.Rewards()).Error, Is.Null);
            Assert.That(h.Platform.Store[Harness.LinkedSessionKey], Is.EqualTo("{\"playerId\":\"verified\",\"accessToken\":\"at-r-1\",\"refreshToken\":\"rt-r-1\"}"));
            h.Client.Stop();

            var restarted = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(h.Platform.Store));
            Assert.That(restarted.Client.PlayerId, Is.EqualTo("verified"));
            Assert.That(restarted.Run(restarted.Client.Rewards()).Error, Is.Null);
            Assert.That(restarted.Platform.RequestsTo(Paths.Rewards).Single().Header("Authorization"), Is.EqualTo("Bearer at-r-1"));
        }

        [Test]
        public void SigningOutErasesTheSavedSessionSoTheNextLaunchHasNoPlayer()
        {
            var h = Linked();
            Connect(h);
            h.Platform.Reply(Out, Answer.Of(204));
            Assert.That(h.Run(h.Client.SignOut()), Is.Null);
            Assert.That(h.Platform.Store[Harness.LinkedSessionKey], Is.Empty);
            h.Client.Stop();

            var restarted = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(h.Platform.Store));
            Assert.That(restarted.Client.PlayerId, Is.Null);
            Assert.That(restarted.Client.Track("signed.out"), Is.Null);
            Assert.That(restarted.Platform.Requests, Is.Empty);
        }

        [Test]
        public void TrackingWithNoLinkedPlayerIsDroppedAndAGuestSessionIsNotALinkedPlayer()
        {
            var legacy = Harness.Started();
            Assert.That(legacy.Client.PlayerId, Is.EqualTo("player-1"));
            legacy.Client.Stop();

            var linked = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(legacy.Platform.Store));
            Assert.That(linked.Client.PlayerId, Is.Null);
            Assert.That(linked.Client.Track("before.sign.in"), Is.Null);
            Assert.That(linked.Client.Queued, Is.Zero);
            Assert.That(linked.Platform.Logs, Is.EqualTo(new[] { "dropped an event because no linked player is signed in" }));
            Assert.That(linked.Platform.Requests, Is.Empty);

            var quiet = Harness.Started(o => { o.Mode = PlayTokenMode.Linked; o.Debug = false; });
            Assert.That(quiet.Client.Track("before.sign.in"), Is.Null);
            Assert.That(quiet.Platform.Logs, Is.Empty);
        }

        [Test]
        public void SigningOutWhenAnUnauthorizedResponseIsReportedDoesNotRefreshTheSession()
        {
            var h = Linked();
            Connect(h);
            h.Platform.Reply(Paths.Rewards, Answer.Of(401));
            h.Platform.Reply(Out, Answer.Of(204));
            var signOutResult = "sign-out did not run";
            h.Platform.OnLog = message =>
            {
                if (message == "GET /v1/sdk/players/me/rewards answered 401, attempt 1")
                    signOutResult = h.Run(h.Client.SignOut());
            };

            Assert.That(h.Run(h.Client.Rewards()).Error, Is.EqualTo("invalid_session_state"));
            Assert.That(signOutResult, Is.Null);
            Assert.That(h.Platform.RequestsTo(Paths.Refresh), Is.Empty);
            Assert.That(h.Client.PlayerId, Is.Null);
        }

        [Test]
        public void SignOutDuringAnInFlightRewardRequestInvalidatesTheResponse()
        {
            var h = Linked();
            Connect(h);
            var reading = h.Platform.Hold(Paths.Rewards);
            var rewards = h.Client.Rewards();
            h.Platform.Reply(Out, Answer.Of(204));
            Assert.That(h.Run(h.Client.SignOut()), Is.Null);
            reading.Release(Answer.Of(200, "{\"mode\":\"points\"}"));
            Assert.That(h.Run(rewards).Error, Is.EqualTo("invalid_session_state"));
        }
    }
}
