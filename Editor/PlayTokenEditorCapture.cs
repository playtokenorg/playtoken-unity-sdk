using System.IO;
using UnityEngine;

namespace PlayTokenSdk
{
    internal static class PlayTokenEditorCapture
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static async void Begin()
        {
            if (!File.Exists(PlayTokenConnectWindow.CapturePath) || !File.Exists(PlayTokenConnectWindow.SettingsPath)) return;
            var code = File.ReadAllText(PlayTokenConnectWindow.CapturePath).Trim();
            var settings = JsonUtility.FromJson<PlayTokenConnectWindow.Settings>(File.ReadAllText(PlayTokenConnectWindow.SettingsPath));
            PlayToken.Init(settings.publishableKey, new PlayTokenOptions { ApiUrl = settings.apiUrl, Mode = PlayTokenMode.Capture });
            var error = await PlayToken.StartTestCapture(code);
            File.Delete(PlayTokenConnectWindow.CapturePath);
            if (error != null)
            {
                Debug.LogWarning("[PlayToken] Test capture did not start: " + error);
                return;
            }
            PlayToken.Track("session_start");
            await PlayToken.Flush();
            Debug.Log("[PlayToken] Test capture is on for this Play session. Its events show in Studio.");
        }
    }
}
