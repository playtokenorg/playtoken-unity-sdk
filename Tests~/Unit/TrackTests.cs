using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;

namespace PlayTokenUnitTests
{
    public class TrackTests
    {
        const string UuidV7Pattern = "^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$";

        static JsonObject SentEvent(Harness h)
        {
            h.Run(h.Client.Flush());
            return h.Events.Last().Events.Last().AsObject();
        }

        static string SentEventText(Harness h)
        {
            h.Run(h.Client.Flush());
            var body = h.Events.Last().Body;
            return body.Substring("{\"events\":[".Length, body.Length - "{\"events\":[".Length - 2);
        }

        [Test]
        public void TrackChecksOnlyTheNameLengthBeforeSending()
        {
            var h = Harness.Started();
            var longest = new string('n', 100);

            Assert.That(h.Client.Track(null), Is.Null);
            Assert.That(h.Client.Track(""), Is.Null);
            Assert.That(h.Client.Track(longest + "n"), Is.Null);
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("ignored an event with an empty or too long name"));
            h.Client.Track("x", new Dictionary<string, object>());
            h.Client.Track(longest);
            h.Client.Track("bad name!");
            h.Run(h.Client.Flush());

            Assert.That(h.Events.Single().Events[0].AsObject().ContainsKey("properties"), Is.False);
            Assert.That(h.Events.Single().EventNames, Is.EqualTo(new[] { "x", longest, "bad name!" }));
        }

        [Test]
        public void PropertiesAreLimitedTo8192Utf8BytesAfterEscaping()
        {
            var h = Harness.Started();
            var value = new string('é', 4091) + '"';
            var fits = new Dictionary<string, object> { ["p"] = value };
            var over = new Dictionary<string, object> { ["p"] = value + "v" };

            Assert.That(h.Client.Track("huge", new Dictionary<string, object> { ["p"] = new string('h', 20000) }), Is.Null);
            Assert.That(h.Client.Track("over", over), Is.Null);
            Assert.That(h.Client.Track("fits", fits), Is.Not.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(1));
            Assert.That((string)SentEvent(h)["properties"]["p"], Is.EqualTo(value));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("dropped an event whose properties could not be written or are over 8192 bytes"));
        }

        [Test]
        public void QuotesBackslashesAndControlCharactersAreEscaped()
        {
            var h = Harness.Started();
            var tricky = "q\"b\\s/\n\r\t\b\f\u0000\u0001\u001f\u007f é😀\u2028";
            h.Client.Track("na\"me\\", new Dictionary<string, object> { ["k\"\\\n"] = tricky });

            var text = SentEventText(h);
            Assert.That(text, Does.Contain("\"name\":\"na\\\"me\\\\\""));
            Assert.That(text, Does.Contain("\"k\\\"\\\\\\u000a\":"));
            Assert.That(text, Does.Contain("q\\\"b\\\\s/\\u000a\\u000d\\u0009\\u0008\\u000c\\u0000\\u0001\\u001f\u007f é😀\u2028"));
            var parsed = JsonNode.Parse(text);
            Assert.That((string)parsed["name"], Is.EqualTo("na\"me\\"));
            Assert.That((string)parsed["properties"]["k\"\\\n"], Is.EqualTo(tricky));
        }

        [Test]
        public void NumbersBooleansAndNullKeepTheirJsonType()
        {
            var h = Harness.Started();
            h.Client.Track("n", new Dictionary<string, object>
            {
                ["i"] = 3, ["l"] = long.MinValue, ["ul"] = ulong.MaxValue, ["sb"] = (sbyte)-5, ["b"] = (byte)255,
                ["s"] = (short)-300, ["us"] = (ushort)65535, ["ui"] = uint.MaxValue, ["f"] = 0.1f, ["d"] = 0.1,
                ["big"] = 1e300, ["m"] = 1.25m, ["mmin"] = decimal.MinValue, ["mtiny"] = -0.0000000000000000000000000001m,
                ["t"] = true, ["no"] = false, ["null"] = null, ["str"] = "text",
                ["dn"] = double.NaN, ["di"] = double.PositiveInfinity, ["fn"] = float.NaN, ["fi"] = float.NegativeInfinity,
            });

            var text = SentEventText(h);
            Assert.That(text, Does.EndWith("\"properties\":{\"i\":3,\"l\":-9223372036854775808,\"ul\":18446744073709551615,\"sb\":-5,\"b\":255," +
                "\"s\":-300,\"us\":65535,\"ui\":4294967295,\"f\":0.1,\"d\":0.1,\"big\":1E+300,\"m\":1.25," +
                "\"mmin\":-79228162514264337593543950335,\"mtiny\":-0.0000000000000000000000000001," +
                "\"t\":true,\"no\":false,\"null\":null,\"str\":\"text\",\"dn\":null,\"di\":null,\"fn\":null,\"fi\":null}}"));
            Assert.That(JsonNode.Parse(text)["properties"]["big"].GetValue<double>(), Is.EqualTo(1e300));
        }

        [Test]
        public void ValuesOfOtherTypesBecomeInvariantStrings()
        {
            var h = Harness.Started();
            var previous = CultureInfo.CurrentCulture;
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            try
            {
                h.Client.Track("n", new Dictionary<string, object>
                {
                    ["date"] = new DateTime(2026, 12, 11, 13, 0, 0, DateTimeKind.Utc),
                    ["custom"] = new Custom(),
                    ["double"] = 1.5,
                });
            }
            finally { CultureInfo.CurrentCulture = previous; }

            var properties = SentEvent(h)["properties"];
            Assert.That((string)properties["date"], Is.EqualTo("12/11/2026 13:00:00"));
            Assert.That((string)properties["custom"], Is.EqualTo("custom-value"));
            Assert.That(properties["double"].GetValue<double>(), Is.EqualTo(1.5));
        }

        [Test]
        public void NullKeysAreSkipped()
        {
            var h = Harness.Started();
            h.Client.Track("mixed", new PairDictionary().With(null, 1).With("a", 2).With(null, 3));
            h.Client.Track("only-null", new PairDictionary().With(null, 1));
            h.Run(h.Client.Flush());

            var events = h.Events.Single().Events;
            Assert.That(events[0]["properties"].ToJsonString(), Is.EqualTo("{\"a\":2}"));
            Assert.That(events[1]["properties"].ToJsonString(), Is.EqualTo("{}"));
        }

        [Test]
        public void PropertiesThatCannotBeWrittenDropTheEventWithoutThrowing()
        {
            var h = Harness.Started();

            Assert.That(h.Client.Track("bad", new Dictionary<string, object> { ["v"] = new Unprintable() }), Is.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Client.Track("good", new Dictionary<string, object> { ["v"] = 1 }), Is.Not.Null);
            var sent = SentEvent(h);
            Assert.That((string)sent["name"], Is.EqualTo("good"));
            Assert.That(sent["properties"].ToJsonString(), Is.EqualTo("{\"v\":1}"));
            Assert.That(h.Events.Single().EventCount, Is.EqualTo(1));
        }

        [Test]
        public void IdsAreUuidV7WithTheTrackTimeAndSortByTime()
        {
            var h = Harness.Started(o => o.FlushAt = 50);
            var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var ids = h.Track(12);
            var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            h.Run(h.Client.Flush());

            Assert.That(ids, Is.Unique);
            foreach (var id in ids) Assert.That(id, Does.Match(UuidV7Pattern));
            var times = ids.Select(id => long.Parse(id.Replace("-", "").Substring(0, 12), NumberStyles.HexNumber)).ToList();
            Assert.That(times.Min(), Is.GreaterThanOrEqualTo(before));
            Assert.That(times.Max(), Is.LessThanOrEqualTo(after));
            Assert.That(times, Is.Ordered);

            var sent = h.Events.SelectMany(r => r.Events).ToList();
            Assert.That(sent.Select(e => (string)e["id"]), Is.EqualTo(ids));
            for (var i = 0; i < sent.Count; i++)
            {
                var timestamp = (string)sent[i]["timestamp"];
                Assert.That(timestamp, Does.Match(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z$"));
                var ms = DateTimeOffset.ParseExact(timestamp, "yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).ToUnixTimeMilliseconds();
                Assert.That(ms, Is.EqualTo(times[i]));
            }
        }
    }
}
