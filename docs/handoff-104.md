# #104 handoff (part 1 of 2)

Branch `feature/dialogs-redesign` (from `rewrite`). Delete this file in part 2 before opening the PR.

## Done

- **Shared table:** the queue table styles moved from `Controls.Main.xaml` to `Controls.xaml` and were renamed:
  `QueueGrid` → `Table`, `QueueColumnHeader` → `TableColumnHeader`, `QueueRow` → `TableRow`, `QueueCell` →
  `TableCell`, `QueueColumnGripper` → `TableColumnGripper` (`MainWindow.xaml` and `MainWindow.xaml.cs` updated).
  `QueueTitleText`, `QueueStatusText` and the progress cell stay in `Controls.Main.xaml`.
- **`Resources/Theme/Controls.Dialogs.xaml`** (merged last in `App.xaml` and in the tests' `AppTheme`): the common
  frame and dialog styles, see below.
- **Add dialog** (`AddWindow.xaml`): frame applied; the results list is now a `DataGrid` (`ResultList`, `DialogTable`)
  with Title / Status / Details columns, the status coloured by `Kind` (added green, duplicate/skipped amber,
  invalid/failed red); the summary message is a `DialogErrorMessage`; the "resolving/adding" progress and status moved
  into the footer's left side.
- **Playlist picker** (`PlaylistPickerWindow.xaml`): frame applied; the video list is a `DataGrid` (`VideoList`):
  checkbox column, title, a pills column (members = `WarningPill`, live = `ErrorPill`, already downloaded/queued =
  `Pill`), duration (right aligned). Select all / none are links above the table; the selection summary
  (`SelectedLabel`) is in the footer; the truncated notice is a `DialogWarningMessage`. A channel's tabs are a
  `DataGrid` (`TabList`) with an "Open" link per row.
- New strings: `Column_Duration`, `Column_Details` (both `.resx`).
- Tests: `AddWindowTests` now casts `ResultList`/`VideoList`/`TabList` to `DataGrid`, looks for `DataGridRow`s, checks
  `VideoPanel` (the list's new container) for visibility and counts only the visible buttons in `TabList` (a
  `DataGrid` has a hidden select-all corner button). All 337 App tests pass (also under tr-TR).
- `scripts/Capture-Screenshots.ps1`: new window names `AddResults` (submits a new URL, an already queued one and
  "hello world"), `Picker` (`https://fake.test/playlist?count=30`, its third entry queued first so a marker shows) and
  `PickerTabs` (`https://fake.test/channel/tabs`), all through the Add dialog by UI Automation (`UrlBox`, `AddButton`).
- `docs/PLAN.md` §7.6: the theme file list mentions the shared `Table` and `Controls.Dialogs.xaml`.

## Frame API (Controls.Dialogs.xaml)

```xml
<DockPanel>
  <Border DockPanel.Dock="Bottom" Style="{StaticResource DialogFooter}">
    <DockPanel>
      <StackPanel Style="{StaticResource DialogButtons}">            <!-- docks right -->
        <Button Style="{StaticResource DialogPrimaryButton}" … />     <!-- IsDefault + accent -->
        <Button Style="{StaticResource DialogButton}" IsCancel="True" … />
      </StackPanel>
      <TextBlock Style="{StaticResource DialogFooterText}" … />      <!-- optional summary, left -->
    </DockPanel>
  </Border>
  <Border Style="{StaticResource DialogContent}"> … </Border>         <!-- white, 12px padding -->
</DockPanel>
```

Other keys: `DialogSectionHeader` (GroupLabel heading), `DialogGroupBox` (Aero GroupBox, group-label header colour),
`DialogFieldLabel` (label in a label/value grid), `DialogMessage` / `DialogErrorMessage` / `DialogWarningMessage`
(`ContentControl`, `Content` = text; icon + colour; bind `Visibility` yourself), `LinkButton`, `LinkSeparator`, `Pill`
/ `WarningPill` / `ErrorPill` + `PillText`, `DialogTableFrame` (1px border around a table), `DialogTable` (read-only
`Table`), `DialogCellText` / `DialogSecondaryCellText`, `AddResultStatusText`, `PickerRow`, `PickerCheckBox`,
`PickerTitle`.

## Part 2 must do

1. Apply the frame to **Settings** (left page list in sidebar style, selected item in the selection fill; pages with
   `DialogGroupBox`es; Updates tool list as a `DialogTable`; OK/Cancel/Apply in the footer, `ApplyButton` kept),
   **Watchers** (table + toolbar buttons with icons; the main window's `MainToolbarButton`/`ToolbarBand` live in
   `Controls.Main.xaml` — move them to `Controls.xaml` if reused) and the **Watcher editor** (label/value grid with
   `DialogFieldLabel`, footer with `SaveButton`). Keep x:Names the tests use (`PageList`, `PageContent`,
   `ApplyButton`, `StatusFilters`, `WatcherFilters`, `WatcherList`, `EmptyText`, `EditWatcherButton`, `CheckNowButton`,
   `BackfillPanel`, `SaveButton`, `UrlBox`); if a list becomes a `DataGrid`, update the casts in
   `WatchersWindowTests`/`SettingsWindowTests`.
2. Screenshots for the PR: `./scripts/Capture-Screenshots.ps1 -OutputDir docs/screenshots/104 -Windows Add,
   AddResults, Picker, PickerTabs, Settings, Watchers -NoSampleItems -Unscaled -Configuration Release`, then once more
   with `-Language en -Prefix en-` (long labels). The script cannot open the watcher editor yet; add a `WatcherEditor`
   name (invoke its Add button in the Watchers window) if a screenshot of it is wanted.
3. Delete this file, open the PR against `rewrite` with `Closes #104`, mention the PLAN.md change and the table
   rename.

## Notes and problems

- **Decision for the reviewer:** the issue asks for "tabs for channel tabs". Opening a tab replaces the tab list with
  that tab's videos (with Back), so a `TabControl` would change the flow; the tabs stay a table with an "Open" link
  per row. Switch to real tabs only if the flow may change.
- The "resolving…" progress line moved from the content area to the footer (left of the buttons); the fields are
  unchanged.
- The Add and picker buttons lost their custom `MinWidth="90"`/`110`; they now use the 75×23 minimum.
- `Start-DevApp.ps1` with the default Debug configuration fails while another Debug instance of the app is running
  (locked DLLs); use `-Configuration Release` for screenshots in that case.
