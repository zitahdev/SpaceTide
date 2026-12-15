# How SpaceTide works

This page is for the curious and for contributors: how the scanners work, how a refresh stays correct, and the
measurements behind the speed claims. For building and changing the code, see [CONTRIBUTING.md](../CONTRIBUTING.md).

- [Two scanners](#two-scanners)
- [Measurements](#measurements)
- [What is stored on your PC](#what-is-stored-on-your-pc)
- [Installed games and shared folders](#installed-games-and-shared-folders)
- [Refreshing a standard scan](#refreshing-a-standard-scan)
- [Refreshing a Fast scan](#refreshing-a-fast-scan)
- [Why there is no kernel driver](#why-there-is-no-kernel-driver)
- [Renaming many files, fast](#renaming-many-files-fast)
- [Regular expressions in Search](#regular-expressions-in-search)
- [Filters in Search](#filters-in-search)
- [Finding and restoring deleted files](#finding-and-restoring-deleted-files)
- [Drive health and speed](#drive-health-and-speed)
- [The program itself](#the-program-itself)
- [Checking it on your own PC](#checking-it-on-your-own-pc)

## Two scanners

**Fast scan** (NTFS drives, administrator rights) reads the file system's own index of every file - the NTFS
Master File Table - as raw sectors, in large reads on several threads, and rebuilds the folder tree in memory.
It never opens a folder. When the volume is one plain stretch of one disk and both routes return the same bytes,
it reads straight from the physical disk underneath the volume, which is faster; on BitLocker, striped or
mirrored volumes it stays on the volume, and if the direct read fails half-way it starts again through the volume.

**Fast scan of exFAT and FAT drives** (USB sticks, SD and camera cards, external disks; administrator rights).
FAT keeps no table of every file: each folder's entries lie in that folder's own clusters, wherever they are on
the drive, with the sizes and times in the entries. So this reader also goes folder by folder, but it reads the
clusters itself, read-only, instead of asking Windows to open each folder. It reads one level of folders at a
time: first the first 4 KB of every folder on the level (a folder of a few files fills a few hundred bytes of a
cluster that may be 128 KB), then more of the folders that go on - their full clusters in one go, their last
cluster in growing steps, since nothing says where in it a folder ends - in the order they lie on the drive: 32
reads at once on an SSD, a few on a USB stick or a card, one at a time and neighbours merged on a spinning disk.
It reads the disk under the volume, as Fast scan of NTFS does, when the first 64 KB read the same both ways: a
mounted FAT or exFAT volume answers reads of itself one at a time (measured: 32 reads at once took as long as one
after another), the disk many at once - the difference between 0.12 ms and 0.03 ms a read on the test drive below. It follows the file allocation table for folders that are in pieces (the pieces of the table a level needs are
fetched together, before the level is read), joins
long names (and 8.3 names stored in lower case) as Windows does, checks exFAT's entry-set checksums, and turns
FAT's local times into UTC as Windows does. A scan of one folder reads only the folders on the way to it, then
that folder's tree. Anything that does not add up - a boot sector that is not FAT, a chain that loops or leaves
the volume, two folders sharing clusters - and the drive is read the standard way instead; damaged entries are
left out and counted. The fixtures write made-up FAT12, FAT16, FAT32 and exFAT volumes with every kind of entry
and check each one is read back as written; `--check-fat X:` compares the Fast scan of a real drive with its
standard scan, entry for entry.

**Standard scan** (everyone, every file system) lists folders on every processor core at once with large kernel
buffers (`NtQueryDirectoryFile`), opening each folder relative to its parent's handle.

How far that goes was measured on a desktop PC (Ryzen 9 9950X3D, 32 threads; C: on an NVMe SSD with 2.84 million
files in 441,000 folders, all of it in Windows' memory already; no administrator rights;
`--bench C:\ --method enum --threads N`):

| Threads | The scan | Processor time used |
|---|---|---|
| 1 | 19.0 s | 19 s, 95% of it inside Windows |
| 2 | 11.4 s | 24 s |
| 4 | 7.3 s | 28 s |
| 8 | 6.2-7.5 s | 33-41 s |
| 16 | 6.6 s | 38-39 s |
| 32 | 6.6-8.1 s | 38-50 s |
| 64 | 6.5-6.9 s | 40-41 s |

(Timed again later on that PC with 32 threads, on a folder of 3.87 million files in 992,000 folders: 9.8 to
10.3 s, 91% of the processor time inside Windows; of the threads' 319 seconds, 182 went into opening folders and
94 into closing them. Nothing new was found to take out.)

Where the opening goes was looked at once more on 1 December 2026 (same PC, `C:\Windows`, 69,000 folders; these
runs were made from inside another app's sandbox, which adds a filter of its own to every folder opened, so take
the absolute figures with care). A folder's sub folders are opened as soon as it is listed, relative to it, up to
4,096 at a time; the rest are opened later by their whole path. WinSxS alone has tens of thousands, so 54,367 of
the 69,000 (79%) were opened by their whole path, and that took 16 of the threads' 23 seconds - time the
benchmark's account of the threads had not shown until then (it does now). Opening every folder relative to its
parent instead - the parent kept open until its last sub folder was opened, never more than 101 at a time - made no
difference: the time moved into the relative opens, 22-23 s of 25 (scan 847-914 ms against 889-933 ms before,
medians of seven runs in turn 927 against 915 ms). On one thread, with nothing else running, the two cost the same
(`--bench-open`: 28-31 µs by path, 26-30 µs relative to the parent, 21 µs by file id; listing 13 µs): what costs is
the number of threads waiting at once inside Windows' open, not the path. So it was left as it is. Fewer threads
did better on this folder (8 threads 637-678 ms, 32 threads 815-1,084 ms with the PC quiet) and about the same on a
2.4-million-entry user folder (8 threads 7.0-8.2 s, 16 threads 7.7-9.7 s, 32 threads 7.7-9.9 s); with the sandbox's
filter in every open and folders that were all in memory, that is not enough to change the number of threads.

What did change: a scan of a whole NTFS drive or folder used to read the change journal's history first (the files
being written right now) and only then start listing. The journal's position is still taken before anything is
listed; its history is read alongside the listing, as Fast scan does: 16-37 ms (248,000-257,000 records on C:) that
no longer come before the first folder is opened.

Past four threads, more of them buy nothing but processor time. The work is Windows' own: of the one thread's 18.7
seconds, opening the folders took 9.7, listing them 5.9 and closing them 1.9; our code is one to five seconds of
processor time in any row. With 32 threads, 140-155 of their 246 thread-seconds are spent waiting inside the call
that opens a folder - something on that path lets only a few through at a time. Which lock it is we did not find
out. Later comparisons on two fixed NTFS NVMe drives led to a lower automatic limit for those drives
([drive and undelete scan measurements](#drive-and-undelete-scan-measurements)). Fast scan reads the index directly.

**Other file systems** - ReFS (a Dev Drive is one), network drives, optical discs - are read the standard way. For
ReFS that is not for want of looking: Microsoft's documentation lists the calls that hand out a file system's own
records (`FSCTL_ENUM_USN_DATA`, `FSCTL_GET_NTFS_FILE_RECORD`) as for NTFS only, and we found no published
description of how ReFS lays its tables out on the disk. Reading a format by guesswork is how a scanner shows wrong
sizes, so it is left alone. (How long a standard scan of a ReFS drive takes has not been measured: no drive here
has one.)

File systems Windows cannot mount at all - ext4, Btrfs, XFS, a Mac's APFS - are not read. A reader for each would be
a parser of its own that has to get sizes right, for drives few people attach to a Windows PC, and what it found
could only be looked at: nothing else in the app could act on it.

**Linux distros (WSL)** are the Linux files people do have on Windows, and they are read - by the distro itself. WSL 2
keeps a distro in an ext4 file system inside one disk file (`ext4.vhdx`) on NTFS, which a scan of the Windows drive
shows as that one file. Only the running distro can read what is in it; Windows shows its files at
`\\wsl.localhost\<name>` by asking it (as a network drive whose file system it calls 9P).

- **What needs nothing started.** Which distros there are, and where each one's disk file is, is in the registry
  (`HKCU\Software\Microsoft\Windows\CurrentVersion\Lxss`); how large the file has grown is asked of the file. Overview
  shows a card per distro from that alone.
- **Looking inside starts the distro, so only a click does it.** Nothing else in the app goes near
  `\\wsl.localhost`: not opening a saved scan of a distro at start, not the checks in the background, not a schedule,
  not the notification-area icon's tooltip. A saved scan of a distro stays as it was until F5.
- **Not folder by folder through `\\wsl.localhost`.** That view has everything mounted into the distro in it as well:
  every Windows drive (under `/mnt`), this PC's drivers, `/proc`, `/sys`. A standard scan of Docker Desktop's small
  distro through it counted the Windows drives a second time and had not finished after two minutes.
- **One command in the distro writes the list instead**: `find <folder> -xdev`, which stays on one file system, with
  each entry's kind, length, 512-byte blocks, time, inode and number of names. Where find can write that line itself
  (GNU's `-printf`: Ubuntu, Debian, Fedora) it does; elsewhere `stat` writes it (BusyBox: Alpine, Docker Desktop's
  distro). It is given to the distro's `sh` on its standard input, so no folder name has to survive a command line. It
  runs as root, as a Fast scan runs as administrator, and only reads.
- **What the list is turned into.** Every line becomes an entry of the tree as it arrives. A file with several names
  is counted once (by inode); a file with holes takes its blocks, not its length; what is mounted from another file
  system - a Windows drive, `/proc`, the file `/init` every WSL 2 distro has - is named, takes no room, and is not gone
  into, and neither is the same disk mounted a second time (find does go in there, and everything in it has been
  counted where it is). A scan of a whole distro reports the other disks it found mounted (Docker keeps its images on
  one; `wsl --mount` adds more), and Overview offers a look inside each.
- **View only.** Nothing inside a distro can be deleted, renamed, moved or replaced by links from SpaceTide: Linux has
  its own rules about who may change a file, and nothing deleted there reaches the Recycle Bin. On the Windows side a
  distro's disk file cannot be deleted from the app either - it is the whole distro - and neither can a folder with
  that file anywhere inside, which would take it along. Docker Desktop keeps its images, containers and volumes on a
  second disk file (`docker_data.vhdx`) that WSL has no record of; it is known by where Docker puts it, in `disk`
  beside the `main` folder of its distro, and is protected the same way. A distro's folder moved to another drive
  and linked back (a junction) is on WSL's record under the link, and found by a scan of that drive under the path
  the drive has it: so each recorded path is also asked of its drive (`GetFinalPathNameByHandle`, on a handle opened
  for nothing but the name), and so is the place a scan was started at, for a scan started through a link or a
  `subst` letter. Nothing on a network or inside a distro is asked - one may not answer, the other would be started.
  Windows' own folders (Documents, Desktop...) are known under both paths the same way, and a folder that holds one
  of them is as protected as it is.

Measured on this PC (Docker Desktop's distro, BusyBox, so the slower of the two ways): the distro itself, 810 entries,
in 0.1-0.2 s, with the same number of files and the same bytes as `find` and `stat` counted in it by hand
(69,339,291 bytes in 681 files before mounted files were left out). Docker's data disk, mounted in it - 2,196,036
entries, 172 GB in a 202 GB disk file - in 101 s the first time and 32 s the second, with Linux then holding the
folders in memory; SpaceTide's own share of that was 2-3 s, the rest is find and stat at work in Linux (27-34 s when
timed there with nothing reading the list). GNU find writing the lines itself took 0.57 s for 179,875 entries
against 0.96 s through stat, in a container on the same disk. Not measured: a distro with GNU find from end to end
(none is installed here; the lines it writes are in the fixtures as findutils 4.9.0 wrote them), a WSL 1 distro, and
a distro that was not running when it was asked.

Both feed the same tree: one set of arrays for the whole scan (no object per file), with each folder's children
sorted by size and its totals worked out level by level on all cores.

Both count what really takes space: size on disk (compression, sparse files and cloud-only OneDrive or Dropbox
files included), hard-linked files once, and junctions and symbolic links never followed.

## Measurements

### Explore layout in 1.3.1

On the same generated drive (298,073 entries), the median first treemap draw was 37.5 ms in 1.3.0
and 29 ms in 1.3.1. A repeat draw took 3 and 3.5 ms respectively. Six pairs of developer builds ran
in alternating order with `--render out.png --demo --size 1500x882 --view explore --chart sunburst
--chart-below --chart-capacity --chart-times`. Both started the timing sequence from Sunburst to measure
the same switch. The figures cover drawing, not reading a physical drive.

### Scan measurements

On a laptop with a Ryzen 7 5800H (16 threads) and a 476 GB NVMe SSD, 431 GB of it used by about 2.5 million files
(Windows 10 22H2). Most rows were measured while other programs were building software on the same PC.

| What | Time |
|---|---|
| Whole `C:\` drive, **Fast scan** (3.35 million entries including hard-link names) | **2.5-2.6 s** (4.9 s for the first scan after starting the app); the total matches the drive's used space to 99.96%, and every name is also found by a standard scan |
| Same drive, administrator, standard scan | 15.2 s |
| Whole `C:\` drive, standard user, standard scan | about 10 s (7.8-13.9 s depending on how busy the PC was) |
| **F5** after a Fast scan of the whole drive | **0.46-0.92 s** instead of 2.5-2.6 s, identical to a full Fast scan entry for entry |
| **F5** after a standard scan of the whole drive | **1.1-3.4 s** instead of 15.5-16.7 s, nothing missing, nothing extra |
| **F5** on a 1-million-file project folder | 0.3-0.5 s instead of 3.5-5.7 s |
| Opening the app again on a 1-million-file folder | the saved scan is on screen 0.3 s after the window opens |
| Loading the saved scan of the whole drive (2.8 million entries) | 0.37 s |
| 882,000 files in a user profile, vs. a single-threaded `FindFirstFileEx` walk | 2.9 s instead of 52.5 s |
| 88,800 files in `C:\Program Files`, vs. a .NET `DirectoryInfo` walk | 0.21 s instead of 1.0 s, same file count and bytes |
| `--largest C:\Windows` (228,000 files), vs. `Get-ChildItem -Recurse \| Sort-Object Length` | 3.2 s instead of 75 s, same twenty files* |
| Deleting a folder of 20,000 files, vs. one file at a time | 0.86 s instead of 5.5 s |
| Deleting 20,000 separate files (a list from Search or Duplicates), on the desktop PC's 990 Pro SSD (`--bench-delete`) | 448-490 ms instead of 1,302-1,312 ms one after the other |
| Taking 100,000 deleted files out of one folder of the scan (`--bench-delete`) | 12-16 ms instead of 1.1-1.2 s one by one, entry for entry the same |
| Memory for the whole drive (2.3-2.7 million entries) | about 330-370 MB |

\* Except one: a file with several names (hard links) is listed once, where `Get-ChildItem` lists every name.

Fast scan of exFAT and FAT32, on two 3 GB virtual disks (VHDX on the same NVMe SSD) with 17,160 files in 4,474
folders, each detached and attached again before the check so that Windows starts with nothing of it in memory
(`--check-fat`): exFAT (32 KB clusters) 155 ms against 212 ms for the standard scan, FAT32 (4 KB clusters) 123 ms
against 174 ms, a 4,040-folder folder 108 against 174 ms, a 3,000-file folder 27 against 58 ms - every time the
same entries as the standard scan, files made, renamed and deleted a moment before included. A second run, the PC busier: 241 against 415 ms, 210 against 382, 150 against 340, 33 against 63. A virtual disk on an NVMe SSD answers
many reads at once, which is where the standard scan does best; a USB stick or an SD card, which does one thing at
a time, has not been measured yet.

That reader was tightened afterwards, with the list it reads unchanged entry for entry. `--bench-fat` makes a
large exFAT volume (128 KB clusters) and a large FAT32 one (32 KB clusters) in memory - 20,000 folders and 300,000
files each, laid out the way copying a tree onto an empty drive lays them out - and counts the reads, the bytes
and the scan's own work, on the desktop PC of the Rename figures further down:

| 20,000 folders, 300,000 files | Before | Now |
|---|---|---|
| exFAT, read as from a stick or an SSD | 21,207 reads, 220 MB | 21,283 reads, 129 MB |
| FAT32, read as from an SSD | 21,610 reads, 138 MB | 21,543 reads, 138 MB |
| FAT32, read as from a spinning disk | 18,853 reads, 685 MB | 18,578 reads, 688 MB |
| The scan's own work, exFAT (reading costs nothing) | 279-290 ms, 618 MB of memory gone through | 126-139 ms, 250 MB |
| The scan's own work, FAT32 | 188 ms, 449 MB | 144-165 ms, 258 MB |

What changed: a folder longer than its first 4 KB is no longer read to the end of its last cluster in one go (on
exFAT that cluster is mostly empty); a read goes straight into the folder's buffer, or into one the thread keeps,
instead of a new one each time; the pieces of the allocation table are fetched ahead; and taking the entries apart
costs a third of what it did on exFAT (169 ms to about 60), three quarters on FAT32. What did not change: nearly
every folder still costs one read of its own, and that - not bytes, not our work - is what a stick or a spinning
disk is slow at. So expect a real gain on exFAT cards and sticks with large clusters and little on FAT32 or a
spinning disk. The benchmark also adds up what its reads would take on a stick, an SSD and a disk from round
figures (1 ms a read and 30 MB/s for a stick: 28.5 s before, 25.6 s now for the exFAT volume), which ranks ways of
reading against each other; it is a sum, not a timing, and no real stick, card or disk has been read with this
version. Tried and taken out again: taking a level apart on several threads (no gain on FAT32, more memory), a
64 KB first read where a read costs a seek (twice the bytes for 1-3%), and the allocation table in smaller pieces
(more reads).

Where a 2.5 s Fast scan goes: about 1.95 s is the drive reading the 2.75 GB index at the 1.45 GB/s it tops out
at, about 0.2 s working out names and hard links, 0.2-0.4 s building the tree, and 0.1-0.2 s opening the drive.
The first scan after starting the app spends about 2 seconds more opening the drive; the likely cause is Windows
writing out pending changes when a volume is opened for direct reading.

### Drive and undelete scan measurements

On 3 December 2026 the developer builds were run in turn on a 32-thread Windows 11 desktop. For a standard
scan of fixed NTFS NVMe drives, eight directory readers finished ahead of both 16 and 32 in trials on a whole
system drive, the Windows folder and a project tree on a second drive. Eight is now the automatic ceiling for
that combination. The engine still honors an explicit thread count.

| Standard scan, automatic thread count | Before (32 readers) | After (8 readers) |
|---|---:|---:|
| Whole system drive, about 3.1 million entries | 4.49 s | 3.72 s |
| Project tree on the second drive, about 1.65 million entries | 1.65 s | 1.24 s |
| Windows folder, 194,720 files and 68,965 folders | 731 ms | 596 ms |

These are median wall times from `--bench <path> --method enum`, two runs per build on the larger trees and
four on the Windows folder. Windows could cache directories between runs. The active drives changed during
the measurements. A separate reference walk of the Windows folder matched its counts and bytes.

NTFS Fast scan consults the index bitmap within each 8 MiB read. The builds in the table below combined adjacent
occupied windows and skipped empty ones, using 1 MiB windows or 4 MiB on a rotating disk. Undelete reads the entire index, including
those gaps. Each reader batches folder names and keeps deleted entries in record order within each read.
Once the readers finish, the scan places those batches in the final arrays in parallel. The free-space search
also processes contiguous runs of allocation bits together when it skips occupied space or reconstructs a file.

| Repeatable workload | Before | After |
|---|---:|---:|
| Fast scan, file-backed NVMe index with groups of deleted records | 67 ms, 977 MiB read | 45 ms, 246 MiB read |
| Same index read from a file on a SATA hard disk, two readers | 4.18 s | 3.04 s |
| Fast scan, densely occupied file-backed NVMe index | 96 ms | 94 ms |
| Undelete, entire index in memory, 754,617 deleted files | 88 ms | 71 ms |
| Undelete, dense index in memory, 19,977 deleted files | 52 ms | 40 ms |
| Free-space search, 10 GiB free across a simulated 250 GiB drive, reads supplied from memory | 0.28 s | 0.21 s |
| Same free-space layout, unbuffered reads from a 2 GiB file on NVMe | 0.48 s | 0.47 s |

`--bench-mft --records 1000000 --repeat 5 --file <folder>` compares every file-backed tree with the in-memory
tree. Add `--deleted` to populate the last 6,144 of every 8,192 slots with deleted files and check every deleted
record number, name and resident payload. Three alternating pairs of runs gave the NVMe Fast scan times and
the 754,617-file undelete time, excluding each process's warm-up. NVMe Fast scan times are the median of the
three reported medians. For the index with groups of
deletions those medians ranged from 66 to 194 ms before and 21 to 48 ms after. The free-space figure is the median
of nine `--bench-free-space` runs per build, with 65,245 stretches read each time. In a separate
`--free-space-trial`, all 35 PNGs came back byte for byte, including ten split around other data. Repeating
the free-space benchmark with `--from-file` gave six runs per build. Waiting for reads absorbed most of the
time saved in the bitmap walk. The dense undelete check called `FindDeletedInImage` on the ordinary
million-record benchmark image and checked the count and sample names across ten timed scans per build.

The hard-disk row used two alternating pairs with `--readers 2 --repeat 3`. The file-backed benchmark uses
the drive's reported seek penalty when planning reads. Its run medians were 4.14 and 4.22 s before and 3.05
and 3.02 s after. Every resulting tree matched the tree read from memory.

### Undelete coverage and speed

On the same desktop, the developer build before the recovery changes and the revised build ran in
alternating order on identical data. The times below are medians.

| Workload | Before | After |
|---|---:|---:|
| Order 750,000 deleted files for the Recover page | 153 ms | 14 ms |
| Search 100,000 exFAT file entries, checking all 1,000 deleted names | 18 ms | 15 ms |
| Read an in-memory NTFS index and check all 754,617 deleted records | 70 ms | 68.5 ms |
| Search 10 GiB of free space across a simulated 250 GiB, reads supplied from memory | 211.5 ms | 204 ms |
| Search 2 GiB of free space with unbuffered reads from the same 512 MiB file on NVMe | 87 ms | 84.5 ms |

The ordering test used repeated modification and deletion timestamps, checked every record appeared once,
and checked the resulting date order. The exFAT image had one deleted file for every 100 entries.
Both tests used ten timed runs per build. The NTFS test used eight timed runs of
`--bench-mft --records 1000000 --deleted --repeat 4` after warm-up. Both `--bench-free-space` cases
used six runs per build with 32 readers. The NVMe result measures a synthetic layout on a repeatedly read
backing file. It does not predict whole-drive search time.

The Recover page now pages through all matching records, journal names and free-space results in groups of
20,000. Known empty files are eligible. NTFS searches retain the readable records around a bad section of
the index. Named files can be saved in part around unreadable clusters. The free-space search retains intact
files on either side of a read error and reports when it reaches the end of an incomplete allocation map.
On exFAT, a checksum-valid set can include vendor metadata after a 255-character filename.
[Microsoft exFAT directory entry specification](https://learn.microsoft.com/en-us/windows/win32/fileio/exfat-specification#78-vendor-extension-directory-entry)

In `--free-space-trial --per-type 40`, 32 project PNGs and three empty archives (ZIP, gzip and 7-Zip) recovered
byte for byte in 31 of 35 cases before and 35 of 35 after. All nine files split around other data came back.
The format and salvage checks on the same files (`--check-files --damage`) took 4.1 seconds with each build.
They accepted every intact original and every file rebuilt from damaged data.

## What is stored on your PC

Everything stays in `%LOCALAPPDATA%\SpaceTide`, and the **Settings** page shows the sizes and can clear each
part. A portable copy - one with the file `portable.txt` beside `SpaceTide.exe`, as the portable zip has it - keeps
it all in a `Data` folder beside the program instead, made at its first start; if that folder cannot be made there
(a read-only drive or share), it uses `%LOCALAPPDATA%\SpaceTide` after all. Deleting `portable.txt` goes back to the
usual place. To keep it anywhere else, set the environment variable `SPACETIDE_DATA` to that folder before starting
the app: it wins over both. The installer puts no `portable.txt` beside the program, so an installed copy keeps its
data in the usual place.

- **Saved scans**, so the app opens instantly, in compressed blocks: about 61 MB for a 2.8-million-entry drive,
  a fifth of the raw size. The blocks are unpacked on all cores, so the whole drive loads in under half a second, and
  nothing of the loading stays in memory afterwards. A name many files share (`index.js`, `LICENSE`) is written once,
  and a reopened scan keeps it once (see [Each name once in a saved scan](#each-name-once-in-a-saved-scan)).
- **`start.jit`**, about 2 KB: which of the program's methods a start needs, as the .NET runtime notes them. From
  the second start on it compiles them ahead on the other processors while the window is being made. Deleting it
  costs one slower start.
- **Scan history**: one small compressed snapshot of folder sizes per scan, about 240 KB for a whole drive. It
  thins itself out as it ages - one per hour for a day, one per day for a month, one per week after that - so a
  year of daily use stays around 25 MB per drive.
- **Action log** reads completed file actions when the link opens. On the Changes page the link is
  17 device-independent pixels tall, down from 35. The header's first layout took 0.30 ms before and 0.34 ms after
  (median of five runs, 60 layouts per run). Shortening the label reduced its width from 161 to 59 at the same height.
  First layout measured 0.25 ms with the longer label and 0.24 ms with the shorter one (60 layouts each).
- **Speed tests** (`speed-tests.txt`): the results of the Drive health page's speed tests, a line each, the last 12
  of each drive, so a drive's next test can be set beside them. Settings, "Stored on this PC", clears them.
- **The background helper** (off unless you switch it on) keeps one small file per drive with the folders that
  changed since your last scan - see below.

### Ignore list

Settings stores full paths in `IgnoredPaths` in `settings.ini`. Matches ignore case and stop at path
separators. The scan resolves exclusions through its folder indexes. With no matching paths, the same
tree is used. Otherwise `FileTree.WithHidden` rebuilds counts, totals and child lists while sharing names
and file IDs with the complete index. Explore can filter that result further. Clearing the list restores
the index, including file changes made since the scan. The cache, journal and size history retain complete
data so changing the ignore list does not look like a change on disk.

On 14 December 2026, two developer builds ran in turn on the same 30,000 files in 150 folders. With
an empty list, the median of 11 `--bench --method enum` scans was 14 ms before and 15 ms after.
Repeating with 41 scans per build gave a median of 16 ms in both. Across nine `--bench-cache` runs
each, median save and load times were 22 ms and 16 ms in both builds.
All 30,151 entries matched on each reload. With one 200-file folder and one other file excluded,
`--find`, `--largest` and `--export --files` each reported 29,799 files. The CSV contained neither
excluded path nor any files under the excluded folder.

## Installed games and shared folders

Apps & games opens the Windows inventory independently of the folder open in Explore. Choosing **This PC** in the
install-location picker clears the filter and includes apps with unknown install paths. **Show all** appears when a
drive or folder filter is active.

The list starts with the largest app first. Click **Installed** for the newest installations or **App**
for alphabetical order. Click again to reverse the order. Dates that Windows does not report stay last.
Tab through the headings and press Space or Enter to sort from the keyboard.

Removing the duplicate Sort picker gave the search box 183 more units at a window width of 1,040.
With 80 generated apps, a sequence of three header clicks (**App**, **Installed**, **Size**) including
layout took a median 42.0 ms before and 42.3 ms after (60 sequences per build, alternating builds).
With the gallery checks running alongside, the medians were 43.4 and 44.0 ms over 120 sequences per build.

In one `--render-all` run per build on the same 263,722-entry Windows folder scan, Apps & games opened in 272 ms
before and 76 ms after the whole-PC filter fix. Reopening it took 46 ms before and 21 ms after. These timings measure
opening the unfiltered page and include WPF layout.

Battle.net can register several editions at one installation path. SpaceTide matches each Windows entry to the
installation ID in Battle.net's product database. An **edition only** size measures the subfolder Battle.net names
for that edition. Hover over the size to see the combined installation size when the scan covers it. The Apps &
games total counts each installation once, including shared archives. When several apps claim the same folder and
there is no separate measurement, their rows say **Shared**.

Uninstall opens the selected Battle.net product. Its gear menu beside Play contains **Uninstall**. For Epic games,
SpaceTide uses the game's registered uninstaller when available. Otherwise it opens the Epic Library filtered to the
base game's catalog namespace and item ID. Choose **… → Uninstall** beside the game. Older manifests missing either
ID open the full Library. Opening a launcher page takes one click in SpaceTide.
Steam and Ubisoft use their registered uninstall commands. Before a scan, Epic's estimate includes completed
add-ons for the same game and folder. During an update, the previous installation manifest identifies the game
while a scan measures the files currently on disk.

With 184 installed entries, `--apps` took a median of 48 ms both before and after adding the Epic Library filter
(eight warm runs of each build, alternating on the same machine).

On 3 December 2026, twelve alternating runs of the developer command `--apps` on the same machine took a median
54.5 ms before and 57 ms after. The list grew from 181 entries to 184 because it retained a game during an update
and distinguished two more editions. Re-reading the catalog in the same process, as SpaceTide does after a launcher
changes it, took a median 27.7–28.3 ms before and 25.2–25.8 ms after (two sets of 24 reads per build).

## Refreshing a standard scan

**F5** reads Windows' change journal (no administrator rights needed) to learn which folders changed since the
scan, and lists only those again. A refresh must give the same answer as a full scan, so:

- The journal position is noted *before* a scan starts, so nothing that changes during a scan is missed.
- Every folder the journal names is opened by path and checked against the file id the scan recorded, so a
  renamed, moved or replaced folder is never mistaken for the old one.
- **Files that stay open are the journal's blind spot.** While a program keeps a file open, Windows records each
  kind of change once and then nothing until the file is closed - a log that grows for hours produces one record.
  So at every scan the app notes the files that have a recorded change and no close yet, and lists their folders
  on every refresh until they are closed. It also lists the folders of the 1,000 largest files every time (a
  virtual disk or a database can be held open for days).
- On a whole-drive scan it compares the drive's used space with the scan total. If the two have moved apart by
  more than 256 MB since the last full scan, it does not trust the refresh and scans in full.
- It scans in full instead when the journal was recreated or no longer reaches back to the last scan, on non-NTFS
  and network drives, after 50 refreshes or 3 days (15 refreshes or 1 day for a folder rather than a whole drive),
  and inside a packaged-app sandbox that shows a merged view of `AppData`.

What can still be behind after a refresh: a small file that a program has held open since before the journal's
history began, until the program closes it. **Ctrl+F5** always lists everything from scratch.

The journal holds a limited amount of history (32 MB by default): days on a quiet PC, under an hour while something
creates and deletes files by the hundred thousand. The optional **background helper** (*Settings → Scanning → Refreshing
results → Track changes while SpaceTide is closed*) bridges that gap. It is the same program started with `--follow`: no window, about
30 MB of memory, practically no processor time. Every 20 seconds it reads what is new in the journal and remembers
which folders changed. It needs no administrator rights, reads nothing but the journal, and is removed from Windows'
start-up list when you switch it off.

## Refreshing a Fast scan

Reading the whole index is most of a Fast scan's time, so **F5** after a Fast scan reads only the index entries
that changed:

- the files and folders the journal names, and the folders they are in;
- what the journal never mentions: NTFS' own files, files that were being written at the last scan, the 1,000
  largest files, and whatever the app itself deleted or changed since;
- for each of them, the further index entries a file with many names or many fragments is spread over, so a file
  is never put together from old and new parts.

Everything else is taken from the last scan, and from there on the same code as a full Fast scan works out names,
hard links and totals. To make that possible a Fast scan keeps about 20 bytes per index entry in memory.

It falls back to a full Fast scan when the journal cannot vouch for the whole period, when a reopened scan lacks
the refresh records, when too many records changed (more than 2%, with a 50,000-record minimum), when an entry was caught
half-written, after 50 refreshes or 3 days, and when used space and scan total drift apart by more than 256 MB.
Each refresh also looks again at the last minute before the previous one, in case a change had been recorded but
not yet written into the index.

**What F5 checked.** The Fast refresh message names the drive and gives the number of index records actually
reread. The former folder count included folders named in the one-minute overlap, so consecutive checks could
show the same count. The status bar tooltip describes the latest check, including checks that found no change.

On 3 December 2026, two fresh app processes scanned the same 24 TB SATA hard disk as administrator, each followed
by three F5 refreshes. Times run from the request until the window painted the results.

| Build | Full Fast scan | F5 #1 | F5 #2 | F5 #3 |
|---|---:|---:|---:|---:|
| Before the reporting fix | 28.683 s | 1.644 s | 1.612 s | 1.595 s |
| With the reporting fix | 28.668 s | 1.643 s | 1.588 s | 1.618 s |

The full scan read 7.04 GiB of index records. Reading and parsing took 27.50 s at 262 MiB/s in the second run.
Each F5 reread 1,029 of the 7,376,896 records. Windows reported zero journal changes and all six refreshes found
the same 6,619,402 files. To reproduce the timing with the developer build, run
`SpaceTide.exe --offscreen --scan D: --scan-test timing.txt --time-f5` from an administrator prompt.

**Changing the selected drives.** A new multi-location selection can use a spinning NTFS drive's existing
in-memory index. It checks the volume and change journal before carrying its records into the combined result.
An explicit full scan still reads the index from disk.

On 4 December 2026 a fresh developer build scanned a 24 TB HDD in 27.52 s, including 26.18 s reading and
decoding its 7.04 GiB index. The original window took 27.53 s to show the same drive plus a folder on a
second disk. With the HDD already scanned, adding that folder took 2.59 s with drive reuse. The journal check
reread 1,032 of 7,376,896 records. A fresh scan of the HDD in that build still took 27.17 s to paint.
The developer window check uses `--scan <drive> --add-location-test <folder on another drive> --scan-test <report> --offscreen`.

**Scan history.** The status bar opens a local history of drive scans, refreshes, background checks, duplicate
searches, recovery searches and checks, cleanup measurements and drive tests. Each run has its own record
under `ScanHistory` in the app's data folder. The record starts when work begins and gains the elapsed time,
outcome and results when work finishes. An interrupted process leaves a recognizable unfinished record.
Earlier saved scans contribute the time and duration in their cache headers. Growth snapshots and file actions
keep their own histories. The dialog groups runs by day and shows 30 entries per page. With 33 generated
records, the median time to open and lay out the first page was 114.8 ms before the layout change and
115.1 ms after. Refresh took 5.2 ms and 6.1 ms respectively. Each build ran 16 measured opens and
refreshes on the same data after warm-up, reversing build order for the second pair of runs.

**Full scans from disk.** To time a fresh read, run the developer copy as administrator with
`--bench D:\ --raw-mft`, substituting the drive to test. This disables individual NTFS record queries
for the benchmark. Check the method and the read route in the report. The usual unbuffered bulk reads
leave Windows' cache alone. The drive can still use its own hardware cache.

On a 24 TB hard disk with 7,469,312 records, this command took 27.789 s. Locating the index took
0.836 s, reading and decoding its 7.12 GiB took 26.668 s, and linking and building the tree took
0.234 s. Windows' physical disk read counter advanced by 7,649,853,440 bytes. Queuing the scattered
allocation map reads and overlapping two large reads gave no consistent improvement in full scans.

When combining drives or extracting a folder, SpaceTide now queues only nonempty folders. Each worker
resumes at its own position in the existing child lists. This saves a temporary ID per file and avoids
looking up children for files. On a generated three-location tree with 1,007,920 entries, the median of
five process medians (nine timed copies each) fell from 26.648 to 24.784 ms. Both builds produced the
same digest of names, links to parents, flags, times, sizes, totals and child lists.

The five-drive comparison ran the developer builds in the order new, old, old, new, with NTFS record
queries disabled in both. Each scan rebuilt about 19.57 million entries and the slowest drive's read
counter advanced by the same 7,649,853,440 bytes each time. These are wall times through the merge
without the window. The 10 ms memory samples include the scan and the merge. The difference in total
time is small compared with run-to-run variation.

| Five drives from disk | Previous merge | Folder queue |
|---|---:|---:|
| Full scan | 28.128 / 28.408 s | 28.125 / 28.017 s |
| Combining results | 363 / 586 ms | 339 / 365 ms |
| Peak private working set | 984.8 / 988.9 MiB | 916.6 / 946.7 MiB |
| Peak total working set | 2,368.7 / 2,389.6 MiB | 2,252.3 / 2,252.9 MiB |

As a separate check, every run of `--bench-mft --records 1000000 --repeat 5` matched the generated
index. The medians of 15 timed runs per build were 90 and 87 ms. This test reads from memory and
does not exercise the drive merge.

**Full scans with a warm NTFS index.** A full scan builds a new tree even when Windows already has index
records in memory. For a rotating disk with direct reads, 1 KiB records and at least 256 MiB to read, if the
allocation bitmap leaves no chunks to skip, SpaceTide tries up to four parallel
[NTFS record queries](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ni-winioctl-fsctl_get_ntfs_file_record)
at a time. They fill the same 8 MiB buffer as the disk reader. Each allocated slot needs its own matching
record number, length, signature, in-use flag and valid sector trailers. Windows can return an earlier record
for a slot that just became free. On any such mismatch, a failed query or a slow batch, the scanner discards
the partial chunk and reads it sequentially before publishing any of its entries. Workers check a 20 ms
budget every 64 slots. After two consecutive fallbacks the rest of the scan stays on the sequential reader.

On a 24 TB rotating disk with a 7.12 GiB index (7,469,312 slots in 37 extents), the original developer
build took 28.097 s in a fresh process. Its reader spent 26.054 s waiting for I/O and 0.467 s decoding records.
With 2.79 GiB served by NTFS and the rest read from disk, the updated full scan took 18.881 s. A sequential
control immediately afterwards took 27.524 s.

With the index warm in Windows, developer builds ran in the order old, new, new, old, new. The original
build took 27.587 and 27.516 s. The new reader took 4.846, 4.678 and 5.639 s. A final sequential control
in the updated build took 27.360 s. Both the mixed and fully queried scans matched their sequential controls
across all slots on names, parents, flags, timestamps, sizes, folder totals and child order. These are
single-drive engine timings. No saved SpaceTide tree or change journal supplied entries.

Cache preparation was a separate experiment. Four simultaneous readers on uncached parts of this disk
reached only 2.93 million records in 145 s before the test stopped. A subsequent single-reader pass over
the entire index took 62.531 s, including the already warm portion. SpaceTide does not perform that pass.
Reading the raw sectors does not guarantee that the Windows metadata cache will be warm on the next scan.
A cold scan still needs the disk transfer time.

Two more pairs ran full scans of all five local drives together, including the system drive, in the order
old, new, new, old. Windows still held the large disk's index. All five drives completed each time and
the combined tree contained about 19.45 million entries. The test timed `ScanEngine.Scan` including the
merge and cleanup, with no window, saved results or refresh input. The private working set was sampled
every 10 ms. The faster disk scan overlapped more of the other scans and peak private memory rose.

| Five-drive test | Original build | Updated build |
|---|---:|---:|
| Time for all five drives | 27.976 / 28.052 s | 6.451 / 6.970 s |
| Time for the slowest drive | 27.576 / 27.522 s | 5.960 / 6.570 s |
| Peak private working set | 959.2 / 973.7 MiB | 1,015.0 / 1,018.7 MiB |

The ordinary memory-backed test (`--bench-mft --records 1000000 --repeat 5`) still uses bulk reads.
Across six pairs with the starting build reversed between batches, the 30 warm scans per build took
86 ms and 87 ms at the median, including 52 and 52.5 ms reading and decoding. Every run matched the model.

**First full scan on a hard disk.** When Fast scan reads a dense index straight from a spinning disk,
a single reader issues the 8 MiB reads in order. On the same 24 TB disk, the previous
developer build took 28.64 s from the scan request to the first results on screen. Three fresh developer
processes with the new default took 27.41, 27.44 and 27.25 s. Each read all 7.04 GiB and found 6,619,402
files. The three F5 checks after the last scan took 1.53, 1.50 and 1.47 s.

The same disk also produced slower runs. The portable executable's normal window reported 27.91 and 30.93 s
in the scan engine when launched twice with fresh settings and no saved scan. Timing the packaged window from
the Overview scan action through the first paint gave 30.06 s with the previous two-reader setting, and 28.73
and 27.78 s with one reader. After the 27.78 s scan, three F5 checks took 1.60, 1.56 and 1.66 s.
Each reread 1,029 records and found zero changes. The packaged command line also
reported 27.8 s for a full Fast scan. These timings are from fresh app processes on a running PC.

Reading the same sectors with parsing disabled took 26.40 s with one reader and 27.67 s with two. In the full
scan trials, changing the read size, using two parsers behind ordered reads, reading ahead into a second buffer
and fetching the fragmented bitmap through several handles gave no consistent further speedup. Reads of 128
and 256 MiB took 28.93 and 28.89 s through the first paint. A five-second read of this index would
require 1.41 GiB/s before allowing time to build or show the tree.

**Startup refresh.** SpaceTide reopens the last saved results. Press F5 to check for changes, or turn on
**Settings → General → Refresh on startup**. The check runs in the background unless
**Show startup scan progress** is enabled. Older releases saved **In background** automatically. That setting
switches off once on upgrade. An existing **Show progress** choice carries over.

In three launches per build after a warm-up, each opened the same saved scan of 1,000 files and 100 folders.
One file had been added since the scan. With the old default, the median time from process start to an idle page
was 543 ms and the results included the new file. With startup refresh off, the median was 454 ms and the page showed
the original 1,000 files. Both automatic modes found the added file when enabled.

When startup reopens saved results in Explore, SpaceTide waits until Overview opens to list available drives and
query their change-journal status. If there are no saved results to reopen, Overview loads the drive list at startup.
With startup refresh off, five alternating `--reopen-test` launches per build after warm-up reopened the same
1,000-file, 100-folder scan. Median time from starting the cache load to drawing the results went from 225 ms to
211 ms. Median time from process start to an idle window went from 515 ms to 478 ms. The previous build requested
the drive list in every run. The new build made no drive-list requests, and the saved scan stayed unchanged.

**Reopening a large NTFS hard drive.** With **Save and reopen scans** and **Refresh changed folders** enabled,
SpaceTide saves the extra records needed to check a complete Fast scan that read at least 256 MiB on a rotating
disk. The saved index for the 24 TB test drive occupied 163,526,951 bytes, including 6,925,727 bytes of refresh
records and their framing. A checksum covers the tree and journal cursor together. SpaceTide checks the volume
identity, journal coverage and watched records before reporting current results. Older saved scans can still be
opened. The next complete read creates the new baseline. Ctrl+F5 always requests a full read.

Six new processes opened the same saved input in the order old, new, new, old, old, new. On this running PC
the earlier build took 27.506–27.760 s to finish updating. The new build showed saved results in 368–379 ms
and finished verification in 2.068–2.106 s, or 2.303–2.346 s including process startup and the final screen draw.
The median time to verified results fell from 27.515 s to 2.076 s. Selecting D: directly in a fresh process
painted verified results in 1.983 s. Selecting both hard disks took 2.095 s. All five drives together took
3.603 s, including 677 ms building the combined tree. A forced full update took 27.637 s on D:, and selecting
D: with journal refresh disabled took 27.418 s.

In a 4 December comparison, the two mechanical drives had 7,376,896 and 18,176 index records respectively.
The smaller drive finished a full scan in 160 ms. On the larger drive only 278 of the index's 8 KiB clusters
were entirely unused, so even skipping every one would save just 2.17 MiB. Three full scans with the current
sequential reader took 27.12–27.21 s. A two-buffer overlapped reader took 27.92–28.17 s in interleaved trials.
Reading all 7,553,941,504 bytes without decoding took 26.14–26.67 s, including trials that sorted the 36
extents by physical address and increased transfers from 8 to 32 MiB. A three-second transfer would require
2.52 GB/s. Windows' bulk file-layout query returned 1.26–2.75 million entries in five seconds, still short
of a complete listing. [Windows file-layout query](https://learn.microsoft.com/en-us/windows-hardware/drivers/ifs/fsctl-query-file-layout)

One journal check requested 3,383,296 bytes of record reads for 1,029 records, in addition to the journal and
index layout. During one subsequent comparison, Windows journaled nine changes naming two files and one parent
while the full read was in progress, and three slots differed. The next check reread 1,032 records and matched
two consecutive full reads on names, parents, flags, sizes, timestamps, descendant counts and
child order across all 7,376,896 slots. The comparison also exercised a different volume identity and an expired
journal. On a separate NTFS virtual disk, files changed between processes, including a resized hard link and
a renamed directory. All 802 entries in the test folder matched a complete rescan.

**Asking NTFS for individual records.** On a large rotating drive with a saved baseline and an index of the
same length, SpaceTide can ask the mounted NTFS driver for up to 4,096 individual records. This includes
watched files and any extension records they name. Windows can serve these reads from its metadata cache.
SpaceTide checks the returned ordinal, record length and sector trailers. An unused slot may return the preceding
occupied record. A failed check retries with grouped sector reads. Index growth and longer lists use the grouped
reader and its allocation bitmap. [Windows NTFS record query](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ni-winioctl-fsctl_get_ntfs_file_record)

Six fresh processes used the same saved 24 TB drive scan, alternating A, B, B, A, A, B. The two builds came
from the same source snapshot with only the record-query selection changed. With grouped reads, verified
results took 2.122–2.458 s (median 2.264 s). With individual queries they took 0.662–0.806 s (median 0.685 s),
including opening the saved tree. From process creation to the final draw and idle, the new build took
0.909–1.129 s. Selecting the drive in a new process painted verified results 0.814 s after the click. The
refreshed tree matched a fresh physical scan across all 7,376,896 slots, including names, parentage, sizes,
timestamps, flags, descendant counts and child order. The OS cache was warm for the alternating launches.
A separate first pass asking Windows for the 1,032 records took 923 ms for retrieval alone. The next three
passes took about 1 ms each. Reboot and disk spin-up latency were outside these trials.
With the saved tree already in memory, a subsequent unchanged refresh took 84 ms in the scan engine.
Four forced full updates in A, B, B, A order took 28.119, 27.660, 27.634 and 27.872 s through verification.

**After a long absence or many changes.** A whole-drive scan requires a fresh full read after three days
from its last full scan or 50 refreshes that rebuilt the tree. A saved scan dated three months earlier appeared
in 358 ms and finished its full update in 28.087 s. Windows can discard older journal records sooner on a
busy drive. SpaceTide requires continuous coverage and checks the volume identity. A backlog above the
larger of 50,000 distinct selected records and 2% of the index also triggers a full read. On a disposable
NTFS volume, grouped reads picked up all 6,000 renamed files. With 50,300 further renames Windows discarded
part of the required history. SpaceTide declined the refresh, and the rebuilt tree contained all 50,300 new names.
One comparison after 6,000 renames had three differing record slots despite finding every expected name.
A repeat matched every slot. In six further rounds of 6,000 renames, five incremental scans matched their
full controls and one required a rebuild. The cause of the three differences in the first trial was not established.
[Windows change journal records](https://learn.microsoft.com/en-us/windows/win32/fileio/change-journal-records)

To reproduce the restart comparison, set `SPACETIDE_DATA` to an empty folder on the SSD and run the developer
build as administrator. Run `--bench-cache D:` once to create the baseline. In that same test profile, turn on
**Refresh on startup**. Run `--reopen-test timing.txt` in a new process to measure when
the saved results appear and when verification finishes. Adding `--full` times the full-read control against the same saved input.

**Manual repeat scans.** When the window still has results for the same target, Explore shows them immediately
with an Updating indicator. Windows can verify a spinning NTFS drive in a set from its change journal, using
the same record, hard-link and space checks as a single-drive Fast refresh. SpaceTide keeps the most recent set's
individual trees in memory. Saving a set also preserves an eligible hard disk's baseline if the selection includes
that entire drive. Clearing saved scans removes these baselines too. SSDs in the set are read in parallel. An absent, unreadable
or expired journal causes a full read of the affected drive. Ctrl+F5 requests a fresh scan of the entire target.

**Browsing during a scan.** Choosing several drives opens that scope immediately. The footer shows which drives
are ready and reminds you that file lists, sizes and charts can change. Explore keeps its chart, folder and
selection when results arrive. Search reruns the current query, and Largest files and File types update for the
same scope. Each completed location can be opened in Changes while the rest are scanning. Only completed scans
are recorded as history or saved for reopening.

The scan footer shows the scan method next to the number of finished locations. Expand the location list to
see each location's method and elapsed time, including when its row says **Finished**. The drive clock runs
from the start of its job to completion and excludes pauses. **Scan times** beside the completed scan summary
lists drives from slowest to fastest. Folders on one drive share its time. Drives run concurrently, and the
overall time includes combining their results. Each new saved scan keeps its drive times. Refresh
(F5) during a scan lets you keep scanning, stop, restart the current scope or choose different locations.
The prompt closes automatically if that scan finishes while you are deciding.
Explore reserves room for every status badge and sizes the drive list columns independently of arriving results.

In 24 warm standard scans per build across two NTFS drives (1,935 files and 1,006 folders), median engine time
was 24 ms before recording drive times and 23 ms afterwards. The builds ran in alternating order.

For the footer's method labels, `--bench --method enum` over folders on two NTFS drives (20,229 files and
1,525 folders) measured a median engine time of 19 ms before and 19 ms after, with 12 warm runs per build in
alternating order.

The scanner publishes complete directory listings, committed NTFS index chunks, FAT directory entries or batches
from the Linux listing. A background reader builds a tree that every page can use. NTFS names become available
once their entire parent path is known. An opened folder gets priority in a standard scan. During a sequential
volume read, Windows can list the selected folder immediately. Previously indexed drives remain available while a
wider scan fills in. Whole-drive treemaps show scanned entries by default. Optional free-space and unaccounted-space
tiles each add their bytes to the drive's weight in a combined view.

Opening a path starts a separate read of its immediate children. On Windows, SpaceTide looks up just the
next name in each unread ancestor. A Linux distro lists one level at a time and identifies mount points.
An ordinary directory scan follows the requested branch next. When several scan roots share a drive,
the requested root also moves to the front of the waiting roots. Picking another path supersedes the
pending read. The final index still comes from the full scan.

In five alternating runs per build, opening `System32\drivers\etc` as a standard scan of `C:\Windows`
started showed the folder in a median of 239 ms, previously 251 ms. Both builds counted 194,768 files.
Median engine time went from 608 to 597 ms and the finished page appeared in 635 and 651 ms respectively.
In a separate UI test that deliberately held an unrelated progress update open, Largest Files showed a
newly requested nested folder in 31 ms while that update and the main scan were still waiting. The
previous build waited for the test timeouts and showed the folder after 20.6 seconds.

In five alternating runs per build after warm-up, a standard scan of 194,755 files on Windows showed the
opened folder's contents in a median of 155 ms with the shared live index, compared with 178 ms with the separate
preview. The finished page appeared in 692 ms versus 711 ms. Median scan engine times were 645 ms and 643 ms.

With the status column and drive switching in place, three alternating runs of each build after warm-up
scanned the same 194,753 files with `--browse-test`. Median engine time went from 660 to 640 ms and the
finished results appeared in 791 and 765 ms respectively. The opened folder's first live listing appeared
in 175 and 189 ms. In a separate check on two physical drives, switching during a standard scan showed
57 rows on the newly selected drive in 121 ms. The old build still showed the previous drive after 10 seconds.

In six alternating standard scans of the same Windows folder after warm-up (about 195,000 files), median engine
time was 585 ms before live browsing and 586 ms with it. Median time through the first paint of the finished
results was 713 ms and 702 ms respectively. On a separate 6.6-million-file spinning drive, a standard scan
opened a folder in 191 ms and showed its contents in 217 ms. The full enumeration took 16 min 43 s.
Three command-line standard scans with live browsing disabled took 511–597 ms before and 517–595 ms after.
All six reported 194,746 files and 68,965 folders.

On the same Windows folder, 16 warm command-line runs per build measured median engine times of 529 ms
before and 520 ms after. Every run found 194,757 files and 68,965 folders. A generated NTFS index with
2 million records (`--bench-mft`) took 154 ms before and 148 ms after (12 warm runs per build).
Four `--bench-fat` comparisons produced matching file lists. In SSD mode, the median of the best-of-five
times was 125 ms before and 121 ms after for exFAT, and 119 ms before and 121 ms after for FAT32.

**Changes during a scan.** Each completed location is recorded under its own path as soon as its results arrive,
including when the other locations are still scanning. The combined snapshot requires every requested location.
Changes offers each ready location and its size difference from its last scan. An explicit F5 check records a
point even when the journal reports no changes. Scans within the same second remain individually comparable.

On Overview or Drive health, choose **Enable faster rescans** on an NTFS drive to let Windows track file changes.
The confirmation names the drive and explains the space and speed before asking for administrator approval.
SpaceTide requests a 32 MB target with 8 MB allocation steps. Windows used those sizes on a 64 GB NTFS test
volume and chose a 1 MB target with 256 KB steps on a 192 MB test volume. The record can temporarily exceed
its target. An existing journal keeps its own size. The next full scan establishes the
starting point for later checks. [How Windows sizes the journal](https://learn.microsoft.com/en-us/windows/win32/api/winioctl/ns-winioctl-create_usn_journal_data)

Overview offers **Enable Fast scan** when a supported drive would use a standard scan. When faster rescans
are available, its card points to **F5** in the results. A full Fast scan of an NTFS hard disk explains that
reading the full index can take longer. In alternating standard-scan runs of `--scan-test --repeat-scan`
on a Windows folder (194,743 files, 263,709 total entries), first results painted in 792–1,306 ms before
the guidance change and 838–848 ms after. Repeat checks finished in 105–115 ms before and 114–123 ms after.
All four runs returned the same counts. Windows could reuse cached directory reads between runs.

On a five-drive PC, one spinning drive had 7.38 million NTFS index records. Before the change the combined scan
took 30.95 s with that drive's journal off. Turning it on alone gave 31.27 s and 30.34 s in consecutive runs.
The updated window was timed from the repeat click through painting Explore and finishing the check
(`--scan <target> --scan-test <report> --repeat-scan`).

| Test | Previous results visible | Updated results ready |
|---|---:|---:|
| Same five drives, journal refresh enabled | 17 ms | 2.94 s |
| Same five drives, journal refresh switched off in the app | 19 ms | 30.20 s |
| Two smaller drives with no Windows journal on either | 13 ms | 96 ms |

The first full scan took 31.35 s to appear. The journal-assisted repeat reread 1,031 records on the large drive.
A separate test repeated a standard scan of the same 8,000 files on an NTFS virtual drive before and after
enabling Windows tracking from Overview. Previous results appeared in 11 ms and 6 ms respectively.
The checks finished in 28 ms and 15 ms.
A separate check renamed and resized a file on a journaled drive and deleted and created files on a drive without
a journal. The refreshed folders matched a fresh scan on every path, size, allocation, flag and descendant count.

How it is checked:

- **On a made-up index** held in memory (`--test-mft`, also part of `--fixtures`): 30 refreshes in a row after
  hundreds of random changes - files and folders created, written, renamed, moved and deleted, hard links added
  and removed, entries reused, the index growing - each compared entry for entry with a full scan of the same
  index and with what the test's own model says must be listed. Eighteen faults were put into the code one at a
  time; these tests caught sixteen. This proves the bookkeeping, not the reading of real NTFS structures.
- **On a real drive** with `--verify-fast-refresh` (administrator, about a minute and a half). It compares two
  Fast scans with each other and the Fast scan name by name with a standard scan, then changes files in a test
  folder of its own, refreshes, and checks the result against that folder and, entry by entry, against a full
  Fast scan made right after. On the test drive (3.16 million index entries): all 3,354,748 names found by both
  scanners, no wrong entry in four rounds, and refreshes of 0.46-0.92 s against 2.5-2.6 s for a full Fast scan.

The two kinds of scan do not have to agree file by file on size. A hard-linked file is counted once, and the two
may count it at different ones of its names; and very small files, whose data sits inside the index entry itself,
take no space of their own in a Fast scan.

## Why there is no kernel driver

Fast scan already reads the index as raw sectors, which is the lowest level a driver could read at too, and from
the physical disk where that is proven safe. A driver would read the same sectors at the same speed, and add an
expensive code-signing requirement, the risk of crashing the whole PC, and antivirus suspicion. For users without
administrator rights a driver could not be loaded at all; what removes the wait there is not scanning in the first
place - the saved scan, the change journal and the background helper.

Hand-written assembly or a native C++ library would not help either: 88-94% of a standard scan's processor time
is spent inside Windows itself, listing folders, whatever the number of threads (measured on `C:\Windows`, 360,000
entries, 1 to 32 threads). The gains came from asking Windows for less work - bigger listing buffers, opening
folders relative to their parent, all cores in parallel, and listing only the folders that changed - and from
removing .NET Framework's permission check on every call into Windows (`SuppressUnmanagedCodeSecurity` on the
classes that declare them), which took a quarter to a third off the scan's own processor time.

Two shortcuts were measured and rejected:

- Opening folders by file id instead of by name is about a third cheaper, but inside a packaged-app sandbox the
  same folder then lists different contents.
- Stopping when an answer leaves the listing buffer half empty would save the last call per folder, which only
  says "no more" - but Windows often answers with part of a folder even when more would fit. Under `C:\Windows`
  it missed 126,533 of 132,234 folders.

## Finding duplicates

**Find duplicates** becomes **Stop** as soon as the search starts or enters the queue. Stopping keeps the
confirmed matches. The first matching pair gets its own UI update so a burst of matches can wait for the
next progress update. Duplicates, Recover, Cleanup and Drive health open and write scan history on a worker.
The first import of earlier saved scans can run while the pane accepts input.

By default, a duplicate search checks the current file list. A saved index for a spinning NTFS drive can
be refreshed through its change journal, and the scan engine reads other locations with the configured method.
**Use existing scan** reuses completed scans where available and reads the remaining locations. The results
show the oldest scan date. Candidate sizes come from that file list, and matching contents are read during the search.
Newly indexed locations enter the same cache used by Explore and the finder.

On the same 64,002 generated files across 65 folders on one drive, both builds found the one matching set.
Median end-to-end times were 1,336 ms for the previous current-files search, 1,372 ms for the revised
current-files search, and 57 ms using the shared scan in memory. There were eight runs in each case with
the builds run in alternating order. Current-files times varied from about 1.0 to 2.0 seconds.

Seven alternating offscreen runs per build searched the same 800 generated files in 80 folders with a
100 KB minimum and standard permissions. All runs found 400 pairs. With no covering Explore index, the
median time recorded for the search was 115.7 ms before and 114.8 ms after. With a covering index already
open, the previous build finished in 76.3 ms by using its existing file list. The new build took 98.8 ms,
including a median 21.9 ms to build a current list for Duplicates.

The Custom minimum is converted to bytes once before the search. With `--bench-dupes` at a 1 MB minimum,
five alternating runs per developer build on the same 800 generated files found 400 sets each time.
The median time inside the finder was 80 ms before the Custom option and 70 ms after, with both builds
running between 70 and 90 ms.

Two matched developer builds ran the same offscreen WPF search on 512 generated files of 128 KiB.
Each fresh process started with 128 earlier saved scans to import, then repeated the search nine times.
After one warm-up process per build, six pairs alternated order. Both builds found the same 256 pairs
on every search. Times below are medians in milliseconds.

| Measurement | Before | After |
|---|---:|---:|
| First click to the next input callback, including initial history import on the old UI thread | 68.8 | 23.6 |
| First click to completed results | 127.0 | 68.2 |
| Repeat click to the next input callback | 6.2 | 6.6 |
| Repeat click to completed results | 28.2 | 29.7 |
| Warm comparison of the same files, measured inside the finder | 6.1 | 5.7 |

**Switching pages during a drive search.** On its first visit, Explore gives input a turn between
building the page, drawing the chart and laying out the file rows. It builds the initial legend once.
Recover resolves selected paths on a worker. Lists measure repeated labels once per column and stop
measuring when they reach the column's maximum width. Duplicate results create just the heading or
file controls each visible row needs and format its modification date when it is displayed.

Three alternating pairs of fresh developer processes searched the same NTFS hard disk using its saved
7.4-million-entry index, a 1 MB minimum, system folders skipped and the Icicle chart. They read actual
files, switched through seven panes, stopped in Duplicates, restarted, then stopped from another pane.
Times are medians in milliseconds.

| Measurement during file comparisons | Before | After |
|---|---:|---:|
| First Explore visit to next input | 163.2 | 80.3 |
| First Explore visit to completed layout | 164.4 | 141.9 |
| First Recover visit to completed layout | 104.4 | 58.8 |

A separate administrator run verified direct volume reads. The next input ran 26.0 ms after Start,
3.1 ms after Stop in Duplicates and 1.1 ms after Stop from another pane. Both stops retained the
confirmed sets. The first Explore visit in this run took 106.4 ms to the next input.

Grouping keeps the first file of each size directly in the size table. A list is allocated when another
file shares that size. On an in-memory index of 600,000 files with distinct sizes, grouping and returning
the empty result took 48.1 ms before and 16.3 ms after. Managed allocations during that work fell from
76.0 MiB to 44.6 MiB. The finder also checks for cancellation within large folders and size groups.

Choose folders or drives in Duplicates to compare them in one pass. A folder already covered by a selected parent
is searched once. On Windows, two paths with the same volume and file identity already share their storage.
Those names are counted once, including when they were found under different scan roots. Before replacing a copy
with a hard link, SpaceTide checks its contents against a retained copy on the same volume.

A developer build before and after multi-location duplicate search was timed on the same 1,024 generated files
of 128 KiB in eight folders. In five alternating warm runs, both found all 128 groups of eight every time.
The median search took 0.07 s before and 0.06 s after, with a range of 0.04–0.07 s in both builds.

The progress bar covers every candidate size from the start. When the first and last bytes rule a file out,
the bar credits the full read it can skip. The byte counter shows how much file content the finder has checked.
On 192 generated files from 16 KiB to 8 MiB, the old bar moved backwards twice, once from nearly 100% to 53%.
The new bar moved forward or held steady at all 352 sampled reads. Both builds found the same 48 sets and took
a median of 0.06 s in seven warm runs each with `--bench-dupes`.

The finder reads only files that share a size. It tries the size groups with the fewest total bytes first.
It checks the first and last 16 KiB of each file. For files of 64 MiB or larger whose ends match, it also
checks 16 KiB at the midpoint. A different sample saves a full read. The page shows the active file and adds
each extra copy as soon as its whole-file hash matches. Cancelling keeps the copies found so far.

Two developer builds ran `--bench-dupes` on the same generated files, alternating order for five warm runs.
The mixed folder held 192 small pairs and four 768 MiB files with identical ends. Two large files differed
at the midpoint and the other two matched throughout. Both builds found all 193 sets. Full-content reads
fell from 3.05 GiB to 1.55 GiB. Times below are medians from the start of comparison.

| Files compared | First match ready, before / after | Search finished, before / after |
|---|---:|---:|
| Mixed folder, eight full-file readers | 647 / 29 ms | 0.66 / 0.43 s |
| Mixed folder, one full-file reader | 1,373 / 36 ms | 1.41 / 0.73 s |
| 4,096 files of 128 KiB, eight readers, 1,024 matching sets | 108 / 69 ms | 0.10 / 0.10 s |

Opening files can take longer than comparing them. The first time a file is opened for
its content, Windows' antivirus checks it, and the disk reads it for the first time. Opened again, the same files cost
a fraction of that: 0.66 ms instead of 2.4 ms a file, measured on the same files in the development session.

**The order the files are read in** matters on a spinning disk and nowhere else. Sizes put a batch's files in an
order that is all over the drive, so every file was a long way from the one before. A batch is now read by the
files' numbers in the drive's index - files with numbers close together were mostly made one after another and lie
close together, as do their records, which opening a file reads - and by path where the scan has no numbers. And
the first look, short reads here and there, goes four files at once on a spinning disk instead of one: asked for
several, a disk takes them in the order that suits its platter. Whole files are still read one at a time there.
Measured on a 26 TB hard disk nothing else was reading, on files nothing had read before - 250 a row, two rows
each, every row doing what the search does at its first look (open, the first and the last 16 KB, close):

| The first look at a file, hard disk | One at a time | Four at once |
|---|---|---|
| in the order sizes give (as before) | 16.4 ms | |
| by path | 12.6 ms | 9.0 ms |
| by number in the index | 11.6 ms | 8.7 ms |

Whole files of 1 to 12 MB gained 3 to 9% read by path. That is the reading alone: a whole duplicate search of a
hard disk has not been timed with it. On an SSD nothing changes - a search that read 3,610 files and 133 GB in
full took 26 to 35 s with the build before and with this one, run in turn seven times.

Tried, and left as it was: the byte-for-byte comparison reads a megabyte of one file, then a megabyte of the
other. Reading both at once, or in larger pieces, was no faster - 75 to 86 MB/s of each file every way for two
files on one hard disk, 2.3 to 2.5 GB/s on an SSD: Windows reads ahead in both files as it is. And how many
files are read whole at once on an SSD (`--bench-dupes <folder> --threads N`; 4,101 files, 150 GB, more than the
PC's memory holds): 4 at once took 27.5 to 31.7 s, 8 (as it is) 31.3 to 43.0 s, 2 33.3 to 37.0 s, 16 38.3 to
47.9 s. Four may be a little quicker on that SSD, but runs of one setting differed by as much - the PC was half
busy with other programs - so it stays at eight.

### Reading straight from the drive (administrator)

As an administrator, SpaceTide skips that open for plain files on local NTFS drives. It is on by default; Settings,
Scanning, "Find duplicates by reading the drive directly" switches it off. A search of fewer than 500 files reads them
the normal way, because the first direct reads in a run have taken 1-5 s in all.

1. The file is opened for its attributes only (`FILE_READ_ATTRIBUTES`), which the antivirus does not check.
2. Windows says where the file's data lies on the drive (`FSCTL_GET_RETRIEVAL_POINTERS`), and the file's record in the
   index says how far it was ever written (`FSCTL_GET_NTFS_FILE_RECORD`).
3. Those clusters are read from the volume (`\\.\C:`), whole sectors, bypassing the cache. Reading through the volume
   rather than the disk means a BitLocker drive reads decrypted, as any read does.

Measured on a real PC as an administrator (SK hynix NVMe SSD, Windows Defender), first and last 16 KB of cold files,
16 readers, each line on files of its own. Two runs (`--check-drive-reads`):

| | First run (500 files each) | Second run (400 files each) |
|---|---|---|
| the normal way: open, read both ends, close | 6.4 ms a file | 4.6 ms a file |
| straight from the drive, all of it | 2.4 ms a file | 77 microseconds a file (47 right after the normal way) |
| opening for attributes, mapping, reading the record | 34-56 microseconds a file | 29-83 microseconds a file |
| the reads alone, 16 readers | 16 microseconds a read | 6.5 ms a read |
| the reads alone, 1 reader | 128 microseconds a read | 150 microseconds a read |

In each run, whatever did the first direct reads of file data was slow - "all of it" in the first run, "the reads
alone, 16 readers" in the second, which came first there - by 1.1 s and 5.1 s in all. Everything after that was
fast. The first read through each volume handle is not the cause: timed on its own it took 0 ms. Windows Defender
looking at a program that reads a drive directly is a guess, not measured. A search would pay this once.

Whole files: 4 GB in 2.3 s against 3.3 s, and 3.5 GB in 1.4 s against 3.0 s; there the drive is the limit.

A whole search, the same PC (`--bench-dupes C:\Users\<name>`, with `--drive-reads` first, so that the direct run left
the files cold for the normal one): 907,000 files, 3,070 sharing a size with another, files of 1 MB and more.

| | Straight from the drive | The normal way |
|---|---|---|
| first and last 16 KB, 3,070 files | 3.8 s | 24.4 s |
| full contents, 2,639 files, 9.45 GB | 3.8 s | 3.5 s |
| the whole search | **7.7 s** | **28.0 s** |
| found | 900 sets, 5.83 GB | 900 sets, 5.83 GB |

Of the direct run's files, 136 were read the normal way: 100 had space at their end never written, 28 had their sizes
in another record, 4 had changed in the last 10 minutes, and 4 were whole files read before the drive's trial had
passed.

Where it could read wrongly, and what the code does about it:

- **Read the normal way:** compressed, sparse, encrypted (EFS), cloud and other reparse files; a file on another volume
  than its drive letter (a mounted folder); a file whose size changed since the scan; a file made or changed in the
  last 10 minutes; anything Windows does not map in full.
- **Space set aside but never written.** Two Chromium cache files on the real PC read differently. Each was 264 KB with
  12-16 KB written: past that point a file reads as zeros, but its clusters still hold whatever was there before.
  Such files are now read the normal way, by the sizes in the file's record. Windows hands out the records already
  fixed up (all 2,957 in the second run). That run compared 1,978 files and 177 whole files, up to 46 pieces each, and
  none read differently. 46 of its files went the normal way: 35 had their sizes in another record, 8 had space never
  written, and 3 had changed in the last 10 minutes.
- **A drive on trial:** each search reads a drive's first files both ways, and only the normal result counts. After four
  agree, the drive's direct reads are trusted, and only then are whole files read straight from it. One difference
  sends that drive back to the normal way.
- **Files being changed in memory: not handled yet.** A program that writes through a mapped view (databases do)
  changes no date until it closes the file, so the drive can hold older bytes in the meantime. Windows can say which
  programs have a file open (`FileProcessIdsUsingFileInformation`), but that takes about 3.4 ms a file, as long as the
  open it would save, so a search does not ask. At worst such a file's duplicate is missed, or a set is shown whose
  removal is then refused because the copies no longer match.
- **Removal is unchanged:** before a copy is removed or replaced by a link, it is compared byte for byte with the copy
  that is kept, both opened the normal way. Nothing is removed on the strength of a direct read.

## Renaming many files, fast

The **Rename** page works out new names for the full batch as the rules are typed. The preview shows one
configurable page at a time, with 250 rows by default. It is the one place that renames.

**List first, with the rules underneath.** The toolbar stays below the editor. Two to five rule rows fit
before the rule list scrolls, depending on the available height. The selected rule has one editor and scrolls
into view on insertion, movement and correction. With 201 rules at 1040 × 640, the developer check created
four rows and kept the Add button at its initial height. A bad pattern stops the preview. An unavailable tag
stops the sequence for that item. Both cases point to the step that needs attention.

Saved presets contain copies of the ordered rules, their fields and switches. Each preset has its own versioned
entry in Settings so other windows can save unrelated preferences. Recalling a preset appends independent
copies. Rename checks the installation directories and their ancestors using a case-insensitive lookup built
once per selection. Ordinary children of a protected location can be renamed unless a separate restriction
applies. The Windows tree, system items, registered Linux disks and the Move restrictions remain protected.

**Launch checks, 14 December 2026.** Separate developer processes ran in the order original, updated, updated,
original, original, updated. Both used the same datasets on a 32-logical-processor PC. The folder check timed
30,000 generated folder paths against 150 installation locations, with three timed passes per process after
a warm-up, including the new lookup construction. The renders used the same 20 files at 1366 × 768 and
included startup, a 300 ms delay and writing the picture. Times below are medians in milliseconds.

| Work | Original | Updated |
| --- | ---: | ---: |
| Check 30,000 eligible folders against the protected locations | 193 | 48 |
| Open Rename with Replace and Number | 1,341 | 1,355 |
| Open Rename with another 198 Replace rules between those steps | 1,351 | 1,350 |
| First draw of 13 demo charts combined, 1040 × 640 | 171 | 176 |
| Redraw of those charts | 41 | 39 |

In the same order, `--bench-add-folder` added the same 1,240 rows from 41 folders in 1–2 ms in both
builds using the original listing. With `--bench-rename --files 1000 --folders 20` every file was renamed
and restored both ways. From selection through rename took 101–128 ms before and 107–118 ms after.
The unchanged Replace planner for 500,000 generated names took 39.2–49.5 and 47.8–52.8 ms respectively
(best of five within each process). These short runs show variation in file and drawing times.

**Following one name through the rules.** The list reuses visible rows and keeps one editor for the selected
rule. With 201 rules and no files, the editor check created 6 rows at 1040 × 640 with 125% scaling and 10 at
1366 × 768. The example uses the same compiled steps as the batch. It keeps intermediate names only for one
item, before resolving conflicts. It uses cached file details and works out the item's number among eligible
matches without retaining the batch's temporary numbering arrays.

Five paired developer runs per case alternated the build order on 30 empty files with camera names at 1366 × 768.
The median from process launch through PNG output (`--offscreen --demo --view rename --delay 300 --render`,
including that 300 ms delay) was 1,338 ms before and 1,351 ms after for Replace and Number. Adding 198 more
Replace rules between them took the totals to 1,608 ms before and 1,349 ms after. These times include startup,
file listing and drawing the preview.

Two runs per build of `--bench-rename --files 2000 --folders 20` reversed the order for the second pair.
Both rename methods restored all 2,000 files in every run. Planning 500,000 generated names took the following
times, using each run's best of five.

| Rules | Before | With step examples |
| --- | ---: | ---: |
| Replace | 47.8–49.8 ms | 37.0–40.6 ms |
| Replace, number, letter case and extension | 138.5–166.3 ms | 154.2–159.7 ms |
| Pattern, date and new name | 179.2–197.0 ms | 183.9–184.2 ms |
| Same name for every file, with conflict numbering | 165.7–170.1 ms | 164.2–170.0 ms |

The previous editor rebuilt the controls for every rule when the list changed. Five alternating
developer runs per build rebuilt and laid out four rules 35 times at 1308 × 900. The median was 15.2 ms before
and 15.8 ms with the new rule actions. The timing excludes file reads and preview planning.

With the name variables in a menu and preset options collapsed, the same four-rule layout took 9.1 ms versus
15.1 ms in the previous developer build. These medians use five alternating runs per build, with 30 rebuilds
per run after warming up. The test excludes file reads and preview planning.

**Large imports.** For a freshly selected folder, the finder can pass its selected node IDs to Rename directly.
Rename resolves each parent path once and prepares the entries while reading the folders from disk. It checks
the live identities and names before marking the batch ready. Only the current preview page has display rows.

Developer timings used 1,000 or 2,000 folders of 1,000 generated files on local NTFS. The files were already
indexed and the directory cache was warm. Times run from expanding the folder selection through building the
first page and preparing a simple Replace rule. They include reading the folders again to verify the selected
files, and exclude the initial scan, drawing, and actually renaming files. The original build stopped at 500,000.

| Requested | Previous batch ready | Updated first page bound | Updated full batch ready |
|---|---:|---:|---:|
| 1,000,000 files | 1,339 ms for 500,000 | 259 ms | 380 ms (352–488 ms) |
| 2,000,000 files | 1,832 ms for 500,000 | 537 ms | 762 ms (675–986 ms) |

Medians use three runs per build for one million files, and three previous and six updated runs for two million.

**Each folder is read once.** Whether a new name is taken, and how large each file is now, used to be asked of the
disk file by file: two questions about every new name, one about every file. A folder can be listed instead - names,
sizes and dates come back hundreds at a time (`NtQueryDirectoryFile`, as the standard scan lists folders). Measured
on a folder of 20,000 files: 35 microseconds a file to ask whether its new name is taken and 26 to ask its size,
against 0.07 microseconds a file for one listing that answers both - 1.4 ms for the folder instead of 1.2 seconds.
The page lists a folder when its files are added, and again whenever the page is opened; in between, nothing it does
touches the disk.

**The new names are worked out in memory.** The files are a set of arrays, not an object each. The rules run over
them on up to 8 threads; then, folder by folder, names that are taken are settled and the order is worked out - a
file whose new name is another file's present name goes after it. A few thousand files are done on the spot at every
key pressed; more go to other threads, where a newer change overtakes the one being worked on. The list makes a row
only for a file that is on screen, and compares its old and new name letter by letter only then.

What limits a plan is the strings it makes, not the work on them: with a string for every step of every rule, 8
threads were as fast as 32 and only twice as fast as 2 - they wait for memory. So a name is now worked on in a
buffer the thread keeps: text is found, put in, taken out and numbered there, and one string is made at the end -
none at all for a name the rules leave as it is. Only what .NET does in strings alone goes through one on the way:
regular expressions, title case, date formats, the placeholders. And a name is hashed once: a plan asks of every
new name whether it is taken in three or four tables, so the hash is carried along with the name, and the names the
files have now keep theirs from one plan to the next.

**A rename is one visit to the file.** The folder is opened once and each file is opened by name relative to it.
The same handle checks its size, last write time, creation time and file ID where available, then gives it the
new name with "never replace" (`NtSetInformationFile`, `FileRenameInformation`). The full-path method also opens
the file and renames through its verified handle. Up to four folders are worked on at once, in a run and in its undo. More
threads in one folder gained nothing (95-104 microseconds a file with 2 to 16 threads against 107 with one: Windows
changes a folder one rename at a time), so a folder has one.

Measured with `--bench-rename` on another PC than the figures further up: a Ryzen 9 9950X3D (32 threads), an NVMe
SSD, Windows 11 with Windows Defender, without administrator rights. 20,000 files of 1 KB; the fastest and the
slowest of the runs made (seven in one folder, five in 200 folders, over a few hours). "Before" is the move
dialog's plan and run, which renamed until the page was there:

| 20,000 files | Before | Now |
|---|---|---|
| In one folder: working out the new names | 0.68-0.87 s | 16 ms |
| In one folder: renaming | 4.2-5.4 s | 1.6-2.9 s |
| In one folder: undoing | 4.1-5.2 s | 1.9-2.7 s |
| In 200 folders: working out the new names | 0.59-0.78 s | 16-19 ms |
| In 200 folders: renaming | 3.6-4.9 s | 1.1-1.8 s |
| In 200 folders: undoing | 3.5-4.9 s | 1.1-1.2 s (2.2-2.8 s while it put the folders back one after the other) |

The rename itself is what is left: 55-150 microseconds a file on that PC from run to run, of which opening and
closing the file take about 20. The plain way (`MoveFileEx` by whole paths, the size asked first) took 2.8-2.9 s in
one folder and 1.3-1.4 s in 200 in the same runs. A first version of the plan took 7 seconds when 10,000 files were
given the same name: each looked for a free ` (2)`, ` (3)` ... from the start. Each now goes on from the number of
the one before: 4-6 ms.

Working out the new names alone, on made-up lists - what a key pressed in a rule costs (the best of 5 each time,
two runs; "replace text", and three rules at once). In brackets, what it took with a string per step and the names
hashed at every lookup:

| Files | Replace text | Pattern, date and new name |
|---|---|---|
| 10,000 in one folder | 1.3-1.6 ms (3 ms) | 6-8 ms (8-12 ms) |
| 100,000 in one folder | 17-22 ms (34-58 ms) | 70-74 ms (83-103 ms) |
| 100,000 in 1,000 folders | 12-13 ms (18-29 ms) | 56-76 ms (69-75 ms) |
| 500,000 in 50 folders | 49-52 ms (116-144 ms) | 241-259 ms (342-398 ms) |

The second column gains little: a regular expression, a date and the placeholders are the steps that still go
through strings. Part of its gain on the largest list came later, from giving each thread its own pattern object
(286-314 ms before that, five runs of 241-259 ms after; see [Search](#regular-expressions-in-search) for why) - the
smaller lists did not change by more than runs differ. A rule on its own, on one thread, costs 0.03-0.06
microseconds a name where it works in the buffer (replace text, add, remove, number), 0.1 for lower case, 0.3-0.5
where it goes through a string (a pattern, a date, title case, a new name from placeholders) and 0.8-0.9 for Tidy up,
which is a pattern that looks at every character.

A folder of many files is put in File Explorer's order on all cores, and so is the list at a click on a column: 500,000
names in 120-127 ms where one thread took 0.7-1.2 s (see [The program itself](#the-program-itself)).

What stays as it was: the names Windows would refuse are caught on the text itself, nothing is overwritten,
protected places are never touched, every file renamed is written to the run's log as it is done, and Undo puts a
file back only if it is still there under its new name, the same size, with its old name free (through the open
folder too, so undoing is as quick as renaming). The fixtures check the rules, the plan and the list on made-up
folders, and real renames and undos in the test folder - both through the open folder and the plain way.

The empty preview offers file and folder pickers. The table appears when the first file is added.
With `--render-all` scanning `C:\Windows`, opening the empty Rename page for the first time took 35 ms
before this change and 35 ms after.

The scan on screen follows when the page is left: the folders that changed are read again, once, however many runs
there were.

A driver would not make renaming faster either. What is left of a rename is spent inside Windows - the file system
and the filter drivers above it - and a driver of ours would sit in that same path. The only way under it would be
to write NTFS's own structures on a volume Windows has mounted, which is how drives are corrupted. The gains were
taken where they are safe: asking less (a listing per folder, a visit per file) and working in memory.

### What a file says of itself

The Date rule can write the day a photo was taken or a film recorded, and a new name can be made from `{taken}`,
`{camera}`, `{artist}`, `{title}`, `{album}` and `{track}`. That is the only part of the page that reads the files
themselves rather than their folders, so it is done once and only when asked:

- **The same reader as Recover's.** `FoundMeta` already read a found file's EXIF, ID3, FLAC and Ogg comments, MP4
  header and PDF information to name it; it now keeps each part apart (`FileTags`), and Recover's name and date are
  put together from them as before (the fixtures that check Recover's names pass unchanged). It reads up to the first 64 KB
  of a file, and further on only where a kind keeps its notes there: an MP3's last 128 bytes, a PDF's last 64 KB, a
  FLAC's blocks, an MP4's movie box (up to 2 MB). The reader never writes to the source files.
- **Date sources.** `{date}` and `{created}` use Windows last-write and creation times from the directory listing.
  The Rename page treats the first UTC day of FILETIME (1 January 1601), negative values and out-of-range
  values as unavailable. It preserves the raw timestamps for identity checks. For `{taken}`, the example names
  the source. Photos use EXIF DateTimeOriginal, then DateTimeDigitized, which may be a scan date. Only Recover
  falls back to EXIF DateTime. Videos use the creation time in the movie header (UTC), displayed in local time.
  The explicit `{date taken or modified}` variable uses the Windows last-write time if the embedded date is
  missing. Selecting an item shows which source supplied its date.
- **Read once, kept with the list.** The list of the page has a slot per file, empty until a rule first asks; it is
  then filled on up to eight threads for most reads. With at least 512 files waiting, a date-taken preview
  checks whether they share a fixed rotational drive. If at least 256 still need opening after cache hits, it
  can queue up to 32 reads to give that drive more choices for its next seek.
  The page shows progress below the list. A list made from it - files added,
  sorted, the disk read again after a run - keeps what was read of every file whose size and last change are the
  same, so typing in the rule reads nothing again. A plan without such a rule reads nothing at all.
- **Nothing downloaded.** A file only in the cloud (offline, or fetched when it is opened or read: the attributes
  OneDrive and its kin set) is never opened - the listing says so - and the list says why it keeps its name.
- **No name with a gap.** A file that does not say what a rule asks - a screenshot has no date taken, a song may have
  no track - keeps its name, and the list says why ("it does not say when it was taken"), rather than get " - Title".

The live preview checks the rules and item eligibility before requesting metadata. It skips unrelated file types
and rows outside the name filter. It samples up to eight eligible files starting at the page in view, plus a
selected example if needed. Cached entries count toward the eight so typing does not read another batch.
The status identifies the rule and source, distinguishes automatic sampling from a full preview and shows
how many files still need checking.
**Preview all names** reads the remaining files in adjacent groups. The first file can supply the editor example
while the other examples are being read. A partial plan has no run order and cannot be applied. The full plan
checks all matching items and resolves name conflicts. A TIFF read starts with 4 KiB. If a directory or relevant
field needs more bytes within the 64 KiB limit, the reader fills the rest of the header.

On a full preview, Rename can reuse a successful read of a photo without usable tags across launches.
On fixed NTFS drives it hashes the volume serial, file ID, length, creation, last-write and change times, and
the reader kind. The change time usually advances even if an editor restores the last-write time. Each entry
is the first 16 bytes of SHA-256. The data folder holds up to 65,536 entries in `rename-empty-photos-v1.bin`.
SpaceTide checks this cache when at least 2,048 files are waiting, or 512 on a single fixed rotational drive.
The version changes when the reader learns to recognize more tags. Links, incomplete reads and missing
identity fields never populate the cache. The cache saves no names, paths, tag values or photo contents.
The next full preview still checks every proposed name for conflicts.

**Full photo previews on a hard disk, 14 December 2026.** Three runs of each developer build in turn on the
same large mixed tree timed the offscreen Rename page from requesting the full preview to the completed
layout. Both builds had already listed the folder and sampled eight files. For this comparison only, the
test copies used aligned, unbuffered header reads to bypass the Windows file-data cache. Drive and directory
caches could still be warm. With no saved fingerprints the median fell from 11.09 s with eight workers to
8.47 s with up to 32. Including the first fingerprint save in a separate run took 8.55 s. Two subsequent
launches took 227 ms and 54 ms for the full preview. The proposed names matched. Savings depend on the
proportion of unchanged photos without usable tags.

The cache has a setup cost. With 384 generated JPEGs on an SSD, always checking the cache took 14.34 ms
on repeat previews. Skipping both the device query and fingerprint lookup took 8.61 ms versus 8.54 ms
before these changes (three runs per build, same unbuffered test). With 2,304 generated JPEGs the first
full preview took 48.07 ms including the save. Subsequent runs opened 708 files including the sample and
took a median 22.57 ms after the sample, versus 2,304 opens and 23.72 ms previously.

The standard `--bench-rename --files 2000 --folders 20` uses generated photos with EXIF and a warm
Windows cache. Three alternating runs per build gave these medians. All six verified both rename methods
and restored the generated files. These tests do not exercise reuse across launches.

| Operation | Before | After |
| --- | ---: | ---: |
| List 20 folders | 14.1 ms | 14.1 ms |
| Plan 2,000 names | 15.2 ms | 15.2 ms |
| Read 2,000 JPEG headers | 13.3 ms | 14.5 ms |
| Plan names from the Windows date | 1.1 ms | 1.1 ms |
| Plan pattern, date and new name for 500,000 items | 176.7 ms | 185.8 ms |
| Folder selection through rename of 2,000 files | 180 ms | 177 ms |

On 14 December 2026 two developer builds ran in turn on 15,035 generated 64 KiB TIFFs in 35 folders with
the original EXIF date in the first block. Each call to `RenamePlan.Make` used a fresh list with empty tag slots,
`{taken:yyyy-MM-dd HH.mm.ss} {n}` and either all files or indices 0–249. The table gives medians of 15 warm
calls per case per build. Windows process I/O counters measure logical bytes read. The filesystem cache was warm,
so these timings do not measure a cold drive. Both builds returned the expected counts and dates.

| Preview | Before | After | Read before | Read after |
| --- | ---: | ---: | ---: | ---: |
| All 15,035 TIFFs | 44.20 ms | 37.30 ms | 939.69 MiB | 58.73 MiB |
| 250 matching TIFFs | 41.32 ms | 1.20 ms | 939.69 MiB | 0.98 MiB |

In a separate comparison of the initial preview on that same dataset, the previous build opened 15,035 files
(939.69 MiB, 42.10 ms). The new preview opened eight (32 KiB, 0.33 ms). These are medians of 15 warm plans
per build with an empty tag cache, excluding folder enumeration, screen rendering and the subsequent full
preview. Neither build needed to open files for the Windows dates.

The common `yyyy-MM-dd HH.mm.ss` format writes directly into the name buffer. Templates reuse the other
rule buffer and extract an extension only for `{ext}`. Three runs per developer build in alternating pairs
of `--bench-rename --files 2000 --folders 20` gave the following medians. Both methods renamed and restored
every file on every run. The JPEG read and full rename timings overlapped and showed no improvement.

| Operation | Before | After |
| --- | ---: | ---: |
| Read 2,000 cached JPEG headers | 11.6 ms | 12.0 ms |
| Make names from date taken and camera | 1.5 ms | 1.1 ms |
| Make names from date modified and folder | 1.4 ms | 1.0 ms |
| Plan pattern, date and new name for 500,000 items | 147.0 ms | 142.9 ms |
| Folder selection through rename of 2,000 files | 171 ms | 182 ms |

Measured with `--bench-rename` on 1 December 2026 (the desktop PC of the other figures, NVMe SSD; six runs of the
build before and of this one, in turn, while other programs were building on the same PC):

| | Before | Now |
|---|---|---|
| 20,000 files: working out the new names | 18.3-23.8 ms | 18.4-24.2 ms |
| 20,000 files: renaming | 2.0-6.9 s (median 2.6) | 2.2-3.0 s (median 2.5) |
| 500,000 made-up names: replace text | 47-79 ms (median 51) | 36-74 ms (median 45) |
| 500,000 made-up names: pattern, date, new name | 265-651 ms (median 288) | 241-563 ms (median 278) |
| 500,000 made-up names: replace, number, case, extension | 146-307 ms (median 179) | 168-283 ms (median 194) |
| 20,000 photos with EXIF: what they say, read once | - | 127-722 ms (median 165; 6-36 us a file) |
| 20,000 photos: the new names from `{taken} {camera}` | - | 21-29 ms |
| 20,000 photos: the same from the files' own dates | - | 20-29 ms |

A plan without these rules costs what it did: every row moves within what the runs differ by, some up and some
down - the part of a plan this does not touch, settling taken names, moved as much. The photos were written just
before they were read, so they came from Windows' cache: the reading's own cost, not the disk's. A camera card or a
hard disk adds its own time per file, once.

On 8 December 2026, `--bench-rename <scratch folder> --files 20000 --folders 200` ran three times per build in alternating
order on the same local NTFS folder. Every run renamed and restored all 20,000 files. An extension rule
that targets specific extensions prepares its list once and compares the suffix in place during planning.

| Rename timings | Before | With extension targeting |
|---|---|---|
| 20,000 files, first plan | 18.0–19.0 ms | 18.4–20.9 ms |
| 20,000 files, folder selection through rename | 1,355–1,661 ms | 1,389–1,666 ms |
| 500,000 generated names, replace, number, case and extension | 121.2–142.4 ms | 121.2–135.6 ms |

## File selection and deletion

Delete and Rename share one **Add files or folders…** dialog with a single view. The list on the left shows
the open folder and, once a name or filter is entered, what a search below it finds. Everything ticked waits
under **Items to add** on the right and reaches the tool only when the Add button is chosen. The dialog starts
at the tool's previous location or the current Explore location. If neither is available, it looks for a recent
scan in memory or the last scan when reopening is enabled. Without a starting location, it lists the drives.

A folder no scan covers is read one directory at a time with `FolderListing` on a worker. The virtualized list
shows folders first, then files. Ticks survive opening other folders, searching and paging. **Add all
matching** takes a whole search result as one item to add: the IDs the search already holds, with the rows
unticked afterwards kept as exceptions, so no row or path is made per match. Delete shows which items a ticked
parent already covers and reviews each outer folder as a unit. It can preview counts from an open scan, with a
fresh review before confirmation.

For Rename, a choice says what a folder among the items to add gives: its own name, the files directly in
it, the folders directly in it, and whether that reaches every depth. One choice holds for all the folders. The
arrow on a folder's row gives that folder a choice of its own, so one folder can give its files while another
gives only its name; the boxes then speak for the rest, and the page remembers only their answer. The dialog
says that a folder's new name leaves the names inside it alone, and each folder shows exactly how many items
it adds. A folder ticked in the list is counted from the scan the list shows. Overlapping folders are counted
once: a folder gives its files once and its folders once, whichever items ask for them. A folder from the disk
(dropped, pasted or typed) is read for the choice made: not at all for its own name, one listing for what is
directly in it, and its whole tree only with **Include subfolders**. `RenameList.ReadWhole` lists the folders
of one depth several at a time, puts each folder's sub folders in order on all cores, and returns the folders
in the order a walk gives. The read stays with the item, so another choice is counted from memory, and Add
fills the list from it. No folder is listed twice.

For Rename, a typed, pasted or dropped folder is also looked up in the scans the app holds: the one the dialog
shows, then Explore's and those the tools made, newest first. Nobody picked such a folder from a dated list, so
what it gives is still listed from the disk, and the age of a scan cannot change what joins Rename: a file made
after the scan is counted. The scan is used where it saves a wait. A folder it knows to hold 20,000 entries or
256 folders or more, taken at every depth, is counted from the scan at once; its line says when it was scanned
and the total says "About". When Add is chosen the folder is listed from the disk, once, and the list is filled
from that read. Delete looks a typed path up only in the scan the dialog shows and reviews any other on the
disk, as before.

A scan made in this dialog (**Scan now**) is kept for Explore and the other tools like any other. A folder
read for Rename is not kept as a scan. It holds what Rename needs of each entry (when it was created, its
attributes), stays out of Windows' hidden system folders and follows no link, where a scan counts every
folder, sizes on disk and hard links. A scan made from such a read would show Explore other numbers than its
own scan of the same folder, so none is made.

Folders dropped or pasted on the Rename page ask the same question in the same dialog, reduced to the items
and the choice. The page offers the last answer again for as long as SpaceTide runs. Files alone are added
without a question. The dialog lets go of what it read when it closes, and Rename when the list has the files.
From 100,000 entries held, a compacting collection then gives the memory back.

Measured on 12 and 13 December 2026 with the developer copy (32 threads, NVMe SSD, folders already read once;
other work ran on the PC, so the figures move from run to run). `--bench-add-folder <folder>` adds a folder to
Rename with its files and folders at every depth, the earlier way (listed for its folders, read again to check
them, read again for its files) and from one read. Both give the same rows with the files in the same order.
Medians of five rounds for the first folder and of three for the second:

| Adding a folder with everything in it | 100,364 files in 7,613 folders | 2,469,425 files in 358,268 folders |
|---|---|---|
| Read again on Add, as before | 496 ms | 29.8 s |
| Counted and added from one read | 138 ms | 7.3 s |
| of that, filling the list | 52 ms | 2.1 s |
| The tree read alone, one folder at a time | 194 ms | 13.0 s |
| The tree read alone, by depth | 97 ms | 4.3 s |
| Memory before (private bytes) | 38 MB | 46 MB |
| counted, the read held | 62 MB | 690 MB |
| added, the read still held | 79 MB | 1,115 MB |
| the read let go, the list kept | 58 MB | 513 MB |
| the list cleared | 44 MB | 53 MB |

An earlier run of the same build gave 197 ms and 6.9 s from one read. The scanner reads the larger tree in
2.7 to 3.4 s, where the read for Rename, which keeps every name and creation time, takes 4.0 to 4.3 s. One
timed run of the larger folder spent 3.96 s reading, 0.26 s counting, 0.93 s on the rows of its 358,268 folders
(each path split and its folder looked up, one after another) and 0.61 s on its files, on all cores. Putting each
folder's sub folders in order on all cores instead of one took the read from 4.4-5.0 s to 3.3-3.6 s in runs made
one after the other.

The rows of the folders were then made cheaper, the same day. The dialog hands Rename a path for each folder,
and Rename asked `System.IO.Path` which folder each path is in and looked that folder up. Now a path written
the usual way (a drive letter, then names with one backslash before each and no dot or space at their end) is
cut at its last backslash where it stands, and a path written like the one before it up to that backslash is
in the same folder and is not looked up at all. `System.IO.Path` is asked about every other path, as before;
a fixture holds 814 paths, pairs and orders of paths against its answers, device names, other drives, shares
and too long paths among them. The reads held are found from the side of the folders that have rows to check,
which are fewer than the reads: the folders are indexed, each read is looked up once by its exact spelling,
and only for a folder not found that way are the reads gone through again whatever the capitals.
`--bench-add-folder` times the two steps alone. Both builds in turn, the trees growing a little meanwhile:
three runs each on the first folder (medians of five rounds), two each on the second (medians of three):

| Step | about 101,300 files in 7,700 folders, before | after | about 2.5 million files in 361,000 folders, before | after |
|---|---|---|---|---|
| The folders' own rows from their paths | 13, 16, 15 ms | 3, 3, 2 ms | 1,145 and 989 ms | 485 and 440 ms |
| Their reads found among those held | 3, 4, 3 ms | 2, 2, 1 ms | 341 and 402 ms | 111 and 120 ms |
| Filling the list, all of it | 56, 60, 50 ms | 44, 38, 37 ms | 2,246 and 2,353 ms | 1,615 and 1,738 ms |

Tried first and not enough alone: only the "same folder as the path before" part. On the larger tree 39 % of
the paths begin another folder, since most of its folders hold two or three sub folders, and the first step
went from 958-1,062 ms to 726-921 ms. What is left of that step is mostly the look-up of each new folder
whatever its capitals and of each name within its folder (182 and 72 ms of 552 ms in one timed run); both are
what keeps a folder and a file in the list once.

The paths were then left out, on 13 December 2026. The dialog made a path for every folder it took one by one,
and Rename cut each back into a folder and a name and looked both up. Now the dialog hands Rename each read
with the places of the entries picked from it, and Rename makes those rows from the read: a row's folder is
its read's and its name is the entry's. The list is the one the paths gave, row for row: the picked entries of
every read first, in the order handed over, then every folder's files; the folders numbered in the same order;
an entry left out where the list already has a row of that name in its folder. Where `System.IO.Path` might cut
a path another way (a share, a name ending in a dot or a space, a path too long for it) and for a folder handed
over twice, the rows join by their whole paths as before. The dialog still puts a path together for an entry
where it has one to look up: in a folder with items already in the list or with an item given as itself, in a
folder that holds one name twice, and in every folder once something was left out. A fixture makes 29 lists
both ways and compares every row and every folder, and 12 more that must go by their paths.
`--bench-add-folder` no longer times the two steps above: it fills the list both ways and compares the two
lists (2.8 million rows: the same). Both builds in turn on a quiet PC, three runs each on the first folder
(medians of five rounds), two each on the second (medians of three):

| Step | 101,517 files in 7,712 folders, before | after | 2,456,937 files in 358,214 folders, before | after |
|---|---|---|---|---|
| Counted and added from one read | 79, 88, 80 ms | 83, 83, 72 ms | 3,785 and 3,582 ms | 3,222 and 3,051 ms |
| of that, filling the list | 29, 37, 25 ms | 35, 30, 21 ms | 762 and 868 ms | 590 and 512 ms |
| Memory counted, the read held | 63, 63, 63 MB | 61, 60, 61 MB | 724 and 725 MB | 644 and 647 MB |
| Memory added, the read still held | 80, 80, 78 MB | 72, 71, 71 MB | 1,180 and 1,195 MB | 880 and 918 MB |

Filled by whole paths in the new build, the same lists took 29, 29 and 20 ms and 1,035 and 1,016 ms. On the
smaller folder the two builds cannot be told apart. On the larger one about half a second and 280 to 300 MB
are gone, and the read of the disk is most of what is left: 2.6 to 2.7 s of 3.1 to 3.2 s.

Tried and left out: the folder a read belongs to is found by its path whatever the capitals, and each path is
hashed twice for that, one after another. Hashed once, on all cores, that step took 51 to 67 ms instead of 112
to 136 ms for 357,000 folders, but the first read of a run then took 2 to 3 ms longer for a list of any size,
for the code compiled before it (medians of 25.2 and 22.3 ms, eight runs each). It would have paid for itself
from some 10,000 folders in one add. Also tried: seeing that a folder holds no name twice without making a
table of its names; the checking of the folders took 448 and 275 ms with it and 425 and 338 ms without.

`--bench-rename <scratch folder> --files 20000 --folders 200`, five runs per build in turn, read the folders in
28.2 to 80.6 ms before (median 35.1) and 25.9 to 44.0 ms after (median 31.8). With the cheaper rows, three
runs per build in turn: 28.1, 30.6 and 32.5 ms before, 26.2, 26.8 and 30.7 ms after.
With the rows made from the reads, five runs per build in turn: 19.1 to 20.2 ms before (median 19.6), 19.7 to
23.3 ms after (median 20.1). Most of that is .NET compiling the code the first time it runs, and there is more
of it now. Four more runs each, with the read and the list timed apart and both done a second time: the first
list took 10.7 to 11.3 ms before and 12.0 to 13.1 ms after, the second 0.7 to 0.8 ms and 0.6 to 0.7 ms (the
folders were read in 7.8 to 8.4 ms and then in 1.7 to 2.2 ms by both). Compiled alone, the two methods of a
plain read that grew take 4.1 to 4.2 ms before and 4.6 to 4.7 ms after. What only picked entries need is in methods of
its own, which a read that picks none does not compile, and the window compiles the program's code ahead while
it has nothing else to do (`WarmUp`): the 1 to 2 ms are met once, by a folder added in the first moments after
a start.

The dialog itself builds more than the two-section one did: the list, the items to add and the choices at
once. A temporary timer in both builds, eight runs each in turn, put the card built and laid out at 11 ms
before and 26 to 28 ms after for Rename, and at 12 to 14 ms before and 19 to 38 ms after for Delete, once the
program's code is compiled ahead. As the first thing after a start, before that, it took 40 to 50 ms before
and 109 to 114 ms after for Rename, 37 to 38 ms and 82 to 92 ms for Delete. The whole `--render --dialog add`
run, from start to picture, took a median of 2,687 ms before and 2,709 ms after for Rename and 2,602 and
2,636 ms for Delete (ten runs each in turn).

Search first looks for a completed tree that covers the selection, including a wider scan containing the
selected folders. It uses that tree in place. If drives or folders were scanned separately, it combines
the selected branches on a worker and shows the oldest scan date. Saved scans participate only when
reopening is enabled. **Scan now** reads just the missing locations. **Refresh scan** reads all selected
locations again. Stopping a refresh brings back the previous results.
Only newly scanned locations are written to disk. The combined view is never saved as a fresh scan.
Explore keeps its own location.

The finder applies name and size filters to files and folders within that source. Only the items to add change the
worklist. The shared size picker offers presets and converts custom amounts and units to inclusive byte bounds.
Delete and the finder can set both bounds. In Duplicate files the picker sets the minimum. A queued item's path
stays with it when the source changes.

Explore and the Delete finder draw a blue shield on the icon of each item that fails the scan's deletion
checks. The Rename finder marks folders it won't rename and leaves their contents available: ticked, such a
folder adds only what is inside it. The whole icon explains the restriction on hover and to screen readers. Explore ignores the old
`protection` column in saved layouts and keeps the other columns in their chosen order.

With the developer build scanning the same 263,735-entry Windows folder, `--render-all` opened Explore in
189 ms before moving the shield and 183 ms after. Reopening took 14 and 24 ms, and opening the largest folder
took 17 and 18 ms. In the 300,000-file folder in `--explore-controls-test`, reaching the final row took 379
and 361 ms, with 175 row objects created in each run. Each figure is from one run per build.
In a separate pair of runs, the same folder scrolling check took 300 ms before the label change and
322 ms afterward, with 175 row objects in each run.

In the same 300,000-file check, reaching the last row took 215 ms with a separate column, 210 ms with
the shield beside the name and 248 ms after allowing for the shield in the automatic name width. Each
run created 175 row objects. Timings varied with other work on the machine.

The current tree draws the shield inside the icon's existing space, freeing the 17 units previously
reserved after the name. Explore, the live scan browser, Search, Largest files and the two finders share
one vector shape and theme brush per kind. The scan already identifies the locations and holds the names
that classify files. Drawing icons needs no shell calls, disk reads or new per-file fields in the index.

Six pairs of offscreen developer builds ran `--scan demo --scan-test times.txt --tree-times`, alternating
which build ran first. For 300,000 files the median of the eight-operation medians went from 19.62 to
15.30 ms to expand and from 5.50 to 8.23 ms to collapse, including layout. Both builds reached the final
file with 105 row objects. Switching into one of two expanded drives went from 27.36 to 25.46 ms and
returning to both went from 31.81 to 30.24 ms.

To check the slower collapse, a temporary timing probe recorded garbage collections and 36 warm cycles
per process, twice per build, reversing the order. Collections fell on different steps of the cycle.
Median expansion took 21.22–21.49 ms before and 18.80–18.98 ms after, collapse 6.29–6.71 ms before and
5.72–5.75 ms after. The complete expand and collapse cycle took 27.57–28.67 ms before and 24.73–24.83 ms after.

Two runs per build of `--render --demo --view explore --chart-times` at 1366 × 768 on 298,073 entries
gave identical medians across 13 charts, 12 ms for the first draw and 3 ms for the next. In two runs
per build of `--bench-search` on three million generated names, finding “setup” took 1.2–1.3 ms before
and 1.1–1.5 ms after. Collecting the largest 1,000 files took 2.0–2.4 and 2.2–2.4 ms. These last two
timings exclude drawing. The release executable grew by 4,096 bytes.

The finder checks logical size bounds before ranking results. It keeps the first two pages of matching IDs
and builds rows only for the visible page. Opening the same unfiltered scan again reuses those IDs and the
total count while the tree version and page size match. The tool still checks protection and list membership
for each displayed row. Paging further doubles the ordered prefix until a full parallel sort is appropriate.
The current rows and page range stay visible while that work runs.

Four pairs of developer builds ran in alternating order, timing the Rename dialog through layout of the
first 100 rows at 1308 × 900. Each process opened the same generated five-drive scan with 17,911,400 matches
five times. The first opening includes accepting the old location chooser with the drives preselected.
The check supplied drive information in memory and excluded drive discovery, path validation, user time and
building the index. Times are medians from four first opens, 16 reopens and eight size changes per build.

| Five simulated drives | Previous | Updated |
|---|---:|---:|
| First opening from the tool | 206 ms | 174 ms |
| Reopen the same results | 84 ms | 55 ms |
| Apply a one-byte minimum, keeping all matches | 513 ms | 50 ms |

In four more alternating pairs with the location already supplied to both dialogs, the 298,072-match
demo took 39.5 ms before and 43.8 ms after across 20 openings. Its size filter took 19.5 ms before and
11.2 ms after across 16 changes. For two separately indexed folders of 12,000 generated files each,
opening their combined results took 57.8 ms before and 45.5 ms after across 20 openings. The combined
index was absent each time. The old finder enumerated both folders again. Both displayed 24,002 matches.

On a generated index of one million files with 250 rows per page, the median time from opening the finder to
first-page layout fell from 181 ms to 38 ms. The first Next click took 41 ms before and 4 ms after. These are
ten WPF measurements per build, five openings per process, with build order reversed for the second pair.

With 64,000 generated files in 64 selected folders on one drive, first-page layout took a median of 1,016 ms
before sharing finder scans and 838 ms after with the in-app cache empty. Reopening the same finder went from
995 ms to 33 ms. Both builds returned 64,064 matches and laid out 250 rows. These are six before and six after
pairs in alternating build order on the same Windows PC using the standard scanner and the memory cache.

Delete accepts files and folders from the finder, the pickers, File Explorer drag and drop, and Ctrl+V.
For folders selected from the finder or Explore, and directly picked folders that match paths inside an open
scan, the queue shows size and recursive counts from that scan after verifying each folder's identity and path. When the user chooses a deletion action, Delete reads each such
folder into a private index and uses the current totals in the confirmation. Dropped and pasted folders are read
when they enter the queue. If the folder changes during review, Delete retries once when the volume, file ID and
creation time still identify the same folder. A replacement folder must be selected again after refreshing the scan.
Selecting a folder covers its descendants, including any rows for those paths. The confirmation lists the
selected roots and totals. Folder contents are checked again when the operation starts. Permanent deletion
removes only reviewed entries and uses the same handle-based directory removal as Explore. Overwrite methods
use the per-file writer and then remove the empty directories. The Recycle Bin moves a verified folder together.

On a local NTFS fixture with 55,200 files and 6,464 subfolders, reviewing one indexed folder for the queue took a
median of 75.0 ms (68.7–78.1 ms) before and 0.13 ms (0.07–0.32 ms) after, with identical counts and size. An existing
index and warm file-system cache were used for both builds. These are ten measurements per build, in five-run
batches in before/after/after/before order, timing the Delete pane's folder inspection without window layout.

On Delete, right-click a row to remove selected items from the queue. Clear list removes all queued entries,
including files hidden by filters. The red action
applies to selected rows, or to all shown rows when none are selected. Its label names the operation and count.
The confirmation lists the paths before any files change. The DoD-style preset shows final verification
switched on and required. Other overwrite methods remember the optional switch when changing presets.

The method controls and their explanations sit in the action card above the file list. The result count sits below
the rows. The pane measures the
explanations at the available width so selecting a longer one keeps the list and review action in place.
With 1,000 generated rows, cycling through all seven methods used to change the list height by up to
36 device-independent pixels in an 826-pixel-wide pane and 19 in a 1,706-pixel-wide pane. Both now
stay within the same bounds for every method. On the same rows, the median WPF time per method change
and layout fell from 1.34 to 0.59 ms at the narrower width and from 1.84 to 0.93 ms at the wider width
(seven measured batches of 280 switches per width, after one warm-up batch).

After putting the method picker and review button on one row and matching Rename's file controls, seven
alternating developer runs per build of `--offscreen --no-elevate --demo --view delete --size 1500x882 --delay 100 --action preview --render`
used the same 12 preview files. Including startup, the requested delay and writing the PNG, the median was
1,180 ms before (1,057–1,225 ms) and 1,170 ms after (1,058–1,295 ms).

After aligning the controls cards with Duplicate files and adding folder results to Delete, five alternating
developer runs per build rendered each pane at 1500 × 882 with the same 100 ms delay. Median time from
launch through PNG output was 1,181 ms before and 1,059 ms after for Delete with 12 preview files. Rename
with an empty preview took 1,062 ms before and 1,073 ms after. Five alternating `--bench-delete --files 3000`
runs per build measured the shared checked deletion engine. The median was 113 ms on both builds for one
folder and 90 ms before and 91 ms after for the individual-file list. Every run removed all intended files.

After adding protection labels and the folder review retry, five alternating `--bench-delete --files 3000` runs
per build took a median of 121 ms before and 125 ms after for a reviewed folder, and 124 ms before and 126 ms after
for the reviewed file list. All runs removed every intended item with zero errors.

Moving the Delete finder's label to a Protection column uses one-time bindings for the label and reason, which
are set when the result row is created. In `--offscreen --demo --view delete --action delete-check --render`,
rebuilding and laying out the same two result rows (one protected) took median times of 15.4 and 4.2 ms before
and 3.9 and 4.6 ms after, across two alternating runs per build with 20 measured layouts per run after five warmups.

At 125% in the light theme, the finder shows the reused scan's timestamp beside Refresh scan. The results table
starts 19 pixels higher in the two-row developer screenshot. The Rename rule actions share the fields' vertical
spacing. With `--offscreen --demo --scale 1.25 --delay 100 --render`, five alternating Rename renders per build
took a median of 823 ms before and 828 ms after. Three alternating Delete runs per build with `--action delete-check`
took a median of 7,478 ms before and 7,411 ms after, including the rest of the pane check.

Copy / Move and Delete show their picked items in one list control (`UI\Controls\QueueList`): the pages keep
what is picked, and the control filters, sorts and shows it, counts the folders and the bytes in the same pass
over the rows, and takes rows off. With `--offscreen --demo --delay 100 --render`, five alternating renders per
build took a median of 1,530 ms before and 1,504 ms after for Delete with 12 items, and 1,674 ms before and
1,589 ms after for Copy / Move with 6. Three alternating runs per build of `--action delete-check` took a median
of 28,357 ms before and 27,950 ms after, with the same result in both.

Adding a folder to Delete uses a fresh, private directory listing with file identities and a check before any
deletion. This listing is never refreshed, so it skips the NTFS change journal and ends on the first incomplete
listing. The page and task footer show counts and the review stage. They offer Pause and Stop during review.
Seven alternating developer runs per build on the same 96,000-file NTFS fixture under standard permissions
took a median of 85 ms before and 78 ms after for the readable folder, with the same file count. With one
unreadable subfolder the median fell from 100 to 64 ms, with both builds refusing the folder.

Clarifying Rename's folder intake text kept the description on one line at 1040 × 640. Two sets of five
alternating developer renders per build used the empty demo preview with a 100 ms delay. Median launch
through PNG output was 1,086 and 1,074 ms before, and 1,178 and 1,073 ms after.

Moving counts and paging into the list footers kept launch-to-PNG timings in the same range. Seven alternating
developer runs per build used the same demo scan, 1500 × 882 window and 100 ms render delay. The median was
810 ms before and 809 ms after for a 30-item Rename preview, 837 and 818 ms for Search with `*.mp4`, and
824 and 817 ms for Largest files with the Video and Older than 1 year filters.

Putting the Search title and scan count on one line moved the results 27 pixels up at 1040 × 640 and 100% scaling.
In seven alternating renders per build of the same demo size query at 1500 × 882 with a 100 ms delay, median
launch through PNG output was 838 ms before and 827 ms after.

Right-aligning the paging controls was timed on the same demo data in five alternating renders per build.
Median launch through PNG output was 864 ms before and 883 ms after for Search with the same size query,
and 787 ms before and 822 ms after for Largest files with all files shown.

Search, Largest files and Explore keep each action tied to the scan that supplied its rows.
Rename carries the scanned identity into the preview. Adding another file or rereading the folder cannot
silently substitute a different NTFS file under an existing name. Apply and undo check the opened file
before changing its name. On file systems that supply no file ID, the available sizes and timestamps
provide a weaker check. The rename confirmation defaults to Cancel.

Pasted or dropped paths can add file and folder rows to the same Rename list. Folder rows are checked
against the identity read from their parent directory. Apply finishes queued descendants before renaming
their containing folders, then updates the queued paths. Undo restores the containing folders first.
The existing name filter selects which rows go into the rename plan.

Three alternating developer runs per build of `--bench-rename --files 6000 --folders 60` verified all
6,000 generated files renamed and were restored on both builds. Median times before and after were
16.4 and 16.3 ms for the first plan, and 293 and 296 ms from folder selection through rename.
On the generated 500,000-name workload, median previews took 44.8 and 46.3 ms for text replacement,
and 146.4 and 140.3 ms for replacement, numbering, letter case and extension rules together.

Permanent deletion of a scanned folder opens its listed children relative to their parent handles. A new
child stays in place, along with any parent that still contains it. Recycling moves a folder as a unit,
so SpaceTide checks its current membership down to the last subfolder just before the Shell operation.
Duplicate removal compares the main contents and checks that the kept file contains each named stream
of the copy. Cleanup verifies the eligible file on the handle used to unlink it.

On a 32-thread Windows 11 PC, three runs per build on the same generated 1,200-file NTFS workload
gave median folder deletion times of 78 ms before these checks and 68 ms after. A selection of 1,200
individual paths took 27 ms before and 41 ms after, including the identity checks at review and deletion.
Both versions removed all 1,200 intended entries. On another matched workload of 2,000 files in 20
folders, rename took 155.5 ms before and 98.5 ms after. Undo took 121.6 ms and 109.3 ms respectively.
Sorting the same number of files by kind took 12.9 ms to plan in each build. Measuring 23 cleanup
categories on this PC took 10.1 s before and 5.4 s after (best of two, read-only).

Delete defaults to the Recycle Bin. Permanent delete releases the file's name and allocation. The overwrite
methods write each file in place before requesting deletion through the same exclusive handle. The tool checks the
file identity, length and timestamps against the review and rejects unsupported storage and links. Zero and random
writes allow 1–35 passes. The historical three-pass preset verifies the last write. The seven-pass alternating
pattern and 35-pass Gutmann preset describe their actual writes. A final read-back verifies the addressed data.
Earlier copies can survive in snapshots, backups, remapped sectors and SSD flash managed by the controller.
See the [NIST media sanitization FAQ](https://csrc.nist.gov/files/pubs/sp/800/88/r2/final/docs/sp800-88r2-faq.pdf)
and [Gutmann's original paper](https://www.cs.auckland.ac.nz/~pgut001/pubs/secure_del.html).

On the same 3,000,000 synthetic names, two before/after pairs on 5 December 2026 measured 7.3–8.0 ms before and
6.8–7.0 ms after for the whole-scan date-pattern regex (742,500 matches). Searching for “report” took 14.6–16.5 ms
before and 15.0–15.3 ms after. Planning an unfiltered rename of 1,200 files in 24 folders took 14.1 ms before
and 14.2 ms after in one matched pair. Both builds renamed and restored all 1,200 files.

## Regular expressions in Search

Use the .* switch or /between slashes/ for a regular expression. List filters use the same case-insensitive,
time-limited .NET regex engine. An invalid expression or timeout shows a message and clears the matches.
Search and Largest files check the expression before the typing delay. The field also tests the expression
against empty text. A match there explains why a pattern such as `report|` can find unrelated names.
Search leaves valid patterns available, including anchors and optional groups.

The ASCII matcher defers character class subtraction such as `[A-[B]]` and large expansions of nested
repeats to .NET. A 40,000-name fixture checks that `^[A-[B]]$` finds `A` and rejects `B]`.
Six runs of `--bench-search` per build on three million names agreed with .NET on all five counts.
With concurrent work, individual first searches ranged from 11 to 122 ms. A follow-up alternated the
two developer builds on the same generated names, switching patterns to avoid cached results.
Median times for 50 pairs after two warm-ups include constructing the query and finding the first
1,000 results with a full count.

| Expression | Before | After |
|---|---:|---:|
| `\.mp4$` | 4.80 ms | 4.84 ms |
| `^img_\d+_\d+\.(jpe?g\|heic)$` | 7.38 ms | 7.34 ms |
| `^[a-z]+_\d+\.(dll\|exe)$` | 6.55 ms | 6.58 ms |
| `\d{4}-\d{2}` | 11.69 ms | 11.93 ms |
| `(.)\1\1` | 8.50 ms | 8.51 ms |

Search accepts a size and an expression together, for example `size:10mb..50mb /^report.*\.pdf$/`. .NET matches regular expressions in strings only, and a scan
keeps its names in an array of letters, one byte a letter, with no string per file. So for such a search the names are
copied into one string, once - two bytes a letter, twice what the names take, let go of when the search stops being a
regular expression; the few names with a letter beyond Latin-1 come after the others - and each name is matched as a
stretch of it (`Regex.Match(text, start, length)`). That call sees only
the stretch: `^` and `$` are the name's start and end, and a look-behind does not see the name before; the fixtures
check exactly this. A pattern has a quarter of a second for any one name; one that takes longer ends the search
with a note instead of hanging it.

**A pattern object for every thread.** The names are gone through on all cores, and at first every thread used the
same `Regex`. That is allowed, and it was the slowest thing in the app: .NET keeps what a match needs to work with
for one caller at a time, so every other thread made that anew for each name - and compiling the pattern, meant to
help on a whole drive, made it slower still. Each thread now has a pattern object of its own. `--bench-search` on
3 million made-up names (the desktop PC with 32 threads of the Rename figures above; the best of 5):

| Pattern | One shared by all, compiled | One for each thread |
|---|---|---|
| `\.mp4$` | 681 ms | 29 ms |
| `^img_\d+_\d+\.(jpe?g\|heic)$` | 1,055 ms | 69 ms |
| `^[a-z]+_\d+\.(dll\|exe)$` | 1,386 ms | 95 ms |
| `\d{4}-\d{2}` | 1,746 ms | 208 ms |
| `(.)\1\1` | 1,618 ms | 457 ms |

On a real drive - C: with 3.29 million names - `^[a-z]+_\d+\.(dll|exe)$` took 885 ms as the first search after the
scan and now takes 108 ms, the names' string made on the way; put in the order of the names afterwards, 57 ms.
The Rename page had the same fault in a smaller way - up to 8 threads work out the new names, and a Replace rule
that is a pattern, or Tidy up, was one object for all of them - and has the same cure.

**Words and patterns** with * and ? never go through a string. Two things made them quicker. Nearly every
character looked at is not the word's first letter, so that letter is looked for in both its cases - two
comparisons, and nothing turned to upper case first; timed on its own, that loop took 17-22 ms for `setup` on 3.27
million names and takes 4 (the same names found: the fixtures compare the two ways, on names beyond English letters too). And when
far more is found than shown, the thousand shown are picked out with a heap instead of all that was found being
sorted: one letter typed finds two million names, and sorting those was most of that search - `e` took 70 ms on the
3 million made-up names and takes 18. The others there: `setup` 10-12 ms (85,000 found), `*.mp4` 11-12 ms,
`report final` 4 ms, a name nobody has 3 ms. On the real drive `e` found its 2,067,721 names in 47 ms, as the first
search after the scan.

Sorting by a column puts all that was found in that order, not the rows shown: by size, by date or as the best
match the first thousand are picked out by that number; by name or folder they are picked out in one pass too, most
matches being looked at once and passed over, and names are compared where they lie, a run of digits by its value
(IMG2 before IMG10).

**The best match, worked out while searching.** A name is ranked 0 when it is the query (or a regular expression's
match is the whole name), 1 when it starts with the first word (or the match), 2 when every word starts a word of it
- after a space or anything that is no letter or digit, where small letters turn capital (`holidayCat`), where
letters turn digits (`IMG2024`) - and 3 otherwise; the largest first within each. The rank used to be worked out
afterwards, on one core, for every name found - two million for `e` - and a regular expression's matches were not
ranked at all. Now each core ranks what it finds as it finds it, and keeps the rank in the top bits of the entry's
number in its list (a scan has far fewer than 2^29 entries), so nothing more is kept per match. `--bench-search`,
3 million made-up names, four runs of the version before and of this one in turn, the middle two of each: `setup`
8.7 to 5.1 ms, `e` 17.9 to 14.0 ms, `*.mp4` 10.9 to 9.7 ms; the regular expressions above within the spread of the
runs (`(.)\1\1` 372 and 374 ms, `\d{4}-\d{2}` 168 and 162 ms).

After splitting name matching and result ordering into separate source files, we ran `--bench-search` on the
same 3 million generated names. The two developer builds ran alternately three times each on 32 logical CPUs.
All 34 benchmark cases returned the same match counts. The table shows median times across runs, using the
benchmark's best of five searches per run.

| Query and order | Before | After |
|---|---:|---:|
| `setup`, best match | 5.4 ms | 4.9 ms |
| `*.mp4`, best match | 9.7 ms | 10.1 ms |
| `e`, best match | 14.9 ms | 14.1 ms |
| `e`, folder order | 73.5 ms | 70.5 ms |
| `path:holiday`, best match | 11.9 ms | 12.6 ms |
| `/\.mp4$/`, best match | 15.0 ms | 14.2 ms |

The wildcard and path-filter timings overlapped across runs. For `path:holiday`, the ranges were
11.4–12.7 ms before and 10.6–14.6 ms after.

**What was found, marked.** Only the rows shown - a thousand at most - are looked at again to mark them, so this
costs nothing on a whole drive: every place each word is, in the same any-case comparison as the search; the letters
a * and ? pattern pins down, by lining it up the way the search does and dropping what was marked after the last *
whenever it has to go back to it; a regular expression's every match, and in it each group - the narrowest group a
letter is in, so one inside another shows as itself. The match is the look's accent, seen through at about a
quarter; the groups four other hues (blue, violet, rose, amber, cyan - the one nearest the accent left out), seen
through as well, and underlined in their hue at full strength, because four tints that light are too alike to tell
apart. The fixtures measure every look: the text on any mark stands at 7.5 to 1 or more against it (9.8 in the light
looks), the lines at 3.2 to 1 or more against a card - the guidelines ask 3 for lines - and at least 62 apart from
each other in red, green and blue together. A name longer than its column is shortened at the front, just enough for
the end of the first mark to be in sight with room for the "…" after it, and at the start of a word when one is
near: measured as WPF will draw it (`FormattedText`, the marked letters bold), in a few halvings.

**Wildcard highlights.** Spaces separate search terms. In `sh*t night`, the pattern still has to match the
whole name and `night` can occur anywhere. For a pattern without a dot that ends in a literal, Search marks
the first complete match before the extension when possible. In `ShotNight1b.txt` it marks the `t` in `Shot`.
An explicit `*.txt` still marks the extension.

Marking 1,000 names from `ShotNight0.txt` through `ShotNight999.txt` for that query took 0.166 ms before
and 0.116 ms after (median of three alternating runs per build, 100 passes per batch, median of 11 warm
batches). The highlighter can stop at the earlier match for a pattern already checked by the search.

**Rename's regular expressions.** The replacement is read the way .NET Framework reads it - `$1`, `${name}`, `$&`,
`` $` ``, `$'`, `$+`, `$_`, `$$` - and the digits after a `$` are all one number: `$10` with one group is the text
"$10", not group 1 and a 0 (that is `${1}0`). Such a number, or a name, that is no group of the pattern is a problem
the page shows before anything is renamed, as .NET would otherwise write it into every name. `\U`, `\L` (until `\E`),
`\u` and `\l` change the letters of what follows, the way editors have them; .NET has no such thing, and a name
cannot hold a backslash, so they mean nothing else. Numbered references accept leading zeros and explicitly
numbered captures. Ordinary replacements go through .NET's `Replace` when the possible output fits. A replacement
that would grow past 65,536 UTF-16 code units stops on that file. A match timeout stops the preview, identifies a
file where the pattern timed out and disables Apply until a new preview succeeds. **Keep spaces** preserves the
replacement's spacing. **Extension too** gives the pattern the full name and splits the result at its last dot.
For the preview, when a regular expression's Replace is the only rule (an Extension rule beside it is fine), the
same replacement is made once more, piece by piece, for the rows on screen: what each group found is marked by group
in the old name - struck through as well when the replacement does not use it - and each piece of the new name is
marked by where it came from, a group or the replacement's own text. The result must be the very name the plan made;
when it is not (a number added because the name was taken, spaces tidied, more rules), the preview compares the two
names letter by letter as before.

## Filters in Search

When Search is limited to one folder inside an existing scan, it builds a mask of that folder's descendants on
the first query and reuses it until the location or scan changes. Searching the whole scan still uses the
original reachability mask. On the developer benchmark's three million names, best of five per query,
`setup` took 4.8 ms before and 5.3 ms after adding the location picker, and `*.mp4` took 8.9 and 10.3 ms.
Both builds passed the regular-expression comparisons. Of 34 result counts, 33 matched across builds.
The current-year filter differed by one name because the benchmark dates its files relative to the run time.

Search takes more than words and patterns: `size:>1gb`, `date:7days`, `ext:mp4;mkv`, `video:`, `file:`, `path:steam` or
`steam\`, `!word`, `a|b` and `"two words"` (the full list is in the README). They are written the way the well-known
search tools write them, so that someone who knows those has nothing to learn. `NameSearch.Filters.cs` takes a query
apart and asks each entry; nothing here is a regular expression, and no string is made per entry.

- **What stands alone stays as it was.** A word or a pattern with nothing around it is kept in the lists the search
  went through before; only the rest becomes groups, of each of which one part must hold. A search without filters
  is gone through exactly as before (the "before" and "now" rows below).
- **The cheapest first.** Each entry is asked the filters before its name is looked at, groups ordered by what their
  dearest part costs: a size or a date is one number compared, `file:` one flag, `ext:` the last few letters, and
  only then a word or a pattern. `size:>1gb` passes over most of a drive without reading a letter.
- **A folder's path is put together once.** `path:` and a word with a backslash ask about the folders above an
  entry. An entry's folder is asked once per filter and the answer kept in a byte per entry of the scan, shared by
  the threads (two that come at once write the same answer); the scan itself is only referred to weakly, so the
  answers go when the query does.
- **What cannot be read says so.** `size:big`, `date:soon` or a filter that does not exist find nothing and say what
  they need, in the same place a regular expression that cannot be used does. A drive letter (`C:`, `C:\Users`) and
  what stands in quotes are not filters.
- **Asked without a scan** - the filter of "Move and sort" on a folder just listed - the size, the date and the
  folder come from the listing; asked of a name alone, a filter about them is taken to hold.

`--find` and `--export` scan first, as the window does, and answer from that scan. The command line supports
CSV reports of folder totals, files or search results. The window offers full-scan and filtered CSV reports.

**Measured** with `--bench-search` (3 million made-up names, on all 32 threads of the desktop PC of the other
figures; the best of 5 each time), the build before the filters and this one in turn, three runs each, on 1 December
2026 while other programs were building software on the same PC:

| Search | Before (3 runs) | Now (3 runs) | Found |
|---|---|---|---|
| `setup` | 6.4-18.0 ms | 5.5-10.3 ms | 85,416 |
| `*.mp4` | 12.7-26.2 ms | 11.7-20.3 ms | 67,617 |
| `e` - two thirds of the names | 18.3-37.6 ms | 16.1-24.3 ms | 2,004,998 |
| `e`, in the order of the folders | 99.7-194.8 ms | 92.3-180.8 ms | 2,004,998 |
| `/\.mp4$/` | 28.1-31.2 ms | 17.6-92.3 ms | 67,617 |
| `/\d{4}-\d{2}/` | 212-312 ms | 249-326 ms | 742,500 |
| Largest files, the whole scan | 6.1-9.9 ms | 5.5-10.2 ms | 2,970,000 |
| Largest files, `report` | 10.2-24.8 ms | 12.5-26.2 ms | 91,305 |
| `size:>3mb` | - | 4.6-8.5 ms | 665,360 |
| `date:7days` | - | 1.8-6.0 ms | 80,401 |
| `video:` | - | 5.6-7.8 ms | 67,617 |
| `ext:mp4;heic` | - | 4.6-7.5 ms | 143,048 |
| `setup size:>2mb` | - | 3.6-11.9 ms | 41,146 |
| `setup !*.dll` | - | 15.6-21.9 ms | 83,652 |
| `setup\|report` | - | 9.1-30.9 ms | 175,440 |
| `path:holiday` | - | 12.9-19.5 ms | 685,732 |
| `"Store 39\"` - what is below one folder | - | 10.1-34.3 ms | 274,899 |
| `e !path:holiday` | - | 20.1-49.5 ms | 1,556,122 |

Every search finds the same names in both builds, and the times overlap run for run - the spread is the busy PC -
so words, patterns, regular expressions and the Largest files list cost what they did. A filter of size or date
alone is among the quickest searches there are, as no letter of a name is read; one that asks about the folders
costs about what a word does, as each folder's path is put together once. (`date:thisyear` on the made-up names
finds one more or one fewer from run to run: their dates are set from the clock when the bench starts.)

## Moving and sorting many files

Search and Largest files pick the files, or a folder gives its own (with its sub folders if asked, all or only some,
listed straight from the disk). One dialog moves them to another folder or drive, or sorts them into sub folders by
kind or date; the files keep their names (new names are the Rename page's). Nothing is done until the preview shows
every change. A saved run can restore verified files whose original names are free. How it stays safe:

- **The plan is worked out first, on its own.** It only asks what exists, which drive a path is on, how much room a
  drive has and which places are protected, so the fixtures check it on made-up files: the placeholders of the
  folders to sort into, names that are taken, protected places and other drives.
- **Folder names Windows would refuse are caught on the text itself**: the characters it does not allow, a trailing
  dot or space (which Windows' own path calls quietly drop), names it keeps for itself (CON, LPT1...), over 255
  characters.
- **Nothing is overwritten.** A name that is taken where a file goes - by a file already there, or by another file
  of the same run - gets " (2)", or the file is skipped.
- **Protected places**: nothing under Windows, Program Files, ProgramData or AppData, or inside an installed app's or
  game's folder, is moved, and nothing is moved into them. Windows' hidden system files stay, and a cloud-only file
  is not moved out of its folder (OneDrive would download it).
- **Each step is checked again just before it is done.** SpaceTide checks the source size and last write time and
  requires a free destination. It normalizes the chosen destination before checking protected paths and skips
  duplicate source paths. A skipped move also blocks any move that needed its source name.
- **On the same drive** SpaceTide moves the verified file by handle with replacement disabled. **To another
  drive** it holds the source open against writes and moves, copies into its own temporary folder, compares
  the main data and named data streams, and preserves the creation and last write times. It gives the verified
  copy its final name, writes the undo record and then removes the original through its open handle. If writing
  the record fails, both files are kept. The preview checks available space and the copy checks again for hard
  links and reparse points.
- **Undo** uses the records in the data folder (`organize\`). It checks the recorded size, timestamps and file ID
  where available and requires the original name to be free. A file record with no ID needs both creation and last
  write times. Same-volume moves record metadata from the handle that performed the move. A partial Undo records
  items already restored so a retry only touches the remainder. Undo removes empty folders created by the run when
  their recorded identity still matches. Older records that only name a folder leave it in place.

  Settings lists the journal filenames newest first and reads only the selected page on a background thread.
  All runs are kept by default. Optional retention uses an exclusive handle to remove older SpaceTide journals
  and defers any that Apply or Undo has open.

  On 10,000 generated NTFS journals with 400 moves each, listing and reading the newest five took a median of
  5.75 ms before and 5.13 ms after. Reading five older records from the cached index took 0.30 ms. Each median
  uses 40 warm reads. The Windows Settings check also visits every record of a 1,031-run history and applies
  a 1,000-run limit through the confirmation dialog.

  Four alternating `--bench-rename` runs per build renamed and restored all 4,000 generated NTFS files in 20
  folders on both paths. Median rename and Undo times through open folders were 192.5 ms and 221.2 ms before
  and 188.5 ms and 197.0 ms after. By full path they were 215.3 ms and 216.5 ms before and 219.2 ms and
  244.0 ms after. Full-path Undo ranged from 186 to 480 ms before and 195 to 340 ms after.

  Move and sort can list several source folders or drives in one preview. Recursive listing visits nested selections
  once. Shallow listing includes the immediate files in every selected folder. The preview limit applies to the combined
  list. On the same 2,000 files in 20 folders, the median warm recursive listing took 1.97 ms before and 1.88 ms after
  adding multiple sources (14 timed listings per build).

  Rename and Organize give each log a timestamp and a unique suffix so simultaneous runs keep separate undo records.
  On the same 2,000-file fixture in four folders, `--bench-rename` took 99.7 ms before and 94.0 ms after for rename,
  and 112.6 ms before and 100.2 ms after for undo. Both runs renamed and restored all 2,000 files.

Measured on local NTFS on 5 December 2026. These are medians across four runs of each developer build, alternating
which build ran first. The rename and move-plan benchmarks used the same 4,000 generated files across 20 folders.
Each of the move-plan checksums matched. The physical-volume check moved 64 MiB across C: and F: in 64 files,
then verified every SHA-256 digest after Undo.

| Operation | Before | Updated |
|---|---:|---:|
| Rename and Undo through open folders | 398 ms / 492 ms | 435 ms / 456 ms |
| Rename and Undo by full path | 489 ms / 477 ms | 447 ms / 382 ms |
| Preview 500,000 names with a pattern, date and name template | 267 ms | 209 ms |
| Plan moves grouped by kind | 20.6 ms | 21.8 ms |
| Plan moves grouped by year and month | 22.9 ms | 23.2 ms |
| Plan moves keeping folder structure | 22.1 ms | 21.7 ms |
| Plan moves into one folder with name collisions | 38.5 ms | 33.4 ms |
| Move and Undo across two NTFS volumes | 173 ms / 174 ms | 147 ms / 151 ms |

Rename through open folders ranged from 299–683 ms before and 356–557 ms after. The cross-volume copy reuses
its staging folder for consecutive files going to the same destination directory.

**The plan is quick to work out**, as it is worked out again at every change in the dialog. Which drive a path is on
was the slow part: Windows takes about 0.1 ms to say it (`GetVolumePathNameW`), and it was asked twice for every
file - 6 s for 20,000. A plan now asks it once a folder, and whether a folder is there once a folder too; a path in
a folder that is not there is not there either, so nothing is asked of it. What is left - is a file's name taken
where it goes, is a path a folder (a drive can be mounted in one) - is asked on all cores, the files kept in their
order. Whether a path is inside Windows, Program Files or one of the installed apps' folders (150 on the test PC) is
told on the text in place, with no text made for each app. `--bench-organize` on 20,000 files in 20 folders, on the
desktop PC of the Rename figures (the best of 5; two runs of each build in turn; each plan the same as before,
compared as one number):

| 20,000 files | Before | Now |
|---|---|---|
| Sorted into folders by kind where they are | 6.1-6.3 s | 69-76 ms |
| To another folder, into folders by year and month | 4.8-5.4 s | 117-132 ms |
| To another folder, keeping their folders | 4.6-5.8 s | 74-76 ms |
| All into one folder, a number added to each of 19,000 names taken | 4.8-6.2 s | 228-277 ms |

The last is slower because each number tried is asked of the drive in turn: whether `photo (3).jpg` is free
depends on what `photo (2).jpg` went to. It was 305-383 ms until "is a file or a folder of this name there" became
one question to Windows (`GetFileAttributesW`) where `File.Exists` and then `Directory.Exists` were two; only "there"
and "not found" are taken from the one answer, and anything else Windows says is asked the way it was.

When the dialog opens with files of a scan, it reads each one's size and date again, as they are now: what is carried
out is checked against these. One file after the other that took 189-201 ms for the 20,000; on all cores it takes
31 ms, with the same sizes (`--bench-organize` times both).

## Copying and moving, fast

The **Copy / Move** page takes the files and folders you pick to another folder or drive. Every copy is read back
from the drive it was written to and compared with the original while the copy runs, and a move never removes a
file before that. The work is in `Core\Copy`: `CopyPlan` reads what there is to do, `CopyRun` does it.

- **The plan first.** All cores list the picked folders - one call a folder gives names, sizes, dates and
  attributes, kept in arrays - and each folder already at the destination, for the names that are taken. Before
  anything is written the page knows how many files and bytes there are, whether they fit, and how many files a
  "Replace" would replace, which it asks about first with the count and the size. If the ignore list changes
  before the run starts, the items need another review. Recover also keeps the destination drive free of writes
  and prevents moves from a drive it is searching.
- **Small files, many at once.** Sixteen threads on an SSD (fewer on a hard disk, a USB stick or a network share)
  each take 128 files of a folder. A file is opened by its name inside the folder that is already open, read in one
  piece, written in one piece past Windows' cache, read back through the same handle and compared. Nothing waits in
  memory to be written later, so "copied" means on the drive.
- **Files under about half a kilobyte stay inside the drive's index.** NTFS keeps a file that small in its own
  record, where it takes no cluster. Written past the cache it would get one - 4 KB for 50 bytes, at about half the
  speed - so such a file goes through the cache and is compared as Windows holds it: the one case where a program
  cannot ask the bytes back from the drive.
- **Large files (32 MB and up) are read, written and read back at the same time.** One thread reads the original in
  pieces of 4 MB, one writes them, one reads each written piece back from the drive and a fourth compares it, byte
  for byte, with the buffer it was written from. The copy is checked by the time it is written, and the original is
  read once. Each copy gets a new temporary name ending in `.spacetide-part`, leaving any earlier partial copy
  untouched. Only the finished copy gets its final name.
- **No checksum.** The check holds the bytes read back against the bytes read from the original. On one thread the
  C runtime's compare does 58 GB/s here, a checksum (xxHash64) 24 GB/s for each side and Windows' own
  `RtlCompareMemory` 12 GB/s, so the compare is what is used and the check costs what the drive takes to give the
  bytes back. On a hard disk, whose head cannot be in two places, the pieces are read back in one run once they are
  written, against checksums taken as they were read.
- **A name that is taken**: the file is left, replaced, replaced if it is older, or kept beside a copy that gets a
  number. A replacement is written under a temporary name, checked, and given the name in one step - the file that
  was there is never gone before its replacement is whole. Only names counted for replacement can be replaced.
  **Replace older** checks the date again when the copy is ready. If two picked items have the same name,
  the second gets " (2)". **Keep both** skips ignored names when numbering copies.
- **Moving within a drive copies nothing.** A folder with nothing of its name where it goes changes places in one
  step, however much is in it (what it holds is not even listed); otherwise its files change folders one by one.
- **Moving to another drive never loses the original.** Everything is copied and read back first. Then the drive
  written to is told to put what it still holds in memory onto the disk, and only then are the originals removed,
  each checked once more - same size, same date, nobody writing to it - through a handle no other program can write
  through. A file whose copy failed, a file a program holds open, and everything not yet copied when Stop is pressed
  stay where they were; what was copied by then is moved. A folder is removed only when it is empty. Stopped or
  failed half-way, every file is whole in exactly one of the two places: the fixtures stop a move after six writes
  and count.
- **Windows, Program Files and what an installed program needs are not moved** (`Safety`, as in Move and sort).
  Copying from them is fine.
- **What is stored in a way of its own** - compressed or encrypted by Windows, sparse, a cloud file, a link, a file
  with extended attributes - is handed to Windows' own copy and compared after. Data stored beside a file (named
  streams, such as the mark of a download) goes with it and is read back too. If the drive cannot keep named
  data, a copy reports the loss and a move keeps the original. Windows download marks are the exception.
  A failed write from the cache also leaves the original in place. Copies keep dates and attributes,
  with read-only applied after writing.
- **Scans are reused.** A picked folder that a scan holds shows its size and counts from there. No folder is read
  just to fill the list: the run lists everything once.

### Transfer and filter checks, 14 December 2026

The developer builds before and after the transfer and filter fixes ran in turn on the same PC without
administrator rights. These are medians of seven runs per build on generated data. The last two columns
show the peak working set of the whole test process, including input generation and checks.

| Work | Before | After | Before (MiB) | After (MiB) |
|---|---:|---:|---:|---:|
| Reopen 20,000 saved files in 100 folders, process start to idle | 634 ms | 637 ms | 225.2 | 225.2 |
| Verified copy, 5,001 files on NTFS | 270 ms | 280 ms | 112.8 | 113.0 |
| Move 3,001 files between two NTFS volumes | 380 ms | 390 ms | 98.8 | 99.2 |
| Search `size:>3mb` in one million names | 1.1 ms | 1.0 ms | 258.1 | 258.3 |
| Plan 3,000 moves into one folder with numbering | 13.9 ms | 13.6 ms | 60.8 | 60.9 |

`--reopen-test --memory` showed the saved scan 247 and 248 ms into reopening. After a full collection,
the private working set was 43.3 and 43.4 MiB and the live managed heap was 10.9 MiB both times.
`--bench-search` and `--bench-organize` report the best of five trials per run. The search returned
221,717 matches in both builds and all four move plans had matching checksums.

In the Add picker, filtering before sorting also avoids building paths for excluded rows. In a listing of
10,000 files and 100 folders, `photo-` kept 1,000 names. Median time fell from 16.07 to 2.81 ms and managed
allocation from 5.66 to 2.63 MiB per listing. Without a filter the same listing took 15.99 and 16.12 ms,
allocating 5.17 MiB in both builds. These measurements cover `FindFilesDialog.ReadDisk` without drawing
the window, with seven timed calls after three warm-ups in each of seven processes per build.

The `--bench-copy` sets had one 64 MiB file and the rest were 50 bytes each. Copies used `--warm --check`.
The smaller runs above
differed by one 10 ms reporting step, so we also timed 10,001 files in 40 folders, reversing which build ran
first between pairs. From the reported files per second, median verified copy time over 12 runs per build
was 472 and 463 ms. Every `--check` comparison passed. For moves between volumes, the first four pairs took
1.186 and 1.239 seconds at the median. Eight more pairs with `--times` took 1.212 and 1.202 seconds.
Across all 12 pairs the medians were 1.200 and 1.212 seconds, the means 1.202 and 1.240 seconds. Two runs
of the second build exceeded 1.35 seconds. The slowest instrumented run spent the extra time reading,
writing and checking data. These timings vary with drive activity.

### What it measures

`--bench-copy` makes files of its own, puts them out of Windows' memory before each run so that each way reads them
from the drive, times each way and counts every copy; `--check` compares every byte. `--also` times other copy
programs the same way. On a desktop PC (32 logical CPUs, a Samsung 990 PRO NVMe drive, NTFS, from and to the same
drive, 13 December 2026, with other programs busy on about half the cores):

| | 100,000 files of 50 bytes | 8,000 files, 2.27 GB | 2 files of 2 GB |
|---|---|---|---|
| SpaceTide, each copy read back and compared | 9.3 s | 1.7 s | 1.7 s (2.4 GB/s) |
| SpaceTide, not read back | 9.5 s | 1.0 s | 1.1 s (3.9 GB/s) |
| Windows' copy call, one file at a time | 35.5 s | 5.2 s | 2.1 s |
| Windows' copy call, 16 files at once | 11.3 s | 1.5 s | |
| File Explorer's copy (without its window) | 161.1 s | 15.1 s | 2.0 s |
| robocopy /E /MT:16 | 18.1 s | 1.8 s | 1.9 s |
| TeraCopy 4.0 RC 2 (2 threads, verify off, as it was set up) | 18.5 s | 3.5 s | 3.9 s |
| SpaceTide, moved within the drive | 0.08 s | | |

None of the others reads back what it wrote in these runs. Read back, the 4 GB of the two large files came back at
about 7 GB/s, which is what the drive reads at: the check runs at the speed of the drive.

FastCopy 5.12.0 was timed the same day in runs of its own, unpacked and as it comes (`fcp.exe`, not elevated),
with SpaceTide beside it:

| | 100,000 files of 50 bytes | 8,000 files, 2.27 GB | 2 files of 2 GB |
|---|---|---|---|
| SpaceTide, each copy read back and compared | 10.2 s | 1.7 s | 1.7 s |
| SpaceTide, not read back | 8.9 s | 1.2 s | 1.1 s |
| FastCopy | 18.0 s | 3.9 s | 2.3 s |
| FastCopy with its verify (`/verify`) | 28.7 s | 7.2 s | 3.4 s |

A first pass over the two smaller sets, with more else running on the PC, took everything longer: 15.8 s and
4.4 s for SpaceTide read back, 44.2 s and 6.9 s for FastCopy, 46.3 s and 16.5 s with its verify. Neither program
ran with administrator rights, and FastCopy kept its own settings, which write a log of each run.

**What a small file costs.** `--bench-copy --probe` times the steps on their own. Making an empty file takes NTFS
about 48 microseconds here, and more threads hardly help: 20,700 a second on one thread, 28,000 to 30,000 on two to
sixteen. With 50 bytes written and the dates set it is 13,000 to 15,000. So 100,000 small files take several seconds
on this drive whatever copies them, and a million take about a minute and a half - where File Explorer, at 620 a
second, would take 27 minutes. With less else going on, the same 100,000 files took 5.6 s (17,900 a second). Only a
move within one drive is instant.

**Tried and left out.**

- Sending each small copy to the drive before its original is removed: 1 to 2.3 ms for a file that lives in the
  index, 900 files a second. One call at the end sends the whole drive instead (Windows grants it to an
  administrator); without that right a moved file is written past the cache however small.
- More files at once. 4, 16 and 32 threads copy small files equally fast, and 32 and 48 were within the noise of 16
  for the mix.
- Windows' cache for files that are not read back. Under 64 KB it is the fastest and is used; with every file under
  1 MB going through it the mix took 2.6 s against 1.0 s.
- A checksum of each side instead of the compare: a quarter of the speed.

## Finding and restoring deleted files

The **Recover** page keeps two things apart, because what can be promised differs.

**The Recycle Bin.** Windows stores the recycled file or folder alongside a small note with its original path,
size and recycling date. The page lists an item only when it finds the matching file or folder in your bin.
"Put back" checks for the item again, moves it to its original path if that path is available, and removes the
note. With 2,000 test records in memory and half the items marked present, rebuilding the list took a median
of 9.1 ms, down from 11.3 ms when all 2,000 records produced rows (60 timed rebuilds per developer build).

**Reading the NTFS index on a hard disk.** For direct reads from a spinning drive, one reader now
requests blocks in index order. On indexes of at least 256 MiB with a record bitmap and 1 KiB records,
a wholly allocated block can use the same validated NTFS record queries as Fast scan. One free record
means a disk read for the whole block. The search also reads a block from disk if any query returns
an unexpected record or exceeds the time budget. Two consecutive failed attempts end the queries for
that scan. The live estimate covers the index step and excludes pauses.

On 14 December 2026 the 40,975-record generated index supplied 24,591 records from a warm simulation,
16,399 after a mismatched record forced one block back to disk, and none after two slow attempts.
All three matched the disk-only control for names, parents, record states, classification and resident
data. With `--bench-mft --records 300000 --repeat 5 --deleted`, each block mixed live and free records.
Three developer processes per build in the order above measured a median 27 ms for both builds and
checked 225,716 deleted records each time. This measures parsing from memory. It does not establish
a wall-clock saving on a physical drive.

**Checking while you browse.** As each drive finishes listing deleted files, Recover checks every candidate
and journal-only file in the selected locations. Changing pages or filters leaves that work running. Selected
files go to the front of the queue. **Stop search and checks** stops searching every selected drive and
pauses active and queued file checks. Results from finished drives and their completed checks stay available.
**Pause file checks** beside the check counter lets the drive search continue. **Resume file checks**
checks the remaining files on those drives without starting a new search.
Small files held in their records share a batch. Files that need disk reads get individual turns. Common
verdicts use one byte per file record, and name-only journal results use one bit per journal entry.

The drive search and the file checks have separate progress indicators. The file counter covers every page
on the drives that have returned results so far. The summary below the file list counts only the current page.
The window footer counts the search and file checks as separate recovery tasks. A drive stays active as
it moves from searching to checking and drops out when both have finished. Queued tasks appear separately.
The check bar uses the same sweep and measured progress animation as the other tools.

In five alternating developer runs per build on the same generated NTFS indexes, checking 51,942 resident
files on two drives after resuming took a median of 86 ms before the footer change and 80 ms after.
Checking 300 selected files took 33 ms before and 35 ms after.

In five alternating runs of the same two-drive test before and after the combined stop control, the median
time to check 51,942 files after resuming was 125 ms and 70 ms, respectively. Checking the first 300
selected files took 46 ms and 40 ms.

The Date filter uses the timestamp in the When column. This is the recycling or deletion time when known,
the last change when a file record has no deletion time, or the date recorded inside a file found in free
space. Unknown dates have their own filter. A custom range accepts either endpoint or both, in local time.
The last day is included in full unless a time is entered, in which case the entire last minute is included.
The page seeks to the requested end date in the ordered file records before collecting matches.

On two generated NTFS indexes with 51,942 resident files, rebuilding an unfiltered 20,000-row page took
33.9 ms before these changes and 14.5 ms after deferring size formatting and file icons until display.
Checking all 51,942 files with the first page open took 66.5 ms before and 49.3 ms after. These are medians
of three alternating developer runs per build, each with two warm-ups and nine timed iterations.

In three developer runs on the same generated NTFS index, checking the first 300 resident files took
34–41 ms before and 14–17 ms with the background checker. Previously, holding another drive's scan open
left the ready drive at zero automatic checks. The page trial now checks all 51,942 files on two ready drives
before the other scans finish, including entries beyond the 20,000-row page. These timings cover contents
already in the index. Files stored in disk clusters also need their contents read from the drive.

**Progress across pages.** The scan footer and the location-reading stage of a duplicate search show a
finished-location count. Expand it to see each location's step, measured progress and current path when
available. Completed rows say Finished, and the duplicate search header shows a path from a drive still
being read when one is available. Recovery starts with its drive details folded for seven or more drives.
Both lists scroll inside a height limit that follows the window, with column headings kept in view. A running
Recover or Duplicates search has a status-bar link when another page is open.

With `--bench --method enum --threads 2` on the same 138,560 generated files across two NTFS drives, nine
alternating warm runs per developer build took a median of 109 ms before the progress fix and 107 ms after.

At 100% scale, the compact scan footer measured 67 pixels high, down from 73. The mode badge went
from 29 to 21 pixels, and Browse scan went from 29 to 23. Seven alternating developer runs per build
of `--offscreen --no-elevate --demo --view home --dialog scan-hdd --size 1040x640 --render` took a
median 2,277 ms before and 2,259 ms after, including process startup and writing the image.

**Permanently deleted** checks what the drive still holds in three steps.

1. **Which deleted files does the drive still name?** When NTFS deletes a file it marks the file's record in its
   index as free and frees its clusters; the record keeps the name, the folder, sizes, dates and the list of clusters
   until a new file takes the record. So the index is read the way Fast scan reads it - every record this time, also
   the stretches no file uses now - and of the records not in use those are kept that both the record and the
   index's own map say are free. On exFAT and FAT the entries are in the folders: deleting clears a bit (exFAT) or
   overwrites the first byte of the name (FAT), and a deleted folder's own clusters still hold what was in it.
2. **Is its space still free?** Windows is asked which clusters are in use now. A file can be whole only if every
   cluster it had is free and no file deleted later had the same clusters after it (two deleted files can both
   claim a cluster; the record changed later is the one whose bytes are there). A file that lost only some of its
   clusters is listed too, as one that cannot be complete: it is read around them. Files whose contents are inside the
   record itself - up to a few hundred bytes - are there for certain. The folder a file was in is read from the
   folder's own record; where that record is another file's by now - on a busy drive within seconds - Windows'
   record of changes (the change journal) still names the deleted folder and the folder above it, and the path is
   put together from that.
3. **Are the bytes still the file?** Free space says nothing about what is in it, so each file is read from the
   drive in full and judged by what it holds - the kind is told from the contents, not the name. Nothing but
   zeros: an SSD erased it. Then, by kind:
   - **Check sums of its own**, worked out again over every byte: PNG; ZIP and everything that is a ZIP inside
     (.docx, .xlsx, .pptx, .jar, .apk, .epub); FLAC (every frame); Ogg and Opus (every page); GZIP; Windows programs
     and libraries that carry a sum of the whole file; fonts (every table); Windows cabinets (every block). These
     are "complete" - unless a cluster or more of the file lies outside what the sums cover (a cover picture in a
     FLAC file, the signature behind a font or a cabinet): then it is "looks complete", and the page says what
     was not covered.
   - **Small parts that must follow one another**: MP3 and AAC (frames of a few hundred bytes), Matroska and WebM
     (every block in every cluster), Windows Media (every packet), the two MPEG streams (.ts, .mpg), Flash video,
     JPEG, GIF (every part up to the end mark), text (nothing in it that is no text). No check sum, but
     another file's data anywhere in such a file breaks the chain. "Looks complete."
   - **A JPEG's picture data is taken apart block by block**, as a viewer does it but without making the picture
     (the kind cameras and phones write: one pass; a progressive picture is held against its marks only). The data
     is packed so tightly that anything else in its place stops making sense almost at once: a code that is in no
     table, a block with more than its 64 numbers, data left over where the picture is full. Others measured this
     on 100,000 pictures followed by random data: noticed within 4,096 bytes in all but three (van der Meer, van den
     Bos, Jonker, Dassen: "Problem solved: a reliable, deterministic method for JPEG fragmentation point
     detection", 2024). It costs time - a JPEG is judged at some 140 MB a second on one processor (90 before its
     packed data was taken from the reader's buffer up to eight bytes at a step, and codes of up to 11 bits looked up
     at once), where its marks alone took none.
   - **A layout that must add up**: MP4, MOV, HEIC and the rest of that family (the boxes must add up to the file's
     length; the index is gone through down to its tables, which must not name more film than the file holds nor
     a place outside it), TIFF and the raw files of cameras built on it, PDF, RAR (every block header has a check
     sum; the packed files are not unpacked), 7-Zip, AVI and WAV, AIFF, MIDI, Photoshop, icons, old Office files,
     SQLite, BMP, web fonts, disc images. This tells a file that is cut short or whose index is gone - not one with
     another file's data in the middle of its picture or film. "Looks complete", and the least of the three.
   - **Zeros where a kind is packed tight** speak against it even when everything adds up: a blank cluster in the
     picture data of a JPEG means it was erased there (not complete); in the film itself of an MP4 or Matroska
     file, in a packed TIFF, in the packed contents of a 7-Zip or RAR archive it is a "maybe" (silence and black
     are zeros too). Zeros in a music tag's padding, or in the notes a camera puts in front of a picture, are the
     file's own and are not held against it.
   - **A sum that does not agree** is not always damage: about one program in five that is not Windows' own
     carries a check sum that was never right, and one font in seven outside Windows has a table whose sum was
     not kept up. Those are a "maybe", with the reason. So is a file that does not begin as its name says where such
     names hold other things every day (.gz, .ico, .cab, .dll, .doc), and a file named as text in which nothing
     reads as text (programs keep data under names like .log); a .jpg that does not begin as a JPEG is gone.
   - Anything else is "cannot be checked": there is data, and nothing to hold it against. It can be restored
     all the same.

**A file that is not whole** is one of two things, and the page says which. **"No - written over"**: nothing where
it was says that it is this file - it does not begin as its kind does, and no part of it could be found. Or **"In
part"**, with how much: it still begins as itself, or its parts can be told without the beginning, or it is known
exactly which of its clusters are another file's now.

**What is left of it can be saved - nothing is made up.** The bytes that were written over or erased are gone;
a cluster holds 4,096 of them, and a check sum can say that a guess at them is wrong but not which guess is right.
So a missing stretch is left out or left blank, and said to be missing. What can be done is to write the rest out
in a form that opens, because many kinds of file are made of parts that stand on their own, and a part that is
whole says so itself:

- **ZIP, and every .docx, .xlsx, .pptx, .jar, .apk**: an archive names its entries twice - in a list at the end,
  which is what programs read, and in a header in front of each entry. The whole file is searched for entry
  headers; each entry found is unpacked and held against its check sum, and the ones that pass are written out
  with a new list. That works with the list gone (the end of the file written over) and with the beginning gone.
  Where an entry does not say its length in front (archives written as a stream), its end is found by unpacking
  it: the packed data itself says where it ends.
- **JPEG**: the picture data is taken apart until it stops making sense; what was written over begins on the
  cluster boundary just in front of that, and an erased cluster is told by its being blank. With **restart
  marks** in the picture (many cameras write them every row or every few blocks), each stretch between two marks
  stands on its own and carries a number from 0 to 7: the stretches behind the hole are found again, counted back
  from the picture's end - or, between two holes, placed by their numbers - and kept exactly where they belong.
  Without restart marks the picture is kept down to the damage. What is missing becomes plain grey.
- **PNG**: the rows unpack from the top down to the damage; they are written anew as a picture of the same size,
  the rest left blank. (Each row begins with a number from 0 to 4: a row that does not is where unpacking ran
  into the damage, and the row before it goes too.)
- **MP3 and AAC**: the frames that still follow one another; where the chain breaks, the next place is looked
  for where three frames in a row hold. It plays, with a skip.
- **FLAC**: every frame that passes its own check sum, numbered anew, with the count of samples at the beginning
  set to what is there now. When the beginning itself is gone, a new one is made from what every frame says of
  itself (how fast, how many channels, how fine).
- **Ogg and Opus**: every page that passes its check sum - as long as the first pages, which say how the sound is
  packed, are there.
- **Matroska and WebM**: every cluster of film that adds up; the lists of places to jump to are left empty, as
  their places are no longer right, and a player finds its way by reading.
- **MPEG transport streams**: every packet that begins with its mark, found again after a gap where three in a
  row do.
- **Text**: the clusters that still read as text, and a line where a stretch is gone (the one thing written that
  the file never held).
- **Everything else** - an MP4 film, a PDF, a WAV, a database - is kept as it is, with what is missing left blank,
  and the page says that the program it belongs to may open it, or part of it, or not. A film whose index is gone
  does not play, and is not made to: rebuilding the index needs another film from the same camera as a model, and
  this version does not do it.

What is written anew must itself pass the check of its kind before it is kept - a ZIP that unpacks to its check
sums, a JPEG whose every block unpacks - or the file is kept as it is instead.

**Clusters that are another file's now are never read.** Windows is asked again, at the moment a file is read,
which clusters are in use - one that was free when the drive was searched may have been taken since - and zeros
stand in their place. So nothing of the other file ends up in what is restored. A file read around such clusters
is not called complete unless its own check sums come out over every byte.

**One guess is made, and only kept when it is proven.** FAT does not keep, of a deleted file, where it lay beyond
its first cluster; one piece from there on is assumed. Where that piece runs into clusters another file has, the
other reading is as likely: the file lay in pieces around that file from the start, and its clusters are the free
ones that follow its first. That reading is tried, and taken only when the file itself proves it - its own check
sums come out over every byte that way, or (a JPEG, MP3 or AAC, a Matroska film) every block, frame or cluster of
it follows the one before. Then the file is whole, and restored among the complete ones. A kind that cannot vouch
for itself - a WAV adds up either way - is not put together on a guess: it is read around the other file's
clusters and kept in part.

**Windows' restore points are looked in too.** A restore point (a "shadow copy") is the whole drive as it was at
one moment, kept by Windows itself: before a cluster is written over or given up, what it held is put aside. A file
that was on the drive when a point was made can be read from it whole - through Windows' own file system, not by
putting clusters together - whatever has become of it since: deleted, erased by an SSD, its space another file's.
It is the one way back from an SSD that erases what is deleted. What a point cannot give: a file made after it, and
what was changed in a file after it. Windows makes points where "System Protection" is on for a drive (before
updates and installations, and when asked to); SpaceTide makes none - it reads the ones that are there, and says
so when there are none.

- **A file is looked for in a point by its number in the index** - the record number and the count of how often
  the record was used, which the deleted record still gives (a record's count goes up when it is freed, so the
  file's own is one below). Windows opens a file by that number, and when it does, it is the very file: whatever
  it was called at the time, wherever it lay, and not another file that had the same name. Failing that, the place
  it had is tried - a document saved by a program that writes a new file every time has another number in an older
  point, and is found there by its name.
- **"As it was deleted" or "as of the restore point".** A copy with the size and the date the deleted record gives
  is the file as it was deleted: "Yes - in a restore point". Any other is the file as it was on the day of the
  point: "Yes - as of 24 Nov" - whole, but what was changed in it after that day is not there.
- **What the drive itself still holds comes first.** A file that is whole on the drive is taken from the drive. A
  restore point is asked where the drive holds less: nothing but zeros, a file in part, clusters that are another
  file's, a record that no longer says where the contents were, a file NTFS had compressed. A "maybe" on the
  drive is replaced only by a copy that is the file as it was deleted.
- **Files that have no record left are found in them as well.** On a drive in use, a deleted file's record is
  another file's within the hour for most files, and with it went the name and the clusters. But Windows' record
  of changes (the change journal) still names every deletion for days or weeks: the name, the folder, the time,
  and the file's number. With restore points to look in, those files are listed too - nothing on the drive can
  bring them back, a point may hold them, and it is found there by that number.

**Browsing during a deleted-file search.** Each drive reports its current step, the number of deleted records
read and, when the step has a known length, its percentage. A whole-drive search previews up to 128 file names
per drive as records arrive. Folder searches wait until the original paths are known. Each finished drive
adds its full, paged results to the list while the other drives continue. The Drive filter uses these results
immediately. Choosing locations for the next search also preserves the current results and completed file
checks. Stopping a search keeps the drives that finished.

On a generated NTFS index with 250,000 records and 187,767 named deletions, the median search took 25 ms
before and 24.5 ms with progress reporting (`--bench-mft --records 250000 --repeat 5 --deleted`, 20 warm
runs per build). In a separate window test with 20,000 rows, rebuilding the page fell from 65 to 34 ms by
resolving folders and formatting dates on demand. One hundred updates of the selection and check summary
took 74 ms before and 6 ms after. Sixty page-downs including layout took 228 and 207 ms respectively
(warm medians, two alternating runs of each build).

The Recover page keeps **Search free space** visible. It becomes available in **Permanently deleted** after the
initial scan and file checks finish for a selection that includes a whole drive. When several drives are selected,
each row keeps its own volume, file record, restore points and verification result. Folder selections include only
records with an original path in those folders. Scanning free space covers only whole drives because carved files
have no original path. The 1 GB generated free-space benchmark took a median of 0.02 s before and after adding
multiple recovery locations, with 6,548 stretches in all nine runs per build. With `--bench-free-space --gb 10 --reads-at-once 32`, the
search took 0.20–0.22 s before and after this button change, with a median of 0.21 s in both builds and
65,245 stretches read in each of the nine runs per build.

**The free space can be searched.** A file whose record is gone, and which no restore point has, may still lie
where it lay - in clusters nothing uses. "Search free space" reads every free cluster of the drive once. Where a
file of a known kind begins on a cluster's first byte, the file itself is asked how long it is: a PNG ends with its
end part, a JPEG with its end mark (and whatever further pictures a camera keeps right behind it), a ZIP with its
end record, an MP4 or HEIC where its boxes do, a FLAC after its last frame - found by going through that frame as
a player does - a TIFF, or a camera's raw file built on one (.cr2, .nef, .arw, .dng), where the last thing its
lists name ends, Windows Media where its header says - and so on for MP3 and AAC (with the tags music programs
put in front and behind), Ogg, WAV, AVI, WebP, GIF, PDF (the last end mark at which the document checks out),
Matroska, 7-Zip and GZIP. What that adds up to is then held against the same check as any rebuilt file, and only
what passes is listed. Such a file has no name, no folder and no date - those were in the record - and is restored
into "Found in free space" as "Found 0001.jpg" - unless it says what it is itself:

- **What a found file says of itself names it, and dates it.** A photo's camera notes (EXIF) say when it was
  taken and with what, a song's tags its artist and title (ID3 2 and 1, FLAC and Ogg comments), a film's header
  when it was recorded (MP4, QuickTime), a PNG its title and time, a PDF its title and when it was made (its
  information, or its XMP notes). That is read when the file is found, on the thread that found it, from its first
  64 KB - which the search mostly holds already - and for some kinds its last 64 KB or the boxes or blocks in
  front of the notes. The file is listed and restored as "Found 0412 - 2019-04-03 10.20.30 Canon EOS 5D.jpg" or "Found
  0090 - Nina Simone - Feeling Good.flac", and a restored file is dated the day it says (a photo then sorts
  where it belongs among the others, not on the day it came back); in the list, its date stands where a deleted
  file's would. Nothing of this decides whether a file is whole. Measured with `--free-space-trial` (real files
  laid out as the free space of a made-up drive; the trial reads every file found again on its own and holds what
  it says against what was noted): of 116 photos found in a folder of old pictures, 84 say when they were taken
  and with what, and all 60 QuickTime films when they were recorded; of 60 FLAC songs, all 60 their artist and
  title; of 8 PDFs in a documents folder, 4 their title. The search took no longer for it (1.0 and 0.9 s the two
  times round for the songs, before and after, three runs each in turn; 256 KB read for each file had made it a
  third slower, as each was a fresh array of the size .NET keeps apart), and the same files were found.

- **Clusters that another file uses are never part of a file**: the clusters after a file's first are taken to be
  the free ones that follow. That puts a file together again that was split around a file that is still there.
- **A file that lay around another deleted file is put together the second time round.** The first time it does
  not come out whole: where its first piece ends, the other file begins. Once the files that lie in one piece are
  found, what came to nothing is read again, with their clusters passed over as clusters in use are - and those
  of the deleted files the index still names. What adds up then, and did not before, is the file: its parts are
  found exactly where they must be only when the right clusters were passed over. When such a file is restored,
  it is read from the very pieces it was found in.
- **One file must not run on into the next.** With another file right behind a file's first piece, a kind made
  of a chain of small parts would seem to end there, or go on through the other file's data. So sound whose
  frames stop in the middle of a sector, with something else behind them, is not over: it is listed as far as it
  goes and read again the second time round. A FLAC must have the samples it counts in front. A GIF's pictures
  are unpacked. A document's later end mark counts only when it points behind the end before it. A HEIC must
  hold the parts its list names. A film's pictures must lie where its index says (below). And where sound runs
  into a cluster from the cluster before it, no song begins.
- **What it does not find**: a file in pieces around data that is no file any more - what is left of something
  written over - or with its pieces out of order (about one file in twenty is in pieces at all, and half of
  those in two); a JPEG stored in several passes that lies in pieces (its data is not unpacked, so nothing
  proves the pieces are one picture); a film that does not say how long it is, unless its index comes first;
  anything on an SSD that has erased it - free space there is zeros.
- **It takes as long as reading the free space takes**, and how long that is depends on how the free space lies.
  On the test PC's 22 TB hard disk the first 50 GB of free space took 29 minutes - 30 MB/s, an eighth of what that
  disk reads in one go. The command that searches says where its time went. The free space there lies in holes of
  259 KB on average, and each hole was a read of its own: 40,503 reads for 10 GB, 5.5 ms each, where the reading
  itself takes one. And those 10 GB lie spread over 11.7 TB of the disk - a hole every 300 MB. Nothing between two
  holes passes under the head: for every hole the disk moves its head and waits for its platter, and that is the
  5.5 ms. Three things were changed:
  - **Up to a megabyte is read at a time**: a hole and, on a drive without moving parts, the holes that follow it
    with short runs of clusters in use between them read along - and not looked at - as a new read costs it
    nothing. On a hard disk that was tried with whatever fits in the megabyte: it made 32,303 reads of the 40,503,
    and each of them twice as long (below). A hard disk now reads along nothing.
  - **Nothing is read twice**: what a file begins with is handed on from that megabyte, and the search for the end
    of a document or an archive gives up after 64 MB that hold nothing of the kind (the 286 beginnings of files
    that were followed up had taken 20 of the 241 seconds).
  - **Four stretches are asked for at once** (on an SSD 32, below), each through a reader with a handle of its own, and what comes back
    is looked at in the order it lies on the drive - so the search finds what it found reading one after another,
    and the tests hold the two against each other. A hard disk that has several holes to fetch takes them in the
    order that suits its platter instead of waiting for each in turn; an SSD answers them together. Measured on
    the PC's second hard disk, of the same make and with nothing else reading it, on reads of 320 KB that lie
    256 MB apart: 7.5 ms each one at a time (41 MB/s - what the first search made), 5.7 two at once, 5.1 four at
    once, 4.8 eight at once, and no better with more. Megabytes that lie one behind the other on it: 205 MB/s one
    at a time, 202 four at once - nothing is lost where the free space lies in one piece. On two SSDs: megabytes
    in a row at 2.6 GB/s one at a time, 6.4 GB/s four at once, and the same with eight. The readers go the way the
    index was read - the disk under the volume where that reads the same, which is known to take many reads at
    once, else the volume; a read the disk will not give is asked of the volume. A FAT or exFAT drive is still
    read one stretch after another.
  - **Every beginning of a file is followed up on another processor** - half of them, eight at most, each with a
    reader of its own - while the drive is read on. Following one up is unpacking a picture, checking an archive,
    looking for a document's end, and on free space full of files that, not the drive, was what the search waited
    for. What they come to is taken in in the order they lie on the drive, by the same rules as before (a
    beginning inside a file found in front of it is passed over, and so is a stretch that lies wholly inside one),
    so the same files are found and counted whichever thread is quicker; the tests hold one checker against eight.
    And the search for an archive's end record, or for a document's last end mark, passes over every byte that
    cannot change what it is looking for, instead of taking each one in turn - a ZIP that is not whole had it
    read on through up to 256 MB a byte at a time. The second time round still goes one beginning after another:
    each file it puts together changes what the next one must pass over.

    Measured with `--free-space-trial <folder> --checkers N`: real files laid out in memory as the free space of a
    made-up drive, 874 of 27 kinds (5.9 GB), copied into one folder first so that every run saw the same files.
    With one thread following up and the end searches as they were, the search took 23.1 s (18.2 s the first time
    round, 4.9 s the second); with the end searches as they are now, 13.2 s; with the checkers, 5.0 s (3.0 and
    2.1 s) - 1.2 GB of free space a second. The same files were found every time. (The trial's made-up drive had
    to be made quicker for this, as it handed its clusters over 4 KB at a time and took 10 of those seconds
    itself.) What a real drive gains depends on what fills its free space: on the hard disk above, the disk is
    the limit and nothing changes. On the test PC's fastest NVMe SSD, which keeps what is deleted
    (`--search-free-space C: --max-gb 10`, as an administrator, one run after the other), 10 GB of free space took
    6.4 s with one thread following up and 5.7 s with eight, the same 1,476 files found: the 1,941 beginnings
    were 2.4 s of work there, and the rest was waiting for the drive.
  - **An SSD gets 32 reads at once.** Its free space lies in small holes - 158 KB on average on that SSD, 4% of the
    255 GB its first 10 GB lay in - and a read that short is over before the drive is busy: four at once, it gave
    the search 1.8 GB/s, and the search waited 4.0 of its 5.5 s for it. Timed there (`--reads-at-once N`, each run
    alone, one after the other and then again backwards), 8 at once took 4.8 and 4.1 s, 16 4.3 and 4.1 s - but 32
    took 11 s and 64 took 24, the search hardly waiting for the drive at all. The readers took their stretches
    from one shared queue (a BlockingCollection), which wakes every reader that waits when it holds more than one,
    and they fought over it: on a made-up drive whose reads cost nothing (`--bench-free-space`: holes as on that
    SSD, zeros), the search took 0.17-0.20 s for 10 GB with four readers, 0.67-0.68 s with 16, 3.4-4.2 s with 32
    and 10.4-13.4 s with 64. Now each stretch wakes one reader, and none while they are all busy, and the checkers take their
    beginnings the same way: 0.19-0.39, 0.55-0.58, 0.36-0.58 and 0.34-0.36 s there, three runs each. On the PC's other NVMe SSD, the same stretches
    read from a file of 4 GB past Windows' cache (`--bench-free-space --from-file`), three runs each:

    | Reads at once | One shared queue | Each stretch wakes one reader |
    |---|---|---|
    | one after another | 8.7-9.8 s | 9.0-10.7 s |
    | 4 | 2.7-3.1 s | 2.7-2.8 s |
    | 8 | 2.2-3.3 s | 2.0 s |
    | 16 | 2.0-4.2 s | 1.6-2.0 s |
    | 32 | 6.0-9.2 s | 1.6 s |
    | 64 | 17-20 s | 1.6 s |

    From 16 on that drive is the limit (6.5 GB of free space a second). On the first SSD, as it reads now, each
    run alone: four at once 5.6 s (and 7.8 s the first time), 16 4.3 and 4.1 s, 32 3.5 and 3.5 s, 64 3.4 and 3.3
    s - the same files found (a file more or less from one run to the next: the drive is in use, and so is its
    free space). A second round, the same way, all eight runs finding the same 1,509 files: 6.6 and 7.3 s with four,
    3.8 and 3.8 with 16, 3.4 and 3.7 with 32, 3.3 and 3.2 with 64. An SSD gets 32: each read under way holds two
    megabytes, and 64 gained 0.1 to 0.4 s. A hard disk keeps four, and a drive that does not say what it is too.
    Reading along longer runs in use did not pay on that SSD either: up to 256 KB, 7.8 s (13.3 GB read from it), up
    to 1 MB, 10.1 s (20.0 GB), against 5.5 and 5.8 s reading along 64 KB - all four at once, through the shared
    queue. The command that searches now says how long it waited for the drive and for its checkers.
  - **The search runs further ahead of its checkers.** With 32 reads at once that SSD took 3.4 s for 10 GB, and
    the search waited 1.3 s of it for the drive and 1.6 s for its checkers - though they had 3.3 s of work between
    eight of them. It kept no more than four beginnings for each checker under way, and no more than 1,024
    stretches (meant as a gigabyte, but that SSD's stretches are 154 KB: 150 MB), before it waited for the first of
    them; where one follow-up is slow - a film or an archive read a long way - the quick ones behind it held the
    search up as well. Now 32 beginnings for each checker, and a gigabyte read. Each waits with only as much of the
    drive as it was met with - a picture of a few dozen KB, where every one held 256 KB - and lets go of it once it
    has been followed up; what is taken in, and in what order, is as before. On that SSD, the old build and the new
    in turn (`--search-free-space C: --max-gb 10`, 32 reads at once): 3.5 and 3.4 s against 2.8 and 2.9 s, waiting
    for the checkers 1.8 and 1.6 s against 1.0 and 1.1 s, the same 1,510 files found (the old build's second run,
    the last of the four, found one picture fewer: the drive is in use). On the 874 real files laid out in memory,
    the two builds in turn, five rounds: the first time round 1.8-1.9 s against 2.5-2.9 s on a quiet PC (3.2 and
    2.4 s against 3.5 and 2.5 s while other programs were busy), the same files every time; on the made-up drive
    with nothing to follow up, 0.16-0.18 s with four reads at once and 0.29-0.30 s with 32, as before. A search
    that is stopped takes in nothing more, though it may have read up to a gigabyte ahead: the fixtures caught
    that it took in all it had read after Stop, as the last of the taking in noticed a stop only while it waited
    for a checker.

  What is measured there is reading - of ordinary files, past Windows' cache, in the order they lie on the drive.
  **Timed on that disk, each run alone** (`--search-free-space D: --max-gb 10`, as it reads now and then with
  `--one-at-a-time`, one after the other, nothing else reading the disk): four at once got through the 10 GB in
  222 s (46 MB/s), one at a time in 394 s (26 MB/s), and both found the same five files. But the first search,
  before the megabyte reads, took 241 s one at a time. Reading the runs in use along cost that disk more than the
  reads it saved: 32,303 reads instead of 40,503, but 10.7 ms each instead of 5.5 - a hard disk reads ahead of
  its own accord, and the next hole nearby is often in its memory already. Four at once made up for that, and only
  just. Then four at once, reading along runs of up to 64 and 256 KB and nothing at all (`--bridge-kb`), one run
  each, alone, the same five files found every time:

  | Four at once, reading along runs in use of up to | Reads | Read from the disk | The 10 GB took |
  |---|---|---|---|
  | nothing (one cluster) | 40,502 | 10.0 GB | 223 s |
  | 64 KB | 39,581 | 10.0 GB | 235 s |
  | 256 KB | 37,007 | 10.4 GB | 319 s |
  | 1 MB | 32,303 | not counted then | 222 s |

  Reading along buys that disk nothing, then, and the 256 KB run says it can cost a third more (one run each; how
  much runs differ on that disk was not measured). So a hard disk reads along nothing now: the fastest measured, the
  least read, and one stretch after another - as a FAT or exFAT drive is still read - it is what took 241 s
  instead of 394. Side by side, both running at the same time, four at once and one at a time with the megabyte
  reads took 301-392 and 473-503 s.
  (Two earlier timings count for nothing. In the first another program was scanning the same disk; in the second
  a copy job read it at 50 MB/s and a second copy of the search ran beside the first - 813 and 1,423 s.) The
  search's own work is not what takes the time: handed its clusters from memory, it goes through 60 GB a second.
  And no way of reading gets past the drive. That disk has 10.1 TB free, nearly all of it in the half behind those
  11.7 TB, in long stretches; at the 200 to 250 MB/s the disk reads, that is 12 to 15 hours (worked out, not run).
- **Free-space searches run in the background.** The task at the bottom shows the drive, progress, file count
  and estimated time left. A bar marks where files were found, alongside the latest file's kind, size and
  piece count. You can browse Recover results or open another page. Stop keeps the files already found.
  The 10 GiB simulated free-space benchmark took 0.22, 0.21 and 0.20 s before moving progress to the footer
  and 0.22, 0.21 and 0.29 s afterwards. Each run read 65,245 stretches. This measures the search engine.
- **How far a found file can be trusted.** A kind with check sums of its own (PNG, ZIP, FLAC, Ogg, GZIP) is proven
  byte for byte, wherever it was found. A kind that is a chain of small parts (a JPEG of one pass, MP3, GIF,
  Matroska, AVI), or that has a part behind its bulk which must be found in its place (a film with its index at
  the end, a PDF), is proven to hang together from beginning to end. So is a film packed as H.264 or H.265, as
  nearly all are: its index says where each picture lies, every picture begins with the length of its first part,
  and up to 300 of them, spread over the film, are looked up - with another file's data in the film's place, or
  the film shifted behind a missing piece, hardly one of them fits. A kind that says its length in front and has
  nothing behind its bulk - sound as WAV or M4A, a WebP or HEIC picture, a camera's raw file - is taken at its
  word: if it lay in pieces around something that was not found, its middle is that something. (Around a file
  that was found, WAV, WebP and HEIC are read again; a raw file is not - it keeps whole pictures of its own inside
  it, and passing one of those over would spoil a file that lay in one piece.) The page says "looks complete"
  for all of these, and says why.

**Restoring** writes the file to a folder on another drive - never the one it was deleted from, where every byte
written could land on the clusters being read - under the folders it was in as far as they are known, under a name
that is free. The copy is read back and must be what was read from the drive; it is the copy that is judged, and
where it goes depends on what it is found to be. **Only a file found complete goes into the folder itself.** One
that cannot be checked goes into "Cannot be checked" there. One that is there only in part is written only when it
was asked for - picked in the list, or from under the "Partial files" filter - and goes into "Not complete", with a note
("What is missing.txt") that says of each file there what was saved and what is gone. A file taken from a
restore point goes into the folder itself when it is the file as it was deleted, and into "As of the restore
point" when it is the file as it was that day; one found in free space goes into "Found in free space". Nothing is
kept of a file that is erased or written over. While a file is written, the card on the screen shows it as a bar:
the pieces it lies in on the drive, one beside the other, each filled in as it is read and written - so the piece
that is being filled shows, and its number is said under it - and a stretch that is another file's now stays
marked. A file is read a megabyte at a time, and written as it is read. Space set aside for a file but never written comes back as zeros, as
the file itself read. Files compressed or encrypted by NTFS, and files with holes, are not put together in this
version, and the page says so.

Select a checked or saved partial file to see its **original byte map**. A full-height mark covers bytes
the recovery reader could not obtain, including space claimed by another file and persistent read errors.
A lower mark covers clusters that read entirely as zero. Original data can contain zeros. The map excludes
space beyond the file's initialized length and gives unavailable bytes precedence over replacement zeros.
The range controls give exact offsets starting at zero, with both endpoints included. They refer to the
original even when SpaceTide rebuilt a smaller picture, archive or document from the surviving parts.
The saved file's entry in **What is missing.txt** includes the same ranges.

A format check can establish that a file is damaged without identifying a byte position. The page says so
when there is no range to show. It stores contiguous zero clusters as one range. If a file has more than
65,536 separate zero ranges, the page and the note identify where positional reporting stopped. The check
continues counting zero clusters and keeps the locations of unavailable bytes independently.

**Checking takes longer than reading**, so the work is laid out for that. Unpacking a picture or working out an
archive's check sums is slower than an SSD hands the file over. Checking many files, the page reads the drive one
file at a time - a hard disk asked for several files at once goes back and forth between them - and weighs what
was read on up to eight processors at once (half of those the PC has); a file of more than 64 MB is weighed as it
is read, and the others wait. The check sum of PNG, ZIP and GZIP is worked out eight bytes at a step: on the same
real files, one build after the other, a ZIP is checked at 119 to 129 MB/s where it was 68 to 69, a GZIP at 110
to 116 where it was 77 to 79, a PNG at 540 to 800 where it was 340 to 360. A JPEG is unpacked at 133 to 148 MB/s
on one processor where it was 89 to 91 (`--check-files` on 400 photos of 941 MB, three runs of each in turn); with
`--damage`, every photo and every damaged copy of it is judged and saved exactly as before, line for line. The
search of free space in the folder of old pictures took 0.4 s the first time round where it took 0.5 to 0.6.
In free space a JPEG of one pass is no longer unpacked a second time once finding its end has unpacked it. And a file that was checked is not weighed again when it is restored: where the drive gives the
same bytes as it did for the check, the copy is written, read back, held against them, and what the check found
stands. What the page gains by all this on a real drive has not been timed.

Measured on a real PC (`--find-deleted all` as an administrator; Windows 11, three NVMe SSDs and two hard disks):

| | |
|---|---|
| Finding, NVMe SSD, 5.19 million records (4.95 GB of index) | 1.5 s (reading 0.76 s) |
| Finding, NVMe SSD, 6.65 million records | 3.0 s |
| Finding, 22 TB hard disk, 7.38 million records | 30.7 s (244 MB/s, the disk's speed) |
| Deleted files still named on the busiest drive | 1.58 million, of which 1.06 million could still be whole by their records |
| Records that say the file had contents but no longer where | 0 on all five drives - NTFS keeps the list of clusters |
| A freed record's use count | one above the deleted file's in all 20,433 cases that could be compared |
| Files in so many pieces that their list of clusters is in further records | 136 found, none could be put together again: their records gave a size of zero and no clusters |
| "All clusters free" files that read as nothing but zeros - two Samsung 990 PRO SSDs | 39 of 39 and 200 of 200 |
| The same on a Crucial T705 SSD (the system drive, under heavy use) | 66 of 200 only zeros, 8 partly, 126 still held data |
| Files deleted within the last hour whose record was still theirs | 31% and 18% on two busy drives; of those deleted one to two hours before, none |

**Tried on the drives themselves** (`--verify-undelete`, as an administrator: files of its own are written, deleted
for good, searched for, rebuilt, and compared byte for byte with what was written):

| | |
|---|---|
| 22 TB hard disk | all 10 files found 32 s after they were deleted (the search itself took 28.5 s), all 10 rebuilt byte for byte, each judged for what it is, and written to another drive |
| NVMe SSD, the system drive, in use | after a minute, 9 of 10 records were still there (the tenth was a new file's); 7 files came back byte for byte, 1 had another file's data where it began and was called "not complete", 1 had lost its clusters to a new file and was not read. None had been erased within that minute |
| ... and where the folder was | the folder two of the files were in was deleted with them, and its record was a new file's within the minute: the files came back without their folder. That is what the change journal is read for now |
| The same drive on a busier day, with a restore point (`--restore-point`) | a minute after deleting, none of the 18 files was found by its record: every one was another file's by then, some used again more than twenty times within that minute. Windows had made a restore point between the writing and the deleting - the check asks for one and removes it again - and all 18 were read out of it byte for byte, each found by its number in the index, and written to another drive |

**What "complete" is worth, kind by kind**, measured on files that are there (`--check-files <folder> --damage`):
every file is judged exactly as a rebuilt one is - so each "not complete" is either a mistake of the check or a
file that really is cut short - and each file judged complete is then damaged in memory four ways and judged
again. 22,775 files of the test PC (150 GB: Windows itself, the installed programs, a user's folder, a drive of
music, pictures and films):

| Kind | Files | Said of them | Noticed: a cluster in the middle blanked / written over | the same at the end |
|---|---|---|---|---|
| PNG | 1,173 | all complete | 100% / 100% | 100% / 100% |
| ZIP, .docx, .xlsx, .pptx, .jar, .apk | 2,110 | 2,088 complete; 20 looks complete (entries encrypted or packed another way); 2 not complete, both really damaged | 100% / 100% | 100% / 100% |
| FLAC | 302 | 228 complete; 74 looks complete (a cover picture in them) | 100% / 100% | 100% / 100% |
| Ogg, Opus | 33 | all complete | 100% / 100% | 100% / 100% |
| GZIP | 591 | all complete | 100% / 100% | 100% / 100% |
| Programs (.exe, .dll, .sys) | 2,337 | 1,536 complete; 474 looks complete (no sum); 327 maybe (the sum does not agree) | 82% / 83% | 83% / 83% |
| Fonts | 1,238 | 1,084 complete; 28 looks complete (signed); 126 maybe (a table's sum does not agree) | 100% / 100% | 97% / 97% |
| Cabinets | 280 | 21 complete; 259 looks complete (a signature or a long list of files outside the sums) | 84% / 87% | 10% / 10% |
| MP3, AAC | 708 | all looks complete | 100% / 100% | 100% / 100% |
| JPEG, one pass (as cameras and phones write it) * | 1,339 | 1,338 looks complete - every block of the picture unpacks; 1 maybe | 100% / 100% | 96% / 96% |
| JPEG, progressive (several passes, as many web pictures are) * | 1,619 | all looks complete, held against its marks only | a maybe / 100% | a maybe / 100% |
| GIF | 1,001 | 998 looks complete; 3 not complete (one picture without its end, in three copies) | 100% / 100% (a cluster written over was noticed in 72%, before every picture was unpacked; measured again on 119 of them) | 100% / 100% |
| Matroska, WebM | 114 | all looks complete | 100% / 67% | 100% / 100% |
| MP4, MOV, M4A, HEIC, AVIF, JPEG 2000 | 1,697 | 1,443 looks complete; 34 maybe (blank clusters in the film); 220 not complete - 25 films that stop at a round size, a test picture spoilt by a tool in 185 copies, 10 made broken on purpose | 93% / 0% (98% / 11% on 355 films measured again, with their pictures looked up by the index) | 62% / 30% (81% / 64%) |
| TIFF | 453 | 437 looks complete; 16 not complete (test pictures made broken on purpose) | 19% / 2% | 33% / 31% |
| PDF | 607 | 606 looks complete; 1 not complete (a download that stopped) | 0% / 0% | 100% / 100% |
| 7-Zip | 212 | 210 looks complete; 2 maybe (blank clusters in the packed contents) | 100% / 0% | 100% / 100% |
| RAR | 295 | 27 looks complete; 45 maybe, 223 not complete - a folder of downloads that never finished | 100% / 0% | 100% / 100% |
| WAV, AVI, WebP | 1,736 | 1,724 looks complete; 12 not complete (test sounds cut short on purpose) | 5% / 5% | 0% / 9% |
| Icons and cursors | 1,203 | 1,202 looks complete | 36% / 36% | 57% / 57% |
| MIDI | 329 | all looks complete | 44% / 44% | 58% / 58% |
| Old Office files and .msi, SQLite, BMP, web fonts, Photoshop | 2,687 | 2,684 looks complete | 0% / 0% | 0% / 0% |

\* The two JPEG rows are from a later run over the 2,958 JPEGs of the user's folder, made when a JPEG's picture
data began to be taken apart block by block. Before that, a cluster written over in the middle of a JPEG was
noticed in 99 of 100 and at its end in 96; now it is noticed wherever it lies in the picture data of a one-pass
JPEG (the 4 in 100 at the end lie behind the picture: previews and notes a camera adds there). The same run showed
a mistake of the older rule that a blank cluster in picture data means "erased": three pictures with large flat
parts, which pack to nothing but zeros, had been called not complete. A picture whose every block unpacks to its
size is complete now, zeros or not; a progressive one with blank clusters is a maybe.

Of the 567 files called "not complete", every group was looked into: unfinished downloads, files made broken on
purpose to test other programs, a ZIP that Python's own reader cannot unpack either, noise and blanks under a
film's name. What the measurement did find were mistakes of the checks, each put right and tested since: SQLite databases that grow in steps or are open,
InstallShield's cabinets, the packed copies Windows keeps of its own programs under their names, icons kept in
files named .exe, uninstallers that still name their installer's signature, a PDF end mark written with one sign
instead of two, WAV files whose stated length is a few bytes off, bitmaps of OS/2. Windows Media, the MPEG streams,
Flash video and AIFF are rare on this PC; they were tried on files made with ffmpeg (61 files of 47 types, none
called incomplete) and are in the fixtures. A later run added two more: data that programs keep under a text's name
(218 of the 1,500 .log files in Windows' own folder are no text at all) had been called not complete and is a
"maybe" now, as nothing in such a file says it ever was text; and program text named .ts was taken for film.

**What is left of a damaged file, measured the same way.** Every damaged copy that was noticed was also put through
the saving of what is left (in memory; nothing is written), and what came out was held against the checks again:
it must pass as a whole file of its kind. The run: 10,451 files of Windows' own folder, the installed programs, a
user's folder and a drive of music, pictures and films (up to 300 of each type; on the last, up to 80 of files up
to 64 MB), and for JPEG all 2,958 of the user's folder.

| Kind | Damaged copies written anew, of those tried | How much of the file that was, on average: damage in the middle / at the end |
|---|---|---|
| ZIP, .docx, .xlsx, .jar, .apk | 981 of 1,059 | 90% / 84% |
| JPEG, one pass | 1,132 of 1,132 | 59% / 93% |
| JPEG, progressive | none: kept as it is | - |
| PNG | 455 of 456 | 45% / 91% |
| MP3, AAC | 419 of 419 | 89% / 90% |
| FLAC | 82 of 82 | 99% / 99% |
| Ogg, Opus | 16 of 19 with the damage in the middle, 19 of 19 at the end | 86% / 88% |
| Matroska, WebM | 63 of the 73 noticed in the middle, 97 of 110 at the end | 71% / 80% |
| Text | 1,313 of 1,313 | 90% / 86% |

In all 16,231 damaged copies were written anew in that run and 4,768 in the JPEG run, and every one of them
passes as a whole file of its kind. Where a file is not written anew it is
kept as it is: a ZIP with a single entry, a film of one or two clusters, a progressive JPEG. A PNG or a one-pass
JPEG without restart marks keeps what lies above the damage - less than half of it when the damage is in the
middle - which is why restart marks matter: of the one-pass JPEGs of the user's folder, 279 of 1,337 carry them.

What the last two columns say is how far "looks complete" can be trusted: fully for music and for pictures packed
as JPEG, well for Matroska - and for an MP4 film, a TIFF, a PDF or a WAV only as far as "it is all there and its
index is right", because nothing in those says what the middle should hold. The page says "looks complete" for all
of them and gives the reason for each file.

**How well the search of free space finds files, measured on real ones** (`--free-space-trial <folder>`; the files
are only read). Files that are there and whole are laid out in memory as the free space of a made-up drive - other
data between them, every fifth split in two around clusters "another file uses", every seventh around the whole
file after it, which is deleted too - and that drive is searched. Each file must be found with its exact length and
bytes. Up to 60 files of each of 38 types from a user's folder, up to 40 from a drive of music, pictures and films
(31 and 26 of the types are there; no camera's raw file is on this PC, so those are tried on made-up ones only):

| | Laid out | Found, byte for byte | Of those split around clusters in use | Of those split around another of the files |
|---|---|---|---|---|
| A user's folder (1.48 GB) | 967 | 955 | 124 of 125 | 78 of 80 |
| A drive of music, pictures and films (5.79 GB) | 871 | 820 | 100 of 102 | 66 of 68 |

Of the 63 files missed in those earlier runs:

- 39 were empty 32-byte 7-Zip archives. The later [undelete coverage trial](#undelete-coverage-and-speed)
  includes a byte-for-byte check for this case.
- 15 came back without what lies behind the file's own end: 2 to 4 bytes of padding in nine TIFFs, 46 to 220 bytes
  in two PDFs, two films and a JPEG, and in one JPEG the 545 KB a phone had put behind the picture.
- 4 lay around another of the files and were not put right. A TIFF with its lists in front was listed with the
  other file's data in its middle: a kind that says its length in front and cannot tell. Two JPEGs of several
  passes were not found. One MP3 was listed as far as its first piece went: the file behind it, 28 KB of sound
  without a tag, is too short to be taken for a file, so there was nothing to pass over.
- 3 were not found for what they are: that MP3, 8 KB of AAC sound, and a Matroska film that does not say how
  long it is.
- 2 are test pictures whose lists point in a circle; they came back as far as the lists go.

Nothing was listed that had not been laid out, but for one picture kept whole inside a document. The first runs
found less, and what they missed is in the fixtures now: an Android program's signature between its entries and
its list, a second picture right behind a JPEG's end, tags behind an MP3's sound, a film whose last part says "to
the end of the file", a phone's own boxes in an MP4, the last frame of a FLAC file, whose end no next frame marks
- and, once files were laid around one another, everything under "One file must not run on into the next" above:
of the files split around another, the first such run put 92 of 139 right, and the one before a film's pictures
were looked up 139 of 147 - four films with their index in front were then still listed with the other file's
data in their middle.

What that means, and what the page therefore says: on an SSD, expect a deleted file to be gone - and check each one
rather than assume, because not every SSD erases at once; on any drive in use, a deleted file's record is soon
another file's, and with it the name is gone; a file in very many pieces cannot be found again from its record.

**What this version does not do**, though it can be done: take a progressive JPEG's passes apart; rebuild the
index of a film that lost it, or the place of a JPEG's blocks behind a hole when it has no restart marks; look
into the middle of sound kept as WAV or M4A, or of a camera's raw file, which are taken on trust between their
beginning and their end; put a file together whose pieces lie in free space around data that is no file any more.

**What has not been tried on a real drive.** Everything here is tried on made-up drives, and the checks of the
kinds of file on tens of thousands of real files. Reading a real drive needs an administrator window. So far that
has confirmed the finding, rebuilding and restoring, and restore points: listing them, having Windows make one and
remove it, and reading files out of it by their number in the index (the table above;
`--verify-undelete ... --restore-point` has Windows make a point between writing its files and deleting them and
takes from it what the drive did not give back). It has not yet been run for: reading around another file's
clusters on a file that was really written over in part; a file found in a restore point by its place alone, or
as it was on an earlier day; how fast the search of free space is on a hard disk since it reads in long
stretches; and FAT or exFAT on a real card or stick.

The search of free space has been tried on both kinds of drive with files whose place is known
(`--verify-undelete ... --free-space` asks Windows where it puts each of its eighteen files before it deletes them,
searches that stretch of the drive afterwards, and accounts for every file). On the system SSD, where no record
was left a minute later and no restore point had the files, 10 of the 18 came back from free space byte for byte;
of the 13 whose kind the search knows, the other three were no longer there (another file's clusters by then, or
written over). On the hard disk 11 came back from free space - beside all 18 by their records - and the other
two had been written over: two of these checks ran at once, each restoring onto the other's drive. The five
files the search cannot find - text, plain data, a font, one of them so small that it lay in its record - did not
come back that way on either drive; three of them still lay there whole on each. The check says, of every file it does not find by its record, what became of that record.

How it is checked without administrator rights: the fixtures write made-up NTFS, FAT12/16/32 and exFAT volumes in
memory, put real files on them - pictures written by Windows' own encoders, a ZIP by .NET's packaging, a PDF, a
film, a sound, a database, text - delete them the way each file system deletes, and check that every one is found,
sorted by what became of its clusters, rebuilt byte for byte, restored, and judged for what it is; and that files
cut short, blanked in the middle, written over or erased are not called complete. The kinds of file are gone
through one by one: each whole, with its beginning written over, cut short, with another file's data in its middle,
with a blank end, and - where it has check sums - with one bit changed. What is saved of a damaged file is
tried kind by kind as well: the file is damaged the ways a deleted file is, and what is saved must pass as a whole
file of its kind, hold exactly the parts that were not touched, and hold nothing of another file. Pictures are
read back by Windows' own decoder and held against the picture as it was, pixel for pixel: the rows or blocks
that were kept must be the picture's own, and what is missing must be blank or grey. (The JPEGs for that are
written by the tests themselves, with and without restart marks, so that neither the writing nor the reading is
done by the code being tested.) Restore points are tried with folders standing in for them, and a file's number
in the index with real files on the drive the tests run on. For the search of free space, some thirty files are
laid into the free clusters of a made-up drive - one split around another file, two back to back, one at the very
end of the drive, one the index still names - and each must be found with its kind, its length and its bytes, and
nothing else; on a second drive the files lie in pieces around other deleted files, each case of the section
above among them, with what must not be put together beside what must. 142 faults were put into the code one at a
time - 36 into finding and restoring, 24 into the checks of the kinds of file, 35 into reading around other
files' clusters and saving what is left, 47 into restore points and the search of free space; the fixtures caught
124 at once, and a test was added for each of 16. One changed nothing: the line it was put into said what another
line said too, and is gone. One is in the part of the real-drive check that needs an administrator, which the
fixtures cannot run. Seven more went into reading the drive in long stretches: five were caught at once, a test
was added for one, and one changes nothing that can be seen - with or without its line, a file that begins in a
cluster in use cannot come out, as such a cluster is never part of what a file is read from. Four went into the
looking up of a film's pictures: three caught at once, a test added for the fourth. Thirteen went into what was
done for speed - the check sum taken eight bytes at a step, a check's finding handed on to the restore, several
files weighed at once, four stretches of the drive asked for at once: twelve were caught at once. The thirteenth
lets files be read from the drive several at once instead of in turn, and the made-up drives of the tests do not
mind that; a hard disk would, and so would the one guess that changes a file's list of clusters while it is tried.
One thing the tests do not provoke: a stretch asked for ahead that turns out to lie inside a file just found is
left to its reader, and its memory is not used again before that reader is done. Four more went into the order a
duplicate search reads its files in: all four caught. Two into writing a command's report: both caught. Eight into
the checkers and the quicker end searches: three caught at once, a test added for three (a document of 70 MB
with parts all through it, which is found only if no mark is passed over; the stretches inside it, which must not
count as read; an error on a checker's thread, which must end the search), and two change nothing that can be
seen - the 64 MB after which the end of an archive or a document is no longer looked for is checked again at the
very next byte either way. Five into how stretches and beginnings are handed out to the readers and the checkers:
all five caught - four of them leave a reader or a checker waiting for good, and the search with it (the
fixtures hung, and were ended after ten minutes), the fifth leaves a reader without memory for a stretch it
cannot read whole. Three into the deeper running ahead: all three caught (a beginning that waits without what it
was met with, a stream with nothing in hand and no memory to read into, a stopped search that takes in what it
read ahead).
`--verify-undelete <new folder>` does the
same on a real drive with eighteen files of its own, and the Recover page is tried on the made-up NTFS drive with
`--render out.png --view recover --action "lab|<empty folder>"`.

## Drive health and speed

Overview updates its drive cards when Windows announces that a volume arrived or was removed. Mounted USB
drives and memory cards use the same NTFS, FAT or exFAT scan as other drives. **Eject…** lists the mounted
volumes affected by removal. After confirmation, SpaceTide checks the volume GUID and identifies the device
again before asking Windows to prepare it for safe removal. A USB enclosure can report a fixed disk and still
have a removable Plug and Play device. A built-in card reader can eject its media through Explorer.

If a drive disappears during a scan, the folder workers stop on Windows device-removal errors and release
their open directories. Before publishing a result, SpaceTide reopens each selected path and checks it against
the original directory handle when the filesystem supplies identity information. This also catches a drive
letter reassigned during the scan. An unattended check records an unavailable location in Scan history and
tries it again on its next schedule. Other locations can finish and keep their individual history. A partial
group produces no growth alert or combined history point and preserves the last complete saved group.

In a standard scan of Windows System32 (20,113 files and 1,519 folders), the median was 24 ms both before
and after the disconnect checks across 15 warm runs per build. The disconnect fixtures remove a temporary
drive mapping during enumeration, reuse its letter, reconnect it, and simulate a native device-disconnected read.

Eject discovery runs when Overview reads the drive list. With five mounted volumes on internal drives, the
background read took 0.50–0.55 ms before and 0.67–0.68 ms after (three alternating runs, median of 30 reads each).
Before and after this change, the developer copy’s
`--bench-fat` USB-stick model needed 21,283 reads for a 320,000-entry exFAT image and 21,172 for FAT32.
The modeled read times were 25.57 and 26.11 seconds respectively, with matching file lists in both builds.

The **Drive health** page (under "More tools") shows each physical drive: what it reports about its own health, its
temperature, its wear, how it is connected, what would help it, and how fast it is. Reading these details works
without administrator rights. Creating a change journal on request needs administrator approval.

### What is read, and how

Each drive is opened with no right to read or write it - only to ask questions - and every question is one Windows
passes on to the drive for any user (`IOCTL_STORAGE_QUERY_PROPERTY`, which needs no access, and the failure
prediction, which needs none either):

- **What it is**: its model, firmware, bus, whether it spins, whether the device reports TRIM enabled, whether its write cache is on (and
  whether "Turn off Windows write-cache buffer flushing" is ticked), its size.
- **Temperature**: Windows' temperature property gives the reading and the drive's own warning and critical
  temperatures (an NVMe SSD's are its maker's, 82-89 °C on the drives measured; a hard disk said 60 °C).
- **An NVMe SSD's health log** (log page 2 of the NVMe specification, through the property query's protocol-specific
  form): its critical-warning bits, temperature, spare room left and its limit, the share of its rated writing it has
  done, data read and written, hours on, starts, power cuts, data errors, and the minutes it has spent above its
  warning and critical temperatures.
- **A SATA drive** answers three questions: Windows' failure prediction, which hands back the drive's SMART attributes
  with its verdict; ATA IDENTIFY (the firmware, the SATA link it can do and the one it runs at, the rotation rate);
  and the device statistics log (hours, starts, sectors read and written - in hours and sectors on every drive, where
  the SMART attributes use units of their maker's choosing).
- **The PCIe link** of an NVMe SSD comes from its controller's device properties (`DEVPKEY_PciDevice_CurrentLinkSpeed`
  and its fellows): the generation and lanes it runs at, and the most it can do. That says whether it sits in a
  slower slot.
- **Its volumes** (`IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS`) with their free space, and what Windows' Optimize Drives
  wrote of its last run on each (`HKLM\SOFTWARE\Microsoft\Dfrg\Statistics`, readable by anyone): when, and how
  fragmented it found it. The expanded readings include each volume’s file system, allocation unit and logical sector
  size. NTFS volumes also show the change journal’s state and target size. On an SSD with an NTFS volume, the
  Windows NTFS setting shows whether the file system may send free-space notifications.

Not used: ATA pass-through and `SMART_RCV_DRIVE_DATA` need the drive opened for reading and writing, so administrator
rights - and with them the SMART thresholds, which is why the verdict goes by the drive's own prediction and by the
counts that mean the same on every drive (replaced, waiting and unreadable sectors) rather than by each maker's
thresholds. WMI's `MSStorageDriver_FailurePredictData` also needs administrator rights.

**A hard disk at rest is left resting.** Windows says whether a disk has spun down (`GetDevicePowerState`); such a
disk is shown with what Windows already knew, and "Wake drive" spins it up to read its health.

**The verdict** comes only from what the drive counts as damage or wear: "Back it up now" when an NVMe SSD's
critical-warning bits say its spare room is used up, it is unreliable, read-only or its power-cut protection failed,
when its spare room is below its limit, or when a SATA drive predicts its own failure; "Keep an eye on it" for 90%
or more of its rated life used, data errors, replaced, waiting or unreadable sectors, or its own heat warning;
"Good" otherwise; "Not reported" where the drive tells Windows nothing (USB drives, memory cards, drives behind a RAID
controller). Heat, a slower link, a full volume, write caching off, TRIM off, fragmentation, age and power cuts are
advice, each with the page or Windows tool that deals with it (Cleanup, Largest files, Optimize Drives, Device
Manager, Backup settings). **Open Optimize Drives** also opens Windows’ maintenance tool from the top of the page.
The optional NTFS setup uses the same per-volume confirmation and elevated helper as Overview.

**How long it takes.** Every drive is read at the same time, so the page waits for the slowest. On the PC of the other
figures (one PCIe 5.0 and two PCIe 4.0 NVMe SSDs, two 7200 rpm SATA disks), 1 December 2026, as a standard user:

| | Time |
|---|---|
| An NVMe SSD, all questions | 4-11 ms |
| A SATA hard disk, idle | 34-48 ms |
| A SATA hard disk while another program read it hard | 590-660 ms - its questions cannot be queued among reads, so each waits for them to drain |
| All five, idle | 65-80 ms |
| All five, one disk busy | 608-679 ms |

The page is read when it is first opened and when "Refresh readings" is clicked - never at start, never in the background.
It also refreshes after change tracking is configured. In six alternating developer-build runs on the same five
drives, `--drives` took 118–171 ms before the volume details were added and 125–158 ms with them.

### The speed test

"Test speed" times the drive the way the well-known disk speed tests do. A test file of its own - 1 GB, or a tenth of
the free space where that is less, never below 64 MB - is made on the drive (in the temporary folder on the system
drive, at the root elsewhere), hidden, and opened so that Windows deletes it when the test ends however it ends
(`FILE_FLAG_DELETE_ON_CLOSE`). It is written once from start to end, untimed, with data that does not compress. Then
six steps of 2 seconds each, all with Windows' cache left out (`FILE_FLAG_NO_BUFFERING`), so what is timed is the
drive:

| Step | Blocks | Waiting at once | What it is like |
|---|---|---|---|
| Large blocks, read and write | 1 MB, one after another | 8 | copying big files (SEQ1M Q8T1) |
| Small blocks, 32 at a time, read and write | 4 KB, anywhere in the file | 32 | many small files at once (RND4K Q32T1) |
| Small blocks, one at a time, read and write | 4 KB, anywhere in the file | 1 | starting a program, opening small files (RND4K Q1T1) |

The requests are kept waiting at the drive by an I/O completion port on one thread: each one answered is sent again
at once, so "32 at a time" really is 32 at the drive, which an NVMe SSD needs to show its speed. Large blocks stop
after four passes through the file even within the 2 seconds, so a fast SSD is not written more than timing it
takes. The untimed first pass is there because Windows waits on a write past what was written before (it has to know
the file holds data there): timed, it would measure that wait. Results are MB/s of 10^6 bytes, as drive makers and
other speed tests count, and the last 12 of each drive are kept so the next test can be set beside them.

The file is written on the drive tested, so - like any file written - it can take the place of deleted files that
could still have been recovered; the page says so.

Measured on 1 December 2026, as a standard user, on F: (Samsung 990 PRO 4 TB, PCIe 4.0 ×4, 61 °C, 71% full, while
other programs used the PC):

| | Read | Write |
|---|---|---|
| Large blocks (1 GB file) | 6,991 MB/s | 6,819 MB/s |
| Small blocks, 32 at a time | 726 MB/s (177,000 a second) | 499 MB/s (122,000 a second) |
| Small blocks, one at a time | 71.1 MB/s (17,400 a second) | 194.7 MB/s (47,500 a second) |

The whole test took 9.4 s. Its PCIe 4.0 ×4 link carries about 7,880 MB/s; the maker says 7,450 and 6,900 MB/s for
large blocks. Run again 13 minutes later through the page's own button (with the rest of the PC busier), it gave
6,310 and 6,588 MB/s for large blocks, 611 and 515 for small ones 32 at a time, 77.7 and 191.8 one at a time, in
9.7 s: a drive's figures move by a tenth from run to run with what else the PC does, so compare tests made in the
same conditions. The fixtures' short test (64 MB, 0.15 s a step) on the same drive gave 7,123 and 6,971 MB/s.

## Scheduling and memory in 1.4.0

The schedule and preview use the same next-due calculation. The tray timer reads the clock once a
minute and revisits watched drives when due, when settings change or after at most 15 minutes.
A late check runs once. A selected drive is matched by letter and volume identity when available.
The scheduler uses the normal scan and refresh paths. If there is no usable journal, it can read the
previous usage from the cache header without unpacking an entire old tree before scanning again.
Closing to the tray releases the displayed tree. The scheduled history index is the set of
scheduled run files in the existing scan log. A check with unchanged usage still gets a timestamp.
The Changes highlight travels over the original line once and stops when hidden.

For direct launches the first static view uses software rendering. User input enables acceleration
and background preparation of methods. This defers some work to first interaction. A large treemap
can put temporary layout data in file-backed mappings, so a drop in private commit does not mean
the same drop in total RAM. Cache name tables grow with distinct names and smaller saves limit
concurrent packing. There is no new runtime or chart library. The unsigned full program went from
3,760,128 to 3,769,856 bytes, including the schedule, new chart and translations.

### Developer checks on 15 December 2026

On the same Windows 11 desktop we alternated 1.3.3 and 1.4.0 developer copies on an NTFS folder
of 250,000 files and 5,100 folders. Values below are medians of three processes per version.
Enumeration includes three runs per process. Timings vary with disk caches and other activity.

| Check | 1.3.3 | 1.4.0 |
| --- | ---: | ---: |
| Directory enumeration, nine runs | 58 ms | 52 ms |
| Write / read saved scan | 38 / 20 ms | 38 / 20 ms |
| Reopen, first display / saved results ready | 254 / 377 ms | 259 / 393 ms |
| Private working set after collection | 62.5 MiB | 49.3 MiB |
| Live managed heap / file-backed arenas | 17.2 / 9.2 MiB | 9.9 / 18.2 MiB |
| Background check, unchanged / updated | 890 / 43 ms | 872 / 48 ms |
| Sample treemap, first / repeat draw | 2 / 4 ms | 2 / 2 ms |

The cache comparison checked all 255,101 entries and 2,000 random paths. The 2 million record
in-memory MFT test took 174 and 160 ms respectively (best repeat). On a SATA hard disk the
400,000-record generated index took 1,626 and 1,638 ms for dense reads, 1,679 and 1,690 ms
for sparse reads. Each result matched the in-memory scan. There is no measured hard disk speedup.
The tray test held no scan arenas while hidden and measured 38.1 MiB private working set
(131.8 MiB private commit) after closing the window. These developer checks are separate from
the [signed desktop applications](benchmarks.md#desktop-scan-times).

## The program itself

### Compress and Sparsify

In **Explore**, **Search** and **Largest files**, use Ctrl+click to pick separate rows or Shift+click
to pick a range. Right-click the selection and choose **Compress** or **Sparsify**. The review counts
files and bytes from the current scan, respects Explore filters and counts overlapping selections once.
Turn off **Include subfolders** to limit each selected folder to its immediate files. New files added
after the scan stay out of the batch. These operations leave folder defaults unchanged.

**Everyday files** uses NTFS compression (LZNT1) for files you edit. **Fast access** (XPRESS4K),
**Balanced** (XPRESS8K), **More space** (XPRESS16K) and **Maximum** (LZX) use Windows Overlay Filter
compression for files that rarely change. Opening these files for writing can expand them. To change
methods, use **Remove compression** first and allow space for the full file.

After confirmation, SpaceTide checks the local NTFS path, size, last write time, file ID when available,
link count and storage attributes before requesting write access. It skips protected files, hard links
and placeholders. **Sparsify** uses one reusable 1 MiB buffer and an exclusive handle to read and
release only aligned 64 KiB blocks containing entirely zero bytes. The file keeps its length and contents.
Stop leaves completed changes in place. Close the results to refresh the scan.

**Windows Explorer menu** loads shell commands only on request, in a separate process running with
desktop privileges. When the selection spans folders, choose the containing folder to see its commands.

The scanner and scan cache are unchanged. On the same two-million-record in-memory NTFS index,
three runs of `--bench-mft` per developer build gave nine timed samples each after warm-up.
The median was 159 ms before (154–162 ms) and 157 ms after (151–161 ms). This measures the
Fast scan with the index already in memory. Physical drive reads and file compression are separate.

### Drive details in Explore

**Tree options** and **Settings → Explore** share three switches, all off by default. On a completed,
unfiltered drive scan using **Size on disk**, **Show free space** makes the drive's capacity the basis
for percentages. **Show unaccounted space** lists any positive gap between the drive's used space
and the allocation in the scan. Without free space, this uses the occupied part of the drive as the
total. A folder scan cannot establish that gap. Charts keep their own display options.

**Show hard links** marks names in their folders and adds a browsable group to each scanned location
with links. Double-clicking a name in the group reveals its original row. These are shortcuts to
existing scan entries. Only the counted name contributes bytes. The group uses the scan's packed
flags, keeps one integer per matching name and builds paths as rows come into view. No extra file
opens or changes to the scan cache are needed.

The developer builds before and after used the same two-million-record synthetic NTFS index with
50,476 extra hard-link names. Five runs of `--bench-mft` per build, two also using `--file` on an SSD,
gave the following medians after each warm-up. Every file-backed scan matched the in-memory scan
entry for entry. The scanner code was unchanged.

| Fast scan | Samples per build | Before | After |
|---|---:|---:|---:|
| From memory | 15 | 152 ms | 153 ms |
| Unbuffered from the SSD | 6 | 347 ms | 351.5 ms |

In a separate measurement on the completed scan, building the optional drive details from scratch
took a median 1.65 ms over nine warm runs. The 100,952 name IDs occupied 403,808 bytes. Sorting
those IDs by size on first expansion took 13 ms median over nine warm runs. These timings exclude
window layout and painting.

### Controls in narrow panes

Explore, Recover, Duplicates and the permission report measure each group of controls at its natural
width. When the group no longer fits, one menu offers the same choices. Each menu reads the current
selection when opened. Expanding the pane restores the controls and keeps the selection. Active filters
use the same layout, with **Clear filters** always beside the group.

At 1040 × 640 and 100% scale, Recover showed nine full rows of the sample results instead of seven.
Explore's tree footer also fit on one line. Three alternating runs of each developer build with
`--render out.png --demo --view explore --size 1040x640 --scale 1 --chart-times` used the same
298,073 entries. Across 13 charts and 39 measurements per pass, both builds took a median 17 ms
from selection to first draw and 5 ms on repeat. This measures chart switching only.

### Icon presets

**Settings → Appearance → Icon theme** changes the symbols in the sidebar, tools, chart shortcuts
and file lists together. **Sidebar icon colors** is independent. Multicolor uses the same inks that
the palette adjusts for file icons. The logo, window controls, warning marks and protection shields
stay recognizable across all presets.

SpaceTide uses the original vector drawings by default. Outline and Pixel use a shared 16-unit grid.
Each drawing is built once when needed, then frozen. XAML controls follow the active resource dictionary.
Code that draws a file row or chart keeps a shared geometry for that symbol, so switching presets
changes the picture without walking the scan or creating an icon for every file.

On the 298,073-entry demo scan, 30 changes between the three presets in Appearance took a median
1.8 ms from selection through layout at dispatcher idle (95th percentile 15.9 ms, first switch
36.6 ms). This measures UI work, not the time until the monitor displays the frame.
In three alternating developer runs per build at 1308 × 900, `--chart-times` across all 14 charts
gave median first draws of 9.5 ms before and 10 ms after, then 3 ms in both builds on repeat.
Median totals for a full pass rose from 199 to 202 ms on first draw and 41 to 49 ms on repeat.
Median peak working set rose from 140.7 to 141.1 MiB and the release executable grew by 23 KiB.

### Classic and Classic dark

Classic and Classic dark use separate palettes and the same spacing as the optional Classic layout. Switching
themes replaces one dictionary of layout resources. WPF updates the visible page immediately and resolves
the new spacing on cached pages when they return. Neither switch changes zoom, column widths or the chosen chart.
At 1366 × 768 and 100% scale, Explore's folder rows measured 24 pixels in the original layout and 20 in Classic.

For chart timing, the developer builds ran in turn on the same sample scan with
`--render out.png --demo --view explore --size 1366x768 --scale 1 --chart-times`, adding
`--theme Classic` for Classic. In the earlier benchmark, across three runs of all 13 charts (39 observations per pass,
298,073 entries), the median time from selection to drawing was 13 ms on first display and 3 ms on repeat
in all three cases (before the change, the updated default and Windows Classic). Individual timings varied
with other work on the PC. These figures measure chart switching, not scan speed.

### Folder selections and chart switching

Search, the file picker, Largest files and File types can reuse the same selection for a large folder.
The builder walks child lists directly. It stores four bytes per selected entry for small selections and one
bit per scan slot for broad ones. Size filtering writes independent 32-bit words in parallel. Only the latest
large folder per tree is cached, keyed by scan version. Live scans bypass the cache. Closing or replacing a
scan releases the cached selection with its tree.

With 32 logical processors, x64 developer builds on the same synthetic data gave these results.
The first two lines use `--bench-search --names 1300000` with the same timing code on both sides of the
selection change. They include building the selection from scratch and searching for `e`, best of five.
The other lines are medians of three runs of `--bench-search --names 650000` before and after the change.

| Operation | Before | After |
| --- | ---: | ---: |
| Largest top-level folder, 70,833 hits | 4.67 ms | 1.37 ms |
| All 50 top-level folders, 860,114 hits | 13.06 ms | 8.11 ms |
| First search in 990 files | 0.047 ms | 0.036 ms |
| Whole scan, 434,179 hits | 2.6 ms | 2.3 ms |
| Same hits in folder order | 5.7 ms | 5.0 ms |
| Largest files, whole scan | 1.4 ms | 1.4 ms |
| Largest files, largest folder | 0.7 ms | 0.6 ms |

In the 1.3 million name run, the arrays holding the one-folder selection shrank from 421,596 to 162,504 bytes.
For the 50 folders they shrank from 1,300,001 to 162,504 bytes. These figures cover the selection alone.
Median process peak working set for the 650,000-name benchmark was 169.7 MiB before and 168.1 MiB after.
For `--bench-mft --records 480000 --repeat 3` the median fastest warm pass was 46 and 43 ms, and peak
working set was 607.3 and 607.4 MiB, including the generated 469 MiB index. The small timing differences
vary between runs. This in-memory check does not measure a physical drive.

Explore updates the active charts on a folder or selection change. Switching chart types clears the old
vector drawings and keeps the treemap raster while the same folder and data are current. The legend
measures its buttons before wrapping, avoiding a second raster pass at a different height.

Using `--demo --view explore --theme classic --chart treemap --chart-theme classic --size 1366x850`
with `--render out.png --chart-times`, three runs per build on the 298,073-entry sample gave median
first and repeat times of 12 and 3 ms before, 11 and 3 ms after for the 13 shared charts. The new pie took
3 and 3 ms. The already rendered treemap took 2 and 2 ms before and 2 and 3 ms after. An intermediate
build that repainted the treemap on every switch took 27 and 29 ms in one run. Median process peak
working set during the chart run was 144.9 MiB before and 144.3 MiB after.

For the saved-scan check, `--bench-cache` compared all 1,086 entries and 2,000 path lookups without a
mismatch. Across three runs of each developer build in turn on that cache with `--reopen-test` and
`--memory`, the median time to show the window went from 247 to 240 ms, and the time to show the
saved results went from 350 to 348 ms. Median private working set in the report went from 42.2 to
42.5 MB. This small sample checks startup and correctness, not the memory cost of a multi-drive scan.

### Memory while browsing a large scan

Search counts every match. For pages of up to 2,048 results ordered by relevance, date or size, each worker
reduces a full block of 4,096 IDs in place and reuses the remaining space. Only complete sets of matches can
seed a later search. Name and folder searches can read blocks directly, and folder comparisons usually reject
an irrelevant path before allocating its string. Search and Largest Files partition candidates at the cutoff
and sort just the final page. Full results remain available.

The cache reader decompresses blocks straight from a read-only mapping of the open file. When it cannot map
the file it reads at most 16 compressed blocks per batch. The saved format is unchanged. Live previews of at
least 100,000 entries take ownership of the snapshot's parent, name and timestamp buffers. The scanner retains
its own writable copy.

On Windows 11 x64 with 32 logical CPUs, two developer builds ran on the same data in three pairs, reversing
the order for the middle pair. Times below are medians. Search uses the best of five in each
`--bench-search` run with 3,000,000 generated names. The query `e` matched 2,004,998 entries and requested
the first 1,000. The Windows folder had 265,295 entries. All six `--bench-cache` runs matched every entry,
both totals and all 2,000 sampled paths per run.

| Operation | Before | After |
|---|---:|---:|
| Search for `e`, best match / newest first | 7.8 / 4.7 ms | 6.9 / 3.2 ms |
| Search for `e`, by name / by folder | 16.9 / 29.7 ms | 12.8 / 18.3 ms |
| Largest Files, whole scan / largest folder | 5.8 / 4.8 ms | 2.0 / 2.8 ms |
| `--bench-cache C:\Windows`, save / load | 50 / 28 ms | 51 / 26 ms |
| `--bench C:\Windows --method enum --repeat 3`, nine scans | 593 ms | 566 ms |
| `--bench-mft --records 1000000 --repeat 5`, 15 warm scans | 89 ms | 89 ms |
| `--reopen-test --memory --no-elevate`, first frame / idle | 423 / 499 ms | 420 / 500 ms |
| Reopened scan, private working set after warm-up before forced collection | 77.4 MiB | 77.2 MiB |

Temporary test instrumentation sampled the window after warm-up on the same saved scan of 2,970,000 files
and 30,000 folders. It switched from Explore to Search, ran `e`, `setup`, `e`, `a`, `report`, `e`, visited
Largest Files with and without an `e` filter and returned to Explore. Each step waited for results and 150 ms
at idle. The first three pairs sampled the private working set shown in the app. Three further pairs also
sampled total working set. No collection was requested during the sequence.

| Sampled working set | Before | After |
|---|---:|---:|
| Private peak, range over six runs | 135.0–178.3 MiB | 85.1–88.5 MiB |
| Private on return to Explore, median | 125.2 MiB | 83.7 MiB |
| Total peak including shared and mapped pages, median of three runs | 311.2 MiB | 216.2 MiB |

Private resident memory stayed below 100 MiB during this browsing test. Large operations can exceed it.
A separate probe loaded the same 45,141,558-byte scan or built a live preview from one fully published
range of a `TreeBuilder` seeded with that scan. It sampled process memory about every millisecond and collected
between runs. Medians below exclude the first run of each process (12 warm samples per build). Mapping the
compressed input reduced private memory and raised the total working set briefly during loading. The live
preview includes the active builder. The process already used about 142 MiB of private memory before the preview.

| Operation | Before | After |
|---|---:|---:|
| Cache load | 87.06 ms | 73.82 ms |
| Cache load, peak private / total working set | 54.0 / 185.6 MiB | 21.8 / 197.6 MiB |
| Live preview | 29.98 ms | 27.27 ms |
| Live preview, peak private / total working set | 383.8 / 408.2 MiB | 317.9 / 342.8 MiB |

### Lossless compact tree, refresh state, cache format and UI memory pass

Before this pass a live `FileTree` kept 70.0 bytes per entry in fixed arrays on a Fast scan (78.0 bytes per entry
with NTFS file IDs on a standard scan) because `Size`, `Alloc`, `Recent` and `FileId` were flat `long[Count]` arrays,
`Flags` was `NodeFlags[Count]` (4 bytes), `NameLen` was `ushort[Count]` (2 bytes), and six directory-only structures
(`Files`, `Dirs`, `ChildStart`, `ChildCount`, `_order` and `Recent`) were allocated for every file as well as every
folder. A Fast scan's `MftState` also retained a full `int[Records]` parent copy and two `long[DirCount]` folder arrays,
and `ScanCache` buffered all compressed blocks of a save in memory at once.

This pass shrinks resident and peak memory across the engine and UI with zero precision loss and zero feature
regressions:

- **Lossless compact per-node arrays (`Core\CompactArrays.cs`, `Core\FileTree.cs`):**
  - `CompactLongs` stores `Size`, `Alloc`, directory `Recent` and `MftState` folder sizes in 32 bits per entry: exact
    bytes `< 2 GiB` inline (`bit 31 = 0`), exact 4 KiB multiples up to `4 TiB` inline (`bits 31:30 = 10`, covering 100%
    of cluster-aligned on-disk sizes and folder totals under 4 TiB), and an overflow `long[]` table (`bits 31:30 = 11`)
    for any remaining 64-bit values up to `long.MaxValue`. Parallel bottom-up totals batch any overflow writes per level
    with zero lock contention.
  - `CompactFlags` stores bits 0..15 in `ushort[Count]` (2 bytes/entry) plus a lazy 1-bit-per-node `JunctionBits`
    bitset for `NodeFlags.Junction` (bit 16), fused with `DirIndex` construction into one parallel pass.
  - `CompactLengths` stores filename lengths in `byte[Count]` (1 byte/entry) plus a lazy overflow dictionary for rare
    lengths >= 255 (such as multi-location virtual roots).
  - `CompactFileIds` stores 64-bit NTFS file IDs in 6 bytes/entry (`uint[Count]` record + `ushort[Count]` sequence) plus
    a lazy overflow dictionary for any ID using bits 32..47.
  - `DirIndex` packs 64 directory bits and their cumulative popcount into one 16-byte cache-aligned chunk (0.25 bytes
    per entry, 16x smaller than `int[Count]`), indexing dense `DirCount`-sized arrays for `Files`, `Dirs`, `ChildStart`,
    `ChildCount`, `_dirOrder` and `_dirRecent`. Together these drop fixed `FileTree` arrays from **70.0 to 33.65
    bytes/entry** (-51.9%) on a typical 10%-directory Fast scan (~249 MB saved on a 6.86M-entry `C:` drive) and from
    **78.0 to 39.65 bytes/entry** (-49.2%) on a standard scan (43.5 bytes/entry on directory-heavy `C:\Windows` with
    26% folders).
  - `FileTree.Build` releases `TreeBuilder` array references as soon as they are compacted/trimmed, `TreeBuilder` caps
    growth at 1.5x past 2M nodes to halve LOH over-allocation slack, `WithHidden` clones compact arrays directly, and
    `NameSearch.PathMemo` allocates `byte[DirCount]` instead of `byte[Count]` (8x–100x smaller).
- **Compact `MftState` (`Core\Scanning\NtfsMftScanner.cs`, `NtfsMftScanner.Refresh.cs`, `Core\ScanCache.Mft.cs`):**
  - Replaces `MftState.Parent` (`int[Records]`, ~27 MB on 6.86M records) with sparse sorted diffs (`ParentDiffRec` /
    `ParentDiffVal`) merged in O(E + C) against `FileTree.Parent`, and stores `DirSize`/`DirAlloc` in `CompactLongs`
    (~33 MB saved on 6.86M records, ~44% smaller `MftState`).
- **Compact cache format and bounded streaming (`Core\ScanCache.cs`, `Core\ScanCache.Mft.cs`):**
  - `SCCACHE8` and `SCMFT2` serialize compact arrays and dense directory arrays directly so reopening allocates no
    sparse temporary arrays, while `Load` and `LoadDriveBaseline` remain 100% backward-compatible with legacy
    `SCCACHE6`/`SCCACHE7` and `SCMFT1` files (transparently upgrading them in the background).
  - `BlockSet.WriteAll` compresses and flushes in 64-block waves reusing `MemoryStream` buffers across waves (~20 MB
    peak instead of scaling with drive size), and `BlockSet.ReadCore` applies backpressure at 32 queued blocks while
    pooling large LOH read slabs once streaming unpackers start on large caches (>= 48 blocks).
- **UI and scratch buffer retention (`UI\Controls\TreemapChart.cs`, `UI\MainWindow.LastScan.cs`, `Core\FileTags.cs`,
  `Core\Recover\FoundMeta.cs`):**
  - `TreemapChart._rects` starts empty instead of pre-allocating 8,192 `Rc` structs (0.9 MB saved whenever Treemap is
    unopened) and releases its offscreen swap bitmap `_spare` when hidden while keeping `_bmp` for 3 ms revisits.
  - `MainWindow._savedTree` uses `WeakReference<FileTree>` and `RememberScan` clears its captured tree reference once
    saved so completed save tasks cannot pin replaced scans; `FileTags` and `FoundMeta` share one per-thread 64 KB
    head/tail buffer pair instead of two.

Measured on 9 December 2026 in alternating baseline/revised pairs on the same 32-thread Windows 11 desktop (build 26300,
64-bit, non-administrator), with `--fixtures` (`ALL FIXTURE TESTS PASSED`), `--test-tree C:\Windows` (263,733 entries,
263,733 reachable -> `PASS`), `--free-space-trial docs` (20 of 20 PNGs, 100%), `--tray-test` (`TRAY TEST PASSED`, no
retained scan or >= 1 MB arrays after close), and legacy `SCCACHE7` -> `SCCACHE8` reopen verified:

| Workload (alternating A/B, identical data) | Before | After | Change |
|---|---:|---:|---:|
| `--reopen-test --memory` (`C:\Windows`, 263,733 entries): live managed after full GC | 40.0, 40.0 MB | 30.4, 30.4 MB | -9.6 MB (-24.0%) |
| `--reopen-test --memory`: managed heap before full GC (after WarmUp) | 50.5, 50.6 MB | 41.2, 43.3 MB | -8.3 MB (-16.4%) |
| `--reopen-test --memory`: private working set after full GC | 95.4, 96.3 MB | 87.6, 87.8 MB | -8.2 MB (-8.5%) |
| `--reopen-test --memory`: private working set before full GC | 107.1, 110.3 MB | 98.6, 100.6 MB | -9.1 MB (-8.4%) |
| `--reopen-test --memory`: arrays >= 256 KB (excl. 9.1 MB `Names`) | 28.6 MB (19.5 MB) | 20.0 MB (10.9 MB) | -8.6 MB (-44.1% fixed arrays) |
| `--reopen-test --memory`: startup managed / private at first draw | 38.4–44.7 / 147.6–153.2 MB | 34.3–34.8 / 137.9–140.7 MB | -7.0 / -11.1 MB |
| `--reopen-test --memory`: page drawn and idle | 473, 484 ms | 470, 473 ms | -7 ms |
| `--bench C:\Windows --method enum` (Run 2 warm): managed / private | 33 / 72 MB | 24 / 64 MB | -27.3% managed, -8 MB private |
| `--bench C:\Windows --method enum` (Run 2 warm): scan / build time | 527–565 ms (build 4–5 ms) | 544–547 ms (build 5 ms) | identical |
| `--bench-cache C:\Windows`: saved `.scan` file / Save / Load | 5.51–5.52 MB / 40–48 ms / 16 ms | 5.29 MB / 45–46 ms / 24–25 ms | -4.2% file size, 0 diffs |
| `--bench-search --names 3000000` (3M entries): Peak Commit / 3M fixed arrays | 635.5–637.5 MB / 210.0 MB | 595.8–599.7 MB / 94.5 MB | -39 MB peak, -115.5 MB (-55%) tree |
| `--bench-search --names 3000000`: words, `path:`, regex, Largest files | 0.6–27.8 ms | 0.6–27.5 ms | within +/-1 ms (regex faster) |
| `--bench-mft` (2M records, 1.91 GB synthetic 335-TiB MFT): Peak WS / Commit | 2,354 / 2,396 MB | 2,331 / 2,368 MB | -23 MB WS, -28 MB Commit |
| `--bench-mft`: warm fastest run (`links checks` / `order` / `sort`) | 133–135 ms (0–1 / 4 / 2–3 ms) | 148–152 ms (1 / 5 / 2 ms) | +15 ms on 335-TiB overflow totals |
| `--bench-fat` (320k entries, 252 GB): Peak WS / Commit | 519.3 / 516.4 MB | 493.2 / 490.9 MB | -26.1 MB WS, -25.5 MB Commit |
| `--bench-fat`: exFAT SSD tree build / FAT32 SSD scan | 4.1 ms / 115.3 ms | 3.8 ms / 101.8 ms | faster, identical digests |
| `--chart-times` (`C:\Windows`, 13 charts): Treemap / Sunburst / Timeline revisit | 3 / 5 / 4 ms | 3 / 3 / 2 ms | identical / faster |
| Release binary (`SpaceTide.exe`) | 2,502,656 bytes | 2,538,496 bytes | +35,840 bytes (+1.4%) |

### Engine-wide read, search, hashing, cleanup, permissions and organize pass

On 9 December 2026 the saved baseline developer build and the revised developer build ran in alternating
order on identical data on a 32-thread Windows 11 desktop (build 26300, 64-bit, non-administrator). Every
test verified exact counts, digests or byte-for-byte output alongside `--fixtures` (`ALL FIXTURE TESTS PASSED`),
`--test-tree C:\Windows` (263,733 entries, 263,733 reachable) and `--free-space-trial docs` (20 of 20 PNGs,
including 3 of 3 split around clusters and 3 of 3 split around another file).

| Benchmark and workload | Baseline | Revised |
|---|---:|---:|
| Search (`--bench-search`, 3M names): `report final` | 3.3 ms | 2.1–2.2 ms |
| Search: `e`, by name / `report`, by name | 18.6–21.3 / 7.2–7.5 ms | 14.4–15.4 / 5.1–5.3 ms |
| Search: `path:holiday` / `"Store 39\"` / `"Store 39\*.mp4"` | 8.2–8.8 / 6.5–7.3 / 4.2 ms | 4.7–5.4 / 3.6–3.7 / 2.0 ms |
| Search regex (first query): `^img_\d+_\d+\.(jpe?g\|heic)$` | 59.6–65.4 ms | 13.7–16.0 ms |
| Search regex (first query): `^[a-z]+_\d+\.(dll\|exe)$` | 70.6–74.6 ms | 7.7–7.8 ms |
| Search regex (first query): `\d{4}-\d{2}` | 146.0–152.8 ms | 9.6–10.2 ms |
| Search regex (repeat queries, all 5 patterns) | 1.2–6.2 ms | 0.0 ms |
| Largest files (`--bench-search`, 3M names): `"report"` | 14.8–15.8 ms | 12.1–12.2 ms |
| Free-space recovery (`--bench-free-space`, 10.0 GB, 65,784 holes) | 0.20–0.22 s (47–51 GB/s) | 0.10–0.11 s (93–105.6 GB/s) |
| Duplicates (`--bench-dupes System32`, 119 sets, warm): `xxHash64` alone | 4.0 GB/s | 26.2–26.3 GB/s |
| Duplicates: total / start-and-end (4,169 files) / full (202 files, 522 MB) | 140–170 / 60–80 / 60 ms | 90–110 / 40–60 / 30 ms |
| Permissions (`--bench-permissions System32`, 21,627 items): run 1 / warm | 176.8–182.6 / 161.5–173.1 ms | 100.9–101.4 / 85.7–92.9 ms |
| Cleanup (`--bench-cleanup --repeat 2`, 2,907,231 files): all 23 items | 3,887–3,968 ms | 2,683–2,730 ms |
| Cleanup: account Temp (2,736,408 files) / npm cache (142,589 files) | 3,537.5–3,567.0 / 306.6–327.4 ms | 2,256.3–2,272.9 / 237.7–242.2 ms |
| Organize (`--bench-organize`, 20k files, 20 folders): by kind / year-month | 187.2–205.3 / 200.0–241.0 ms | 46.7–51.0 / 67.0–67.9 ms |
| Organize: keeping folders / all into one (clashes) / refresh metadata | 234.2–240.9 / 598.4–599.0 / 171.5–171.6 ms | 55.4–62.2 / 68.1–68.7 / 12.2–12.4 ms |
| File Explorer sort (`--bench-rename`, all cores): 100k / 500k names | 18.2–19.9 / 109.1–111.0 ms | 7.0–8.2 / 39.1–43.6 ms |
| Rename planning (`--bench-rename`, 500k names): `pattern, date, new name` | 236.9–252.2 ms (157–158 GCs) | 176.1–191.3 ms (83 GCs) |
| FAT Fast scan (`--bench-fat`, 320k entries): exFAT SSD / FAT32 SSD | 112.6–116.3 / 119.1–122.4 ms | 94.8–96.4 / 107.5–110.9 ms |
| MFT Fast scan (`--bench-mft`, 2M records, 1.91 GB): fastest warm run | 136 ms (19.1–19.3 GB/s) | 131–135 ms (19.3–19.7 GB/s) |
| Standard scan (`--bench C:\Windows --method enum --repeat 2`): run 1 / run 2 | 603 / 520 ms (8,376+ path opens) | 591 / 504 ms (0 path opens, -29% user CPU) |
| Saved scan reopen (`--reopen-test`, `C:\Windows`, separate `start.jit`): idle | 468–483 ms (med 475, 48 MB) | 463–472 ms (med 467, 38.5–45.2 MB) |

What moved each group:

- **Search (`Core/FastRegex.cs`, `NameSearch*.cs`, `FileTypes.cs`).** An ASCII bytecode regex engine runs directly
  over `byte[] Names` with exact leftmost-first position and length parity to .NET `Regex`, using suffix,
  suffix-alternation, literal-prefix and fixed-offset byte prefilters before falling back to .NET for non-ASCII,
  line feeds or backreferences. Lazy per-worker `OwnRegex`, 256-entry case-folded Horspool shift tables, inline
  single-byte name cutoffs, zero-allocation folder-path memoization for `path:` filters, and a `FileTree.AllReachable`
  fast path cut both plain and filtered searches. On the very first regex query (`\.mp4$`), cold JIT compilation of
  `FastRegex` kept first-query time at 17.8–19.5 ms vs. 17.6–18.0 ms; `(.)\1\1` (handled by `RepeatedCapture`) ran
  in 11.5–11.6 ms vs. 9.8–10.4 ms.
- **Duplicates (`XxHash64.cs`, `DuplicateFinder*.cs`).** Unrolled 64-byte four-lane `XxHash64` with inlined rounds,
  a zero-allocation pointer `Hash`, reused per-reader hashers, and direct `NtOpenFile` + `NtReadFile` (seeking and
  reading in one call via `ByteOffset`, plus a one-read `size + 1` full-file fast path) cut total warm search time
  nearly in half and raised single-thread hashing from 4.0 to 26.3 GB/s.
- **NTFS permissions (`FilePermissions.cs`, `PermissionReport.cs`).** Direct `NtOpenFile` + `NtQuerySecurityObject`
  without `SYNCHRONIZE`, parent-relative opens for sibling batches (`>= 6` siblings), one volume `PersistentAcls`
  check per root (still verified on reparse points), 64-bit `XxHash64` + `ulong*` descriptor matching, per-worker
  MRU caches, and capping local-volume readers at four threads (network shares and sets keep 16) cut NTFS `$Secure`
  and namespace lock contention nearly in half.
- **Cleanup (`CleanupRunner*.cs`).** Zero-allocation `MeasureTree` over `NtQueryDirectoryFile` (`FileDirectoryInformation`,
  256 KB per-worker buffer), zero filename allocations when matching all files, iterative pointer globbing, parent-relative
  opens with batched sibling slices, and a shared per-drive helper-thread budget (`DriveBudget`) stopped 23 concurrent
  items from oversubscribing NTFS opens.
- **Organize and File Explorer sort (`Organizer.cs`).** Adding `[SuppressUnmanagedCodeSecurity]` to the nested
  `Organizer.LogicalComparer` class (the earlier single-threaded check below saw no difference, but under `ParallelSort`
  on 32 threads CLR security-demand contention cost over 60% of the time) cut 500k-name parallel sorts from 110 to
  39–44 ms. Lazy directory snapshots, batched `FolderListing.List` refreshes, pre-compiled destination templates, fast
  date formatting and zero-allocation reserved-name checks made Organize plans 3.3–8.7× faster and refreshes 14× faster.
- **Free-space recovery (`FreeSpace.cs`, `FileChecks.cs`).** Scanning cluster headers inside reader threads while
  buffers are cache-hot, lock-free 4-state stretch transitions, lazy checker allocation, a 64-bit spin-sleep `Handout<T>`
  eliminating ~65,000 kernel semaphore releases, and pointer-based `Crc` doubled in-memory throughput to over 100 GB/s.
- **Scanners, snapshots, cache, startup and charts (`DirectoryScanner.cs`, `NtfsMftScanner*.cs`, `Fat*.cs`,
  `FileTree*.cs`, `ScanCache.cs`, `Snapshots*.cs`, `FileTags.cs`, `FoundMeta.cs`, `App.xaml.cs`, `MainWindow*.cs`,
  `TreemapChart.Paint.cs`).** Retaining up to 16 wide-parent handles eliminated all 8,376+ full-path opens on
  `C:\Windows` and cut user-mode CPU by 29%. `ScanCache` streams parallel block decompression once a cache reaches
  48 blocks while keeping small caches neutral (`C:\Windows` load 14–15 ms vs. 15 ms, save 44–49 vs. 43–44 ms).
  `StartupPreload` begins loading the saved scan before theme and window construction so larger caches overlap window
  creation, while skipping unused `HomeView` construction and moving `ShellIntegration.RepairIfMoved` and
  `AppListWatcher` setup off the UI thread. `FileTags` direct `NtOpenFile` + `NtReadFile` with reusable per-thread
  buffers and 4 KB initial JPEG header reads avoids ~1.3 GB of temporary allocations across 20,000 photos; on 20,000
  cached photos in one folder, wall time remains NTFS single-folder open-lock bound (173.8–194.3 ms baseline vs.
  185.6–192.0 ms revised). On `C:\Windows` (`--chart-times`, starting on Sunburst), Treemap first draw measured 35 ms
  before and 34–35 ms after (revisit 2 ms vs. 2–3 ms), with all 13 charts matching baseline.

### Recover notice alignment

The Recover notice centers its icon alongside the message and the administrator button. In a rendered
administrator banner, the gap between the icon and message centers fell from 5.5 to 0.5 device-independent
pixels at 100% scale and from 8.4 to 0.4 with wrapped text at 125% scale.

Seven alternating developer renders per build used the same SSD demo at 1500 × 882 with `--delay 100`.
Median times including startup and writing the PNG were 1,119 ms before (1,109–1,125 ms) and 1,121 ms
after (1,103–1,136 ms).

### Delete, Rename and Duplicates layouts

The Delete page tracks the shell result of each item separately. A sharing violation leaves its row for
another attempt. If a last-moment identity or contents check refuses a path and interrupts a Recycle Bin
batch, only the unattempted paths go back to Windows. Stop and user cancellation end the batch. The
page check locks the middle of three files, confirms the other two leave the list with both deletion
methods, then restores the recycled test files. Separate checks refuse a changed item, stop during
verification, and hold a duplicate open while a verified copy from a different group goes to the bin.

This earlier layout put the action cards above the lists and result counts in the list cards' footers.
Seven alternating developer renders per build used the same demo scan and generated files at 1308 × 900.
Median times include startup, the 250 ms render delay and writing the PNG.

| Pane | Before | After |
|---|---:|---:|
| Delete with 12 queued files | 919 ms | 919 ms |
| Rename with 24 preview rows | 933 ms | 934 ms |
| Duplicates with one matching pair | 976 ms | 973 ms |

The action bars now sit below their result lists. Search reserves the bar's height and lays out the buttons when there
is a selection. Actions for the whole search are available from All matches in the footer. With the same demo scan,
`--typing-times` for `mp4` measured 32.3 and 46.6 ms before, and 31.0 and 40.7 ms after, from the last key to laid-out
results. These are per-run medians of rounds 2–8 with two runs of each build in reversed order.

On one million generated names, `--bench-search` returned 22,412 `*.mp4` matches in all four runs. It measured
0.7–0.8 ms before and 0.8–1.0 ms after. Collecting the 1,000 largest files took 7.0–7.5 ms before and 6.9–7.2 ms after.

Duplicates stores checkbox marks on each copy, so moving the row highlight or sorting leaves the checked batch in place.
With 128 generated files in 64 duplicate sets, six alternating developer renders per build at 1500 × 882 took a median
of 915 ms before and after restoring the checkboxes. The ranges were 905–962 ms before and 903–946 ms after, including
startup, finding the duplicates, the 100 ms render delay and writing the PNG. `--bench-dupes` reported 64 sets and a
30 ms search on the same fixture in both builds.

The finder in Delete and Rename keeps picks across pages and locations and skips paths already in the list.
Until 12 December 2026 Rename showed **Add as…** beside the kind of a selected, focused or hovered folder or
drive; the choice under **Items to add** replaced that menu, and the figures here that name it were taken with
it. Drives and protected folders can supply contents but not their own names. When expanding a selection, the finder checks
folder names and scan flags against the same restrictions used for the shield. It still visits eligible children
of protected folders and never follows junctions. The first batch checks folder IDs in parallel for 256 or more
folders and keeps file IDs without building their paths. Rename still checks the disk before planning.

On a generated drive with 100,000 files, 2,000 ordinary folders and two protected folders, expanding all files
and folders took 1.225 ms before and 1.720 ms after, returning 102,002 and 102,000 items respectively. Selecting
only direct folders took 0.024 and 0.201 ms. Selecting all files took 1.229 and 1.177 ms. These are medians of
five alternating developer runs per build, each taking the median of 17 warm selections with an empty preview
and no installed app entries. The timings exclude scanning, drawing and disk verification. In a separate
`--bench-rename` run per build, listing, planning and renaming 2,000 generated files in 20 folders took
127 ms before and 125 ms after. Both builds restored all 2,000 names.

Rename's inline rules keep the full Name and New name preview
visible. The scrollable rule list has a height limit and its toolbar sits above it. Duplicates uses column headers to
sort groups by name, last change, copy count or reclaimable space.

Clicking the same Add as button again dismisses its open menu. WPF routes the dismissing mouse press to the button
after closing the menu, so the finder consumes that press when it returns to the same button. On the same 12
generated folders, three alternating developer runs per build timed opening the menu and waiting for layout to
settle. The median of the three run medians (20 warm opens each) was 8.59 ms before and 8.28 ms after.

The finder defaults to 100 results per page.
Five alternating developer runs per build used the same 601 generated results, each rebuilding the first page
100 times after warm-up. Median time to build and bind one page fell from 0.060 ms for 250 rows to 0.045 ms
for 100 rows. This measures page preparation, before drawing or scanning.

The size filter uses a single picker button and opens the custom editor separately. In five alternating developer
runs per build at the same finder size, the top of the results moved down 35 device-independent pixels for a
custom minimum and 70 for a custom range before the change. Afterward it stayed in place for either choice.
The median layout time for one switch from Any size to Between and back fell from 0.97 ms to 0.56 ms. The runs
used an unloaded finder and measured setting the filter and laying out its controls, before drawing or scanning.

In the finder, files and folders share a 32-DIP row that has room for a status note. Before the change, ordinary
files took 20 DIPs, folders with an Add as button took 31, and rows with notes took 34. Five alternating developer
runs per build rebuilt and laid out the same six mixed rows 40 times each. The median time per page was 5.88 ms
before and 5.45 ms after, before drawing or scanning.

Modal dialogs draw the backdrop and the card in the same window. The backdrop tracks the owning window in screen
coordinates, and its click dismisses the dialog through the normal close path. In five alternating developer runs
per build, the scan location chooser opened over an offscreen 1308 × 900 owner with three generated drive entries.
The median time from showing the chooser to completing its first layout was 12.1 ms before and 16.0 ms with the
backdrop. Each run timed 12 opens after warm-up. Drive discovery and screen capture were outside the measurement.

Seven more alternating developer renders at that size used the same demo scan and generated data, with a
150 ms delay. The median total time including startup and writing the PNG was 1,061 ms before and 1,074 ms
after for Delete and 1,076 ms before and 1,077 ms after for Rename.

After these finder and toolbar changes, three alternating offscreen renders per build at 1308 × 900 used the same
demo scan, generated inputs and a 150 ms delay. These are wall-clock times including launch and writing the PNG.

| Pane | Before | After |
|---|---:|---:|
| Delete | 885 ms | 890 ms |
| Rename with 24 files | 918 ms | 916 ms |
| Duplicates with one matching pair | 958 ms | 975 ms |

### Chart preset deletion

Seven alternating developer runs per build opened Charts settings with
`--offscreen --no-elevate --demo --view settings --section charts --size 1500x882 --delay 100 --render`.
Including startup and writing the PNG, the median was 900 ms before (854–911 ms) and 889 ms after
(881–901 ms) on the same 296,109-file demo. Deleting a preset checks each chart's current selection
and refreshes the charts that used it.

### Largest Files filters

Largest Files stores the selected kinds in a bit mask and classifies each candidate file once. The last-modified
filter compares each timestamp against the selected range before checking the file kind.

Three alternating developer runs per build of `--bench-search` used the same three million generated names.
Each run reports the best of five timings. The table gives the medians in milliseconds, with the same match counts
before and after for every comparable case.

| Largest Files case | Before | After |
|---|---:|---:|
| Whole scan | 7.4 | 6.5 |
| Videos | 13.4 | 11.2 |
| Older than 30 days | 5.6 | 5.7 |
| Names containing `report` | 11.8 | 13.0 |
| Date fragment in the name (regex) | 6.1 | 6.6 |
| Largest folder | 4.7 | 5.2 |

The new combined filter for videos or images changed in the last 30 days found 57,300 files in a median of 3.3 ms.

### Changes and scan history

Changes waits until Scan history opens to lay out the calendar and its scan rows. Seven alternating
developer runs per build of `--offscreen --no-elevate --demo --view changes --action oldest --size 1500x882 --delay 100 --render`
used the same sample history. Median time including startup and writing the PNG was 811 ms before and
818 ms after. The runs ranged from 787 to 865 ms before and 794 to 872 ms after.

Moving the date controls next to the scan-history summary and limiting pointer picks to the area around
each scan dot gave 846 ms before and 838 ms after in a new set of seven alternating runs with the same
command and sample for both builds. Hit testing searches by position along the time axis before checking
the distance to nearby dots.

Day uses the current scan's calendar date and caches the clock labels across redraws. Seven alternating
developer runs per build timed 250 draws after 25 warm-up draws at 1,200 × 200. Each build used the same
generated scans. The median time per draw was 0.307 ms before and 0.112 ms after with one scan on that date
and five earlier scans. With 2,000 scans on the same date it was 0.477 ms before and 0.284 ms after.

### Action button layout

The Overview Explore button uses the shared primary button padding. At 125% scale the button went
from 101 × 38 pixels to 86 × 35, with 11 pixels above the label instead of 14 and 9 below. Seven
alternating developer runs per build of `--offscreen --no-elevate --demo --view home --size 1040x640 --theme light --scale 1.25 --render`
took a median 2,526 ms before and 2,492 ms after, including startup and writing the image.

### Close button hover

The main window's square top-right corner meets the hover highlight of its Close button. Dark and light
renders at 100% and 125% scale confirmed the highlight reaches the corner and the other corners stay rounded.

Five alternating developer runs per build timed 1,000 off-screen draws of the hovered button after 100
warm-up draws. The median per draw was 16.0 µs before and 18.5 µs after. Seven alternating runs per build
of `--demo --view home --size 1440x900 --theme dark --scale 1 --render` took a median of 2,186 ms before
and 2,302 ms after, including startup and PNG output. The runs ranged from 2,142 to 3,013 ms before and
2,171 to 2,531 ms after.

### Chart fullscreen

Fullscreen removes the native Windows caption and resize border. Leaving fullscreen restores the original
frame and window placement. The cover test checks the native style and pointer hit tests at the top edge
and corner, entering from both normal and maximized windows.

Three alternating `--render --demo --chart-times` runs per developer build used the same 296,109-file
demo at 1500 × 882. The median total for the 13 charts' first draws was 255 ms before the change and
181 ms after. Repeat draws took 82 ms before and 46 ms after.

### Sunburst labels and chart legends

Sunburst allocates space only to rings that contain slices. Labels can use every ring. Narrow slices
can carry text near the outside of the ring where there is enough room. The footer measures the
legend entries against the chart width and puts entries beyond two complete rows in **More**.

Two paired developer runs per build of `--render --demo --chart-times --size 1500x882` used the same
296,109-file demo. The figures are milliseconds from switching to Sunburst until the window was idle.

| Folder | First draw before | First draw after | Repeat before | Repeat after |
|---|---:|---:|---:|---:|
| Demo drive root | 3–4 | 4 | 3–4 | 4 |
| Wallpapers (240 files) | 5 | 5 | 4–5 | 4–5 |

### Sunburst Folders view

The Folders view keeps nested files in their parent totals and puts files directly in the current folder
in one slice. Branches without any subfolders need no deeper rings.

Four alternating developer runs per build used the same 296,109-file demo at 1500 × 882. A local
`--chart-times` probe timed switching from Treemap to Sunburst in Folders mode through the next idle
pass. Each run measured the first draw and 40 repeat draws after eight warm-ups. Repeat figures are
the medians of the per-run medians. Times are in milliseconds.

| Folder | First draw before | First draw after | Repeat before | Repeat after |
|---|---:|---:|---:|---:|
| Demo drive root | 19.3 | 20.2 | 3.0 | 3.0 |
| Videos (230 files) | 17.9 | 14.0 | 3.9 | 1.6 |

### Opening SpaceTide again

One desktop instance handles window and tray launches per user in each Windows session. A second launch asks
the first to show its window or scan the folder selected in Explorer. Command-line jobs and the journal
follower can still run while the window is open.

With tray mode off, eight warm runs per developer build, alternating on the same settings, took a median
278 ms from launch to the first visible window before the change and 275 ms after. Launching again previously
took 279 ms to open another window. The second process now exits after handing off in 64 ms.

### Opening a drive or folder directly in 1.3.2

Opening a path goes straight to Explore. Overview discovers drives on its first activation and a completed
scan refreshes it only if it already exists. The first frame uses WPF software rendering. The first idle
dispatcher callback restores the previous rendering mode for browsing. This keeps graphics driver startup
out of the first layout, including the Free edition's welcome window.

With at least four logical processors, the UI thread initializes the classes used by Explore before up to
four workers compile their instance methods. This also works before a first launch has written a JIT profile.
The general idle compiler still uses short slices on the window thread. After about 16 ms of work it now
leaves a gap in the queue. A continuous chain of idle callbacks could delay Windows accessibility requests
until every method was ready, even when the file count had already been drawn.

Four runs per developer build, reversing order each pair, used the same 250,000 files in 5,100 folders
on NTFS as a standard user. The median from scan request to painted results in `--scan-test` fell from
455 to 216.5 ms. The engine portion measured 87 and 79.5 ms. The file scanner itself is unchanged.
Each `--bench-cache` comparison matched all 255,101 entries and names. Reopening that saved tree with
`--reopen-test --memory` took a median 368.5 and 331 ms to ready results. After a full collection,
both builds measured 80.5 MiB of private working set and 18.7 MiB of live managed memory. These are
developer measurements, separate from launching the signed applications and reading their windows.

### Memory during an NTFS scan in 1.3.2

The quicker startup also let an automatic live preview start shortly before the final NTFS tree was
ready. One trace showed a copy of more than nine million record slots at 95% read. The copy alone
took longer than the rest of the read. After the first preview, a single drive with a measured read
rate can now defer a repeat preview for at most one 900 ms interval if the read is likely to finish
in that time. Pause, a newly ready location and explicitly browsing a folder bypass that deferral.

Three paired developer runs of `--scan-test` on the same live system drive (about five million files),
reversing order each pair, compared the startup changes alone against the same build with this change.
Median peak process working set fell from 1,450.1 to 1,073.2 MiB. Median peak private commit fell from
1,262.8 to 724.7 MiB. The engine took 1,550 and 1,494 ms respectively, with results painted at 1,677
and 1,637 ms. Peak memory during indexing includes temporary buffers and is distinct from idle memory.

In a separate check of signed SpaceTide Free 1.3.1 and 1.3.2, each version ran three times per
workload, with the order reversed each pair. We read the Windows process memory counters eight
seconds after launch so both versions had the same time to finish their background work.
The figures below are medians in MiB. Working set includes shared and file-backed pages. Windows
can reclaim them, so a single working set reading does not describe the size of the index.

| Workload | Version | Peak working set | Working set at 8 s | Peak private commit | Private commit at 8 s |
| --- | --- | ---: | ---: | ---: | ---: |
| System drive, about five million files | 1.3.1 | 1,171.0 | 45.5 | 865.2 | 154.7 |
| System drive, about five million files | 1.3.2 | 1,107.0 | 52.0 | 757.2 | 166.1 |
| Folder, 250,000 files | 1.3.1 | 172.6 | 55.3 | 183.6 | 159.7 |
| Folder, 250,000 files | 1.3.2 | 168.0 | 56.4 | 157.4 | 150.5 |

Both peaks fell. At eight seconds the working set increased by 6.5 MiB on the drive and 1.1 MiB on
the folder. Private commit at that point increased by 11.4 MiB on the drive and fell by 9.2 MiB on
the folder.

### Faster scans and lower memory in 1.3.3

The NTFS allocation map for the file table can live in several records. SpaceTide reads the
pieces in logical order, checks their ownership, bounds and continuity and falls back to the
full table if the map is incomplete. On the test system drive, that reduced index reads from
8.96 to 5.87 GiB. The drive still held about five million files.

For a large table on an SSD, the builder keeps several columns in temporary file mappings.
The final tree takes ownership of unchanged columns. As readers, the refresh index and the
cache writer finish each range they let Windows reclaim its pages. The names table skips
empty slots and gives them the same zero offset. On a large scan, history finishes before
the cache builds its name table. These changes reduce private allocations and avoid keeping
two copies of large columns resident. Mapped pages can remain in the Windows file cache.

A single path opened from Explorer can start scanning while WPF builds the window. A folder
that finishes in that interval goes straight to its final tree. SpaceTide releases cold pages
between enumeration and rendering, restores graphics acceleration on input or after startup,
and reclaims idle compiler memory after the final warm-up slice. A working set can grow again
as the user browses. Returning pages to Windows does not free an equal amount of private commit.

On 15 December 2026 we alternated the 1.3.2 and 1.3.3 developer builds on Windows 11 Pro,
a Ryzen 9 9950X3D and two NTFS SSDs. The drive test used a Crucial T705 with administrator
rights, a new data directory per launch and `--scan-test`. The developer hook times the
scan and paint within the app. See [desktop scan times](benchmarks.md#desktop-scan-times)
for separate measurements of the signed products from process launch.

| Median of three runs per build | 1.3.2 | 1.3.3 |
| --- | ---: | ---: |
| Drive scan engine | 1,509 ms | 1,122 ms |
| Drive results painted | 1,648 ms | 1,266 ms |
| Peak working set | 1,076.5 MiB | 394.5 MiB |
| Peak private commit | 724.9 MiB | 262.9 MiB |
| Saved 250,000-file folder ready | 376 ms | 362 ms |
| Search for `*.mp4` in 3 million names | 2.2 ms | 1.7 ms |
| Plan 500,000 conflicting names | 125.7 ms | 71.5 ms |
| Copy and verify 6,000 files | 14,539 files/s | 14,897 files/s |

The folder and file tools used a Samsung 990 PRO. The search times are the medians of three
best-of-five tests, each finding 67,617 files. A literal wildcard suffix can compare from the
end of a one-byte name. Other patterns keep the general matcher. Rename creates a numbered
name in one string and avoids copying an extension already in the requested case. The planning
test uses 50 folders and measures conflict resolution before any disk changes. The copy test
used 60 folders of 4 KiB files, warm source data, read-back verification and an independent
check of every output. On many-core PCs verified copies to NVMe can keep up to 24 files in
flight instead of 16. The copy difference is small and the runs overlap.

In a second set of three runs with 1.3.3, listing, planning and renaming 20,000 files
in 20 folders took 1.017, 1.015, 1.033 s. Undo restored every original. On the same SSD,
copying and verifying 10,000 files of 16 KiB took 0.67, 0.73, 0.66 s. With 20,000 files of
50 bytes the medians were 0.94 s for SpaceTide with verification, 1.59 s for Robocopy
and 20.23 s for Explorer. All nine output trees passed separate byte checks.
The [README](../README.md#copy-speed) lists those runs. A generated two-million-record
index took 346, 349, 348 ms (medians of three unbuffered reads per group after warm-up).
The query “report final” found 1,764 names in 2.2, 2.3, 2.8 ms (best of five per group).

For the signed Free build, the [four-app tests](benchmarks.md#process-memory) recorded
a median peak working set of 394.9 MiB on the drive and 120.5 MiB on the folder. These
peaks include five seconds after results. The older eight-second measurements below the
1.3.2 heading used a different observation window. The folder still used more private
commit than its peers. The published data includes both measures.

### Compiling ahead while idle

A page, chart or tool used for the first time waited while .NET compiled its code, about half of what its first
opening cost. A moment (250 ms) after the first page is drawn, SpaceTide now compiles its own code ahead while the
window has nothing else to do (`WarmUp`). The list of methods is made on another thread; they are compiled on the
window's thread, where a type's statics may make WPF objects, 4 ms at a time at `DispatcherPriority.ApplicationIdle`,
so a key or a click waits for one slice at most. Nothing is run, only compiled. The start's own record of what to
compile ahead (`ProfileOptimization`, start.jit) is ended first, so the next start compiles no more than before.

Six alternating `--reopen-test` runs per developer build, reopening a saved scan of C:\Windows, took a median 246 ms
before and 241 ms after until the window was there, 355 and 348 ms until the first frame, and 407 and 400 ms until
the page was drawn and idle: the start is unchanged. Then 8,315 methods were compiled in about 1.75 s of the window's
time, spread over its idle time. The longest slice took 33 to 39 ms, for a method of the developer copy's own tests;
the program's own took 12 ms at most.

Five `--render-all` runs per build on C:\Windows (`--warm-up` lets the work be done first, as a user who does not
click at once gets it), the median first opening of each page:

| Page | Before | After |
|---|---:|---:|
| Explore | 180 ms | 133 ms |
| Rename | 43 ms | 26 ms |
| Apps & games | 90 ms | 58 ms |
| Changes | 86 ms | 42 ms |
| Drive health | 135 ms | 97 ms |
| Settings | 90 ms | 64 ms |
| Cleanup | 197 ms | 167 ms |
| All thirteen pages, added up | 1,043 ms | 796 ms |

Duplicates and About, which open in a few dozen milliseconds, took 21 and 32 ms after against 15 and 29 ms before.

The compiled code stays in memory: three alternating runs of the developer copy (which compiles its tests too)
reopening the same scan, 4 s after the warm-up ended, held 173 MB of private bytes against 163 MB without it, and a
working set of 179 MB against 160 MB.

A new page fades in over 80 ms instead of 160 ms. It could be read and used at once before as well; the fade only
softens the change, and now ends sooner.

### Version 1.1.0 release measurements

On a 32-thread Windows 11 PC, the previous GitHub build and the release candidate ran in alternating order
on the same data. An ordinary scan of the Windows component store found 143,065 files and 60,800 folders
in both builds with identical logical and allocated byte totals. Median elapsed time across eight runs
was 595 ms before and 512 ms after. The in-memory Fast scan benchmark on one million generated NTFS records
took 84.5 ms before and 73.5 ms after (ten warm runs per build).

In a separate paired comparison on three million generated names, a broad search ordered by folder used a
bitmap for folder IDs already past the first page’s cutoff. The search for `e` returned 2,004,998 matches
in both builds. The two process results went from 33.1 and 33.7 ms to 28.0 and 32.2 ms. A narrower search
for `report` kept its sparse set and returned 92,066 matches, taking 16.4–17.2 ms before and 16.4–17.4 ms
after. Each process reports the best of five runs, with the two builds run in reverse order for the second pair.

### Checks for damaged drives and unusual names

A pass over the code after 1.1.0 added bounds checks where a Fast scan reads NTFS records and FAT name entries,
a stop check every 1,024 names in a regular-expression search, and a second, small table in `Core\FileTypes.cs`
for extensions longer than nine characters, asked only for a name with no dot among its last ten characters. The developer
copies before and after ran in alternating order on the same data, two processes per build:

| | Before | After |
|---|---|---|
| `--bench-mft`, 2 million records, first scan | 144 and 143 ms | 146 and 130 ms |
| `--bench-fat`, exFAT as an SSD | 112.9 and 117.7 ms | 115.9 and 112.7 ms |
| `--bench-fat`, exFAT as a spinning drive | 145.3 and 152.4 ms | 148.3 and 148.9 ms |
| `--bench-search`, `/\.mp4$/` | 16.9 and 16.4 ms | 18.1 and 16.8 ms |

Both builds found the same 1,726,742 files and 278,547 folders in the NTFS index and the same number of matches
in every search; the word and wildcard searches were equal within the spread between two runs of one build.

The name cloud remembers the smallest box that found no place along the spiral, and a box no smaller is not
tried: it could not have fitted either, so the picture is the same. On `C:\Windows\System32`
(`--render <file> --scan <folder> --chart cloud --chart-times --offscreen`), the first drawing and the one after
it took 966 and 938 ms, then 987 and 897 ms before, and 943 and 853 ms, then 879 and 821 ms after.

A second pass bounded the lists inside rarer kinds of files that Recover reads. Each limit is one no real file of the
kind comes near:

- a cabinet's blocks never share bytes, so blocks adding up to more than the cabinet is long are a damaged list
  (`FileChecks.Cab`);
- a font's tables never overlap (a collection shares whole tables, which are counted once): tables adding up to more
  than the file stop the adding up, and the font is called complete by its structure, not by every byte;
- all the lists of a TIFF together name at most 16 million places and lengths (a picture of 100,000 by 100,000 dots
  in tiles names 300,000), and at most 4,096 further lists wait to be read (`FileChecks.Tiff`, `FreeSpace.Ends.Tiff`);
- the parts of a HEIC or AVIF picture of no width are gone through once, not 65,535 times (`FreeSpace.Ends.ItemsEnd`);
- a ZIP archive's count of entries below zero is damage (it checked nothing and was called checked);
- packing makes data at most 1,032 times smaller, so a PNG whose rows add up to more than that of its file saves
  nothing (`Salvage.Png`); every restart stretch of a JPEG but the last takes three bytes at least (`Salvage.Jpeg`).

Crafted files show what the limits stop. With `--check-files`, the build before called a cabinet whose 4,096
folders share 65,535 blocks complete ("all 268,431,360 blocks are where its header says"), a TIFF whose lists name
17 million further lists complete, and a ZIP archive that counts -1 entries checked over every byte; the build after
calls all three damaged. With `--free-space-trial`, a 512 KB HEIC picture with 65,535 items of 65,535 parts of no
width took 13.7 s before and 0.1 s after. On real files the checks are as fast as before and say the same: `--check-files
C:\Windows --only cab,ttf,ttc,otf,zip,tif,tiff,png,jpg --per-type 200`, three rounds per build in alternating order on
the same 1.3 GB of 52 cabinets, 264 fonts, 200 PNG, 200 JPEG and 4 ZIP files, took 4,545 and 4,463 ms before and
4,514 and 4,479 ms after (the first round of each, 8,540 and 4,522 ms, read from the drive); every file got the
same verdict. With the fixes to start-up, the notification area and moves to FAT drives of the same pass, the release
build is 3,072 bytes larger (2,194,432 to 2,197,504).

### Search, scanning and file operations

On 7 December 2026, the saved developer build from before this pass and the revised developer build ran in
alternating order on a 32-thread Ryzen 9 9950X3D running Windows 11. The table gives medians across processes.
For commands that repeat a timed operation within a process, each process contributes the value reported by
that command. The revised build includes the other work already present in the checkout at build time.

Search keeps the path of each compared folder for the duration of a sort. An early version of this pass
reconstructed the path late in the sort for each candidate that had yet to be excluded. On three million
generated names, sorting the broad search for `e` by folder took 86.9–88.0 ms in that version. The revised
sort reuses the path and compares names when two folder paths sort equally. The fixtures check the first
page against the full sort in both directions, including folder names that differ only by case.
For supported regular expressions on ASCII names, Search uses a bounded matcher. It uses .NET's regular
expression engine for cases the optimized matchers cannot handle. The fixtures compare the positions and
lengths of matches against .NET.

Organize reuses directory listings when many source or destination paths share a folder. It asks Windows
directly about reparse points, alternate spellings and possible short-name aliases when the listing cannot
answer the same question. All four move plans produced identical checksums when both builds used the same
scratch path. The fourth plan placed files in one folder and numbered occupied names.

| Benchmark | Workload | Processes per build | Before | After |
|---|---|---:|---:|---:|
| `--bench-search` | `e` sorted by folder, 2,004,998 matches | 4 | 31.0 ms | 27.3 ms |
| `--bench-search` | `e` sorted by name | 4 | 21.9 ms | 16.0 ms |
| `--bench-search` | `path:holiday` | 4 | 9.1 ms | 5.7 ms |
| `--bench-search` | `size:>3mb` | 4 | 3.1 ms | 5.8 ms |
| `--bench-search` | First photo filename regex, `^img_\d+_\d+\.(jpe?g|heic)$` | 4 | 59.7 ms | 14.7 ms |
| `--bench-search` | First date fragment regex, `\d{4}-\d{2}` | 4 | 157.3 ms | 11.3 ms |
| `--bench-search` | Repeat the date fragment regex | 4 | 2.1 ms | 5.0 ms |
| `--bench-search` | Largest Files filtered to `report` | 4 | 16.0 ms | 12.9 ms |
| `--bench` | Standard scan of the Windows component store | 4 | 521 ms | 511 ms |
| `--bench-mft` | 2 million generated records, first scan | 2 | 197 ms | 198 ms |
| `--bench-mft` | Same records, fastest after the first scan | 2 | 136 ms | 138 ms |
| `--bench-fat` | exFAT with the SSD read pattern, scanner time | 2 | 119.1 ms | 101.6 ms |
| `--bench-fat` | FAT32 with the SSD read pattern, scanner time | 2 | 123.4 ms | 111.1 ms |
| `--bench-free-space` | 10 GB of generated zero-filled reads, three runs per process | 2 | 210 ms | 200 ms |
| `--bench-organize` | Sort 20,000 files by kind in place | 2 | 186.7 ms | 42.4 ms |
| `--bench-organize` | Put them into one folder with duplicate names numbered | 2 | 485.0 ms | 61.2 ms |
| `--bench-organize` | Refresh the files' sizes and dates | 2 | 151.2 ms | 10.0 ms |
| `--bench-rename` | Plan a pattern, date and new name for 500,000 names | 2 | 210.0 ms | 166.6 ms |
| `--bench-rename` | Plan replacement, numbering, case and extension on the same 500,000 names | 2 | 124.8 ms | 126.0 ms |
| `--bench-rename` | From opening the folder to renaming its 2,000 files | 2 | 154 ms | 145 ms |
| `--bench-cache` | Save the component store scan | 4 | 36.5 ms | 37 ms |
| `--bench-cache` | Load and rebuild the saved scan | 4 | 13 ms | 15 ms |
| `--reopen-test` | First frame with the saved scan | 4 | 383 ms | 396 ms |
| `--reopen-test` | Page drawn and idle with the saved scan | 4 | 464 ms | 462 ms |
| `--render --chart-times` | All 13 charts' first draws, added up | 2 | 192.0 ms | 192.5 ms |
| `--render --chart-times` | All 13 charts' repeat draws, added up | 2 | 52.0 ms | 46.5 ms |

The standard scans of `C:\Windows\WinSxS` found 143,065 files and 60,800 folders in both builds, with identical
logical and allocated sizes.
Search used three million generated names and the final match counts agreed across all eight runs. An earlier
batch saw small differences in the `thisyear` query because its generated timestamps use the current time.
Each cache round trip matched all 203,866 entries and passed 2,000 path lookups. Median private memory at
reopen was 148.3 MB before and 149.0 MB after. The managed heap readings at that point were 34.5 MB and
42.7 MB, respectively, including objects awaiting collection. The earlier NTFS samples showed 225 ms before and
209 ms after on the first scan. The repeat comparison in the table found similar times across builds.
Both NTFS builds found 1,726,742 files and 278,547 folders. The FAT tests agreed on the directory digests,
and the free-space tests read 65,245 stretches each. The FAT times measure the scanner on generated volumes
in memory. Disk transfer time depends on the volume and hardware. The Rename runs renamed and restored all
2,000 disk files. The developer builds both prepared all 500,000 names in each of the planning cases. The
release executable measured 2,368,000 bytes before and 2,411,008 bytes after.

Chart timings used the 296,109-file demo offscreen at 1500 × 882. The table records the rerun started after
the other SpaceTide diagnostics had finished. Treemap took 39.5 and 39.0 ms to open, and 2.0 and 2.5 ms to
revisit. In the four-pair run that overlapped other diagnostics, first-draw totals were 230 and 208 ms, and
repeat-draw totals were 47 and 58 ms. The timings varied with other work on the PC.

The fixture suite, synthetic NTFS refresh, Explore controls and chart interaction checks passed. The standard
refresh check matched the full scan of `C:\Windows\WinSxS` entry for entry. On `C:\`, the refresh declined
when the drive's used space changed during the check. The folder-tree check covered 7,044,041 reachable entries
on that drive. Each build also reopened the other build's saved component store scan. The render sweep passed
its chart checks and reported alignment offsets in the activity badge and appearance settings. Live MFT checks
required an administrator session. No FAT or exFAT volume was mounted.

### Cache loading and repeated Search

On 8 December 2026, the developer build ran against the same saved baseline as the previous comparison.
Cache loading reads and validates the packed block lengths before one parallel decompression pass. That
pass finishes while the destination arrays are pinned. For trees below 524,288 entries, SpaceTide validates
the edges as it records their traversal and adds up recent sizes in reverse order, with one total written per
group of siblings. Larger trees still use the parallel traversal by level.

Search keeps up to 16,384 rows from the latest whole-scan regex result for a completed scan. A repeat can
reuse the rows and match count when the scan version, expression, size bounds, item kind, size metric and
order agree. Changing the limit can reuse any saved prefix long enough for the request. Scoped searches and
new sorts can still reuse the per-name regex ranks.

The table gives medians from fresh processes run in alternating order. Both builds reopened separate copies
of the same component-store cache for startup timing, with one warm-up launch for each copy. Each
`--bench-cache` round trip compared every reconstructed entry and checked 2,000 paths.

| Benchmark | Workload | Processes per build | Saved baseline | Revised |
|---|---|---:|---:|---:|
| `--bench-cache` | Load System32, 21,627 entries | 2 | 8 ms | 7 ms |
| `--bench-cache` | Load the component store, 203,866 entries | 4 | 13 ms | 13 ms |
| `--bench-cache` | Load the Windows folder, 263,747 entries | 2 | 14 ms | 14 ms |
| `--reopen-test` | First frame with the saved component-store scan | 4 | 374 ms | 382 ms |
| `--reopen-test` | Page drawn and idle | 4 | 457 ms | 445 ms |

`--bench-search` used three million generated names in four processes per build. The match counts agreed
across all eight runs. Each process timed the first query once and reported the best of five repeats.

| Regex | First, baseline | First, revised | Repeat, baseline | Repeat, revised |
|---|---:|---:|---:|---:|
| `\.mp4$` | 24.3 ms | 19.8 ms | 1.3 ms | <0.05 ms |
| `^img_\d+_\d+\.(jpe?g\|heic)$` | 62.4 ms | 13.4 ms | 2.2 ms | <0.05 ms |
| `^[a-z]+_\d+\.(dll\|exe)$` | 76.5 ms | 9.5 ms | 2.6 ms | <0.05 ms |
| `\d{4}-\d{2}` | 162.9 ms | 10.9 ms | 3.8 ms | <0.05 ms |
| `(.)\1\1` | 10.2 ms | 11.8 ms | 1.6 ms | <0.05 ms |

All five revised repeat times rounded to 0.0 ms on the benchmark's one-decimal display. The plain
`size:>3mb` filter took 3.0 ms on the baseline and 2.8 ms on the revised build.

The baseline also reopened a cache written by the revised build. The fixture suite passed, including the older
cache format, rejection of repeated child entries, and repeated Search results across different result limits.

### Result pages

**Settings → Sizes and lists → Entries per page** saves a separate size for each list. **Previous** and **Next**
replace the visible rows. Scrolling moves within the current page. SpaceTide saves only sizes that differ from
the defaults, so a change to the defaults leaves saved choices in place.

The page range, **Previous** and **Next** stay together on the right. **Changes** and **Rename and move history**
put them above the rows because the page scrolls as a whole. Other lists scroll inside a fixed pane
and keep the controls below the rows. Recover can show a page number while the full count is unknown.

With 4,635 generated folder changes, the median time per page turn went from 36.76 to 35.80 ms with
the shared controls. UI thread allocations were 7.87 MB per turn in both builds. Five developer runs
per build alternated on one PC. After warming up, each run timed three batches of 12 turns between
pages five and six, with 50 rows per page at 1040 × 720. Timing started at the button click and ended
when WPF finished layout and the dispatcher reached idle. This excludes scanning and history reads.

| List | Rows per page by default | What fits on a page |
|---|---:|---|
| Search | 500 | A broad set of matches to browse before refining the search |
| Largest files | 100 | The 100 largest matches on the first page |
| Recover | 1,000 | A large batch of candidates while checks continue across all pages |
| Changes | 50 | Ranked folders with size comparisons |
| Scan history | 30 | Recent scans grouped by day |
| File action log | 100 | Individual operations from a batch |
| Permission report | 100 | Files with owner and access details |
| Add files or folders | 100 | A set of items to review and select in the picker |
| Rename preview | 250 | Original and proposed names to compare within a larger batch |
| Rename and move history | 10 | Entire runs with details to review before undoing one |

Search and Largest files use the Explore scan. The buttons below the list act on selected rows.
**All matches** reaches across pages in both views. **This page** in Largest files acts on the displayed page.
The Copy / Move list keeps the matching scan node numbers and resolves paths as rows come into view.
Reviewed moves plan up to 65,536 files at a time. All groups share a common parent when keeping folder
structure, a numbering sequence for custom patterns and one undo journal.

In three alternating runs per build on the same synthetic data, median whole-scan search times before and
after the handoff change were 1.9 and 1.8 ms for all files, 3.6 and 3.5 ms for videos, and 3.1 and 3.1 ms
for “report” (3 million entries). For 2,000 files in 20 folders, median move planning took 10.9 and 10.9 ms
by kind, 16.9 and 16.3 ms by year and month, 13.3 and 12.5 ms keeping relative paths, and 17.2 and 16.9 ms
for a single destination. All four plan checksums matched. The verified copy took 0.14 and 0.13 seconds,
and the same-drive folder move took 0.01 seconds in both builds. These measure the engines, excluding UI time.

Rename, Delete, Duplicates and Recover each keep their own locations. The shared picker can combine folders
and drives. In Rename and Delete, choosing where to search leaves the work list unchanged. Only the Add button
adds the items to add. The close button, Esc and a click outside the card dismiss the dialog.
Browsing and searching share one list, and the items to add stay through both.

With the footer Cancel button removed, the median time to lay out the first 100 rows in Rename's Add dialog
was 48.0 ms, compared with 48.5 ms before. Four alternating pairs of developer builds each opened the same
298,072-match demo scan five times per process at 1308 × 900. The check excludes scan time.

The mixed Browse view is built only when opened. Add also skips constructing the drive and location
controls used by the other dialogs. In eight alternating pairs of developer builds on the same demo
and window size, the median time to lay out the first 100 Search rows fell from 54.2 to 48.8 ms across
40 openings per build. First openings took 130.9 and 121.4 ms respectively. This measures a scan
already in memory and excludes directory reads in Browse.

To measure the result controls, the developer copy typed `mp4` into each pane at 1366 × 768 on the same
298,073-entry sample scan (`--demo --type mp4 --typing-times`). Each comparison used two processes per build,
reversing the order for the second pair. The figures are medians of rounds 2–8 from both processes, measured
from the last key to the displayed results.

| Comparison | Search before → after | Largest files before → after |
|---|---:|---:|
| Pane changes on the original source snapshot | 33.3 → 31.9 ms | 35.3 → 27.9 ms |
| Full working tree, including concurrent changes | 31.1 → 34.0 ms | 24.8 → 36.4 ms |

Other processes were running during the measurements. The two Search process medians on the final build
were 23.3 and 57.4 ms. The comparisons moved in opposite directions, so these timings do not establish a speedup.

A separate comparison of the page defaults used the same sample and timing method. Search changed from
1,000 to 500 rows per page and Largest files from 1,000 to 100. The larger query was repeated for Search
with the build order reversed again, for four processes per build.

| Query | Matches | Search before → after | Largest files before → after |
|---|---:|---:|---:|
| JPG | 3,002 | 23.0 → 23.3 ms | 24.6 → 21.4 ms |
| MP4 | 219 | 23.6 → 23.5 ms | 28.0 → 23.4 ms |

Search varied by less than half a millisecond between builds. All 219 MP4 matches fit on one Search
page in both builds. Largest files displayed the first page sooner in both comparisons. These figures
exclude scanning and loading later pages.

Search and Largest files keep the first page fast by ranking a bounded set when the query or filters change.
The first request for a later page orders the remaining matches on a worker. Later page turns reuse that order
and create row objects only for the page in view. Search keeps the first page's order for tied results. Largest
files continues to group results from largest to smallest across pages, and column headings sort the current page.
Recover uses the same page-size preference on its Recycle Bin and Permanently deleted tabs.

Search keeps the date limits it used on the first page when loading more results or gathering all matches
for Rename or Move. Calendar days run from local midnight to the next local midnight, including days when
the clocks change. A fresh search evaluates relative dates again.

For a full **Folder** sort, Search orders distinct parent paths once and then sorts matches in parallel
by the resulting numbers and file names. Paths equal without regard to case share a number. On the
three million generated entries from `--bench-search`, the median time for the first later page's full
search and ordering step fell from 132.8 to 28.0 ms for `report` (92,066 matches in 22,136 folders) and
from 2,565.5 to 132.7 ms for `e` (2,004,998 matches in 30,001 folders). A developer probe timed
`NameSearch.Find` with no result limit after asking for the first 1,000 matches in ascending folder order.
It checked counts, folder order and the first 1,000 paths. Each build ran three times in alternating pairs
on the same data. These times exclude drawing the page.

On three million generated entries, the default first-page search for `e` took 7.8–8.4 ms before and
7.8 ms after. The `*.mp4` search took 2.4–2.7 ms before and 2.3–2.4 ms after. Finding the first page of
largest files without filters took 4.9–5.1 ms before and 4.9–5.2 ms after. These are ranges from two
`--bench-search` processes per build in alternating order. Each process reports the best of five runs.

Moving the Search and Largest files pagers from the header into the footer was first measured with
a temporary probe in `--explore-controls-test`. It timed changes to the page range
through WPF layout at a window width of 1,040 pixels on 1,031 generated files. Across two alternating
runs per build, the warm median was 0.54–0.74 ms before and 0.51–0.71 ms after in Search, and 0.54–0.72 ms
before and 0.55–0.64 ms after in Largest files.

The shared **Filtered by** bar reuses its controls while its labels and details stay the same. On the
298,073-entry demo scan, two alternating developer runs per build of `--typing-times` measured
the median time from typing `re` until the results were laid out. Search took 21.0–53.3 ms before
and 25.0–31.5 ms after. Largest files took 42.8–49.0 ms before and 30.2–47.5 ms after.
On the same demo, `--chart-times` measured the first Folder map draw at 9–14 ms before and 12–13 ms after.

### Pane navigation

**Choose locations** shows each selected folder's name above its parent path. The folder list scrolls within
the dialog and creates rows near the viewport. With five sample drives and 200 selected folders, building
and laying out the dialog took 78–81 ms before and 10.1–10.2 ms with the scrolling list. With two drives and
two folders selected, it took 4.1–4.3 ms before and 4.7–6.0 ms after. These are warm process medians from
two alternating runs per build, with seven layouts measured per selection in each run.

The picker reads local drives in the background. It waits up to 50 ms for the first layout, then lets
you enter folders or cancel while the drives load. Recover waits for the drive list before enabling
**Use locations**. The picker keeps the full selection for validation. To find overlaps, it looks up
each ancestor at a path separator in a case-insensitive dictionary. The summary counts every selected
item, and the scan gets the sorted roots once. Removing a parent leaves its selected children in place.

The developer copy opened the modal with three simulated drives and either an empty selection or
750 sibling folders. It entered one more path, laid out the dialog, applied the indexed selection
and checked the returned path count. These medians use five warm trials in each of two processes per build,
with the order reversed for the second pair. Opening includes the modal window and first layout.
Applying includes closing the window. Neither figure includes drive discovery or file system checks.

| Initial folders | Open before → after | Edit before → after | Apply before → after |
|---:|---:|---:|---:|
| 0 | 52.9 → 54.7 ms | 0.83 → 1.18 ms | 9.4 → 8.6 ms |
| 750 | 91.9 → 68.3 ms | 23.90 → 0.79 ms | 62.6 → 7.9 ms |

The shared navigation row has Back, Up and Refresh. Back uses available folder history before pane history,
and Up follows the parent folder where the pane supports folder browsing. Settings and About open directly
to their content with the location and navigation row collapsed.

When the navigation buttons were first shared, an offscreen `--render-all` pair used the 263,726-entry Windows
folder. Settings first opened in 84 ms before and 78 ms after. Returning to Explore took 27 and 33 ms,
returning to Largest files took 19 and 29 ms, and Back inside Explore took 15 and 19 ms. These timings include
WPF layout and any work the pane does to show its data.

On the same 250,026-entry generated tree, two alternating pairs of warm pane-switch runs measured the time
from opening a pane until the dispatcher was idle and any list results were ready. Each process recorded 30
visits per pane after 12 warm-up rounds. The ranges below are the two process medians in milliseconds.

| Pane | Before | After |
|---|---:|---:|
| Explore | 18.68–18.82 | 18.41–18.52 |
| Largest files | 14.73–14.85 | 15.19–15.37 |
| Settings | 37.99–38.84 | 39.49–39.78 |
| About | 7.73–7.79 | 7.88–7.89 |

Repeating the warm-switch check before and after collapsing the row in Settings and About gave Settings
medians of 38.42–38.57 ms before and 39.19–41.92 ms after. About took 7.80–8.03 ms before and 7.97–8.70 ms
after. Explore also varied, from 19.42–19.89 ms before to 19.61–21.11 ms after.

One before-and-after check of the wording changes used the same generated folder with 10,101 entries.
In `--render-all`, Overview first opened in 7 ms in both builds. Rename took 37 ms before and 40 ms after,
Settings took 103 and 87 ms, and About took 29 and 33 ms. Each page was timed once per build.

A second wording pass used `--render-all` on the same generated folder of 1,021 entries.
Overview first opened in 7 ms before the edits and in 8 and 11 ms in two runs after the edits.
Largest files took 65 ms before and 67 and 81 ms after. Rename took 29 ms before and 35 and 52 ms after.

### The mouse wheel in Explore's charts

A notch of the wheel over a chart other than the treemap opens the folder under the pointer, or goes up one. A
step needed 50 ms since the last one and what came faster was let go, and a step after a pause grew the folder
into place for 200 ms (the ring chart) or faded it in (the others). Each step gave the new folder to all thirteen
charts, which laid it out at once, hidden ones too, and brought the folder list to it before the chart was drawn.

Every notch now counts. The turns add up, a touchpad's small ones too, and are applied when no input is waiting
(`DispatcherPriority.Background`): notches that come faster than the chart is drawn are taken together, so a spin
lays out and draws once, for the folder it ends in. Nothing fades or grows. A chart lays a folder out only when it
is drawn, or when a click or a turn asks what lies under the pointer (`EnsureLayout` in `CellChart` and
`SunburstChart`), so the charts not on screen wait until they are chosen. The folder list follows at Background
priority, after the chart is drawn; a key pressed in the list still moves it at once.

`--render <file> --scan <folder> --view explore --size 1500x882 --chart <chart> --wheel-times` (developer copy)
times each turn from the call until the chart is drawn (`Loaded`, after the frame) and until the dispatcher is idle
(the list and the path too), five levels down the largest folders and back, three times. It then
spins the wheel twelve notches 25 ms apart with the pointer still over the largest folder. On C:\Windows (263,800
entries), two alternating runs per build, the average turn into a folder:

| Chart | Drawn, before | After | All up to date, before | After |
|---|---:|---:|---:|---:|
| Sunburst | 20.9 and 25.3 ms | 7.7 and 7.3 ms | 21.3 and 25.5 ms | 21.9 and 18.7 ms |
| Treemap | 18.2 and 21.5 ms | 8.0 and 8.5 ms | 18.3 and 21.6 ms | 17.3 and 18.8 ms |
| Icicle | 19.3 and 16.8 ms | 6.0 and 5.1 ms | 19.5 and 16.9 ms | 16.0 and 15.6 ms |
| Bars | 19.9 and 14.6 ms | 4.6 and 3.3 ms | 20.4 and 14.8 ms | 16.3 and 13.0 ms |
| Bubbles | 22.6 and 16.4 ms | 7.4 and 5.8 ms | 22.7 and 16.5 ms | 17.1 and 14.8 ms |
| Flow | 25.0 and 13.6 ms | 4.2 and 4.0 ms | 25.4 and 13.7 ms | 13.6 and 13.1 ms |
| Squares | 29.8 and 17.8 ms | 8.4 and 7.5 ms | 30.0 and 17.8 ms | 20.7 and 17.3 ms |
| Scatter | 29.7 and 15.0 ms | 6.0 and 5.5 ms | 29.9 and 15.1 ms | 15.8 and 15.0 ms |
| Timeline | 15.6 and 16.7 ms | 6.7 and 6.0 ms | 15.6 and 16.8 ms | 22.0 and 15.8 ms |
| File sizes | 20.3 and 17.3 ms | 6.2 and 12.6 ms | 20.4 and 17.4 ms | 17.4 and 36.3 ms |
| Kinds | 18.5 and 17.3 ms | 4.5 and 5.1 ms | 18.7 and 17.4 ms | 13.5 and 14.0 ms |
| Folder map | 15.3 and 14.1 ms | 3.5 and 6.1 ms | 15.7 and 14.2 ms | 12.6 and 24.2 ms |

The new folder is on screen two to five times sooner; the rest of the page takes about as long as before, after
it. A turn out of a folder took 3.6 to 11.0 ms before and 2.8 to 14.8 ms after, all charts and both runs. The name
cloud took 1.1 to 1.8 s a turn in both builds, its own placing of the names (since then about 8 ms, see "Several
charts at once" below). On C:\Windows the quick spin went as deep in both builds, one to four levels, because there
the pointer is no longer over a folder after those.

In a work folder (2.26 million entries, ten levels down the largest folders), the same runs:

| Sunburst, work folder | Before | After |
|---|---:|---:|
| Turn into a folder, drawn | 24.2 and 21.2 ms | 9.7 and 10.1 ms |
| Turn into a folder, all up to date | 24.4 and 21.4 ms | 21.0 and 22.5 ms |
| Turn out of a folder, drawn | 10.8 and 10.1 ms | 9.2 and 9.8 ms |
| Quick spin of twelve notches | 6 levels down, each run | 10 levels down (the bottom), each run |
| From the first notch until it stands still | 784 to 1,338 ms | 780 to 1,621 ms |

The icicle drew a turn into a folder in 21.1 and 20.1 ms before and 8.3 and 7.0 ms after.

With four charts on show (`--add-charts treemap,icicle,bars`, the sunburst's turns in the work folder, two runs) a turn
into a folder is drawn in 10.7 and 11.5 ms, against 9.0 and 9.1 ms with the sunburst alone, and all is up to date
in 21.1 and 23.0 ms against 19.7 and 19.4 ms: the three smaller charts lay the folder out in their own cells. With
no chart added the page does nothing more than before.

### Several charts at once: the name cloud and the treemap

With charts added beside Explore's own, a turn of the wheel gives the new folder to each of them, and the turn is
drawn only when the slowest has drawn it. Two of them held the rest back.

The name cloud tries each name, largest first, along a spiral of up to 3,000 places out from the middle, until it
finds one clear of the names already placed. In a folder of many items nearly every name after the cloud is full
walks the whole spiral, so a turn took one to six seconds. The spiral's places are now worked out once for every
cloud, and the names are tried 6 ms at a time: the first slice with the frame that shows the folder, the rest while
the window has nothing else to do (`DispatcherPriority.ApplicationIdle`), each name drawn as soon as it is placed.
Another folder, size or setting starts afresh and lets the rest go. The finished cloud is the same, pixel for pixel:
the names are tried in the same order on the same places, and the 64-bit program works the sums out to the same
bits. What is left is mostly measuring each name's text, 70 to 130 µs a name.

The treemap shades every tile pixel by pixel into a bitmap. To paint, it locked that bitmap, and a lock waits until
the window's render thread has taken the last picture painted into it: about 40 ms a folder offscreen, most of what
a turn cost. Two bitmaps now take turns, the one not on show is painted, and a new one is made only when both are
still held. A chart of 65,536 pixels or more is painted in bands of rows, one per core (`Parallel.For`); each band
paints every tile in the same order as before but only its own rows, so each pixel, and the colour read under each
name, comes out as it did. Pictures in Glow, Cushion, Flat, and with free and other space shown, matched the earlier
build's pixel for pixel, as did the name cloud on C:\Windows, System32 and WinSxS (at two sizes, and with
four charts).

`--wheel-times` on C:\Windows (263,739 entries), 1500 × 882, offscreen, the builds before and after in turn, two
runs each for the charts side by side; the average turn, the slowest in brackets:

| Charts on show | Into a folder, drawn: before | After | Out of it: before | After |
|---|---:|---:|---:|---:|
| Sunburst, with treemap, icicle and bars | 67.6 and 66.1 ms (115 ms) | 8.8 and 11.0 ms (26 ms) | 85.3 and 84.7 ms | 10.5 and 10.7 ms |
| Sunburst, with name cloud, scatter and timeline | 1,237 and 1,220 ms (6,672 ms) | 12.0 and 10.7 ms (26 ms) | 1,270 and 1,256 ms | 12.8 and 12.9 ms |
| Name cloud alone | 1,189 ms (6,375 ms) | 7.7 ms (20 ms) | 1,130 ms | 8.2 ms |
| Treemap alone | 35.5 ms (108 ms) | 9.1 ms (34 ms) | 41.9 ms | 11.2 ms |

Until the whole page was up to date (the folder list, path and details too), the four charts with the treemap took
76.3 and 77.3 ms a turn into a folder before and 20.1 and 26.3 ms after; with the name cloud 1,249 and 1,238 ms
before and 27.1 and 24.7 ms after. Every name of the cloud had been tried 0.5 to 0.57 s after a turn on average,
2.6 to 2.9 s for the largest folders, while the window answered. A quick spin of twelve notches with the cloud on
show took 5.8 to 7.6 s to go through before and 0.46 to 0.91 s after; with treemap, icicle and bars 0.45 to 0.79 s
in both builds.

`--chart-times` (from the click until the chart is drawn, the first time and again) gave the name cloud of
C:\Windows 34 to 43 ms and 16 to 22 ms before, seven runs, and 12 to 17 ms and 5 to 7 ms after; of
C:\Windows\WinSxS (203,866 entries) 15,263 ms and 8,145 ms before and 23 ms and 9 ms after, every name tried 3.8 to
4.1 s later. The treemap's first drawing took a median 43 ms before and 46 ms after over seven runs each, within
what runs vary by (35 to 56 ms); a copy that painted on one core did no better.

### Explore's filters, level bars and treemap light

Explore's filters (**Settings → Explore → Filters**) never change the scan. `ItemFilter.Evaluate` marks the entries a
rule hides by itself: every core takes a few stretches of entries with patterns of its own, and a wildcard name is
compared where it lies in the scan's name store, so no string is made for a file (a regular expression needs one,
and so does a folder path with wildcards). Most patterns are a name, an extension (`*.tmp`), a start (`IMG*`) or a
part (`*cache*`); each of these is a plain comparison of its letters, and only the others go through the full
wildcard rules. A folder path without wildcards is looked up once. `FileTree.WithHidden` then copies the parents,
flags, sizes and times, drops each hidden entry and everything under it in one pass over the scan's own order
(parents before children), and hands the arrays to the same `Build` that finishes a scan, on all cores: folder
totals, file counts, the recent figures and the order of children come out as for a scan. The names, their places
and the file ids are shared, not copied. Every entry keeps its number, so Explore's folder, selection and history
mean the same in the view and in the scan, and Delete, Rename and the other actions get the scan's own entries
(`FileTree.Source`). The view is made again only when the scan, its measure or the filters change, and into the
same object, so Explore keeps its open folders; typing in a filter box waits half a second after the last key. A
scan that is still running is shown whole.

`--render-all`'s `explore-options.txt` on `C:\Windows` (269,112 entries), median of five:

| Filter | Rules | Totals |
|---|---:|---:|
| One folder by its path (`C:\Windows\WinSxS`, 143,065 files) | 0.0 ms | 4.8 ms |
| `Temp; *cache*` folders, `*.log; *.tmp; *.mui` files, under 4 KB, hidden items (92,800 files) | 3.9 ms | 7.4 ms |

The rules of the second row took 36.7 ms when every pattern went through the full wildcard rules, on stretches of
32,768 entries (nine stretches for this scan, so nine cores). Showing the view, with Explore's list and chart drawn
again, took 68 ms.

The level colours of the Size proportion bars are eight frozen brushes, made once for a set of colours; with the
accent they are the theme's own brush, as before. The treemap reads its light once for a layout and once for a
paint, and each pixel of Glow and Cushion takes the same steps as before: the light, a constant until now, is a
variable. As they come, the settings draw the treemap as before: with Glow, the default, a whole-window picture
is the same pixel for pixel.
`--render <file> --scan C:\Windows --view explore --size 1500x882 --chart-times`, two alternating runs per build:
the treemap's first drawing took 47 and 44 ms before, 43 and 37 ms after, and 2 ms again in both; the folder map
16 and 14 ms before, 12 and 12 ms after. The release program grew by 41,984 bytes, from 2,229,760 to 2,271,744.

### Round card corners

A card (`Card` in `Theme.xaml`) draws its corners round, but WPF lays what it holds out as a plain rectangle, so a
list's column names, a scroll bar or a coloured footer that reached the edge squared the corners off.
`UI\Controls\RoundClip.cs` clips the card's child to the card's inner rounded shape, and only when the child can
reach a corner: a card whose padding is as deep as its radius gets no clip at all, because a clip is applied on
every frame drawn. The clip is a frozen rectangle with round corners, made again only when the card's size changes.

Explore's chart sits in such a card. `--render <file> --scan C:\Windows --view explore --size 1500x882
--chart-times` (developer copy), two alternating runs per build, the thirteen charts' first drawings added up:
269 and 262 ms before, 273 and 252 ms after. The second drawings, 2 to 19 ms each, varied as much between two
runs of one build as between the builds. The clip costs nothing that can be measured.

### Explore's columns

The folder tree shows the columns the user picks, from the Columns button under it, the Columns menu in Tree
options or a right-click on a column header; a header dragged elsewhere keeps its new place. On disk, size, folders
and type can be columns besides the usual ones. The name and the tree's measure are
always there, and a column that would repeat the measure (On disk while the tree measures on disk) stays out. The
installed app has a column of its own instead of a badge squeezed in beside the name, in the list only where the
location has an installed app. The choice and order are saved as `ExploreColumns` in `settings.ini`, written only
once the user changes something; Reset columns goes back to the usual ones at their own widths.

The grid contains the selected columns. The fitter measures their headings and samples up to 150 rows for the
data widths. Name has a 300-unit automatic cap and leaves space for the drive's live status badge. The horizontal
scrollbar appears whenever the table needs more room, including with the default column selection. Dragging a
divider saves only its own width. Double-clicking the divider returns that column to automatic sizing.

`--explore-controls-test` (developer copy), the 300,000-file folder opened and scrolled to its last row, three
alternating runs per build: 384, 289 and 201 ms before, 283, 287 and 189 ms after, with the usual columns. With every
column on (a build that shows them all, alternating with the usual one): 253, 271 and 491 ms against 204, 187 and
208 ms. The 491 came while the PC was busy; the rest is WPF laying out more cells in each of the 178 rows made. Each
new cell is a single text block, as the usual ones are, so a column costs only while it is chosen.

### No item details in Explore

Explore had an item details card, opened from an item's menu or kept docked by the chart or the tree. All it said is
said elsewhere now, so the card is gone, with its group in the Layout menu, its handle and its settings
(`ExploreDetails`, `DetailsUnderTree`, `DetailsBesideChart`, `ExploreDetailsTreeWidth`,
`ExploreDetailsHeightPercent`, read past in an older `settings.ini` and not written again):

- its figures are columns (above);
- its buttons are in the item's menu, which already had them: Open in Explorer, Copy path, Largest files, Kinds
  of files and Find duplicates in this folder, Inspect NTFS permissions, Move to Recycle Bin. Uninstall is there
  too, and for an app only its launcher can remove it stays in the menu greyed out, with the reason when pointed at;
- its notes are on the row's name when the mouse is over it, a line each: the drive's share, its free space and
  the space no scanned file accounts for (on the drive or the scanned folder), a folder far larger than the space
  it takes (cloud-only or compressed files), a file with more than one name, and the installed app a folder
  belongs to. The app column adds the launcher the app came with, when it was installed and, where it was found
  only by its folder's name, that.

Left out: the note that some folder below could not be read. It would walk every row's folders to find one; a
folder that could not be read keeps its own mark and note, and the status line counts them.

A row works out its notes when it is made, for the rows on screen only: a flag test, two comparisons, the drive
note for the top row alone and a walk up the row's folders to find an installed app, which ends at once when
none is installed in the scan.

`--render-all <folder> --scan C:\Windows --no-elevate` (developer copy, 263,000 entries), four runs per build in
turn, two with the earlier build first and two with this one first, while other builds ran on the PC: opening Explore
the first time took 176, 181, 187 and 530 ms before and 164, 207, 243 and 533 ms after; selecting a file 89, 94, 374
and 386 ms against 96, 109, 109 and 113 ms; opening Explore again 20, 22, 32 and 33 ms against 25, 30, 32 and 64 ms.
F5 took 387 to 472 ms before and 401 to 635 ms after, but each run had a different amount of change to read, from
9,500 to 159,000 journal records; the two runs with the same (about 119,000 records, four and five folders) took
454 ms before and 401 ms after. `--explore-controls-test`, the 300,000-file folder opened and scrolled to its last
row, three runs per build in turn: 194, 340 and 315 ms before, 222, 329 and 168 ms after. No step is slower beyond
what the busy PC moved each run by.

### Memory in the title bar

The top right of the window shows how much memory SpaceTide is using (MEMORY over 40.7 MB), counted the way Task
Manager's Memory column counts it: the private working set, the program's own memory that is in RAM. The plain
working set, which WinDirStat shows of itself, also counts the parts of Windows' and .NET's files that every program
shares, and is about twice as large (56.0 MB against 112.7 MB in one fixture run). Windows reports a program's
private working set in one call (`GetProcessMemoryInfo` with `PROCESS_MEMORY_COUNTERS_EX2`) on Windows 11 and on
Windows 10 22H2 from its September 2023 update. Before that, Task Manager works it out from the list of every
process and thread on the PC, which took 4.6 ms and a 1.1 MB buffer on a 32-thread PC with many programs open: too
much to do every second. On those versions the figure is the memory Windows has set aside for SpaceTide (private
bytes, Task Manager's Commit size), and its card says so. *Settings → Appearance → Memory use* turns it off.

It took the place of the Fast scan switch, which only repeated *Settings → Scanning → How drives are scanned*:
few people turn Fast scan off. Turning it on is still one click away on each drive card of Overview (*Enable Fast
scan*), in the scan card (*Switch to Fast scan*) and in the message at start.

Hover over the figure to open the memory card. The pointer becomes a hand, and the card closes when the pointer
leaves the figure. Click the figure to open the card immediately and keep it open until you click
elsewhere. It shows a graph of the last five minutes, the highest in that time, its share of the PC's memory,
what it comes to with the Windows files it shares (the working set), the memory set aside for it (Task Manager's
Commit size) and what .NET objects hold.
The working set and the commit size come from the same `GetProcessMemoryInfo` call as the figure; the PC's memory is
read once (`GlobalMemoryStatusEx`), and .NET's figure is `GC.GetTotalMemory(false)`, which does not collect. The
graph is drawn in one pass from two arrays of 300 numbers that each reading writes into (`MemoryHistory`), from zero
to a round size above the highest; where nothing was read, as while the window was minimized, it leaves a gap
rather than drawing across it. The card is made the first time it opens and filled in only while it is open.

The figure is read once a second, Task Manager's own pace, at background priority, and only while it can be
seen: not while the window is minimized, in the notification area or on the whole screen, nor when it is switched
off. It is read again as soon as the window comes back, and the text is set only when it changes. In a window on
a hidden desktop, driven through UI Automation, each of six readings taken as pages opened matched what Windows
reported from outside the process, the figure was current within 0.4 s of restoring the window, and the switch in
Settings took it away and brought it back at once.

What it costs, timed inside a temporary instrumented copy: creating it 3 µs; the first reading, once the window
is up, 0.17-0.31 ms (most of it the first call into Windows being prepared) and the layout it causes 0.15-0.21
ms; each later reading 3 µs, and 13 µs in all when the figure has not changed. A reading on its own takes 0.24 µs
(10,000 in a row, `--fixtures`).

Most of what it costs is being woken once a second at all. A window left alone on a hidden desktop used 52-77
million processor cycles a minute with the figure (12-18 ms of one core; five one-minute runs, test-mode and normal
windows) and 4.8-7.5 million without it or with it switched off (1.1-1.7 ms; six runs; one more run without it took
81 million, as runs of either build now and then do). That is about 0.2 ms each second, 0.02% of one core, nearly
all of it Windows and WPF waking the window's thread: the reading and its text take 13 µs of it. Nothing else wakes
an untouched window. In a minute of one, a copy that logged what its thread ran showed the figure's 60 readings and
two redraws, as the figure changed twice; without the figure it ran nothing at all. Test modes (`--offscreen`,
`--render`) leave saved settings unread, so the figure is on in them whatever Settings says; the runs with it off
are of normal windows. At start the window's first frame came 445-576 ms after launch with the figure and 451-586
ms without it (six starts of each, in turn, `--reopen-test`). The starts of one build differ by more than 100 ms;
the figure's own part in a start, timed inside, is about 0.4 ms.

What the card adds, measured with the developer copy (`--render-all`, or the card alone with `--render card.png
--demo --action memory-card`; both write `memory-card.txt`). Keeping a reading for the graph takes 4 ns (100,000 in
a row, `--fixtures`), and a reading with its history and its text 0.6-1.0 µs. Making the figure at start takes
18-61 µs (100 made in a row). The first time the card opens, making and filling it takes 3.3-5.9 ms, nearly all
of it its code being compiled: a second card took 0.3-0.9 ms. Opening it is WPF opening a popup window, which
took 13-152 ms on a hidden desktop, as a one-word tooltip did (4.5-156 ms); opened again, the card took 5.4-124 ms.
While it is open, the update each second, its figures and the graph drawn again, takes 0.19-0.70 ms; closed, it is
not drawn at all. Normal windows left alone side by side used 64-72 million cycles a minute before the card and
66-74 million with it (three one-minute rounds of each).

The closed-card reading took 0.43–0.73 µs before click support and 0.42–0.62 µs after, in three runs per build
on the same demo. The routed mouse click in the diagnostic reopened a previously shown card in 7.8 ms.

With click-to-keep-open behavior, three runs per build on the same demo measured a closed-card reading at
0.42–0.43 µs in both builds. Reopening a card by click took 5.8–6.1 ms before and 5.5–7.1 ms after. An update
while open took 0.26–0.50 ms before and 0.35–0.37 ms after.

### Each name once in a saved scan

A scan keeps all its names in one array of letters; each entry knows where its name starts and how long it is. A
drive repeats a few names a great many times: every package has its `index.js`, `LICENSE` and `README.md`, and
Windows keeps the same file names in thousands of component folders. On the test PC's C: drive (6,860,692 entries)
the names took 139.5 million letters, 266.0 MB; the different names among them take 56.0 million, 106.8 MB. They
were the largest part of a reopened scan.

A save now writes each different name once (`Core\ScanCache.Names.cs`). Every name is hashed on all cores, four
letters at a time; the top bits of the hash put it in one of up to 4,096 groups, and each group is settled on one
thread in entry order, the letters compared whenever two hashes are equal. The first entry with a name keeps it, a
later one points at the same letters, and the names keep the order of their first entries: the same scan gives the
same arrays, so a save still reuses the blocks of the one before. A Fast scan's further names (hard links) go into
the same letters. Letters no entry uses any more are left out as well. Nothing that reads names changes - an entry's
name is where its start and length say - and the file format stayed the same, so saved scans of earlier versions
open as before. The scan on show right after scanning keeps its names as they were
read; it has each name once from the next time it is opened, at the next start. Sharing them at the end of every
scan as well would make the scan itself slower (the step takes 53-57 ms on C:) and would swap arrays that pages are
reading. The letters are read through a pointer, so a name of a damaged saved scan that ran past them stops the save
instead (a fixture checks it).

Measured on 7 December 2026, the build before and this one in turn on the same saved scans (the developer copy's
save and load in a loop, seven of each per run, three runs; reopening in the release window on a desktop of its own,
and `--reopen-test <report> --memory`, which adds the memory after a full collection):

| | Before | After |
|---|---:|---:|
| C: (6.86 million entries): saved file | 125.8 MB | 96.0 MB |
| C:: names after reopening | 266.0 MB | 106.8 MB |
| C:: what .NET holds after reopening, after a full collection | 786.9 MB | 627.7 MB |
| C:: private working set (Task Manager's Memory), after a full collection, two starts | 897.0, 905.9 MB | 699.4, 683.0 MB |
| C:: the saved scan on screen after start, two starts | 467, 283 ms | 306, 194 ms |
| C:: save, medians of three runs | 328-365 ms | 304-323 ms |
| C:: load, medians of three runs | 249-263 ms | 203-221 ms |
| C:\Windows (263,740 entries): saved file | 6.6 MB | 6.0 MB |
| C:\Windows: names after reopening | 23.6 MB | 18.2 MB |
| C:\Windows: release window's private working set, reopened, two starts | 94.0, 94.3 MB | 88.0, 88.4 MB |
| C:\Windows: save, medians of three runs | 23.2-24.8 ms | 25.1-26.8 ms |
| C:\Windows: load, medians of three runs | 15.3-15.5 ms | 14.4-15.8 ms |

Fewer letters to pack and unpack make up for the sharing on a whole drive; on C:\Windows the save, which runs in the
background after a scan, is about 2 ms longer. The sharing step alone, median of nine: 53-57 ms on C: and 2.5-3.1 ms
on C:\Windows; hashing a letter at a time took 58-64 and 4.0-4.2 ms. `--bench-cache C:\Windows` and a save and reload
of the C: scan compare every entry's name: none differ. The release program grew by 3,584 bytes, from 2,304,000 to
2,307,584, after two methods nothing called (a folder export and a volume comparison) were taken out.

Looked at in the same pass and left as it was:

- **Where the rest of the memory goes.** With no scan open the window takes 35.9 MB (private working set); an empty
  WPF window with nothing of SpaceTide's takes 23.2 MB. Beyond the names, a reopened scan is its arrays: eight bytes
  an entry for each of size, size on disk, time, the recent figure and the file id; four for each of the parent, the
  flags, the name's start, files, folders, where its children are listed and how many, its place in those lists and
  the order; two for the name's length - 78 bytes an entry. The order (`_order`) is worked out at load and could be
  worked out each time instead, but filters and the recent-days setting go through it.
- **Names as bytes.** Most names are plain ASCII, and one byte a letter would halve what is left of them; every reader
  of names (Search, Rename, the charts, the exports) would have to change. Done next: see
  [Names one byte a letter](#names-one-byte-a-letter).
- **Smaller still.** 28 more methods are called only by the developer copy's tests, about 3 KB of code; moving them
  behind its switch would save some 0.15%, in a dozen files. Packing the program (an exe that unpacks itself) would
  unpack it into private memory at every start instead of Windows sharing the file's pages, and antivirus programs
  often flag packed programs. Drawing without the graphics card (WPF's software rendering) would put every chart's
  drawing on the processor.

### Names one byte a letter

A scan kept its names as .NET keeps text, two bytes a letter, though nearly every file name needs only one: on the
test PC's C: drive 100 of the 6,860,692 names have a letter beyond U+00FF (Latin-1, which holds the accented
letters of Western European languages), 1,610 of 139.5 million letters. The names are now kept one byte a letter
(`FileTree.Names`), and a name with any letter beyond Latin-1 goes whole into a second array, of two-byte letters
(`WideNames`). Its start there is kept as its complement, below zero, so an entry still has one start and one length,
and code that forgets the second array fails at once instead of reading wrong letters. The code that reads names
letter by letter - Search's words, patterns and filters, the name order, file types and extensions, Explore's
filters, the extension chart, the path lookup - is written once over a small struct for each array (`ByteLetters`
and `CharLetters` in `Core\Letters.cs`), and .NET compiles it once for each, the read inlined. The scans narrow each
name as they take it apart, eight letters at a time, and put a wider one apart: the Fast scans of NTFS and of FAT
and exFAT, the standard scan, WSL folders, refreshes and the live updates. A regular expression still needs a
string: the names are widened into one, the one-byte names first and the others after them (see
[Regular expressions in Search](#regular-expressions-in-search)).

A saved scan holds the bytes and then the wider names (format `SCCACHE7`). One saved by an earlier version (two bytes
a letter) still opens: its letters are narrowed on all cores as it loads and the few wider names moved apart, and once
it is on show it is saved again in the new format, behind the page. Earlier versions do not open the new files; they
show no saved scan until they have scanned again, and save that in their own format. The developer copy can still
write the format before (`ScanCache.SaveTwoBytesForTests`), and the fixtures open such a file - real files with names
of both kinds, and a Fast scan with hard links - checking every name, path, search, the name order, types, filters and
the CSV. A FAT fixture checks that a name with an emoji is kept apart and every other name of its folder one byte a
letter.

Measured on 7 December 2026, the build before and this one in turn on the same saved scans (made by the build
before; the new build's copies are the same scans saved again, with the same digest of every name, parent and size),
as in [Each name once in a saved scan](#each-name-once-in-a-saved-scan):

| | Before | After |
|---|---:|---:|
| C: (6.86 million entries): saved file | 96.0 MB | 91.6 MB |
| C:: names after reopening | 106.8 MB | 53.4 MB |
| C:: what .NET holds after reopening, after a full collection | 627.8 MB | 574.4 MB |
| C:: private working set (Task Manager's Memory), after a full collection, two starts | 686.8, 695.2 MB | 646.3, 639.1 MB |
| C:: the saved scan on screen after start, two starts | 270, 272 ms | 264, 267 ms |
| C:: save, medians of three runs | 279-298 ms | 250-264 ms |
| C:: load, medians of three runs | 190-207 ms | 178-193 ms |
| C:: a fresh standard scan, private working set and .NET's heap, two scans | 834, 832 MB; 780 MB | 699, 699 MB; 647 MB |
| C:: a fresh standard scan's time, two scans | 17.9 s (the first), 11.2 s | 11.8, 11.4 s |
| C:: Search `windows kernel`, median of 21, four runs | 8.36-8.73 ms | 6.55-6.88 ms |
| C:: Search `microsoft windows` | 8.34-8.93 ms | 6.90-7.43 ms |
| C:: Search `readme ext:txt` | 7.29-8.07 ms | 5.35-5.92 ms |
| C:: Search `*.dll` | 3.90-4.03 ms | 3.74-4.08 ms |
| C:: a regular expression typed anew, median of 11, four runs: `\.mp4$` | 31.4-32.5 ms | 31.7-33.6 ms |
| C:: `^img_\d+_\d+\.(jpe?g\|heic)$` | 17.4-18.6 ms | 17.8-19.0 ms |
| C:: `\d{4}-\d{2}` | 637-718 ms | 618-696 ms |
| C:: `(.)\1\1` | 375-433 ms | 390-434 ms |
| C:: every name as a string (`GetName`), four runs | 46.3-47.0 ms | 70.9-71.9 ms |
| C:\Windows (263,740 entries): saved file | 6.0 MB | 5.5 MB |
| C:\Windows: names after reopening | 18.2 MB | 9.1 MB |
| C:\Windows: release window's private working set, reopened, after a full collection, two starts | 88.5, 88.7 MB | 78.1, 78.4 MB |
| C:\Windows: a fresh standard scan, private working set and .NET's heap, nine scans | 84-87 MB; 45 MB | 73-74 MB; 33 MB |
| C:\Windows: a fresh standard scan's time, median of nine | 631 ms | 620 ms |
| C:\Windows: save, medians of three runs | 26.0-29.9 ms | 24.6-25.4 ms |
| C:\Windows: load, medians of three runs | 15.1-17.5 ms | 14.1-15.9 ms |
| Fast scan of a made-up NTFS index (2,000,000 records), fastest run after the first, four runs | 134-147 ms | 130-141 ms |
| Fast scan of made-up FAT and exFAT drives (320,000 entries): building the tree, sixteen | 6.1-8.6 ms | 7.1-8.4 ms |

What it costs, and where it does not show:

- **A whole name as a string** (`FileTree.GetName`) widens its letters: 3.6 ns a name more, 25 ms over all 6.86
  million. Pages ask it of the rows on screen; only the CSV export and a snapshot's folder paths ask it of a whole
  scan, and the snapshot of C: took as long as before (111-135 ms, noisy, both builds).
- **The string for regular expressions** is widened too: on the search benchmark's 3 million made-up names 13-15 ms,
  where copying took 11-18 ms; it is made once a scan.
- **Narrowing as a scan reads** costs about 3.4 ns a name where the letters were copied: about 1 ms on the made-up
  FAT drives' 320,000 entries, within the noise of the scan's 113-150 ms. On NTFS and in the standard scan the
  smaller pool makes up for it.
- **The first start after the update** opens a scan saved by the version before: its names are narrowed as it loads,
  and C: showed after 280-364 ms (three starts) instead of 264-267, with 768-774 MB private after a full collection,
  and up to 996 MB while the scan is saved again. It is saved again in the new format behind the page
  (`FileTree.SavedInOlderFormat`); the next two starts showed it after 215 and 198 ms, 574.5 MB live. An update at
  start saves the updated scan instead.
- **Names beyond Latin-1** are matched as before: a made-up scan of 1.3 million names, 95% of them Japanese, searches
  as fast in both builds (words, patterns and regular expressions). A repeated regular expression took 0.9-1.9 ms in
  most of 20 runs in both builds, and 4.7-5.3 ms in 4 runs before and 4.7-7.3 ms in 7 runs after: the string of names
  is held only by a weak reference, and made again when .NET has let go of it.

The release program grew by 12,800 bytes, from 2,322,432 to 2,335,232: the second pool in the scans and the loading
of the format before.

### Choosing a range in Changes

The From and To links use the same calendar. Dragging a marked dot searches by horizontal position among the
visible scans and previews the nearest date on its side of the other endpoint. SpaceTide reads and compares the
selected scans when the mouse button is released.

On an offscreen chart of 5,000 generated scans at 1,190 by 200 device-independent pixels, median draw time was
0.952–0.993 ms before and 0.941–1.050 ms after. Each build ran three times in alternating order, with 20 warm-up
draws and 51 timed draws per run.

### Inspecting NTFS permissions

Ordinary scans and saved scans contain no permission data. Opening the inspector asks Windows for the selected
object's owner and discretionary access list through one read-only handle. A junction reports its own rules.
The inspector preserves access-entry order, access masks, propagation flags, object restrictions and the
distinction between an empty and an unrestricted list. It shows SIDs while account names resolve in the background.
The rules describe the file or folder ACL. Effective access for a signed-in user also depends on group membership,
token privileges, conditions and, on a network share, share permissions.

A permission report checks the items in the chosen scan scope on demand. Workers reuse their buffers. Identical
binary descriptors share a decoded profile after a full byte comparison. Account IDs are translated in batches.
Changing a filter reuses the completed read, and account, source, right and allow/deny filters must match the
same entry. The window lays out one page of results and the selected item's rules. An export includes every matching
entry across pages, with owner and account SIDs. An unreadable path stays visible with the Windows error.

Measured on local NTFS on 4 December 2026:

| Operation | Measurement |
|---|---:|
| Read the owner and five entries from a warm folder, before account lookup (101 reads) | 0.016 ms median |
| Click the menu through laid-out permission rows (two fresh window runs, 31 warm opens each) | 61–83 ms first open, 18–20 ms warm median |
| Read permission data for 12,101 items, two distinct descriptors | 99.5 ms warm median |
| Resolve names for that report, then apply two filters | 0.36 ms for names, 0.24 ms for both filters |

The last two measurements use `--bench-permissions <folder> --repeat 9`, omitting the first run. For ordinary
scanning, the previous and updated developer copies alternated order across four paired `--bench --method enum`
runs, each with one warm-up and four measurements. Median wall time for the same 12,101 entries was 15 ms in both
builds. On the Windows component store (143,065 files and 60,800 folders), the medians were 477 ms before and
486 ms after. Neither scan path reads ACLs. These timings cover local storage and local account lookups.

### Overview cards

Drive, Linux and recent scan group cards share rows for their main buttons and status text. Drive cards also
align their used and free space figures. Overview remembers the last 12 distinct groups of drives and folders.
Removing a group from Overview keeps its scan history.

In an offscreen layout with five drives, three Linux distributions and five scan groups, the largest vertical
difference between buttons in the same row fell from 48 to 0 device-independent pixels. Drive capacity and
status text also aligned at all three widths tested. At a window width of 1,270 device-independent pixels, the
median time to rebuild Overview ranged from 16.3–18.0 ms before and 16.6–18.1 ms after, across five paired
runs of 31 measured rebuilds per copy.

**Scan This PC** shows Explore and its progress controls before checking a scan already in memory. A first
scan can read drives while Explore opens, and its live view gets a layout pass before completed results replace it.
In six paired offscreen runs with five generated locations and 38,400 files, the first scan reached Explore's
first layout in a median of 167 ms before and 171 ms after. Across 18 repeat checks per build, Explore's
first layout took 15.3 ms before and 13.2 ms after. The checks started before that layout in all 18 repeat
runs before the change and after it in all 18 updated runs. The repeat runs settled in a median of 102 ms
before and 114 ms after. Both builds returned all 38,400 files.

### Background work and the footer

The footer counts running, paused, and queued jobs. Each section shows its total beside its name, with the
counts by state in its tooltip and screen reader status. A section with running and paused jobs shows both
marks. Its animation stops when the last running job pauses or finishes. When Explore displays live scan
results, it shows the scan’s status even if the scan started in another section. The footer counts that scan
once. Select the total to show or hide the details, or select a section name in a row to return to that pane.
With **Parallel tasks**, independent
jobs start immediately. With **Queued tasks**, active jobs finish and waiting jobs start in the order requested.
**Start now** advances one eligible job. **Remove** takes it out of the queue before it starts. File-changing
jobs take turns in both modes. The footer and **Settings → General → Task scheduling** share one choice,
which SpaceTide saves for the next session. **Scheduled scans** controls when SpaceTide checks locations
automatically.

**Task animation** in the footer’s scheduling menu opens the live preview in Settings. Spinner, Chomper and
Pulse mark each running job and active scan location. Still uses a steady dot and stops progress bars from
sweeping or pulsing. Queued jobs keep their clock. Changing the setting applies to work already in progress
and carries over to the next session.

Chomper and the moving progress bar share one template. The eye stays in place while two jaws rotate
around the same center. Each bite lasts 600 ms. The dot moves into the mouth and fades out before the
next bite. Hiding the control removes the animation clocks.

With the default Spinner, an offscreen scan of 6,400 files in 64 folders took a median of 264 ms from click
to painted results, compared with 266 ms before the animation choices. The scan engine took 15 ms and
14.5 ms respectively. Each developer build ran ten times on the same folder after a warm-up, alternating
which build ran first. Both returned all 6,465 entries.

Settings builds its controls once on the first visit and refreshes them on later visits. On 4 December
2026 an offscreen 1440 × 900 WPF layout with empty app data took a median of 50.1 ms to open Settings
before the revision and 43.6 ms after. Later visits took 8.8 ms and 7.7 ms respectively. The two developer
copies alternated order over six fresh processes each after a warm-up, with six return visits per process.

Overview can start additional scans while the first is open. Each has its own progress, stop control and
result. A move or sort can continue in the background from its dialog. Page previews stay responsive in
either mode. A brief read shows progress in its pane immediately, and longer reads also appear in the footer.

On 4 December 2026 the original and updated developer copies each scanned the same 10,000 files in 80 folders
through the window (`--scan-test`). After one warm-up per build, six runs per build alternated which copy ran
first. The median time from click to painted results was 457 ms before and 454.5 ms after. The scan engine
took 13.5 ms and 14 ms respectively. Both copies returned all 10,081 entries.

The footer outlines the task under the pointer. Text fields
and keyboard-focused controls use a cyan outline. In six paired offscreen scans of 6,400 files in
64 folders, the median time from click to painted results was 259.5 ms before and 261.5 ms after
these styling changes. The scan engine took a median of 14 ms in both builds, and both returned
all 6,465 entries. The builds alternated order after one warm-up each.

For the pause indicators, eight paired offscreen `--scan-test` runs on 6,400 files in 64 folders took a median
of 240.5 ms from click to painted results before the change and 239 ms after. The scan engine took a median of
13 ms in both developer builds and both returned all 6,465 entries. Build order alternated after one warm-up
per build.

After moving the sidebar badges next to their labels and showing the live scan in Explore, twelve paired
offscreen `--scan-test` runs on the same data took a median of 258 ms before the sidebar change and 256.5 ms
after. Scan engine medians were 14.5 ms and 14 ms. Build order alternated after one warm-up per build.

After lowering the sidebar badges by one layout pixel, eight paired offscreen runs on the same data took a
median of 257.5 ms to painted results before the alignment adjustment and 253 ms after. The scan engine
medians were 14 ms and 14.5 ms. Build order alternated after one warm-up per build.

With the title bar sidebar button, twelve paired offscreen `--scan-test` runs on 6,400 files in 64 folders
took a median of 445.5 ms from click to painted results before the change and 415.5 ms after, with the
sidebar open. Scan engine medians were 28.5 ms and 22.5 ms. Both builds returned all 6,465 entries.
Build order alternated after one warm-up each. Individual runs varied from 293 to 2,698 ms.

The scan card and each running job in the footer have round buttons before their names, so a long or
changing title never moves them. **Stop** is a red square in a ring, and **Pause** sits beside it; while a
job waits, Pause shows a Play sign in the accent color. The buttons of the card and of every job stand in
two columns, and every name starts in one column. A job that has nothing to stop yet, or that cannot be
stopped, keeps the places empty. The buttons' words, such as "Stop the scan", "Pause the check" or "Resume
Duplicates", are the tooltip and what a screen reader says. A paused job says so in amber: a pause sign
where its spinner turned, and a **Paused** badge by its name. The scan card and in-progress locations say
**Paused**, and their progress indicators hold still. Locations already ready or queued keep their own status.

Pause holds a scan, or a check of a saved scan, where it is, and what was read so far stays open to
browse. Each scanner waits at its next stop: between folders, between reads of the MFT, after each folder
of a FAT drive, or between reads of a WSL distro's listing. It never waits with a folder open or a lock
held, and reads already asked of the drive finish first. Paused time is left out of the scan's time and
each drive's time. **Stop** ends a paused scan at once without resuming it. Closing the window releases
every paused job, so each carries on as before.

While nothing is paused, a scan checks one field per folder or read; a folder scan already takes a queue
lock for every folder. On 7 December 2026 the original and updated developer copies each scanned a
working folder of about 1.89 million files in 304,000 folders 36 times on 8 threads
(`--bench <folder> --method enum --repeat 3`). Twelve rounds alternated which copy ran first. The median
scan took 1,780 ms before and 1,761.5 ms after, and the engine took 1,736 ms and 1,706 ms. Apart from the
first, cold run, single scans ranged from 1,510 to 2,304 ms before and from 1,559 to 2,090 ms after. Fast
scans of the made-up 2,000,000-record index (`--bench-mft --repeat 3`, twice per copy) took at best 137 ms
before and 132 ms after.

Every other job that can be stopped can be paused the same way, from its row in the footer or from its
progress card. On the card, the round Pause sits beside Cancel and the badge starts the bar. Each job
waits before its next file, folder or read:

- Cleanup, when it measures and when it cleans
- deleting and erasing files, and finding and deleting build folders
- reading drive health
- duplicate searches
- Rename and its undo
- moves and their undo
- Recover's search, file checks, free-space search and restores

Work a job hands to other threads waits too: the job's Pause goes along with it to every thread and
parallel loop it starts. A file being copied or restored waits after its current megabyte. No job waits
while it holds a lock. Times, rates and estimates leave the paused time out.
Recover's own **Pause file checks** button also resumes checks paused from the footer.

A drive speed test cannot pause: a rest in the middle would change the result. Its Pause is greyed, and
its tooltip says why. A job that cannot be stopped, such as emptying the Recycle Bin, shows neither button.

A stop looks up the job's Pause: about 4 ns while the job has none to wait for, and 9 to 10 ns while it has
one, on one thread or on eight (20 million stops, .NET Framework 4.8). Deleting 20,000 files makes about
20,000 stops, some 0.2 ms of the threads' time in all. The free-space search looks its Pause up once
rather than at each stretch, since a stretch on a made-up drive costs almost nothing to look at. On
7 December 2026 the developer copies before and after this change ran in turn on the same data, while
other work used the PC:

- Deleting a folder of 20,000 files on 8 threads (`--bench-delete`, seven runs each): median 488 ms
  before and 526 ms after. The same files deleted as a list, a path with no stops and no change, took
  683 ms and 813 ms, and the unchanged single-thread delete in the same runs ranged from 973 to 3,290 ms:
  the drive set these differences, not the stops.
- Renaming 20,000 files (`--bench-rename`, three runs each): median 2,561 ms before and 2,525 ms after;
  undoing took 2,485 ms and 2,555 ms.
- Measuring the 23 cleanup items at once (`--bench-cleanup`, three runs of the best of 3): median
  1,910 ms before and 1,796 ms after.
- A duplicate search of all 148,030 files in Program Files (`--bench-dupes`, six runs each): median
  3.31 s before and 3.36 s after, at best 2.66 s and 2.85 s.
- Recover's search of a made-up 2,000,000-record index for deleted files (`--bench-mft --deleted`, 30
  runs each): median 181 ms before and 178.5 ms after, at best 157 ms and 162 ms.
- The free-space search of 10 GB in 65,784 holes (`--bench-free-space`, 18 runs each): at best 0.23 s in
  both, median 0.26 s before and 0.275 s after.

The planning that `--bench-organize` times has no stops; a move's stops are between files, as Rename's are.

### Settings sections and search

Settings opens the selected section. When a search starts, it reuses controls that still reflect the saved
preferences. It reads live settings again, including scan history, the next scheduled scan and Explorer’s
shortcut. Exact and approximate matches use the same text as before. Each search counts all its matches
before showing the first screen. Further groups are laid out in batches at background dispatcher priority.
A new query can bring a matching group forward immediately, even while the previous results are loading.
Scrolling applies the current highlights to the rows entering the window. A chart preview in the search
results starts drawing when it comes into view.

On 7 December 2026, two developer builds ran in alternating order with a 1440 × 900 offscreen window,
fresh app data per process and code compilation warmed up. Each of eight processes per build opened
Settings seven times from Home, then typed `t`, `th`, `the`, `them`, `theme` and cleared the box three times.
The first-results measurement ends after WPF layout. The finished measurement includes the dispatcher’s
remaining work through application idle. Run the developer copy with
`--render out.png --view home --offscreen --no-elevate --size 1440x900 --warm-up --settings-times`
to write the individual samples to `out.png.settings-times.tsv`. All times below are medians.

| Settings operation | Previous section search | Revised section search |
|---|---:|---:|
| First open | 19.8 ms | 18.9 ms |
| Later opens | 8.5 ms | 5.3 ms |
| First letter, first results laid out | 76.0 ms | 7.4 ms |
| First letter, every section finished | 109.0 ms | 34.0 ms |
| Later letter, results laid out | 1.2 ms | 1.1 ms |
| Later letter, visible highlights finished | 11.4 ms | 3.1 ms |
| Clearing the box | 10.7 ms | 2.5 ms |

For the first search in each fresh process, the median was 48.7 ms before and 35.4 ms after
to lay out the first results, and 92.3 and 68.2 ms to finish. Across all 24 broad searches
per build, the slowest completion was 156 and 72 ms, respectively. A 1 ms
input-priority dispatcher timer sampled the interval after the first layout. Its longest observed gap
was 58 ms before and 40 ms after. These are observed gaps during deferred work on this PC.

#### Settings result counts and shared presets

Four alternating developer runs per build used the same warmed `--settings-times` check at 1440 × 900
with fresh settings for each process. The medians in milliseconds were 4.81 before and 4.88 after for
reopening Settings to layout, 14.64 and 15.24 for first-letter layout, and 34.65 and 34.61 through idle
after the first letter. Later letters finished in 2.90 ms before and 2.86 ms after.

#### Shared preset Delete button

Six alternating developer runs per build used the same warmed `--settings-times` check at 1440 × 900
with fresh settings. Moving Delete beside the preset dropdown changed median Settings reopen layout
from 5.03 to 4.92 ms. First-letter layout took 15.12 ms before and 13.52 ms after, with 35.42 and 35.19 ms
through application idle. Later letters finished in 3.03 ms before and 2.85 ms after.

#### Grouped settings and live examples

The examples for folder shares and file formats are created when their sections open. Settings search
uses the controls and descriptions, so example filenames never match a query. It can reuse Scanning
while the reported worker count is unchanged and Scheduled scans while the schedule is off. A calendar
schedule uses the same `ScanSchedule.NextDue` calculation as the background checker. The storage bar
uses the two totals already read for History and data.

Explore uses each row’s existing parent and location fractions for bar lengths and folder emphasis.
Changes to the date format reuse the current result page in Search and Largest files. Sorting still
uses the stored modification time.

On 12 December 2026, eight alternating pairs of developer runs compared the previous Settings controls
and Explore rows with the new ones in the same checkout. Each process used fresh preferences and the
warmed 1440 × 900 `--settings-times` check above. Times are medians.

| Operation | Before | After |
|---|---:|---:|
| First open, through layout | 11.32 ms | 11.35 ms |
| Reopen, through layout | 5.14 ms | 5.13 ms |
| First search per process, through layout | 36.33 ms | 37.78 ms |
| First letter across all 24 searches, through layout | 15.67 ms | 7.54 ms |
| First letter across all 24 searches, through idle | 49.05 ms | 30.13 ms |
| Later letters, through idle | 2.98 ms | 2.47 ms |
| Clear search, through layout | 2.18 ms | 2.01 ms |

The first search per process took 76.61 ms before and 163.83 ms after through idle. Three of eight
runs before and four of eight after had a dispatcher gap over 150 ms after layout. Those searches
finished in 246–258 ms. The remaining first searches finished in 69–81 ms.

Six more alternating pairs used `--offscreen --no-elevate --scan . --scan-test times.txt --tree-times`.
The median of each run’s eight timings for opening a 300,000-file folder went from 20.45 to 20.46 ms,
and closing it went from 5.49 to 5.56 ms. Both versions reached the last file with 105 row objects.
After scrolling back, the check waits for the selected folder to appear before timing its collapse.

#### Earlier Settings comparison

The original section-based implementation built every section on the first letter and laid out the
remaining groups together after the first screen. A single letter could match a setting, and word
prefixes of two or more letters were highlighted. The following measurements compare that implementation
with the Settings page it replaced.

On 7 December 2026 the developer copies before and after this change, on the same work, opened Settings seven
times each from Home, then typed "t", "th", "the", "them" and "theme" into its search box and emptied it, three
times over. Each ran in an offscreen 1440 × 900 window with empty app data, eight fresh processes per copy in turn
after a warm-up of each, with the code compiled ahead first (`--warm-up`), as it is a few seconds after SpaceTide
starts. Medians:

| | Before | After |
|---|---:|---:|
| First open | 71.0 ms | 24.0 ms |
| Each later open | 73.1 ms | 14.2 ms |
| First letter, results on screen | 81.4 ms | 80.3 ms |
| First letter, every section laid out | 85.6 ms | 152.4 ms |
| Each later letter, results laid out | 1.1 ms | 1.9 ms |
| Each later letter, marks done | 1.5 ms | 15.6 ms |
| Emptying the box | 69.0 ms | 18.6 ms |

Without the code compiled ahead (six processes each) the first open took 316.2 ms before and 57.3 ms after, later
opens 45.8 ms and 8.2 ms, and the first letter showed its results in 92.8 ms and 78.0 ms, with every section laid
out in 99.8 ms and 114.7 ms. The copy before had no marks: the time after a later letter is marking. Marking every
place a word was found, in the same pass as the search, had made later letters take 23.5 ms and the first 178 ms
before anything showed. Laying out every section with the first letter took 134.6 ms before anything showed (code
compiled ahead). Adding the other sections one at a time instead of together gave the same medians and drew the
window once for each. In four more processes the step that adds them held the window for 34 to 116 ms (median
46.6 ms over 12 first letters), and a key waited at most 120 ms while the page was finished. In 6 of the 24 first
letters above, the page took 0.3 to 1.8 s to be idle, the first search of a process in 5 of them.

Rebuilding and laying out General settings took 3.73 ms with checkboxes and 3.61 ms with switches in a
1250 × 860 offscreen WPF layout. These are the medians of three process medians per build, each with ten
warm-ups and 31 measured layouts using the default test preferences.

### Typing in Search

Search waits after the last edit for as long as its last search took, up to 200 ms (below). Editing cancels an
active search immediately.
The previous results stay visible until the new ones are ready. Clearing the box, choosing a recent
search or pressing Enter skips the delay. The list prepares paths and highlighted names as rows
scroll into view.

An offscreen WPF window searched a saved index of 15.8 million files and folders. Five letters
were entered 155 ms apart. Each build ran in three fresh processes, four bursts per process, with
build order reversed between comparisons. Each burst returned the same 1,005 matches and displayed
1,000 rows. These are medians across the 12 bursts per build.

| Measurement | Previous | Updated |
|---|---:|---:|
| Searches started per five-letter word | 5 | 1 |
| Longest delay handling a scheduled edit in each burst | 31 ms | 1.5 ms |
| Process CPU time across all cores per burst | 1,563 ms | 78 ms |
| Last edit to results laid out, including the typing delay | 176 ms | 234 ms |
| Clearing the box to empty results laid out | 121 ms | 4.5 ms |

For the first word after opening the index, the final list took 177 ms after the last edit in the
previous build and 327 ms in the updated build. The previous build had already searched shorter
prefixes while typing. On repeat bursts the corresponding medians were 168 ms and 227 ms.

Since then the wait follows the search (`TypingPace`): as long as the last search took, up to 200 ms, and none at
all when it took under 40 ms. The search still starts after the keys already waiting
(`DispatcherPriority.Background`), and a slow one, such as one over the index above, still waits for a pause. The
other boxes whose every change starts work do the same, each up to its own earlier wait of 140 to 350 ms: Largest
files, Recover, Rename's files, Move and sort, Find files, File history and the permissions report.
`--typing-times` (developer copy) types a word a key every 120 ms, eight times, and times the last key until its
results are laid out. The median of rounds 2 to 8, the builds in turn:

| Box, word and scan | Before | After |
|---|---:|---:|
| Search, "report", C:\Windows | 216 and 217 ms | 27 and 28 ms |
| Search, "report", C:\ (6.9 million entries) | 219 ms | 29 ms |
| Search, "e", C:\ | 238 ms | 46 ms |
| Largest files, "report", C:\Windows | 274 and 276 ms | 72 and 36 ms |

The longest a key waited to be handled stayed 0.1 to 0.3 ms in both builds.

For the "Clear filters" label in Largest files, `--typing-times` entered `sample` with Video selected
on the same 298,073-entry demo scan at the minimum window size. Across two processes per build, the
median time from the last key to laid-out results was 5.1 and 4.6 ms before, and 4.5 and 15.6 ms after.
The combined medians were 4.9 ms before and 5.3 ms after.

### NTFS reads, Search and Explore

The standard SSD scan plan uses 256 KiB windows and trims each run of occupied windows to the first and last
clusters it needs. Adjacent occupied windows share a read. Rotating disks keep 4 MiB windows to limit seeks.
A full scan commits each chunk's name offsets in record order. A refresh adjusts only the records it reread.

Search checks a pattern such as `*.mp4` from the end of each name. A search inside a small folder visits its
descendants directly. For broad queries, workers select their own top results before the final merge. When ordering
by folder, the search can discard later hits from a folder once its path falls beyond the cutoff.

Explore resolves repeated path lookups in a wide folder through a case-insensitive index. It builds the index
only after lookups have examined the equivalent of two full child lists and invalidates it when the tree changes.
With empty folders hidden, drawing a collapsed folder stops at the first child it can show. Clicking its
chevron still sorts the children in the chosen order.

On 4 December 2026, original and optimized developer builds ran in alternating order on a 32-thread Windows 11
desktop with an NVMe SSD.

| Operation | Before | After | Speedup |
|---|---:|---:|---:|
| Full Fast scan of the live system drive, 5.19 million MFT records | 978 ms | 909 ms | 1.08× |
| File-backed MFT with scattered islands of live records | 60 ms | 24 ms | 2.5× |
| Same sparse MFT scanned from memory | 42.5 ms | 12.5 ms | 3.4× |
| File-backed MFT with nearly every record in use | 93 ms | 95 ms | 0.98× |
| Find `*.mp4` across 3 million names | 9.05 ms | 2.70 ms | 3.4× |
| Find `setup !*.dll` across the same scan | 12.3 ms | 5.0 ms | 2.5× |
| First search inside a folder of 891 files, including scope setup | 0.650 ms | 0.048 ms | 13.5× |
| Resolve 500 paths in a 50,000-file folder, including index construction | 395 ms | 4.98 ms | 79× |
| Click Explore's Name header with a 300,000-file folder collapsed and empty folders hidden | 48.9 ms | 2.02 ms | 24× |

The live drive figures are medians of six full scans per build using `--bench C:\ --method mft --repeat 3`.
The scanner read 4.44 GiB before and 3.97 GiB after. In a separate live `--find "*.dll" C:\Windows\System32 --top 20`
comparison, the search after scanning took 79–170 ms before and 11–19 ms after. All four runs counted 4,760
matches and returned the same 20 paths. The preceding drive scans took 1.5–1.6 s before and 1.4–1.5 s after.
The elevated scan accounted for 100.00% of used space. Four live Fast refresh rounds found zero wrong entries
in the comparison with a fresh full scan. The diagnostic separately reported active writes Windows had yet to journal.

The file-backed figures are medians of ten warm runs per build using
`--bench-mft --records 1000000 --repeat 5 --file <folder>`. With `--sparse`, 49,083 names were in use.
The new reader requested 76.2 MiB, down from 976 MiB. The benchmark compares the file-backed tree entry by
entry with a memory scan that reads the entire index. The dense test read 977 MiB in both builds.
In a second dense-only comparison, two runs of seven timed scans each gave medians of 90 and 94 ms before
and 91 and 90 ms after. Dense scan times varied by more than the difference between builds.

`--bench-search` times searches five times per process. The table uses the middle of two process results per
build. The path lookup timing starts with an empty index and visits 497 distinct paths. The Explore timing uses
`--scan demo --scan-test times.txt --tree-times --offscreen --no-elevate` and includes WPF layout. An ordinary first page of 250 children
also opened in 21–23 ms before and about 21 ms after.

### Full NTFS scans on the live system drive

Large NVMe indexes with gaps use up to 32 outstanding 128 KiB reads per worker. The scanner consults the
allocation bitmap in 16 KiB windows. Windows can fill other buffers while a worker parses a completed read.
Each scan reads the current index layout and verifies the physical disk against the mounted volume. A chunk
that crosses extents still goes through the run-list reader, including zero filling for sparse extents.
Cancellation drains outstanding reads before their buffers are released. Dense indexes retain large sequential
reads. Applying hard links now visits the grouped records directly, and workers capture folder state in disjoint
ranges while preserving record order for the next refresh.

On 4 December 2026, three comparisons ran on the live C: NVMe system drive with 5,186,048 MFT records and
25 extents. Each comparison used all six orders of the three builds. Each process ran
`--bench C:\ --method mft --repeat 3`, giving 18 complete wall times per build, including the first run
of every process. The original and previous columns are the builds that had earlier measured 978 and 909 ms.
The live drive changed during testing. Comparing builds within each row accounts for much of that variation.

| Median full scan | Original | Previous | Queued reader | Speedup over original |
|---|---:|---:|---:|---:|
| First comparison | 1,085 ms | 1,013 ms | 890 ms | 1.22× |
| After protecting dense indexes from small-read overhead | 1,092 ms | 1,061 ms | 898 ms | 1.22× |
| Final build, including the small-transfer check | 1,235 ms | 1,122 ms | 987 ms | 1.25× |

| Final comparison, median by phase | Previous | Final |
|---|---:|---:|
| Locate the MFT and read its allocation map | 296 ms | 301 ms |
| Read and decode the records | 658 ms | 541 ms |
| Apply hard links, save refresh state and check parents | 37 ms | 26 ms |
| Build the tree | 63 ms | 59 ms |
| Post-scan garbage collection | 41 ms | 30 ms |
| Index bytes read | 4.10 GiB | 3.89 GiB |

The fastest final full scan in that comparison was 936 ms. In seven separate probes the first 64 KiB MFT
read on a newly opened mounted-volume handle took 265–294 ms. A second read on the same handle took
0.04–0.11 ms. Separately, the fastest transfer of the planned live MFT ranges took 517 ms with decoding
and tree construction removed. The 489 ms full-scan target remained out of reach in these tests.
Trials included synchronous and overlapped reads, varying request sizes and queue depths, reading distant
ranges in turn, Windows I/O rings with registered buffers, and changing when journal history was read.

Two scans through the window painted final results after 1,028 and 1,042 ms with the final build, against
1,233 and 1,137 ms with the previous build. The elevated used-space check reported 100.00%. Four live
refresh rounds found zero wrong entries against a fresh full scan after accounting for concurrent changes.
File-backed comparisons on 300,000-record dense and sparse indexes matched the memory reference entry
for entry. Dedicated fixtures also cover reads crossing fragmented and sparse extents, cancellation with
requests outstanding and a short read at the end of the backing file.

#### Tree construction, hard links and first-scan allocation

On the same C: drive, a later comparison on 4 December tested three more changes. Large trees bucket node IDs
by parent before building the child lists. Each worker writes its own slices, in the original node order, using
the array that the breadth-first traversal will need next. Hard-link grouping gives counters only to groups of
16 record numbers containing a link. When at least a quarter as many extra names as records are present, it
uses direct indexing. A queued scan without a previous name-size hint starts with room for four million
characters. At the first growth it estimates the total from the bytes read so far. An underestimate still
grows normally, and later scans use the measured name count.

Two six-build trials rotated the order of the executables, with six new processes per build and three full
scans per process. The first trial crossed the tree change with ordinary allocation, early allocation, and
early allocation with bounded page touching. Median repeat scans took 703.5, 712 and 715 ms respectively with
the new tree. The second trial compared individual changes and combinations. The previous queued reader took
743.5 ms overall, the new tree and link grouping together took 738 ms, and adding the name-pool estimate
brought the median to 692.5 ms. Separately, across six fresh processes per method, estimating at four million
characters took 816 ms compared with 840 ms for the previous allocator.

The final comparison repeated all six orders of three builds. Each column below contains 18 full scans
of 5,186,048 records, including the first scan in each process. The original column uses the same executable
that previously measured 978 ms. Comparing the three in the same session accounts for changes in drive load.

| Median on live C: | Original | Previous queued reader | Final |
|---|---:|---:|---:|
| Full scan, including memory cleanup | 905.5 ms | 722 ms | 700.5 ms |
| First full scan in a new process | 1,012 ms | 832 ms | 803.5 ms |
| Repeat full scan in the same process | 897 ms | 716 ms | 692 ms |
| Read and decode the MFT | 691.5 ms | 523 ms | 524.5 ms |
| Resolve links, save refresh state and check parents | 38 ms | 25 ms | 17.5 ms |
| Build tree, including child lists | 50 ms | 52.5 ms | 39.5 ms |
| Build child lists alone | 17 ms | 17 ms | 6 ms |
| Post-scan garbage collection | 39.5 ms | 28 ms | 26.5 ms |

The fastest final scan took 685 ms. On four offscreen scans per build through the window, median
click-to-painted-results time fell from 844 to 822 ms. All 54 final comparison runs accounted for 100.00%
of used space and reported zero orphans. The resulting tree matched an independent traversal of 4,103,402
reachable entries, and four live refresh rounds reported zero wrong entries against fresh full scans after
accounting for concurrent changes.

Two read-only profiles transferred the planned 4.20 GB in 522–527 ms with decoding and tree construction
removed, already above the 489 ms end-to-end target. Timed regions of the MFT differed in throughput.
Alternating the slower regions or tuning request size by region gave little benefit. Completion-port batching,
CPU affinity and a per-worker filename cache also failed to produce a repeatable full-scan gain. A separate
trial of Windows' bulk file-layout query took 2.52 seconds to return the first 677,662 entries with the
requested metadata. Enumeration was still in progress.

### Building and reading the scan index

SpaceTide keeps the live index in arrays and saves it in compressed blocks in a binary `.scan` file.
The comparisons below used alternating developer builds on 4 December 2026. The saved C: index had
5,357,436 slots and occupied 83,912,261 bytes in both builds. The live C: drive continued to change during testing.

| Operation | Before | After |
|---|---:|---:|
| Build the tree during the first live C: scan in a process, four processes per build | 67 ms | 54 ms |
| Open the existing saved C: index, six warm loads per build | 117.3 ms | 88.6 ms |
| Save the index after sparse size and timestamp edits, six saves per build | 243.7 ms | 123.9 ms |
| Save after editing every third file, six saves per build | 243.5 ms | 165.3 ms |
| Launch the app, reopen the index and draw the page, eight launches per build | 502.5 ms | 486.5 ms |
| Resolve 75,000 paths from the existing C: index, including copying the full path strings | 32.9 ms | 28.2 ms |
| Run 38 filename searches and refinements on a freshly built live C: index | 412.0 ms | 229.5 ms |

When a large tree has spare allocation capacity, workers copy the oversized arrays while other workers build its
child lists. Splitting the largest copies into ranges and building child lists concurrently worked best together.
On reopening, folders at the same depth can calculate their recent-byte totals in parallel. The reader checks
the cached child lists, including repeated children. On saving, samples identify compressed blocks worth trying
again. SpaceTide decompresses each candidate and compares every byte with the current data before reusing it.
A fresh C: save took 240.1 ms before and 225.1 ms after. A different compression format reduced the file size
in one trial, but the compatible improvements gave faster reads of existing scans.

Path lookups now build the string backwards in one walk from the node to the root. For repeated filename
searches, a scan can retain up to four complete word-match lists, at most 2 MiB of node IDs in total.
A longer required word can search the matching nodes from the shorter word. Searches still check all their
conditions and rank the results. A tree edit invalidates the lists. On live C:, the first broad search for
`r` took 31.7 ms before and 31.3 ms after. Refining `rep` to `repo` fell from 7.12 to 0.83 ms. The
live comparison checked totals and ranking for 152 searches across both builds.

The final combined build and the starting build each ran 12 full C: scans, three per process, with
the build order reversed between pairs. The median first scan fell from 852 to 810 ms, including
71.5 to 55.5 ms for building the tree. Repeat scans went from 704.5 to 698 ms. Across all 12 scans
per build the medians were 717 and 714 ms. Reading and parsing the MFT alone took a median 543.5 ms
in the final build. The full scan stayed above the 489 ms target.

### Checking deleted files

| Operation | Before | After |
|---|---:|---:|
| Repeat full undelete scan on live C:, phase-selection trial | 878 ms | 836.5 ms |
| Examine 1,000 small nonresident files | 32.15 ms | 10.91 ms |
| Examine 384 fragmented or damaged files of mixed sizes | 43.47 ms | 21.86 ms |
| Examine one erased 66.4 MiB file | 37.80 ms | 24.44 ms |
| Find unavailable ranges for 512 selected files among 200,000 overlapping extents | 324.10 ms | 1.78 ms |
| Same selected files with a long extent spanning the test volume | 315.54 ms | 3.89 ms |

Every live scan in the 36-scan phase-selection trial read the entire 5.31 GB MFT. The scanner reuses
scratch storage when parsing runs and counts allocation bits a machine word at a time. On a large direct
NVMe scan with at least 24 logical processors it can use 12 readers. Optional readers can add up to 32 MiB
of buffers on this drive. The small-file content checks use buffers sized to the file and ask for a fresh
allocation map. Across 5,481 generated files, the compared builds agreed on verdicts, bytes and damage ranges.

The classifier already sorts extents by physical cluster. When files share extents, it keeps that order and
records the furthest end of each block of 64 runs. This lets an inspection skip blocks that cannot overlap a
file. The comparison tested this scheme against both a linear scan and a tree of block maxima. The inspector
also checks runs appended during FAT reconstruction and crowded extents that the bounded classification sweep
could have missed. The 512-file timings measure ownership checks alone.

In the same final comparison, each build also ran 12 full undelete scans on C:. The median fell from
918.5 to 859.5 ms across all runs, and from 903.5 to 851 ms for repeat scans. Separate end-to-end
recovery checks used 18 test files per trial. On C:, record reuse left none recoverable in the first
trial and 12 recoverable on an immediate retry. On F:, all 18 were recovered. Every file reported
as recovered matched the original bytes.

### Finding duplicates and verifying selected copies

| Operation | Before | After |
|---|---:|---:|
| Find duplicates among 2,176 small files on an NTFS SSD | 27.98 ms | 8.46 ms |
| Find the same groups across four selected roots | 37.26 ms | 11.50 ms |
| Compare 4–12 MiB files with matching headers and trailers | 49.82 ms | 18.15 ms |
| Compare genuine medium-size duplicates | 27.76 ms | 26.38 ms |
| Compare files with distinct ends | 14.76 ms | 12.24 ms |
| Verify 512 small pairs byte for byte before taking action | 60.96 ms | 15.28 ms |

The finder comparison used four fresh processes per build per workload, with five searches per process and
reversed build order. The table uses the 16 repeat searches per build. The first-in-process distinct-ends
control took 33.94 ms before and 38.78 ms after. All 200 searches returned the expected sets of paths.
On ordinary local NTFS SSD reads, SpaceTide can hash a file of up to 128 KiB in one open. When at least
eight medium-size candidates have the same size and end samples, a midpoint sample can rule files out
before the full read. This reduced content checked from 931 to 277 MiB in the common-ends test.
Direct-drive reads retain their existing verification.

Left-aligning the duplicate marking controls and keeping the copy actions at the right reduced the footer's
median layout time from 13.4 to 7.9 µs. The WPF check measured and arranged the same footer at two alternating
widths with the copy actions hidden and visible, in two fresh processes per build and seven batches of 5,000
layouts per process.

Before removing a selected copy, the verifier opens both files afresh, checks their identities and lengths,
and compares through end-of-file. One verification batch reuses two buffers sized to the files seen so far.
The comparison included equal files and same-length files differing in the middle or at the last byte.

### Operations taking over 300 ms

On 4 December 2026 the developer builds were compared on the same 32-thread Windows 11 PC.
The starting build already included the NTFS, index, duplicate and undelete changes above.

**Export from an existing scan.** The file list and recursive Explore report share an ordered
CSV writer. For large exports the traversal groups node IDs, then workers resolve paths, format
local dates and invariant byte counts, and encode separate UTF-8 blocks. Successive siblings
can share a path prefix. One writer appends the blocks in request order. If long paths fill
a block, the writer streams its remaining rows before appending the next block. Small reports
write directly. The comparison also tried formatting in one thread, parallel character buffers,
and resolving all paths on the traversal thread.

| Export operation | Starting build | Final build |
|---|---:|---:|
| Write the recursive report to SSD, 2,520,001 generated rows (392 MB) | 2,780 ms | 448 ms |
| Write a selection of 2,400,000 files to SSD (342 MB) | 4,222 ms | 404 ms |
| Generate the recursive report from an existing C: index, 3,472,538 rows (602 MB) | 3,667 ms | 294 ms |
| Generate its file selection, 2,963,016 rows (506 MB) | 3,598 ms | 195 ms |
| Generate its folder totals, 509,522 rows (72 MB) | 789 ms | 87 ms |

Each column is the median of four fresh processes in alternating build order, after the scan was
available. The SSD timings include closing the output file. For the C: timings a counting stream
discarded the bytes in memory so personal paths stayed on the machine without writing a report.
Separate SHA-256 checks matched for every complete report from both datasets, including the header,
row order, quoting, dates and byte counts.

**Growth.** A loaded snapshot now retains the position of each folder. Comparisons use those
positions to find rows and mark parents whose change a child explains. Only displayed rows need
full change objects. On 307,801 generated folders the historical-to-current comparison with
sparse changes took 466 ms before and 275 ms after. Including the history load, the result was
ready in 610 and 411 ms respectively. With dense changes, time including loading fell from 707 to
457 ms. Comparing two saved scans, including both loads, took 458 to 290 ms for sparse changes
and 543 to 411 ms for dense changes. Each result is the median of two observations per build in
reversed order. Both builds returned the same 603 sparse or 109,801 dense rows in the same order.

**Previous** and **Next** display one batch of up to 40 matching folders. Every page uses the same
comparison totals and bar scale. A filter or comparison change returns to page one. With 109,800
generated changes, filtering and laying out page one took 30.6–32.1 ms before and 30.0–32.5 ms after.
The click to append 40 rows took 16.7–17.7 ms. The click to switch pages took 13.0–14.1 ms. Each range
spans four alternating-run medians, with eight warm WPF layouts per run.

**Search and Largest Files.** A broad regular-expression search retains one byte per index slot for
the last expression. The byte records its match rank or a miss. Sorting, changing filters or using
the same expression in Largest Files can reuse that work. Untested slots are evaluated on demand,
timeouts stay eligible for retry, and editing the index invalidates the result. For a new expression
with a backreference on a broad scan of at least a million entries, the workers can use the compiled
.NET matcher. In the compilation trial on three million generated entries, the first repeated-character
search took 494 ms before and 267 ms after. A first repeated-word search went from 915 to 494 ms.
If a sample finds recurring names, workers share a 1 MiB table during that search. A hash hit must
match the entire name exactly before its rank is reused. On 1.8 million unique generated filenames,
timing this additional check changed the median by about 1%.

In a separate four-process comparison on the saved C: index, the first repeated-word search took
1,894 ms before and 1,054 ms after. Changing its sort took 1,927 and 10 ms. Opening the Largest
Files list with that same expression took 1,714 and 5 ms. A first repeated-character search fell
from 630 to 298 ms. Both builds matched the same complete sets
of file and folder IDs. The top 1,000 had identical sort keys, including ties, and Largest Files
returned the same ordered IDs and byte totals.

**First search on the saved C: index.** Two instrumented fresh processes searched
3,301,149 eligible entries for `(?<word>[a-z]{3,})[._ -].*\k<word>`. Preparing the reachable
entries took 25–29 ms, copying the packed filenames took 21–22 ms, and merging and sorting
the results took 5–7 ms. The parallel matching phase alone took 1,014–1,113 ms. Sharing exact
filenames across folders still left 1.42 million calls to the .NET regex engine per search.

We tested three ways to reduce that work. Screening names for a repeated three-character
sequence took 1,206–1,894 ms. Requiring the sequence immediately before a separator to occur
again after it took 155–160 ms, including full regex checks of the survivors. The final matcher
finds the longest suffix of each capture run that repeats after its separator. The separator
and capture classes must be disjoint. This gives the first match position and length that
Search uses to rank results, including the difference between greedy and lazy gaps. For a
single captured character followed immediately by a fixed number of references, a run of
equal characters gives the exact span. Both read the existing name buffer directly. Other
expressions, Unicode names, names containing a line feed, and names over 255 UTF-16 units
can use the normal bounded .NET engine.

A sample of up to 512 eligible names decides whether to prepare a packed fallback string.
If at least 5% need the regex engine, broad searches can also compile the fallback and reuse
results for identical filenames. On 1.3 million generated files with recurring names, 95% of
them non-ASCII, the first repeated-word query took about 355 ms with a separate string per
fallback. It took 21–55 ms with this selection. ASCII names in the same scope still use the
direct matcher.

Four fresh processes per build and operation, interleaved on the same saved C: index, gave
these medians. Each query was the first one in its process. Windows' filesystem cache remained
active. Search timings include query setup, visiting the index and selecting the first 1,000.

| Operation | Previous | Final |
|---|---:|---:|
| First repeated-word search | 1,046 ms | 58 ms |
| Open the saved index and complete that first search | 1,254 ms | 178 ms |
| First adjacent-repeat search, `(.)\1\1` | 328 ms | 58 ms |
| Open Largest Files with the repeated-word expression as its first query | 913 ms | 58 ms |
| Search window, last typed character to visible results | 1,197 ms | 254.5 ms |
| Search window, click the recent query to visible results | 1,066 ms | 119 ms |

The last-character timings include the 120 ms typing delay and WPF layout. All four final runs
finished in 237–270 ms. The window bound 1,000 rows and laid out 32 visible rows in a
1,200 × 840 viewport. The repeated-word and adjacent-repeat searches returned the same
37,954 and 163,998 entries respectively, verified by hashing all matching node IDs. Both
builds had identical relevance and size keys across the top 1,000 and identical ordered
Largest Files IDs and byte totals. Fully tied Search rows retain their existing unspecified order.
Against .NET, the first-match offset and length agreed for 13,203,900 real and 2,196,112
generated comparisons handled by the direct matcher.

**Standard folder scans on NVMe.** On fixed nonrotating NTFS NVMe drives, workers can open
children by name relative to a retained handle for the first folder with at least 1,024
subfolders. Previously one worker opened thousands of children before publishing the listing.
In 96 interleaved full scans with eight workers, changing the query buffer separately offered
no consistent advantage. Retaining the parent with the original buffer brought the first
usable WinSxS listing from 73 to 40 ms in a fresh process and from 44.5 to 13.5 ms on repeat.
Full WinSxS scans went from 633 to 583 ms fresh and from 571 to 545 ms on repeat.
Full `C:\Windows` scans went from 696 to 648 ms fresh and from 617 to 579 ms on repeat.
Two live journal refreshes compared 4,197,048 and 4,221,534 entries with full scans and found
zero missing, extra or stale entries. In the integrated run the journal showed that 102 folders
had changed again since refresh, so the verifier excluded them from that comparison.
Five cancellation trials confirmed the retained handle was closed.

**Comparing two saved scans.** Growth builds the earlier path lookup while reconstructing
the later scan. It compares the later folder arrays directly and verifies large keyframes in
parallel. Four interleaved samples per build on the same 307,801-folder histories included
both loads. Median comparison time went from 354 to 159 ms for sparse edits and 375 to
230 ms for dense edits. In the themed Growth view the dense comparison took 433 ms before
and 301 ms after, from selecting the saved point to laying out the first 40 rows. The ordered
results agreed for all comparisons, including mixed legacy and current histories.

**Organize preview.** The planner checks folder existence and volume roots through concurrent
caches valid for one plan. When numbering collisions, workers can resolve different filename
families independently. All names that could compete for the same numbered destination stay
together in input order. A collision-free plan can skip the numbering work. On 20,000 generated
files across 20 folders, the first preview for flattening the folders and numbering 19,000
collisions took 395 ms before and 227 ms after, including the metadata refresh. Repeat previews
took 353 and 182 ms. All 108 planning passes agreed on rows, notes, destinations and move order.
The comparison only previewed changes.

An offscreen run on a 263,734-entry Windows folder also timed opening pages and interacting with
Explore. The slowest measured first page was Explore at 247 ms. Its twelve charts took 2–34 ms
from click to draw on that run.

### Add files or folders row layout

Two before-and-after runs of the developer build on the same two visible scratch results measured 100 WPF
layout passes. With the status on a second line, Delete took 5.2–5.3 ms and Rename took 7.8–9.2 ms.
With the Status column, Delete took 5.5–5.9 ms and Rename took 8.1–8.5 ms. These timings cover row layout.
The finder check verifies equal row heights, status placement and selection in both dialogs.

### Action log menus

The Action log builds copy commands for the row where the menu opens. With the same 50 synthetic entries and
the developer builds run in turn, opening and laying out the log took a warm median of 69.6 ms before and
68.2 ms after in the dark theme, and 67.9 ms before and 67.8 ms after in the light theme (20 opens each).

### Menu placement and submenu pointer input

Explore uses compact right-click menus for the tree and charts. In a 1600 × 1050 window at 100%,
the demo Camera Roll treemap menu went from 253 × 801 to 235 × 517 pixels. It kept all 24 rows
and five separators in order. Standard rows went from 31 to 20 pixels, including the full pointer
target. Toolbar dropdowns keep their usual spacing and layout previews still have room for the diagrams.

The developer builds opened that menu on isolated desktops, timed from construction to dispatcher idle.
With 220 ms between openings, the first open took 40.2 ms before and 39.5 ms after. The next 14
opens had medians of 31.0 and 26.4 ms. Back-to-back reopening was more variable and slower with
the compact menu. Across three alternating processes per build and 90 repeat opens each, the medians
were 17.1 and 25.0 ms. These timings include native popup creation and do not establish a speedup.

Each time a dropdown opens, SpaceTide measures the space between its control and the edges of the
window. It opens below the control if it fits, otherwise on the side with more space. Right-click menus
use the click as their starting point. Submenus open to the right when possible and switch to the left
near the window edge. Long menus scroll. Windows can still flip a popup when the window is partly offscreen.

Recover and Changes share a calendar. Choose a month directly, or choose or type a year and then
pick a month. Browsing leaves the filter alone until a day is chosen. Changes indexes the days with
saved scans when the calendar first opens, skips empty months and keeps the time choices for each day.
All three views reuse the same buttons. On opening, the selected day receives keyboard focus directly.

Two developer builds opened Recover's **From** calendar on isolated Windows desktops in a 1366 × 870
demo window at 100%. The test timed the calendar button click through dispatcher idle, with 350 ms
between openings. In old, new, new, old order, the first opens took 44.7, 34.1, 35.8 and 47.4 ms.
Across 30 repeat opens per build, the median went from 11.5 to 8.3 ms and the slowest from 117.3
to 73.3 ms. These times include Windows creating the popup.

The developer copies opened **Add a rule** at 1366 × 870 on isolated Windows desktops, alternating
three fresh processes per build. After a six-second settling period, the median time from pressing the
button to WPF becoming idle was 195.65 ms before and 191.55 ms after on the first open. Across 30 more
opens per process, the medians were 10.08 ms and 9.67 ms. These timings include WPF menu creation.
Starting the same test immediately, with the builds in reverse order and no other tests running, gave
208.37 ms and 209.47 ms for the first open. Both builds spent about 200 ms per open early in startup.
The timing differences are too small and variable to claim a speedup.
The placement check also moves the rules above the list and verifies both directions, scrolling to the
last variable and opening submenus at the right edge.

The shared submenu style gives the six-point gap enough opacity for Windows to route the mouse through it
to the submenu. The `menu-gaps` diagnostic checks that both Windows and WPF see the submenu under the
pointer in the middle of that gap. The check fails with the previous style and passes with the new one.

On the 296,109-file demo at 1500 × 882, opening **Tree options → Units** and waiting for WPF to become idle
took a median of 20.39 ms before and 18.83 ms after on the first open. Reopening took 9.02 ms before and
6.96 ms after. The developer builds ran in alternating order with three fresh processes per build, each
opening the submenu once and reopening it 30 times.

### Executable contents and memory under load

On 5 December 2026, matched clean Release builds measured **2,199,040 bytes before and 2,185,216
bytes after**, a saving of 13,824 bytes (0.63%). The comparison includes the same concurrent workspace
changes on both sides. Applying the same optimization to the checkout at the beginning of the pass
reduced the executable from 2,177,024 to 2,163,200 bytes, also 13,824 bytes. The later optimized
executable breaks down as follows.

| Part of the executable | Bytes | Share |
|---|---:|---:|
| .NET metadata, including string literals | 994,760 | 45.5% |
| Method instructions (IL) | 939,834 | 43.0% |
| Managed resources, including compiled WPF layouts | 142,328 | 6.5% |
| Native Windows resources, including the icon and manifest | 24,728 | 1.1% |
| Method headers, exception tables, PE headers, alignment and other data | 83,566 | 3.8% |

The metadata includes 282,928 bytes of string literals. UI views, controls and the main UI namespace
account for 532,418 bytes of instructions. Code-built views share the conversion of whole-number
layout measurements to WPF thicknesses and the common text-label setup. Theme changes reuse frozen
brushes between charts and WPF resources. Theme contrast and highlight selection avoid temporary
collections. Both builds contain the same compiled WPF resources and target AnyCPU and .NET Framework 4.8.

| Operation | Median time before → after | Memory before → after |
|---|---:|---:|
| Fresh cache save, 1.55 million files with repeated names and allocation sizes | 33.93 → 32.52 ms | 39.44 → 18.79 MiB peak managed heap growth |
| Fresh cache save, same shape with varied names, sizes and timestamps | 82.16 → 82.04 ms | 83.07 → 76.99 MiB peak managed heap growth |
| Encode a full history snapshot from 150,000 input paths | 76.91 → 68.19 ms | 14.36 → 5.14 MiB allocated |
| Encode a delta for the same history | 2.15 → 1.87 ms | 0.63 → 0.37 MiB allocated |
| Check 900 small JPEGs during recovery | 10.46 → 9.73 ms | 80.55 → 25.63 MiB allocated |
| Check 900 small GIFs during recovery | 5.07 → 5.10 ms | 71.14 → 9.90 MiB allocated |
| Check 900 small text files during recovery | 1.18 → 0.37 ms | 57.10 → 0.55 MiB allocated |

Cache results are the median of seven process medians per build, with five warm operations in each
process and alternating build order. A full byte comparison verifies every shared compressed block.
Columns with a confirmed repeating pattern start with a smaller output buffer. Resaving the unchanged
scans took 26.23 → 27.74 ms and 65.44 → 64.61 ms, respectively. Fresh and reused cache payloads
matched the baseline byte for byte, including a deliberately changed value between sample positions.
Peak heap growth was sampled at one-millisecond intervals above the retained source tree.

On load, the largest raw block caps the scratch buffer each worker needs. On an eight-entry
cache, repeated loads allocated 0.92 → 0.74 MiB and took 0.09 → 0.10 ms. The same test took
3.12 → 3.42 ms on the 21,633-entry cache (5.45 MiB either way) and 62.12 → 62.26 ms
on the 1.55-million-file cache. Each figure is the median of seven process medians, each covering
seven warm loads. A 32-bit process also reopened the large cache with identical bytes and totals.

History results use seven processes per build. The sorted path array also holds the deduplicated paths.
Full snapshots encode their existing row order directly and the compressor reads the writer's buffer.
Compressed keyframes and deltas matched the baseline on mixed ASCII, Unicode, unpaired surrogates and
duplicate paths. Recovery results use five processes per build. Small files use buffers sized to the
input and repeated header checks use shared signatures. All 2,640 signature and content-kind
comparisons agreed, including truncated signatures and changed bytes.

With eight concurrent recovery workers checking 600 small images each, the median of nine fresh
processes per build measured the following. Peak working set includes the entire process.

| 4,800 recovery checks | Elapsed before → after | Allocated before → after | Peak working set before → after |
|---|---:|---:|---:|
| PNG | 9.43 → 3.19 ms | 334.01 → 37.37 MiB | 26.42 → 26.23 MiB |
| JPEG | 24.61 → 12.59 ms | 450.45 → 150.17 MiB | 26.94 → 26.60 MiB |
| GIF | 15.09 → 5.52 ms | 411.99 → 71.30 MiB | 27.04 → 26.29 MiB |

Both builds opened the same saved scan of 21,633 entries. In 20 alternating developer launches per
build after six warm-ups, median first frame was 419.5 → 414 ms and page drawn and idle was
469.5 → 465.5 ms. For adjacent before/after launches, median first-frame difference was −3 ms,
with a 95% paired bootstrap interval of −7 to 0 ms. Median working set was 107.45 → 107.20 MiB,
managed heap 16.0 → 16.1 MiB and private memory 112.25 → 111.85 MiB.

A separate test launched the actual Release executables on private Windows desktops. Across 16
alternating launches per build after four warm-ups, the main window first responded at 404.5 → 398 ms.
At 1.5 seconds the process working set was 111.52 → 111.54 MiB and private memory 116.04 → 115.85 MiB.
These measurements are from one Windows 11 PC.

### Release size, file types and multi-location memory

On 5 December 2026, two clean Release builds from the same working source measured **2,195,456 and
2,177,024 bytes**. The smaller executable saves 18,432 bytes (0.84%). Both target AnyCPU and .NET
Framework 4.8. The developer build still includes the screenshot actions and their sample recovery
results. The File types table now loads a compiled WPF template, and all seven sizes of the Windows
icon decode to the same pixels.

The table below uses a synthetic scan with one million files and 1,000 folders. Each time is the
median of five process medians per build, with seven warm operations per process and alternating
build order. Allocations are managed bytes across all workers.

| Operation | Before | After | Allocation before → after |
|---|---:|---:|---:|
| Classify one million filenames and get their short category labels | 64.81 ms | 11.61 ms | 194.36 MiB → under 0.01 MiB |
| Count file types across the whole scan | 2.60 ms | 2.11 ms | 0.13 MiB → 0.13 MiB |
| Count file types in a 41-file folder | 0.121 ms | 0.015 ms | 1.05 MiB → 0.02 MiB |
| Combine three locations into one scan | 19.64 ms | 15.10 ms | 95.81 MiB → 88.17 MiB |

The classifier looks up the extension directly in the original name. File types uses the same lookup
to group extensions. Narrow folders use a sorted list of file IDs. Broader folders use a membership
mask and scan only between the lowest and highest selected IDs. On another one-million-file scan,
counting a folder of 16,500 files took 0.47 ms before and 0.13 ms after. A 175,000-file folder took
2.03 ms before and 1.27 ms after.

When copying locations, each worker needs the starting name and child offsets for its own slice.
Storing those offsets once per 65,536 entries eliminated two temporary integers per entry. In five
separate processes per build, sampled peak managed heap growth during the copy fell from 95.81 to
88.17 MiB. The combined names, parent and child indexes, sizes, dates and totals matched byte for
byte. The comparison also passed in a 32-bit process and with the process restricted to one logical CPU.

With identical saved data for 21,633 entries, the median first frame came at 355.5 ms before and
353 ms after. The page was drawn and idle at 415.5 and 415 ms, with working sets of 112.9 and
112.7 MiB. Each build had its own profile, four warm-up launches and 16 measured launches. These
figures describe the test PC.

### Unmanaged file-backed scan arenas and idle memory

Previously, every `FileTree` and `MftState` held its columns (`Modified`, `Names`, `Parent`, `NameStart`, `Size`,
`Alloc`, `ChildList`, `Flags`, `NameLen`, directory indexes, and MFT refresh tables) as large managed arrays on the
.NET Large Object Heap. On a multi-million-file drive, reopening a saved scan kept 350–1,000+ MB of LOH arrays in
private working set; `SustainedLowLatency` during multi-drive scans disabled Gen 2 / LOH collection across the entire
scan so transient builders and `LiveScan` snapshots spiked to several gigabytes; and post-scan cleanup could run
before background cache saves finished, leaving the process around 2× baseline.

Each completed `FileTree` (including filtered views, combined multi-location trees, and reopened `SCCACHE8`/`SCCACHE7`/`SCCACHE6`
caches) and `MftState` now packs its columnar arrays into one contiguous unmanaged `NativeArena` (`Core/NativeMemory.cs`)
with page-aligned (4 KiB) column boundaries, backed by a `FILE_ATTRIBUTE_TEMPORARY | FILE_FLAG_DELETE_ON_CLOSE` file
mapping whenever the region is at least 256 KiB, Recover does not hold writes on the data or temp volume
(`AppData.WritesHeld || AppData.IsHeld(tempDir)`), and the temp volume has headroom (`> 2× size + 512 MiB`).
File-backed pages live in Windows' standby/file cache rather than private commit or private working set, remain
directly addressable at native pointer speed (`NativeArray<T>`), and can be released back to standby at any time via
`VirtualUnlock` (`FileTree.TrimWorkingSet()`). Smaller allocations and scans run while Recover holds writes fall back
transparently to `VirtualAlloc`.

Transient scan buffers (`TreeBuilder`, NTFS MFT sequence arrays, `BuildChildren`, `ResolveLinks`, large compressed
blocks in the fallback cache reader, and `ScanCache.ShareNames`) use deterministically disposed unmanaged buffers
(`NativeGrowBuffer<T>` on 64-bit `VirtualAlloc` with generous `MEM_RESERVE` ceilings for zero-copy in-place
`MEM_COMMIT` growth, and `NativeScratch<T>`), keeping large temporary passes off the LOH without NTFS temp-file
faults during scanning. Transient `LiveRecords` live-browsing snapshots copy columns in parallel and build into
`VirtualAlloc` (`preferFileBacked: false`) so mid-scan previews never create or delete temporary NTFS mappings while
a drive is being read. `ScanEngine` no longer forces `SustainedLowLatency` across full scans or refreshes, trims
inactive trees and completed `LiveScan` parts immediately, and clears `LiveScan` buffers when scanning finishes.
`Snapshots.Cache` stores reconstructed folder-history states via `WeakReference` and exposes `TrimStateCache()`;
`TidyUpLater` awaits both background cache saves (`_saving`) and history saves (`_historyWrites`), clears
`Snapshots.Cache`, compacts the managed heap once, unlocks file-backed arenas, and trims cold pages via
`SetProcessWorkingSetSize(-1, -1)`; both `RememberScan` and `QueueHistory` release their captured `FileTree`
references immediately on completion.

Two developer builds (before and after, Release executable size 2,619,904 → 2,657,792 bytes, +37,888 bytes) were timed
in alternating order on the same data (Windows 11, 32 logical CPUs, 64-bit):

| Measurement (alternating pairs, same data) | Before | After |
|---|---|---|
| **10,000,000-entry saved scan reopen (`--reopen-test --memory`)** | | |
| On screen | 184–188 ms | 158–180 ms |
| Startup managed heap | 367.2 MB | 10.1–10.2 MB |
| Startup private commit / working set | 606.8–611.8 / 552.6–557.8 MB | 110.5–111.5 / 108.5–109.3 MB |
| Private working set (before / after full GC) | 521.9–527.3 / 511.4–516.7 MB | 77.1–77.9 / 66.0–66.1 MB |
| Managed arrays ≥ 256 KB | 356.6 MB (16 arrays) | 0.0 MB (0 arrays; 356.6 MB file-backed arena) |
| **`C:\Windows` saved scan reopen (263,820 entries, `--reopen-test --memory`)** | | |
| First frame / page drawn and idle | 412–416 / 473–480 ms | 407–408 / 472–473 ms |
| Private working set (before / after full GC) | 99.7–100.1 / 87.1–87.5 MB | 72.7–73.1 / 62.7–63.1 MB |
| Managed arrays ≥ 256 KB | 20.0 MB (17 arrays) | 0.0 MB (0 arrays; 20.1 MB file-backed arena) |
| **`--bench-cache C:\Windows`** | | |
| Scan / save / load | 580–585 / 41–44 / 23 ms | 583–586 / 46 / 28–29 ms |
| Peak working set / peak commit | 133.1–145.5 / 151.1–162.0 MB | 107.9–108.2 / 102.8–103.0 MB |
| **`--bench-search` (3,000,000 made-up names)** | | |
| `setup` / `*.mp4` / `\.mp4$` regex | 1.0–1.1 / 2.1–2.3 / 20.4–20.9 ms | 1.0 / 2.1–2.2 / 19.5–23.8 ms |
| Peak commit | 562.9–565.6 MB | 438.9–439.1 MB |
| **`--bench-mft --records 2000000 --repeat 3` (1.91 GB synthetic MFT)** | | |
| Warm fastest run | 141–151 ms | 150–153 ms (`read+parse` 93–98 ms vs 97–102 ms) |
| Peak commit (including 1,955 MB synthetic image) | 2,368.2–2,368.3 MB | 2,218.4 MB (−150 MB scan overhead) |
| **`--bench-fat` (320,000 entries, exFAT / FAT32)** | | |
| SSD read / tree build | 95.3–97.3 / 4.1 ms (exFAT), 97.3–107.9 / 3.9–4.1 ms (FAT32) | 94.9–97.8 / 7.2–7.5 ms (exFAT), 98.7–103.7 / 6.9–7.2 ms (FAT32) |
| Spinning disk read / tree build | 130.4–131.3 / 11.6–11.7 ms (exFAT), 129.5–130.2 / 8.0–8.8 ms (FAT32) | 131.1–131.9 / 8.4–8.6 ms (exFAT), 127.7–128.6 / 10.0–10.6 ms (FAT32) |
| **Charts (`--demo --size 1500x882 --chart-times`, 296,109 files)** | | |
| Treemap / Icicle / Folder map / Kinds (first / revisit) | 38 / 2–3, 13–14 / 3, 9 / 3, 7–8 / 2–3 ms | 39 / 2–3, 13 / 3, 9 / 3, 8 / 3 ms |

In `--tray-test` on `C:\Windows`, private working set was 42.7 MB open (1 arena, 20.1 MB), 34.3 MB closed to the tray
(0 arenas, 0 managed arrays ≥ 1 MB), 36.1 MB after a background check while closed, and 51.8 MB reopened.

**Tried, and left out:**

- **File-backed `TreeBuilder` and `LiveRecords` snapshots:** backing transient `TreeBuilder` columns, MFT sequence
  arrays, or mid-scan `LiveRecords` previews with NTFS temporary file mappings added page-fault and copy-on-grow
  overhead during multi-million-file scans (`+0.5 s` on a single 10M-entry `TreeBuilder`, compounding across repeated
  live-browsing snapshots on large HDDs). Keeping transient scan buffers and live snapshots on fast 64-bit
  `VirtualAlloc` (with up to 2 GiB `MEM_RESERVE` for zero-copy growth), hoisting raw column pointers in
  `NtfsMftScanner.Parsing` and `DirectoryScanner`, parallelizing `LiveRecords` column copies, and disposing
  `TreeBuilder` concurrently with `FinishBuild` brought 2M-record `--bench-mft` within 2 ms of baseline (153 vs 151 ms,
  with `read+parse` and `totals` faster than baseline) while keeping finished `FileTree` and `MftState` arenas
  file-backed.
- **`GC.AddMemoryPressure` on deterministic `IDisposable` scan buffers:** reporting `NativeGrowBuffer` and `NativeScratch`
  bytes to the GC forced extra Gen 2 collections mid-scan (`FatBench` FAT32 SSD went from 0 to 1 full GC). Removing GC
  pressure from deterministically disposed buffers (keeping only gentle pressure on GC-finalized `NativeArena` instances)
  eliminated the extra pauses.

### Program size and earlier measurements

SpaceTide is one file for .NET Framework 4.8, which every Windows 10 and 11 has: nothing to install, and the
framework's own code is compiled to machine code by Windows ahead of time. The release build is already compiled with
optimizations, carries no debug information, and leaves out the tests, checks and screenshot modes (about a sixth of
the program). Measured on the PC of the rename figures (Ryzen 9 9950X3D, 32 threads) on 1 December 2026, while it was
in use, so each figure is the fastest and slowest of a few runs:

**Expanding Explore folders.** Choosing a drive or folder already in a scan makes that entry the root of the
visible tree. Its files stay in the original index. Explore keeps the direct child count when a folder opens and
removes the whole expanded branch in one list update. Sizes are recalculated
when the scan data or size metric changes.

Collapsing a branch in Treemap clears a selection that the tree will hide. This clears the highlight without
rebuilding the tiles. In two alternating developer runs of `--demo --view explore --chart-times` on the same
298,073-entry demo, the first Treemap draw took 112 and 38 ms before the change and 35 and 38 ms after.
Repeat draws took 4 and 2 ms before and 2 and 3 ms after.

**Switching panes inside a scan.** Explore keeps the folder you opened separately from the root used by Back and Up.
Search, Largest files, File types and the default duplicate search use that folder when you switch panes.
Cleanup filters the previously identified project build folders to the same location. Windows and app cleanup still
uses each category’s named locations. Changes follows the current drive or folder, reading that location’s own saved
scans and using the existing index for current sizes and recent activity. Selecting the combined scan restores the
combined history. F5 on Changes scans the location shown there and records it when scan history is on. On Drive
health the bar filters physical drives, and **Show all** clears the filter. Recover shows the selected search sources.
An empty Rename preview follows the current location. **Add locations** adds files to the preview, and the bar then
shows where those files came from.

In two alternating `--render-all` runs per build on the same generated 10,081-entry scan, Rename first opened in
36–37 ms before and 33–46 ms after. Changes first opened in 66–99 ms before and 63–77 ms after. These times include
the first layout of each pane.

In one `--render-all` run per build on the same 263,721-entry Windows folder scan, Changes first opened in
136 ms before moving its picker into the location bar and 93 ms after. Drive health first opened in 135 ms and
94 ms respectively, including the time to read the drives.

On a generated scan of 100,000 files, opening Largest files from a folder containing 40 files previously displayed
1,000 rows from the full scan. It now displays the 40 files in that folder. In three paired runs, the per-run medians
were 33–72 ms before and 28–41 ms after. Each median covers seven page openings on freshly built copies of the
same index, from the sidebar action through the populated list’s layout, after one warm-up.

The developer copy's `--scan . --scan-test times.txt --tree-times --offscreen --no-elevate` times the chevron
through the WPF list, including layout. In three alternating runs on the same generated folder of 300,000 files,
opening its first 250 rows took 23.7–24.2 ms before and 22.4–23.3 ms after. Folding those rows took 5.5–5.8 ms
before and 5.1–5.3 ms after. After showing 10,000 children, folding the folder took 32–42 ms before and 6.1–6.3 ms
after. The first-page figures are medians of eight warm interactions per run.

Explore’s Expand menu can show one to five levels or open the entire tree. The depth operation builds an index of
node numbers and levels in short, cancellable slices. WPF asks for row labels as they enter the viewport. In the
300,000-file check, scrolling straight to the last file took 184 row objects. Across three paired runs on that
fixture, median first-page expansion took 21.19 ms before and 20.60 ms after. Collapse took 4.84 and 4.53 ms
respectively. Folding 10,000 rows took 5.94 and 6.05 ms.

Opening a folder with its chevron exposes all its children in one scrollable tree. The tree inserts a range of
node numbers and creates row labels on demand. Selecting a file from a chart or another tool opens its
ancestors and scrolls to that file. The live scan’s folder listing also formats rows as they come into view.

On the 300,000-file fixture, three paired developer runs measured 28.8–52.2 ms to open the old 250-row
page and 25.4–36.0 ms to open the full folder. Collapse took 6.4–15.7 ms before and 7.0–9.1 ms after.
Each figure is a run median over eight warm interactions, including layout. Scrolling across the former
page boundary, to the middle and to the last file created 105 row objects in the expanded tree.

During a live scan, each location has an icon and a short status beside its name in Explore. The status updates
when the drive changes state, even between tree snapshots. Only scan locations use the extra visuals. In five
paired runs of the 300,000-file fixture, median first-page expansion was 24.72 ms before and 23.96 ms after.
Collapse took 5.79 and 5.47 ms, respectively.

The address bar shows each page’s working location. Selecting a row in Explore updates its chart and details.
Choosing a location changes the scope of analysis pages. A folder’s Largest files or File types action can also
narrow that tool directly. Explore’s tree can show logical size, allocated space, file count or the percentage of
its parent. Below the tree, **Units** sets the size unit and decimal places. **Show empty folders** changes
which rows appear. Both controls share their settings with **Tree options**.

In a scan of several drives or folders (**This PC**), Explore’s list follows the part the chart is in. A click on
G:\ in the list or the chart, a turn of the wheel, Overview’s usage bar or Show in Explore opens G:\ inside This PC:
the path reads “This PC > G:\” and the list shows G:\ alone. Before, the list kept every drive under that path, so
C:\’s root files looked like they were on G:\. Up, Back or This PC in the path list all the drives again, with the
folders that were open still open. Choosing G:\ in Change location makes G:\ the location itself.

The list for one drive is made again each time, and WPF lays out the new rows at once. Two alternating runs per
build of `--tree-times` (two drives, median of 8, with the charts) timed going into one drive and back. With the
drives open, it took 1.2 ms in and 1.4–1.5 ms back before (the list did not change), and 3.8–4.2 ms in and
6.0–6.6 ms back after. With a folder of 150,000 files open on each drive, it took 1.1–1.2 ms and 1.3–1.4 ms before,
and 28–31 ms and 30–32 ms after. Opening the 300,000-file folder took 19.5–22.4 ms in the same runs.

On the 296,109-file demo at 1040 × 640, the median time to open a chart across all 13 charts was 14 ms with
the read-only footer and 13 ms with the controls. Revisiting a chart took 5 ms and 3 ms respectively
(`--chart-times`, one run per build).

Explore keeps the chart controls inside the chart pane. Layout can dock any chart on any edge of the file
browser. The grid remembers the tree width and divider height for each arrangement. A narrow chart moves its label and display actions into a menu.
The file list can show the percentage of the parent folder and the bytes in recently written files.

Across three alternating runs on the 296,109-file demo at 1500 × 882, the treemap opened in 35 ms before this
layout change and 35–36 ms after. Revisiting it took 3 ms before and 3–4 ms after. Bars took 7–8 ms to open in
both builds. These measurements include chart layout and drawing.

Explore’s Layout menu has four chart positions. The two panes also have drag handles, each a four-way arrow and the word **Move**,
not a column of dots that did not say what it did. A drag draws a placement outline
and applies the layout on release. Chart switches leave the pane positions and divider proportions in place.
On upgrade, the active chart supplies the initial position from the previous settings. Menu and picker highlights have a four-DIP gap
between rows, and both rows accept clicks up to their shared edge.

With the chart to the right at 1500 × 882, three alternating developer-build runs on the 296,109-file
demo timed all 13 charts. The median first draw across the 39 switches took 10 ms before and 9 ms after
the shared layout change. The median revisit took 3 ms in both builds. Treemap took 35–36 ms to open
and 1–2 ms to revisit in both.

In the earlier five-arrangement menu, keeping details below the tree took one selection, down from two.
Across three alternating developer-build runs, the median time to build and lay out the menus and apply that
choice was 3.60–3.85 ms before and 2.44–2.59 ms after (31 warm trials per run, empty Explore view, no disk writes).

Explore’s **Export** button sits below the chart. In simple view, open **Tree options → Export**.
The chart’s right-click menu also offers export. PNG and clipboard images include the chart title, folder path
and visible colour key. PNG can be saved at standard or double resolution. **Export full scan to CSV** in
Explore and Overview traverses the scan from its original root, including empty folders across all scanned
locations. View filters, the open folder and paging have no effect on the full scan report.
**Export current view to CSV** in Explore starts at the open folder on the filtered tree, includes all
levels and honours the empty-folder setting. Search and Largest files use the same query and ranking
as the pager, including matching folders in Search. Selecting rows or turning pages does not change the
export scope. Sizes are raw bytes. The writer checks for cancellation and changes to the scan or filtered
tree before publishing the finished file.

The new all-pages export wrote the same bytes as the previous list writer given the same 500,000 matches
from one million synthetic files across 25,000 folders. Median write time including file replacement was
34 ms before and 33 ms after (three alternating runs per build, seven warm writes each, query time excluded).
On the separate 3-million-entry search benchmark, best of five before and after was 1.9 and 1.7 ms for
all files, 3.3 and 3.2 ms for videos and 3.0 and 2.8 ms for “report”. These short runs vary with system load.

For one million synthetic files in 25,000 folders, the full scan CSV matched the previous files-and-folders
report byte for byte (1,025,001 data rows including the root). Median time including file replacement was
96 ms before and 90 ms after, over three alternating runs per build with seven warm writes each.
On 48,001 synthetic folders and 24,000 files, the median folder report took 16.31 ms before
and 9.31 ms after, across five alternating runs per build with three warm writes per run.

**Long sorts run on all cores** (`Core/ParallelSort.cs`). File Explorer's order of names is Windows' own comparison
(`StrCmpLogicalW`), about 0.15 microseconds a time, and so is the user's language order; a sort asks for it 17 to 19
times a name. A list of more than 16,384 is now cut into pieces that are sorted side by side, then merged two by two,
each merge split between the threads too. The order is exactly the one a single sort gives (the fixtures compare it
for every size and number of threads). It serves Rename (a folder's files as they join the list, a click on a
column), the Organize dialog's Name and Folder columns, and Explore's order by name. `--bench-rename` times both ways
on names in the order NTFS lists them (IMG_1, IMG_10, IMG_100, IMG_2 ...):

| Names put in File Explorer's order | One thread | All cores |
|---|---|---|
| 10,000 | 8-11 ms | 9-14 ms (one thread: under 16,384 nothing changes) |
| 100,000 | 115-184 ms | 23-24 ms |
| 500,000 | 0.73-1.16 s | 120-127 ms |

**The Largest files list on all cores.** At every change of the folder or a filter, the page goes through every
file below it for the 1,000 largest that pass. That was one thread walking the folders. The whole scan is now cut
into stretches of the entries as the scan keeps them (a folder's files are gathered in one walk first), each thread
keeps the largest it saw, and those are put together at the end; files of the same size come in the order of the
scan, whichever thread saw them. Each thread has a pattern object of its own for a regular expression (see
[Regular expressions in Search](#regular-expressions-in-search)). The fixtures compare the list, the count and the
bytes with the single walk's for each filter. `--bench-search`, 3 million made-up names in 30,000 folders, the best
of 5, two runs of each build in turn:

| The 1,000 largest | One thread | All cores |
|---|---|---|
| Of the whole scan | 40-76 ms | 5-7 ms |
| Videos | 424-442 ms | 11-13 ms |
| Changed in the last month | 68-112 ms | 5-7 ms |
| Named `report` | 322-441 ms | 15-18 ms |
| Matching `/\d{4}-\d{2}/` | 2.2-2.8 s | 159-173 ms |
| In one folder of 272,000 files | 5.6-6.6 ms | 4.3-5.0 ms |

**Charts drawn the first time.** Timeline, File sizes and Kinds put every file of the folder into a month, a size or
a kind and add up each one's space. That was one thread; now the files are gathered in one walk and put into their
places on all cores, each thread adding up its own, and those added together - the same sums. The name cloud tries
places along a spiral for each word, asking each time whether it would touch a word already placed; that went
through WPF's `Rect` for every word placed so far, and is now a comparison of plain numbers, the word that was in the
way last time asked first. `--render <file> --scan <folder> --chart-times`, a user folder of 2.1 million files
(2.45 million entries in the scan), two runs of each build:

| Chart | Before: the first time / again | Now |
|---|---|---|
| Kinds | 100-103 / 2-5 ms | 31 / 3 ms |
| File sizes | 36 / 3-4 ms | 26-29 / 3-4 ms |
| Timeline | 54-56 / 3-6 ms | 43-49 / 2-4 ms |
| Name cloud | 57-60 / 29-30 ms | 43-48 / 21-24 ms |

The other eight charts were left as they were and took the same times both runs.

**Treemap colour and detail.** Files share edges. Their lighting includes the slopes of the enclosing folders,
so a highlight can continue across many small files. Folder names sit over the finished bitmap. Switching labels
preserves every tile pixel, which the chart input check compares on the same scan. Files too small to draw
individually still contribute their bytes to their file type or age colour. Sibling folders reuse the layout
buffers for their depth, and pointer hit testing skips entire folders outside the pointer.

On the 296,109-file demo drive at a window size of 1500 × 882, the previous treemap took 17–20 ms to open
and 4–6 ms to redraw. The denser Prism treemap with Glow took 19–20 ms to open and 3–5 ms to redraw.
These are three alternating runs of each developer build with `--demo --chart-times`, timed from the chart
switch until the window was idle.

Custom starts from the colours currently displayed. Save preset captures the swatches under a name in
Settings so the palette can be recalled later. An edited palette from earlier settings is available as
Previous Custom.

For the earlier change to Custom's starting colours, three alternating runs of each developer build with
`--render --demo --view explore --size 1500x882 --chart-times` on the 296,109-file demo measured
36 ms to open the treemap and 3–4 ms to revisit it before the change, and 35–41 ms to open and
3–4 ms to revisit afterwards.

With named presets added, two runs of each developer build on the same demo and window size measured
38–39 ms to open and 3–5 ms to revisit before, and 37–38 ms to open and 4–6 ms to revisit afterwards.

For the preset dropdown's label and arrow, two runs per build on the same demo measured
36–37 ms to open and 4–6 ms to revisit before, and 36–38 ms to open and 4 ms to revisit afterwards.

Folder map lays out the immediate contents of each visible folder. It groups direct files into one tile,
including zero-byte files in the count, and keeps smaller folders and directory overhead separate. Each
level reuses its working buffers for sibling folders. Folder percentages use the containing folder's size.
On whole drives the optional free-space and unaccounted-space tiles use the reported physical capacity.
Logical-size views and subfolder views use only the scan.

In three alternating developer-build runs on the 296,109-file demo at 1500 × 882, Folder map took
10–15 ms to open and 4–7 ms to revisit. Median open time for the existing file treemap was 36 ms
before this addition and 35 ms after (ranges 35–39 and 35–62 ms). Icicle's median was 15 ms in both builds.

Explore stores shortcut order by chart name, separately from the active chart. The first four appear on
the toolbar. The menu and keyboard cycling use the full order. When reading older settings, SpaceTide
keeps recognized charts in their saved order and appends newly available charts.

Across all 13 charts on the same demo, three alternating runs of each build measured a median of 12 ms
to open a chart and 3 ms to revisit it, both before and after customizable shortcuts. Folder map itself
took 10–16 ms to open and 4–6 ms to revisit before the change, and 12–14 ms and 6–8 ms afterward.

Each panel in a chart grid has a shortcut bar with a Close button. With four charts open on the 296,109-file
demo at 1200 × 850, two paired `--chart-times` runs in alternating order measured 8 ms median first draws
and 3 ms median repeat draws per chart, both before and after the change. Folder map took 3–4 ms first
and 2–4 ms again before the change, and 4–5 ms first and 3 ms again after it.

In Settings, **Charts → Customize a chart** holds a chart picker and a preview.
The picker leaves the current Explore chart in place. The preview draws a small in-memory sample with
the selected chart's own renderer. The sample is made when the Charts section is opened, or when a search shows the editor.
The editor sets defaults for each chart type. Explore’s settings menu sits beside each chart-type picker and
saves display overrides by pane and chart type. Two panes can show the same chart type with different
labels, levels or color modes. Each change redraws the target pane and the first pane supplies the shared
legend. Older saved settings supply defaults until the user changes a pane’s options. Named color presets,
including existing Treemap presets, are available to every chart. **Chart shortcuts** stays in Settings for
toolbar and menu order.

Treemap’s **Levels** menu builds five choices instead of creating a menu item for each of the 25 possible
depths and two more for ranges. **Automatic** keeps the existing limit and stops subdividing small tiles.
The custom number field is created only when opened. In three alternating developer runs on the
296,109-file demo, building the Treemap options menu took a median 0.87 ms before and 0.80 ms after
(11 batches of 40 builds per run after 10 warmups). Concurrent tests made `--chart-times` noisy.
Treemap’s first draw ranged from 113 to 397 ms before and 160 to 541 ms after. Repeat draws ranged
from 202 to 446 ms and 159 to 760 ms. The drawing code is unchanged.

For pane-specific chart settings, three alternating `--render --demo --chart-times` runs per developer build
used the 296,109-file demo at 1500 × 882. Median first-draw totals across all 13 charts were 195 ms before
and 200 ms after (runs ranged from 193 to 210 ms and 199 to 210 ms). Repeat totals were 45 ms and 41 ms.
Median first draws for Sunburst, Treemap, Icicle and Folder map were 4, 39, 14 and 10 ms before and
4, 38, 14 and 9 ms after.

With two charts open on the 296,109-file demo at 1500 × 882, three alternating `--chart-times` runs per
build measured median first-draw totals of 145 ms before and 144 ms after adding per-chart full screen and
the toolbar gap. Repeat totals were 32 ms and 34 ms. The median repeat draw was 2 ms per chart in both builds.

With multiple charts, the first pane’s header holds Add and Enlarge. This gave the charts 40 more pixels
of height at 1500 × 882 with Sunburst and Treemap open. Three alternating `--demo --add-charts treemap
--chart-times` runs per build on the same 296,109 files measured median first draws of 223 ms before and
181 ms after across 39 draws per build. Repeat medians were 211 and 122 ms. Other test runs were active
and timings varied widely, so these measurements do not establish a speed improvement.

Explore chooses rows and columns from the space left after the filters and legend. With three charts
and room for two rows and two columns, the first chart spans the spare cell. Allowing two lines for
the legend where space permits keeps the other charts still when the first chart changes.

At 1366 × 768 with the chart pane on the right, alternating developer builds ran `--chart-times`
on the same 296,109-file demo. Each run switched the first pane through all 13 charts. With four
panes open, three runs per build measured a median first draw of 10 ms both before and after the
layout change. Median revisits went from 4 to 3 ms. With one pane, six runs per build measured
15.5 ms before and 16 ms after for first draws, and 4 and 5 ms for revisits. Other tests ran
concurrently and timings varied across runs.

For per-chart coloring, three alternating `--chart-times` runs per build on the 296,109-file demo
at 1500 × 882 measured a median total of 171 ms to draw all 13 charts the first time in each build.
The median total for revisits was 45 ms before and 40 ms after. Across all individual draws, the
median first draw was 9 ms before and 10 ms after, and the median revisit was 3 ms in both builds.

With the chart editor added, three alternating runs per developer build on the 296,109-file demo
at 1500 × 882 gave a median first-open time across all 39 chart switches of 14 ms before and
15 ms after. The median revisit took 4 ms in both builds.

Three runs per developer build on the 296,109-file demo at 1500 × 882 measured the following chart
switch times.

| Chart | Before, open / revisit | After, open / revisit |
|---|---|---|
| Treemap | 37–38 / 3–6 ms | 38–42 / 3–4 ms |
| Folder map | 11–17 / 5–8 ms | 11–16 / 5 ms |
| Icicle | 14–15 / 8–12 ms | 15–23 / 8–10 ms |

The Extensions key samples 256 equally spaced byte positions in the scan. Common extensions receive distinct
palette colours, and each extension keeps its colour when zooming. The footer shows up to ten extensions in the
current folder. Sampling only chooses the key. Each file's recorded size determines its tile area.
Selection and hover draw on a separate overlay, so changing the selection leaves the tile bitmap in place.

On the same 296,109-file demo at 1500 × 882, three runs alternating the builds measured 20–25 ms to open the
previous Folders view and 3–5 ms to revisit it. Folders now took 20 ms to open and 2 ms to revisit.
The new Extensions default took 28–31 ms to open and 2 ms to revisit.

In three alternating runs on that demo, the side-by-side treemap with capacity tiles opened in 27–29 ms
before the resizable pane change and 28 ms afterwards. Both took 1–2 ms to revisit. The lower placement
fills the bottom half of the window with file tiles at the default split. It took 34–35 ms to open and 3 ms to revisit.
On the 300,000-file tree fixture, median expand/collapse times over eight runs were 19.28/4.07 ms
before the change and 20.05/3.97 ms with the new size proportions and zoom indicator.

That still left one thread walking the folder to gather its files - about 20 ms of each first drawing. Now the folder
is cut into pieces, a child each, and a child with more than a 64th of the files into its own children; the pieces
are walked side by side, each thread putting the files it meets into their places as it goes. A folder of fewer than
50,000 files is walked by one thread as before: threads would cost more than they save. The same folder, two runs
of each build in turn:

| Chart, the first time | Gathered by one thread | Walked by all |
|---|---|---|
| Kinds | 32 ms | 17-20 ms |
| File sizes | 28-29 ms | 11-12 ms |
| Timeline | 41-48 ms | 29-37 ms |

**Dragging a list divider.** Every table with draggable headers uses `GridColumns`. In the live scan, Cleanup
preview, Add files or folders and Move and sort files, the resizable columns to the right make up the difference.
Widening a column takes room in proportion to what each neighbour can spare above its minimum. Narrowing gives
room first to neighbours below their text or design width, then in proportion to their widths. Each move uses the
widths at the mouse press, so reversing a drag restores them exactly. The widths are saved when the drag ends.

Tables that fit their columns to the view read the list's content area, reserve room for the vertical scroll bar
and allow two extra units for WPF's row presenter. This also accounts for the list's border and padding.

The real Explore tree, 224 divider moves with WPF's layout after each (the developer copy's Explore controls check,
four runs of three per build, alternating): a median of 167 ms before and 148 ms after; the work per move is a few
additions per column.

On the Apps & games page with 80 generated rows in a 1,260-unit-wide window, a test moved four dividers forward
and back through 56 positions each, letting WPF finish layout after each move. Across three alternating runs per
build, the 224 moves took 783–928 ms before and 437–462 ms after. The old dividers missed all 224 requested
positions by more than half a layout unit. The revised dividers reached every position in all three runs.

Every table divider resizes the column on its left down to 24 layout units, including the divider at the
right edge. The table scrolls horizontally when the columns exceed the viewport. Only the dragged column's width
is saved. Double-clicking a divider restores that column's automatic width. In Explore, **Columns → Reset columns**
restores all widths and the usual order.

Clicking **Size Proportion** sorts by the value the bar represents. Explore uses the share of each item's parent
and shows **File Proportion** when the tree measures file counts. Largest files and Apps & games use their size
values. File types uses size on disk. Changes uses the magnitude of the change, and Recently written data uses
the bytes written in the selected time window.

The developer copies ran the same generated 300,000-file Explore folder in alternating order using
`--explore-controls-test`. Expanding it and scrolling to the last file took 289 and 321 ms before, and 317 and
316 ms after. Both builds created 175 row objects and accepted input during expansion. The same check hits
the rightmost divider in the 1,040-unit window, verifies the scrollbar grows, and restores the automatic width.

An earlier test that hid the last divider left the interior **Size Proportion** divider within the previous timing range. On the
80-file Explore fixture at 2,300 layout units, 224 alternating moves with layout after every move took
477–645 ms before and 499–540 ms after. The ranges are process medians from two alternating runs per build,
each with six timed samples after one warm-up. On the 296,109-file demo, three alternating `--chart-times`
runs per build gave median totals of 165 ms before and 180 ms after for the 13 first draws, and 43 ms before
and 39 ms after for repeat draws.

On 7 December 2026, the developer builds resized each of three Explore columns through 224 alternating moves
on an 80-file tree in a 2,100-unit window. All eight columns were present in both builds. The measurements
include WPF layout after every move and are the medians of three processes per build, in alternating order.
Each process discarded one warm-up run and reported the median of six timed runs.

| Explore divider | Previous layout | Independent widths |
|---|---:|---:|
| Name | 1,028 ms | 476 ms |
| Size proportion | 250 ms | 241 ms |
| Last 30 days | 248 ms | 222 ms |

Independent panes resize during a drag. **Settings → Appearance → Divider size** sets the
grab area for columns and panes and lets each page override it. **Arrange layout** adds drag targets only while
you arrange the page. The live controls stay in their grid and change rows or columns, keeping selections
and previews. The settings file stores section order and sizes by page. Explore remembers chart proportions
separately for each arrangement of rows and columns.

Section order and resizing are independent. Overview, Changes, Drive health and other pages of cards ignore
saved card heights and scroll as a whole. The history chart and both tables on Changes fit their contents.
When the next card is offscreen, dragging to the top or bottom of the page previews a swap with it.
On pages with a file list, fixed controls take their measured height and the list fills the remaining room.
Expanded Rename rules and multi-drive recovery details can take more of that room up to the actual content
height. Filters, status lines and the recovery damage summary follow their content. Short windows keep a
minimum space for the list and let long controls scroll. The horizontal pane handle has four extra layout
units of clearance on each side, all of it draggable. In Settings, the vertical divider follows the visible
height of the category list, keeping its handle beside the categories even for a short set of search results.

Removing the two nested dividers and three scroll viewers on Changes reduced the median time to create
and lay out the empty page at 1040 × 640 from 13.93 to 11.44 ms. The UI thread allocated 2,231,319 bytes
per page before and 1,969,335 after. Five runs per release build alternated on one PC. Each warmed up
five times, then measured three batches of 12 pages with Stopwatch and GC.GetAllocatedBytesForCurrentThread.
This measures WPF creation, measurement and arrangement without loading scan history or drawing a window.

Five alternating developer runs per build used the same 384 generated files and a 1240 × 880 Explore
window. The median sum of click-to-draw times for 14 charts was 161 ms before and 160 ms with the layout
controls. A second pass took 37 ms and 40 ms respectively. The same comparison for Rename with 50 generated
TIFFs, a date-taken rule and a counter took 1,284 ms and 1,289 ms. That measures the whole offscreen run,
including app startup, sampling, the full preview, a fixed 500 ms render delay and PNG output. It does
not measure drive speed or the time to read a large photo library.

During a drag, WPF visual brushes show the contents of each section without rebuilding its list or chart.
With **Settings → Appearance → Animations** on, both previews move into place over 300 ms. The front panel
becomes translucent as they cross. If you switch targets during the motion, the next move starts from the
current preview positions. SpaceTide reuses each preview while the pointer stays over the same destination.
With animations off, both previews appear immediately. Releasing the pointer moves the live sections.
In Explore, the margins around the panes also accept drops. Where two edge targets overlap, the closer
edge wins. Dragging beyond the page cancels the preview.

Explore places **Add chart** outside the individual charts. Only the header at the top right reserves space
for the button. Moving a chart or changing the layout updates which header leaves that space.

Five alternating runs per developer build compared the previous layout controls with the new guide and
swap preview. At 1240 × 880 with 384 generated files, the median total for the 14 Explore charts went from
163 to 167 ms on the first draw and from 39 to 40 ms on the second. Rendering Rename in **Arrange layout**
at 1150 × 730 with 12 generated files went from 1,472 to 1,483 ms. This includes startup, a date-modified
and number preview, a fixed 450 ms wait and PNG output. These measurements cover opening the views.
They do not measure animation frame times.

A separate test measured the UI thread during Explore drags. Two developer builds alternated on the same
1366 × 870 demo with Treemap and Sunburst. After a warm-up, each of three processes per build ran four
batches. Each batch sent 6,000 moves within a target, 160 switches between left and bottom, and 80 complete
drags ending in cancellation. The latter two included WPF layout. The medians below include routed events.
Timing used Stopwatch and allocation used GC.GetAllocatedBytesForCurrentThread.

| Operation | Previous preview | Animated preview with reuse | Allocated bytes before → after |
| --- | ---: | ---: | ---: |
| Move within the same target | 10.37 µs | 1.42 µs | 1,368 → 104 |
| Change target | 617 µs | 411 µs | 125,821 → 87,300 |
| Start, move and cancel | 1,826 µs | 1,335 µs | 343,041 → 260,600 |

Median managed memory after collection was 10.65 MiB before and 10.66 MiB after. These timings cover
input and layout work. The display compositor runs separately.

Explore uses the divider's measured size for the pane minimums, including when the divider sizes itself.
Seven alternating warm developer renders of Explore on the same demo at 1240 × 880 took a median of
792 ms before this fix and 783 ms after, including startup and writing the image.

Search, Largest files and Recover keep the same columns through Previous and Next. On 2,100 generated files
with 333 results per page, the median page turn in Largest files went from 28.2 to 24.9 ms and Search
from 33.2 to 20.9 ms. Each figure is the median of three process medians. Each process alternated between
the first two pages 24 times after four warm-up turns, timing from the button click until WPF finished layout.

On the 300,000-file tree fixture, seven alternating runs per build measured median expansion at 28.17 ms before
and 28.87 ms with resizable bars. Collapse took 6.15 and 6.31 ms respectively. Collapsing 10,000 displayed
children took 8.95 and 7.15 ms. These timings include WPF layout.

**Waiting for a cleanup preview.** SpaceTide starts reading eligible files while it builds the dialog. The dialog
shows a moving bar until the sorted rows are ready, including when opening a subfolder. On a test folder with
4,096 eligible files, the median time from opening the dialog to binding its first rows was 68 ms before and
13 ms after this change. Each build opened the same folder seven times after a warm-up, in two runs per build.

Each eligible size has a bar showing its share of the open folder's eligible bytes. The list draws bars for the
visible rows and uses the folder total from the preview. With 4,096 files directly in one folder, the first 16 rows
were on screen in a median of 81 ms with text alone and 83 ms with bars, across 16 warm opens per build.

Pages that load data in the background use `using var loading = Loading.Begin(this)` around the work.
The window shows the active page's bar until its last operation finishes. Dialogs can put `Loading.BarFor(window)`
next to the content being loaded and use the same scope with their own window.

Opening or switching locations waits 240 ms before showing the bar. Checking drive availability, validating
the selection and loading results start immediately. In an offscreen WPF comparison using the same simulated
reads, the bar appeared for 20 of 20 short reads before the change and zero of 20 after. The median time until
the UI settled was 61 ms before and 62 ms after. All six longer reads per build showed the bar. It appeared at
a median of 250 ms in the updated build, and the UI settled in 451 ms before and 452 ms after.

**Cleanup's measuring, level by level.** The Cleanup page measures each thing it could clean by listing its folders
as they are now (a scan does not say when a file was made, and only files old enough count). Each item was walked
one folder after the other, so the page waited for its slowest one: a package cache of 103,000 files in tens of
thousands of small folders took 2.5-3.3 s. Now the folders of a level are listed side by side, and what each thread
found is put together when the level is done - the same files, whatever their order. Windows opens folders one
after the other, so more threads soon stop helping: that cache took 2.5 s on one thread, 1.0-1.1 s on four or
eight, 1.4-1.5 s on thirty-two. It gets as many as deleting uses on that drive - two on a disk that moves its heads,
up to eight otherwise. `--bench-cleanup` on the desktop PC, three runs of each build in turn, the files that do not
change counted the same each time:

| Measured | One folder after the other | A level at a time |
|---|---|---|
| Everything the page lists (23 items at once, as the page does it) | 2.7-4.0 s | 1.4-1.9 s |
| A package cache of 103,119 files in many small folders | 2.5-3.3 s | 1.1-1.4 s |
| A cache of 5,858 files | 141-198 ms | 50-63 ms |
| A cache of 7,311 files | 43-57 ms | 16-20 ms |
| A cache of 3,877 files | 329-428 ms | 174-211 ms |

The cleanup path review uses the catalog locations already used for measuring. With `--bench-cleanup --repeat 3`,
23 live cleanup targets took 2.10–2.21 s before and 2.09–2.19 s after, taking the best of three in each of two
alternating runs per build. The account Temp estimate rounded to the same value each time as live files changed.

**Previewing Temp.** The account and Windows Temp rows start unselected. Opening the preview runs the same
read-only file walk as measuring, with the same cutoff for creation and last change. It keeps the eligible paths
in sorted order and records the running total of their sizes. All files below a folder then occupy one range.
Opening a folder shows its children largest first without reading the disk again. Each preview starts with an empty
selection. Selecting a folder includes its listed files, and deselecting a subfolder excludes its range.
Partly selected folders contain more specific choices. A range selection updates the changed sibling folders in one
pass over the saved rules. The review shows the included and excluded paths and counts each file once.
After confirmation SpaceTide opens only those listed filenames, rechecks age, size and attributes, and deletes
through the checked file handle. It skips redirected paths, keeps the directories and leaves files added after
the preview alone.

The preview adds no work to the ordinary file walk. With account Temp set to the same 4,800 generated files
(146,400 bytes) for both builds, `--bench-cleanup --repeat 3` measured that row in 1.6–2.1 ms before and
1.7–1.8 ms after. The 23 items together took 541–592 ms before and 543–597 ms after across two runs per build.
With folder selection added, the same Temp fixture took 1.5–1.6 ms in both builds. In two runs per build,
the 23 items together took 492–501 ms before and 496–499 ms after. Both builds counted all 4,800 fixture files.

**Fast scan, timed without a drive** (`--bench-mft`). The developer copy writes a made-up NTFS index of 2 million
records (279,000 folders, 1.68 million files, 50,000 further names of hard-linked files - a tenth of them in
extension records - and 636,000 files with a separate 8.3 name), Fast-scans it from memory and checks that every
entry is found. With `--file <folder>` it also writes the index to a file there and reads it back the way the drive
is read - unbuffered, 8 MB at a time, by eight readers - which times Fast scan on that drive without administrator
rights; every scan from the file is compared entry for entry with the one from memory. On the Ryzen 9 9950X3D:

| A Fast scan of 2 million records | Time |
|---|---|
| Whole scan, the index in memory | 157-186 ms (the first in a run 238-330 ms: .NET compiles the code on the way) |
| of which reading and taking the records apart | 103-127 ms; the readers took 563-689 ms of processor time for the records, about 3 GB a second each |
| names and hard links / checks / the tree | 22-27 ms / 0-1 ms / 29-33 ms |
| Whole scan, the index read from a file on C: (PCIe 5 NVMe SSD) | medians 239 and 247 ms in two sets of runs (227-368 ms); read and taken apart at 10.9-11.9 GB/s in most runs, 7.7-8.8 in the slowest |

The drive is the limit: unbuffered, with nothing to do between reads, it gives 10.5-11.2 GB/s. The checks after
reading (records without a name, parent references to an earlier use of a record) were two passes over every record
on one thread and are now one pass on all cores: 4-7 ms became 0-1 ms.

**Tried, and left as they were:**

- **Two reads on their way per reader.** While a reader takes one piece of the index apart, the drive could already
  read its next one into a second buffer (overlapped reads). With a busy-wait standing in for the records, eight
  readers went from 8.2-10.0 GB/s to 10.2-11.1 GB/s on C:. With the real records (`--bench-mft --file`, built and
  checked entry for entry) it made no difference: medians of six runs in turn 239 against 246 ms with eight readers,
  310 against 302 ms with four. With eight readers the drive is already the limit; with four, the readers spend most
  of their time taking records apart (about 3 GB a second each), so a read waiting in line gains nothing. Taken out
  again.

- **Starting.** With a saved scan of C:\Windows (264,000 entries), the window is there 190-280 ms after the program
  starts and the page is drawn after 360-510 ms. Of that, .NET and WPF take the first 50-65 ms, settings and the look
  15-25, making the window 45-60, showing it 40-50, and drawing Explore for the first time 100-150 - most of that is
  .NET compiling the chart's code: a chart's first drawing takes 6-46 ms, its second 2-30. The list of methods a start
  needs (`start.jit`, compiled ahead on another core) saves 20-80 ms of it - but only for the build that wrote it:
  to compare two builds' starts, give each its own `SPACETIDE_DATA` folder, or both start without it. Compiling more
  ahead by hand, on threads of our own, would run WPF classes' set-up code on those threads, where WPF objects must
  not be made. NGen, which compiles a program once at install, needs an installer and administrator rights; the app
  is one file.

  With the standard-user warning visible, the median time to the first frame was 424 ms, compared with 422 ms
  before the warning was added. Each build reopened the same saved scan of 98 files with startup refresh off
  (`--reopen-test`, five runs per build after a warm-up, alternating the order).
- **What is seen costs nothing more.** Every look's scroll-bar thumb and the outline of its boxes to type in are worked
  out when the looks are made - the look's line colour taken towards its text until it stands at 3 to 1 against what
  is behind it (the fixtures measure it for all eight): the first use of the looks took 7.1-9.3 ms and takes 8.0-9.2.
  The treemap gives a folder's block of small items a muted tone of its branch instead of one slate that was lost
  against the dark frames: the treemap of C:\Windows (194,668 files) drew in 22-31 ms the first time and 4-7 ms again,
  and now in 25-37 and 5-6 - the same within what three runs in turn differ by. A page's second choices - the order
  of a list, the kind and age of its files, a chart's colours - are pickers (`Controls\Picker.cs`: one button that
  says what is chosen and opens the choices as a list, which is made with the page but drawn only when opened)
  instead of more rows of segments: with a saved scan of C:\Windows the page was on screen after 177-214 ms and is
  after 176-188, four starts each in turn. All of it - the pickers, the Rename page's "+ Add a rule" and "Options",
  the drive gauge's two-coloured figure - made the program 11,264 bytes larger (1,533,440 to 1,544,704).
  On a 131-entry scan, the Changes page first opened in 66 ms with inline dot separators and 71 ms with the
  revised layout (`--render-all`, one run per build on the same folder).
  Text and date fields keep their usual border when focused and show a muted underline. WPF adds a short
  underline to buttons during keyboard navigation. In an offscreen window, 150 keyboard focus changes cycling
  between a text box, a search field and a picker, including layout and drawing each time, took a median of
  75.36 ms before and 85.28 ms after (five alternating runs per build), about 0.07 ms extra per change.
- **Compiled regular expressions** (`RegexOptions.Compiled`), 3 million names on 32 threads, the compiling counted:
  `(.)\1\1` 565-615 ms became 383-416 ms, but `\.mp4$` went from 25-38 to 33-35 ms and `^img_\d+_\d+\.(jpe?g|heic)$`
  from 21 to 37-40 ms - and every search typed compiles again. Search keeps the interpreted kind.
- **`SuppressUnmanagedCodeSecurity` on File Explorer's order:** 300,000 names sorted took 747, 1,310 and 1,052 ms
  without it and 717, 1,311 and 1,108 ms with it - the comparison itself is the cost, so the few calls declared
  without it were left so. The scanners' calls have it (see CONTRIBUTING.md).
- **Not clearing stack buffers** (`SkipLocalsInit`): no benchmark spends measurable time there, and a structure
  Windows fills only in part would then hold leftovers instead of zeros.
- **Smaller.** Of the release build's 1,405,440 bytes, 633 KB are the compiled code, 210 KB every text the app shows
  (stored as UTF-16), 98 KB the names of types and members and 275 KB the tables that describe them; the pictures
  of the pages (XAML) take 82 KB and the icon 23 KB. The .NET trimmer (ILLink) keeping every member saves 6.6 KB
  (0.5%); trimming more removes what XAML and data binding reach by name, which it cannot see - pages that would not
  open. The icon's seven sizes were already PNG. Repacking them offered about 1.5 KB at the time.
  The normal build uses the checked-in icon directly.

## Checking it on your own PC

These are in the developer copy (`.\build.ps1 -Tests` builds it as `src\Spacetide\bin\Tests\SpaceTide.exe`); the
app itself leaves them out to stay small.

```
SpaceTide.exe --selftest [--drive C] --out results.txt                  (administrator) Fast scan vs. standard scan vs. the drive's used space
SpaceTide.exe --verify-fast-refresh [--drive C] --out results.txt       (administrator) Fast refresh vs. full Fast scan
SpaceTide.exe --verify-refresh C:\ [--wait 60] [--rounds 3] --out results.txt   refresh vs. full standard scan
SpaceTide.exe --bench C:\ [--method auto|mft|enum] [--repeat 3] --out results.txt
SpaceTide.exe --compare "C:\Program Files" --out results.txt            scanner totals vs. a plain .NET walk
SpaceTide.exe --check-drive-reads C:\Users --out results.txt            (administrator) duplicates: direct drive reads vs. normal reads
SpaceTide.exe --check-fat E: [--fresh] --out results.txt                (administrator) Fast scan of an exFAT/FAT drive vs. its standard scan
SpaceTide.exe --bench-dupes C:\Users [--drive-reads] --out results.txt   a duplicate search, with where its time went
SpaceTide.exe --bench-rename <empty folder> [--files 20000] [--folders 1] --out results.txt   the Rename page's engine timed: reading, planning, renaming, undoing
SpaceTide.exe --bench-add-folder <folder> [--repeat 3] --out results.txt   a folder added to Rename with everything in it: read again on Add vs. filled from one read, time and memory; only reads
SpaceTide.exe --bench-organize <empty folder> [--files 20000] [--folders 20] --out results.txt   the "Move and sort files" plan timed, with the dialog's checks
SpaceTide.exe --bench-cleanup [--repeat 3] --out results.txt            how long the Cleanup page takes to measure what this PC could clean; only reads
SpaceTide.exe --bench-search [--names 3000000] --out results.txt        Search timed on made-up names: words, patterns, regular expressions; and the Largest files list
SpaceTide.exe --bench-fat [--folders 20000] [--files 300000] --out results.txt   a Fast scan of made-up exFAT and FAT32 volumes in memory: reads, bytes, its own time
SpaceTide.exe --bench-mft [--records 2000000] [--file <folder>] --out results.txt   a Fast scan of a made-up NTFS index, step by step; with --file also read from that drive as Fast scan reads one
SpaceTide.exe --find-deleted C: --out results.txt                       (administrator) what a drive still holds of deleted files; reads only
SpaceTide.exe --recover-deleted D: [--name "*.jpg"] [--to <folder on another drive>] --out results.txt   (administrator) the deleted files that are whole, each read and checked; with --to, restored there
SpaceTide.exe --verify-undelete <new folder> [--to <folder on another drive>] [--restore-point] [--free-space] --out results.txt   undelete start to finish with eighteen files of its own: recycled and put back; (administrator) deleted for good, found, rebuilt, compared; with --restore-point, Windows makes a restore point in between, and it is removed again; with --free-space, where the files lay is searched too
SpaceTide.exe --restore-points C: --out results.txt                     (administrator) the restore points Windows keeps of a drive, and how many of its deleted files they hold; reads only
SpaceTide.exe --search-free-space D: [--max-gb 4] [--to <folder on another drive>] --out results.txt   (administrator) the drive's free space searched for whole files that have no record left; reads only
SpaceTide.exe --free-space-trial <folder> --out results.txt             how well that search finds real files: files that are there, laid out in memory as a made-up drive's free space
SpaceTide.exe --bench-free-space [--reads-at-once 32] [--from-file <file>] --out results.txt   that search's own time on a made-up drive whose free space lies as on an SSD; reads cost nothing, or are reads of a file of a few GB
SpaceTide.exe --check-files <folder> [--damage] [--only mp3,flac,...] --out results.txt   what Recover's checks say of files that are there and whole, and how often they notice damage; reads only
```

The result files name folders and programs on your PC, so look through them before sharing one.

### Offline display languages

The two columns in each UTF-8 file under `src/Spacetide/Languages` are an English UI string and its translation,
separated by a tab. Keep the same keys across files. The build checks them, sorts them ordinally and deflates the
keys once and each set of values separately. The English code path reads no tables. A localized launch reads just
the keys and one value stream into a dictionary before building the window. Language selection does not change
the scanner or its data format. Dynamic messages without translations fall back to English.
The build writes an empty line when the translated value equals the key. Reusing that key on read reduced
the 24 packs and shared index from 654,447 to 631,113 bytes for 1,981 entries. On the same build machine the
unsigned Release executable was 3,097,600 bytes before localization, 3,772,416 with all labels stored and
3,748,864 with unchanged labels stored once.

### Clearing a drive in Rename

Run the developer copy with `--no-elevate --offscreen --view rename --action "memory:C:\." --render empty.png`.
This reads the accessible files and folders recursively, builds the preview, clicks **Clear list** and reports
process totals to `empty.png.rename.txt`. It never applies a rename. The test captures the empty page only.

Two alternating pairs on the live Windows system drive, about 5.79 million rows each, used the same build
settings and directory. The number of entries varied slightly as other programs were using the drive.
These are private bytes committed to the process, not the working set reported by Task Manager.

| Measurement | Before | After |
|---|---:|---:|
| List and preview (s) | 10.56 / 8.16 | 7.99 / 7.93 |
| Clear list to empty page (ms) | 4 / 5 | 8 / 6 |
| Private memory with rows (MiB) | 2,014.8 / 2,045.2 | 2,039.7 / 2,037.9 |
| Private memory four seconds after clearing (MiB) | 2,019.6 / 2,049.9 | 135.4 / 135.3 |
| Managed heap four seconds after clearing (MiB) | 1,700.1 / 1,698.7 | 8.6 / 8.6 |

Before the change, a diagnostic collection **after** the idle measurement brought private memory down to
137.7 / 134.3 MiB. The list was no longer reachable, but little was being allocated to trigger collection.
When at least 100,000 rows leave an empty list, Rename now schedules the existing post-scan cleanup once the
preview has finished. Smaller lists keep the usual garbage collection schedule. Loading the drive still
takes about 2 GiB on this PC. Disk caching affects the timings, so these runs measure memory recovery
without establishing a scan speed improvement.

### 1.3 file operations and scan cache

On 14 December 2026, six alternating runs of `--bench-cache` compared 1.2.0 with the file
and layout changes for 1.3 on the same 30,000 small files in 120 folders. Median scan time
was 53.5 ms before and 47 ms after. Median save time was 23 ms for both builds. Median
load time was 16 ms before and 16.5 ms after. All 30,121 entries and names matched on
each reload. These short runs measure a generated directory tree on one PC.
