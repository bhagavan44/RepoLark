# Performance

The targets are in the [delivery plan](RepoLark-Plan.md#performance-targets-to-measure).
Two things look after them:

- `WorkLimitTests`, in the normal test run, counts work: how often Git starts when a
  repository is opened or refreshed, how many history rows are made, and whether
  watchers and views are gone once tabs are closed. It has no time limit.
- `build/Benchmark` measures time. It is not part of the solution or the tests. CI runs
  it on Linux, on main or when started by hand, and shows the report in the job summary. A slow result fails nothing.

## Measure

```sh
dotnet run --project build/Benchmark -c Release -- --report report.md
```

It makes its own repositories in the temporary folder and removes them: one with
100,000 commits, 10,000 files and a merge across rows 200 and 201, and 50 small ones.
`--runs`, `--commits`, `--files` and `--repositories` change the numbers. To measure what
packages contain, publish it the way `build/publish.ps1` publishes the app and run the
result. Do nothing else on the computer meanwhile, and repeat a run with a high load.

- **Cold** means that Linux was asked to forget the contents of the files involved.
  File names, sizes and times stay known, and so do pages a running process uses. A
  computer that has just started is slower. On other systems cold runs are left out.
- **p95** is by nearest rank, over 20 runs.
- **Start** is from starting the process to the first drawn home page with every saved
  repository listed.
- **Wait of a key press** is the longest time that input waited for the UI thread in
  one run. It does not include drawing.
- The window has no screen: drawing is done by the processor, and a real desktop's
  window system and graphics card are not measured.

## Results from a cloud container

These are **not** from the SSD computer the plan asks for, and say nothing about Windows
or macOS. 25 December 2026, a shared virtual machine with 4 processors (Intel Xeon,
2.10 GHz) and 16 GB of memory, Ubuntu 24.04, .NET 10.0.16, Git 2.43.0, disk type unknown.
The load was 1.4 at the start. The benchmark was published self-contained, as packages were
then. The two start rows are from before `PublishReadyToRun`: see **Start** below.

| Milliseconds | Median | p95 | Highest | Target |
| --- | ---: | ---: | ---: | ---: |
| Start to the saved home page, 50 repositories, cold | 2879.3 | 3236.3 | 3393.2 | 1000 |
| Start to the saved home page, 50 repositories, warm | 2766.3 | 3241.3 | 3408.6 | 1000 |
| Status: git status alone, cold | 602.6 | 681.5 | 684.8 |  |
| Status: all of GitReader, cold | 605.5 | 650.8 | 654.7 |  |
| First 200 commits: git log alone, cold | 452.6 | 475.5 | 479.0 |  |
| First 200 commits: all of GitReader, cold | 448.3 | 493.2 | 534.8 |  |
| Status: git status alone, warm | 43.4 | 53.3 | 534.2 |  |
| Status: all of GitReader, warm | 43.8 | 49.0 | 60.3 |  |
| First 200 commits: git log alone, warm | 381.0 | 532.0 | 572.8 |  |
| First 200 commits: all of GitReader, warm | 389.0 | 502.6 | 528.3 |  |
| Status: parsing 10,000 changed files | 3.8 | 61.9 | 142.9 |  |
| First 200 commits: placing the graph | 0.1 | 0.2 | 2.0 |  |
| Open a repository until its status is laid out, cold | 721.3 | 940.4 | 1010.4 | 2000 |
| Open History until 200 rows are listed and laid out, cold | 476.0 | 510.4 | 526.5 | 2000 |
| Draw that window without a graphics card, cold | 12.8 | 14.6 | 15.2 |  |
| Open a repository until its status is laid out, warm | 120.8 | 161.9 | 168.3 | 2000 |
| Open History until 200 rows are listed and laid out, warm | 427.8 | 539.2 | 539.3 | 2000 |
| Draw that window without a graphics card, warm | 13.1 | 15.2 | 16.6 |  |
| Refresh 50 small repositories, warm | 184.2 | 200.8 | 315.0 | 15000 |
| Longest wait of a key press while opening a repository, cold | 48.4 | 216.5 | 230.3 | 100 |
| Longest wait of a key press while opening History, cold | 11.9 | 15.5 | 21.0 | 100 |
| Longest wait of a key press while opening a repository, warm | 48.3 | 66.2 | 109.5 | 100 |
| Longest wait of a key press while opening History, warm | 17.6 | 20.7 | 22.7 | 100 |
| Longest wait of a key press while refreshing 50 repositories | 1.9 | 8.9 | 14.8 | 100 |

Open, refresh and close the large repository and a small one, 20 times.

| After | Watched folders | Open files | Child processes | Managed memory, MiB | Process memory, MiB |
| --- | ---: | ---: | ---: | ---: | ---: |
| start | 0 | 148 | 0 | 12.5 | 361 |
| the first repository, still open | 112 | 149 | 0 | 23.2 | 364 |
| 1 cycle | 0 | 148 | 0 | 12.5 | 361 |
| 5 cycles | 0 | 148 | 0 | 12.6 | 377 |
| 10 cycles | 0 | 148 | 0 | 12.5 | 388 |
| 15 cycles | 0 | 148 | 0 | 12.5 | 390 |
| 20 cycles | 0 | 148 | 0 | 12.5 | 390 |

### What misses its target

**Start.** p95 misses the 1 second target. Packages are published with
`PublishReadyToRun`, which compiles the app's code ahead of time instead of while it
starts. On 2 January 2027 the same code was published for linux-x64 with and without
it, and the two were run alternately, twice each, on a shared virtual machine with 4
processors (Intel Xeon, 2.30 GHz) and 16 GB of memory, Ubuntu 24.04, .NET 10.0.16,
Git 2.43.0. Each cell gives the first and the second run.

| Start, milliseconds | Median without | p95 without | Median with | p95 with |
| --- | ---: | ---: | ---: | ---: |
| Cold | 2244, 2268 | 2440, 2522 | 698, 1375 | 1505, 1726 |
| Warm | 1983, 2193 | 2094, 2790 | 884, 654 | 1152, 1213 |

The other times differ about as much between two runs of one build as between the builds,
and memory is the same. With the option the packages are larger: on linux-x64 the installed
program grows from 115 to 137 MB, the tar.gz from 49 to 59 MB and the Debian package from
39 to 47 MB. Windows and macOS have not been measured.

**Opening a large repository.** Usually a key press waits about 50 ms. In a few of the
20 runs it waited 100 to 230 ms, cold and warm. Most of these runs, but not all, were ones
with a full garbage collection. One opening allocates about 35 MB. The cause is not proven.

**Memory of the process** rose by 29 MB over the 20 cycles above, and by up to 100 MB in
another run, while managed memory stayed the same. Watchers, open files and child
processes went back to where they started. Whether process memory levels off needs a longer run.

## By hand, on each system

None of this has been done yet. Use a computer with an SSD, and record its model,
system version, Git version and load.

- [ ] Run the benchmark on Windows, macOS and Linux, and keep the reports.
- [ ] Time the packaged app from the click to the home page, after a restart and again.
- [ ] Scroll a long history and a large diff, and watch for dropped frames.
- [ ] Type in a field while 50 repositories refresh.
- [ ] Leave the app open for a day with changing repositories, and compare its memory.
