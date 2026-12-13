using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEngine;
using UnityEngine.TestTools;

namespace PlayTokenSdkTests
{
    public sealed class EditModeTests
    {
        const string ApiKey = "pt_pk_test_editor_editmode";

        [Serializable]
        sealed class PackageManifest
        {
            public string name;
            public string version;
        }

        [SetUp]
        public void ClearPrefsBefore() => ClearPrefs();

        [TearDown]
        public void ClearPrefsAfter() => ClearPrefs();

        static void ClearPrefs()
        {
            PlayerPrefs.DeleteKey("playtoken.session." + ApiKey);
            PlayerPrefs.DeleteKey("playtoken.queue." + ApiKey);
            PlayerPrefs.Save();
        }

        static int Hosts() => Resources.FindObjectsOfTypeAll<GameObject>().Count(g => g.name == "PlayToken");

        static T Now<T>(Task<T> task)
        {
            Assert.IsTrue(task.IsCompleted, "the task did not complete at once");
            Assert.IsFalse(task.IsFaulted);
            return task.Result;
        }

        [Test]
        public void InitOutsidePlayModeCreatesNoGameObjectAndNoSession()
        {
            Assert.IsFalse(Application.isPlaying);
            LogAssert.Expect(LogType.Log, "[PlayToken] Init works only in Play Mode or a player");

            PlayToken.Init(ApiKey, new PlayTokenOptions { ApiUrl = "http://127.0.0.1:9", Debug = true });

            Assert.AreEqual(0, Hosts());
            Assert.IsNull(PlayToken.PlayerId);
            Assert.AreEqual(0, PlayToken.Queued);
            Assert.IsNull(PlayToken.Track("edit_mode"));
            Assert.AreEqual("not_started", Now(PlayToken.Flush()));
            Assert.IsFalse(PlayerPrefs.HasKey("playtoken.session." + ApiKey));
        }

        [Test]
        public void EveryCallBeforeInitReturnsNotStartedWithoutThrowing()
        {
            Assert.IsNull(PlayToken.PlayerId);
            Assert.AreEqual(0, PlayToken.Queued);
            var stats = PlayToken.Stats;
            Assert.IsNotNull(stats);
            Assert.AreEqual(0, stats.Accepted + stats.Duplicate + stats.Rejected + stats.Retry);
            Assert.IsNull(PlayToken.Track("before_init"));
            Assert.IsNull(PlayToken.Track("before_init", new System.Collections.Generic.Dictionary<string, object> { ["k"] = 1 }));
            Assert.AreEqual("not_started", Now(PlayToken.Flush()));

            var rewards = Now(PlayToken.GetRewards());
            Assert.AreEqual("not_started", rewards.Error);
            Assert.IsNull(rewards.Mode);
            var link = Now(PlayToken.GetPortalLink());
            Assert.AreEqual("not_started", link.Error);
            Assert.IsNull(link.Url);
            Assert.AreEqual("not_started", Now(PlayToken.SpendPoints("50", "shop.sword", "order-1")).Error);
            Assert.AreEqual("not_started", Now(PlayToken.SpendPoints("bad", null, "")).Error);

            Assert.DoesNotThrow(() => PlayToken.SetEnabled(false));
            Assert.DoesNotThrow(() => PlayToken.SetEnabled(true));
            Assert.DoesNotThrow(PlayToken.OpenPortal);
            Assert.AreEqual(0, Hosts());
        }

        [Test]
        public void SdkVersionMatchesThePackageJson()
        {
            var info = UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PlayToken).Assembly);
            Assert.IsNotNull(info, "PlayToken.Unity is not in a package");
            Assert.AreEqual("com.playtoken.sdk", info.name);
            var manifest = JsonUtility.FromJson<PackageManifest>(File.ReadAllText(Path.Combine(info.resolvedPath, "package.json")));

            Assert.AreEqual("com.playtoken.sdk", manifest.name);
            StringAssert.IsMatch(@"^\d+\.\d+\.\d+$", PlayToken.SdkVersion);
            Assert.AreEqual(manifest.version, PlayToken.SdkVersion);
            Assert.AreEqual(info.version, PlayToken.SdkVersion);
        }
    }
}
