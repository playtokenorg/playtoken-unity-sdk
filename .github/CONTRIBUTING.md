# Contributing

Thanks for helping. Bug reports, fixes and docs improvements are all welcome. For anything larger than a small fix, open an issue first so we can agree on the approach before you write code.

## What you need

- Unity 2021.3 or later. The maintainers test on the versions in `.github/workflows/ci.yml`.
- The .NET SDK 10, for the unit tests. No Unity is needed for those.

## Layout

| Path | What it holds |
|---|---|
| `Runtime/Core/` | The `PlayToken.Core` assembly: queue, batching, retries, session and JSON. Plain C#, no `UnityEngine` reference. |
| `Runtime/Unity/` | The `PlayToken.Unity` assembly: the static `PlayToken` facade and its runner, which sends with `UnityWebRequest` and stores with `PlayerPrefs`. |
| `Samples~/QuickStart/` | The sample that Package Manager imports. |
| `Tests~/Unit/` | Unit tests of the core, with a scripted transport and a manual clock. Run anywhere. |
| `Tests~/UnityProject/` | A Unity project with the EditMode and PlayMode tests of the Unity layer, against an in-process HTTP server. |
| `Tests~/Conformance/` | The shared protocol cases, run against a real PlayToken server. The maintainers run them before each release. |

Unity ignores every folder whose name ends in `~`, so tests and samples never compile into a game.

## Run the tests

Unit tests, with the coverage threshold that CI enforces:

```bash
dotnet test Tests~/Unit
```

CI also checks formatting against `.editorconfig`, so run this before you push:

```bash
dotnet format whitespace Tests~/Unit/PlayToken.Unit.csproj --verify-no-changes && dotnet format whitespace --folder Runtime/Unity --verify-no-changes
```

Unity tests: open `Tests~/UnityProject` in Unity and use Window > General > Test Runner, or run them from a terminal:

```bash
"<path to Unity>" -batchmode -nographics -projectPath Tests~/UnityProject -runTests -testPlatform PlayMode -testResults playmode.xml
```

Use `-testPlatform EditMode` for the EditMode tests. One PlayMode test runs against a real PlayToken server, and only when the `PLAYTOKEN_API` and `PLAYTOKEN_KEY` environment variables are set. It is skipped otherwise. Unity 6000.6 sometimes hangs while the test framework starts PlayMode, before any test runs. If the log stops growing for two minutes, stop the Editor and run it again.

CI runs on pushes to `main`. It runs the Unity tests on several Unity versions with GameCI, and skips them until the repository has the `UNITY_LICENSE`, `UNITY_EMAIL` and `UNITY_PASSWORD` secrets, as the GameCI activation guide describes.

## Code rules

These keep the SDK safe inside any game, on every platform.

- Nothing in `Runtime/` may throw into the game. Catch at every entry point and return an error code. With WebGL exception support set to None, one uncaught exception stops the game.
- No `Task.Run`, `Task.Delay`, `Thread`, `ThreadPool`, `System.Threading.Timer` or `HttpClient` in `Runtime/`. They hang or are missing on WebGL. Timing runs on the runner's `Update`, and HTTP on `UnityWebRequest`.
- `Runtime/` stays C# 9 and .NET Standard 2.1, with no Unity API newer than 2021.3.
- `Runtime/Core/` has no engine reference, so the unit tests can compile it with plain .NET.
- The namespace is `PlayTokenSdk`.
- Every public type and member has an XML doc comment. Write no other comments: names and structure explain the code.
- Never log a key, a token or a request body.
- Every file and folder under `Runtime/` needs a `.meta` file with its own GUID.

## Pull requests

- One change per pull request, with a test that fails without it.
- Describe any change a game developer can see in `README.md`, and add a line under `[Unreleased]` in `CHANGELOG.md`.
- Do not change the version in `package.json`. The maintainers set it at release.
- CI must pass.

## Versions and releases

Versions follow Semantic Versioning. Before 1.0.0, a minor version can break the API, and `CHANGELOG.md` says how to move.

To release, a maintainer moves the `[Unreleased]` notes under a new version heading with the date, sets that version in `package.json` and in `PlayTokenClient.Version` (a unit test checks they match), runs every test suite, and pushes the tag `v<version>`. The release workflow checks the tag and reruns the unit tests. It attaches the package and its SHA-256 checksum to a draft GitHub release, then publishes it. Use a tag such as `v0.4.0-rc.1` for a prerelease.

To publish an existing tag, run the release workflow from the default branch and enter the tag.

## License

By contributing, you agree that your contribution is licensed under the MIT license in `LICENSE.md`.
