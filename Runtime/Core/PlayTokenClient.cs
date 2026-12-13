using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

[assembly: InternalsVisibleTo("PlayToken.Unity")]

namespace PlayTokenSdk
{
    /// <summary>Chooses which session and event endpoint the SDK uses.</summary>
    public enum PlayTokenMode
    {
        /// <summary>Uses the local legacy guest fixture flow.</summary>
        Legacy,
        /// <summary>Requires the player to approve PlayToken sign-in.</summary>
        Linked,
        /// <summary>Uses a developer capture code and records test events.</summary>
        Capture,
    }

    /// <summary>The hosted approval request. The SDK keeps the polling credential private.</summary>
    public sealed class PlayTokenSignIn
    {
        /// <summary>Null on success, otherwise an error code.</summary>
        public string Error { get; internal set; }
        /// <summary>The code the game displays to the player.</summary>
        public string Code { get; internal set; }
        /// <summary>The PlayToken page where the player approves sign-in.</summary>
        public string VerificationUrl { get; internal set; }
        /// <summary>The request expiry as an RFC 3339 timestamp.</summary>
        public string ExpiresAt { get; internal set; }
        /// <summary>The minimum wait between sign-in checks.</summary>
        public int IntervalSeconds { get; internal set; }
    }

    /// <summary>Settings for <c>PlayToken.Init</c>. Only <see cref="ApiUrl"/> is required.</summary>
    /// <remarks>Marked serializable, so a MonoBehaviour can expose it as a field and you can edit it in the Inspector.</remarks>
    [Serializable]
    public sealed class PlayTokenOptions
    {
        /// <summary>The PlayToken API address, an absolute <c>http</c> or <c>https</c> URL. Use <c>https</c> in production builds. A trailing slash is removed.</summary>
        public string ApiUrl;

        /// <summary>Set to Linked for earning or Capture for recording test events. The default is Legacy for local fixtures.</summary>
        public PlayTokenMode Mode;

        /// <summary>The number of queued events that starts a send, and the largest batch. Limited to 1 to 50. Default 20.</summary>
        public int FlushAt = 20;

        /// <summary>How long, in milliseconds, the SDK waits after an event is queued before it sends what is queued. Minimum 0. Default 5000.</summary>
        public int FlushIntervalMs = 5000;

        /// <summary>The base wait, in milliseconds, of the exponential backoff between retries. Minimum 1. Default 1000.</summary>
        public int RetryBaseMs = 1000;

        /// <summary>When true, the SDK writes what it does to the Unity console with the prefix <c>[PlayToken]</c>. It never logs keys, tokens or request bodies.</summary>
        public bool Debug;
    }

    /// <summary>The player's rewards, from <c>PlayToken.GetRewards</c>.</summary>
    /// <remarks>Amounts are strings that hold whole numbers in base units. <see cref="Decimals"/> says where the decimal point goes. A field the server did not send stays null.</remarks>
    public sealed class PlayTokenRewards
    {
        /// <summary>Null on success, otherwise an error code such as <c>network_error</c>. Check it before you read the other properties.</summary>
        public string Error { get; internal set; }

        /// <summary>The channel's reward mode: <c>points</c> or <c>token</c>.</summary>
        public string Mode { get; internal set; }

        /// <summary>The player's point balance, in <c>points</c> mode.</summary>
        public string Points { get; internal set; }

        /// <summary>Everything the player has earned, in <c>token</c> mode.</summary>
        public string Earned { get; internal set; }

        /// <summary>Earned but not yet claimable, in <c>token</c> mode.</summary>
        public string Pending { get; internal set; }

        /// <summary>Ready to claim, in <c>token</c> mode.</summary>
        public string Claimable { get; internal set; }

        /// <summary>Already withdrawn, in <c>token</c> mode.</summary>
        public string Withdrawn { get; internal set; }

        /// <summary>When the next payout runs, as an RFC 3339 time, in <c>token</c> mode.</summary>
        public string NextPayoutAt { get; internal set; }

        /// <summary>A link to the player portal, when the channel allows links.</summary>
        public string PortalUrl { get; internal set; }

        /// <summary>True while the player is a guest who has not signed in to the portal.</summary>
        public bool IsGuest { get; internal set; }

        /// <summary>The number of decimal places of the amounts.</summary>
        public int Decimals { get; internal set; }
    }

    /// <summary>A one-time link to the player portal, from <c>PlayToken.GetPortalLink</c>.</summary>
    public sealed class PlayTokenPortalLink
    {
        /// <summary>Null on success, otherwise an error code. Check it before you read the other properties.</summary>
        public string Error { get; internal set; }

        /// <summary>The link. Opening it signs the player in to the portal as the same player.</summary>
        public string Url { get; internal set; }

        /// <summary>When the link stops working, as an RFC 3339 time.</summary>
        public string ExpiresAt { get; internal set; }
    }

    /// <summary>The outcome of <c>PlayToken.SpendPoints</c>.</summary>
    public sealed class PlayTokenSpend
    {
        /// <summary>Null on success, otherwise an error code such as <c>insufficient_points</c>. Check it before you read the other properties.</summary>
        public string Error { get; internal set; }

        /// <summary>The point balance after the spend, in base units.</summary>
        public string Balance { get; internal set; }

        /// <summary>True when the idempotency key was used before, so nothing was spent this time.</summary>
        public bool Duplicate { get; internal set; }
    }

    /// <summary>Counts of what the server did with this run's events, from <c>PlayToken.Stats</c>.</summary>
    public sealed class PlayTokenStats
    {
        /// <summary>Events the server stored.</summary>
        public int Accepted { get; internal set; }

        /// <summary>Events the server had stored before, so they counted once.</summary>
        public int Duplicate { get; internal set; }

        /// <summary>Events the server stored as rejected. They never pay.</summary>
        public int Rejected { get; internal set; }

        /// <summary>Every time the server asked for an event to be sent again.</summary>
        public int Retry { get; internal set; }
    }

    internal interface IPlayTokenPlatform
    {
        string Client { get; }
        Task<PlayTokenResponse> Send(string method, string url, Dictionary<string, string> headers, string body);
        Task Delay(int milliseconds);
        string Load(string key);
        void Save(string key, string value);
        void Log(string message);
    }

    internal sealed class PlayTokenResponse
    {
        public int Status;
        public string Body, RetryAfter;
    }

    internal sealed class PlayTokenClient
    {
        internal const string Version = "0.4.0";
        const int MaxQueue = 1000, MaxBatch = 50, MaxNameLength = 100, MaxPropertiesBytes = 8192, AttemptsPerFlush = 8, MaxWaitMs = 60000, MaxSavedChars = 262144;
        static readonly Task<string> Done = Task.FromResult<string>(null);

        readonly object gate = new object();
        readonly Queue<string> queue = new Queue<string>();
        StringBuilder eventText = new StringBuilder();
        readonly Random random = new Random();
        readonly string apiKey, apiUrl, storageKey, queuePrefix, queueGenerationKey;
        string queueKey, queueGeneration;
        readonly int flushAt, flushIntervalMs, retryBaseMs;
        readonly bool debug;
        readonly PlayTokenMode mode;
        bool changing;
        int sessionGeneration;
        string pollToken;
        readonly IPlayTokenPlatform platform;
        readonly SynchronizationContext context = SynchronizationContext.Current;
        readonly SendOrPostCallback flushCallback, timerCallback, forgetCallback, retireLinkedCallback;
        bool enabled = true, stopped, timerArmed;
        int dropped, failures, accepted, duplicates, rejected, retried;
        bool flushPosted, saved;
        string sessionRetryAfter;
        Session session;
        Batch pending;
        Task<string> flushing, sessionWork;

        PlayTokenClient(string apiKey, PlayTokenOptions options, IPlayTokenPlatform platform)
        {
            this.apiKey = apiKey;
            this.platform = platform;
            apiUrl = options.ApiUrl.TrimEnd('/');
            storageKey = "playtoken.session." + apiKey;
            queuePrefix = "playtoken.queue." + apiKey;
            queueGenerationKey = queuePrefix + ".consent";
            queueKey = queuePrefix;
            flushAt = Math.Min(Math.Max(options.FlushAt, 1), MaxBatch);
            flushIntervalMs = Math.Max(options.FlushIntervalMs, 0);
            retryBaseMs = Math.Max(options.RetryBaseMs, 1);
            debug = options.Debug;
            mode = options.Mode;
            flushCallback = FlushInBackground;
            timerCallback = RunTimer;
            forgetCallback = _ => ForgetSaved();
            retireLinkedCallback = _ => RetireLinkedQueue();
        }

        public static PlayTokenClient Create(string apiKey, PlayTokenOptions options, IPlayTokenPlatform platform)
        {
            if (string.IsNullOrEmpty(apiKey) || options == null || platform == null) return null;
            foreach (var c in apiKey) if (c < '!' || c > '~') return null;
            if (!Uri.TryCreate(options.ApiUrl, UriKind.Absolute, out var url) || url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps) return null;
            return new PlayTokenClient(apiKey, options, platform);
        }

        public bool Enabled
        {
            get { lock (gate) return enabled; }
            set
            {
                bool forget;
                lock (gate) { enabled = value; if (!value) DropQueued(); forget = !value && saved; }
                if (!value && mode == PlayTokenMode.Linked)
                {
                    if (context == SynchronizationContext.Current) RetireLinkedQueue();
                    else Schedule(retireLinkedCallback);
                }
                else if (forget) Schedule(forgetCallback);
            }
        }

        public Task<string> Start() => OnPlatform(() =>
        {
            if (mode != PlayTokenMode.Legacy) return Done;
            Restore();
            return EnsureSession();
        }, AsCode);

        internal Task<PlayTokenSignIn> BeginSignIn() => OnPlatform(async () =>
        {
            if (!BeginChange(PlayTokenMode.Linked, session != null)) return SignInError("invalid_session_state");
            try
            {
                var answer = await Request("POST", "/v1/sdk/sign-in", NewId(), 1, "PlayToken-Key", apiKey, null);
                var root = Json.Parse(answer.Body);
                if (!Succeeded(answer)) return SignInError(SessionError(answer, root));
                if (!Active) return SignInError("disabled");
                pollToken = Json.Text(root, "pollToken");
                int.TryParse(Json.Text(root, "intervalSeconds"), out var interval);
                return new PlayTokenSignIn
                {
                    Code = Json.Text(root, "code"),
                    VerificationUrl = Json.Text(root, "verificationUrl"),
                    ExpiresAt = Json.Text(root, "expiresAt"),
                    IntervalSeconds = interval,
                };
            }
            finally { EndChange(); }
        }, SignInError);

        internal Task<string> CompleteSignIn() => OnPlatform(async () =>
        {
            if (!BeginChange(PlayTokenMode.Linked, pollToken == null || session != null)) return "invalid_session_state";
            try
            {
                var answer = await Request("POST", "/v1/sdk/sign-in/poll", NewId(), 1, "Authorization", "Bearer " + pollToken, null);
                var root = Json.Parse(answer.Body);
                if (!Succeeded(answer)) return SessionError(answer, root);
                if (!Active) return "disabled";
                pollToken = null;
                var code = Adopt(ReadSession(root, null));
                if (code != null) return code;
                lock (gate) queueKey = queuePrefix + ".verified." + session.PlayerId;
                Restore();
                return null;
            }
            finally { EndChange(); }
        }, AsCode);

        internal Task<string> SignOut() => OnPlatform(async () =>
        {
            if (!BeginChange(PlayTokenMode.Linked, false)) return "invalid_session_state";
            try
            {
                Session previous;
                lock (gate) { previous = session; session = null; pollToken = null; sessionGeneration++; DropQueued(); saved = false; }
                if (queueKey != queuePrefix) WriteSaved(queueKey, queueGeneration, null);
                if (previous == null) return null;
                var answer = await Request("POST", "/v1/sdk/sign-out", NewId(), 1, null, null, Json.Object("refreshToken", previous.RefreshToken));
                return Succeeded(answer) ? null : Code(answer, Json.Parse(answer.Body));
            }
            finally { EndChange(); }
        }, AsCode);

        internal Task<string> StartTestCapture(string code) => OnPlatform(async () =>
        {
            if (string.IsNullOrWhiteSpace(code)) return "invalid_input";
            int generation;
            lock (gate)
            {
                if (!BeginChange(PlayTokenMode.Capture, session != null)) return "invalid_session_state";
                generation = sessionGeneration;
            }
            try
            {
                var answer = await Request("POST", "/v1/sdk/capture/pair", NewId(), 1, "PlayToken-Key", apiKey, Json.Object("code", code.Trim()));
                var root = Json.Parse(answer.Body);
                lock (gate)
                {
                    if (!enabled || stopped) return "disabled";
                    if (sessionGeneration != generation) return "invalid_session_state";
                    if (!Succeeded(answer)) return SessionError(answer, root);
                    var token = Json.Text(root, "accessToken");
                    if (token == null) return "invalid_session_answer";
                    session = new Session { AccessToken = token };
                    return null;
                }
            }
            finally { lock (gate) if (sessionGeneration == generation) changing = false; }
        }, AsCode);

        internal void StopTestCapture()
        {
            lock (gate)
            {
                if (mode != PlayTokenMode.Capture) return;
                sessionGeneration++;
                changing = false;
                session = null;
                DropQueued();
            }
        }

        bool BeginChange(PlayTokenMode expected, bool blocked)
        {
            lock (gate)
            {
                if (mode != expected || blocked || changing || stopped || !enabled) return false;
                changing = true;
                return true;
            }
        }

        void EndChange() { lock (gate) changing = false; }

        string SessionError(PlayTokenResponse answer, object root)
        {
            var code = Code(answer, root);
            return answer.Status == 426 ? Fatal(code) : code;
        }

        static PlayTokenSignIn SignInError(string code) => new PlayTokenSignIn { Error = code };

        public Task<string> Flush() => OnPlatform(() => Join(ref flushing, Drain), AsCode);

        public void Stop() { lock (gate) { stopped = true; DropQueued(); } }

        public void Persist()
        {
            var events = new List<string>();
            string key, generation;
            lock (gate)
            {
                if (stopped || mode == PlayTokenMode.Capture || mode == PlayTokenMode.Linked && session == null) return;
                if (enabled)
                {
                    if (pending != null) events.AddRange(pending.Events);
                    events.AddRange(queue);
                }
                if (events.Count == 0 && !saved) return;
                saved = events.Count > 0;
                key = queueKey;
                generation = queueGeneration;
            }
            WriteSaved(key, generation, events);
        }

        public string PlayerId { get { lock (gate) return session?.PlayerId; } }

        public int Queued { get { lock (gate) return queue.Count + (pending?.Events.Count ?? 0); } }

        public PlayTokenStats Stats { get { lock (gate) return new PlayTokenStats { Accepted = accepted, Duplicate = duplicates, Rejected = rejected, Retry = retried }; } }

        public Task<PlayTokenRewards> Rewards() => Ask("GET", "/v1/sdk/players/me/rewards", null, ReadRewards);

        public Task<PlayTokenPortalLink> PortalLink() => Ask("POST", "/v1/sdk/players/handoff", null, ReadPortalLink);

        public Task<PlayTokenSpend> SpendPoints(string amount, string reason, string idempotencyKey)
        {
            if (!IsAmount(amount) || string.IsNullOrEmpty(idempotencyKey)) return Task.FromResult(new PlayTokenSpend { Error = "invalid_input" });
            return Ask("POST", "/v1/sdk/points/spend", Json.Object("amount", amount, "reason", reason ?? "", "idempotencyKey", idempotencyKey), ReadSpend);
        }

        public string Track(string name, IDictionary<string, object> properties = null)
        {
            if (string.IsNullOrEmpty(name) || name.Length > MaxNameLength) { Log("ignored an event with an empty or too long name"); return null; }
            if (!Active) return null;
            var text = Interlocked.Exchange(ref eventText, null) ?? new StringBuilder();
            string json, id = null;
            var propertiesBytes = 0;
            try { json = Json.Event(text, name, properties, out id, out propertiesBytes); }
            catch (Exception) { json = null; }
            if (text.Capacity <= 2 * MaxPropertiesBytes) eventText = text;
            if (json == null || propertiesBytes > MaxPropertiesBytes) { Log("dropped an event whose properties could not be written or are over 8192 bytes"); return null; }
            var flushNow = false;
            var droppedSoFar = 0;
            lock (gate)
            {
                if (!enabled || stopped || changing || mode != PlayTokenMode.Legacy && session == null) return null;
                if (queue.Count >= MaxQueue) { queue.Dequeue(); droppedSoFar = ++dropped; }
                queue.Enqueue(json);
                flushNow = queue.Count >= flushAt && flushing == null && !flushPosted;
                if (flushNow) flushPosted = true;
            }
            if (droppedSoFar > 0 && debug) Log("the queue is full, dropped the oldest event, " + droppedSoFar + " so far");
            if (flushNow) Schedule(flushCallback);
            else RearmTimer();
            return id;
        }

        bool Active { get { lock (gate) return enabled && !stopped; } }
        bool Stopped { get { lock (gate) return stopped; } }
        bool Owns(Batch batch) { lock (gate) return pending == batch && enabled && !stopped; }
        bool Replaced(string token) { lock (gate) return session != null && session.AccessToken != token; }
        void Release(Batch batch) { lock (gate) if (pending == batch) pending = null; }
        void DropQueued() { queue.Clear(); pending = null; }

        void Restore()
        {
            string stored, generation;
            try
            {
                stored = platform.Load(queueKey);
                generation = mode == PlayTokenMode.Linked ? platform.Load(queueGenerationKey) : null;
            }
            catch (Exception e) { Log("load failed: " + e.Message); return; }
            if (generation == null && queueGeneration != null) return;
            queueGeneration = generation;
            if (string.IsNullOrEmpty(stored)) return;
            var root = Json.Parse(stored);
            if (generation != null) root = Json.Text(root, "generation") == generation ? Json.Field(root, "events") : null;
            var events = new List<string>();
            if (root is List<object> items)
                foreach (var item in items)
                    if (item is string json && Json.Text(Json.Parse(json), "id") != null) events.Add(json);
            var restored = 0;
            lock (gate)
            {
                if (enabled && !stopped && events.Count > 0)
                {
                    var found = events.Count;
                    events.AddRange(queue);
                    var skip = Math.Max(0, events.Count - MaxQueue);
                    dropped += skip;
                    restored = Math.Max(0, found - skip);
                    queue.Clear();
                    for (var i = skip; i < events.Count; i++) queue.Enqueue(events[i]);
                }
                saved = restored > 0;
            }
            if (restored == 0) WriteSaved(queueKey, generation, null);
            else { Log("restored " + restored + " events saved by an earlier run"); RearmTimer(); }
        }

        void ForgetSaved()
        {
            string key, generation;
            lock (gate)
            {
                if (!saved || stopped || pending != null || queue.Count > 0) return;
                saved = false;
                key = queueKey;
                generation = queueGeneration;
            }
            WriteSaved(key, generation, null);
        }

        void RetireLinkedQueue()
        {
            string key, generation;
            lock (gate)
            {
                if (stopped) return;
                key = queueKey;
                queueGeneration = generation = NewId();
                saved = false;
            }
            Store(queueGenerationKey, generation);
            if (key != queuePrefix) Store(key, "");
        }

        void WriteSaved(string key, string generation, List<string> events)
        {
            try
            {
                if (mode == PlayTokenMode.Linked && generation != platform.Load(queueGenerationKey)) return;
                if (events == null || events.Count == 0) { Store(key, ""); return; }
                if (generation == null) { Store(key, Json.Strings(events, MaxSavedChars)); return; }
                var prefix = "{\"generation\":\"" + generation + "\",\"events\":";
                Store(key, prefix + Json.Strings(events, MaxSavedChars - prefix.Length - 1) + "}");
            }
            catch (Exception e) { Log("load failed: " + e.Message); }
        }

        void Store(string key, string value)
        {
            try { platform.Save(key, value); }
            catch (Exception e) { Log("save failed: " + e.Message); }
        }

        Task<T> OnPlatform<T>(Func<Task<T>> work, Func<string, T> failed)
        {
            if (context == null || context == SynchronizationContext.Current) return Guard(work, failed);
            var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            context.Post(async _ => done.TrySetResult(await Guard(work, failed)), null);
            return done.Task;
        }

        async Task<T> Guard<T>(Func<Task<T>> work, Func<string, T> failed)
        {
            try { return await work(); }
            catch (Exception e) { Log("failed: " + e.Message); return failed("internal_error"); }
        }

        Task<T> Ask<T>(string method, string path, string body, Func<string, object, T> read) =>
            Active ? OnPlatform(() => Call(method, path, body, read), code => read(code, null)) : Task.FromResult(read("disabled", null));

        async Task<T> Call<T>(string method, string path, string body, Func<string, object, T> read)
        {
            var requestId = NewId();
            int generation;
            lock (gate) generation = sessionGeneration;
            for (var attempt = 1; ; attempt++)
            {
                var sessionCode = await EnsureSession();
                if (sessionCode != null) return read(sessionCode, null);
                string token;
                lock (gate)
                {
                    if (!enabled || stopped || session == null) return read("disabled", null);
                    if (changing || mode == PlayTokenMode.Capture || sessionGeneration != generation) return read("invalid_session_state", null);
                    token = session.AccessToken;
                }
                var answer = await Request(method, path, requestId, attempt, "Authorization", "Bearer " + token, body);
                lock (gate) if (sessionGeneration != generation) return read("invalid_session_state", null);
                var root = Json.Parse(answer.Body);
                Log(method + " " + path + " answered " + answer.Status + ", attempt " + attempt);
                if (Succeeded(answer)) return read(null, root);
                var code = Code(answer, root);
                if (answer.Status == 426) return read(Fatal(code), null);
                if (answer.Status != 401 || attempt > 1) return read(code, null);
                if (Replaced(token)) continue;
                var refreshCode = await Join(ref sessionWork, go => RunSessionWork(go, Refresh));
                if (refreshCode != null) return read(refreshCode, null);
            }
        }

        static PlayTokenRewards ReadRewards(string code, object root)
        {
            code = Missing(code, root, "mode");
            if (code != null) return new PlayTokenRewards { Error = code };
            int.TryParse(Json.Text(root, "decimals"), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var decimals);
            return new PlayTokenRewards
            {
                Mode = Json.Text(root, "mode"), Points = Json.Text(root, "points"), Earned = Json.Text(root, "earned"), Pending = Json.Text(root, "pending"),
                Claimable = Json.Text(root, "claimable"), Withdrawn = Json.Text(root, "withdrawn"), NextPayoutAt = Json.Text(root, "nextPayoutAt"),
                PortalUrl = Json.Text(root, "portalUrl"), IsGuest = Json.Text(root, "isGuest") == "true", Decimals = decimals,
            };
        }

        static PlayTokenPortalLink ReadPortalLink(string code, object root)
        {
            code = Missing(code, root, "url");
            return code != null ? new PlayTokenPortalLink { Error = code } : new PlayTokenPortalLink { Url = Json.Text(root, "url"), ExpiresAt = Json.Text(root, "expiresAt") };
        }

        static PlayTokenSpend ReadSpend(string code, object root)
        {
            code = Missing(code, root, "balance");
            return code != null ? new PlayTokenSpend { Error = code } : new PlayTokenSpend { Balance = Json.Text(root, "balance"), Duplicate = Json.Text(root, "duplicate") == "true" };
        }

        static string Missing(string code, object root, string required) => code ?? (Json.Text(root, required) == null ? "invalid_answer" : null);

        static bool IsAmount(string amount)
        {
            if (string.IsNullOrEmpty(amount)) return false;
            foreach (var c in amount) if (c < '0' || c > '9') return false;
            return true;
        }

        static string AsCode(string code) => code;

        void Schedule(SendOrPostCallback callback) { if (context == null) callback(null); else context.Post(callback, null); }

        async void FlushInBackground(object state)
        {
            try
            {
                lock (gate) flushPosted = false;
                var code = await Join(ref flushing, Drain);
                if (code != null) Log("automatic flush failed: " + code);
            }
            catch (Exception e) { Log("automatic flush failed: " + e.Message); }
        }

        async void RunTimer(object state)
        {
            if (Active) await Wait(flushIntervalMs);
            lock (gate) timerArmed = false;
            FlushInBackground(state);
        }

        void RearmTimer()
        {
            lock (gate)
            {
                if (timerArmed || !enabled || stopped || pending == null && queue.Count == 0) return;
                timerArmed = true;
            }
            Schedule(timerCallback);
        }

        Task<string> Join(ref Task<string> running, Func<Task, Task<string>> start)
        {
            var go = new TaskCompletionSource<bool>();
            Task<string> task;
            lock (gate) { if (running != null) return running; task = running = start(go.Task); }
            go.TrySetResult(true);
            return task;
        }

        async Task<string> Drain(Task go)
        {
            await go;
            string code = null;
            while (code == null && NextBatchOrLand() is Batch batch) code = await Deliver(batch);
            if (code != null) lock (gate) flushing = null;
            else ForgetSaved();
            RearmTimer();
            return code ?? (Active ? null : "disabled");
        }

        Batch NextBatchOrLand()
        {
            lock (gate)
            {
                if (enabled && !stopped && pending == null && queue.Count > 0)
                {
                    pending = new Batch();
                    while (pending.Events.Count < flushAt && queue.Count > 0) pending.Events.Add(queue.Dequeue());
                }
                if (enabled && !stopped && pending != null) return pending;
                flushing = null;
                return null;
            }
        }

        async Task<string> Deliver(Batch batch)
        {
            string code = null, retryAfter = batch.RetryAfter;
            var wait = false;
            var refreshed = false;
            for (var attemptThisFlush = 1; attemptThisFlush <= AttemptsPerFlush; attemptThisFlush++)
            {
                if (!Owns(batch)) return null;
                if (wait) await Wait(Backoff(++failures, retryAfter));
                else if (retryAfter != null) await Wait(Hinted(retryAfter));
                wait = true;
                retryAfter = null;
                var sessionCode = await EnsureSession();
                if (sessionCode != null) { if (Stopped) return sessionCode; code = sessionCode; retryAfter = sessionRetryAfter; continue; }
                string body, token;
                int attempt, count;
                lock (gate)
                {
                    if (pending != batch || !enabled || stopped || changing || session == null) return null;
                    attempt = ++batch.Attempt;
                    count = batch.Events.Count;
                    body = "{\"events\":[" + string.Join(",", batch.Events) + "]}";
                    token = session.AccessToken;
                }
                var answer = await Request("POST", mode == PlayTokenMode.Capture ? "/v1/sdk/capture/events" : "/v1/sdk/events", batch.RequestId, attempt, "Authorization", "Bearer " + token, body);
                if (!Owns(batch)) return null;
                var root = Json.Parse(answer.Body);
                Log("events answered " + answer.Status + " for " + count + " events, attempt " + attempt);
                if (Succeeded(answer)) { if (Settle(batch, root)) { failures = 0; return null; } code = "retry"; continue; }
                code = Code(answer, root);
                if (answer.Status == 401)
                {
                    if (mode == PlayTokenMode.Capture)
                    {
                        StopTestCapture();
                        return code;
                    }
                    if (Replaced(token)) { wait = false; continue; }
                    if (refreshed) continue;
                    var refreshCode = await Join(ref sessionWork, go => RunSessionWork(go, Refresh));
                    refreshed = refreshCode == null;
                    if (refreshCode != null && Stopped) return refreshCode;
                    wait = refreshCode != null;
                    code = refreshCode ?? code;
                    if (refreshCode != null) retryAfter = sessionRetryAfter;
                    continue;
                }
                if (answer.Status == 426) return Fatal(code);
                if (!Retryable(answer.Status)) { Release(batch); Log("dropped " + count + " events the server refused: " + code); return code; }
                retryAfter = answer.RetryAfter;
            }
            batch.RetryAfter = retryAfter;
            return code;
        }

        bool Settle(Batch batch, object root)
        {
            var results = Json.Field(root, "results") as List<object>;
            var sent = batch.Events.Count;
            var matches = results != null && results.Count == sent;
            if (!matches) { Log("kept " + sent + " events because the answer had " + (results?.Count ?? 0) + " results"); return false; }
            var acknowledgements = new Dictionary<string, object>(sent);
            foreach (var result in results)
            {
                var id = Json.Text(result, "id");
                if (id == null || !acknowledgements.TryAdd(id, result)) return InvalidAcknowledgements(sent);
            }

            var retry = new List<string>();
            var reasons = new List<string>();
            int accepts = 0, duplicateCount = 0;
            foreach (var payload in batch.Events)
            {
                var id = Json.Text(Json.Parse(payload), "id");
                if (!acknowledgements.TryGetValue(id, out var result)) return InvalidAcknowledgements(sent);
                var status = Json.Text(result, "status");
                if (status == "retry") retry.Add(payload);
                else if (status == "accepted") accepts++;
                else if (status == "duplicate") duplicateCount++;
                else if (status == "rejected") reasons.Add(Json.Text(result, "reason"));
                else return InvalidAcknowledgements(sent);
            }
            lock (gate)
            {
                if (pending != batch) return true;
                batch.Events = retry;
                accepted += accepts;
                duplicates += duplicateCount;
                rejected += reasons.Count;
                retried += retry.Count;
                if (retry.Count == 0) pending = null;
            }
            foreach (var reason in reasons) Log("event rejected: " + reason);
            Log(sent - retry.Count + " events left the batch, " + retry.Count + " to retry");
            return retry.Count == 0;
        }

        bool InvalidAcknowledgements(int sent)
        {
            Log("kept " + sent + " events because the answer did not acknowledge every event");
            return false;
        }

        int Backoff(int failures, string retryAfter)
        {
            var jitter = random.Next((int)Math.Min(MaxWaitMs, (long)retryBaseMs << Math.Min(failures, 16)) + 1);
            return Math.Max(Hinted(retryAfter), jitter);
        }

        static int Hinted(string retryAfter) =>
            int.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) ? (int)Math.Min(MaxWaitMs, seconds * 1000L) : 0;

        Task<string> WhileSessionMissing(Func<Task<string>> work)
        {
            lock (gate) if (!enabled || stopped || session != null) return Done;
            return work();
        }

        Task<string> EnsureSession() => WhileSessionMissing(() =>
            mode == PlayTokenMode.Legacy
                ? Join(ref sessionWork, go => RunSessionWork(go, () => WhileSessionMissing(LoadOrCreateSession)))
                : Task.FromResult("invalid_session_state"));

        async Task<string> RunSessionWork(Task go, Func<Task<string>> work)
        {
            await go;
            var code = await work();
            lock (gate) sessionWork = null;
            return code;
        }

        async Task<string> LoadOrCreateSession()
        {
            string stored = null;
            try { stored = platform.Load(storageKey); }
            catch (Exception e) { Log("load failed: " + e.Message); }
            var restored = ReadSession(Json.Parse(stored), null);
            if (restored == null) return await Authenticate(null);
            lock (gate) session = restored;
            return null;
        }

        bool CanRefreshLinkedSession(Session current) => session == current && !changing;

        Task<string> Refresh()
        {
            Session current;
            lock (gate)
            {
                current = session;
                if (mode == PlayTokenMode.Linked && (current == null || !CanRefreshLinkedSession(current))) return Task.FromResult("invalid_session_state");
            }
            return Authenticate(current);
        }

        async Task<string> Authenticate(Session current)
        {
            var answer = current == null
                ? await Request("POST", "/v1/sdk/players/guest", NewId(), 1, "PlayToken-Key", apiKey, null)
                : await Request("POST", "/v1/sdk/sessions/refresh", NewId(), 1, null, null, Json.Object("refreshToken", current.RefreshToken));
            sessionRetryAfter = answer.RetryAfter;
            var root = Json.Parse(answer.Body);
            Log((current == null ? "guest" : "refresh") + " answered " + answer.Status);
            if (Succeeded(answer))
            {
                lock (gate)
                {
                    if (mode == PlayTokenMode.Linked && !CanRefreshLinkedSession(current)) return "invalid_session_state";
                    return Adopt(ReadSession(root, current?.PlayerId));
                }
            }
            if (!Active) return null;
            var code = Code(answer, root);
            if (Retryable(answer.Status)) return code;
            if (current == null || answer.Status != 401) return Fatal(code);
            lock (gate)
            {
                if (mode == PlayTokenMode.Linked)
                {
                    if (session == current) { Persist(); session = null; sessionGeneration++; DropQueued(); saved = false; }
                    return code;
                }
                session = null;
            }
            return await Authenticate(null);
        }

        string Adopt(Session fresh)
        {
            if (fresh == null) return "invalid_session_answer";
            lock (gate) session = fresh;
            if (mode == PlayTokenMode.Legacy) Store(storageKey, Json.Object("playerId", fresh.PlayerId, "accessToken", fresh.AccessToken, "refreshToken", fresh.RefreshToken));
            return null;
        }

        static Session ReadSession(object root, string fallbackPlayerId)
        {
            var tokens = Json.Field(root, "tokens") ?? root;
            var fresh = new Session { PlayerId = Json.Text(root, "playerId") ?? fallbackPlayerId, AccessToken = Json.Text(tokens, "accessToken"), RefreshToken = Json.Text(tokens, "refreshToken") };
            return fresh.AccessToken == null || fresh.RefreshToken == null ? null : fresh;
        }

        string Fatal(string code) { Log("stopped sending for this run: " + code); Stop(); return code; }

        async Task<PlayTokenResponse> Request(string method, string path, string requestId, int attempt, string credentialHeader, string credential, string body)
        {
            try
            {
                var headers = new Dictionary<string, string>
                {
                    ["PlayToken-Client"] = platform.Client,
                    ["PlayToken-Request-Id"] = requestId,
                    ["PlayToken-Attempt"] = attempt.ToString(CultureInfo.InvariantCulture),
                    ["PlayToken-Sent-At"] = DateTime.UtcNow.ToString(Json.TimeFormat, CultureInfo.InvariantCulture),
                    ["traceparent"] = "00-" + NewId() + "-" + NewId().Substring(0, 16) + "-01",
                };
                if (credentialHeader != null) headers[credentialHeader] = credential;
                if (body != null) headers["Content-Type"] = "application/json";
                var sending = platform.Send(method, apiUrl + path, headers, body);
                return (sending == null ? null : await sending) ?? new PlayTokenResponse();
            }
            catch (Exception e) { Log("send failed: " + e.Message); return new PlayTokenResponse(); }
        }

        async Task Wait(int milliseconds)
        {
            try { var delay = platform.Delay(milliseconds); if (delay != null) await delay; }
            catch (Exception e) { Log("delay failed: " + e.Message); }
        }

        static bool Succeeded(PlayTokenResponse answer) => answer.Status >= 200 && answer.Status < 300;
        static bool Retryable(int status) => status == 0 || status == 408 || status == 429 || status >= 500;

        static string Code(PlayTokenResponse answer, object root) =>
            answer.Status == 426 ? "sdk_upgrade_required" : answer.Status == 0 ? "network_error" : Json.Text(root, "code") ?? "http_" + answer.Status;

        static string NewId() => Guid.NewGuid().ToString("N");
        void Log(string message) { if (debug) try { platform.Log(message); } catch (Exception) { } }

        sealed class Session { public string PlayerId, AccessToken, RefreshToken; }
        sealed class Batch { public readonly string RequestId = NewId(); public List<string> Events = new List<string>(); public int Attempt; public string RetryAfter; }
    }
}
