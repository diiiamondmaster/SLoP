# SLoP v7.9 - brief for every work package

Read this completely before you touch any file. It applies to all four parallel work packages.

## The product and what the owner wants

SLoP ("Scraped List of Parts") is a C# / .NET 8 + Avalonia 11 desktop app for Windows. It scans eBay
(through the eBay Browse API) and Newegg / AliExpress (through a local off-screen Chromium browser)
for USED PC parts, throws out junk listings, records the lowest clean prices per part series, draws
price-history charts, and has a build wizard that picks parts to reach a performance target at the
lowest cost. The owner's goal, in their words: reliability, usability, and "finding the lowest priced
deals and presenting them in the best way possible ... the scraping, the filters and searches, the
lists, the build wizard, even the part price graphs all serve to accomplish this goal."

The owner is tired of work that goes in circles. They asked for an audit and an update that is
"99% perfect": careful, tested, and finished - not a pile of half-done changes.

## The owner's rules for filters (quoted from the project docs - these decide every tie)

- "a missing price always beats a wrong one" (docs/FILTERING.md:416-417).
- Unknown shipping must never sit in the clean list or the statistics (docs/SEARCH_METHODOLOGY.md:29-31).
- Multi-variation ("drop-down") listings are rejected, never expanded: "I dont mind you just
  kicking out these big multi listings, they are never worth it anyways." (docs/SEARCH_METHODOLOGY.md:24-26).
- "Let eBay's own API filters do the work before any local rule" (docs/SEARCH_METHODOLOGY.md:38-39).
- A filter that hides real products is worse than one that leaks junk: a rejection rule must cite a
  listing that actually leaked, and must never exclude a word a good listing could legitimately
  contain (docs/FILTERING.md, "rejection rules" / docs/SEARCH_METHODOLOGY.md:90).
- The complete landed price (item + shipping) is the price that is shown and ranked.
- Three verdicts only: REJECT (dropped), FLAG (shown in review, never counted), CLEAN (counts toward
  the price statistics: lowest listing and the average of the lowest three).

## Where things are

- Your worktree and branch: given in your task. Other worktrees exist for the other packages -
  never write outside your own worktree (the notes folder is read-only for you).
- Audit findings, with file:line evidence: `/home/z/my-project/notes/findings/`
  (01 catalog + part filter, 02 part parser, 10 docs, 11 test suite, 12 UI, 13 core services).
  A finding is a LEAD until you have read the quoted code yourself.
- Goals: `/home/z/my-project/notes/GOALS.md`.
- Evidence from the owner's real database and logs (text files, read-only):
  `/home/z/my-project/notes/appdata_mining.txt`, `appdata_mining2.txt`, `appdata_mining3.txt`,
  `/home/z/my-project/work/agent_scan_out/*.txt`. Every "junk" title in them was really stored as a
  clean price by the owner's app; use those exact titles as test cases.
- The owner's database itself may become available at `/home/z/my-project/work/appdata_extract/slop.db`
  (open it read-only: `sqlite3.connect("file:...?mode=ro", uri=True)`; run Python with `-I`).
  It is the owner's private data: never copy it, never upload it, and never open or print any other
  file from that folder (in particular `settings.json`, which holds the owner's eBay keys).

## Build and test (the sandbox has 2 CPUs and 4 GB of RAM - one build or test run at a time)

Always go through this wrapper; it serialises dotnet across all worktrees:

```bash
/home/z/my-project/scripts/dt.sh build tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q
/home/z/my-project/scripts/dt.sh test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q --filter "FullyQualifiedName~V79FilterTests"
/home/z/my-project/scripts/dt.sh test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q      # full suite, ~4 min
```

The untouched base has 2,025 passing tests (one of them, `PartPipelineTests.MultiVariation_Listing_Is_Rejected_Not_Expanded`,
is intermittent - package "scan" fixes it). A full run may wait several minutes behind another
package's run: that is normal, do not kill it. Log long runs to a file under `/tmp/` and read the tail.

## Rules of work

1. Read before you change. Re-read the code at the cited line, confirm the finding is real, then fix
   it. If a finding turns out to be wrong, do not "fix" it - say so in your report.
2. Every behaviour change gets a test that fails without the change. Name new test files
   `V79<Area>Tests.cs`. Put real listing titles from the evidence files into the tests.
3. Do not weaken an existing test to make it pass. If a test asserted the old, wrong behaviour,
   change it and say why in a comment and in your report. Count pins (for example
   `Assert.Equal(26, PartsCatalog.DriveSeries.Count)`) are updated to the new, explained number.
4. Keep the code style of the file you are in: the `v7.x:` comment convention that explains WHY a
   rule exists (which listing, which owner quote), the same naming, the same density. Comments say
   the reason, not the mechanics.
5. Some files have CRLF line endings. Keep each file's line endings exactly as they are. Before you
   edit a file, run `grep -c $'\r' <file>`; if it is non-zero, edit with a small Python script that
   uses `io.open(path, newline='')` and exact-string replacement (the Edit tool can corrupt CRLF
   files). Save such helper scripts under `/tmp/`, not in the repo.
6. No new NuGet packages, no change to `SLoP.csproj` or `SLoP.Tests.csproj` versions, no new
   Windows-only API that cannot be compiled on Linux. Parse numbers and dates with
   `CultureInfo.InvariantCulture`. No `async void` except event handlers. No debug prints.
7. Stay inside the files your task gives you. If you need a change in a file owned by another
   package, do not make it: describe the exact change needed in your report under "Needs another package".
8. Commit on your own branch in your worktree as you finish each goal (never push, never touch
   `main`, never touch another worktree):
   `git -c user.name="diiiamondmaster" -c user.email="diiiamondmaster@users.noreply.github.com" commit -am "<area>: <what changed> (<goal ids>)"`
9. Before you finish: the full test suite passes in your worktree, `git status` is clean, and no
   file contains a leftover marker (`grep -rn "TODO\|FIXME\|XXX" <files you changed>`).
10. You cannot ask the owner anything. Decide, and write the decision and its reason down.

## What to report at the end (your final message, max 60 lines)

- Per goal: DONE / PARTLY DONE / NOT DONE, what changed (files), and the tests that prove it.
- Test numbers: full suite passed / failed / skipped in your worktree, and the exact command.
- Existing tests you changed and why.
- Decisions you made and the reason.
- "Needs another package": exact changes needed in files you do not own.
- Anything you could not verify (nothing may be presented as verified that was not run).
