using System;
using System.Runtime.CompilerServices;
using UnityEngine;
using UnityEngine.Scripting;

[assembly: AlwaysLinkAssembly]
[assembly: InternalsVisibleTo("PlayToken.Editor")]
[assembly: InternalsVisibleTo("PlayToken.Tests.EditMode")]
[assembly: InternalsVisibleTo("PlayToken.Tests.PlayMode")]

namespace PlayTokenSdk
{
    [Serializable]
    internal sealed class PlayTokenSettings
    {
        public string publishableKey;
        public string livePublishableKey;
        public string apiUrl;
        public string game;
        public bool autoStart;
    }

    internal static class PlayTokenAutoStart
    {
        internal static string SelectKey(PlayTokenSettings settings, bool development) =>
            development ? settings.publishableKey : settings.livePublishableKey;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void Start()
        {
            if (Application.isEditor) return;
            Run(Resources.Load<TextAsset>("PlayTokenSettings")?.text, Debug.isDebugBuild);
        }

        internal static bool Run(string json, bool development)
        {
            try
            {
                if (string.IsNullOrEmpty(json)) return false;
                var settings = JsonUtility.FromJson<PlayTokenSettings>(json);
                if (settings?.autoStart != true) return false;
                var key = SelectKey(settings, development);
                if (string.IsNullOrEmpty(key))
                {
                    Debug.LogWarning("[PlayToken] No " + (development ? "Test" : "Live") + " key is set for this build, so PlayToken did not start. Connect again in Window > PlayToken, then rebuild.");
                    return false;
                }
                if (!PlayToken.StartAutomatically(key, new PlayTokenOptions { ApiUrl = settings.apiUrl, Mode = PlayTokenMode.Linked })) return false;
                PlayToken.Track("session_start");
                return true;
            }
            catch (Exception)
            {
                Debug.LogWarning("[PlayToken] Automatic startup could not read PlayTokenSettings.json, so PlayToken did not start.");
                return false;
            }
        }
    }
}
