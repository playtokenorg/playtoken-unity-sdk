using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using NUnit.Framework;
using PlayTokenSdk;

namespace PlayTokenConformance
{
    static class Json
    {
        public static object Parse(string text)
        {
            using var doc = JsonDocument.Parse(text);
            return Convert(doc.RootElement);
        }

        static object Convert(JsonElement e)
        {
            switch (e.ValueKind)
            {
                case JsonValueKind.Object:
                    var map = new Dictionary<string, object>();
                    foreach (var p in e.EnumerateObject()) map[p.Name] = Convert(p.Value);
                    return map;
                case JsonValueKind.Array:
                    return e.EnumerateArray().Select(Convert).ToList();
                case JsonValueKind.String:
                    return e.GetString();
                case JsonValueKind.True:
                    return true;
                case JsonValueKind.False:
                    return false;
                case JsonValueKind.Number:
                    return e.TryGetInt64(out var l) ? (object)l : e.GetDouble();
                default:
                    return null;
            }
        }

        public static string Write(object value) => JsonSerializer.Serialize(value);
    }

    sealed class Fault
    {
        public string Path;
        public int Remaining;
        public int? Status;
        public double? RetryAfter;
        public bool Network;
        public bool DropResponse, RepeatFirstAcknowledgement;
    }

    sealed class Recorded
    {
        public string Path;
        public Dictionary<string, string> Headers;
        public Dictionary<string, object> Body;
        public int Status;
        public object Response;
        public double StartedAt;
        public double EndedAt;
        public int Overlapping;
        public bool InvalidAcknowledgements;
    }

    sealed class ConformancePlatform : IPlayTokenPlatform
    {
        const string EventsPath = "/v1/sdk/events";
        const string InvalidAccessToken = "pt_at_invalid";
        const string InvalidRefreshToken = "pt_rt_invalid";
        static readonly HttpClient Http = new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        static readonly Dictionary<int, string> ErrorCodes = new Dictionary<int, string> { [400] = "invalid_request", [401] = "unauthorized", [404] = "not_found", [426] = "sdk_upgrade_required", [429] = "rate_limited" };
        readonly Stopwatch clock = Stopwatch.StartNew();
        readonly object gate = new object();
        readonly Dictionary<string, string> store = new Dictionary<string, string>();
        readonly HashSet<string> brokenAccessTokens = new HashSet<string>();
        readonly HashSet<string> brokenRefreshTokens = new HashSet<string>();
        readonly Dictionary<string, (string Name, object Value)> extraEventFields = new Dictionary<string, (string, object)>();
        TaskCompletionSource trackingExtraField;
        int open;

        public readonly List<Fault> Faults = new List<Fault>();
        public readonly List<Recorded> Requests = new List<Recorded>();

        public ConformancePlatform(string client)
        {
            Client = client;
        }

        public string Client { get; }

        public async Task Delay(int milliseconds)
        {
            var watch = Stopwatch.StartNew();
            await Task.Delay(milliseconds);
            while (watch.ElapsedMilliseconds < milliseconds) await Task.Delay(1);
        }

        public string Load(string key)
        {
            lock (gate) return store.TryGetValue(key, out var value) ? value : null;
        }

        public void Save(string key, string value)
        {
            lock (gate) store[key] = value;
        }

        public void Remove(string key)
        {
            lock (gate) store.Remove(key);
        }

        public void Log(string message) => TestContext.Progress.WriteLine("[PlayToken] " + message);

        public Dictionary<string, object> Session(string apiKey)
        {
            var raw = Load("playtoken.session." + apiKey);
            return raw == null ? null : (Dictionary<string, object>)Json.Parse(raw);
        }

        public void BreakTokens(string apiKey, bool refreshToo)
        {
            var session = Session(apiKey);
            lock (gate)
            {
                brokenAccessTokens.Add((string)session["accessToken"]);
                if (refreshToo) brokenRefreshTokens.Add((string)session["refreshToken"]);
            }
        }

        public List<Recorded> Since(int mark)
        {
            lock (gate) return Requests.Skip(mark).ToList();
        }

        public void AddFault(Fault fault)
        {
            lock (gate) Faults.Add(fault);
        }

        public void TrackWithExtraField(PlayTokenClient sdk, string name, IDictionary<string, object> properties, Dictionary<string, object> field)
        {
            var tracked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (gate) trackingExtraField = tracked;
            try
            {
                var id = sdk.Track(name, properties);
                if (id != null) lock (gate) extraEventFields[id] = ((string)field["name"], field["value"]);
            }
            finally
            {
                lock (gate) trackingExtraField = null;
                tracked.SetResult();
            }
        }

        public async Task<PlayTokenResponse> Send(string method, string url, Dictionary<string, string> headers, string body)
        {
            var uri = new Uri(url);
            if (uri.AbsolutePath == EventsPath)
            {
                Task tracked;
                lock (gate) tracked = trackingExtraField?.Task;
                if (tracked != null) await tracked;
            }
            var sentHeaders = new Dictionary<string, string>(headers);
            var sentBody = body;
            lock (gate)
            {
                foreach (var name in sentHeaders.Keys.ToList())
                {
                    if (!name.Equals("Authorization", StringComparison.OrdinalIgnoreCase)) continue;
                    var token = sentHeaders[name].StartsWith("Bearer ", StringComparison.Ordinal) ? sentHeaders[name].Substring(7) : null;
                    if (token != null && brokenAccessTokens.Contains(token)) sentHeaders[name] = "Bearer " + InvalidAccessToken;
                }
                if (body != null && uri.AbsolutePath == "/v1/sdk/sessions/refresh")
                {
                    var parsed = Json.Parse(body) as Dictionary<string, object>;
                    if (parsed != null && parsed.TryGetValue("refreshToken", out var rt) && rt is string s && brokenRefreshTokens.Contains(s))
                        sentBody = Json.Write(new Dictionary<string, object> { ["refreshToken"] = InvalidRefreshToken });
                }
            }
            var rec = new Recorded
            {
                Path = uri.AbsolutePath,
                Headers = sentHeaders.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value),
                Body = sentBody == null ? null : Json.Parse(sentBody) as Dictionary<string, object>,
            };
            Fault fault;
            lock (gate)
            {
                if (rec.Path == EventsPath && extraEventFields.Count > 0 && rec.Body?["events"] is List<object> events)
                {
                    var rewritten = false;
                    foreach (var trackedEvent in events.Cast<Dictionary<string, object>>())
                    {
                        if (!extraEventFields.TryGetValue((string)trackedEvent["id"], out var field)) continue;
                        trackedEvent[field.Name] = field.Value;
                        rewritten = true;
                    }
                    if (rewritten) sentBody = Json.Write(rec.Body);
                }
                open++;
                rec.Overlapping = open;
                rec.StartedAt = clock.Elapsed.TotalMilliseconds;
                Requests.Add(rec);
                fault = Faults.FirstOrDefault(f => f.Path == rec.Path && f.Remaining > 0);
                if (fault != null) fault.Remaining--;
            }
            try
            {
                if (fault != null && fault.Network) throw new HttpRequestException("injected network error");
                if (fault != null && fault.Status.HasValue)
                {
                    rec.Status = fault.Status.Value;
                    var injectedBody = new Dictionary<string, object>
                    {
                        ["status"] = fault.Status.Value,
                        ["code"] = ErrorCodes.TryGetValue(fault.Status.Value, out var code) ? code : "injected",
                        ["message"] = "injected by the conformance runner",
                    };
                    rec.Response = injectedBody;
                    return new PlayTokenResponse
                    {
                        Status = fault.Status.Value,
                        Body = Json.Write(injectedBody),
                        RetryAfter = fault.RetryAfter.HasValue ? fault.RetryAfter.Value.ToString(CultureInfo.InvariantCulture) : null,
                    };
                }
                var real = await Forward(method, url, sentHeaders, sentBody);
                if (fault != null && fault.DropResponse) throw new HttpRequestException("injected lost response");
                rec.Status = real.Status;
                rec.Response = string.IsNullOrEmpty(real.Body) ? null : Json.Parse(real.Body);
                if (fault?.RepeatFirstAcknowledgement == true)
                {
                    Assert.That(real.Status, Is.EqualTo(202));
                    var results = (List<object>)((Dictionary<string, object>)rec.Response)["results"];
                    Assert.That(results, Has.Count.GreaterThan(1));
                    rec.InvalidAcknowledgements = true;
                    real.Body = Json.Write(new { results = Enumerable.Repeat(results[0], results.Count) });
                }
                return real;
            }
            finally
            {
                lock (gate)
                {
                    rec.EndedAt = clock.Elapsed.TotalMilliseconds;
                    open--;
                }
            }
        }

        static async Task<PlayTokenResponse> Forward(string method, string url, Dictionary<string, string> headers, string body)
        {
            using var message = new HttpRequestMessage(new HttpMethod(method), url);
            if (body != null) message.Content = new StringContent(body, Encoding.UTF8, "application/json");
            foreach (var h in headers)
            {
                if (h.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                message.Headers.TryAddWithoutValidation(h.Key, h.Value);
            }
            using var res = await Http.SendAsync(message);
            var result = new PlayTokenResponse { Status = (int)res.StatusCode, Body = await res.Content.ReadAsStringAsync() };
            if (res.Headers.TryGetValues("Retry-After", out var retry)) result.RetryAfter = string.Join(",", retry);
            return result;
        }
    }

    public sealed class ConformanceTests
    {
        static readonly string Api = Environment.GetEnvironmentVariable("PLAYTOKEN_API") ?? "http://localhost:8080";
        static readonly Dictionary<string, string> Keys = new Dictionary<string, string>
        {
            ["token"] = Environment.GetEnvironmentVariable("PLAYTOKEN_KEY_TOKEN") ?? "",
            ["points"] = Environment.GetEnvironmentVariable("PLAYTOKEN_KEY_POINTS") ?? "",
        };

        static string CasesDir()
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                var candidate = Path.Combine(dir.FullName, "conformance", "cases");
                if (Directory.Exists(candidate)) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("conformance/cases not found above " + AppContext.BaseDirectory);
        }

        public static IEnumerable<TestCaseData> Cases()
        {
            foreach (var file in Directory.GetFiles(CasesDir(), "*.json").OrderBy(f => f, StringComparer.Ordinal))
            {
                var c = (Dictionary<string, object>)Json.Parse(File.ReadAllText(file));
                yield return new TestCaseData(c).SetName(c["name"] + ": " + c["description"]);
            }
        }

        [Test]
        public void FindsTheSharedCases()
        {
            Assert.That(Cases().Count(), Is.GreaterThan(10));
            Assert.That(Keys["token"], Does.StartWith("pt_pk_test_"), "PLAYTOKEN_KEY_TOKEN");
            Assert.That(Keys["points"], Does.StartWith("pt_pk_test_"), "PLAYTOKEN_KEY_POINTS");
        }

        [TestCaseSource(nameof(Cases))]
        public async Task Case(Dictionary<string, object> c)
        {
            var run = new CaseRun();
            var mark = 0;
            var statsAtMark = new PlayTokenStats();
            try
            {
                foreach (Dictionary<string, object> step in (List<object>)c["steps"])
                {
                    var playerBefore = run.PlayerId();
                    object value = null;
                    Exception error = null;
                    try
                    {
                        value = await run.Run(step);
                    }
                    catch (Exception e)
                    {
                        error = e;
                    }
                    var expect = step.TryGetValue("expect", out var x) ? (Dictionary<string, object>)x : new Dictionary<string, object>();
                    var what = "step " + step["do"];
                    if (expect.TryGetValue("error", out var code))
                    {
                        Assert.That(error, Is.InstanceOf<StepError>(), what + " should fail");
                        Assert.That(((StepError)error).Code, Is.EqualTo(code), what + " error code");
                    }
                    else if (error != null)
                    {
                        throw new Exception(what + " failed: " + error.Message, error);
                    }
                    if ((string)c["name"] == "envelope" && (string)step["do"] == "track") Assert.That(run.Sdk.Queued, Is.GreaterThan(0), "Queued after track");
                    if ((string)c["name"] == "envelope" && (string)step["do"] == "flush") Assert.That(run.Sdk.Queued, Is.EqualTo(0), "Queued after a successful flush");
                    if ((string)step["do"] == "start") mark = 0;
                    var window = run.Platform.Since(mark);
                    var stats = run.Stats();
                    if ((string)step["do"] == "flush")
                    {
                        if (expect.TryGetValue("flushResults", out var flushResults)) CheckStats(statsAtMark, stats, flushResults);
                        else if (expect.TryGetValue("results", out var wanted)) CheckStats(statsAtMark, stats, wanted);
                    }
                    var keepWindow = expect.TryGetValue("keepWindow", out var keep) && (bool)keep;
                    if ((step.ContainsKey("expect") && !keepWindow) || (string)step["do"] == "start") { mark = mark + window.Count; statsAtMark = stats; }
                    if (expect.TryGetValue("requests", out var r)) CheckRequests(window, (Dictionary<string, object>)r);
                    CheckResults(window, expect);
                    if (expect.TryGetValue("value", out var v))
                    {
                        var actual = value as Dictionary<string, object> ?? Fields(value);
                        foreach (var pair in (Dictionary<string, object>)v)
                        {
                            actual.TryGetValue(pair.Key, out var got);
                            Assert.That(Matches(pair.Value, got), Is.True, $"{what}.{pair.Key} was {Json.Write(got)}, wanted {Json.Write(pair.Value)}");
                        }
                    }
                    if (expect.TryGetValue("playerChanged", out var changed))
                    {
                        Assert.That(run.PlayerId() != playerBefore, Is.EqualTo((bool)changed), "player changed");
                    }
                    if (expect.TryGetValue("playerDiffersFrom", out var label))
                    {
                        Assert.That(run.Sdk.PlayerId, Is.Not.Null.And.Not.Empty);
                        Assert.That(run.Sdk.PlayerId, Is.Not.EqualTo(run.RememberedPlayers[(string)label]));
                    }
                }
            }
            finally
            {
                run.Sdk?.Stop();
            }
        }

        static Dictionary<string, object> Fields(object value)
        {
            var map = new Dictionary<string, object>();
            if (value == null) return map;
            foreach (var f in value.GetType().GetProperties())
            {
                var v = f.GetValue(value);
                if (v != null) map[char.ToLowerInvariant(f.Name[0]) + f.Name.Substring(1)] = v;
            }
            return map;
        }

        static void CheckStats(PlayTokenStats before, PlayTokenStats after, object expected)
        {
            var delta = new SortedDictionary<string, long>
            {
                ["accepted"] = after.Accepted - before.Accepted,
                ["duplicate"] = after.Duplicate - before.Duplicate,
                ["rejected"] = after.Rejected - before.Rejected,
                ["retry"] = after.Retry - before.Retry,
            };
            var want = new SortedDictionary<string, long> { ["accepted"] = 0, ["duplicate"] = 0, ["rejected"] = 0, ["retry"] = 0 };
            if (expected is List<object> list) foreach (var status in Strings(list)) want[status] = want.GetValueOrDefault(status) + 1;
            else foreach (var p in (Dictionary<string, object>)expected) want[p.Key] = Convert.ToInt64(p.Value);
            Assert.That(Json.Write(delta), Is.EqualTo(Json.Write(want)), "Stats delta across the flush");
        }

        static bool Matches(object expected, object actual)
        {
            if (expected is string s && s.StartsWith("^")) return actual != null && Regex.IsMatch(Convert.ToString(actual, CultureInfo.InvariantCulture), s);
            return Json.Write(expected) == Json.Write(actual);
        }

        static List<string> Strings(object list) => ((List<object>)list).Select(o => Convert.ToString(o, CultureInfo.InvariantCulture)).ToList();

        static List<string> EventIds(Recorded r) =>
            r.Body != null && r.Body.TryGetValue("events", out var evs) ? ((List<object>)evs).Select(e => (string)((Dictionary<string, object>)e)["id"]).ToList() : new List<string>();

        static void CheckRequests(List<Recorded> window, Dictionary<string, object> e)
        {
            var path = (string)e["path"];
            var reqs = window.Where(r => r.Path == path).ToList();
            var label = "requests to " + path;
            if (e.TryGetValue("count", out var count)) Assert.That(reqs.Count, Is.EqualTo(Convert.ToInt32(count)), label + " count");
            if (e.TryGetValue("statuses", out var statuses))
                Assert.That(reqs.Select(r => r.Status.ToString(CultureInfo.InvariantCulture)), Is.EqualTo(Strings(statuses)), label + " statuses");
            if (e.TryGetValue("attempts", out var attempts))
                Assert.That(reqs.Select(r => r.Headers.GetValueOrDefault("playtoken-attempt")), Is.EqualTo(Strings(attempts)), label + " attempts");
            if (e.TryGetValue("sameHeader", out var same))
                Assert.That(reqs.Select(r => r.Headers.GetValueOrDefault(((string)same).ToLowerInvariant())).Distinct().Count(), Is.EqualTo(1), label + " share " + same);
            if (e.TryGetValue("headers", out var headers))
            {
                foreach (var h in (Dictionary<string, object>)headers)
                {
                    foreach (var r in reqs)
                    {
                        var got = r.Headers.GetValueOrDefault(h.Key.ToLowerInvariant()) ?? "";
                        Assert.That(Regex.IsMatch(got, (string)h.Value), Is.True, $"{label} header {h.Key} was {got}");
                    }
                }
            }
            if (e.TryGetValue("batchSizes", out var sizes))
                Assert.That(reqs.Select(r => EventIds(r).Count.ToString(CultureInfo.InvariantCulture)), Is.EqualTo(Strings(sizes)), label + " batch sizes");
            if (e.TryGetValue("maxInFlight", out var inFlight))
                Assert.That(reqs.Select(r => r.Overlapping).DefaultIfEmpty(0).Max(), Is.LessThanOrEqualTo(Convert.ToInt32(inFlight)), label + " in flight");
            if (e.TryGetValue("minGapMs", out var gap))
            {
                for (var i = 1; i < reqs.Count; i++)
                    Assert.That(reqs[i].StartedAt - reqs[i - 1].EndedAt, Is.GreaterThanOrEqualTo(Convert.ToDouble(gap)), $"{label} gap {i}");
            }
            if (e.TryGetValue("sameEventIds", out var sameIds) && (bool)sameIds)
                Assert.That(reqs.Select(r => string.Join(",", EventIds(r))).Distinct().Count(), Is.EqualTo(1), label + " carry the same event IDs");
            if (e.TryGetValue("eventIds", out var idPattern))
            {
                foreach (var id in reqs.SelectMany(EventIds)) Assert.That(Regex.IsMatch(id, (string)idPattern), Is.True, "event ID " + id);
            }
        }

        static void CheckResults(List<Recorded> window, Dictionary<string, object> e)
        {
            var results = window
                .Where(r => (r.Path == "/v1/sdk/events" || r.Path == "/v1/sdk/capture/events") && r.Status == 202 && !r.InvalidAcknowledgements)
                .SelectMany(r => (List<object>)((Dictionary<string, object>)r.Response)["results"])
                .Cast<Dictionary<string, object>>()
                .ToList();
            if (e.TryGetValue("results", out var expected))
            {
                if (expected is List<object> list)
                {
                    Assert.That(results.Select(r => (string)r["status"]), Is.EqualTo(Strings(list)), "event results");
                }
                else
                {
                    var counts = results.GroupBy(r => (string)r["status"]).ToDictionary(g => g.Key, g => (object)(long)g.Count());
                    var want = ((Dictionary<string, object>)expected).ToDictionary(p => p.Key, p => (object)Convert.ToInt64(p.Value));
                    Assert.That(Json.Write(counts.OrderBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value)),
                        Is.EqualTo(Json.Write(want.OrderBy(p => p.Key).ToDictionary(p => p.Key, p => p.Value))), "event result counts");
                }
            }
            if (e.TryGetValue("resultReasons", out var reasons))
                Assert.That(results.Select(r => r.TryGetValue("reason", out var why) && why != null ? (string)why : ""), Is.EqualTo(Strings(reasons)), "event reasons");
        }

        sealed class Unwritable
        {
            public override string ToString() => throw new InvalidOperationException("unwritable");
        }

        sealed class StepError : Exception
        {
            public readonly string Code;
            public StepError(string code) : base(code) { Code = code; }
        }

        sealed class CaseRun
        {
            public ConformancePlatform Platform;
            public PlayTokenClient Sdk;
            string apiKey = "";
            PlayTokenOptions options;
            PlayTokenStats retired = new PlayTokenStats();
            string fixtureId, fixtureKey, signInCode;
            public readonly Dictionary<string, string> RememberedPlayers = new Dictionary<string, string>();

            public PlayTokenStats Stats()
            {
                var current = Sdk?.Stats ?? new PlayTokenStats();
                return new PlayTokenStats
                {
                    Accepted = retired.Accepted + current.Accepted,
                    Duplicate = retired.Duplicate + current.Duplicate,
                    Rejected = retired.Rejected + current.Rejected,
                    Retry = retired.Retry + current.Retry,
                };
            }

            static async Task<Dictionary<string, object>> FixtureCall(string path, object body)
            {
                using var client = new HttpClient();
                using var request = new HttpRequestMessage(HttpMethod.Post, Api + path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Environment.GetEnvironmentVariable("PLAYTOKEN_CONFORMANCE_TOKEN"));
                request.Content = new StringContent(Json.Write(body), Encoding.UTF8, "application/json");
                using var response = await client.SendAsync(request);
                response.EnsureSuccessStatusCode();
                var text = await response.Content.ReadAsStringAsync();
                return text.Length == 0 ? null : (Dictionary<string, object>)Json.Parse(text);
            }

            async Task<string> Key(string kind)
            {
                if (kind != "fixture") return Keys[kind];
                if (fixtureId == null)
                {
                    var game = await FixtureCall("/v1/studio/games", new { name = "Unity SDK conformance", channels = new[] { new { name = "web", mode = "points" } } });
                    fixtureId = (string)game["id"];
                    var keys = ((List<object>)game["keys"]).Cast<Dictionary<string, object>>();
                    fixtureKey = (string)keys.Single(k => (string)k["environment"] == "test" && (string)k["kind"] == "publishable")["key"];
                }
                return fixtureKey;
            }

            static void RequireSuccess(string code)
            {
                if (code != null) throw new StepError(code);
            }

            public string PlayerId()
            {
                if (Platform == null) return null;
                if (apiKey == fixtureKey) return Sdk?.PlayerId;
                var session = Platform.Session(apiKey);
                return session != null && session.TryGetValue("playerId", out var id) ? (string)id : null;
            }

            public async Task<object> Run(Dictionary<string, object> step)
            {
                switch ((string)step["do"])
                {
                    case "start":
                    {
                        Sdk?.Stop();
                        retired = new PlayTokenStats();
                        apiKey = await Key(step.TryGetValue("key", out var k) ? (string)k : "token");
                        options = new PlayTokenOptions { ApiUrl = Api, Mode = PlayTokenMode.Legacy, RetryBaseMs = 50 };
                        var clientVersion = PlayTokenClient.Version;
                        if (step.TryGetValue("options", out var opts))
                        {
                            foreach (var p in (Dictionary<string, object>)opts)
                            {
                                switch (p.Key)
                                {
                                    case "mode": options.Mode = Enum.Parse<PlayTokenMode>((string)p.Value, ignoreCase: true); break;
                                    case "clientVersion": clientVersion = (string)p.Value; break;
                                    case "flushAt": options.FlushAt = Convert.ToInt32(p.Value); break;
                                    case "flushIntervalMs": options.FlushIntervalMs = Convert.ToInt32(p.Value); break;
                                    case "retryBaseMs": options.RetryBaseMs = Convert.ToInt32(p.Value); break;
                                    default: throw new InvalidOperationException("unknown option " + p.Key);
                                }
                            }
                        }
                        Platform = new ConformancePlatform("unity/" + clientVersion + "; platform=conformance");
                        Sdk = PlayTokenClient.Create(apiKey, options, Platform);
                        var startCode = await Sdk.Start();
                        if (startCode != null) throw new StepError(startCode);
                        return null;
                    }
                    case "restartOffline":
                        Sdk.Persist();
                        Sdk.Stop();
                        retired = Stats();
                        Sdk = PlayTokenClient.Create(apiKey, options, Platform);
                        RequireSuccess(await Sdk.Start());
                        return null;
                    case "beginSignIn":
                    {
                        var request = Succeeded(await Sdk.BeginSignIn(), r => r.Error);
                        signInCode = request.Code;
                        return request;
                    }
                    case "approveSignIn":
                        return await FixtureCall("/v1/auth/game-link/decision", new { code = signInCode, approve = true });
                    case "completeSignIn":
                        RequireSuccess(await Sdk.CompleteSignIn());
                        return Sdk.PlayerId;
                    case "signOut":
                        RequireSuccess(await Sdk.SignOut());
                        return null;
                    case "startCapture":
                    {
                        var run = await FixtureCall("/v1/studio/games/" + fixtureId + "/captures?environment=test", new { channel = "web" });
                        RequireSuccess(await Sdk.StartTestCapture((string)run["code"]));
                        return null;
                    }
                    case "stopCapture":
                        Sdk.StopTestCapture();
                        return null;
                    case "track":
                    {
                        var count = step.TryGetValue("count", out var n) ? Convert.ToInt32(n) : 1;
                        var props = step.TryGetValue("properties", out var p) ? (Dictionary<string, object>)p : null;
                        if (step.TryGetValue("padBytes", out var pad)) props = new Dictionary<string, object>(props ?? new Dictionary<string, object>()) { ["pad"] = new string('x', Convert.ToInt32(pad)) };
                        if (step.TryGetValue("unwritableProperty", out var bad) && (bool)bad) props = new Dictionary<string, object>(props ?? new Dictionary<string, object>()) { ["bad"] = new Unwritable() };
                        var name = (string)step["name"];
                        var extraField = (Dictionary<string, object>)step.GetValueOrDefault("extraField");
                        for (var i = 0; i < count; i++)
                        {
                            if (extraField == null) Sdk.Track(name, props);
                            else Platform.TrackWithExtraField(Sdk, name, props, extraField);
                        }
                        return null;
                    }
                    case "setEnabled":
                        Sdk.Enabled = (bool)step["enabled"];
                        return null;
                    case "flush":
                        var flushCode = await Sdk.Flush();
                        if (flushCode != null) throw new StepError(flushCode);
                        return null;
                    case "rewards":
                        return Succeeded(await Sdk.Rewards(), r => r.Error);
                    case "waitRewards":
                    {
                        var field = (string)step["field"];
                        var atLeast = BigInteger.Parse((string)step["atLeast"], CultureInfo.InvariantCulture);
                        var deadline = Stopwatch.StartNew();
                        var timeoutMs = step.TryGetValue("timeoutMs", out var t) ? Convert.ToInt64(t) : 15000;
                        while (true)
                        {
                            var rewards = Succeeded(await Sdk.Rewards(), r => r.Error);
                            Fields(rewards).TryGetValue(field, out var got);
                            if (got is string amount && BigInteger.TryParse(amount, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var have) && have >= atLeast) return rewards;
                            if (deadline.ElapsedMilliseconds > timeoutMs) throw new TimeoutException($"{field} stayed at {got ?? "null"}, wanted at least {atLeast}");
                            await Task.Delay(250);
                        }
                    }
                    case "spendPoints":
                        return Succeeded(await Sdk.SpendPoints((string)step["amount"], (string)step["reason"], (string)step["idempotencyKey"]), r => r.Error);
                    case "catalog":
                        return Succeeded(await Sdk.Catalog(), r => r.Error).Items.ToDictionary(item => item.Sku, item => (object)item.Price);
                    case "items":
                        return Succeeded(await Sdk.Items(), r => r.Error).Items.ToDictionary(item => item.Sku, item => (object)item.Count);
                    case "buyItem":
                        return Succeeded(await Sdk.BuyItem((string)step["itemId"], (string)step["idempotencyKey"]), r => r.Error);
                    case "rememberPlayer":
                        Assert.That(Sdk.PlayerId, Is.Not.Null.And.Not.Empty);
                        RememberedPlayers[(string)step["label"]] = Sdk.PlayerId;
                        return null;
                    case "portalLink":
                        return Succeeded(await Sdk.PortalLink(), r => r.Error);
                    case "breakAccessToken":
                        Platform.BreakTokens(apiKey, false);
                        return null;
                    case "breakRefreshToken":
                        Platform.BreakTokens(apiKey, true);
                        return null;
                    case "fault":
                        Platform.AddFault(new Fault
                        {
                            Path = (string)step["path"],
                            Remaining = step.TryGetValue("times", out var times) ? Convert.ToInt32(times) : 1,
                            Status = step.TryGetValue("status", out var st) ? Convert.ToInt32(st) : (int?)null,
                            RetryAfter = step.TryGetValue("retryAfter", out var ra) ? Convert.ToDouble(ra) : (double?)null,
                            Network = step.TryGetValue("network", out var net) && (bool)net,
                            DropResponse = step.TryGetValue("dropResponse", out var drop) && (bool)drop,
                            RepeatFirstAcknowledgement = step.TryGetValue("repeatFirstAcknowledgement", out var repeat) && (bool)repeat,
                        });
                        return null;
                    default:
                        throw new InvalidOperationException("unknown step " + step["do"]);
                }
            }

            static T Succeeded<T>(T result, Func<T, string> error)
            {
                var code = error(result);
                if (code != null) throw new StepError(code);
                return result;
            }
        }
    }
}
