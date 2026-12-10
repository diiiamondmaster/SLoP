# SLoP audit - START HERE (progress log and resume point)

Last updated: 2026-12-10 (session 1). If a run stops, read this file first and continue.

## What the owner asked for

1. Examine the whole project "with a fine tooth comb" - code, missing categories, wrong organisation,
   usability - and take notes.
2. Turn the findings into SMART goals.
3. Fulfil the goals, with work backed up somewhere that is not wiped.
4. Then update the latest GitHub release.

## Where things are

| What | Path |
| --- | --- |
| Repo clone (full history, main @ 88e79cb = v7.8.0, no app code changed yet) | `/home/z/my-project/work/SLoP` |
| .NET 8 SDK (8.0.428) | `/home/z/my-project/tools/dotnet` |
| These notes (also copied for the owner) | `/home/z/my-project/notes/` and `/home/z/my-project/download/SLoP-audit/` |
| Goals | `GOALS.md` in this folder |
| Findings, one file per area | `findings/` in this folder (index below) |
| Test logs | `baseline_test.log` (run 1), `baseline_test_run2.log` (run 2) |
| Off-sandbox backup | GitHub `diiiamondmaster/SLoP`, branch `ai-worklog`, folder `worklog/` (main is untouched) |
| GitHub instructions with the token | `/home/z/my-project/upload/folder/05b26bdb/GITHUB-REPO-INSTRUCTIONS.md` (never commit, never print) |

## Status

- [x] Repo cloned (135 commits). Latest release before this work: v7.8.0 (2026-12-09), asset
      `SLoP-v7.8.0-win-x64.zip`, 226,488,960 bytes.
- [x] Toolchain installed, NuGet restore works.
- [x] Baseline on untouched v7.8.0: 2,025 tests. Run 1: 2,024 passed, 1 failed
      (`PartPipelineTests.MultiVariation_Listing_Is_Rejected_Not_Expanded`, intermittent - it also
      never reaches the code it is named after, see T-01). Run 2: 2,025 passed.
- [x] Examination, pass 1 - 216 findings written (19 + 9 by me, 188 by four parallel read-only passes).
- [x] SMART goals written (`GOALS.md`: phases A-F, 44 goals).
- [ ] Examination, pass 2 - files not yet read by anyone (goal A1), catalog data check (A2),
      part-title corpus (A3).
- [ ] No goal has been carried out yet. No app code changed, nothing committed to main,
      no release published.
- [!] BLOCKER - the owner's real app data: `https://storage.to/LYnZDQX8t` ("SLoP APP data.zip",
      459.77 MB) could not be downloaded. The host puts a "Verify you are human" check in front of the
      download that automated browsers cannot pass (curl gets HTTP 403; headless and windowed browser
      both stop at the check; the service documents no direct download API). I did not try to get
      around the check. What is needed: the zip attached directly to the chat, or uploaded to GitHub.

## Findings index

| File | Area | Findings | Written by |
| --- | --- | --- | --- |
| `findings/01_catalog_and_part_filter.md` | PartsCatalog.cs, PartListingFilter.cs | C1-C9, P1-P10 | me (read in full) |
| `findings/02_part_parser.md` | PartListingParser.cs | PR-1..PR-9 | me (read in full) |
| `findings/10_docs_and_readme.md` | README, docs, release notes, roadmap, owner intentions | DOC-01..82 | helper pass - re-verify each row before acting |
| `findings/11_test_suite.md` | tests, flaky test root cause, coverage map, corpora | T-01..24 | helper pass - re-verify each row before acting |
| `findings/12_ui_views.md` | every view, navigation map, list capabilities, settings | UI-01..54 | helper pass - re-verify each row before acting |
| `findings/13_core_services.md` | scheduler, quota, settings, updater, AI plumbing, app data | S-01..28 | helper pass - re-verify each row before acting |

The ten findings that matter most for "find the lowest real price and show it well":

1. S-01: at scan time one AI verdict can clear the scam-floor, market-median and seller-feedback flags,
   and the model never sees the price or the reason. A promoted listing then counts as a clean price.
2. S-02: AI verdicts are cached forever with no model or prompt version, and a split verdict is stored
   at confidence 0.49, which blocks every later demotion.
3. T-18: the drive market-median helper returns null on first use, so the below-market flag never fires
   for drives.
4. C1/C2: HDD series stop at 6 TB, SSD/NVMe at 2 TB - large cheap drives are invisible.
5. C4: no 21.5-23" monitor class and no ultrawide series.
6. UI-01/02/03: in the Guided wizard the games question and the condition toggle change nothing, and
   no monitor chip is selected by default.
7. UI-04: coolers, cases, monitors, laptops and chargers cannot be switched off in Settings.
8. UI-06: kicking one deal alert deletes every alert.
9. UI-07: the "Every 2h (8-22)" schedule preset writes 14:00 to 28:00.
10. UI-05: "Has live listing" keeps models whose listings have all ended.

## How to resume

1. Read `GOALS.md`; start at the first goal not marked done in a commit message on `ai-worklog`.
2. Finish phase A (read the files listed in A1, add findings files `03_...` onward).
3. Work through B, C, D, E; after each goal: run the full suite, commit on `ai-worklog`, push.
4. Phase F: merge to main, publish v7.9.0 by `scripts/publish_v780.sh` (copy to `publish_v790.sh`),
   keep exactly one live release.

## How to run things

```bash
export DOTNET_ROOT=/home/z/my-project/tools/dotnet PATH=/home/z/my-project/tools/dotnet:$PATH
export DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
cd /home/z/my-project/work/SLoP
dotnet test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q      # about 4 minutes
```

Push the work log (the token is read from the instructions file and never printed):

```bash
cd /home/z/my-project/work/SLoP && git checkout ai-worklog
cp -r /home/z/my-project/notes/. worklog/ && rm -rf worklog/shots
git add -f worklog && git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" commit -m "Work log update"
TOK=$(grep -o 'ghp_[A-Za-z0-9]*' /home/z/my-project/upload/folder/05b26bdb/GITHUB-REPO-INSTRUCTIONS.md | head -1)
git -c "http.extraheader=AUTHORIZATION: basic $(printf 'x-access-token:%s' "$TOK" | base64 -w0)" push https://github.com/diiiamondmaster/SLoP.git ai-worklog
git checkout main
```
