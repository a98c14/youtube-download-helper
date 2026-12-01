# #105 handoff (part 1 of 2 → part 2)

Branch `feature/redesign-finish` (from `rewrite`). Delete this file in the PR's last commit.

## Done in part 1: app icon

- Source: `src/YoutubeDownloadHelper.App/Resources/AppIcon.xaml` (`AppIconDrawing` on a 16-unit grid, `AppIconImage`
  DrawingImage). Self-contained colours (`#D42A20` tile, white arrow) because the script loads the file on its own; it
  is merged last in `App.xaml` (and in the tests' `AppTheme.Dictionaries`).
- Generator: `scripts/New-AppIcon.ps1 [-PreviewPath docs/screenshots/105/icon.png]` → `Resources/AppIcon.ico`
  (16, 20, 24, 32, 40, 48, 64 DIB + 256 PNG, snapped about the centre). Preview committed at
  `docs/screenshots/105/icon.png` (16/32/48 on `#F3F3F3` and `#202020`, actual size and 4x).
- Wiring: `ApplicationIcon` in the App and Engine csproj (engine links `..\YoutubeDownloadHelper.App\Resources\AppIcon.ico`);
  tray (`Views/TrayIcon.cs`) loads the .ico from a manifest resource at `SystemInformation.SmallIconSize`; Velopack
  `--icon` in `scripts/Build-Release.ps1`. No light tray variant (red reads on dark taskbars).
- Windows: **no `Icon` setter** in the `AppWindow` style. A `.ico` ImageSource in a shared style belongs to the first
  thread that decodes it (the STA view tests failed with "different thread owns it"); without an `Icon`, WPF uses the
  exe's icon at the exact small/large sizes. Comment in `Typography.xaml`.
- Toasts: no code change. The toolkit's AUMID registration (unpackaged) takes the exe's icon; installed, the Velopack
  shortcut with the AUMID carries it.
- Tests: `tests/Shared/PeIcon.cs` parses the RT_GROUP_ICON of a PE file (managed, `PEReader`); App and Engine
  `AssemblyIdentityTests` assert the eight sizes on the built exes. App (343) and Engine (151) pass, also under tr-TR.
- `PLAN.md` §9 has an "App icon" bullet.

## Part 2 must do

1. **First-run wizard** (`Views/FirstRunWindow*`): Windows 7 wizard layout using the #104 common dialog frame
   (`Resources/Theme/Controls.Dialogs.xaml`: `DialogContent`, `DialogFooter`, `DialogButtons`, `DialogPrimaryButton`,
   `DialogButton`). White header band (bold title + one-line subtitle, `AppIconImage` small on the right, bottom
   divider), 12px content margins, footer Back / Next (Finish on the last page) / Cancel. Tool-install page: theme
   progress bar, per-tool rows with check / error icons and "Installing…" text (no spinner).
2. **Login window**: frame only (title, footer with Cancel and the cookies.txt import link) with the common frame;
   WebView2 content unchanged.
3. **Error panels / engine-not-running states** still ad hoc: tinted band + icon from the palette.
4. **Tray menu**: Aero-looking context menu with the theme icons (the menu is WinForms `ContextMenuStrip` in
   `Views/TrayIcon.cs`; either render the `Icon*` geometries to bitmaps for `ToolStripMenuItem.Image` or switch to a
   WPF `ContextMenu` opened from the NotifyIcon). Keep `MenuItems` (tested by `TrayViewModelTests`).
5. **ThemeTests**: extend the literal-colour / font-size check to every file in `src/YoutubeDownloadHelper.App/Views`.
6. **Screenshots** (`docs/screenshots/105/`, via `scripts/Capture-Screenshots.ps1`): wizard pages in Turkish, login
   window; the icon preview is already there. Update PLAN.md §7.2/§7.3/§7.6 as needed.
7. **PR** against `rewrite`, `Closes #105`, with these **manual checks for the installed build** (`Build-Release.ps1`,
   run Setup.exe): Setup.exe's own icon; Start menu shortcut icon; Settings → Apps entry icon; title bar and taskbar
   icon of the main window and a dialog at 100 % and 150 % scaling; tray icon on light and dark taskbar; a toast
   shows the icon; Task Manager shows the icon for `YoutubeDownloadHelper.Engine.exe`.
8. Delete this file.
