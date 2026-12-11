# Status: ui

Branch `wip-ui`, worktree `/home/z/my-project/work/wt-ui`, base commit 88c1e22.
Nothing in this package can be shown on screen (Linux). Every change below is
"[unverified rendering]": each one reuses controls, classes and panel patterns that
already exist in the same file, no text got a fixed width, the window minimum stays
1100 x 700.

## Done

- D3 (UI-07, UI-08, UI-44, UI-45, UI-46, roadmap box) - commit 4ee2b82.
  Tests: `V79UiTests` (23 tests: UI-07 presets and time gate, UI-08 switch, UI-44
  name, roadmap box, UI-45 data paths, UI-46 charger subtitle, window minimum).

## In progress

(none)

## Not started

- D4: UI-04 (ticks for coolers, cases, monitors, laptops, chargers), UI-23 (second
  click before the kicked list is cleared), UI-24 (backup / reset result on the
  page, no reset after a failed backup), UI-26 (one save flow, unsaved marker,
  "Save all changes"), UI-27 (cancel the AI model download), UI-51 (App ID not
  masked).
- D4: UI-28 (Escape closes the kick dialog and the other dialogs), UI-47 (closing
  to the tray says so once), UI-50 (status text tooltip), UI-49 (scan log filter
  and copy, current scan target, cancel helper).
- S-06 (tray "Run scan now" counts as manual), S-19 (first-run cost estimate
  counts coolers, cases, monitors, laptops, chargers).
- D1 + B7: UI-06 (kick one alert only, real shipping and condition), UI-09 (CPU
  kick dialog, "Undo last kick" on every list page).
- D1: UI-29 (drive filter starts on "All types"), UI-41 (one count column), UI-30
  (title tooltip), UI-31 (store / condition / time left line), UI-33 and UI-43
  ("shipping unknown" wording, name column keeps a readable width at 1100 px).
- B9: UI-05 ("Has live listing" keeps models with an unended listing), UI-53
  (invariant end-time parsing).

## Known failing tests

- None in this package. Full suite at 4ee2b82: 2048 passed, 0 failed, 0 skipped
  (`PartPipelineTests.MultiVariation_Listing_Is_Rejected_Not_Expanded` passed in
  that run; package "scan" owns its intermittent failure).

## Needs another package

- `Db`: a method that deletes one deal alert (`DeleteDealAlert(itemId)` or by row
  id), and the listing's shipping, condition and end time stored on the alert row.
  Until then UI-06 can only hide the kicked alert in memory and read the real
  values from `CaptureListingRows`.
- `ScanService`: `CancelAndWaitAsync()` does not exist in base 88c1e22. The scan
  page keeps using the existing `Cancel()`.
- `AppSettings`: a flag "tray notice was shown" for UI-47 (until then a marker
  file in the settings folder is used).
- `Core/Models.cs`: `ListingSnapshotRow.IsLive` parses the end time with a null
  culture (UI-53); the pages' own `IsLive` helpers can be fixed here, that one
  cannot.
- Build tooling (not a package): `scripts/dt.sh` runs `flock` without `-o`, so the
  compiler server a build starts keeps the lock after the build ends and every
  other package waits. Reported to the coordinator; this package passes
  `-p:UseSharedCompilation=false` to avoid leaving a server behind.

## Decisions

- UI-07: the preset times come from `Views/ScanPresets.cs` (no UI types), and
  `SetTimes` refuses a preset that would write a time which does not exist, so a
  broken preset shows a reason instead of a silently shortened schedule.
- UI-08: `Views/CategorySwitch.cs` decides the visibility from the page on screen
  (list or chart page of the active category). The switch never navigates on its
  own; the segment handlers still refuse when no category is active.
- UI-44: `Views/ProductName.cs` holds the one name. The XAML title, the run-time
  title and the About text all read it.
- UI-45: `Views/DataFolders.cs` prints the real folders (`AppSettings.SettingsDir`,
  its `backups` folder and `logs/update.log`).
- Roadmap box: it lists the laptop mini-wizard and the Linux build / hosted web
  version, the two items `docs/ROADMAP.md` still lists as future work.
- New files under `src/SLoP` are ignored by `.gitignore` (the folder is listed
  there, its files are tracked): add new source files with `git add -f`.

## [unverified rendering] changes

- Scan page: "Every 2h (8-22)" writes 08:00 to 22:00; a preset that is not a real
  time shows a warning line in the existing `TimesValidation` text block.
- Main window: the List/Chart switch is hidden on Scan, Build wizard and Settings.
- Main window title at run time; About text on the Settings page.
- Footer line, Settings data card and update dialog print the real folder paths.
- Charger chart page shows a subtitle under the title.
- "On the roadmap" box shows two items.

## How to continue

1. Settings page (D4): add the five category ticks, the two-click confirm for
   "Clear kicked list", the backup / reset result text, the unsaved-changes bar
   with "Save all changes", the cancel button for the AI model download, and remove
   `PasswordChar` from `EbayAppId`.
2. Then `App.axaml.cs` (S-06: send `"manual"`) and `AppServices.EstimateScanCost`
   (S-19).
3. Area tests:
   `/home/z/my-project/scripts/dt.sh test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q -p:UseSharedCompilation=false --filter "FullyQualifiedName~V79UiTests"`
4. Full suite before every push:
   `/home/z/my-project/scripts/dt.sh test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q -p:UseSharedCompilation=false`
5. Commit and push: `git add -f <changed files under src/SLoP> tests/SLoP.Tests worklog/status/ui.md`,
   then `git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" commit -m "ui: <what> (<goals>)"`,
   then `/home/z/my-project/scripts/git_push.sh /home/z/my-project/work/wt-ui wip-ui`.
