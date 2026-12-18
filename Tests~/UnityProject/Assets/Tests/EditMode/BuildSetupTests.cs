using System;
using System.IO;
using System.Linq;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEngine;

namespace PlayTokenSdkTests
{
    public sealed class BuildSetupTests
    {
        const string TestKey = "pt_pk_test_example";
        const string LiveKey = "pt_pk_live_example";
        string root;

        [SetUp]
        public void CreateProject()
        {
            root = Path.Combine(Path.GetDirectoryName(Application.dataPath), "Temp", "PlayTokenBuildTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
        }

        [TearDown]
        public void DeleteProject() => Directory.Delete(root, true);

        void Write(string path, string text)
        {
            var file = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text);
        }

        void WriteSettings(string liveKey)
        {
            var settings = new PlayTokenSettings { publishableKey = TestKey, livePublishableKey = liveKey, autoStart = true };
            Write(PlayTokenConnectWindow.SettingsPath, JsonUtility.ToJson(settings));
        }

        string[] Warnings(bool development) => PlayTokenBuildPreprocessor.GetWarnings(root, development).ToArray();

        [TestCase("PlayToken.Init(key, options);", true)]
        [TestCase("PlayTokenSdk . PlayToken\n . Init (key, options);", true)]
        [TestCase("PlayToken.Track(\"session_start\");", false)]
        [TestCase("// PlayToken.Init(key, options);", false)]
        [TestCase("/* PlayToken.Init(key, options); */", false)]
        [TestCase("var text = @\"PlayToken.Init(key, options);\";", false)]
        [TestCase("var text = \"PlayToken.Init(key, options);\";", false)]
        public void DetectsInitCallsInProjectScripts(string source, bool expected)
        {
            Write("Assets/Start.cs", source);

            Assert.AreEqual(expected, PlayTokenBuildPreprocessor.CallsInit(root));
        }

        [Test]
        public void DetectsInitInLocalPackageScripts()
        {
            Write("Packages/com.example.game/Start.cs", "PlayToken.Init(key, options);");

            Assert.IsTrue(PlayTokenBuildPreprocessor.CallsInit(root, new[] { Path.Combine(root, "Packages/com.example.game") }));
        }

        [Test]
        public void WritesAutoStartOnlyWhenItChangesAndKeepsTheKeys()
        {
            var fullPath = Path.Combine(root, PlayTokenConnectWindow.SettingsPath);
            Write(PlayTokenConnectWindow.SettingsPath, JsonUtility.ToJson(new PlayTokenSettings { publishableKey = TestKey, livePublishableKey = LiveKey, apiUrl = "https://api.example.test", game = "Kept" }));

            Assert.IsTrue(PlayTokenBuildPreprocessor.WriteAutoStart(root, true));
            var settings = JsonUtility.FromJson<PlayTokenSettings>(File.ReadAllText(fullPath));
            Assert.IsTrue(settings.autoStart);
            Assert.AreEqual(TestKey, settings.publishableKey);
            Assert.AreEqual(LiveKey, settings.livePublishableKey);
            Assert.AreEqual("Kept", settings.game);
            var written = File.ReadAllText(fullPath);
            Assert.IsFalse(PlayTokenBuildPreprocessor.WriteAutoStart(root, true));
            Assert.AreEqual(written, File.ReadAllText(fullPath));

            Assert.IsTrue(PlayTokenBuildPreprocessor.WriteAutoStart(root, false));
            Assert.IsFalse(JsonUtility.FromJson<PlayTokenSettings>(File.ReadAllText(fullPath)).autoStart);
        }

        [Test]
        public void ReleaseWithoutLiveKeyWarnsOnlyWhenAutomaticStartupIsEnabled()
        {
            WriteSettings(string.Empty);

            StringAssert.Contains("Open Window > PlayToken and click Connect again", Warnings(false).Single());
            Assert.IsEmpty(Warnings(true));

            Write("Assets/Start.cs", "PlayToken.Init(key, options);");
            Assert.IsEmpty(Warnings(false));
        }

        [Test]
        public void ReleaseWarnsAboutATestKeyInAScene()
        {
            WriteSettings(LiveKey);
            Write("Assets/Scenes/Game.unity", "publishableKey: " + TestKey);
            Write("Assets/Ignored.bytes", TestKey);

            var warning = Warnings(false).Single();
            StringAssert.Contains("Assets/Scenes/Game.unity", warning);
            StringAssert.DoesNotContain(TestKey, warning);
            Assert.IsEmpty(Warnings(true));
        }

        [Test]
        public void ReleaseWarnsAboutATestKeyInTheLiveFieldOnce()
        {
            WriteSettings(TestKey);

            var warning = Warnings(false).Single();
            StringAssert.Contains("PlayTokenSettings.json", warning);
            StringAssert.DoesNotContain(TestKey, warning);
        }

        [Test]
        public void CleanLiveSettingsDoNotWarn()
        {
            WriteSettings(LiveKey);

            Assert.IsEmpty(Warnings(false));
            Assert.IsEmpty(Warnings(true));
        }

        [Test]
        public void ReleaseListsUpToFiveFilesWithTestKeys()
        {
            WriteSettings(LiveKey);
            for (var i = 1; i <= 7; i++) Write("Assets/Scene" + i + ".unity", TestKey);

            var warnings = Warnings(false);
            for (var i = 1; i <= 5; i++) StringAssert.Contains("Assets/Scene" + i + ".unity", warnings[i - 1]);
            StringAssert.Contains("and 2 more", warnings.Last());
            Assert.AreEqual(6, warnings.Length);
        }

        [Test]
        public void ReleaseWarnsWhenItFindsNoConnectionOrManualSetup()
        {
            StringAssert.Contains("PlayToken is not connected", Warnings(false).Single());
            Assert.IsEmpty(Warnings(true));

            Write("Assets/Player.prefab", "publishableKey: " + LiveKey);
            Assert.IsEmpty(Warnings(false));

            File.Delete(Path.Combine(root, "Assets/Player.prefab"));
            Write("Assets/Start.cs", "PlayToken.Init(key, options);");
            Assert.IsEmpty(Warnings(false));
        }

        [TestCase(false, LiveKey)]
        [TestCase(true, TestKey)]
        public void SelectsTheKeyForTheBuild(bool development, string expected)
        {
            var settings = new PlayTokenSettings { publishableKey = TestKey, livePublishableKey = LiveKey };

            Assert.AreEqual(expected, PlayTokenAutoStart.SelectKey(settings, development));
        }
    }
}
