using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEditor;
using UnityEngine;

namespace PlayTokenSdkTests
{
    public sealed class ConnectWindowTests
    {
        const string SessionKey = "PlayToken.ConnectWindow";
        string root;
        PlayTokenConnectWindow window;

        [SetUp]
        public void CreateProject()
        {
            SessionState.EraseString(SessionKey);
            root = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "PlayTokenConnectWindowTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            window = ScriptableObject.CreateInstance<PlayTokenConnectWindow>();
        }

        [TearDown]
        public void DeleteProject()
        {
            UnityEngine.Object.DestroyImmediate(window);
            SessionState.EraseString(SessionKey);
            Directory.Delete(root, true);
        }

        void WriteSettings(string game, string livePublishableKey = "")
        {
            var file = Path.Combine(root, PlayTokenConnectWindow.SettingsPath);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, JsonUtility.ToJson(new PlayTokenSettings { publishableKey = "pt_pk_test_example", livePublishableKey = livePublishableKey, game = game }));
        }

        string ButtonText() => (string)typeof(PlayTokenConnectWindow).GetMethod("ButtonText", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(window, null);

        void RestoreFromLayout(params string[] namesAndValues)
        {
            var layout = new SerializedObject(window);
            for (var i = 0; i < namesAndValues.Length; i += 2)
            {
                var property = layout.FindProperty(namesAndValues[i]);
                if (property != null) property.stringValue = namesAndValues[i + 1];
            }
            layout.ApplyModifiedPropertiesWithoutUndo();
            window.Restore(root);
        }

        [Test]
        public void StaleConnectedLayoutInAProjectWithoutSettingsShowsConnect()
        {
            RestoreFromLayout("state", "connected", "detail", "session_start", "token", "stale", "studioUrl", "https://studio.example.test");

            Assert.AreEqual("idle", window.State);
        }

        [Test]
        public void StaleWaitingLayoutInAProjectWithoutSettingsShowsConnect()
        {
            RestoreFromLayout("state", "waiting", "code", "ABCD-1234", "token", "stale");

            Assert.AreEqual("idle", window.State);
        }

        [Test]
        public void StaleLayoutInAConnectedProjectShowsTheProjectState()
        {
            WriteSettings("Saved Game");

            RestoreFromLayout("state", "connected", "detail", "other");

            Assert.AreEqual("ready", window.State);
        }

        [Test]
        public void WaitingSurvivesADomainReloadInTheSameProject()
        {
            SessionState.SetString(SessionKey, JsonUtility.ToJson(new SnapshotForTest { root = root, state = "waiting", code = "ABCD-1234", token = "poll", api = "https://api.example.test", verificationUrl = "https://example.test/connect", interval = 2 }));

            window.Restore(root);

            Assert.AreEqual("waiting", window.State);
        }

        [Test]
        public void WaitingFromAnotherProjectIsDropped()
        {
            SessionState.SetString(SessionKey, JsonUtility.ToJson(new SnapshotForTest { root = root + "-other", state = "waiting", code = "ABCD-1234", token = "poll" }));

            window.Restore(root);

            Assert.AreEqual("idle", window.State);
        }

        [Test]
        public void ConnectedWithoutSavedSettingsIsDropped()
        {
            SessionState.SetString(SessionKey, JsonUtility.ToJson(new SnapshotForTest { root = root, state = "connected", token = "poll", detail = "session_start" }));

            window.Restore(root);

            Assert.AreEqual("idle", window.State);
        }

        [Test]
        public void ConnectedSurvivesADomainReloadWhenTheProjectIsLinked()
        {
            WriteSettings("Saved Game");
            SessionState.SetString(SessionKey, JsonUtility.ToJson(new SnapshotForTest { root = root, state = "connected", token = "poll", detail = "session_start" }));

            window.Restore(root);

            Assert.AreEqual("connected", window.State);
        }

        [Test]
        public void LinkedOrConnectedProjectWithALiveKeyOffersConnectAgain()
        {
            WriteSettings("Saved Game", "pt_pk_live_example");
            SessionState.SetString(SessionKey, JsonUtility.ToJson(new SnapshotForTest { root = root, state = "linked", token = "poll", detail = "Saved Game" }));

            window.Restore(root);

            Assert.AreEqual("linked", window.State);
            Assert.AreEqual("Connect again", ButtonText());

            SessionState.SetString(SessionKey, JsonUtility.ToJson(new SnapshotForTest { root = root, state = "connected", token = "poll", detail = "session_start" }));
            window.Restore(root);

            Assert.AreEqual("connected", window.State);
            Assert.AreEqual("Connect again", ButtonText());
        }

        [Serializable]
        sealed class SnapshotForTest
        {
            public string root;
            public string state;
            public string detail;
            public string api;
            public string token;
            public string code;
            public string verificationUrl;
            public string studioUrl;
            public double interval;
        }
    }
}
