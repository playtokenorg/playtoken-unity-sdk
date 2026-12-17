using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace PlayTokenSdk
{
    internal sealed class PlayTokenRunner : MonoBehaviour, IPlayTokenPlatform
    {
        readonly List<(float due, TaskCompletionSource<bool> source)> delays = new List<(float, TaskCompletionSource<bool>)>();
        readonly List<TaskCompletionSource<bool>> finished = new List<TaskCompletionSource<bool>>();
        const string Sdk = "unity/" + PlayTokenClient.Version + "; platform=";
        bool closed;

        internal PlayTokenClient Core;

        public string Client { get; private set; } = Sdk + "unknown";

        void Awake()
        {
            try { enabled = false; Client = Sdk + Application.platform; }
            catch (Exception e) { PlayToken.Report(e.Message); }
        }

        void Update()
        {
            try
            {
                var now = Time.realtimeSinceStartup;
                for (var i = delays.Count - 1; i >= 0; i--)
                {
                    if (delays[i].due > now) continue;
                    finished.Add(delays[i].source);
                    delays.RemoveAt(i);
                }
                enabled = delays.Count > 0;
                foreach (var source in finished) source.TrySetResult(true);
            }
            catch (Exception e) { PlayToken.Report(e.Message); }
            finally { finished.Clear(); }
        }

        void OnApplicationPause(bool paused)
        {
            try { if (paused) SaveAndFlush(); }
            catch (Exception e) { PlayToken.Report(e.Message); }
        }

        void OnApplicationQuit()
        {
            try { SaveAndFlush(); }
            catch (Exception e) { PlayToken.Report(e.Message); }
        }

        void OnApplicationFocus(bool focused)
        {
            try { if (!focused) SaveAndFlush(); }
            catch (Exception e) { PlayToken.Report(e.Message); }
        }

        void OnDestroy()
        {
            try
            {
                closed = true;
                Core?.Stop();
                PlayToken.Release(Core);
                foreach (var delay in delays) finished.Add(delay.source);
                delays.Clear();
                foreach (var source in finished) source.TrySetResult(true);
            }
            catch (Exception e) { PlayToken.Report(e.Message); }
            finally { finished.Clear(); }
        }

        void SaveAndFlush()
        {
            Core?.Persist();
            PlayToken.Flush();
        }

        public Task Delay(int milliseconds)
        {
            if (closed) return Task.CompletedTask;
            var source = new TaskCompletionSource<bool>();
            try { delays.Add((Time.realtimeSinceStartup + milliseconds / 1000f, source)); enabled = true; }
            catch (Exception e) { PlayToken.Report(e.Message); source.TrySetResult(true); }
            return source.Task;
        }

        public Task<PlayTokenResponse> Send(string method, string url, Dictionary<string, string> headers, string body)
        {
            var source = new TaskCompletionSource<PlayTokenResponse>();
            UnityWebRequest request = null;
            try
            {
                var upload = body == null ? null : new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
                request = new UnityWebRequest(url, method, new DownloadHandlerBuffer(), upload) { timeout = 30 };
                foreach (var header in headers) request.SetRequestHeader(header.Key, header.Value);
                var sent = request;
                request.SendWebRequest().completed += _ => Complete(sent, source);
            }
            catch (Exception e)
            {
                PlayToken.Report(e.Message);
                request?.Dispose();
                source.TrySetResult(new PlayTokenResponse());
            }
            return source.Task;
        }

        public string Load(string key)
        {
            try { return PlayerPrefs.HasKey(key) ? PlayerPrefs.GetString(key) : null; }
            catch (Exception e) { PlayToken.Report(e.Message); return null; }
        }

        public void Save(string key, string value)
        {
            try { PlayerPrefs.SetString(key, value); PlayerPrefs.Save(); }
            catch (Exception e) { PlayToken.Report(e.Message); }
        }

        public void Remove(string key)
        {
            try { PlayerPrefs.DeleteKey(key); PlayerPrefs.Save(); }
            catch (Exception e) { PlayToken.Report(e.Message); }
        }

        public void Log(string message) => PlayToken.Report(message);

        static void Complete(UnityWebRequest request, TaskCompletionSource<PlayTokenResponse> source)
        {
            var response = new PlayTokenResponse();
            try
            {
                if (request.result != UnityWebRequest.Result.ConnectionError && request.responseCode > 0)
                    response = new PlayTokenResponse { Status = (int)request.responseCode, Body = request.downloadHandler.text, RetryAfter = request.GetResponseHeader("Retry-After") };
            }
            catch (Exception e) { PlayToken.Report(e.Message); }
            finally { request.Dispose(); }
            source.TrySetResult(response);
        }
    }
}
