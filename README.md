<div align="center">

<img src="src/Spacetide/Assets/app.png" width="96" alt="" />

# SpaceTide

[**Fastest of four apps on our test PC**](docs/benchmarks.md#desktop-scan-times) · SpaceTide Free 1.4.0 reached results in **1.41 s** on a 3.3 TB drive and **0.52 s** on a folder of 250,000 files. It also had the lowest median peak working set in both tests.

[**50,000 files scanned and exported to CSV in 155.5 ms vs. 392 ms for WizTree**](docs/benchmarks.md#scan-and-export) · Median of eight runs without elevation. Results vary by system and workload.

Explore a drive in **15 linked views**. Search as you type, track what grew, find duplicates,
rename batches with undo and copy with read-back verification, all in one offline Windows app.

[**New in 1.4.0**](#watch-your-drive-over-time) · Choose which drives to watch, follow changes over time and explore a new 3D pie chart.

[**20,000 small files copied and verified in 0.94 s**](#copy-speed) · [**20,000 files renamed in 1.02 s**](#desktop-benchmarks) · [**Under 90 MiB of private memory browsing a saved scan of 3 million entries**](docs/how-it-works.md#memory-while-browsing-a-large-scan)

[**Official website**](https://www.spacetide.app) · [**Get the app**](https://www.spacetide.app/get) · [**What’s new in 1.4.0**](https://github.com/zitahdev/SpaceTide/releases/tag/v1.4.0) · [**Build from source**](#build-it-yourself) · [**User guide**](docs/user-guide.md)

![Windows 7 SP1 to 11](https://img.shields.io/badge/Windows-7%20SP1%20to%2011-0078D4)
[![License: FSL-1.1-MIT](https://img.shields.io/badge/license-FSL--1.1--MIT-green)](LICENSE.md)
[![Donate](https://img.shields.io/badge/donate-PayPal-00457C?logo=paypal&logoColor=white)](https://www.paypal.com/donate/?business=support%40zitah.dev&item_name=SpaceTide&currency_code=USD)

</div>

![SpaceTide Explore with the folder tree above a treemap showing free space and files colored by extension](docs/screenshots/explore-default.png)

Explore starts with the folder tree above the treemap. Drag the divider, rearrange charts or click a column to sort. SpaceTide saves your layout automatically.

[Three linked charts](docs/screenshots/explore-charts.png) · [Modern light](docs/screenshots/explore-sunburst-light.png) · [Classic dark](docs/screenshots/explore-classic.png) · [Pie chart](docs/screenshots/explore-pie.png) · [Copy / Move](docs/screenshots/copy-move.png) · [All screenshots](docs/screenshots)

## Copy speed

We copied 20,000 files of 50 bytes each in 20 folders on one SSD. SpaceTide read each copy back
during the transfer. All nine runs passed a separate byte-for-byte comparison afterwards.

| Method | Run 1 | Run 2 | Run 3 | Median |
| --- | ---: | ---: | ---: | ---: |
| SpaceTide with verification | 1.28 s | 0.94 s | 0.91 s | **0.94 s** |
| Robocopy `/E /MT:16` | 1.63 s | 1.59 s | 1.57 s | **1.59 s** |
| File Explorer copy operation, window hidden | 20.18 s | 20.23 s | 20.66 s | **20.23 s** |

[Desktop test setup](#desktop-benchmarks) · [Repeat the test](docs/benchmarks.md#run-it-yourself) · [More file sizes](docs/how-it-works.md#copying-and-moving-fast)

<details>
<summary><strong>Why SpaceTide</strong> · scan history, safety and privacy</summary>


- **Fast first scan, faster refresh.** Fast scan reads the NTFS file table directly with administrator rights.
  F5 can read just the changes on supported drives. Browse folders, charts and search results from the same scan.
- **A timeline for your disk.** Compare two saved scans to pinpoint which folders grew. Catch a cache gaining a few
  gigabytes every week even when no individual file stands out.
- **Fast copies you can check.** Copy / Move verifies each copy by default. A cross-drive move checks the copy
  before removing the original. Pause or stop a job and review anything that couldn't be transferred.
- **Low memory while exploring.** Saved scans use file-backed storage. Browse a large scan without loading a separate
  copy of every file name for every chart.
- **Control over file changes.** Review the list and deletion method first. Recycle Bin is the default.
  **Settings → History and data** keeps a paginated history of renames and moves with Undo for verified items.
  Keep all runs or set a limit. The action log records moves and removals. Permanent deletions have no Undo.
  Nothing inside the Windows folder can be deleted. In Explore and when adding items to Delete, a blue shield on a drive,
  folder or file icon means SpaceTide blocks deletion. Adding items to Rename skips drives and protected folders
  as rename targets. Tick **Files inside** or **Folders inside** to add eligible items inside them.
  This includes ordinary files and subfolders on the Desktop and inside installation folders. Hover over the icon to see why.
- **Private.** No account, no ads and no telemetry. Scans and saved results stay on your PC.
- **Small.** One executable for Windows 7 SP1 through Windows 11. Install it, or run it portable from any folder.
- **Home and work.** Build the full app from this source for free or buy the signed downloads once.

</details>

## In action

<table>
<tr>
  <td width="50%" valign="top">
    <img src="docs/screenshots/copy-move.png" alt="Copy queue and verification options" width="100%"><br>
    <strong>Copy / Move.</strong> Queue files and folders together. Sort moved files into subfolders by kind, year, year and month, or a custom pattern. Pause, resume and verify each copy before removing an original.
  </td>
  <td width="50%" valign="top">
    <img src="docs/screenshots/explore-sunburst-light.png" alt="Modern light theme with a sunburst" width="100%"><br>
    <strong>Explore.</strong> Follow a folder from the tree to the chart. Switch between modern light, dark and compact Classic layouts.
  </td>
</tr>
</table>

<details>
<summary><strong>See all features and screenshots</strong></summary>

<table>
<tr>
  <td width="50%" valign="top">
    <img src="docs/screenshots/explore-treemap.png" alt="Treemap of a made-up drive" width="100%"><br>
    <strong>Explore.</strong> Choose from fifteen views of the same folder, including sunburst, pie, 3D pie, treemap, folder map, icicle, bars, bubbles, flow, squares, scatter, name cloud, timeline, file sizes and kinds. Choose <strong>Add chart</strong> at the top right of the chart area to compare up to four views beside, above or below the folder tree. The charts fit the available space as you resize the window. Each has its own labels, colour mode and depth where supported. Open any chart full screen or export its image. Export the full scan to CSV from Overview or Explore, or export the current folder with Explore filters applied. Hide folders and files by name, size or age without scanning again, zoom with the mouse wheel, or close the charts to see the folder tree on its own. In <strong>Tree options</strong>, show free and unaccounted space on whole drives or browse hard links and see which name counts toward the total.
  </td>
  <td width="50%" valign="top">
    <img src="docs/screenshots/search.png" alt="Search results across a drive" width="100%"><br>
    <strong>Search.</strong> Search the Explore scan as you type. Use words in any order, <code>*.mp4</code>, regular expressions and filters such as <code>size:&gt;1gb</code>, <code>date:7days</code>, <code>ext:mp4;mkv</code> and <code>path:</code>. Remove filters from the <strong>Filtered by</strong> bar or its compact menu when space is tight. Choose <strong>All matches</strong> to export filtered results across all pages to CSV. Ctrl+F opens Search from any page.
  </td>
</tr>
<tr>
  <td width="50%" valign="top">
    <img src="docs/screenshots/growth.png" alt="The Changes page" width="100%"><br>
    <strong>Changes.</strong> Click or drag the From and To markers to see which folders grew or shrank between two scans. Day shows the calendar date of the current scan.
  </td>
  <td width="50%" valign="top">
    <img src="docs/screenshots/rename.png" alt="The Rename page" width="100%"><br>
    <strong>Rename.</strong> Combine rules, preview each step on a selected item and save your own presets. Type <code>{</code> in a new name for suggestions with examples. The in-app guide explains Windows dates, sequence numbers, photo or video dates and song tags. Rules that need details inside files automatically sample a few examples. Choose <strong>Preview all names</strong> to check the rest before renaming. Rename folders and their contents separately. Fix or disable a failed rule before continuing. Undo checks the items and the availability of their original names.
  </td>
</tr>
<tr>
  <td width="50%" valign="top">
    <img src="docs/screenshots/cleanup.png" alt="The Cleanup page" width="100%"><br>
    <strong>Cleanup, Duplicates, Apps &amp; games.</strong> Caches, temporary files, developer build folders and Windows' bigger options such as the hibernation file and Windows.old, each explained before anything goes. Duplicates checks the selected locations for current files. Choose <strong>Use existing scan</strong> to reuse scanned locations and read only missing ones. Matching contents are checked now. Open <strong>Show filters</strong> to set a minimum file size. Copies are compared byte for byte before they are removed or replaced with a hard link. Installed apps and Steam, Battle.net and Epic games show their real size, with an Uninstall button.
  </td>
  <td width="50%" valign="top">
    <img src="docs/screenshots/recover.png" alt="The Recover page" width="100%"><br>
    <strong>Recover.</strong> Deleted files from the Recycle Bin, the drive's own records, Windows restore points and free space. Each file is read in full and checked against its file type before it is called complete. Files are restored to another drive, never the one being read.
  </td>
</tr>
<tr>
  <td width="50%" valign="top">
    <img src="docs/screenshots/drive-health.png" alt="Drive health for an NVMe SSD" width="100%"><br>
    <strong>Drive health.</strong> Temperature, wear, power-on hours and link speed for each drive. You get a verdict with its reasons, advice in plain words and a 15 to 30 second speed test, without administrator rights.
  </td>
  <td width="50%" valign="top">
    <img src="docs/screenshots/permission-report.png" alt="NTFS permission report" width="100%"><br>
    <strong>Permissions.</strong> The owner and access rules of a file or a whole folder tree. Filter allow and deny entries by account or right, and export them to CSV, Excel, HTML or text.
  </td>
</tr>
<tr>
  <td width="50%" valign="top">
    <img src="docs/screenshots/largest-files.png" alt="Largest files filtered to old videos" width="100%"><br>
    <strong>Largest files.</strong> See the biggest files in the Explore scan. Filter by kind, last change, name or size. Select files to delete, rename or move. Send <strong>All matches</strong> or just <strong>This page</strong> to Rename or Copy / Move. Export all matching files to CSV across every page.
  </td>
  <td width="50%" valign="top">
    <img src="docs/screenshots/overview.png" alt="Overview of three drives" width="100%"><br>
    <strong>Overview.</strong> Every drive, how full it is and what fills it. Scan several drives and folders together as one set, and watch results appear while the scan runs.
  </td>
</tr>
</table>

**Also in the app:**

- **Page layouts** are saved separately. Drag a divider to give an independent pane more space.
  Toolbars and filters fit their contents automatically. Choose **Arrange layout**
  in the title bar to move sections, for example to put Rename rules above the file list. As you drag,
  both sections slide into their proposed positions. In Explore, drag the tree or charts to a page edge,
  including the margin. Release to place them and choose **Done** above the page. The cards on Changes
  fit their contents and scroll together, even after you reorder them.
- **Table columns** resize independently, including the rightmost column. Drag a divider to set its width, or
  double-click to restore its automatic width. Click **Size Proportion** to sort by the bars.
- In **Delete**, choose **Add files or folders…** to tick files and folders in one list, search it by name and size, and review the **Items to add** before adding them. Each folder includes its contents. Search reuses completed scans and asks before scanning missing locations.
  Folder review shows live file and folder counts with Pause and Stop. The list shows each folder's size and contents.
  Recycle or permanently delete the selected items, with optional file overwriting and verification.
- **Themes** include seven dark and seven light palettes plus **Classic** and **Classic dark** for square corners,
  thin borders and compact lists. SpaceTide can also follow Windows. Ctrl with + or − resizes all text.
  In **Settings → Appearance**, preview SpaceTide, Outline and Pixel icons, choose sidebar icon colors,
  and set the task animation and progress bar separately.
- **Copy paths** from file lists with Ctrl+C or use Ctrl+Shift+C to quote each path. Right-click for names or containing folders.
- In **Explore**, **Search** and **Largest files**, right-click files or folders and choose **Compress** to
  review five presets or choose **Remove compression**. **Sparsify…** frees blocks filled with
  zeros. Both work on local NTFS files. **Windows Explorer menu…** opens the commands provided by Windows
  and installed apps for the selection.
- Right-click files or folders and choose **Add to ignore list** to exclude them from results and file tools.
  Manage full paths in **Settings → Ignore list**. A folder covers everything inside it. Saved scans keep the full index.
- In **[Settings](docs/user-guide.md#settings)**, search all nine sections at once. Press Enter to go to the first match.
- **Classic treemap** in Settings → Charts puts shaded tiles below the tree, with colors for file extensions.
- **Live previews** in Settings show folder bars, bold folder names, file sizes and dates as you adjust them.
- **Scheduled scans** preview the next three checks, including hourly intervals. From the notification area,
  SpaceTide can warn you about rapid growth or low free space. The warning threshold defaults to 10%.
- SpaceTide can scan **Linux (WSL) distros**, and as administrator it reads **exFAT and FAT** drives directly.
- **Analyze with SpaceTide** can be added to File Explorer's right-click menu, and charts can be saved as PNG images.
- Under **Settings → General**, enable **Copy and move in File Explorer** to transfer a file or folder in a separate window.
- Opening SpaceTide again brings its existing window forward, even from the tray. Folders opened from File Explorer are scanned in that window.
- A **command line** finds, ranks and exports from scripts, and checks drive health:

```powershell
SpaceTide.exe --find "*.mp4 size:>1gb" D:\ --top 20 --csv videos.csv
SpaceTide.exe --largest C:\Users --top 20
SpaceTide.exe --drives
```

</details>

## Watch your drive over time

Watch disk usage rise and fall like the tide. In the full app, go to **Settings → Scheduled scans**,
choose drives and check them every 1, 6, 12 or 24 hours, or set a daily, weekly or monthly time.
You can start SpaceTide in the system tray when you sign in to Windows. Both options are off by default.
**Scan history** in this section lists scheduled runs and their outcomes.

Turn on **Record every scan** to plot folder sizes in **Changes**. Each unchanged check adds a point at
the same height. Pick two points to see which folders grew or shrank. The highlight follows the measured
line and respects reduced motion. Manual scans and the new 3D pie are also available in SpaceTide Free.

| [Scheduled scans](docs/user-guide.md#settings) | [Changes over time](docs/screenshots/growth.png) | [3D pie](docs/screenshots/explore-pie3d.png) |
| --- | --- | --- |
| ![Selected drives and the next three checks](docs/screenshots/schedule.png) | ![Disk usage with two points selected](docs/screenshots/growth.png) | ![Projected slices showing folder sizes](docs/screenshots/explore-pie3d.png) |

## How it compares

| Median time and peak working set | 3.3 TB drive (admin) | 250,000 files (standard user) |
| --- | ---: | ---: |
| SpaceTide Free 1.4.0 | 1.41 s · 365.7 MiB | 0.52 s · 101.6 MiB |
| WizTree 4.34 | 6.56 s · 2,282.3 MiB | 1.03 s · 161.4 MiB |
| WinDirStat 2.9.3 | 7.29 s · 2,062.8 MiB | 0.56 s · 124.2 MiB |
| TreeSize Free 4.8.1 | 23.72 s · 428.9 MiB | 1.81 s · 133.4 MiB |

Medians from launch to results on one Windows 11 PC, with four drive runs and eight folder runs
per app. Windows tracked the peak working set through five seconds after results. This includes
shared and mapped pages. On the folder, SpaceTide Free’s peak private commit fell from 155.2 MiB
in 1.3.3 to **86.5 MiB**. SpaceTide had the lowest median peak private commit in both tests.
On the folder the peak was only 0.4 MiB below TreeSize Free. Five seconds after results,
WinDirStat held less private memory than SpaceTide (72.7 vs. 82.2 MiB). Detection delays can affect small time differences.
[Method and measurements](docs/benchmarks.md#desktop-scan-times) · [Comparison charts](https://www.spacetide.app/benchmarks#scan-times)

[WizTree](https://diskanalyzer.com/) is free for personal use. Both tools can read the NTFS Master File Table
directly and show a treemap. [WizTree’s duplicate search](https://diskanalyzer.com/guide) matches names and sizes,
with an optional date check. SpaceTide compares file contents and can show which folders grew between two scans.

WinDirStat maps a drive for free, and TreeSize ranges from a free treemap to reporting for IT teams. SpaceTide also
keeps a history of your scans, so you can trace a full drive back to whatever grew.

| | SpaceTide | WinDirStat | TreeSize Free | TreeSize (paid) |
| --- | :---: | :---: | :---: | :---: |
| Map disk usage | ✅ 15 linked views | ✅ Treemap, sunburst, flame graph | ✅ Treemap | ✅ Treemap and charts |
| See which folders grew between two scans | ✅ Any two scans | ◐ Reopen a saved scan | ❌ | ✅ Saved scans |
| Find duplicate files by content | ✅ Full hash, then byte for byte | ✅ Hashes | ❌ | ✅ Checksums |
| Inspect NTFS permissions | ✅ | ✅ | ❌ | ✅ Personal and Pro |
| Use at work | ✅ Included | ✅ GPL license | ❌ Private use only | ✅ Business license |
| Price | $10 once, or build it yourself | Free | Free | Annual, or perpetual for Personal |

✅ included · ◐ limited · ❌ not included. Competitor details are from their own websites, checked on
1 December 2026. The [comparison pages](https://www.spacetide.app/compare) list the sources and say where
each tool is the better choice. Corrections are welcome.

<details>
<summary>Coming from another tool?</summary>


| If you use | SpaceTide adds |
| --- | --- |
| [WizTree](https://www.spacetide.app/wiztree-alternative) | Compare two scans, verify duplicates by content and switch among fifteen chart views. |
| [WinDirStat](https://www.spacetide.app/windirstat-alternative) | Size changes between any two scans, ranked by growth, then a previewed batch move or rename of what you find |
| [TreeSize](https://www.spacetide.app/treesize-alternative) | Scan history, duplicates, permissions, scheduled scans and the command line in one $10 app, at home and at work |
| [SpaceSniffer](https://www.spacetide.app/spacesniffer-alternative) | Fourteen more charts beside the treemap, a sorted list that stays in step, and every scan kept for comparison |
| [Everything](https://www.spacetide.app/everything-search-alternative) | Sizes beside every result, a chart one click away, and rename, move or sort of all results at once, with undo |
| [Bulk Rename Utility](https://www.spacetide.app/bulk-rename-utility-alternative) | Ordered rules with a live preview of each step, renaming search results from anywhere on the drive, and undo later |
| [Recuva](https://www.spacetide.app/recuva-alternative) | Each file checked by the rules of its type before it is called complete, with Windows restore points as another source |
| [CrystalDiskInfo](https://www.spacetide.app/crystaldiskinfo-alternative) | A verdict with its reason, plain advice on what to do, and a built-in speed test, without administrator rights |
| [CCleaner](https://www.spacetide.app/ccleaner-alternative) | Every cleanup item explained before it runs, no registry cleaner, no background service, no subscription, and a view of where the rest of the space went |

</details>

## Desktop benchmarks

We ran these tests and the [small-file comparison](#copy-speed) on December 15, 2026 with the 1.3.3 developer build
on Windows 11, a 16-core Ryzen 9 9950X3D and a Samsung 990 PRO NVMe SSD formatted as NTFS.
The times below are medians from tests with generated data. [See the methods and individual runs](https://www.spacetide.app/benchmarks#method).

| Time | Workload |
| ---: | --- |
| **348 ms** | Scan a generated NTFS index with 2 million records. This measures the scan engine alone. |
| **2.3 ms** | Find 1,764 matches for “report final” among 3 million names in memory. Each run used the fastest of five attempts. |
| **1.02 s** | List, plan and rename 20,000 files across 20 folders, including 17.9 ms to plan the names. |
| **0.67 s** | Copy and verify 10,000 files of 16 KiB each on the same SSD. |

**Memory on a saved scan of 3 million entries.** In six runs through Explore, Search and Largest files,
peak private working set was 85.1–88.5 MiB. Including shared and mapped pages, the median peak was 216.2 MiB
in three measured runs. Fresh scans and large file operations can use more. [See the measurements](docs/how-it-works.md#memory-while-browsing-a-large-scan).

Results depend on the drive, workload and PC. More than 1,600
automated checks cover scanning, search, file changes and recovery. [Run them locally](CONTRIBUTING.md#testing-a-change).

In two tests with about 5.79 million files and folders in Rename, **Clear list** reduced private memory from
about 2 GiB to 135 MiB within four seconds. [Test setup and results](docs/how-it-works.md#clearing-a-drive-in-rename).

## Display language

SpaceTide follows the Windows display language when supported. Choose **Settings → General → Display language**
to override it, then restart. English is the fallback. The 24 preview translations are Arabic, Bengali, Chinese
(Simplified), Czech, Dutch, French, German, Hindi, Indonesian, Italian, Japanese, Korean, Malay, Persian, Polish,
Portuguese (Brazil), Russian, Spanish, Swedish, Thai, Turkish, Ukrainian, Urdu and Vietnamese.

The packs work offline. Only the selected translation and its English lookup keys are decompressed. Some messages,
including technical details and command-line output, remain in English. The window layout stays left to right.
Please report mistranslations with the language and page name, leaving out personal file names and paths.

## Get SpaceTide

Ready-to-run downloads come from **[www.spacetide.app](https://www.spacetide.app/get)**:

- **[SpaceTide Free](https://www.spacetide.app/get).** Scan your own drives with every chart, Search, Largest files, duplicates, Drive health and scan
  history, to see what grew. Rename or restore up to 10 items per run, copy or move up to 10 files
  (1 GB total), and delete or clean up to 1 GB per run. NTFS compression, decompression and sparse file
  operations have the same 10-file, 1 GB limit. Whole-folder moves and Explorer transfers require the full app.
- **SpaceTide, US$10 once.** The full app makes those changes without a limit and adds scheduled scans, exports and
  the command line. Every update is included. It comes as an installer or a portable ZIP, with a 30-day refund.

SpaceTide starts with your own permissions and offers to restart as administrator, which Fast scan on supported drives
needs; the standard scanner is slower. Turn off **Show reminder at startup** to skip that offer, or turn on **Start as
administrator** in Settings to have Windows ask at every start. Almost everything works either way. Searching a drive's
own records and free space for deleted files needs administrator rights.

## Support SpaceTide

If SpaceTide saves you time, [donate what it’s worth to you with PayPal](https://www.paypal.com/donate/?business=support%40zitah.dev&item_name=SpaceTide&currency_code=USD).
You choose the amount. [Feedback and bug reports](https://github.com/zitahdev/SpaceTide/issues) help too.

## Build it yourself

**This builds the full app for free.** You only need Windows and Microsoft’s build tools.

1. Install [Visual Studio Community](https://visualstudio.microsoft.com/vs/community/) with **.NET desktop development** selected.
2. Choose **Code → Download ZIP** above. Extract it and open **Spacetide.sln**.
3. Select **Release** in the toolbar. Choose **Build → Build Solution** (Ctrl+Shift+B).
4. Open `src\Spacetide\bin\Release\SpaceTide.exe` in the extracted folder.

<details>
<summary><strong>Prefer PowerShell?</strong> Build with Git and one script</summary>

Install [Git](https://gitforwindows.org/) and [Build Tools for Visual Studio](https://visualstudio.microsoft.com/downloads/)
with **.NET desktop build tools**, or use the Visual Studio installation above.

```powershell
git clone https://github.com/zitahdev/SpaceTide.git
cd SpaceTide
.\build.ps1
.\src\Spacetide\bin\Release\SpaceTide.exe --no-elevate
```

The project targets .NET Framework 4.8. Once you have the tools and source, the build works offline without NuGet.

</details>

<details>
<summary>Project layout, test builds and packaging</summary>

The result is the same single executable. The website, checkout and signing tools are separate from the app.

| Folder | Where to start |
| --- | --- |
| [Core](src/Spacetide/Core) | Drive scanning, file trees, search, [copy engine](src/Spacetide/Core/Copy) and file operations |
| [UI](src/Spacetide/UI) | WPF [pages](src/Spacetide/UI/Views), shared controls and themes |
| [Cli](src/Spacetide/Cli) | Command-line tools, [tests](src/Spacetide/Cli/Tests) and benchmarks |
| [docs](docs) | User guide, implementation notes, measurements and screenshots |


| Command | What it makes |
| --- | --- |
| `.\build.ps1 -Configuration Debug` | A debug build in `src\Spacetide\bin\Debug\` |
| `.\build.ps1 -Tests` | A developer copy in `src\Spacetide\bin\Tests\` that includes the automated tests. [Run the tests](CONTRIBUTING.md#testing-a-change). |
| `.\build.ps1 -Package` | The installer, portable ZIP and SHA-256 checksums in `dist\`. Needs [Inno Setup 6](https://jrsoftware.org/isdl.php). |

Copies you build yourself are unsigned. To keep a development build's settings and scans apart from an installed copy,
set `SPACETIDE_DATA` to a separate folder first. The [contributor guide](CONTRIBUTING.md#build-and-run) covers the rest.

</details>

## Learn more

- [User guide](docs/user-guide.md): every page of the app, with examples
- [How the scanners work](docs/how-it-works.md): Fast scan, the change journal, recovery and drive health
- [Contributing](CONTRIBUTING.md): the source map, building, testing and screenshots
- [Changelog](CHANGELOG.md): what changed in each release
- [Security and privacy reports](SECURITY.md): how to report a problem privately

## Code signing policy

Zitah LLC signs SpaceTide's Windows downloads, including SpaceTide Free. The [release policy](docs/RELEASING.md) explains
who reviews the source, how downloads are built and how to check a signature.

## License

SpaceTide's source code is public under the [Functional Source License (FSL-1.1-MIT)](LICENSE.md). You may read,
build, change and use it at home or at work, but not sell it or offer it in a competing commercial product. Each
release also becomes MIT-licensed two years after it comes out. The icon and xxHash licenses are in the
[third-party notices](THIRD-PARTY-NOTICES.txt).
