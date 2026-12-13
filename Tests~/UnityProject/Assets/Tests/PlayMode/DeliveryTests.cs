using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlayTokenSdkTests
{
    [Timeout(60000)]
    public sealed class DeliveryTests : ScriptedTest
    {
        const string UuidV7 = "^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$";

        [UnityTest]
        public IEnumerator TrackAndFlushDeliverTheEventJson()
        {
            yield return Started();
            var id = PlayToken.Track("level_complete", new Dictionary<string, object> { ["level"] = 3, ["mode"] = "hard", ["score"] = 1.5, ["won"] = true, ["none"] = null });
            StringAssert.IsMatch(UuidV7, id);
            Assert.AreEqual(1, PlayToken.Queued);

            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(1, events.Count);
            var sent = events[0];
            StringAssert.IsMatch(
                "^\\{\"events\":\\[\\{\"id\":\"" + id + "\",\"name\":\"level_complete\",\"timestamp\":\"\\d{4}-\\d{2}-\\d{2}T\\d{2}:\\d{2}:\\d{2}\\.\\d{3}Z\"," +
                "\"properties\":\\{\"level\":3,\"mode\":\"hard\",\"score\":1\\.5,\"won\":true,\"none\":null\\}\\}\\]\\}$",
                sent.Body);
            Assert.AreEqual("application/json", sent.Header("Content-Type"));
            Assert.AreEqual("Bearer access-1", sent.Header("Authorization"));
            Assert.AreEqual("1", sent.Header("PlayToken-Attempt"));
            Assert.IsNull(sent.Header("PlayToken-Key"));
            StringAssert.IsMatch("^[0-9a-f]{32}$", sent.Header("PlayToken-Request-Id"));
            Assert.AreEqual("unity/" + PlayToken.SdkVersion + "; platform=" + Application.platform, sent.Header("PlayToken-Client"));
            Assert.AreEqual(0, PlayToken.Queued);
            Assert.AreEqual(1, PlayToken.Stats.Accepted);
        }

        [UnityTest]
        public IEnumerator FlushAtStartsASendWithoutFlush()
        {
            yield return Started(Options(flushAt: 3));
            var ids = new[] { PlayToken.Track("a"), PlayToken.Track("b") };
            yield return Sdk.Seconds(0.3f);
            Assert.AreEqual(0, server.Count(ScriptedServer.Events));

            var third = PlayToken.Track("c");
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 1 && PlayToken.Queued == 0);

            CollectionAssert.AreEqual(new[] { ids[0], ids[1], third }, server.To(ScriptedServer.Events)[0].EventIds());
            Assert.AreEqual(0, PlayToken.Queued);
            Assert.AreEqual(3, PlayToken.Stats.Accepted);
        }

        [UnityTest]
        public IEnumerator TheIntervalTimerSendsWithoutFlush()
        {
            yield return Started(Options(flushIntervalMs: 300));
            var before = server.NowMs;
            var id = PlayToken.Track("timed");
            PlayToken.Track("timed_again");
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 1, 5f);

            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(1, events.Count, "the timer did not send");
            Assert.AreEqual(id, events[0].EventIds()[0]);
            Assert.AreEqual(2, events[0].EventIds().Count);
            Assert.GreaterOrEqual(events[0].ReceivedMs - before, 290, "sent before FlushIntervalMs");
        }

        [UnityTest]
        public IEnumerator TimerAndRetriesStillSendWhenTimeScaleIsZero()
        {
            server.On(ScriptedServer.Events, Reply.Unavailable(null));
            yield return Started(Options(flushIntervalMs: 300, retryBaseMs: 100));
            Time.timeScale = 0;
            var id = PlayToken.Track("paused_game");
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 2, 8f);

            Assert.AreEqual(0f, Time.timeScale);
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(2, events.Count, "with timeScale 0 the timer or the retry did not run");
            Assert.AreEqual(events[0].Header("PlayToken-Request-Id"), events[1].Header("PlayToken-Request-Id"));
            Assert.AreEqual("2", events[1].Header("PlayToken-Attempt"));
            CollectionAssert.AreEqual(new[] { id }, events[1].EventIds());
            yield return Sdk.Until(() => PlayToken.Queued == 0);
            Assert.AreEqual(1, PlayToken.Stats.Accepted);
        }

        [UnityTest]
        public IEnumerator A503WithRetryAfterIsRetriedAfterTheWaitWithTheSameRequestId()
        {
            server.On(ScriptedServer.Events, Reply.Unavailable("1"));
            yield return Started();
            var id = PlayToken.Track("retry_me");
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual(events[0].Header("PlayToken-Request-Id"), events[1].Header("PlayToken-Request-Id"));
            Assert.AreEqual("1", events[0].Header("PlayToken-Attempt"));
            Assert.AreEqual("2", events[1].Header("PlayToken-Attempt"));
            Assert.AreEqual(events[0].Body, events[1].Body);
            CollectionAssert.AreEqual(new[] { id }, events[1].EventIds());
            Assert.GreaterOrEqual(events[1].ReceivedMs - events[0].AnsweredMs, 995, "retried before Retry-After");
            Assert.AreEqual(1, PlayToken.Stats.Accepted);
        }

        [UnityTest]
        public IEnumerator A400DropsTheBatchAndFlushReturnsItsCode()
        {
            server.On(ScriptedServer.Events, Reply.Error(400, "invalid_batch"), new Reply { Status = 413 });
            yield return Started();
            PlayToken.Track("refused");
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.AreEqual("invalid_batch", Sdk.Done(flush, "Flush"));
            Assert.AreEqual(0, PlayToken.Queued);
            Assert.AreEqual(1, server.Count(ScriptedServer.Events));

            PlayToken.Track("too_large");
            flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.AreEqual("http_413", Sdk.Done(flush, "Flush"));
            Assert.AreEqual(0, PlayToken.Queued);

            flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            Assert.AreEqual(2, server.Count(ScriptedServer.Events));
            Assert.AreEqual(0, PlayToken.Stats.Accepted);
        }

        [UnityTest]
        public IEnumerator A426StopsTheSdk()
        {
            server.On(ScriptedServer.Events, Reply.Error(426, "sdk_upgrade_required"));
            yield return Started();
            PlayToken.Track("old_sdk");
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.AreEqual("sdk_upgrade_required", Sdk.Done(flush, "Flush"));
            Assert.AreEqual(0, PlayToken.Queued);
            Assert.IsNull(PlayToken.Track("after_426"));
            Assert.AreEqual("disabled", Sdk.Done(PlayToken.GetRewards(), "GetRewards").Error);
            flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.AreEqual("disabled", Sdk.Done(flush, "Flush"));
            Assert.AreEqual(1, server.Count(ScriptedServer.Events));
        }

        [UnityTest]
        public IEnumerator ANetworkFailureReturnsNetworkErrorAndKeepsTheBatch()
        {
            yield return Started(Options(retryBaseMs: 1));
            server.Stop();
            var id = PlayToken.Track("offline");
            var flush = PlayToken.Flush();
            yield return Finish(flush, 20f);

            Assert.AreEqual("network_error", Sdk.Done(flush, "Flush"));
            Assert.AreEqual(1, PlayToken.Queued);
            Assert.AreEqual(0, server.Count(ScriptedServer.Events));

            server.Start();
            flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(1, events.Count);
            CollectionAssert.AreEqual(new[] { id }, events[0].EventIds());
            Assert.AreEqual(0, PlayToken.Queued);
        }

        [UnityTest]
        public IEnumerator ADroppedConnectionIsANetworkError()
        {
            server.Always(ScriptedServer.Events, Reply.Dropped());
            yield return Started(Options(retryBaseMs: 1));
            PlayToken.Track("dropped");
            var flush = PlayToken.Flush();
            yield return Finish(flush, 20f);

            Assert.AreEqual("network_error", Sdk.Done(flush, "Flush"));
            Assert.AreEqual(1, PlayToken.Queued);
            Assert.GreaterOrEqual(server.Count(ScriptedServer.Events), 8);
        }

        [UnityTest]
        public IEnumerator SetEnabledFalseDropsQueuedEventsAndLaterTrackReturnsNull()
        {
            yield return Started();
            var dropped = new[] { PlayToken.Track("a"), PlayToken.Track("b") };
            Assert.AreEqual(2, PlayToken.Queued);

            PlayToken.SetEnabled(false);
            Assert.AreEqual(0, PlayToken.Queued);
            Assert.IsNull(PlayToken.Track("while_off"));
            var flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.AreEqual("disabled", Sdk.Done(flush, "Flush"));
            Assert.AreEqual("disabled", Sdk.Done(PlayToken.GetPortalLink(), "GetPortalLink").Error);
            Assert.AreEqual(0, server.Count(ScriptedServer.Events));

            PlayToken.SetEnabled(true);
            var kept = PlayToken.Track("after_on");
            flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(1, events.Count);
            CollectionAssert.AreEqual(new[] { kept }, events[0].EventIds());
            CollectionAssert.DoesNotContain(events[0].EventIds(), dropped[0]);
        }

        [UnityTest]
        public IEnumerator TrackFromAWorkerThreadIsDelivered()
        {
            yield return Started();
            string id = null;
            Exception thrown = null;
            var worker = new Thread(() =>
            {
                try { id = PlayToken.Track("from_thread", new Dictionary<string, object> { ["thread"] = Thread.CurrentThread.ManagedThreadId }); }
                catch (Exception e) { thrown = e; }
            });
            worker.Start();
            yield return Sdk.Until(() => !worker.IsAlive);

            Assert.IsNull(thrown);
            StringAssert.IsMatch(UuidV7, id);
            var flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            CollectionAssert.AreEqual(new[] { id }, server.To(ScriptedServer.Events)[0].EventIds());
        }

        [UnityTest]
        public IEnumerator A401RefreshesTheSessionAndResendsWithTheNewToken()
        {
            server.On(ScriptedServer.Events, Reply.Error(401, "unauthorized"));
            yield return Started();
            var id = PlayToken.Track("needs_refresh");
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(2, events.Count);
            Assert.AreEqual("Bearer access-1", events[0].Header("Authorization"));
            Assert.AreEqual("Bearer access-2", events[1].Header("Authorization"));
            Assert.AreEqual(events[0].Header("PlayToken-Request-Id"), events[1].Header("PlayToken-Request-Id"));
            Assert.AreEqual("2", events[1].Header("PlayToken-Attempt"));
            CollectionAssert.AreEqual(new[] { id }, events[1].EventIds());
            var refresh = server.To(ScriptedServer.Refresh);
            Assert.AreEqual(1, refresh.Count);
            Assert.AreEqual("{\"refreshToken\":\"refresh-1\"}", refresh[0].Body);
            Assert.IsNull(refresh[0].Header("Authorization"));
            Assert.AreEqual("{\"playerId\":\"player-1\",\"accessToken\":\"access-2\",\"refreshToken\":\"refresh-2\"}", Prefs(SessionKey));
            Assert.AreEqual("player-1", PlayToken.PlayerId);
        }

        [UnityTest]
        public IEnumerator PerEventResultsAreCountedAndRetryEventsAreResent()
        {
            server.On(ScriptedServer.Events, request => Reply.Results(request, "accepted", "duplicate", "rejected", "retry", "accepted"));
            yield return Started();
            var ids = new[] { PlayToken.Track("a"), PlayToken.Track("b"), PlayToken.Track("c"), PlayToken.Track("d"), PlayToken.Track("e") };
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(2, events.Count);
            CollectionAssert.AreEqual(ids, events[0].EventIds());
            CollectionAssert.AreEqual(new[] { ids[3] }, events[1].EventIds());
            Assert.AreEqual(5, events[0].EventIds().Count);
            var stats = PlayToken.Stats;
            Assert.AreEqual(3, stats.Accepted);
            Assert.AreEqual(1, stats.Duplicate);
            Assert.AreEqual(1, stats.Rejected);
            Assert.AreEqual(1, stats.Retry);
            Assert.AreEqual(0, PlayToken.Queued);
        }

        [UnityTest]
        public IEnumerator AnUnknownStatusKeepsTheWholeBatchAndItsDeliveryIdentity()
        {
            server.On(ScriptedServer.Events, request => Reply.Results(request, "rejected", "unknown_status"));
            yield return Started();
            var ids = new[] { PlayToken.Track("first"), PlayToken.Track("second") };
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(2, events.Count);
            CollectionAssert.AreEqual(ids, events[1].EventIds());
            Assert.AreEqual(events[0].Header("PlayToken-Request-Id"), events[1].Header("PlayToken-Request-Id"));
            Assert.AreEqual(2, PlayToken.Stats.Accepted);
            Assert.AreEqual(0, PlayToken.Stats.Rejected);
            Assert.AreEqual(0, PlayToken.Queued);
        }

        [UnityTest]
        public IEnumerator ASuccessThatDoesNotMatchTheBatchKeepsItAndSendsAgain()
        {
            server.On(ScriptedServer.Events, Reply.Json(200, "<html>sign in to the Wi-Fi</html>"));
            yield return Started();
            var id = PlayToken.Track("captive_portal");
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(2, events.Count);
            CollectionAssert.AreEqual(new[] { id }, events[1].EventIds());
            Assert.AreEqual(1, PlayToken.Stats.Accepted);
        }

        [UnityTest]
        public IEnumerator PropertyValuesAreWrittenAsJson()
        {
            yield return Started();
            var properties = new Dictionary<string, object>
            {
                ["f"] = 0.25f,
                ["d"] = -2.5,
                ["m"] = 1.75m,
                ["u"] = ulong.MaxValue,
                ["l"] = long.MinValue,
                ["b"] = (byte)7,
                ["nan"] = double.NaN,
                ["inf"] = float.PositiveInfinity,
                ["vector"] = new Vector2Int(1, 2),
                ["quote"] = "say \"hi\"\n\\",
                ["no"] = false,
            };
            var id = PlayToken.Track("typed", properties);
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var body = server.To(ScriptedServer.Events)[0].Body;
            StringAssert.Contains(id, body);
            StringAssert.Contains(
                "\"properties\":{\"f\":0.25,\"d\":-2.5,\"m\":1.75,\"u\":18446744073709551615,\"l\":-9223372036854775808,\"b\":7," +
                "\"nan\":null,\"inf\":null,\"vector\":\"(1, 2)\",\"quote\":\"say \\\"hi\\\"\\u000a\\\\\",\"no\":false}",
                body);
        }

        [UnityTest]
        public IEnumerator BadEventsAreIgnored()
        {
            yield return Started();
            Assert.IsNull(PlayToken.Track(null));
            Assert.IsNull(PlayToken.Track(""));
            Assert.IsNull(PlayToken.Track(new string('x', 101)));
            Assert.IsNull(PlayToken.Track("big", new Dictionary<string, object> { ["blob"] = new string('y', 8200) }));
            Assert.IsNotNull(PlayToken.Track(new string('x', 100)));
            Assert.AreEqual(1, PlayToken.Queued);
        }
    }
}
