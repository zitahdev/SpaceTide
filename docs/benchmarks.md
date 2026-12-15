# SpaceTide performance tests

## Desktop scan times

Zitah LLC ran all four signed desktop applications on 15 December 2026 on the same Windows 11 Pro
PC with a Ryzen 9 9950X3D. Each app started with the target path. We measured wall time until we
detected results in its window, including startup, prompts and the time to read the result.
We discarded one warm-up per app and workload, rotated the order and kept every measured run.

| Median time and peak working set | 3.3 TB drive (admin) | 250,000 files (standard user) |
| --- | ---: | ---: |
| SpaceTide Free 1.4.0 | 1.41 s · 365.7 MiB | 0.52 s · 101.6 MiB |
| WizTree 4.34 | 6.56 s · 2,282.3 MiB | 1.03 s · 161.4 MiB |
| WinDirStat 2.9.3 | 7.29 s · 2,062.8 MiB | 0.56 s · 124.2 MiB |
| TreeSize Free 4.8.1 | 23.72 s · 428.9 MiB | 1.81 s · 133.4 MiB |

The drive test used administrator rights on a live NTFS system volume with about five million files
on a Crucial T705. The folder test used ordinary permissions on a Samsung 990 PRO with 5,100
subfolders and 250,000 generated 4 KiB files. The measurements above are medians of four drive
runs and eight folder runs per app. The filesystem cache was warm. SpaceTide Free started with
a new data directory each time.

SpaceTide Free recorded 1.41 s on the drive and 0.52 s on the folder from launch to detected results.
The [1.3.3 measurements](https://www.spacetide.app/scan-times-1.3.3.csv) were 1.41 s and 0.50 s.
We used Windows accessibility text for SpaceTide and window images for the other apps.
The different signals and polling delays can affect small differences, especially on the folder.
Hardware, background activity and permissions can change the order.

SpaceTide Free’s own drive timer reported a median 1.20 s. WizTree’s reported 4.61 s.
Built-in timers may start and stop at different points. Drive capacity describes the volume.
The apps read filesystem metadata.

### Process memory

These are medians in MiB. Windows tracked each app's peak from launch until five seconds after
we detected results. The other two columns show memory at that five-second mark. Each metric
has its own median.

| App | Test | Peak working set | Working set at +5 s | Peak private commit | Private commit at +5 s |
| --- | --- | ---: | ---: | ---: | ---: |
| SpaceTide Free 1.4.0 | Drive | 365.7 | 15.7 | 229.5 | 96.3 |
| SpaceTide Free 1.4.0 | Folder | 101.6 | 23.8 | 86.5 | 82.2 |
| WizTree 4.34 | Drive | 2,282.3 | 2,282.3 | 2,261.9 | 2,261.8 |
| WizTree 4.34 | Folder | 161.4 | 158.2 | 133.8 | 130.8 |
| WinDirStat 2.9.3 | Drive | 2,062.8 | 42.6 | 2,044.5 | 1,108.0 |
| WinDirStat 2.9.3 | Folder | 124.2 | 12.2 | 103.0 | 72.7 |
| TreeSize Free 4.8.1 | Drive | 428.9 | 418.8 | 382.2 | 371.7 |
| TreeSize Free 4.8.1 | Folder | 133.4 | 128.8 | 86.9 | 82.6 |

The working set counts resident pages, including shared libraries and mapped files. Private
commit counts memory Windows has agreed to back for the process. The measures overlap.
SpaceTide maps large index and treemap buffers to temporary files and releases cold pages.
Windows may still cache them. On a direct launch, rendering acceleration and some background
preparation can start on first input. These results describe an untouched scan. Browsing
the tree or using file tools can increase memory use.

SpaceTide Free’s median peak private commit changed from 250.6 to 229.5 MiB on the drive
and from 155.2 to 86.5 MiB on the folder. SpaceTide had the lowest median peak private commit in both tests.
The gap to TreeSize Free on the folder was just 0.4 MiB, smaller than the variation between runs.
Five seconds after results, WinDirStat held the least private commit at 72.7 MiB. SpaceTide held
82.2 MiB, down from 141.9 MiB in 1.3.3.

[All 48 runs (CSV)](https://www.spacetide.app/scan-times-1.4.0.csv) · [Test method](https://www.spacetide.app/scan-method-1.4.0.txt)

## Scan and export

The full version of SpaceTide took 40% of WizTree’s time to scan and export this folder on this PC.
Both programs ran without administrator rights on the same NTFS folder, with a warm filesystem cache. Each number includes process startup, scanning, CSV writing
and exit. This measures the entire command, not an isolated scan of the NTFS file table.

| Windows app | Elapsed milliseconds in order | Median |
| --- | --- | ---: |
| SpaceTide 1.4.0 | 155, 163, 156, 155, 155, 155, 165, 158 | **155.5 ms** |
| WizTree 4.34 | 398, 395, 392, 392, 384, 390, 395, 392 | **392 ms** |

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
