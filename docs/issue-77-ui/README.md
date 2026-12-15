# Issue #77 — WPF UI redesign

## Direction and screen audit

The target direction is a graphite desktop workbench: fixed navigation separated from the page by a hairline, calm hierarchy, compact content, thin borders, restrained accent color, and real status colors. The implementation keeps the existing C#/WPF application, view models, commands, localization, and runtime behavior.

The existing UI consists of the simple/advanced home, the 39-entry strategy catalog and details, hostlists, diagnostics and Auto Mode, journal, Antigravity patcher, four settings sections, strategy-check window, conflict dialog, confirmation dialog, and transient modal surfaces. There are no separate pages behind the sidebar; it selects the existing main tabs.

| Priority | Finding | Resolution |
|---|---|---|
| P0 | Connection and diagnostics must remain real and actionable | Preserved existing bindings and commands; the strategy catalog still reports 39 entries |
| P1 | Shell resembled isolated rounded islands rather than the reference navigation/content frame | Sidebar now spans the content height and has a thin divider; page margins align to a shared rhythm |
| P1 | Tab entrance animation did not reset before repeated transitions | Reset opacity/translation then run a short ease-out fade and slide on every selection |
| P1 | Strategy rows lacked a shared hover/selected treatment | Added restrained card rows, animated 1 px hover lift, and selected accent outline |
| P1 | 760 px width clipped the strategy inspector | Set the minimum window width to 880 px and use that actual lower bound in screenshot review |
| P1 | The home page read as several equally weighted dashboard tiles | Rebalanced the service overview into a clear connection/Telegram row, followed by strategy, reachability, and Auto Mode; the layout drops to one column when the window narrows |
| P2 | Large work areas felt static while navigating between controls | Added a restrained 160–180 ms eased hover lift to interactive cards, alongside the existing button press and tab entrance transitions |
| P2 | Old pink/near-black tokens and heavy shadow values diverged from graphite reference | Replaced shared palette with graphite surfaces and violet accent; softened shared shadows |

## Screenshots

Real WPF screenshots were rendered from the app using `Harness/ScreenshotHarness.cs`.

| Screen | Before | After |
|---|---|---|
| Advanced home, 1280×720 | ![Before: advanced home](screenshots/before/home-advanced-1280x720.png) | ![After: advanced home](screenshots/after/home-advanced-1280x720.png) |
| Strategies, 1280×720 | ![Before: strategies](screenshots/before/strategies-1280x720.png) | ![After: strategies](screenshots/after/strategies-1280x720.png) |

The redesigned home at the other tested window sizes: [880×580](screenshots/after/home-advanced-880x580.png) and [1920×1080](screenshots/after/home-advanced-1920x1080.png). The screenshot harness renders the real WPF window at 880×580 (the OS enforces the app's 560 px minimum height plus non-client frame), 1280×720, and 1920×1080; it also captures main tabs, settings sections, and simple-mode stopped/running states.

## Verification

- `dotnet build ui/GxbrielZapret/GxbrielZapret.csproj -p:RuntimeIdentifier=win-x64 -p:SelfContained=false -p:PublishSingleFile=false -p:EnableCompressionInSingleFile=false -p:IncludeBlockcheck2Payload=false` — passed, no warnings or errors.
- Filtered UI/theme, recovery/persistence, and reference-strategy tests — 35 passed.
- Local full suite — 712 passed, 7 skipped, 2 failed: the test output did not contain `app.manifest`; the Blockcheck2 bundled-runtime cache integration check failed before the runtime was installed.
- GitHub Actions Windows workflow on PR #78 — passed, including its autonomous full test suite and core-without-Blockcheck2 check. Release-only packaging/signing/publication steps were skipped as expected for a pull request.
- `git diff --check` — passed.

## Design system

See [`ui/GxbrielZapret/DESIGN_SYSTEM.md`](../../ui/GxbrielZapret/DESIGN_SYSTEM.md) for the resource tokens, type scale, components, and WPF layout rules.
