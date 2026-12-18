using System;
using System.Collections;
using System.Text.RegularExpressions;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlayTokenSdkTests
{
    [Timeout(60000)]
    public sealed class AutoStartTests : ScriptedTest
    {
        const string SignIn = "POST /v1/sdk/sign-in";
        string liveKey;

        [SetUp]
        public void CreateLiveKey()
        {
            liveKey = "pt_pk_live_editor_" + Guid.NewGuid().ToString("N");
            Sdk.ClearPrefs(liveKey);
        }

        [TearDown]
        public void ClearLiveKey() => Sdk.ClearPrefs(liveKey);

        string Settings(bool autoStart, string live) => JsonUtility.ToJson(new PlayTokenSettings
        {
            publishableKey = apiKey,
            livePublishableKey = live,
            apiUrl = server.Url,
            game = "Auto Start",
            autoStart = autoStart,
        });

        IEnumerator SignInKey(Action<string> key)
        {
            server.On(SignIn, Reply.Json(200, "{\"code\":\"AAAA000000\",\"verificationUrl\":\"https://example.test/connect\",\"pollToken\":\"private\",\"intervalSeconds\":3}"));
            var starting = PlayToken.BeginSignIn();
            yield return Finish(starting);
            Assert.IsNull(Sdk.Done(starting, "BeginSignIn").Error);
            key(server.To(SignIn)[0].Header("PlayToken-Key"));
        }

        [UnityTest]
        public IEnumerator AReleasePlayerStartsLinkedWithTheLiveKey()
        {
            Assert.IsTrue(PlayTokenAutoStart.Run(Settings(true, liveKey), false));
            Assert.AreEqual(1, Sdk.Hosts().Count);
            Assert.IsNull(PlayToken.PlayerId);

            string used = null;
            yield return SignInKey(key => used = key);
            Assert.AreEqual(liveKey, used);
            Assert.AreEqual(0, server.Count(ScriptedServer.Guest));
        }

        [UnityTest]
        public IEnumerator ADevelopmentPlayerStartsLinkedWithTheTestKey()
        {
            Assert.IsTrue(PlayTokenAutoStart.Run(Settings(true, liveKey), true));

            string used = null;
            yield return SignInKey(key => used = key);
            Assert.AreEqual(apiKey, used);
        }

        [UnityTest]
        public IEnumerator AGameThatCallsInitKeepsItsOwnKeyAndOptions()
        {
            Assert.IsFalse(PlayTokenAutoStart.Run(Settings(false, liveKey), false));
            Assert.AreEqual(0, Sdk.Hosts().Count);

            yield return Started();
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
            Assert.AreEqual(apiKey, server.To(ScriptedServer.Guest)[0].Header("PlayToken-Key"));
            Assert.AreEqual(1, Sdk.Hosts().Count);
        }

        [UnityTest]
        public IEnumerator AGameInitTheBuildCouldNotSeeTakesOverFromTheAutomaticStart()
        {
            Assert.IsTrue(PlayTokenAutoStart.Run(Settings(true, liveKey), false));

            yield return Started();
            yield return null;
            Assert.AreEqual(1, Sdk.Hosts().Count);
            Assert.AreEqual(0, PlayToken.Queued);

            PlayToken.Track("level_start");
            var flushing = PlayToken.Flush();
            yield return Finish(flushing);
            Assert.IsNull(Sdk.Done(flushing, "Flush"));

            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
            Assert.AreEqual(apiKey, server.To(ScriptedServer.Guest)[0].Header("PlayToken-Key"));
            Assert.IsTrue(server.All().TrueForAll(request => request.Header("PlayToken-Key") != liveKey));
            var sent = string.Concat(server.To(ScriptedServer.Events).ConvertAll(request => request.Body));
            StringAssert.Contains("level_start", sent);
            StringAssert.DoesNotContain("session_start", sent);
        }

        [UnityTest]
        public IEnumerator OnlyTheFirstGameInitTakesOver()
        {
            Assert.IsTrue(PlayTokenAutoStart.Run(Settings(true, liveKey), false));
            yield return Started();
            PlayToken.Init(liveKey, Options());
            Assert.IsFalse(PlayTokenAutoStart.Run(Settings(true, liveKey), false));
            yield return null;

            Assert.AreEqual(1, Sdk.Hosts().Count);
            Assert.AreEqual(1, server.Count(ScriptedServer.Guest));
            Assert.IsTrue(server.All().TrueForAll(request => request.Header("PlayToken-Key") != liveKey));
        }

        [UnityTest]
        public IEnumerator AGameInitWithBadOptionsKeepsTheAutomaticStart()
        {
            Assert.IsTrue(PlayTokenAutoStart.Run(Settings(true, liveKey), false));
            PlayToken.Init(apiKey, new PlayTokenOptions { ApiUrl = "ftp://example.test", Mode = PlayTokenMode.Legacy });
            yield return null;
            Assert.AreEqual(1, Sdk.Hosts().Count);

            string used = null;
            yield return SignInKey(key => used = key);
            Assert.AreEqual(liveKey, used);
        }

        [UnityTest]
        public IEnumerator AutomaticStartAfterAGameInitDoesNothing()
        {
            yield return Started();
            Assert.IsFalse(PlayTokenAutoStart.Run(Settings(true, liveKey), false));
            yield return null;

            Assert.AreEqual(1, Sdk.Hosts().Count);
            Assert.AreEqual(0, PlayToken.Queued);
            Assert.IsTrue(server.All().TrueForAll(request => request.Header("PlayToken-Key") != liveKey));
        }

        [UnityTest]
        public IEnumerator AReleasePlayerWithNoLiveKeyWarnsAndStaysOff()
        {
            LogAssert.Expect(LogType.Warning, new Regex(@"^\[PlayToken\] No Live key is set for this build, so PlayToken did not start"));
            Assert.IsFalse(PlayTokenAutoStart.Run(Settings(true, ""), false));
            yield return null;
            Assert.AreEqual(0, Sdk.Hosts().Count);
            Assert.AreEqual(0, server.All().Count);
        }

        [UnityTest]
        public IEnumerator UnreadableSettingsWarnAndStayOff()
        {
            LogAssert.Expect(LogType.Warning, new Regex(@"^\[PlayToken\] Automatic startup could not read PlayTokenSettings\.json"));
            Assert.IsFalse(PlayTokenAutoStart.Run("{not json", false));
            Assert.IsFalse(PlayTokenAutoStart.Run(null, false));
            yield return null;
            Assert.AreEqual(0, Sdk.Hosts().Count);
        }

        [UnityTest]
        public IEnumerator InitWithNoKeyWarnsAndStaysOff()
        {
            LogAssert.Expect(LogType.Warning, new Regex(@"^\[PlayToken\] No publishable key is set, so PlayToken did not start"));
            PlayToken.Init("", Options());
            yield return null;
            Assert.AreEqual(0, Sdk.Hosts().Count);
            Assert.AreEqual(0, server.All().Count);
        }
    }
}
