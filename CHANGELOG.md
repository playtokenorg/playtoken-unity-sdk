# Changelog

All notable changes to this package are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html). Before 1.0.0, a minor version can break the API, and the changes below say how.

## [Unreleased]

## [0.5.3] - 2026-12-23

### Added

- `GetAccessToken` gives a game with its own server a token that names the linked player. The server passes it to `POST /v1/server/players/verify`. Each call checks the session first and replaces an expired token.

## [0.5.2] - 2026-12-19

### Fixed

- Keep Connect again available after linking or connecting a project with a saved Live key so creators can request a new test pass.

## [0.5.1] - 2026-12-18

### Added

- Connect saves the Live publishable key alongside the Test key when the game has an active Live key.
- Connected player builds start PlayToken automatically when project scripts have no `PlayToken.Init` calls. Release builds use the Live key, and Development Builds use the Test key.
- A `PlayToken.Init` call the build could not detect replaces the automatic start instead of being ignored.
- `Init` with an empty key, and automatic startup with no key for the build, log a warning even with `Debug` off.
- Release builds warn about Test keys in project files or the Live settings field, missing Live keys for automatic startup, and missing setup.

### Fixed

- Waiting for approval in the PlayToken window carries on through server errors, rate limits, dropped connections and slow responses. Only a declined or expired request ends it.
- The PlayToken window no longer restores a Connected or waiting state from the saved editor layout. It shows the project's saved settings, and keeps a pending approval only across a script reload in the same project.

## [0.5.0] - 2026-12-17

### Added

- Added **Window > PlayToken**, an Editor window that connects the project to a game with a code approved in the browser, saves its Test publishable key and starts a test capture on the next Play.
- Added `GetCatalog`, `GetItems` and `BuyItem` for server-priced purchases, plus shared-origin detection and memory-only sessions and event queues on WebGL.
- On a shared origin, the SDK moves a session saved by an earlier version into memory and deletes it from PlayerPrefs.

### Changed

- `PlayTokenOptions.Mode` now defaults to `Linked`. The old default, `Legacy`, works only against a local server, so a game that left `Mode` unset failed on a hosted one. Set `Mode = PlayTokenMode.Legacy` to keep the guest flow on a local fixture.
- Player IDs are scoped to each game. `SpendPoints` takes a catalog SKU and its exact price. Use `BuyItem` for new integrations.
- Linked mode keeps the player signed in across restarts. The SDK saves the session to `PlayerPrefs` under `playtoken.session.linked:<your API key>` when the player signs in and whenever it is refreshed, and the next `Init` restores the player and the events saved for them with no new approval. `SignOut` and a refresh the server refuses with 401 erase the saved session. While a restored player is signed in, `BeginSignIn` returns `invalid_session_state`, so check `PlayToken.PlayerId` after `Init` before you show your sign-in button.
- In Linked mode, `Track` with no signed-in player still returns null and queues nothing, and now logs `dropped an event because no linked player is signed in` when `Debug` is on.

## [0.4.0] - 2026-12-13

### Changed

- Breaking change. Install com.playtoken.sdk, import PlayTokenSdk, and replace the previous SDK entry point with PlayToken. The new protocol requires the PlayToken API. Sign in again after upgrading.

## [0.3.0] - 2026-12-13

### Added

- Hosted PlayToken account linking and Studio test capture. Set the mode explicitly and invoke sign-in or pairing from your own game UI.

- Queued events survive a restart. When the app is paused, loses focus or quits, the SDK saves the queue to `PlayerPrefs` under `playtoken.queue.<your API key>`, and the next `Init` sends those events again with the same ids. Only the newest events that fit in 262,144 characters are saved. `SetEnabled(false)` empties the saved copy.
- `PlayToken.SdkVersion`, the version of the SDK.
- XML documentation on every public type and member, so your IDE shows it.
- `PlayTokenOptions` is serializable, so you can edit it in the Inspector.
- A quick start sample. Import it from the package's Samples tab in Package Manager.
- MIT license, contributing guide, code of conduct, security policy and issue templates.

### Changed

- The fields of `PlayTokenRewards`, `PlayTokenPortalLink`, `PlayTokenSpend` and `PlayTokenStats` are now read-only properties. Code that reads them needs no change.
- `Init` outside Play Mode does nothing. Before, it left a `PlayToken` GameObject in the open scene.

### Fixed

- Malformed event acknowledgements leave the batch and delivery counters intact for a retry.
- Disabling Linked collection before reconnecting invalidates previously saved events for the same key.
- Stopping Test Capture during pairing ignores the late credential.
- The Package Manager Quick start pairs with Studio Test capture so it works with a regular Test channel.
- A `Flush` that was waiting to retry never finished if the `PlayToken` GameObject was destroyed. It now finishes with `disabled`.

## [0.2.0] - 2026-12-09

### Changed

- Rewrote the SDK as a minimal static `PlayToken` facade. `PlayToken.Init(apiKey, options)` replaces `PlayToken.Start`.
- `Track` returns the event id, or null when the event was not queued.
- `Flush` returns a `Task<string>`. The result is null when everything queued was sent, and an error code otherwise.
- Failures come back as error codes on the result. The SDK never throws into your game.
- The minimum Unity version is now 2021.3.

### Added

- `GetRewards`, which returns the player's rewards.
- `GetPortalLink`, which returns a one-time link to the player portal.
- `SpendPoints`, which spends points with an idempotency key.
- `PlayerId`, `Stats` and `Queued`, which show the guest player id and what the SDK has sent or is holding.
- `PlayTokenOptions`, which holds `ApiUrl`, `FlushAt`, `FlushIntervalMs`, `RetryBaseMs` and `Debug`.

### Removed

- `PlayTokenSettings` and its `UserSettings/PlayToken.json` override. Pass `PlayTokenOptions` to `Init` instead.
- `PlayToken.Start`. Use `PlayToken.Init`.
- `Ready` and `IsStarted`. Check `PlayerId` for a session, or the `Error` field on a result.
- `Client`. Use the static `PlayToken` calls.
- `Player`, including the email upgrade. Use `GetRewards`, `GetPortalLink` and `SpendPoints`. There is no replacement for the email upgrade.
- `FlushAsync`. Use `Flush`, which now returns a `Task<string>`.
- `OpenPortalAsync`. Use `OpenPortal`, or `GetPortalLink` and open the URL yourself.
- `ClearSavedSession`. To start a fresh guest player, delete the PlayerPrefs key `playtoken.session.<your API key>` before `Init`.
- `PlayTokenException`. Check the `Error` code on the result instead.

## [0.1.0] - 2026-12-08

### Added

- Guest sessions that persist in `PlayerPrefs`, started with `PlayToken.Start`.
- Event tracking with `PlayToken.Track`, queued in memory and sent in batches with retries and backoff.
- Player API for rewards, the portal link, email upgrade and spending points, through `PlayToken.Player`.
- `PlayToken.OpenPortal`, which opens the player's portal in the browser.
- `PlayTokenSettings` asset, with an Editor override in `UserSettings/PlayToken.json`.
- Dependency on the built-in `com.unity.modules.unitywebrequest` module.
