using System;
using System.IO;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.Networking;

namespace PlayTokenSdk
{
    internal sealed class PlayTokenConnectWindow : EditorWindow
    {
        internal const string SettingsPath = "Assets/PlayToken/Resources/PlayTokenSettings.json";
        internal const string CapturePath = "Library/PlayToken/test-capture";
        const string DefaultApi = "https://api.playtoken.io";

        [Serializable]
        internal sealed class Settings { public string publishableKey; public string apiUrl; public string game; }
        [Serializable]
        sealed class ConnectRequest { public string editor; public string project; }
        [Serializable]
        sealed class ConnectStart { public string code; public string verificationUrl; public string pollToken; public int intervalSeconds; }
        [Serializable]
        sealed class Grant { public string gameId; public string game; public string publishableKey; public string captureCode; }
        [Serializable]
        sealed class Status { public bool connected; public string[] events; }

        [SerializeField] string state = "idle";
        [SerializeField] string detail;
        [SerializeField] string api;
        [SerializeField] string token;
        [SerializeField] string code;
        [SerializeField] string verificationUrl;
        [SerializeField] string studioUrl;
        [SerializeField] double interval = 2;
        double nextTick;
        [NonSerialized] bool busy;
        GUIStyle titleStyle;
        GUIStyle codeStyle;

        internal string State => state;

        [MenuItem("Window/PlayToken")]
        internal static void Open()
        {
            var inspector = typeof(EditorWindow).Assembly.GetType("UnityEditor.InspectorWindow");
            var window = GetWindow<PlayTokenConnectWindow>("PlayToken", true, inspector);
            window.minSize = new Vector2(260, 260);
        }

        void OnEnable()
        {
            EditorApplication.update += Tick;
            if (state == "idle" && File.Exists(SettingsPath))
            {
                var settings = JsonUtility.FromJson<Settings>(File.ReadAllText(SettingsPath));
                if (!string.IsNullOrEmpty(settings?.game)) Show("ready", settings.game);
            }
        }

        void OnDisable() => EditorApplication.update -= Tick;

        void OnGUI()
        {
            titleStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 18, wordWrap = true };
            codeStyle ??= new GUIStyle(EditorStyles.boldLabel) { fontSize = 32 };
            using (new EditorGUILayout.VerticalScope(new GUIStyle { padding = new RectOffset(16, 16, 16, 16) }))
            {
                GUILayout.Label(Title(), titleStyle);
                GUILayout.Space(8);
                if (state == "waiting")
                {
                    codeStyle.fontSize = 32;
                    var fit = (position.width - 32) / codeStyle.CalcSize(new GUIContent(code)).x;
                    if (fit < 1) codeStyle.fontSize = Math.Max(12, (int)(32 * fit));
                    GUILayout.Label(code, codeStyle, GUILayout.Height(44));
                }
                GUILayout.Label(Body(), EditorStyles.wordWrappedLabel);
                GUILayout.Space(12);
                var button = ButtonText();
                if (button != null && GUILayout.Button(button, GUILayout.Height(40))) OnButton();
                if (state == "waiting" && EditorGUILayout.LinkButton("Open the page again")) Application.OpenURL(verificationUrl);
                if (state == "connected" && EditorGUILayout.LinkButton("Open Studio")) Application.OpenURL(studioUrl);
            }
        }

        string Title() => state switch
        {
            "waiting" => "Approve in your browser",
            "linked" => "✓ Linked to " + detail,
            "connected" => "✓ Connected",
            "ready" => "PlayToken: " + detail,
            _ => "PlayToken",
        };

        string Body() => state switch
        {
            "waiting" => "Check that the browser shows the same code, then click Approve.",
            "linked" => "Press Play ▶ to send a test event. Nothing PlayToken shows up in your game.\n\nWaiting for the first event…",
            "connected" => "Your game sent its first test event: " + detail + ".\n\nSetup is done. Continue in Studio to add quests and rewards.",
            "ready" => "This project is connected. Its test key is in " + SettingsPath + ".",
            "error" => detail,
            _ => "Connect this project to PlayToken. You approve it in your browser, no code or keys to copy.",
        };

        string ButtonText() => state switch
        {
            "idle" => "Connect PlayToken",
            "waiting" => "Cancel",
            "ready" => "Connect again",
            "error" => "Try again",
            _ => null,
        };

        void Show(string next, string text = null)
        {
            state = next;
            detail = text;
            Repaint();
        }

        void OnButton()
        {
            if (state == "waiting")
            {
                Show("idle");
                return;
            }
            if (busy) return;
            var env = Environment.GetEnvironmentVariable("PLAYTOKEN_API_URL");
            api = string.IsNullOrEmpty(env) ? DefaultApi : env.TrimEnd('/');
            token = null;
            var body = JsonUtility.ToJson(new ConnectRequest { editor = "unity", project = Application.productName });
            Post("/v1/editor/connect", body, (status, text) =>
            {
                if (status != 201)
                {
                    Show("error", "Could not reach PlayToken (" + status + "). Check your internet connection and try again.");
                    return;
                }
                var start = JsonUtility.FromJson<ConnectStart>(text);
                token = start.pollToken;
                code = start.code;
                verificationUrl = start.verificationUrl;
                interval = Math.Max(1, start.intervalSeconds);
                nextTick = EditorApplication.timeSinceStartup + interval;
                Show("waiting");
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("PLAYTOKEN_NO_BROWSER"))) Application.OpenURL(verificationUrl);
            });
        }

        void Tick()
        {
            if (busy || (state != "waiting" && state != "linked") || EditorApplication.timeSinceStartup < nextTick) return;
            nextTick = EditorApplication.timeSinceStartup + interval;
            if (state == "waiting")
            {
                Post("/v1/editor/connect/poll", null, (status, text) =>
                {
                    if (state != "waiting") return;
                    if (status == 200) Save(JsonUtility.FromJson<Grant>(text));
                    else if (status != 409 && status != 429) Show("error", "The request was declined or expired. Click Try again.");
                });
                return;
            }
            Post("/v1/editor/connect/status", null, (status, text) =>
            {
                if (state != "linked") return;
                if (status == 401) Show("error", "The test pass expired before your game sent an event. Click Try again.");
                if (status != 200) return;
                var result = JsonUtility.FromJson<Status>(text);
                if (result.connected && result.events?.Length > 0) Show("connected", result.events[0]);
            });
        }

        void Save(Grant grant)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            var settings = new Settings { publishableKey = grant.publishableKey, apiUrl = api, game = grant.game };
            File.WriteAllText(SettingsPath, JsonUtility.ToJson(settings, true));
            Directory.CreateDirectory(Path.GetDirectoryName(CapturePath));
            File.WriteAllText(CapturePath, grant.captureCode);
            AssetDatabase.Refresh();
            var root = verificationUrl.IndexOf("/studio/", StringComparison.Ordinal);
            studioUrl = (root < 0 ? verificationUrl : verificationUrl.Substring(0, root)) + "/studio/" + grant.gameId + "/overview";
            Show("linked", grant.game);
        }

        void Post(string path, string json, Action<long, string> done)
        {
            busy = true;
            var request = new UnityWebRequest(api + path, "POST") { downloadHandler = new DownloadHandlerBuffer(), timeout = 30 };
            if (json != null)
            {
                request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(json));
                request.SetRequestHeader("Content-Type", "application/json");
            }
            if (!string.IsNullOrEmpty(token)) request.SetRequestHeader("Authorization", "Bearer " + token);
            request.SendWebRequest().completed += _ =>
            {
                var status = request.responseCode;
                var text = request.downloadHandler.text;
                request.Dispose();
                busy = false;
                done(status, text);
            };
        }
    }
}
