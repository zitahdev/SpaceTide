# SpaceTide performance tests

## Desktop scan times

Zitah LLC ran all four signed desktop applications on 15 December 2026 on the same Windows 11 Pro
PC with a Ryzen 9 9950X3D. Each app started with the target path. We measured wall time until we
detected results in its window, including startup, prompts and the time to read the result.
We discarded one warm-up per app and workload, rotated the order and kept every measured run.

| Median time and peak working set | 3.3 TB drive (admin) | 250,000 files (standard user) |
| --- | ---: | ---: |
| SpaceTide Free 1.3.3 | 1.41 s · 394.9 MiB | 0.50 s · 120.5 MiB |
| WizTree 4.34 | 6.60 s · 2,282.2 MiB | 1.02 s · 161.2 MiB |
| WinDirStat 2.9.3 | 7.50 s · 2,062.9 MiB | 0.59 s · 124.1 MiB |
| TreeSize Free 4.8.1 | 23.75 s · 428.4 MiB | 1.81 s · 133.8 MiB |

The drive test used administrator rights on a live NTFS system volume with about five million files
on a Crucial T705. The folder test used ordinary permissions on a Samsung 990 PRO with 5,100
subfolders and 250,000 generated 4 KiB files. The measurements above are medians of four drive
runs and eight folder runs per app. The filesystem cache was warm. SpaceTide Free started with
a new data directory each time.

SpaceTide Free was fastest by median launch-to-results time in both tests. The previous
release took 1.88 s on the drive and 0.51 s on the folder in [an earlier test](https://www.spacetide.app/scan-times-2026-12-15.csv).
We used Windows accessibility text for SpaceTide and window images for the other apps.
The different signals and polling delays can affect small differences, especially on the folder.
Hardware, background activity and permissions can change the order.

SpaceTide Free's own drive timer reported a median 1.20 s. WizTree's reported 4.59 s.
Built-in timers may start and stop at different points. Drive capacity describes the volume.
The apps read filesystem metadata.

### Process memory

These are medians in MiB. Windows tracked each app's peak from launch until five seconds after
we detected results. The other two columns show memory at that five-second mark. Each metric
has its own median.

| App | Test | Peak working set | Working set at +5 s | Peak private commit | Private commit at +5 s |
| --- | --- | ---: | ---: | ---: | ---: |
| SpaceTide Free 1.3.3 | Drive | 394.9 | 14.8 | 250.6 | 147.5 |
| SpaceTide Free 1.3.3 | Folder | 120.5 | 12.3 | 155.2 | 141.9 |
| WizTree 4.34 | Drive | 2,282.2 | 2,282.1 | 2,261.8 | 2,261.7 |
| WizTree 4.34 | Folder | 161.2 | 158.1 | 133.7 | 130.7 |
| WinDirStat 2.9.3 | Drive | 2,062.9 | 40.5 | 2,043.8 | 1,092.7 |
| WinDirStat 2.9.3 | Folder | 124.1 | 12.3 | 103.0 | 72.6 |
| TreeSize Free 4.8.1 | Drive | 428.4 | 418.3 | 381.9 | 371.4 |
| TreeSize Free 4.8.1 | Folder | 133.8 | 128.9 | 87.0 | 82.6 |

The working set counts resident pages, including shared libraries and mapped files. Private
commit counts memory Windows has agreed to back for the process. The measures overlap.
SpaceTide maps large columns to temporary files and releases cold pages after scanning.
Windows may still cache them. SpaceTide had the lowest median peak working set on both workloads.
On the folder, its individual peaks ranged from 111.0 to 131.5 MiB. WinDirStat used less in four
of the eight rounds. All three other apps had lower median peak private commit on the folder.

[All 48 runs (CSV)](https://www.spacetide.app/scan-times-1.3.3.csv) · [Test method](https://www.spacetide.app/scan-method-1.3.3.txt)

## Scan and export

The full version of SpaceTide took 39% of WizTree’s time to scan and export this folder on this PC.
Both programs ran without administrator rights on the same NTFS folder, with a warm filesystem cache. Each number includes process startup, scanning, CSV writing
and exit. This measures the entire command, not an isolated scan of the NTFS file table.

| Windows app | Elapsed milliseconds in order | Median |
| --- | --- | ---: |
| SpaceTide 1.3.3 | 152, 151, 151, 157, 153, 155, 152, 151 | **152 ms** |
| WizTree 4.34 | 383, 390, 389, 392, 384, 392, 389, 380 | **389 ms** |

To repeat it, create 100 subfolders, each with 500 files named image-1.jpg through image-500.jpg,
each containing 100 zero bytes. Use an empty output folder outside that tree. Run each command once
to warm up, then time eight pairs with fresh output filenames, alternating which app goes first.
Start with SpaceTide in the first measured pair. Wait for each process to exit before starting the next.

```text
SpaceTide.exe --export <csv> <folder> --files --no-elevate --out <status-file>
WizTree64.exe <folder> /export=<csv> /admin=0 /exportfolders=0
```

All eight pairs returned the same 50,000 paths and logical sizes (5,000,000 bytes). The output formats
and fields differ. For these very small files, SpaceTide reported 104 bytes on disk per file and
WizTree reported zero allocated bytes. We compared logical sizes only. Hardware, file mix, permissions
and caching can all change the result.

## Copy performance · SpaceTide 1.2.0

![Median throughput for 20,000 small files](copy-benchmark.svg)

On this **small-file workload**, SpaceTide copied and verified **1.6× as many files per second as Robocopy**
and **19.7× as many as Explorer’s copy operation**. File size, hardware and other activity affect the result.

| Elapsed time | Run 1 | Run 2 | Run 3 | Median | Median files/s |
| --- | ---: | ---: | ---: | ---: | ---: |
| SpaceTide with read-back verification | 1.03 s | 1.03 s | 0.92 s | **1.03 s** | **19,353** |
| Robocopy /E /MT:16 | 1.68 s | 1.65 s | 1.57 s | **1.65 s** | **12,109** |
| Explorer copy operation, window suppressed | 20.34 s | 20.54 s | 20.23 s | **20.34 s** | **983** |

## Run it yourself

From the repository root in PowerShell with the [build tools](../README.md#build-it-yourself) installed,
run the following. Each run creates its own data in a new temporary directory.

```powershell
.\build.ps1 -Tests
1..3 | ForEach-Object {
    $folder = Join-Path $env:TEMP ([guid]::NewGuid().ToString())
    $report = "$folder.txt"
    $options = '--files 20000 --bytes 50 --folders 20 --only spacetide,explorer,robocopy --check'
    $arguments = "--bench-copy ""$folder"" $options --out ""$report"""
    $run = Start-Process .\src\Spacetide\bin\Tests\SpaceTide.exe -Wait -PassThru -WindowStyle Hidden -ArgumentList $arguments
    if ($run.ExitCode) { throw "Benchmark failed. See $report" }
    Get-Content -LiteralPath $report
}
```

## Test conditions

- 14 December 2026, Windows 11 x64 build 26300, 32 logical CPUs, standard permissions.
- One Samsung 990 PRO NVMe SSD, NTFS, source and destination on the same volume. Each run generated 20,000 files of 50 bytes across 20 folders.
- The order was SpaceTide, Explorer, Robocopy. The harness requested cache eviction before each method.
  SpaceTide used default verification inside the timer. After timing, the harness compared each output tree
  with the original. All nine passed. File rates use unrounded elapsed times.
- This measures local copies with the Copy / Move engine and Windows shell copy operation without UI.
  Network drives and large files can have different bottlenecks.

[Benchmark source](../src/Spacetide/Cli/Diagnostics/CopyBench.cs) · [More file sizes and other tools](how-it-works.md#copying-and-moving-fast) · [Memory measurements](how-it-works.md#memory-while-browsing-a-large-scan)
