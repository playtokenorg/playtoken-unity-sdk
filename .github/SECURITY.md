# Security policy

## Supported versions

Only the latest minor release gets security fixes. See the **Releases** section for the current version.

## Report a vulnerability

Do not open a public issue. Report it privately through GitHub: open the Security tab of this repository, choose "Report a vulnerability" and fill in the form. Only the maintainers see it.

Include:

- The SDK version (`PlayToken.SdkVersion`), the Unity version and the platform.
- What an attacker can do, and what they need first.
- Steps or code that show it.

We aim to confirm we received it within 5 business days, and to agree a fix and a disclosure date with you before anything is public. We credit you in the release notes unless you ask us not to.

## What is and is not a vulnerability

These are by design and documented in the README:

- The publishable key (`pt_pk_...`) identifies the game's channel and ships in game builds. Linked mode requires separate player approval.
- Legacy guest credentials and event queues saved to `PlayerPrefs` are readable by someone with access to the device. Linked and capture credentials stay in memory.
- The SDK sends whatever event properties the game passes. Keeping personal data out of them is the game's job.

These are worth reporting:

- A way to make the SDK send data the game did not pass, or send it somewhere other than `ApiUrl`.
- A way to make the SDK throw into the game, crash it or hang its main thread from the network or from stored data.
- A key, token or request body written to a log.
