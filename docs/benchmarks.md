# Copy performance · SpaceTide 1.2.0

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
