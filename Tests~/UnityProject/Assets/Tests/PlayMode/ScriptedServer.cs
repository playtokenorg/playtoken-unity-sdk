using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace PlayTokenSdkTests
{
    public sealed class Recorded
    {
        public string Method;
        public string Path;
        public string Body;
        public Dictionary<string, string> Headers;
        public double ReceivedMs;
        public double AnsweredMs;

        public string Header(string name) => Headers.TryGetValue(name, out var value) ? value : null;

        public List<string> EventIds() => Regex.Matches(Body ?? "", "\"id\":\"([0-9a-f-]{36})\"").Cast<Match>().Select(m => m.Groups[1].Value).ToList();
    }

    public sealed class Reply
    {
        public int Status = 200;
        public string Body = "";
        public string RetryAfter;
        public int DelayMs;
        public bool Drop;

        public static Reply Json(int status, string body) => new Reply { Status = status, Body = body };

        public static Reply Error(int status, string code) =>
            Json(status, "{\"status\":" + status + ",\"code\":\"" + code + "\",\"message\":\"" + code + "\"}");

        public static Reply Unavailable(string retryAfter) => new Reply { Status = 503, Body = "{\"status\":503,\"code\":\"unavailable\",\"message\":\"down\"}", RetryAfter = retryAfter };

        public static Reply Dropped() => new Reply { Drop = true };

        public static Reply Results(Recorded request, params string[] statuses)
        {
            var ids = request.EventIds();
            var items = ids.Select((id, i) => "{\"id\":\"" + id + "\",\"status\":\"" + (i < statuses.Length ? statuses[i] : "accepted") + "\",\"reason\":\"test\"}");
            return Json(202, "{\"results\":[" + string.Join(",", items) + "]}");
        }

        public static Reply Session(string playerId, string access, string refresh) =>
            Json(200, "{\"playerId\":\"" + playerId + "\",\"isGuest\":true,\"tokens\":{\"accessToken\":\"" + access + "\",\"refreshToken\":\"" + refresh + "\"}}");
    }

    public sealed class ScriptedServer : IDisposable
    {
        public const string Guest = "POST /v1/sdk/players/guest";
        public const string Refresh = "POST /v1/sdk/sessions/refresh";
        public const string Events = "POST /v1/sdk/events";
        public const string Rewards = "GET /v1/sdk/players/me/rewards";
        public const string Handoff = "POST /v1/sdk/players/handoff";
        public const string Spend = "POST /v1/sdk/points/spend";

        readonly object gate = new object();
        readonly Dictionary<string, Queue<Func<Recorded, Reply>>> scripts = new Dictionary<string, Queue<Func<Recorded, Reply>>>();
        readonly Dictionary<string, Func<Recorded, Reply>> always = new Dictionary<string, Func<Recorded, Reply>>();
        readonly List<Recorded> requests = new List<Recorded>();
        readonly Stopwatch clock = Stopwatch.StartNew();
        TcpListener listener;

        public ScriptedServer()
        {
            Port = FreePort();
            Always(Guest, _ => Reply.Session("player-1", "access-1", "refresh-1"));
            Always(Refresh, _ => Reply.Json(200, "{\"playerId\":\"player-1\",\"tokens\":{\"accessToken\":\"access-2\",\"refreshToken\":\"refresh-2\"}}"));
            Always(Events, request => Reply.Results(request));
            Start();
        }

        public int Port { get; }

        public string Url => "http://127.0.0.1:" + Port;

        public double NowMs => clock.Elapsed.TotalMilliseconds;

        public void Start()
        {
            lock (gate)
            {
                listener = new TcpListener(IPAddress.Loopback, Port);
                listener.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                listener.Start();
                var running = listener;
                new Thread(() => Accept(running)) { IsBackground = true, Name = "ScriptedServer " + Port }.Start();
            }
        }

        public void Stop()
        {
            lock (gate)
            {
                try { listener?.Stop(); }
                catch (Exception) { }
                listener = null;
            }
        }

        public void Dispose() => Stop();

        public void On(string route, params Reply[] replies)
        {
            lock (gate)
            {
                if (!scripts.TryGetValue(route, out var queue)) scripts[route] = queue = new Queue<Func<Recorded, Reply>>();
                foreach (var reply in replies) queue.Enqueue(_ => reply);
            }
        }

        public void On(string route, Func<Recorded, Reply> reply)
        {
            lock (gate)
            {
                if (!scripts.TryGetValue(route, out var queue)) scripts[route] = queue = new Queue<Func<Recorded, Reply>>();
                queue.Enqueue(reply);
            }
        }

        public void Always(string route, Func<Recorded, Reply> reply)
        {
            lock (gate) always[route] = reply;
        }

        public void Always(string route, Reply reply) => Always(route, _ => reply);

        public List<Recorded> All()
        {
            lock (gate) return requests.ToList();
        }

        public List<Recorded> To(string route)
        {
            lock (gate) return requests.Where(r => r.Method + " " + r.Path == route).ToList();
        }

        public int Count(string route) => To(route).Count;

        void Accept(TcpListener running)
        {
            while (true)
            {
                TcpClient client;
                try { client = running.AcceptTcpClient(); }
                catch (Exception) { return; }
                ThreadPool.QueueUserWorkItem(_ => Serve(client));
            }
        }

        void Serve(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    stream.ReadTimeout = 10000;
                    var recorded = Read(stream);
                    if (recorded == null) return;
                    Reply reply;
                    lock (gate)
                    {
                        recorded.ReceivedMs = NowMs;
                        requests.Add(recorded);
                        reply = Choose(recorded);
                    }
                    if (reply.DelayMs > 0) Thread.Sleep(reply.DelayMs);
                    recorded.AnsweredMs = NowMs;
                    if (reply.Drop)
                    {
                        client.Client.LingerState = new LingerOption(true, 0);
                        return;
                    }
                    var body = Encoding.UTF8.GetBytes(reply.Body ?? "");
                    var head = new StringBuilder()
                        .Append("HTTP/1.1 ").Append(reply.Status).Append(" Scripted\r\n")
                        .Append("Content-Type: application/json\r\n")
                        .Append("Content-Length: ").Append(body.Length).Append("\r\n")
                        .Append("Connection: close\r\n");
                    if (reply.RetryAfter != null) head.Append("Retry-After: ").Append(reply.RetryAfter).Append("\r\n");
                    var headBytes = Encoding.ASCII.GetBytes(head.Append("\r\n").ToString());
                    stream.Write(headBytes, 0, headBytes.Length);
                    stream.Write(body, 0, body.Length);
                    stream.Flush();
                }
                catch (Exception) { }
            }
        }

        static Recorded Read(NetworkStream stream)
        {
            var head = new List<byte>();
            while (head.Count < 4 || head[head.Count - 4] != '\r' || head[head.Count - 3] != '\n' || head[head.Count - 2] != '\r' || head[head.Count - 1] != '\n')
            {
                var next = stream.ReadByte();
                if (next < 0) return null;
                head.Add((byte)next);
            }
            var lines = Encoding.ASCII.GetString(head.ToArray()).Split(new[] { "\r\n" }, StringSplitOptions.RemoveEmptyEntries);
            var start = lines[0].Split(' ');
            var recorded = new Recorded
            {
                Method = start[0],
                Path = start[1].Split('?')[0],
                Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            };
            foreach (var line in lines.Skip(1))
            {
                var colon = line.IndexOf(':');
                if (colon > 0) recorded.Headers[line.Substring(0, colon).Trim()] = line.Substring(colon + 1).Trim();
            }
            if (string.Equals(recorded.Header("Expect"), "100-continue", StringComparison.OrdinalIgnoreCase))
            {
                var proceed = Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n");
                stream.Write(proceed, 0, proceed.Length);
            }
            int.TryParse(recorded.Header("Content-Length"), out var length);
            var body = new byte[length];
            for (var read = 0; read < length;)
            {
                var got = stream.Read(body, read, length - read);
                if (got <= 0) return null;
                read += got;
            }
            recorded.Body = Encoding.UTF8.GetString(body);
            return recorded;
        }

        Reply Choose(Recorded recorded)
        {
            var route = recorded.Method + " " + recorded.Path;
            if (scripts.TryGetValue(route, out var queue) && queue.Count > 0) return queue.Dequeue()(recorded);
            if (always.TryGetValue(route, out var reply)) return reply(recorded);
            return Reply.Error(404, "not_found");
        }

        static int FreePort()
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            return port;
        }
    }
}
