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
            Assert.That(request.Code, Is.EqualTo("ABC0123456"));
            Assert.That(request.IntervalSeconds, Is.EqualTo(3));
            Assert.That(request.VerificationUrl, Is.EqualTo("https://pay.example/connect"));
            Assert.That(request.ExpiresAt, Is.EqualTo("2026-12-12T00:00:00Z"));
            Assert.That(h.Run(h.Client.CompleteSignIn()), Is.Null);
            Assert.That(h.Client.PlayerId, Is.EqualTo("verified"));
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
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Events.Single().Header("Authorization"), Is.EqualTo("Bearer linked"));
            h.Track(1);
            h.Client.Persist();
            Assert.That(h.Platform.Store.Keys.Single(), Is.EqualTo(Harness.QueueKey + ".verified.verified"));
            h.Platform.Reply(Out, Answer.Of(204));
            Assert.That(h.Run(h.Client.SignOut()), Is.Null);
            Assert.That(h.Platform.RequestsTo(Out).Single().Json["refreshToken"].ToString(), Is.EqualTo("rotate"));
            Assert.That(h.Client.PlayerId, Is.Null);
            Assert.That(h.Client.Queued, Is.Zero);
            Assert.That(h.Client.Track("signed.out"), Is.Null);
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
            Assert.That(restored.Client.Queued, Is.Zero);
            restored.Platform.Reply(Begin, Answer.Of(200, Request));
            restored.Platform.Reply(Poll, Answer.Of(200, Session.Replace("verified", "another-player")));
            Assert.That(restored.Run(restored.Client.BeginSignIn()).Error, Is.Null);
            Assert.That(restored.Run(restored.Client.CompleteSignIn()), Is.Null);
            Assert.That(restored.Client.Queued, Is.Zero);
            restored.Client.Stop();

            var original = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(h.Platform.Store));
            Connect(original);
            Assert.That(original.Client.Queued, Is.EqualTo(1));
            Assert.That(original.Run(original.Client.Flush()), Is.Null);
            Assert.That(original.SentIds, Is.EqualTo(ids));
        }

        [Test]
        public void DisablingBeforeReconnectRetiresAnEarlierLinkedQueue()
        {
            var prior = Linked();
            Connect(prior);
            var before = prior.Client.Track("before.opt_out");
            prior.Client.Persist();
            prior.Client.Stop();
            var restored = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(prior.Platform.Store));

            restored.Client.Enabled = false;
            restored.Client.Enabled = true;
            Connect(restored);
            Assert.That(restored.Client.Queued, Is.Zero);
            var after = restored.Client.Track("after.opt_out");
            Assert.That(restored.Run(restored.Client.Flush()), Is.Null);
            Assert.That(restored.SentIds, Is.EqualTo(new[] { after }));
            Assert.That(restored.SentIds, Does.Not.Contain(before));
        }

        [Test]
        public void EventsTrackedAfterOptOutCanSurviveAnotherRestart()
        {
            var h = Linked();
            Connect(h);
            var key = Harness.QueueKey + ".verified.verified";
            h.Client.Track("before");
            h.Client.Persist();

            h.Client.Enabled = false;
            Assert.That(h.Platform.Store[key], Is.Empty);
            h.Client.Enabled = true;
            var after = h.Client.Track("after");
            h.Client.Persist();
            h.Client.Stop();

            var restarted = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(h.Platform.Store));
            Connect(restarted);
            Assert.That(restarted.Run(restarted.Client.Flush()), Is.Null);
            Assert.That(restarted.SentIds, Is.EqualTo(new[] { after }));
        }

        [Test]
        public void AStaleLinkedInstanceCannotOverwriteQueuesSavedAfterOptOut()
        {
            var old = Linked();
            Connect(old);
            old.Client.Track("stale");
            var newer = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(old.Platform.Store));
            newer.Client.Enabled = false;
            newer.Client.Enabled = true;
            Connect(newer);
            var fresh = newer.Client.Track("current");
            newer.Client.Persist();
            old.Client.Persist();

            var restored = Harness.Started(o => o.Mode = PlayTokenMode.Linked, new ScriptedPlatform(old.Platform.Store));
            Connect(restored);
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
            Assert.That(h.Platform.Store, Is.Empty);
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("load failed: load"));
            h.Platform.ThrowOnLoad = false;
            h.Client.Persist();
            Assert.That(h.Platform.Store[Harness.QueueKey + ".verified.verified"], Is.Not.Empty);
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
            Assert.That(h.Run(h.Client.BeginSignIn()).Error, Is.Null);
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
            h.Platform.Reply(Capture, Answer.Results("accepted"), Answer.Code(401, "unauthorized"));
            h.Track(1);
            h.Client.Persist();
            Assert.That(h.Platform.Saves, Is.Zero);
            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.Platform.RequestsTo(Capture).Single().Header("Authorization"), Is.EqualTo("Bearer capture"));
            h.Track(1);
            Assert.That(h.Run(h.Client.Flush()), Is.EqualTo("unauthorized"));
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
            Assert.That(h.Platform.RequestsTo(Paths.Guest), Is.Empty);
            var saved = Harness.QueueKey + ".verified.verified";
            Assert.That(h.Platform.Store[saved], Is.Not.Empty);
            Assert.That(h.Run(h.Client.SignOut()), Is.Null);
            Assert.That(h.Platform.Store[saved], Is.Empty);
        }

        [Test]
        public void ASlowSignOutRejectsAnotherSignOutAndClearsTheLocalSessionImmediately()
        {
            var h = Linked();
            Connect(h);
            var held = h.Platform.Hold(Out);
            var leaving = h.Client.SignOut();

            Assert.That(held.Started, Is.True);
            Assert.That(leaving.IsCompleted, Is.False);
            Assert.That(h.Client.PlayerId, Is.Null);
            Assert.That(h.Client.Track("after.sign_out"), Is.Null);
            Assert.That(h.Run(h.Client.SignOut()), Is.EqualTo("invalid_session_state"));

            held.Release(Answer.Of(204));
            Assert.That(h.Run(leaving), Is.Null);
            Assert.That(h.Platform.RequestsTo(Out), Has.Count.EqualTo(1));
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
