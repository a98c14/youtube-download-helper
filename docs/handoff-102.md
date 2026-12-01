# #102 handoff (part 1 of 3; part 3 deletes this file)

Part 1 added the theme dictionaries, the Aero base in `App.xaml`, a temporary Fluent alias dictionary and
`scripts/Capture-Screenshots.ps1`. No view was changed. Part 2 restyles `MainWindow.xaml`; part 3 does the other
views, the tests, PLAN.md (§3 Stack row, §7 "Visual style"), the after screenshots and the PR.

## Resource keys (src/YoutubeDownloadHelper.App/Resources/Theme/)

- **Colors.xaml**
  - Surfaces: `WindowBackgroundBrush` #F0F0F0, `ContentBackgroundBrush` #FFF, `DividerBrush`, `PaneBorderBrush` (#D5D5D5).
  - Text: `TextPrimaryBrush`, `TextSecondaryBrush`, `TextDisabledBrush`, `TextOnAccentBrush`, `ColumnHeaderTextBrush`, `GroupLabelBrush`, `LinkBrush`.
  - Status text: `ErrorTextBrush`, `WaitingTextBrush`, `SuccessTextBrush` (#1E7B1E, see Problems).
  - Status fills: `NeutralBrush`, `SuccessBrush`, `WarningBrush`, `ErrorBrush`, `InfoBrush`.
  - Sidebar dots: `StatusAllBrush`, `StatusQueuedBrush`, `StatusDownloadingBrush`, `StatusPausedBrush`, `StatusWaitingBrush`, `StatusCompletedBrush`, `StatusFailedBrush`.
  - Banners: `InfoBackgroundBrush`/`InfoBorderBrush`, `WarningBackgroundBrush`/`WarningBorderBrush`, `ErrorBackgroundBrush`/`ErrorBorderBrush`.
  - Accent: `AccentBrush` #2A7FD4, `BadgeBackgroundBrush`, `AccentButtonBackgroundBrush`, `AccentButtonHoverBackgroundBrush`, `AccentButtonPressedBackgroundBrush`, `AccentButtonBorderBrush`.
  - Toolbar: `ToolbarBackgroundBrush` (gradient), `ToolbarBorderBrush`, `ButtonHoverBorderBrush`, `ButtonHoverBackgroundBrush`, `ButtonPressedBorderBrush`, `ButtonPressedBackgroundBrush`.
  - Sidebar: `SidebarBackgroundBrush`, `SidebarBorderBrush`. Selection: `SelectionBrush`, `SelectionBorderBrush`.
  - Table: `TableAlternateRowBrush`, `TableHeaderDividerBrush`, `TableColumnDividerBrush`.
  - Progress: `ProgressTrackBrush`, `ProgressBorderBrush`, `ProgressDownloadingBrush`, `ProgressPausedBrush`, `ProgressCompletedBrush`.
  - Status bar: `StatusBarBackgroundBrush`, `StatusBarBorderBrush`.
- **Typography.xaml**: `AppFontFamily` (Segoe UI), `FontSizeTiny` 10, `FontSizeSmall` 11, `FontSizeNormal` 12,
  `FontSizeLarge` 15; `AppWindow` (Window style: font, 12px, foreground, `WindowBackgroundBrush`, Display text
  formatting, layout rounding; **every window must set `Style="{StaticResource AppWindow}"`**, implicit Window
  styles don't reach derived windows); TextBlock styles `Body`, `Caption`, `Value`, `Secondary`, `Hint`, `Label`,
  `Strong`, `PageHeader`, `PageMessage`, `ErrorText`, `WaitingText`, `SuccessText`, `GroupLabel`,
  `ColumnHeaderText`, `ToolbarLabel`, `BadgeText`, `NumberCell`, `ProgressText`; Border style `Badge`; implicit
  `Hyperlink` style (`LinkBrush`).
- **Icons.xaml**: `Icon` (Path style, 16×16, 1.5 round stroke, Stroke = enclosing Control's Foreground, 0.45 opacity
  when disabled), `SmallIcon` (12×12, scaled), `IconFallbackBrush`; geometries `IconAdd`, `IconResume`, `IconPause`,
  `IconRemove`, `IconClose`, `IconMoveTop`, `IconMoveBottom`, `IconWatchers`, `IconSettings`, `IconSearch`,
  `IconOpenFile`, `IconFolder`, `IconOpenFolder`, `IconCopyLink`, `IconRetry`, `IconRefresh`, `IconLogIn`,
  `IconWarning`, `IconError`, `IconInfo`, `IconCheck`. Usage:
  `<Path Style="{StaticResource Icon}" Data="{StaticResource IconAdd}" />`; colour one with
  `Stroke="{DynamicResource ErrorBrush}"`.
- **Controls.xaml**: implicit `Button` (min 75×23, padding 10,1), `TextBox` and `ComboBox` (min height 23), all
  `BasedOn` Aero's; `FocusRectangle`; `ToolBarButtonStyle` (ButtonBase, flat, radius 3, min height 26, hover/pressed
  gradients); `IconButtonStyle` (based on it, no min height, padding 3); `AccentButtonStyle` (Button, blue gradient,
  white text). The keys `ToolBarButtonStyle` and `AccentButtonStyle` are kept: views only change
  `{DynamicResource …}` to `{StaticResource …}`.

## Fluent → theme key mapping (all uses in src/YoutubeDownloadHelper.App, ~70 references)

| Fluent key | Where it is used | New key |
|---|---|---|
| `TextFillColorSecondaryBrush` | Foreground (all windows) | `TextSecondaryBrush` (or style `Secondary`/`Caption`) |
| `TextFillColorTertiaryBrush` | Foreground, `Hint` styles | `TextSecondaryBrush` (or style `Hint`) |
| `AccentTextFillColorPrimaryBrush` | MainWindow Foreground (link-like text) | `LinkBrush` |
| `SystemFillColorCriticalBrush` | Foreground / text triggers (all windows) | `ErrorTextBrush` (or style `ErrorText`) |
| `SystemFillColorCriticalBrush` | MainWindow engine dot `Fill` (Failed) | `ErrorBrush` |
| `SystemFillColorCriticalBrush` | MainWindow `BorderBrush` (error banner) | `ErrorBorderBrush` |
| `SystemFillColorCautionBrush` | Foreground (waiting text, warnings) | `WaitingTextBrush` (or style `WaitingText`) |
| `SystemFillColorCautionBrush` | MainWindow engine dot `Fill` (Reconnecting) | `WarningBrush` |
| `SystemFillColorSuccessBrush` | MainWindow engine dot `Fill` (Connected) | `SuccessBrush` |
| `SystemFillColorSuccessBrush` | AddWindow Foreground setter | `SuccessTextBrush` (or style `SuccessText`) |
| `SystemFillColorNeutralBrush` | MainWindow engine dot `Fill` (default) | `NeutralBrush` |
| `SystemFillColorAttentionBrush` | MainWindow `Badge` BorderBrush | `AccentBrush` (now in the shared `Badge` style) |
| `SystemFillColorAttentionBackgroundBrush` | MainWindow `Badge` Background, info banner | `BadgeBackgroundBrush` (badge), `InfoBackgroundBrush` (banner, + `InfoBorderBrush`) |
| `SystemFillColorCautionBackgroundBrush` | MainWindow warning banner | `WarningBackgroundBrush` (+ `WarningBorderBrush`) |
| `SystemFillColorCriticalBackgroundBrush` | MainWindow error banners (3) | `ErrorBackgroundBrush` (+ `ErrorBorderBrush`) |
| `DividerStrokeColorDefaultBrush` | MainWindow toolbar separators | `DividerBrush` (on the toolbar: `ToolbarBorderBrush`) |
| `CardBackgroundFillColorDefaultBrush` | MainWindow details/card pane | `ContentBackgroundBrush` |
| `CardStrokeColorDefaultBrush` | MainWindow details/card pane border | `PaneBorderBrush` |
| `ToolBarButtonStyle` (Dynamic) | MainWindow toolbar (10) | `{StaticResource ToolBarButtonStyle}`; icon-only dismiss/manage buttons: `IconButtonStyle` |
| `AccentButtonStyle` (Dynamic) | Add button, dialog OK buttons (6) | `{StaticResource AccentButtonStyle}` |

## Per-window style copies → theme keys

| Window: local key | Theme key | Note |
|---|---|---|
| FirstRun/Settings `PageHeader` (22/20px) | `PageHeader` (15px) | smaller by design (12px base) |
| FirstRun `Body` | `Body` | margin 0,0,0,12 (was 16) |
| FirstRun/Settings `Hint` | `Hint` | tertiary → `TextSecondaryBrush`; margin 0,4,0,0 (FirstRun had 0,8: set locally if wanted) |
| FirstRun `PageMessage` | `PageMessage` | the theme style keeps wrap, margin and the `MessageIsError` trigger; the `Text`/`Visibility` bindings move to the elements (or a local `BasedOn` style) |
| Settings `Label` | `Label` | margin 0,0,0,4 (was 6) |
| MainWindow `Caption`, `Value`, `ToolbarLabel`, `Badge` (Border) | same keys | |
| MainWindow `RightAligned` | `NumberCell` | adds tabular figures |
| MainWindow `Icons` (FontFamily), `Glyph` | `Icon` + `Icon*` geometries | delete both |
| PlaylistPicker `Secondary` | `Secondary` | |
| PlaylistPicker `Badge` (TextBlock) | `BadgeText` | `Badge` is the Border style now; the picker must rename |
| Settings/Updates `FontWeight="SemiBold"` texts | `Strong` (optional) | |

Converters (`Visible`, `Hidden`, `Present`, `NonZero`) and `RowMenu` stay per window.

## Glyph → icon (MainWindow is the only user)

| Glyph | Use | Icon |
|---|---|---|
| `&#xE710;` | Add | `IconAdd` |
| `&#xE768;` | Resume | `IconResume` |
| `&#xE769;` | Pause | `IconPause` |
| `&#xE711;` | Remove (toolbar) | `IconRemove` |
| `&#xE711;` | Banner dismiss (2×, FontSize 12) | `IconClose` with `SmallIcon` |
| `&#xE74A;` | Move to top | `IconMoveTop` |
| `&#xE74B;` | Move to bottom | `IconMoveBottom` |
| `&#xE7B3;` | Watchers | `IconWatchers` |
| `&#xE713;` | Settings (toolbar), sidebar "manage watchers" (FontSize 12) | `IconSettings` (sidebar: `SmallIcon`) |
| `&#xE721;` | Search box adornment | `IconSearch`, `Stroke="{DynamicResource TextSecondaryBrush}"` |

Unused so far, for the context menu/details/banners: `IconOpenFile`, `IconOpenFolder`, `IconFolder`, `IconCopyLink`,
`IconRetry`, `IconRefresh`, `IconLogIn`, `IconWarning`, `IconError`, `IconInfo`, `IconCheck`.

## Temporary aliases

- `Resources/Theme/FluentAliases.xaml`, merged last in `App.xaml` under `<!-- TEMP #102: removed in part 3 -->`:
  the 14 Fluent brush keys above with the theme's values. Part 3 deletes the file and its `App.xaml` line once no
  view uses a Fluent key (the acceptance test greps for the prefixes `SystemFillColor`, `TextFillColor`,
  `AccentTextFillColor`, `DividerStrokeColor`, `Card`…).

## Screenshot script

```powershell
# Before/after pairs for an issue (Main and Settings are the default windows).
./scripts/Capture-Screenshots.ps1 -OutputDir docs/screenshots/102 -Prefix after- -Width 1200 -Height 720
# More windows, English UI, without rebuilding.
./scripts/Capture-Screenshots.ps1 -OutputDir out -Windows Main, Settings, Watchers, Add -Language en -Configuration Release -NoBuild
```

It runs `Start-DevApp.ps1` (hidden) on a fresh temp data folder with the first run marked done, queues 9 fake items
(2 completed, 1 failed, 1 waiting retry, 1 paused, 2 downloading, 2 queued), opens dialogs through UI Automation
(the toolbar button whose label text matches the .resx), saves PNGs with `PrintWindow`, then stops the app and the
engine and deletes the data folder. Requires PowerShell 7. `-Width/-Height` are DIPs (1200×720 was used for the
before shots). The before shots (`docs/screenshots/102/before-{main,settings,watchers,add}.png`) were taken on
the Fluent theme with Windows in dark mode, Turkish UI.

## Part 2: main window (done)

- `MainWindow.xaml` sets `Style="{StaticResource AppWindow}"`; its local `Icons`, `Glyph`, `ToolbarLabel`, `Caption`,
  `Value`, `Badge` and `RightAligned` (→ `NumberCell`) are gone. Only the converters and `RowMenu` stay local. No
  Fluent key, glyph, literal colour or literal font size is left (sizes use `FontSizeLarge` or a theme style; the
  monospace log boxes inherit 12px; the `Cascadia Mono, Consolas` family stays literal).
- Icons per the glyph table; the banner dismiss buttons and the sidebar "manage watchers" button use
  `IconButtonStyle` + `SmallIcon`. Sidebar headings use `GroupLabel`, counts `Secondary`, the error panel title
  `PageHeader`. The `Opacity="0.7"` placeholders now use `TextSecondaryBrush`.
- Banners get a 1px border (`Info/Warning/ErrorBorderBrush`; the two top banners only a bottom border), corner
  radius 2 instead of 4/8. Attempt cards: `ContentBackgroundBrush` / `PaneBorderBrush`.
- `MainWindow.xaml.cs`: the column header style is based on `TryFindResource(typeof(DataGridColumnHeader))`
  (was Fluent's `DefaultDataGridColumnHeaderStyle`), the drag-drop insertion line uses `AccentBrush` (was
  `AccentFillColorDefaultBrush`). No other C# in the app references Fluent keys or glyph code points.
- Tests: views now need the theme as application resources, so `tests/.../Views/AppTheme.cs` creates a plain
  `Application` once (on its own STA thread) with Aero + Colors + Typography + Icons + Controls, called from
  `MainWindowTests.OnStaThread` (every window test goes through it). It deliberately omits `FluentAliases.xaml`,
  so nothing changes there when part 3 deletes the aliases. App tests: 333/333 (also under tr-TR).
- Screenshot (Release, 1200×720, Turkish) checked: all icons render, disabled toolbar buttons dimmed, status
  colours readable.

Remaining Fluent references (grep for the alias prefixes, `AccentFillColor`, `DynamicResource ToolBarButtonStyle`/
`AccentButtonStyle`, `Segoe Fluent`/`MDL2`): `WatchersWindow.xaml` 9, `AddWindow.xaml` 6,
`PlaylistPickerWindow.xaml` 6, `SettingsWindow.xaml` 5, `WatcherEditorWindow.xaml` 5, `FirstRunWindow.xaml` 4.
None in C#. All temporary aliases are still needed by those views. None of those windows sets `AppWindow` yet.

## Problems / decisions for the orchestrator

- **Contrast deviations from the spec table** (the issue says keep 4.5:1): success *text* is `#1E7B1E` (the spec's
  `#2FA82F` is 3.1:1 on white; `#2FA82F` stays for fills/dots/progress). The primary button fill is
  `#2677C9→#1D69B6` instead of flat `#2A7FD4` (white on `#2A7FD4` is 4.1:1). PLAN.md §7 should note both.
- Windows still get a white background and the system font size until each view sets `Style="{StaticResource AppWindow}"`
  (seen in a test capture after part 1: Aero controls, Fluent-era layout).
- If a Debug app from `Start-DevApp.ps1` is already running, a Debug build fails on locked files: pass
  `-Configuration Release` to the screenshot script.
- Since tests now have an `Application.Current` (owned by another thread), a test that runs the real dialog
  services (`UserPrompts`, `I*Window` implementations: `Application.Current?.Windows` / `MainWindow`) on a test
  thread would throw a cross-thread `InvalidOperationException` instead of seeing `null`. None does today.
- Queued items show the URL as title (the engine resolves metadata only when an item starts); fine for screenshots.
