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
        sealed class ConnectRequest { public string editor; public string project; }
        [Serializable]
        sealed class ConnectStart { public string code; public string verificationUrl; public string pollToken; public int intervalSeconds; }
        [Serializable]
        sealed class Grant { public string gameId; public string game; public string publishableKey; public string livePublishableKey = string.Empty; public string captureCode; }
        [Serializable]
        sealed class Status { public bool connected; public string[] events; }

        const string SessionKey = "PlayToken.ConnectWindow";

        [Serializable]
        sealed class Snapshot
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

        [NonSerialized] string state = "idle";
        [NonSerialized] string detail;
        [NonSerialized] string api;
        [NonSerialized] string token;
        [NonSerialized] string code;
        [NonSerialized] string verificationUrl;
        [NonSerialized] string studioUrl;
        [NonSerialized] bool hasLiveKey;
        [NonSerialized] double interval = 2;
        [NonSerialized] double nextTick;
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
            Restore(Directory.GetCurrentDirectory());
        }

        internal void Restore(string projectRoot)
        {
            state = "idle";
            detail = api = token = code = verificationUrl = studioUrl = null;
            hasLiveKey = false;
            interval = 2;
            var path = Path.Combine(projectRoot, SettingsPath);
            var settings = File.Exists(path) ? JsonUtility.FromJson<PlayTokenSettings>(File.ReadAllText(path)) : null;
            var linkedProject = !string.IsNullOrEmpty(settings?.game);
            hasLiveKey = !string.IsNullOrEmpty(settings?.livePublishableKey);
            var json = SessionState.GetString(SessionKey, string.Empty);
            var saved = string.IsNullOrEmpty(json) ? null : JsonUtility.FromJson<Snapshot>(json);
            if (saved != null && saved.root == projectRoot && !string.IsNullOrEmpty(saved.token) && (saved.state == "waiting" || (linkedProject && (saved.state == "linked" || saved.state == "connected"))))
            {
                state = saved.state;
                detail = saved.detail;
                api = saved.api;
                token = saved.token;
                code = saved.code;
                verificationUrl = saved.verificationUrl;
                studioUrl = saved.studioUrl;
                interval = Math.Max(1, saved.interval);
                nextTick = EditorApplication.timeSinceStartup + interval;
            }
            else if (linkedProject) state = "ready";
            if (state == "ready") detail = settings.game;
        }

        void Persist()
        {
            if (state == "idle" || state == "ready" || state == "error")
            {
                SessionState.EraseString(SessionKey);
                return;
            }
            SessionState.SetString(SessionKey, JsonUtility.ToJson(new Snapshot
            {
                root = Directory.GetCurrentDirectory(),
                state = state,
                detail = detail,
                api = api,
                token = token,
                code = code,
                verificationUrl = verificationUrl,
                studioUrl = studioUrl,
                interval = interval,
            }));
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
            "linked" => "Press Play ▶ to send a test event.\n\n" + ReleaseStatus() + "\n\nWaiting for the first event…",
            "connected" => "Your game sent its first test event: " + detail + ".\n\n" + ReleaseStatus() + "\n\nContinue in Studio to add quests and rewards.",
            "ready" => "This project is connected.\n\n" + ReleaseStatus(),
            "error" => detail,
            _ => "Connect this project to PlayToken. You approve it in your browser, no code or keys to copy.",
        };

        string ReleaseStatus() => hasLiveKey
            ? "PlayToken uses the Live key when it starts automatically in release builds."
            : "Release builds will not start PlayToken automatically. Create or restore the Live key in Studio > Keys, then click Connect again.";

        string ButtonText() => state switch
        {
            "idle" => "Connect PlayToken",
            "waiting" => "Cancel",
            "ready" => "Connect again",
            "linked" or "connected" when !hasLiveKey => "Connect again",
            "error" => "Try again",
            _ => null,
        };

        void Show(string next, string text = null)
        {
            state = next;
            detail = text;
            Persist();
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
                    else if (status == 401 || status == 403) Show("error", "The request was declined or expired. Click Try again.");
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
            var settings = new PlayTokenSettings
            {
                publishableKey = grant.publishableKey,
                livePublishableKey = grant.livePublishableKey ?? string.Empty,
                apiUrl = api,
                game = grant.game,
            };
            File.WriteAllText(SettingsPath, JsonUtility.ToJson(settings, true));
            Directory.CreateDirectory(Path.GetDirectoryName(CapturePath));
            File.WriteAllText(CapturePath, grant.captureCode);
            AssetDatabase.Refresh();
            var root = verificationUrl.IndexOf("/studio/", StringComparison.Ordinal);
            studioUrl = (root < 0 ? verificationUrl : verificationUrl.Substring(0, root)) + "/studio/" + grant.gameId + "/overview";
            hasLiveKey = !string.IsNullOrEmpty(settings.livePublishableKey);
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
