using System;
using System.Collections;
using System.Text.RegularExpressions;
using System.Threading;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PlayTokenSdkTests
{
    [Timeout(60000)]
    public sealed class LifecycleTests : ScriptedTest
    {
        [UnityTest]
        public IEnumerator InitCreatesOneHostThatSurvivesASceneLoad()
        {
            var runnerScene = SceneManager.GetActiveScene();
            var level = SceneManager.CreateScene("PlayTokenLevel" + Guid.NewGuid().ToString("N"));
            SceneManager.SetActiveScene(level);
            var sentinel = new GameObject("SceneSentinel");
            Assert.AreEqual(level, sentinel.scene);

            PlayToken.Init(apiKey, Options());
            Assert.AreEqual(1, Sdk.Hosts().Count);
            var host = Sdk.Host();
            Assert.AreEqual("DontDestroyOnLoad", host.scene.name);

            var next = SceneManager.CreateScene("PlayTokenNextLevel" + Guid.NewGuid().ToString("N"));
            SceneManager.SetActiveScene(next);
            yield return SceneManager.UnloadSceneAsync(level);
            yield return null;

            Assert.IsTrue(sentinel == null, "the level was not unloaded");
            Assert.IsTrue(host != null, "the PlayToken GameObject did not survive the scene change");
            Assert.AreEqual(1, Sdk.Hosts().Count);
            yield return Sdk.Until(() => PlayToken.PlayerId != null);
            Assert.AreEqual("player-1", PlayToken.PlayerId);
            var id = PlayToken.Track("after_scene_change");
            var flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            CollectionAssert.AreEqual(new[] { id }, server.To(ScriptedServer.Events)[0].EventIds());

            SceneManager.SetActiveScene(runnerScene);
            yield return SceneManager.UnloadSceneAsync(next);
        }

        [UnityTest]
        public IEnumerator InitSendsTheGuestCallAndStoresTheSession()
        {
            yield return Started();

            var guests = server.To(ScriptedServer.Guest);
            Assert.AreEqual(1, guests.Count);
            var guest = guests[0];
            Assert.AreEqual(apiKey, guest.Header("PlayToken-Key"));
            Assert.AreEqual("unity/" + PlayToken.SdkVersion + "; platform=" + Application.platform, guest.Header("PlayToken-Client"));
            if (Application.platform == RuntimePlatform.OSXEditor)
                Assert.AreEqual("unity/" + PlayToken.SdkVersion + "; platform=OSXEditor", guest.Header("PlayToken-Client"));
            Assert.IsNull(guest.Header("Authorization"));
            Assert.AreEqual("1", guest.Header("PlayToken-Attempt"));
            StringAssert.IsMatch("^[0-9a-f]{32}$", guest.Header("PlayToken-Request-Id"));
            StringAssert.IsMatch("^00-[0-9a-f]{32}-[0-9a-f]{16}-01$", guest.Header("traceparent"));
            StringAssert.IsMatch(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$", guest.Header("PlayToken-Sent-At"));
            Assert.AreEqual("", guest.Body);

            var stored = Prefs(SessionKey);
            Assert.AreEqual("{\"playerId\":\"player-1\",\"accessToken\":\"access-1\",\"refreshToken\":\"refresh-1\"}", stored);
            Assert.AreEqual(0, PlayToken.Queued);
        }

        [UnityTest]
        public IEnumerator AStoredSessionIsReusedWithoutAGuestCall()
        {
            PlayerPrefs.SetString(SessionKey, "{\"playerId\":\"stored-player\",\"accessToken\":\"stored-access\",\"refreshToken\":\"stored-refresh\"}");
            PlayerPrefs.Save();

            yield return Started(playerId: "stored-player");
            var id = PlayToken.Track("level_complete");
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            Assert.AreEqual(0, server.Count(ScriptedServer.Guest));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(1, events.Count);
            Assert.AreEqual("Bearer stored-access", events[0].Header("Authorization"));
            CollectionAssert.AreEqual(new[] { id }, events[0].EventIds());
        }

        [UnityTest]
        public IEnumerator ASecondInitIsIgnored()
        {
            PlayToken.Init(apiKey, Options());
            PlayToken.Init("pt_pk_test_editor_other", Options(flushAt: 1));
            yield return Sdk.Until(() => PlayToken.PlayerId != null);
            yield return Sdk.Seconds(0.3f);

            Assert.AreEqual(1, Sdk.Hosts().Count);
            var guests = server.To(ScriptedServer.Guest);
            Assert.AreEqual(1, guests.Count);
            Assert.AreEqual(apiKey, guests[0].Header("PlayToken-Key"));
            PlayToken.Track("one");
            yield return Sdk.Seconds(0.3f);
            Assert.AreEqual(0, server.Count(ScriptedServer.Events), "the second Init changed FlushAt");
            Sdk.ClearPrefs("pt_pk_test_editor_other");
        }

        [UnityTest]
        public IEnumerator InitWithBadInputLeavesNoHostAndCanBeRetried()
        {
            var bad = new (string key, PlayTokenOptions options)[]
            {
                (null, Options()),
                ("", Options()),
                ("bad key", Options()),
                ("café", Options()),
                (apiKey, null),
                (apiKey, new PlayTokenOptions()),
                (apiKey, new PlayTokenOptions { ApiUrl = "not a url" }),
                (apiKey, new PlayTokenOptions { ApiUrl = "ftp://127.0.0.1/" }),
                (apiKey, new PlayTokenOptions { ApiUrl = "/v1/relative" }),
            };
            foreach (var (key, options) in bad)
            {
                PlayToken.Init(key, options);
                yield return null;
                Assert.AreEqual(0, Sdk.Hosts().Count, "Init left a GameObject for key " + key + " and url " + options?.ApiUrl);
                Assert.AreEqual("not_started", Sdk.Done(PlayToken.Flush(), "Flush"));
                Assert.IsNull(PlayToken.PlayerId);
            }
            Assert.AreEqual(0, server.All().Count);

            yield return Started(new PlayTokenOptions { ApiUrl = server.Url + "/", Mode = PlayTokenMode.Legacy, Debug = true });
            Assert.AreEqual(1, Sdk.Hosts().Count);
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
        }

        [UnityTest]
        public IEnumerator InitFromAWorkerThreadDoesNothingAndDoesNotThrow()
        {
            Exception thrown = null;
            var worker = new Thread(() =>
            {
                try { PlayToken.Init(apiKey, Options()); }
                catch (Exception e) { thrown = e; }
            });
            worker.Start();
            yield return Sdk.Until(() => !worker.IsAlive);
            yield return null;

            Assert.IsNull(thrown);
            Assert.AreEqual(0, Sdk.Hosts().Count);
            Assert.AreEqual("not_started", Sdk.Done(PlayToken.Flush(), "Flush"));
            yield return Started();
        }

        [UnityTest]
        public IEnumerator DestroyingTheHostTurnsTheSdkOffUntilTheNextInit()
        {
            yield return Started();
            PlayToken.Track("queued_before_destroy");
            Assert.AreEqual(1, PlayToken.Queued);

            Object.Destroy(Sdk.Host());
            yield return null;

            Assert.AreEqual(0, Sdk.Hosts().Count);
            Assert.IsNull(PlayToken.PlayerId);
            Assert.AreEqual(0, PlayToken.Queued);
            Assert.IsNull(PlayToken.Track("after_destroy"));
            Assert.AreEqual("not_started", Sdk.Done(PlayToken.Flush(), "Flush"));
            Assert.AreEqual("not_started", Sdk.Done(PlayToken.GetRewards(), "GetRewards").Error);
            Assert.AreEqual("not_started", Sdk.Done(PlayToken.GetAccessToken(), "GetAccessToken").Error);
            Assert.IsFalse(PlayToken.SharedOrigin);
            Assert.AreEqual("not_started", Sdk.Done(PlayToken.GetCatalog(), "GetCatalog").Error);
            Assert.AreEqual("not_started", Sdk.Done(PlayToken.GetItems(), "GetItems").Error);
            Assert.AreEqual("not_started", Sdk.Done(PlayToken.BuyItem("shop.sword", "order-after-stop"), "BuyItem").Error);
            yield return Sdk.Seconds(0.2f);
            Assert.AreEqual(1, server.All().Count, "only the original guest sign-in should reach the server");

            yield return Started();
            Assert.AreEqual(1, Sdk.Hosts().Count);
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest), "the second Init should reuse the stored session");
            var id = PlayToken.Track("after_second_init");
            var flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(1, events.Count);
            CollectionAssert.AreEqual(new[] { id }, events[0].EventIds());
        }

        [UnityTest]
        public IEnumerator DestroyingTheHostDuringASendEndsTheFlushWithDisabled()
        {
            server.On(ScriptedServer.Events, new Reply { Status = 202, Body = "{\"results\":[]}", DelayMs = 1500 });
            yield return Started();
            PlayToken.Track("in_flight");
            var flush = PlayToken.Flush();
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 1);
            Object.Destroy(Sdk.Host());
            yield return Finish(flush);

            Assert.AreEqual("disabled", Sdk.Done(flush, "Flush"));
        }

        [UnityTest]
        public IEnumerator DestroyingTheHostDuringARetryWaitEndsTheFlushWithDisabled()
        {
            server.On(ScriptedServer.Events, Reply.Unavailable("2"));
            yield return Started();
            PlayToken.Track("waiting");
            var flush = PlayToken.Flush();
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 1);
            yield return Sdk.Seconds(0.2f);
            Object.Destroy(Sdk.Host());
            yield return Finish(flush, 6f);

            Assert.AreEqual("disabled", Sdk.Done(flush, "Flush"));
            Assert.AreEqual(1, server.Count(ScriptedServer.Events));
        }

        [UnityTest]
        public IEnumerator ARefusedGuestCallStopsTheSdkForTheRun()
        {
            server.On(ScriptedServer.Guest, Reply.Error(401, "invalid_key"));
            PlayToken.Init(apiKey, Options());
            yield return Sdk.Until(() => server.Count(ScriptedServer.Guest) == 1);
            yield return Sdk.Seconds(0.2f);

            Assert.IsNull(PlayToken.PlayerId);
            Assert.IsNull(PlayToken.Track("after_refusal"));
            var flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.AreEqual("disabled", Sdk.Done(flush, "Flush"));
            Assert.AreEqual("disabled", Sdk.Done(PlayToken.GetRewards(), "GetRewards").Error);
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
            Assert.IsNull(Prefs(SessionKey));
        }

        [UnityTest]
        public IEnumerator AGuestCallThatFailsWithA503IsRetriedByTheNextFlush()
        {
            server.On(ScriptedServer.Guest, Reply.Unavailable(null));
            PlayToken.Init(apiKey, Options());
            yield return Sdk.Until(() => server.Count(ScriptedServer.Guest) == 1);
            yield return Sdk.Seconds(0.2f);
            Assert.IsNull(PlayToken.PlayerId);

            var id = PlayToken.Track("after_503");
            var flush = PlayToken.Flush();
            yield return Finish(flush);

            Assert.IsNull(Sdk.Done(flush, "Flush"));
            Assert.AreEqual(2, server.Count(ScriptedServer.Guest));
            Assert.AreEqual("player-1", PlayToken.PlayerId);
            CollectionAssert.AreEqual(new[] { id }, server.To(ScriptedServer.Events)[0].EventIds());
        }

        [UnityTest]
        public IEnumerator SetEnabledFalseBeforeInitSendsNothingUntilTurnedOn()
        {
            PlayToken.SetEnabled(false);
            PlayToken.Init(apiKey, Options());
            yield return Sdk.Seconds(0.5f);

            Assert.AreEqual(1, Sdk.Hosts().Count);
            Assert.AreEqual(0, server.All().Count, "a disabled SDK created a guest player");
            Assert.IsNull(PlayToken.PlayerId);
            Assert.IsNull(PlayToken.Track("while_off"));
            Assert.AreEqual("disabled", Sdk.Done(PlayToken.Flush(), "Flush"));

            PlayToken.SetEnabled(true);
            var id = PlayToken.Track("after_on");
            Assert.IsNotNull(id);
            var flush = PlayToken.Flush();
            yield return Finish(flush);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
            CollectionAssert.AreEqual(new[] { id }, server.To(ScriptedServer.Events)[0].EventIds());
        }

        [UnityTest]
        public IEnumerator PauseSavesTheQueueAndAFreshInitResendsTheSameEvents()
        {
            server.Always(ScriptedServer.Events, Reply.Unavailable("60"));
            yield return Started();
            var first = PlayToken.Track("saved_one");
            var second = PlayToken.Track("saved_two", new System.Collections.Generic.Dictionary<string, object> { ["n"] = 2 });

            Sdk.Host().SendMessage("OnApplicationPause", true);

            var saved = Prefs(QueueKey);
            Assert.IsNotNull(saved, "OnApplicationPause(true) did not write " + QueueKey);
            StringAssert.Contains(first, saved);
            StringAssert.Contains(second, saved);
            yield return Sdk.Until(() => server.To(ScriptedServer.Events).Exists(r => r.AnsweredMs > 0));
            yield return Sdk.Seconds(0.3f);
            Assert.AreEqual(1, server.Count(ScriptedServer.Events));
            Assert.AreEqual(2, PlayToken.Queued);

            Object.Destroy(Sdk.Host());
            yield return null;
            Assert.AreEqual(saved, Prefs(QueueKey));

            server.Always(ScriptedServer.Events, request => Reply.Results(request));
            PlayToken.Init(apiKey, Options(flushIntervalMs: 100));
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 2);

            var events = server.To(ScriptedServer.Events);
            Assert.AreEqual(2, events.Count);
            CollectionAssert.AreEqual(new[] { first, second }, events[1].EventIds());
            StringAssert.Contains("\"properties\":{\"n\":2}", events[1].Body);
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
            yield return Sdk.Until(() => Prefs(QueueKey) == "");
            Assert.AreEqual("", Prefs(QueueKey), "the saved queue was not cleared after delivery");
            Assert.AreEqual(2, PlayToken.Stats.Accepted);
        }

        [UnityTest]
        public IEnumerator DestroyingTheHostDuringASendKeepsTheSavedQueue()
        {
            server.Always(ScriptedServer.Events, new Reply { Status = 503, Body = "{\"code\":\"unavailable\"}", RetryAfter = "60", DelayMs = 800 });
            yield return Started();
            var id = PlayToken.Track("saved_then_destroyed");
            Sdk.Host().SendMessage("OnApplicationPause", true);
            var saved = Prefs(QueueKey);
            StringAssert.Contains(id, saved);
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 1);

            Object.Destroy(Sdk.Host());
            yield return Sdk.Until(() => server.To(ScriptedServer.Events).Exists(r => r.AnsweredMs > 0));
            yield return Sdk.Seconds(0.5f);

            Assert.AreEqual(saved, Prefs(QueueKey), "the server answered 503, yet the saved queue was emptied");
        }

        [UnityTest]
        public IEnumerator FocusLossAndQuitSaveTheQueueAndFlush()
        {
            yield return Started();
            var id = PlayToken.Track("focus_event");
            var host = Sdk.Host();

            host.SendMessage("OnApplicationFocus", true);
            host.SendMessage("OnApplicationPause", false);
            yield return Sdk.Seconds(0.3f);
            Assert.AreEqual(0, server.Count(ScriptedServer.Events));
            Assert.IsNull(Prefs(QueueKey));

            host.SendMessage("OnApplicationFocus", false);
            StringAssert.Contains(id, Prefs(QueueKey));
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 1 && Prefs(QueueKey) == "");
            CollectionAssert.AreEqual(new[] { id }, server.To(ScriptedServer.Events)[0].EventIds());
            Assert.AreEqual("", Prefs(QueueKey));

            var quitId = PlayToken.Track("quit_event");
            host.SendMessage("OnApplicationQuit");
            StringAssert.Contains(quitId, Prefs(QueueKey));
            yield return Sdk.Until(() => server.Count(ScriptedServer.Events) == 2);
            CollectionAssert.AreEqual(new[] { quitId }, server.To(ScriptedServer.Events)[1].EventIds());
        }

        [UnityTest]
        public IEnumerator SetEnabledFalseForgetsTheSavedQueue()
        {
            server.Always(ScriptedServer.Events, Reply.Unavailable("60"));
            yield return Started();
            var id = PlayToken.Track("to_forget");
            Sdk.Host().SendMessage("OnApplicationPause", true);
            StringAssert.Contains(id, Prefs(QueueKey));

            PlayToken.SetEnabled(false);
            yield return Sdk.Until(() => Prefs(QueueKey) == "");
            Assert.AreEqual("", Prefs(QueueKey));
            Assert.AreEqual(0, PlayToken.Queued);

            Object.Destroy(Sdk.Host());
            yield return null;
            PlayToken.SetEnabled(true);
            server.Always(ScriptedServer.Events, request => Reply.Results(request));
            PlayToken.Init(apiKey, Options(flushIntervalMs: 50));
            yield return Sdk.Seconds(0.5f);
            Assert.AreEqual(1, server.Count(ScriptedServer.Events), "a forgotten event was sent again");
        }

        [UnityTest]
        public IEnumerator DebugLogsArePrefixedAndNeverHoldTheKeyOrTokens()
        {
            var lines = new System.Collections.Generic.List<string>();
            Application.LogCallback collect = (message, stack, type) => { lock (lines) lines.Add(message); };
            Application.logMessageReceivedThreaded += collect;
            try
            {
                yield return Started();
                PlayToken.Track("logged");
                var flush = PlayToken.Flush();
                yield return Finish(flush);
                Assert.IsNull(Sdk.Done(flush, "Flush"));
            }
            finally { Application.logMessageReceivedThreaded -= collect; }

            string[] sdkLines;
            lock (lines) sdkLines = lines.FindAll(l => l.StartsWith("[PlayToken] ")).ToArray();
            Assert.IsNotEmpty(sdkLines);
            foreach (var line in sdkLines)
            {
                StringAssert.DoesNotContain(apiKey, line);
                StringAssert.DoesNotContain("access-1", line);
                StringAssert.DoesNotContain("refresh-1", line);
                StringAssert.DoesNotContain("\"events\"", line);
            }
            Assert.IsTrue(Array.Exists(sdkLines, l => Regex.IsMatch(l, "events answered 202 for 1 events, attempt 1")));
        }
    }
}
