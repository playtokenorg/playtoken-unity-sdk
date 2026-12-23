using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

namespace PlayTokenSdk
{
    /// <summary>The PlayToken SDK. Call <see cref="Init"/> once, then <see cref="Track"/> the events you choose.</summary>
    /// <remarks>
    /// No call throws into your game and no returned task faults. Failures come back as error codes, in the
    /// <c>Error</c> property of a result or as the result of <see cref="Flush"/>. Turn on
    /// <see cref="PlayTokenOptions.Debug"/> to see why a call did nothing.
    /// </remarks>
    public static class PlayToken
    {
        const string NotStarted = "not_started", InternalError = "internal_error";
        static PlayTokenClient client;
        static GameObject clientHost;
        static bool enabled = true, debug, warnedAboutSharedOrigin, startedAutomatically;

        /// <summary>The version of this SDK. It is sent in the <c>PlayToken-Client</c> header.</summary>
        public static string SdkVersion => PlayTokenClient.Version;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { client = null; clientHost = null; enabled = true; debug = false; warnedAboutSharedOrigin = false; startedAutomatically = false; }

        /// <summary>Starts the SDK. Call it once, on the main thread, in Play Mode or a player.</summary>
        /// <param name="apiKey">Your publishable key, such as <c>pt_pk_test_...</c>. Printable ASCII only.</param>
        /// <param name="options">The settings. <see cref="PlayTokenOptions.ApiUrl"/> is required.</param>
        /// <remarks>
        /// Bad input does nothing, and you can then call <c>Init</c> again. After a successful call, later calls are ignored.
        /// The one exception is a release player that PlayToken started on its own: your first successful call replaces
        /// that start, drops the events it queued and runs with your key and options.
        /// <c>Init</c> sends again the events an earlier run saved when the app was paused or quit, and creates a guest
        /// player if none is stored on the device, in local legacy mode.
        /// </remarks>
        public static void Init(string apiKey, PlayTokenOptions options) => Start(apiKey, options, false);

        internal static bool StartAutomatically(string apiKey, PlayTokenOptions options)
        {
            Start(apiKey, options, true);
            return client != null && startedAutomatically;
        }

        static void Start(string apiKey, PlayTokenOptions options, bool automatically)
        {
            try
            {
                if (client != null && (automatically || !startedAutomatically)) return;
                if (string.IsNullOrEmpty(apiKey))
                {
                    Debug.LogWarning("[PlayToken] No publishable key is set, so PlayToken did not start. Connect in Window > PlayToken or pass your key to Init.");
                    return;
                }
                debug = options != null && options.Debug;
                if (!Application.isPlaying)
                {
                    Report("Init works only in Play Mode or a player");
                    return;
                }
                var host = new GameObject("PlayToken");
                UnityEngine.Object.DontDestroyOnLoad(host);
                var runner = host.AddComponent<PlayTokenRunner>();
                var url = Application.platform == RuntimePlatform.WebGLPlayer ? Application.absoluteURL : null;
                var created = runner.Core = PlayTokenClient.Create(apiKey, options, runner, url);
                if (created == null)
                {
                    Report("Init needs a printable API key, options and an http or https ApiUrl");
                    UnityEngine.Object.Destroy(host);
                    return;
                }
                if (client != null)
                {
                    Report("Init replaced the automatic start");
                    client.Stop();
                    UnityEngine.Object.Destroy(clientHost);
                }
                client = created;
                clientHost = host;
                startedAutomatically = automatically;
                if (client.SharedOrigin && !warnedAboutSharedOrigin)
                {
                    warnedAboutSharedOrigin = true;
                    Debug.LogWarning("[PlayToken] On this shared origin, guest progress lasts only for this page. Link a PlayToken account or email to keep it.");
                }
                client.Enabled = enabled;
                Observe(client.Start());
            }
            catch (Exception e) { Report(e.Message); }
        }

        /// <summary>The player ID scoped to this game, or null until a player session exists.</summary>
        public static string PlayerId
        {
            get
            {
                try { return client?.PlayerId; }
                catch (Exception e) { Report(e.Message); return null; }
            }
        }

        /// <summary>True when shared-origin mode keeps sessions and events in memory.</summary>
        public static bool SharedOrigin => client?.SharedOrigin == true;

        /// <summary>The number of events held that the server has not answered yet, counting the batch being sent. 0 before <see cref="Init"/>.</summary>
        public static int Queued
        {
            get
            {
                try { return client?.Queued ?? 0; }
                catch (Exception e) { Report(e.Message); return 0; }
            }
        }

        /// <summary>Counts of what the server did with this run's events. All zero before <see cref="Init"/>.</summary>
        public static PlayTokenStats Stats
        {
            get
            {
                try { return client?.Stats ?? new PlayTokenStats(); }
                catch (Exception e) { Report(e.Message); return new PlayTokenStats(); }
            }
        }

        /// <summary>Queues one event. Safe to call from any thread.</summary>
        /// <param name="eventName">1 to 100 characters. The server accepts letters, digits and <c>_ . : -</c>.</param>
        /// <param name="properties">Optional flat key-value pairs. Values should be strings, numbers, booleans or null; anything else is sent as a string. At most 8192 bytes of JSON.</param>
        /// <returns>The event id, a UUIDv7 that never changes, or null when the event was not queued.</returns>
        public static string Track(string eventName, IDictionary<string, object> properties = null)
        {
            try { return client?.Track(eventName, properties); }
            catch (Exception e) { Report(e.Message); return null; }
        }

        /// <summary>Turns sending on or off. The default is on. You can call it before <see cref="Init"/>.</summary>
        /// <param name="enabled">False drops every queued event, including any saved by an earlier run, and ignores later <see cref="Track"/> calls.</param>
        public static void SetEnabled(bool enabled)
        {
            try { PlayToken.enabled = enabled; if (client != null) client.Enabled = enabled; }
            catch (Exception e) { Report(e.Message); }
        }

        /// <summary>Sends the queued events now. Call it from the main thread. You can ignore the result.</summary>
        /// <returns>Null when everything queued was sent, otherwise an error code such as <c>network_error</c> or <c>disabled</c>.</returns>
        public static Task<string> Flush()
        {
            try
            {
                if (client == null) return Task.FromResult(NotStarted);
                var flushing = client.Flush();
                Observe(flushing);
                return flushing;
            }
            catch (Exception e) { Report(e.Message); return Task.FromResult(InternalError); }
        }

        /// <summary>Reads the player's rewards. Makes one attempt and never retries.</summary>
        public static Task<PlayTokenRewards> GetRewards() => Ask(c => c.Rewards(), code => new PlayTokenRewards { Error = code });

        /// <summary>Gets a one-time link that opens the player portal signed in as this player.</summary>
        public static Task<PlayTokenPortalLink> GetPortalLink() => Ask(c => c.PortalLink(), code => new PlayTokenPortalLink { Error = code });

        /// <summary>Gets the linked player's access token. Your own game server passes it to <c>POST /v1/server/players/verify</c> to learn which player is signed in.</summary>
        /// <remarks>Each call checks the session with PlayToken and replaces an expired token first, so ask again each time your server needs one. Send the token only to your own server over HTTPS and never log it.</remarks>
        public static Task<PlayTokenAccessToken> GetAccessToken() => Ask(c => c.AccessToken(), code => new PlayTokenAccessToken { Error = code });

        /// <summary>Buys a catalog item using its exact price. Prefer <see cref="BuyItem"/> for new integrations.</summary>
        /// <param name="amount">The current catalog price, in base units.</param>
        /// <param name="reason">The catalog SKU, such as <c>shop.sword</c>.</param>
        /// <param name="idempotencyKey">A key unique to this purchase, such as your order id. Must not be empty.</param>
        public static Task<PlayTokenSpend> SpendPoints(string amount, string reason, string idempotencyKey) =>
            Ask(c => c.SpendPoints(amount, reason, idempotencyKey), code => new PlayTokenSpend { Error = code });

        /// <summary>Lists the available points catalog items for this game environment.</summary>
        public static Task<PlayTokenItemList<PlayTokenCatalogItem>> GetCatalog() =>
            Ask(c => c.Catalog(), code => new PlayTokenItemList<PlayTokenCatalogItem> { Error = code });

        /// <summary>Lists the player's purchases grouped by SKU in this game environment.</summary>
        public static Task<PlayTokenItemList<PlayTokenOwnedItem>> GetItems() =>
            Ask(c => c.Items(), code => new PlayTokenItemList<PlayTokenOwnedItem> { Error = code });

        /// <summary>Buys a catalog item at its server-set price. Reuse the idempotency key when retrying the purchase.</summary>
        public static Task<PlayTokenPurchase> BuyItem(string itemId, string idempotencyKey) =>
            Ask(c => c.BuyItem(itemId, idempotencyKey), code => new PlayTokenPurchase { Error = code });

        /// <summary>Gets a portal link and opens it with <c>Application.OpenURL</c>. Call it from the main thread.</summary>
        /// <remarks>On WebGL a popup blocker may stop it, because the link opens after a network round trip. Call <see cref="GetPortalLink"/> early and open the URL from your own click handler instead.</remarks>
        public static void OpenPortal()
        {
            try { Open(GetPortalLink()); }
            catch (Exception e) { Report(e.Message); }
        }

        internal static void Release(PlayTokenClient released)
        {
            if (!ReferenceEquals(client, released)) return;
            client = null;
            clientHost = null;
            startedAutomatically = false;
        }

        /// <summary>Creates an approval request for the game to display where it chooses.</summary>
        public static Task<PlayTokenSignIn> BeginSignIn() => Ask(c => c.BeginSignIn(), code => new PlayTokenSignIn { Error = code });

        /// <summary>Checks for approval once. Null means the player received a game session.</summary>
        public static Task<string> CompleteSignIn() => Ask(c => c.CompleteSignIn(), code => code);

        /// <summary>Clears the current earning session and asks the server to revoke it.</summary>
        public static Task<string> SignOut() => Ask(c => c.SignOut(), code => code);

        /// <summary>Pairs this capture-mode instance with the creator's code.</summary>
        public static Task<string> StartTestCapture(string code) => Ask(c => c.StartTestCapture(code), error => error);

        /// <summary>Clears the capture credential and discards unsent capture events on this client.</summary>
        public static void StopTestCapture() { try { client?.StopTestCapture(); } catch (Exception e) { Report(e.Message); } }

        internal static void Report(string message) { if (debug) Debug.Log("[PlayToken] " + message); }

        static Task<T> Ask<T>(Func<PlayTokenClient, Task<T>> ask, Func<string, T> failed)
        {
            try { return client != null ? ask(client) : Task.FromResult(failed(NotStarted)); }
            catch (Exception e) { Report(e.Message); return Task.FromResult(failed(InternalError)); }
        }

        static async void Open(Task<PlayTokenPortalLink> linking)
        {
            try
            {
                var link = await linking;
                if (link.Error == null) Application.OpenURL(link.Url);
                else Report("portal link failed: " + link.Error);
            }
            catch (Exception e) { Report(e.Message); }
        }

        static async void Observe(Task<string> outcome)
        {
            try { if (await outcome is string code) Report("failed: " + code); }
            catch (Exception e) { Report(e.Message); }
        }
    }
}
