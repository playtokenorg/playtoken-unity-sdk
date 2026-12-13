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

        [TestCase(null)]
        [TestCase("")]
        public void AnEmptyNameIsIgnored(string name)
        {
            var h = Harness.Started();

            Assert.That(h.Client.Track(name), Is.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("ignored an event with an empty or too long name"));
        }

        [Test]
        public void ANameOfOneHundredCharactersIsQueuedAndOneMoreIsIgnored()
        {
            var h = Harness.Started();

            Assert.That(h.Client.Track(new string('n', 100)), Is.Not.Null);
            Assert.That(h.Client.Track(new string('n', 101)), Is.Null);
            Assert.That(h.Client.Track("x"), Is.Not.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(2));
        }

        [Test]
        public void OtherNameRulesAreLeftToTheServer()
        {
            var h = Harness.Started();

            Assert.That(h.Client.Track("bad name!"), Is.Not.Null);
            Assert.That((string)SentEvent(h)["name"], Is.EqualTo("bad name!"));
        }

        [Test]
        public void PropertiesOfExactly8192BytesAreKeptAndOneByteMoreIsDropped()
        {
            var h = Harness.Started();
            var fits = new Dictionary<string, object> { ["p"] = new string('v', 8192 - 8) };
            var over = new Dictionary<string, object> { ["p"] = new string('v', 8192 - 7) };

            Assert.That(h.Client.Track("over", over), Is.Null);
            Assert.That(h.Client.Track("fits", fits), Is.Not.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(1));
            Assert.That(((string)SentEvent(h)["properties"]["p"]).Length, Is.EqualTo(8184));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("dropped an event whose properties could not be written or are over 8192 bytes"));
        }

        [Test]
        public void ThePropertiesLimitCountsUtf8BytesNotCharacters()
        {
            var h = Harness.Started();

            Assert.That(h.Client.Track("over", new Dictionary<string, object> { ["p"] = new string('é', 4093) }), Is.Null);
            Assert.That(h.Client.Track("fits", new Dictionary<string, object> { ["p"] = new string('é', 4092) }), Is.Not.Null);
            Assert.That((string)SentEvent(h)["properties"]["p"], Is.EqualTo(new string('é', 4092)));
        }

        [Test]
        public void EscapingCountsTowardsTheLimit()
        {
            var h = Harness.Started();

            Assert.That(h.Client.Track("over", new Dictionary<string, object> { ["p"] = new string('"', 4093) }), Is.Null);
            Assert.That(h.Client.Track("fits", new Dictionary<string, object> { ["p"] = new string('"', 4092) }), Is.Not.Null);
        }

        [Test]
        public void NaNAndInfinityBecomeNull()
        {
            var h = Harness.Started();
            h.Client.Track("n", new Dictionary<string, object>
            {
                ["dn"] = double.NaN, ["dp"] = double.PositiveInfinity, ["dm"] = double.NegativeInfinity,
                ["fn"] = float.NaN, ["fp"] = float.PositiveInfinity, ["fm"] = float.NegativeInfinity,
            });

            var text = SentEventText(h);
            Assert.That(text, Does.EndWith("\"properties\":{\"dn\":null,\"dp\":null,\"dm\":null,\"fn\":null,\"fp\":null,\"fm\":null}}"));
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
            });

            var text = SentEventText(h);
            Assert.That(text, Does.EndWith("\"properties\":{\"i\":3,\"l\":-9223372036854775808,\"ul\":18446744073709551615,\"sb\":-5,\"b\":255," +
                "\"s\":-300,\"us\":65535,\"ui\":4294967295,\"f\":0.1,\"d\":0.1,\"big\":1E+300,\"m\":1.25," +
                "\"mmin\":-79228162514264337593543950335,\"mtiny\":-0.0000000000000000000000000001," +
                "\"t\":true,\"no\":false,\"null\":null,\"str\":\"text\"}}"));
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
                    ["date"] = new DateTime(2026, 12, 11, 13, 0, 0, DateTimeKind.Utc), ["char"] = 'x', ["enum"] = DayOfWeek.Monday,
                    ["guid"] = Guid.Parse("0193b1c2-0000-7000-8000-000000000001"), ["custom"] = new Custom(), ["list"] = new List<int> { 1 },
                    ["double"] = 1.5,
                });
            }
            finally { CultureInfo.CurrentCulture = previous; }

            var properties = SentEvent(h)["properties"];
            Assert.That((string)properties["date"], Is.EqualTo("12/11/2026 13:00:00"));
            Assert.That((string)properties["char"], Is.EqualTo("x"));
            Assert.That((string)properties["enum"], Is.EqualTo("Monday"));
            Assert.That((string)properties["guid"], Is.EqualTo("0193b1c2-0000-7000-8000-000000000001"));
            Assert.That((string)properties["custom"], Is.EqualTo("custom-value"));
            Assert.That((string)properties["list"], Does.StartWith("System.Collections.Generic.List"));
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
        public void EmptyOrNullPropertiesAreLeftOut()
        {
            var h = Harness.Started();
            h.Client.Track("none");
            h.Client.Track("empty", new Dictionary<string, object>());
            h.Run(h.Client.Flush());

            foreach (var item in h.Events.Single().Events)
                Assert.That(item.AsObject().ContainsKey("properties"), Is.False);
        }

        [Test]
        public void PropertiesThatCannotBeWrittenDropTheEventWithoutThrowing()
        {
            var h = Harness.Started();

            Assert.That(h.Client.Track("bad", new Dictionary<string, object> { ["v"] = new Unprintable() }), Is.Null);
            Assert.That(h.Client.Track("bad", new PairDictionary { ThrowOnEnumerate = true }.With("a", 1)), Is.Null);
            Assert.That(h.Client.Queued, Is.EqualTo(0));
            Assert.That(h.Client.Track("good", new Dictionary<string, object> { ["v"] = 1 }), Is.Not.Null);
            var sent = SentEvent(h);
            Assert.That((string)sent["name"], Is.EqualTo("good"));
            Assert.That(sent["properties"].ToJsonString(), Is.EqualTo("{\"v\":1}"));
            Assert.That(h.Events.Single().EventCount, Is.EqualTo(1));
        }

        [Test]
        public void AHugeDroppedEventDoesNotLeakIntoTheNextOne()
        {
            var h = Harness.Started();

            Assert.That(h.Client.Track("huge", new Dictionary<string, object> { ["p"] = new string('h', 100000) }), Is.Null);
            Assert.That(h.Client.Track("small", new Dictionary<string, object> { ["p"] = "s" }), Is.Not.Null);
            Assert.That(h.Client.Track("small2"), Is.Not.Null);
            h.Run(h.Client.Flush());

            var body = h.Events.Single().Body;
            Assert.That(body, Does.Not.Contain("hhh"));
            Assert.That(h.Events.Single().EventNames, Is.EqualTo(new[] { "small", "small2" }));
        }

        [Test]
        public void IdsAreUuidV7WithTheTrackTimeAndSortByTime()
        {
            var h = Harness.Started(o => o.FlushAt = 50);
            var before = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var ids = h.Track(200);
            var after = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            h.Run(h.Client.Flush());

            Assert.That(ids, Is.Unique);
            foreach (var id in ids) Assert.That(id, Does.Match(UuidV7Pattern));
            var times = ids.Select(id => long.Parse(id.Replace("-", "").Substring(0, 12), NumberStyles.HexNumber)).ToList();
            Assert.That(times.Min(), Is.GreaterThanOrEqualTo(before));
            Assert.That(times.Max(), Is.LessThanOrEqualTo(after));
            Assert.That(times, Is.Ordered);
            Assert.That(ids.Select(id => id.Substring(0, 13)), Is.Ordered.Using((IComparer<string>)StringComparer.Ordinal));
            Assert.That(ids.Select(id => id[19]).Distinct().Count(), Is.GreaterThan(1));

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

        [Test]
        public void TrackReturnsTheIdOfTheQueuedEvent()
        {
            var h = Harness.Started();
            var id = h.Client.Track("a");

            Assert.That((string)SentEvent(h)["id"], Is.EqualTo(id));
        }
    }
}
