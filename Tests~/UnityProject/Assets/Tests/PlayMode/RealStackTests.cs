using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using PlayTokenSdk;
using UnityEngine.TestTools;

namespace PlayTokenSdkTests
{
    [Timeout(90000)]
    public sealed class RealStackTests
    {
        string api, key;

        [UnitySetUp]
        public IEnumerator ReadStack()
        {
            yield return Sdk.Reset();
            api = Environment.GetEnvironmentVariable("PLAYTOKEN_API");
            key = Environment.GetEnvironmentVariable("PLAYTOKEN_KEY");
            if (!string.IsNullOrEmpty(key)) Sdk.ClearPrefs(key);
        }

        [UnityTearDown]
        public IEnumerator Clean()
        {
            yield return Sdk.Reset();
            if (!string.IsNullOrEmpty(key)) Sdk.ClearPrefs(key);
        }

        [UnityTest]
        public IEnumerator AGuestTracksFlushesAndReadsRewardsOnTheLocalStack()
        {
            if (string.IsNullOrEmpty(api) || string.IsNullOrEmpty(key)) Assert.Ignore("set PLAYTOKEN_API and PLAYTOKEN_KEY to run against the real stack");

            PlayToken.Init(key, new PlayTokenOptions { ApiUrl = api, Mode = PlayTokenMode.Legacy, Debug = true });
            yield return Sdk.Until(() => PlayToken.PlayerId != null, 20f);
            Assert.IsNotNull(PlayToken.PlayerId, "no guest player from " + api);
            var acceptedBefore = PlayToken.Stats.Accepted;

            var id = PlayToken.Track("unity_editor_check", new Dictionary<string, object> { ["suite"] = "editor-playmode", ["level"] = 1 });
            Assert.IsNotNull(id);
            var flush = PlayToken.Flush();
            yield return Sdk.Until(() => flush.IsCompleted, 30f);
            Assert.IsNull(Sdk.Done(flush, "Flush"));
            Assert.AreEqual(acceptedBefore + 1, PlayToken.Stats.Accepted);
            Assert.AreEqual(0, PlayToken.Queued);

            var asking = PlayToken.GetRewards();
            yield return Sdk.Until(() => asking.IsCompleted, 30f);
            var rewards = Sdk.Done(asking, "GetRewards");
            Assert.IsNull(rewards.Error);
            Assert.IsTrue(rewards.IsGuest);
            Assert.IsNotNull(rewards.Mode);
        }
    }
}
