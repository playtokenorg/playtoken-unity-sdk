using System.Collections.Generic;
using PlayTokenSdk;
using UnityEngine;

public class PlayTokenQuickStart : MonoBehaviour
{
    [SerializeField] string publishableKey = "";
    [SerializeField] string apiUrl = "http://localhost:8080";

    string captureCode = "";
    string status = "Start a Test capture in Studio to get a pairing code.";
    int level = 1;
    bool paired;
    bool busy;

    void Start()
    {
        PlayToken.Init(publishableKey, new PlayTokenOptions
        {
            ApiUrl = apiUrl,
            Mode = PlayTokenMode.Capture
        });
    }

    async void Pair()
    {
        if (busy || paired || string.IsNullOrWhiteSpace(captureCode)) return;
        busy = true;
        var error = await PlayToken.StartTestCapture(captureCode);
        paired = error == null;
        if (paired) captureCode = "";
        status = paired ? "Paired. Complete a level to send a Test event." : "Could not pair: " + error;
        busy = false;
    }

    async void CompleteLevel()
    {
        if (busy || !paired) return;
        var id = PlayToken.Track("level_complete", new Dictionary<string, object> { ["level"] = level, ["stars"] = 3 });
        if (id == null) { status = "No event queued. Start a new Test capture if the run ended."; return; }
        level++;
        busy = true;
        var error = await PlayToken.Flush();
        status = error == null ? "Sent level_complete. Check the event in Studio." : "Could not send: " + error;
        busy = false;
    }

    void StopCapture()
    {
        PlayToken.StopTestCapture();
        paired = false;
        status = "Local capture stopped. End the capture in Studio.";
    }

    void OnGUI()
    {
        var safe = Screen.safeArea;
        var scale = Mathf.Min(safe.width / 420f, Mathf.Max(1f, Screen.height / 900f));
        var previousMatrix = GUI.matrix;
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        var width = Mathf.Min(520f, safe.width / scale - 32f);
        GUILayout.BeginArea(new Rect(safe.x / scale + 16, (Screen.height - safe.yMax) / scale + 16, width, safe.height / scale - 32f));
        var label = new GUIStyle(GUI.skin.label) { wordWrap = true };

        GUILayout.Label("PlayToken Test capture", label);
        var previousEnabled = GUI.enabled;
        GUI.enabled = previousEnabled && !busy;
        if (paired)
        {
            if (GUILayout.Button("Complete level " + level)) CompleteLevel();
            if (GUILayout.Button("Stop local capture")) StopCapture();
        }
        else
        {
            GUILayout.Label("Studio pairing code", label);
            captureCode = GUILayout.TextField(captureCode);
            if (GUILayout.Button("Pair Test capture")) Pair();
        }

        GUI.enabled = previousEnabled;
        var stats = PlayToken.Stats;
        GUILayout.Label("Queued " + PlayToken.Queued + ", accepted " + stats.Accepted + ", rejected " + stats.Rejected, label);
        GUILayout.Label(status, label);
        GUILayout.EndArea();
        GUI.matrix = previousMatrix;
    }
}
