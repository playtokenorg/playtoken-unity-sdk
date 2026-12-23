# PlayToken SDK for Unity

This package sends gameplay events to PlayToken and lets your game read rewards, link to the player portal and spend points. Start it from your code with `PlayToken.Init` or connect the project from the editor to start it automatically in player builds. The SDK never throws into your game.

## Install

The SDK needs Unity 2021.3 or later. Package Manager adds the built-in Unity Web Request module.

### Route 1: Git URL

1. Open Window > Package Manager.
2. Click the + button and choose "Add package from git URL...".
3. Enter the URL below and click Add. You can also paste it into the `dependencies` of `Packages/manifest.json` as `"com.playtoken.sdk": "<the URL>"`.

```text
https://github.com/playtokenorg/playtoken-unity-sdk.git#v0.5.3
```

Git must be installed and on your PATH. To update, change the tag after the `#` to a version from GitHub Releases and commit the updated `Packages/manifest.json` and `Packages/packages-lock.json`.

### Route 2: Downloaded archive

1. Download `com.playtoken.sdk-<version>.tgz` from [GitHub Releases](../../releases), or unzip a copy of the package folder.
2. Open Window > Package Manager and click the + button.
3. For a `.tgz`, choose "Add package from tarball..." and pick the file. For a folder, choose "Add package from disk..." and pick `package.json` inside it.

### Route 3: Copy the folder

1. Copy the package folder (the one that holds `package.json`) into your game's `Packages/` folder.
2. Let Unity import it. Unity treats it as an embedded package.

### Try the sample

1. In Package Manager, select PlayToken SDK, open the Samples tab and click Import next to Quick start.
2. Add `PlayTokenQuickStart` to an active GameObject in a test scene. In the Inspector, enter the publishable key for your Studio Test channel and the API base URL supplied for that environment.
3. In Studio, open Events, select Test capture and start a capture on the same channel.
4. Press Play in Unity, enter the pairing code and choose Pair Test capture. Choose Complete level once. In Studio, confirm that `level_complete` appears in the capture with `level` and `stars` properties.
5. Stop the capture in Studio when finished.

The sample sends capture events for inspection. For player earning in your game, use the linked setup below.

## Quick start

```csharp
using PlayTokenSdk;
using UnityEngine;

public class PlayTokenSetup : MonoBehaviour
{
    void Start()
    {
        PlayToken.Init("pt_pk_test_example", new PlayTokenOptions
        {
            ApiUrl = "http://localhost:8080",
            Mode = PlayTokenMode.Linked,
        });
    }
}
```

Use your game's publishable key and API URL. Call `Init` once on the main thread. `Mode` defaults to `PlayTokenMode.Linked`, for earning. Set `PlayTokenMode.Capture` for test capture. `PlayTokenMode.Legacy` is the guest flow, which only a local server accepts.

### Connect a player

Call `PlayToken.BeginSignIn()` from a button your game owns. When the result's `Error` is null, display its `Code` and offer to open its `VerificationUrl` with `Application.OpenURL`. PlayToken shows the selected account and asks the player to approve. Call `PlayToken.CompleteSignIn()` at the returned `IntervalSeconds`. `authorization_pending` means the player has yet to approve. Stop on expiry or decline. A null result means `PlayToken.PlayerId` is ready and `PlayToken.Track` can queue earning events.

With persistent storage, the player stays signed in across restarts. After `Init`, show your sign-in button only when `PlayToken.PlayerId` is null. While a player is signed in, `BeginSignIn` returns `invalid_session_state`.

`PlayToken.SignOut()` revokes the game session, erases the saved session and clears unsent events, including the events saved for that player. Sign out before connecting a different account.

### Connect from the editor

Open **Window > PlayToken** and click **Connect PlayToken**. The window shows a code and opens your browser. Sign in, check that the browser shows the same code, pick or create the game and click **Approve**. Connect saves the Test publishable key and the Live publishable key, when available, in `Assets/PlayToken/Resources/PlayTokenSettings.json`. It saves a one-use capture code in `Library/PlayToken/test-capture`, outside the player build. The first Play with a fresh code starts a test capture and sends `session_start`. The window shows **Connected** when the first event arrives. The `PLAYTOKEN_API_URL` environment variable changes the API address the window uses.

### Shipping a release build

After you connect, player builds start PlayToken automatically in Linked mode when the build finds no `PlayToken.Init` calls in C# scripts. It checks `Assets/` and embedded or local packages. Release builds use the saved Live key. Development Builds use the saved Test key. The SDK calls `Track("session_start")` at startup, and Linked mode queues it if a player is signed in. If your game also calls `PlayToken.Init` in a way the build cannot see, such as from a precompiled DLL, an assembly outside `Assets/` or by reflection, your first successful call replaces the automatic start. It drops the automatic `session_start` and runs with your key and options.

If your scripts call `PlayToken.Init`, your code controls startup and supplies the key. Use the Live publishable key from **Studio > Keys** for release builds.

Release builds warn in the Console and batchmode log about missing Live keys for automatic startup, a Test key in project files or in the Live settings field, and a project with no connection or detected manual setup. If the saved Live key is missing, create or restore it in **Studio > Keys**, then open **Window > PlayToken** and click **Connect again**. Automatic startup in release builds requires the saved Live key. At runtime, a player that has no key to start with, and an `Init` call with an empty key, log the warning `[PlayToken] No ... key is set, so PlayToken did not start` even with `Debug` off.

### Capture test events

Start a capture in Studio for the build's channel. Initialize with `Mode = PlayTokenMode.Capture` and call `PlayToken.StartTestCapture(code)`. A null result means the SDK is ready to record test events using the usual `Track` and `Flush` methods. `StopTestCapture()` cancels a pending pairing and clears the local capture session. Stopping the run in Studio also revokes it at the API.

With persistent storage, Linked mode saves the player's session to `PlayerPrefs` when the player signs in and each time the SDK refreshes it. The next `Init` restores that player with no new approval, together with the events saved for them, which go out with the next send. Linked mode saves queued events on pause, focus loss and quit. `SignOut` and a session refresh that the server refuses with 401 erase the saved session. While no player is signed in, `Track` returns null and queues nothing, and with `Debug` on it logs `dropped an event because no linked player is signed in`.

Capture credentials and capture queues stay in memory. Pair a new capture when the game restarts.

### Reading rewards and spending points

```csharp
async void BuySword()
{
    var rewards = await PlayToken.GetRewards();
    if (rewards.Error != null) return;
    Debug.Log("Points: " + rewards.Points);
    var spent = await PlayToken.BuyItem("shop.sword", "order-81");
    if (spent.Error == null) Debug.Log("Balance: " + spent.Balance);
    else Debug.Log("Spend failed: " + spent.Error);
}
```

### Tell your game server who is playing

This applies only to a game with its own server. Never let that server trust a player ID the game sends, because a changed game can send any ID. Send an access token instead:

```csharp
async void JoinServer()
{
    var token = await PlayToken.GetAccessToken();
    if (token.Error == null) SendToMyServer(token.Token);
}
```

Your server passes it as `accessToken` to `POST /v1/server/players/verify` with its secret key and gets the player's `playerId`. Each call to `GetAccessToken` first checks the session with PlayToken and replaces an expired token. It makes one attempt, like `GetRewards`. Call it each time your server needs a token instead of keeping one. It returns `invalid_session_state` when no linked player is signed in. Whoever holds the token can act as that player in this game until it expires, so send it only to your own server over HTTPS and never log it.

### The calls

| Call | What it does |
|---|---|
| `PlayToken.Init(apiKey, options)` | Starts the SDK. It needs a publishable key made of printable ASCII characters with no spaces, and an `options` object with a valid `ApiUrl`. If either is missing or invalid, the call does nothing. In legacy fixture mode, Init restores or creates the guest. In Linked mode, Init restores the player saved by an earlier run, if there is one. |
| `PlayToken.Track(name, properties)` | Queues one event. `properties` is optional. Returns the event id, or null when the event was not queued. |
| `PlayToken.SetEnabled(bool)` | Turns sending on or off. The default is on. |
| `PlayToken.Flush()` | Starts sending the queued events now. If a flush is already running, it does not start a new one: it waits for that one, including its waits between retries, which can last up to 60 seconds each. Returns a `Task<string>`. The result is null only when everything queued was sent. If a request of this flush made the SDK stop, the result is that request's code, for example `sdk_upgrade_required`. If sending was off, or the SDK stopped for any other reason, before or during the flush, the result is `disabled`. That covers `SetEnabled(false)`, a stop caused by another call and the runner being destroyed. Otherwise it is an error code. You can ignore it. |
| `PlayToken.GetRewards()` | Returns a `Task<PlayTokenRewards>`. |
| `PlayToken.GetPortalLink()` | Returns a `Task<PlayTokenPortalLink>`, the player portal URL, or a one-time handoff link in legacy fixture mode. |
| `PlayToken.GetAccessToken()` | Returns a `Task<PlayTokenAccessToken>` for your own game server. See [Tell your game server who is playing](#tell-your-game-server-who-is-playing). |
| `PlayToken.OpenPortal()` | Gets a portal link and opens it with `Application.OpenURL`. Returns nothing. |
| `PlayToken.GetCatalog()` | Lists the current catalog in the result's `Items` property. Each item has `Sku`, `Name` and `Price`. |
| `PlayToken.GetItems()` | Lists owned items in the result's `Items` property, grouped by `Sku` with a `Count`. |
| `PlayToken.BuyItem(itemId, idempotencyKey)` | Buys the catalog SKU for its current price. Reuse the same key on retry. |
| `PlayToken.SpendPoints(amount, reason, idempotencyKey)` | Deprecated in favor of `BuyItem`. Provide the catalog SKU as `reason` and its exact price as `amount`, a whole-number string in base units. |
| `PlayToken.SharedOrigin` | True when the SDK keeps sessions and events in memory for a shared host. |
| `PlayToken.PlayerId` | The player ID scoped to this game, or null until a player session exists. |
| `PlayToken.Queued` | An int: the number of events held in memory that the server has not yet answered, counting the queue and the batch being sent. 0 before `Init`. |
| `PlayToken.Stats` | A `PlayTokenStats` count of what the server did with your events. All zero before `Init`. |
| `PlayToken.SdkVersion` | The SDK version. Put it in bug reports. |

Every public type and member has XML documentation, so your IDE shows the details as you type.

Result types (read-only properties):

- `PlayTokenRewards`: `Error`, `Mode` ("points" or "token"), `Points`, `Earned`, `Pending`, `Claimable`, `Withdrawn`, `NextPayoutAt`, `PortalUrl`, `IsGuest` and `Decimals`. Amounts are strings holding whole numbers in base units. A field the server did not send stays null.
- `PlayTokenPortalLink`: `Error`, `Url` and `ExpiresAt`.
- `PlayTokenAccessToken`: `Error` and `Token`.
- `PlayTokenPurchase` has `Error`, `Balance`, `DebitId`, `PurchaseId`, `ItemId`, `Price` and `Duplicate`.
- `PlayTokenSpend`: `Error`, `Balance` and `Duplicate`. `Duplicate` is true when the idempotency key was used before.
- `PlayTokenStats`: `Accepted`, `Duplicate`, `Rejected` and `Retry`. Each counts events by the result the server gave. `Retry` counts every time the server asked for an event to be sent again.

Every result has an `Error` field. It is null on success. Check it before you use the other fields. None of these calls throws, and none of the tasks faults. These are the codes:

- `not_started`: `Init` was not called, it did nothing, or the `PlayToken` GameObject it created was destroyed since. A `Flush` already running when that object is destroyed returns `disabled`.
- `disabled`: sending is off or the SDK has stopped.
- `invalid_input`: `SpendPoints` got a bad amount or an empty key, or the capture pairing code was empty.
- `invalid_session_state`: A session action is unavailable in the current mode or while another session change is running.
- `authorization_pending`: The sign-in request is still awaiting player approval.
- `player_link_required`: This account must be linked before it can earn in this game.
- `invalid_answer`: the server answered success but left out a needed field. `invalid_session_answer` is the same problem when creating or refreshing the session.
- `network_error`: no answer came, for example offline or after the 30 second timeout.
- `http_<status>`: an error status with no code in the answer, for example `http_502`.
- `sdk_upgrade_required`: the server says this SDK version is too old.
- `internal_error`: something unexpected failed inside the SDK. The message is logged when `Debug` is on.
- The server's own codes, such as `insufficient_points`.

Catalog and purchase calls can return `unknown_item` for a missing SKU, `price_mismatch` for a legacy amount that differs from the catalog price, `item_limit_reached` for a purchase limit, `item_unavailable` for an item outside its availability, `insufficient_points` for a low balance, and `idempotency_key_used` when a key already belongs to a different spend.

`Flush` can also return `retry`, which means the server asked for events to be sent again.

Rules for `Track`:

- `name` must be 1 to 100 characters. The server accepts only letters, digits and `_ . : -`, and it rejects other names.
- Property values should be strings, numbers, booleans or null. Any other value is turned into a string. NaN and infinity become null.
- The properties of one event must fit in 8192 bytes of JSON (UTF-8). A larger event is dropped.

### PlayTokenOptions

| Field | Default | What it does |
|---|---|---|
| `ApiUrl` | none | Required. Must be an absolute `http` or `https` URL. Use `https` in production builds. A trailing slash is removed. |
| `FlushAt` | 20 | Queued events that start a send. Values are limited to 1 to 50. Also the largest batch. |
| `FlushIntervalMs` | 5000 | How long the SDK waits after an event is queued before it sends what is queued. A later Track does not restart the wait. Minimum 0. |
| `RetryBaseMs` | 1000 | Base wait between retries. Minimum 1. |
| `SharedOrigin` | null | Detects shared WebGL hosts. True forces memory storage and false enables normal storage. |
| `Debug` | false | Writes SDK messages to the Unity console. |

`PlayTokenOptions` is serializable, so you can declare `[SerializeField] PlayTokenOptions options;` in a MonoBehaviour and fill it in the Inspector, as the sample does.

## What this SDK does and does NOT do

### Data sent

Each event holds these fields and no others:

- `id`: a random UUIDv7 made when you call `Track`.
- `name`: the name you passed.
- `timestamp`: the device clock in UTC, to the millisecond.
- `properties`: the key-value pairs you passed, only if you passed any.

Events go to `POST /v1/sdk/events`, up to `FlushAt` events per request.

Three more requests exist. They are sent only when your game calls them, with the same headers and the bearer token:

- `GET /v1/sdk/players/me/rewards`, from `GetRewards` and `GetAccessToken`.
- `POST /v1/sdk/players/handoff`, from `GetPortalLink` and `OpenPortal`.
- `GET /v1/sdk/points/items` and `GET /v1/sdk/players/me/items`, from `GetCatalog` and `GetItems`.
- `POST /v1/sdk/points/purchases`, from `BuyItem`, with `itemId` and `idempotencyKey`.
- `POST /v1/sdk/points/spend`, from `SpendPoints`, with `amount`, `reason` and `idempotencyKey` in the body.

Every request carries these headers:

| Header | Value |
|---|---|
| `PlayToken-Client` | `unity/<version>; platform=<Application.platform>`, for example `unity/0.5.3; platform=WindowsPlayer` |
| `PlayToken-Request-Id` | A random ID, the same on every retry of one batch |
| `PlayToken-Attempt` | 1 on the first try, then 2, 3 and so on |
| `PlayToken-Sent-At` | The device time of this attempt, in UTC |
| `traceparent` | A random W3C trace context |
| `Content-Type` | `application/json`, on requests with a body |

Credentials:

- The API key goes in a `PlayToken-Key` header only on the request that creates a guest player.
- Event requests send `Authorization: Bearer <access token>`.
- Refreshing a session sends the refresh token in the request body.

The server answers the guest request, or in Linked mode the approved sign-in, with a player id and an access token and refresh token. The SDK keeps them for later requests.

### Data stored on the device

On a shared WebGL origin, another game can read persisted browser storage and use any session tokens it finds. The SDK detects `itch.zone`, `hwcdn.net`, `itch.io`, `ungrounded.net`, `newgrounds.com`, `gamejolt.net`, `gamejolt.com` and their subdomains using `Application.absoluteURL`. It keeps the session and queue in memory and warns once when shared-origin mode is active. Set `PlayTokenOptions.SharedOrigin` to `true` to force memory storage, `false` to use normal storage, or leave it null for detection. Prompt guests to link a PlayToken account or email before they build up a balance.

On a shared origin, the SDK moves a session saved by an earlier version into memory and deletes it from PlayerPrefs.

With persistent storage, the SDK writes the session to one `PlayerPrefs` entry, under the key `playtoken.session.<your API key>`. In Linked mode the key is `playtoken.session.linked:<your API key>`, so a game that switches modes never reads a legacy guest session as a signed-in player. Its value is JSON with `playerId`, `accessToken` and `refreshToken`. PlayerPrefs is not encrypted. After storing the session, the SDK calls `PlayerPrefs.Save`, so that a rotated refresh token survives a crash. This also writes any of your game's own PlayerPrefs changes that are not saved yet. In Linked mode, `SignOut` and a refresh the server refuses with 401 empty the entry.

When the app is paused, loses focus or quits, and events are still queued, the SDK writes them to a second entry, `playtoken.queue.<your API key>`, and calls `PlayerPrefs.Save`. Its value is a JSON array of the queued events, exactly as they would be sent. If the array would be longer than 262,144 characters, only the newest events that fit are saved. The next `Init` queues them again ahead of new events and empties the entry once they are sent. `SetEnabled(false)` empties it too.

In Linked mode the saved queue belongs to one player, under `playtoken.queue.<your API key>.verified.<player id>`. A further entry, `playtoken.queue.<your API key>.consent`, holds a random value that `SetEnabled(false)` replaces. Once it exists, each saved queue is a JSON object that holds that value and the array, and the SDK discards a saved queue whose value does not match, so a queue saved before an opt-out is never sent.

Nothing else is written to disk.

To start a fresh guest player, for example in tests, delete the PlayerPrefs key `playtoken.session.<your API key>` before `Init`. In Linked mode, call `PlayToken.SignOut()` to forget the player.

### Data never sent

The SDK code does not read or send any of these:

- Device or advertising IDs.
- Automatic events. Only the events you pass to `Track` are sent.
- Crash reports or performance data.
- Location.
- Anything else about the device, other than the Unity platform name in `PlayToken-Client`. The device clock does leave the device, in `timestamp` and `PlayToken-Sent-At`.

As with any HTTP request, the server sees the IP address of the device.

### How to disable

- To leave the SDK off, remove `Assets/PlayToken/Resources/PlayTokenSettings.json` and any calls to `Init`.
- Call `PlayToken.SetEnabled(false)`. This drops every queued event and the batch being sent, deletes any queue saved by an earlier pause or quit, ignores later `Track` calls and starts no new sends. A request already on the way still finishes. It does not create a guest player while off.
- You can call `SetEnabled(false)` before `Init`. The setting is kept and applied when `Init` runs. In Linked mode, opting out invalidates every queue saved for the same publishable key, and `Init` empties the saved queue of the player it restores. A queue saved for a player whose session is no longer saved can remain in storage until that player signs in again, when the SDK discards it before sending. Opting out does not sign the player out.
- `SetEnabled(true)` turns sending back on for new events. Dropped events do not come back.

### Failure behavior

The SDK never throws into your game. Bad input is ignored: an empty or too long name, a bad API key, a bad `ApiUrl`, or properties that cannot be written or are over 8192 bytes. A message appears in the console only if `Debug` is on.

When a send fails:

- Network error, timeout, 408 or 5xx: the SDK waits and tries again. Each request times out after 30 seconds.
- 429: the same, and the SDK also honors a `Retry-After` header given in whole seconds. It does so for event requests, and also when creating a guest player or refreshing the session.
- 401: the SDK refreshes the session and tries again. If the refresh answers 401, the SDK creates a new guest player, which has a new player id. In Linked mode it instead saves that player's unsent events, erases the saved session and leaves `PlayerId` null. The saved events go out after the same player signs in again. If the refresh is refused with any other status that is not retryable, the SDK stops sending for the rest of the run and keeps the stored session, so it tries again with the same player at the next launch. A second 401 in the same flush, after a refresh that worked, is retried with backoff and without another refresh. If another call already replaced the access token, the SDK resends with the new token and does not refresh again.
- 426: the server says this SDK version is too old. The SDK stops sending for the rest of the run and drops what is queued.
- Any other 4xx (including 413): the SDK drops that batch and does not retry it.
- If the server answers a batch event by event, events marked `rejected` are dropped and events marked `retry` are sent again. A success answer must contain one result with a known status for each sent event ID. A mismatched result set keeps the entire batch and leaves the delivery counters unchanged until the SDK receives a valid result set. For example, a Wi-Fi login page that answers 200 does not lose events. Sending again is safe because event ids never change.
- If creating the first guest player fails with a status that is not retryable (for example a wrong API key), the SDK stops sending for the rest of the run.

Retry timing:

- The first attempt of a flush goes out at once, unless the last flush ended with a `Retry-After`.
- Each retry after a failed attempt waits a random time between 0 and `RetryBaseMs` times 2 to the number of such waits so far, this one included.
- That count runs across flushes, stops growing after 16, and goes back to 0 only when a whole batch is accepted.
- The wait never exceeds 60 seconds.
- A `Retry-After` value, in whole seconds, can raise the wait, also up to 60 seconds at most.
- A `Retry-After` from the last attempt of a flush is also waited for at the start of the next flush.
- One flush makes at most 8 attempts for the current batch. After that the batch stays queued and the SDK tries again on the next timer tick or flush.

Queue and loss:

- The queue holds at most 1000 events. When it is full, the oldest event is dropped to make room.
- Events live in memory while the game runs. When the app is paused, loses focus or quits, the SDK first saves the queue to `PlayerPrefs`, then starts a flush. The next `Init` sends the saved events again with the same ids, so the server counts each one once. In Linked mode it does so for the player it restores. Events saved for a player who is no longer signed in wait until that player signs in again. If the game crashes or is killed with no pause, focus loss or quit before it, the events queued since the last save are lost.
- The SDK starts a flush when the app is paused, loses focus or quits. A send at quit is best effort, because the app may close before the request is sent. If a flush is already running, for example one waiting to retry, it is joined and not restarted, so during an outage the flush at quit may send nothing.
- Turn on `Debug` to see these events in the Unity console, with the prefix `[PlayToken]`.

Rewards, portal and spend calls:

- Each call makes one attempt. There is no automatic retry, so your game decides what to do.
- On a 401 the SDK refreshes the session once and sends the request again with the same request id and attempt 2. A second 401 is returned as the error. If another call already replaced the access token, the SDK resends with the new token and does not refresh again.
- On a 426 the SDK stops, as it does for events.
- Spending again with the same idempotency key never spends twice.

## Store privacy forms

This is a summary for the forms your studio files. It is not legal advice. The SDK collects no personal data on its own, but your studio declares what it sends.

### Apple App Privacy

Declare these in App Store Connect:

- Identifiers > User ID: the guest player id. Linked to the user, not used for tracking, purpose App Functionality.
- Usage Data > Product Interaction: the events. Linked to the user, not used for tracking. Purpose App Functionality, and Analytics if you analyze the events.
- If your events describe saved games, matchmaking or user-made content, also declare User Content > Gameplay Content.

Nothing in the SDK links data to third-party data or sells it, so the SDK itself does not count as tracking.

### Apple privacy manifest

This SDK needs no entry from your studio and ships no privacy manifest. It stores its session with `PlayerPrefs`, which uses Apple's UserDefaults. Unity's own engine manifest already declares that with reason CA92.1. Unity adds it automatically from 2021.3.35f1, 2022.3.18f1 and 2023.2.7f1. Use the latest patch release of your Unity LTS stream.

### Google Play Data safety

- Personal info > User IDs: collected, for the guest player id.
- App activity > App interactions, or Other actions for gameplay events: collected.
- Not shared, when PlayToken only processes the data for you.
- Not ephemeral. Data is encrypted in transit when `ApiUrl` is `https`.
- No device IDs, no location, no crash or performance data come from the SDK.
- Deletion route: to be decided.

### Your own properties

Anything you put in event properties is yours to declare. Do not put personal data such as an email address or a name in properties unless your forms say so.

## Platform notes

- WebGL: there are no threads. Sending uses `UnityWebRequest`. Events still queued when the tab closes are lost. The browser, and the desktop HTTP stack too, may resend a request a few times when a kept-alive connection drops before the answer arrives. The SDK cannot turn this off. The server ignores duplicate event ids, so a resent event counts once.
- WebGL: `OpenPortal` opens the link after a network round trip, outside the player's click, so a browser popup blocker may stop it. Call `GetPortalLink` early and open the URL from your own click handler.
- Other platforms: `Track` can be called from any thread. Call `Init`, `SetEnabled`, `Flush` and `OpenPortal` from the main thread.
- Enter Play Mode with domain reload off is supported. The SDK resets its state at each Play Mode start.

## Troubleshooting

Turn on `Debug` first. Every case below leaves a `[PlayToken]` line in the console.

| What you see | Why, and the fix |
|---|---|
| `Track` returns null and nothing is sent | Startup may have been skipped or failed. Check the build warnings, the selected key and that `ApiUrl` is an absolute `http` or `https` URL. `Init` only works in Play Mode or a player. |
| `Flush` returns `network_error` on Android or iOS with an `http://` URL | Both platforms block plain HTTP by default. Use `https`. For a local test on Unity 2022.1 or later, set Player Settings > Other Settings > Allow downloads over HTTP. On 2021.3, add a cleartext exception to the Android network security config and an App Transport Security exception on iOS. |
| `Flush` returns `network_error` in a WebGL build | The browser blocked the request. The API must allow your game's origin (CORS), and an `https` page cannot call an `http` API. |
| `Track` returns null in Linked mode | No player is signed in, and the log says `dropped an event because no linked player is signed in`. Sign the player in with `BeginSignIn` and `CompleteSignIn`. The player then stays signed in across restarts until `SignOut`, or until the server refuses a session refresh with 401. |
| `BeginSignIn` returns `invalid_session_state` right after `Init` | `Init` restored a player who signed in on an earlier run. Check `PlayerId` after `Init`. To connect a different account, call `SignOut` first. |
| `PlayerId` changes after a restart | The server refused the stored session, for example after a local stack's database was reset, so the SDK made a new guest player. |
| `Flush` returns `sdk_upgrade_required` | The server needs a newer SDK. Update the package. The SDK stays off until the next launch. |
| Events are counted as rejected | The server stored them but they never pay. The reason is in the log line `event rejected: <reason>`, for example a bad name or a timestamp far from the server's clock. |
| Nothing is sent after Enter Play Mode with domain reload off | It should be. The SDK resets at each Play Mode start. Report it with the console output. |

## Tests and contributing

The core is covered by unit tests that run anywhere with the .NET SDK (`dotnet test Tests~/Unit`, which also enforces a coverage threshold), and the Unity layer by EditMode and PlayMode tests in `Tests~/UnityProject`. How to run them, the code rules and how releases work are in [CONTRIBUTING.md](.github/CONTRIBUTING.md). Report security problems privately, as [SECURITY.md](.github/SECURITY.md) says.

## License

MIT. See [LICENSE.md](LICENSE.md).

## Proposed for v2

These are ideas, not promises.

- Save the queue as events are tracked, so a crash with no pause or quit before it loses nothing.
- Attach an email to a guest.
- A server-side switch to turn the SDK off.
- Split a batch in half on 413.
- Ship the package's own privacy manifest if it ever calls a required-reason API.
