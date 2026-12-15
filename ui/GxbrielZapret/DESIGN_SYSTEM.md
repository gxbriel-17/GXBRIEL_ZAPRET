# GXBRIEL_ZAPRET WPF design system

The interface uses a quiet graphite workbench: neutral surfaces carry most of the UI, one restrained violet marks navigation and primary actions, and green, amber, and red are reserved for real operational state.

## Tokens

`Themes/Theme.xaml` is the single source of truth for shared styling.

| Group | Resources | Use |
|---|---|---|
| Canvas | `C.CanvasTop`, `C.Canvas`, `C.CanvasBottom`, `C.Bg`, `C.DeepBg` | Window frame and page backgrounds |
| Surfaces | `C.Sidebar`, `C.Card`, `C.Surface`, `C.SurfaceRaised`, `C.SurfaceAlt`, `C.SurfaceElevated`, `C.SurfaceHover` | Sidebar, cards, controls, and hover states |
| Borders | `C.Border`, `C.BorderStrong`, `C.BorderHover` | Quiet separation and keyboard/mouse emphasis |
| Text | `C.Fg`, `C.FgMuted`, `C.Muted2` | Primary, supporting, and tertiary copy |
| Accent | `C.Accent`, `C.AccentHover`, `C.AccentPressed`, `C.AccentSoft` | Selected navigation, focus, and primary actions |
| Status | `C.Success`, `C.Warn`, `C.Danger`, `C.Info`, `C.Neutral` | Only actual service, runtime, and diagnostic state |
| Spacing | `Space.1` … `Space.5` | 4, 8, 12, 16, and 20 device independent pixels |
| Radius | `Radius.Small`, `Radius.Control`, `Radius.Card`, `Radius.Panel` | Controls and nested surfaces |

Typography uses bundled Hanken Grotesk for interface text, Space Grotesk for headings, and JetBrains Mono for technical values. The bundled fonts keep the UI independent of fonts installed on the machine. Existing `H1`, `H2`, and `Muted` styles define the hierarchy.

## Components and behavior

- `PrimaryButton`, `SecondaryButton`, `GhostButton`, and destructive controls express action importance; preserve their commands and enabled state.
- `Card` and `CardInteractive` use a neutral fill and a one-pixel border. Interactive cards lift by two device-independent pixels over 160–180 ms with an ease-out curve; keep this motion subtle and avoid decorative glow or large shadows.
- Shared `TextBox`, `NavButton`, list, checkbox, and tab styles provide consistent focus and hover states.
- Green, amber, red, and service-brand colors may be used for genuine state or service identification, never as invented live metrics.
- Keep the title bar and navigation available while page content scrolls. Use local `ScrollViewer`s for long pages and lists.
- The shell enforces an 880 px minimum width and 560 px minimum height. Responsive panels flow to one column as needed, and a lone final panel fills its row; long pages use local scrolling. Layout uses device-independent units, `UseLayoutRounding`, and the existing DPI-aware manifest and scale setting.
- Keep navigation commands, tab ordering, bindings, view-model state, and runtime operations unchanged during visual work.

## Screen inventory and audit priorities

The current WPF application has a simple and advanced home, strategy catalog and details, hostlists, diagnostics and auto-selection, journal, Antigravity patcher, and four settings sections. It also has dedicated environment conflict, confirmation, strategy-check, and transient modal surfaces. There are no separate page/view-model screens behind the sidebar: the sidebar selects existing main tabs.

- **P0:** keep the real connection action/status, Auto Mode and automatic strategy selection, full strategy catalog, diagnostics, recovery, settings, and patcher actions intact.
- **P1:** unify graphite surfaces, readable text, quiet borders, selected/hover/focus feedback, and compact shell spacing across shared resources.
- **P1:** validate home, strategies, diagnostics, and settings in normal, narrow, and large windows; keep content available through local scrolling.
- **P2:** retain semantic status colors and technical monospace text while reducing excessive shadows and decorative color.

The screenshot harness under `Harness/ScreenshotHarness.cs` captures real WPF windows at several sizes. `dotnet test tests/GxbrielZapret.Tests/GxbrielZapret.Tests.csproj` runs the existing regression suite.
