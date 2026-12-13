using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using PlayTokenSdk;

namespace PlayTokenUnitTests
{
    static class Paths
    {
        public const string Guest = "/v1/sdk/players/guest";
        public const string Refresh = "/v1/sdk/sessions/refresh";
        public const string Events = "/v1/sdk/events";
        public const string Rewards = "/v1/sdk/players/me/rewards";
        public const string Handoff = "/v1/sdk/players/handoff";
        public const string Spend = "/v1/sdk/points/spend";
    }

    public enum Fault { None, Throw, NullTask, NullResult, Faulted, Hold }

    public enum DelayFault { None, Throw, NullTask, Faulted }

    sealed class Answer
    {
        public int Status;
        public string Body;
        string[] statuses;
        public string RetryAfter;
        public Fault Fault;
        public Held Held;

        public static Answer Of(int status, string body = null, string retryAfter = null) => new Answer { Status = status, Body = body, RetryAfter = retryAfter };

        public static Answer NoAnswer => Of(0);

        public static Answer With(Fault fault) => new Answer { Fault = fault };

        public static Answer Code(int status, string code, string retryAfter = null) => Of(status, "{\"code\":\"" + code + "\"}", retryAfter);

        public static Answer Results(params string[] statuses) => new Answer { Status = 200, statuses = statuses };

        public string BodyFor(Request request)
        {
            if (statuses == null) return Body;
            var ids = request.EventIds;
            Assert.That(statuses, Has.Length.EqualTo(ids.Count));
            var results = statuses.Select((value, index) =>
            {
                var parts = value.Split(':', 2);
                return new { id = ids[index], status = parts[0], reason = parts.Length == 2 ? parts[1] : "" };
            });
            return JsonSerializer.Serialize(new { results });
        }
    }

    sealed class Held
    {
        readonly TaskCompletionSource<PlayTokenResponse> source = new TaskCompletionSource<PlayTokenResponse>();
        internal ScriptedPlatform Platform;
        public Request Request { get; internal set; }
        public Task<PlayTokenResponse> Task => source.Task;
        public bool Started => Request != null;

        public void Release(Answer answer = null)
        {
            Assert.That(Started, Is.True, "the held request was never sent");
            var response = Platform.Complete(Request, answer ?? Platform.Default(Request));
            source.SetResult(response);
            Platform.Wake?.Invoke();
        }
    }

    sealed class Request
    {
        public string Method, Url, Path, Body;
        public Dictionary<string, string> Headers;
        public JsonNode Json;
        public SynchronizationContext Context;

        public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

        public JsonArray Events => Json?["events"]?.AsArray();

        public List<string> EventIds => Events.Select(e => (string)e["id"]).ToList();

        public List<string> EventNames => Events.Select(e => (string)e["name"]).ToList();

        public int EventCount => Events?.Count ?? 0;
    }

    sealed class ScriptedPlatform : IPlayTokenPlatform
    {
        public const string ApiUrl = "http://api.test";

        sealed class Pending
        {
            public long Due, Order;
            public TaskCompletionSource<bool> Source;
        }

        readonly object gate = new object();
        readonly Dictionary<string, Queue<Answer>> script = new Dictionary<string, Queue<Answer>>();
        readonly List<Request> requests = new List<Request>();
        readonly List<Pending> pending = new List<Pending>();
        readonly List<int> delays = new List<int>();
        readonly List<string> logs = new List<string>();
        long now, order;
        int guests, refreshes, eventsInFlight, maxEventsInFlight;
        string client = "unit/1.0; platform=Test";

        public readonly Dictionary<string, string> Store;
        public string BaseUrl = ApiUrl;
        public bool ThrowOnClient, ThrowOnLoad, ThrowOnSave, ThrowOnLog;
        public DelayFault DelayFault;
        public int Saves;
        public Action Wake;
        public Action<string> OnLog;

        public ScriptedPlatform(Dictionary<string, string> store = null) { Store = store ?? new Dictionary<string, string>(); }

        public string Client
        {
            get { if (ThrowOnClient) throw new InvalidOperationException("client"); return client; }
            set => client = value;
        }

        public long Now { get { lock (gate) return now; } }

        public List<Request> Requests { get { lock (gate) return requests.ToList(); } }

        public List<Request> RequestsTo(string path) => Requests.Where(r => r.Path == path).ToList();

        public List<int> Delays { get { lock (gate) return delays.ToList(); } }

        public int PendingDelays { get { lock (gate) return pending.Count; } }

        public List<string> Logs { get { lock (gate) return logs.ToList(); } }

        public int MaxEventsInFlight { get { lock (gate) return maxEventsInFlight; } }

        public void Reply(string path, params Answer[] answers)
        {
            lock (gate)
            {
                if (!script.TryGetValue(path, out var queue)) script[path] = queue = new Queue<Answer>();
                foreach (var answer in answers) queue.Enqueue(answer);
            }
        }

        public void ReplyTimes(string path, int times, Func<Answer> make)
        {
            for (var i = 0; i < times; i++) Reply(path, make());
        }

        public Held Hold(string path)
        {
            var held = new Held { Platform = this };
            Reply(path, new Answer { Fault = Fault.Hold, Held = held });
            return held;
        }

        public Task<PlayTokenResponse> Send(string method, string url, Dictionary<string, string> headers, string body)
        {
            var request = new Request
            {
                Method = method,
                Url = url,
                Path = url.StartsWith(BaseUrl, StringComparison.Ordinal) ? url.Substring(BaseUrl.Length) : url,
                Body = body,
                Headers = new Dictionary<string, string>(headers),
                Json = body == null ? null : JsonNode.Parse(body),
                Context = SynchronizationContext.Current,
            };
            Answer answer;
            lock (gate)
            {
                requests.Add(request);
                answer = script.TryGetValue(request.Path, out var queue) && queue.Count > 0 ? queue.Dequeue() : null;
                if (request.Path == Paths.Events) maxEventsInFlight = Math.Max(maxEventsInFlight, ++eventsInFlight);
            }
            answer ??= Default(request);
            switch (answer.Fault)
            {
                case Fault.Hold:
                    answer.Held.Request = request;
                    return answer.Held.Task;
                case Fault.Throw:
                    Complete(request, null);
                    throw new InvalidOperationException("send");
                case Fault.NullTask:
                    Complete(request, null);
                    return null;
                case Fault.NullResult:
                    Complete(request, null);
                    return Task.FromResult<PlayTokenResponse>(null);
                case Fault.Faulted:
                    Complete(request, null);
                    return Task.FromException<PlayTokenResponse>(new InvalidOperationException("faulted"));
                default:
                    return Task.FromResult(Complete(request, answer));
            }
        }

        internal PlayTokenResponse Complete(Request request, Answer answer)
        {
            lock (gate) if (request.Path == Paths.Events) eventsInFlight--;
            return answer == null ? null : new PlayTokenResponse { Status = answer.Status, Body = answer.BodyFor(request), RetryAfter = answer.RetryAfter };
        }

        internal Answer Default(Request request)
        {
            switch (request.Path)
            {
                case Paths.Guest:
                    var guest = Interlocked.Increment(ref guests);
                    return Answer.Of(201, "{\"playerId\":\"player-" + guest + "\",\"accessToken\":\"at-" + guest + "\",\"refreshToken\":\"rt-" + guest + "\",\"accessTokenExpiresAt\":\"2026-12-11T13:00:00Z\"}");
                case Paths.Refresh:
                    var refresh = Interlocked.Increment(ref refreshes);
                    return Answer.Of(200, "{\"accessToken\":\"at-r-" + refresh + "\",\"refreshToken\":\"rt-r-" + refresh + "\"}");
                case Paths.Events:
                    return Answer.Results(Enumerable.Repeat("accepted", request.EventCount).ToArray());
                case Paths.Rewards:
                    return Answer.Of(200, "{\"mode\":\"points\",\"points\":\"100\",\"decimals\":0,\"isGuest\":true}");
                case Paths.Handoff:
                    return Answer.Of(200, "{\"url\":\"https://portal.test/h/abc\",\"expiresAt\":\"2026-12-11T13:05:00Z\"}");
                case Paths.Spend:
                    return Answer.Of(200, "{\"balance\":\"50\",\"duplicate\":false}");
                default:
                    return Answer.Code(404, "not_found");
            }
        }

        public Task Delay(int milliseconds)
        {
            lock (gate) delays.Add(milliseconds);
            switch (DelayFault)
            {
                case DelayFault.Throw: throw new InvalidOperationException("delay");
                case DelayFault.NullTask: return null;
                case DelayFault.Faulted: return Task.FromException(new InvalidOperationException("delay"));
            }
            var wait = new Pending { Source = new TaskCompletionSource<bool>() };
            lock (gate)
            {
                wait.Due = now + milliseconds;
                wait.Order = ++order;
                pending.Add(wait);
            }
            return wait.Source.Task;
        }

        public void Advance(long milliseconds)
        {
            long target;
            lock (gate) target = now + milliseconds;
            while (true)
            {
                Pending next;
                lock (gate)
                {
                    next = pending.Where(p => p.Due <= target).OrderBy(p => p.Due).ThenBy(p => p.Order).FirstOrDefault();
                    if (next == null) { now = target; return; }
                    pending.Remove(next);
                    now = next.Due;
                }
                next.Source.SetResult(true);
                Wake?.Invoke();
            }
        }

        public bool AdvanceToNextDelay()
        {
            long step;
            lock (gate)
            {
                if (pending.Count == 0) return false;
                step = pending.Min(p => p.Due) - now;
            }
            Advance(step);
            return true;
        }

        public string Load(string key)
        {
            if (ThrowOnLoad) throw new InvalidOperationException("load");
            lock (gate) return Store.TryGetValue(key, out var value) ? value : null;
        }

        public void Save(string key, string value)
        {
            if (ThrowOnSave) throw new InvalidOperationException("save");
            lock (gate) { Store[key] = value; Saves++; }
        }

        public void Log(string message)
        {
            if (ThrowOnLog) throw new InvalidOperationException("log");
            lock (gate) logs.Add(message);
            OnLog?.Invoke(message);
        }
    }

    sealed class Harness
    {
        public const string Key = "pt_pk_test_unit";
        public const string SessionKey = "playtoken.session." + Key;
        public const string QueueKey = "playtoken.queue." + Key;
        public const int LongInterval = 3_600_000;

        public readonly ScriptedPlatform Platform;
        public readonly PlayTokenClient Client;
        public readonly PlayTokenOptions Options;
        public readonly ManualContext TestThread = new ManualContext();

        public Harness(Action<PlayTokenOptions> configure = null, ScriptedPlatform platform = null, SynchronizationContext context = null)
        {
            Options = new PlayTokenOptions { ApiUrl = ScriptedPlatform.ApiUrl, FlushAt = 20, FlushIntervalMs = LongInterval, RetryBaseMs = 1000, Debug = true };
            configure?.Invoke(Options);
            Platform = platform ?? new ScriptedPlatform();
            SynchronizationContext.SetSynchronizationContext(context);
            try { Client = PlayTokenClient.Create(Key, Options, Platform); }
            finally { SynchronizationContext.SetSynchronizationContext(TestThread); }
            Platform.Wake = TestThread.Pump;
            Assert.That(Client, Is.Not.Null);
        }

        public static Harness Started(Action<PlayTokenOptions> configure = null, ScriptedPlatform platform = null)
        {
            var harness = new Harness(configure, platform);
            Assert.That(harness.Run(harness.Client.Start()), Is.Null);
            return harness;
        }

        public T Run<T>(Task<T> task)
        {
            TestThread.Pump();
            for (var steps = 0; !task.IsCompleted; steps++)
                if (steps > 100000 || !Platform.AdvanceToNextDelay()) Assert.Fail("the task waits on something the manual clock does not control");
            Assert.That(task.IsFaulted || task.IsCanceled, Is.False, "the task faulted");
            return task.Result;
        }

        public List<string> Track(int count, string prefix = "e", IDictionary<string, object> properties = null)
        {
            var ids = new List<string>();
            for (var i = 0; i < count; i++)
            {
                var id = Client.Track(prefix + i, properties);
                Assert.That(id, Is.Not.Null);
                ids.Add(id);
            }
            return ids;
        }

        public List<Request> Events => Platform.RequestsTo(Paths.Events);

        public List<int> Backoffs => Platform.Delays.Where(d => d != Options.FlushIntervalMs).ToList();

        public List<string> SentIds => Events.SelectMany(r => r.EventIds).ToList();

        public List<string> SavedQueue()
        {
            var text = Platform.Store.TryGetValue(QueueKey, out var value) ? value : null;
            if (string.IsNullOrEmpty(text)) return new List<string>();
            return JsonNode.Parse(text).AsArray().Select(n => (string)n).ToList();
        }

        public static string IdOf(string eventJson) => (string)JsonNode.Parse(eventJson)["id"];
    }

    sealed class ManualContext : SynchronizationContext
    {
        readonly Queue<(SendOrPostCallback callback, object state)> work = new Queue<(SendOrPostCallback, object)>();

        public int Waiting { get { lock (work) return work.Count; } }
        public bool RejectNextSchedule;

        public override void Post(SendOrPostCallback d, object state)
        {
            if (RejectNextSchedule && state == null)
            {
                RejectNextSchedule = false;
                throw new InvalidOperationException("the platform stopped accepting queued callbacks");
            }
            lock (work) work.Enqueue((d, state));
        }

        public void Pump()
        {
            var previous = Current;
            SetSynchronizationContext(this);
            try
            {
                while (true)
                {
                    (SendOrPostCallback callback, object state) next;
                    lock (work) { if (work.Count == 0) return; next = work.Dequeue(); }
                    next.callback(next.state);
                }
            }
            finally { SetSynchronizationContext(previous); }
        }
    }

    sealed class PairDictionary : IDictionary<string, object>
    {
        readonly List<KeyValuePair<string, object>> pairs = new List<KeyValuePair<string, object>>();
        public bool ThrowOnEnumerate;

        public PairDictionary With(string key, object value) { pairs.Add(new KeyValuePair<string, object>(key, value)); return this; }

        public IEnumerator<KeyValuePair<string, object>> GetEnumerator()
        {
            if (ThrowOnEnumerate) throw new InvalidOperationException("enumerate");
            return pairs.GetEnumerator();
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public int Count => pairs.Count;
        public bool IsReadOnly => true;
        public object this[string key] { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public ICollection<string> Keys => pairs.Select(p => p.Key).ToList();
        public ICollection<object> Values => pairs.Select(p => p.Value).ToList();
        void IDictionary<string, object>.Add(string key, object value) => throw new NotSupportedException();
        public void Add(KeyValuePair<string, object> item) => throw new NotSupportedException();
        public void Clear() => throw new NotSupportedException();
        public bool Contains(KeyValuePair<string, object> item) => pairs.Contains(item);
        public bool ContainsKey(string key) => pairs.Any(p => p.Key == key);
        public void CopyTo(KeyValuePair<string, object>[] array, int arrayIndex) => pairs.CopyTo(array, arrayIndex);
        public bool Remove(string key) => throw new NotSupportedException();
        public bool Remove(KeyValuePair<string, object> item) => throw new NotSupportedException();
        public bool TryGetValue(string key, out object value) => throw new NotSupportedException();
    }

    sealed class Unprintable
    {
        public override string ToString() => throw new InvalidOperationException("unprintable");
    }

    sealed class SideEffect
    {
        readonly Action action;
        public SideEffect(Action action) { this.action = action; }
        public override string ToString() { action(); return "side-effect"; }
    }

    sealed class Custom
    {
        public override string ToString() => "custom-value";
    }
}
