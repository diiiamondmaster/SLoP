# SLoP v7.9 work packages: workflow rules (session 3, 2026-12-11)

These rules add to `/home/z/my-project/notes/AGENT_BRIEF.md` (read that first). They exist because the
sandbox is recycled between turns and has already destroyed unpushed work twice.

## The one rule that matters most

The sandbox can be wiped at any moment. Only what is pushed to GitHub survives.

1. Commit on your own branch after every goal that builds, and push immediately:
   `/home/z/my-project/scripts/git_push.sh /home/z/my-project/work/wt-<package> wip-<package>`
   (the script reads the token itself; never print, copy or store the token, never run `git push` another way).
2. Keep the status file `worklog/status/<package>.md` in your worktree up to date and commit it with every
   commit. Sections: `Done` (one line per goal, with the commit id), `In progress` (what is half-done and
   which files are touched), `Not started`, `Known failing tests` (name + cause), `Needs another package`,
   `Decisions`, `How to continue` (the exact next command). A later engineer who has never seen your work
   must be able to continue from this file alone.
3. If you are near the end of your step budget, stop at a safe point: make the tree build, commit with a
   message that starts "WIP:", write the status file, push, and report. Uncommitted work is lost work.

## Branches

| Package | Worktree | Branch |
| --- | --- | --- |
| filters | /home/z/my-project/work/wt-filters | wip-filters |
| scan | /home/z/my-project/work/wt-scan | wip-scan |
| ui | /home/z/my-project/work/wt-ui | wip-ui |
| store | /home/z/my-project/work/wt-store | wip-store |

All four start from the same commit. They are merged later by the coordinator, so stay inside the files
you own, and never weaken or delete a test from another package to make your suite pass.

## Build and test

- Always through the lock: `/home/z/my-project/scripts/dt.sh <dotnet arguments>` (the sandbox has 2 CPUs;
  four packages build at the same time).
- While developing, run only the tests of your area:
  `dt.sh test tests/SLoP.Tests/SLoP.Tests.csproj -c Release --nologo -v q --filter "FullyQualifiedName~<ClassName>"`
- Run the full suite (same command without `--filter`) before every push that changes product code.
- On Linux the Avalonia UI cannot be shown. UI changes must be safe by construction and are marked
  "[unverified rendering]" in the status file.

## Order of work

Finish a goal completely (code, tests, status file, commit, push) before starting the next one.
A small finished goal is worth more than three half-finished ones.
