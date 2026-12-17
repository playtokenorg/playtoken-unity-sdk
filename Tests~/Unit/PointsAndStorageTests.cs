using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using PlayTokenSdk;

namespace PlayTokenUnitTests
{
    public class PointsAndStorageTests
    {
        const string Catalog = "/v1/sdk/points/items";
        const string Owned = "/v1/sdk/players/me/items";
        const string Purchases = "/v1/sdk/points/purchases";

        [Test]
        public void ReadsCatalogAndOwnedItemsOverTheSession()
        {
            var h = Harness.Started();
            h.Platform.Reply(Catalog, Answer.Of(200, "[{\"sku\":\"shop.sword\",\"name\":\"Sword\",\"price\":\"4\"}]"));
            h.Platform.Reply(Owned, Answer.Of(200, "[{\"sku\":\"shop.sword\",\"count\":2}]"));
            var catalog = h.Run(h.Client.Catalog());
            var owned = h.Run(h.Client.Items());

            Assert.That(catalog.Error, Is.Null);
            Assert.That(owned.Error, Is.Null);
            var item = catalog.Items.Single();
            Assert.That(item.Sku, Is.EqualTo("shop.sword"));
            Assert.That(item.Name, Is.EqualTo("Sword"));
            Assert.That(item.Price, Is.EqualTo("4"));
            Assert.That(owned.Items.Single().Sku, Is.EqualTo(item.Sku));
            Assert.That(owned.Items.Single().Count, Is.EqualTo(2));
            Assert.That(h.Platform.RequestsTo(Catalog).Single().Method, Is.EqualTo("GET"));
            Assert.That(h.Platform.RequestsTo(Owned).Single().Header("Authorization"), Is.EqualTo("Bearer at-1"));
        }

        [Test]
        public void ListsReturnErrorsAndRejectMalformedAnswers()
        {
            var h = Harness.Started();
            h.Platform.Reply(Catalog, Answer.Of(200, "{}"), Answer.Of(200, "[]"));
            h.Platform.Reply(Owned, Answer.Code(403, "forbidden"));

            Assert.That(h.Run(h.Client.Catalog()).Error, Is.EqualTo("invalid_answer"));
            Assert.That(h.Run(h.Client.Catalog()).Items, Is.Empty);
            Assert.That(h.Run(h.Client.Items()).Error, Is.EqualTo("forbidden"));
        }

        [Test]
        public void BuyUsesSkuAndIdempotencyKeyAndReturnsTheRecordedPurchase()
        {
            var h = Harness.Started();
            h.Platform.Reply(Purchases,
                Answer.Of(200, "{\"balance\":\"6\",\"debitId\":42,\"purchaseId\":\"purchase\",\"itemId\":\"shop.sword\",\"price\":\"4\",\"duplicate\":false}"),
                Answer.Of(200, "{\"balance\":\"6\",\"debitId\":42,\"purchaseId\":\"purchase\",\"itemId\":\"shop.sword\",\"price\":\"4\",\"duplicate\":true}"),
                Answer.Code(409, "item_limit_reached"),
                Answer.Of(200, "{}"));

            var first = h.Run(h.Client.BuyItem("shop.sword", "order"));
            var retry = h.Run(h.Client.BuyItem("shop.sword", "order"));
            Assert.That(first.Error, Is.Null);
            Assert.That(first.PurchaseId, Is.EqualTo("purchase"));
            Assert.That(first.ItemId, Is.EqualTo("shop.sword"));
            Assert.That(first.Price, Is.EqualTo("4"));
            Assert.That(first.DebitId, Is.EqualTo(42));
            Assert.That(first.Balance, Is.EqualTo("6"));
            Assert.That(first.Duplicate, Is.False);
            Assert.That(retry.Duplicate, Is.True);
            Assert.That(retry.PurchaseId, Is.EqualTo(first.PurchaseId));
            Assert.That(h.Run(h.Client.BuyItem("shop.sword", "another")).Error, Is.EqualTo("item_limit_reached"));
            Assert.That(h.Run(h.Client.BuyItem("shop.sword", "incomplete")).Error, Is.EqualTo("invalid_answer"));
            Assert.That(h.Run(h.Client.BuyItem("", "order")).Error, Is.EqualTo("invalid_input"));
            Assert.That(h.Run(h.Client.BuyItem("shop.sword", null)).Error, Is.EqualTo("invalid_input"));

            var requests = h.Platform.RequestsTo(Purchases);
            Assert.That(requests.Count, Is.EqualTo(4));
            Assert.That(requests.Take(2).Select(r => r.Json.ToJsonString()), Is.All.EqualTo("{\"itemId\":\"shop.sword\",\"idempotencyKey\":\"order\"}"));
        }

        [TestCase(null, false)]
        [TestCase("https://itch.zone/game", true)]
        [TestCase("https://HTML-CLASSIC.ITCH.ZONE.:443/html/1", true)]
        [TestCase("https://asset.hwcdn.net", true)]
        [TestCase("https://alice.itch.io", true)]
        [TestCase("https://ungrounded.net", true)]
        [TestCase("https://www.newgrounds.com", true)]
        [TestCase("https://gamejolt.net", true)]
        [TestCase("https://gamejolt.com", true)]
        [TestCase("https://fakeitch.zone", false)]
        [TestCase("https://itch.zone.example.test/", false)]
        [TestCase("file:///itch.zone/game", false)]
        public void DetectsExactSuffixesAndTheirSubdomains(string url, bool expected)
        {
            Assert.That(PlayTokenClient.IsSharedOrigin(url), Is.EqualTo(expected));
        }

        [TestCase(null, "https://example.test", false)]
        [TestCase(null, "https://html-classic.itch.zone/html/1", true)]
        [TestCase(true, "https://example.test", true)]
        [TestCase(false, "https://html-classic.itch.zone/html/1", false)]
        public void SharedOriginKeepsSessionsAndEventsInMemory(bool? setting, string url, bool shared)
        {
            var platform = new ScriptedPlatform();
            var options = new PlayTokenOptions { ApiUrl = ScriptedPlatform.ApiUrl, Mode = PlayTokenMode.Legacy, SharedOrigin = setting, FlushIntervalMs = Harness.LongInterval };
            var client = PlayTokenClient.Create(Harness.Key, options, platform, url);
            Assert.That(client.SharedOrigin, Is.EqualTo(shared));
            Assert.That(client.Start().GetAwaiter().GetResult(), Is.Null);
            Assert.That(client.PlayerId, Is.Not.Null.And.Not.Empty);
            Assert.That(client.Track("target.hit"), Is.Not.Null);
            client.Persist();
            Assert.That(client.Queued, Is.EqualTo(1));
            Assert.That(platform.Store.ContainsKey(Harness.SessionKey), Is.EqualTo(!shared));
            Assert.That(platform.Store.ContainsKey(Harness.QueueKey), Is.EqualTo(!shared));
            client.Stop();
        }

        [TestCase(PlayTokenMode.Legacy, "guest")]
        [TestCase(PlayTokenMode.Linked, "linked")]
        public void SharedOriginMovesStoredSessionsAndQueuesIntoMemory(PlayTokenMode mode, string player)
        {
            const string generation = "saved-consent";
            const string eventId = "saved-event";
            var platform = new ScriptedPlatform();
            var savedEvents = Json.Strings(new List<string> { Json.Object("id", eventId, "name", "target.hit") }, 1024);
            platform.Store[Harness.SessionKey] = Json.Object("playerId", "guest", "accessToken", "guest-at", "refreshToken", "guest-rt");
            platform.Store[Harness.LinkedSessionKey] = Json.Object("playerId", "linked", "accessToken", "linked-at", "refreshToken", "linked-rt");
            platform.Store[Harness.QueueKey] = savedEvents;
            platform.Store[Harness.QueueKey + ".consent"] = generation;
            platform.Store[Harness.QueueKey + ".verified.linked"] = "{\"generation\":\"saved-consent\",\"events\":" + savedEvents + "}";

            var h = Harness.Started(options => { options.Mode = mode; options.SharedOrigin = true; }, platform);
            Assert.That(h.Client.PlayerId, Is.EqualTo(player));
            Assert.That(h.Client.Queued, Is.EqualTo(1));
            Assert.That(platform.Store, Is.Empty);

            Assert.That(h.Run(h.Client.Flush()), Is.Null);
            Assert.That(h.SentIds, Is.EqualTo(new[] { eventId }));
            Assert.That(h.Events.Single().Header("Authorization"), Is.EqualTo("Bearer " + player + "-at"));
            h.Client.Persist();
            Assert.That(platform.Store, Is.Empty);
            h.Client.Stop();
        }

        [Test]
        public void SharedOriginStartsAFreshGuestWhenStoredDataCannotBeRead()
        {
            var platform = new ScriptedPlatform();
            platform.Store[Harness.SessionKey] = Json.Object("playerId", "guest", "accessToken", "guest-at", "refreshToken", "guest-rt");
            platform.ThrowOnLoad = true;
            var h = new Harness(options => options.SharedOrigin = true, platform);

            Assert.That(h.Run(h.Client.Start()), Is.Null);
            Assert.That(h.Platform.Requests.Select(r => r.Path), Is.EqualTo(new[] { Paths.Guest }));
            Assert.That(h.Client.PlayerId, Is.Not.EqualTo("guest"));
            Assert.That(h.Platform.Logs, Has.Some.EqualTo("could not move stored data into memory: load"));
            h.Client.Stop();
        }
    }
}
