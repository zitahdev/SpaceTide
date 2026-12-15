# SpaceTide performance tests

## Scan and export

**Full drive.** On 15 December 2026, SpaceTide 1.3.1 reported **1.6 seconds** for one
elevated Fast scan of a 3.3 TB NTFS system drive (rounded as displayed). We used the signed Windows
app with `--find <unique-name> C:\ --method mft --top 1 --out result.txt` and recorded the scan time
separately from the search. This excludes startup and drawing the interface. Cache state was uncontrolled.
Drive capacity describes the volume, not bytes read. Fast scan reads filesystem metadata.

**Same-folder comparison.** SpaceTide completed the following scan and CSV export in about
one third of WizTree’s time on this PC. Both programs ran without administrator rights on the same
NTFS folder, with a warm filesystem cache. Each number includes process startup, scanning, CSV writing
and exit. This measures the entire command, not an isolated scan of the NTFS file table.

| Windows app | Elapsed milliseconds in order | Median |
| --- | --- | ---: |
| SpaceTide 1.3.1 | 166, 173, 185, 157, 166, 161, 167, 157 | **166 ms** |
| WizTree 4.34 | 502, 503, 482, 496, 482, 504, 462, 490 | **493 ms** |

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
