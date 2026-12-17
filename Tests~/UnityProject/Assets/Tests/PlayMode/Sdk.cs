using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace PlayTokenSdkTests
{
    public static class Sdk
    {
        public const string HostName = "PlayToken";

        public static List<GameObject> Hosts() =>
            Resources.FindObjectsOfTypeAll<GameObject>().Where(g => g != null && g.name == HostName && g.scene.IsValid()).ToList();

        public static GameObject Host() => Hosts().Single();

        public static IEnumerator Reset()
        {
            foreach (var host in Hosts()) Object.Destroy(host);
            yield return null;
            PlayToken.SetEnabled(true);
            Time.timeScale = 1;
        }

        public static void ClearPrefs(string apiKey)
        {
            PlayerPrefs.DeleteKey("playtoken.session." + apiKey);
            PlayerPrefs.DeleteKey("playtoken.queue." + apiKey);
            PlayerPrefs.Save();
        }

        public static IEnumerator Until(Func<bool> done, float seconds = 10f)
        {
            var deadline = Time.realtimeSinceStartup + seconds;
            while (!done() && Time.realtimeSinceStartup < deadline) yield return null;
        }

        public static IEnumerator Frames(int count)
        {
            for (var i = 0; i < count; i++) yield return null;
        }

        public static IEnumerator Seconds(float seconds)
        {
            var end = Time.realtimeSinceStartup + seconds;
            while (Time.realtimeSinceStartup < end) yield return null;
        }

        public static T Done<T>(Task<T> task, string what)
        {
            Assert.IsTrue(task.IsCompleted, what + " did not finish in time");
            Assert.IsFalse(task.IsFaulted, what + " faulted");
            return task.Result;
        }
    }

    public abstract class ScriptedTest
    {
        protected ScriptedServer server;
        protected string apiKey;

        protected string SessionKey => "playtoken.session." + apiKey;
        protected string QueueKey => "playtoken.queue." + apiKey;

        [UnitySetUp]
        public IEnumerator StartServer()
        {
            yield return Sdk.Reset();
            apiKey = "pt_pk_test_editor_" + Guid.NewGuid().ToString("N");
            Sdk.ClearPrefs(apiKey);
            server = new ScriptedServer();
        }

        [UnityTearDown]
        public IEnumerator StopServer()
        {
            yield return Sdk.Reset();
            server?.Dispose();
            yield return Sdk.Frames(3);
            Sdk.ClearPrefs(apiKey);
        }

        protected PlayTokenOptions Options(int flushAt = 20, int flushIntervalMs = 60000, int retryBaseMs = 1) =>
            new PlayTokenOptions { ApiUrl = server.Url, Mode = PlayTokenMode.Legacy, FlushAt = flushAt, FlushIntervalMs = flushIntervalMs, RetryBaseMs = retryBaseMs, Debug = true };

        protected IEnumerator Started(PlayTokenOptions options = null, string playerId = "player-1")
        {
            PlayToken.Init(apiKey, options ?? Options());
            yield return Sdk.Until(() => PlayToken.PlayerId == playerId);
            Assert.AreEqual(playerId, PlayToken.PlayerId, "Init did not get a session");
        }

        protected IEnumerator Finish<T>(Task<T> task, float seconds = 10f)
        {
            yield return Sdk.Until(() => task.IsCompleted, seconds);
        }

        protected string Prefs(string key) => PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null;
    }
}
