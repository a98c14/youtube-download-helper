# #103 handoff (part 1 of 2)

Branch `feature/main-window-redesign`. Delete this file before opening the PR.

## Done in part 1

- `src/YoutubeDownloadHelper.App/Resources/Theme/Controls.Main.xaml`, merged after `Controls.xaml` in `App.xaml` and in
  the tests' `AppTheme.Dictionaries`. Styles: `ToolbarBand`, `MainToolbarButton`, `ToolbarSeparator`, `SearchBox`
  (magnifier + `Tag` as placeholder, Win7 hover/focus borders), `SidebarPanel`, `SidebarGroupLabel`, `SidebarList`,
  `SidebarItem` (22px, selection fill + border, hover tint), `SidebarStatusDot` (DataTriggers on `Filter.Kind`),
  `SidebarCount`, `SidebarWatcherIcon`, `NewPill`/`NewPillText`, `SidebarLink`, `MainStatusBar`, `StatusBarCell`,
  `StatusBarEndCell`, `EngineStatusDot`, `StatusBarComboBox` (based on `ToolBar.ComboBoxStyleKey`), `BannerBand`,
  `InfoBanner`/`WarningBanner`/`ErrorBanner`, `BlockBanner` (IsWarning trigger), `BannerIcon` + `Info`/`Warning`/
  `Error`/`BlockBannerIcon`, `BannerText`, `ErrorPanel`, `ErrorPanelIcon`, `MenuIcon`.
- `MainWindow.xaml`: toolbar band (Add is now a toolbar button with a blue icon, as in sample B, not the accent
  button), separators Add | Resume Pause Remove | Top Bottom | Watchers Settings, coloured icons, search box on the
  right. Sidebar 196px with dots, counts, eye icons, pill, and "Manage watchers…" as a `Hyperlink`
  (`ManageWatchersLink`; the gear button next to the heading is gone). Status bar: engine dot + text | yt-dlp |
  spacer | speed | login (+ "Log in" link) | language (flat combo, "Dil" label replaced by tooltip/automation name).
  Banners are full-width flat bands with icons. Error panel is a flat box with an error icon. Context menu items have
  icons (Remove and delete has none).
- New brushes in `Colors.xaml`: `PillBackgroundBrush` `#1F6FBF`, `IconNeutralBrush` `#4A5A70`, `IconPauseBrush`
  `#B38A00`, `SidebarHoverBrush` `#E5F3FF`, `InputBorderBrush` `#ABADB3`, `InputHoverBorderBrush` `#7EB4EA`,
  `InputFocusBorderBrush` `#569DE5`.
- `PLAN.md`: §7.1 (Manage watchers link), §7.6 (`Controls.Main.xaml`, pill colour as a third contrast adjustment).
- Build clean; App tests pass (337, also under tr-TR). No view model or binding changes.

## Part 2 must do

- Queue DataGrid: header/row/cell styles in `Controls.Main.xaml` (24px headers, 21px rows, alternate rows, header-only
  column dividers, Explorer selection, no cell focus rectangle, sorted column tint, right-aligned tabular numbers,
  status text colours). Keep row virtualization on.
- Progress cell: 14px bar with state fill (`ProgressDownloadingBrush`/`Paused`/`Completed`) and centred `ProgressText`.
  Needs a state to pick the fill; check `QueueItemViewModel` for an existing property before adding anything.
- The queue column still has `Margin="0,0,8,0"` and a transparent 5px `GridSplitter` between sidebar and table, so a
  grey gap shows; make the table sit flush against the sidebar border (sample has no gap) and drop the outer margin.
- Details pane: Win7 tabs on a `#F0F0F0` strip, General as a two-pair-per-row key/value grid, log in Consolas 11px.
  `MainWindow.xaml` still has `FontFamily="Cascadia Mono, Consolas"` and `FontSize="{StaticResource FontSizeLarge}"` in
  the details pane; move them into the theme.
- Screenshots at 100% and 150% (`scripts/Capture-Screenshots.ps1`), PR with `Closes #103`, mention virtualization, the
  Add-button and Manage-watchers decisions, and the PLAN.md changes. Delete this file.

## Notes / problems

- Watchers can't be shown by `Capture-Screenshots.ps1` (no watchers in its sample). I checked the sidebar's watcher
  look with a throwaway test that rendered the window with two watchers through `ShellHarness` (RenderTargetBitmap);
  it looked right (eye, name, "1 yeni" pill, count).
- The toolbar still wraps in a narrow window (WrapPanel, as before); the search box then centres vertically.
