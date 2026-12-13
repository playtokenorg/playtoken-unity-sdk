# Changelog

All notable changes to this package are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and versions follow [Semantic Versioning](https://semver.org/spec/v2.0.0.html). Before 1.0.0, a minor version can break the API, and the changes below say how.

## [Unreleased]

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
