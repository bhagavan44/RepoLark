# Plan: shorter test runs

Status: steps 0 to 4 and the Intel Mac change are done, but the workflows have not run on GitHub yet.
Steps 5 to 8 are proposals.

## Where the time goes

Measured on the 1.8.0 release commit, 29 December 2026
([CI](https://github.com/bhagavan44/RepoLark/actions/runs/52440752004),
[Release](https://github.com/bhagavan44/RepoLark/actions/runs/52440752035)).
Runner minutes add up all jobs.

| Workflow | Runner minutes | Of which macOS |
| --- | --- | --- |
| CI, with the Arm Mac job canceled after 16 minutes | 107.8 | 56.5 |
| Release | 120.4 | 78.5 |

| Suite | Linux | Windows, 4 jobs | Intel Mac |
| --- | --- | --- | --- |
| Core, 543 tests | under 1 s | 3 s | 9 s |
| Integration, 967 tests | 49 s | 682 s | 1,120 s |
| Desktop, 609 tests | 202 s | 1,051 s | 2,236 s |

- **The same commit is tested twice.** Release runs every test on all four platforms
  again, while CI tests that commit on main.
- **Starting Git is slow on Windows and macOS.** The integration tests do the same work
  in 49 seconds on Linux.
- **Desktop tests run one at a time** in their process, so every second removed there
  shortens the job by a second.
- **No small group of tests is to blame.** The 130 slowest methods of 1,103 make up 58% of the
  Windows time. Deleting tests alone cannot fix this.

## Step 0: remove repeated cases (done)

| Change | Why nothing is lost | Windows time saved |
| --- | --- | --- |
| 20 Desktop flows with real Git run in the light theme only | The theme only named a screenshot. `AccessibilityTests` checks these views in both themes | 113 s |
| `OneSideEverywhere…` has 3 seeds of 10 files, not 4 of 25 | Each conflict style is still covered. There are fewer random files: 30, not 100 | about 108 s |
| `ClosedTabs…` (was `TwentyTabs…`) opens 5 tabs, not 20 | `TwentyOpenAndCloseCycles…` still does the 20 cycles of the delivery plan | about 14 s |
| `AWarmActiveStatus…` measures 5 times, not 20 | It checks the median against 2 seconds | about 11 s |
| The 9 addresses with secrets share one repository | All 9 are still checked | about 7 s |
| 5 names that `git check-ref-format` refuses are gone | Another name takes the same path in each test | about 10 s |

Together that is about 260 of 2,810 seconds, 9%. The savings marked "about" are
estimates from the CI log.

## Steps 1 to 4: do less work twice (done)

The savings are estimates from the runs above.

### 1. Test a release commit once

The Release workflow waits for CI's Linux and Windows checks on the same commit, then
only builds and uploads. A failed check stops the release: run it again in CI, then run
the failed jobs of the release again. When CI gave no result within 50 minutes, or was
canceled, the release runs the tests itself. So does a manual run on an older tag.

Each macOS job looks for its own CI job. It skips what that job passed, and runs
everything when that job was not approved or has not finished. **Approve the macOS jobs
of CI first, and those of the release once CI's are done.**

- Saves: about 55 runner minutes for each release, when CI's macOS jobs passed. It would
  be about 105 if the Intel Mac did not run its Desktop tests here.
- Costs: Windows and Linux packages appear after CI's Windows check, about 17 minutes in.
  A Linux runner waits for that time.

### 2. Stop runs that a newer push replaced

A new push to a pull request cancels the run before it. Every commit on main keeps its
own run. Runs that started before this change are not in the group, so the old ones that
wait for macOS approval have to be canceled by hand.

- Saves: up to 50 runner minutes for each push that is replaced while CI runs.

### 3. Skip the tests on the release pull request

A pull request in which only the version line of `Directory.Build.props` changes counts
as no code. On main the same change is tested, as step 1 relies on that.

- Saves: about 55 runner minutes each time the release pull request is updated.

### 4. Run the benchmark on main only

It only reports, and took 5 to 8 minutes on every pull request. For a branch that changes
performance, start the CI workflow by hand.

### The Intel Mac

In CI it runs the Core and integration tests and builds the package. The Release workflow
runs its Desktop tests. The Arm Mac runs everything in CI.

- Saves: about 18 runner minutes for each approved CI run.
- Risk: a Desktop problem on Intel Macs only shows up at the release.

## Next steps

### 5. Start the real Git on Windows

`Git\cmd\git.exe` is a launcher that starts the real `git.exe` as a second process.
On a quiet Windows 11 computer, `git --version` took a median of 126 ms through the
launcher and 82 ms without it, over 25 starts each. A hosted runner is not measured yet.

Put the folder of the real one first on `PATH` in `build/windows-tests.ps1`, found
through `git --exec-path`. Keep one job or a few tests on the launcher, as that is what
the app finds for most users.

- Check first: compare one CI run with and without it, using `build/test-timings.ps1`.

### 6. Balance the Windows jobs

`desktop-2` took 715 seconds and the others 277 to 415, so it sets the length of the
run. After step 0 the gap is wider: about 580 seconds of tests against 235. Moving
`AutomaticRefreshTests`, `ResetTests` and `WorktreeTests` to `desktop-1` would make them
about 420 and 395.

- Saves: about 3 minutes of waiting. Runner minutes stay the same.

### 7. Start Git less often in the fixtures

- Write the settings into `.git/config` in one go. Most fixtures start Git 4 to 6 times
  for `git config`.
- Use `GitRepositoryTemplate` in more classes. `RemoteSyncTests`, `GitRefTests`,
  `GitCreateBranchTests`, `BranchComparisonTests` and `GitRecoveryTests` still build each
  repository from nothing.
- Split `GitResetTests`, `GitResolutionTests` and `GitEditTests`. The tests of a class
  run one after another, so the longest class sets the shortest possible run.

### 8. Build once on Windows

Five Windows jobs each restore and build for 45 to 90 seconds. Build in one job and pass
the output on, and cache the NuGet packages.

- Saves: up to 5 runner minutes for each run.
- Risk: passing the output on costs time too. Measure before keeping it.

## What not to do

- Do not remove tests about losing changes, undo, hooks or credentials because they are
  slow. They cover what the app must never get wrong.
- Do not run many more tests at once on one machine. On a computer with 32 threads,
  9 test processes side by side made 40 tests give up waiting, with the processor about
  30% busy. Starting Git was the limit. Most Desktop tests stop waiting after 1,000 tries
  of 10 ms, however slow the machine is.
