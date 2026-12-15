# Changelog

## 1.4.0

- Choose individual drives for scheduled checks in the full app. Preview the next three checks, start in the tray at Windows sign-in and review scheduled runs in one place.
- Compare points on the Changes line, including checks with no growth. A short highlight follows the readings when motion is enabled.
- Explore adds an interactive 3D pie. Both editions now include 15 linked views.
- Direct scans defer graphics initialization until interaction. Large treemaps and cache saves use less private memory.

## 1.3.3

- NTFS scans read fragmented allocation maps and reuse large index columns. On our 3.3 TB drive the new version scanned faster and used substantially less peak memory.
- Opening a drive or folder starts the scan while the window loads. A finished folder opens directly in Explore.
- Simple suffix searches such as `*.mp4` and rename previews with many duplicate names run faster.
- Verified copies to NVMe drives can use more parallel workers on many-core PCs. Each copy still gets read back and checked.

## 1.3.2

- Folders and drives opened from File Explorer go straight to Explore. Overview reads the other drives when you visit it.
- SpaceTide shows the first results while the graphics driver starts up. On PCs with at least four logical processors, spare cores prepare the scan window in parallel.
- A nearly finished NTFS scan avoids making a second large preview just before the final results arrive.
- Background compilation gives Windows and assistive technology regular opportunities to read and interact with the window.

## 1.3.1

- **SpaceTide Free** is the new name for the free edition. Its features and batch limits stay the same.
- **Explore** starts with the folder tree above an extension-colored treemap. Whole drives show free space alongside files. The list shows both size measures, folder counts, file types and bars colored by folder level.
- New installations show the full chart toolbar. Choose **Fewer tools** for the compact view.
- SpaceTide now remembers the tree’s sort column and direction alongside pane positions, sizes and chart choices. Existing saved layouts carry over.

## 1.3.0

- **Display language** follows Windows or a choice in Settings → General after a restart. The 24 preview translations work offline. Some messages remain in English.
- **Rename** releases memory automatically after a large list is cleared. The developer copy can measure that workflow without renaming anything.
- **Copy / Move** offers an optional pair of File Explorer commands, a compact transfer window and a move preview.
- **Explore** can review NTFS compression, decompression and sparse file changes before applying them.
- Adjust the layout of the workspace. The file tools share controls for adding, filtering and clearing items.

## 1.2.0

- **Rename** opens with the file list first. Rules scroll separately above the toolbar. Save a custom rule or an ordered set with **Save preset…**. Press a menu button again to close it. If a rule fails, **Fix rule** opens the step that stopped the preview.
- Rename protects installation and profile folders while allowing ordinary items inside them, such as game add-ons and files on the Desktop.
- **Delete** and **Duplicates** identify files in use and continue with the other verified items. **Items to add** shows each path on one line, with the full path available on hover.
- **Recover** reads the NTFS index in order on spinning disks, can use records already available from Windows for fully occupied blocks, and estimates how long the index step will take.
- **Explore** removes the diagonal expand buttons. Choose **Full screen** on an individual chart or **Hide folder list and navigation** for the whole chart area. The hard-link note in **Duplicates** no longer resizes the location dialog.
- New: **Copy / Move** (under Tools) copies or moves files and folders to another folder or drive. Every copy is read back from the drive and compared while it is copied, with no second pass. A move within one drive copies nothing; a move to another drive removes an original only after its copy is checked, so a move that fails or is stopped half-way loses nothing. A file that is already there is skipped, replaced (after a question that says how many), replaced if older, or kept beside a numbered copy. Explore, Search and the other lists offer **Add to Copy / Move…** for what is selected. Measured on one PC with an NVMe drive: 100,000 small files in 9.3 s (File Explorer 161 s, robocopy with 16 threads 18 s, TeraCopy 18.5 s), two 2 GB files in 1.7 s read back (Windows' own copy 2.1 s without). FastCopy 5.12, timed beside it in a run of its own, took 18.0 s for the small files where SpaceTide took 10.2 s, and 28.7 s with its verify.
- Rename, Copy / Move and Delete take rows off their lists the same way: select them and press Del, or right-click and choose **Remove from list**. Rename's menu said "Take off the list" before, and Copy / Move and Delete had no key for it. Copy / Move and Delete show their items in the same list, and the line under Delete's list now also says how much the shown items hold.
- SpaceTide's license is now the Functional Source License (FSL-1.1-MIT) instead of the MIT License. You may still read, build, change and use it at home or at work, but not sell it or offer it in a competing commercial product. Each release becomes MIT-licensed two years after it comes out, and releases before this one stay under the MIT License.
- The program file is now SpaceTide.exe, and the downloads are named SpaceTide-<version>-setup.exe and SpaceTide-<version>-portable.zip.
- Changes keeps the selected From or To control active across date picks. Scan history opens from the chart header and labels both comparison scans. Each saved scan has its own delete button and confirmation.
- The Changes comparison toolbar puts the date controls beside the scan-history summary. A chart click selects a scan only when it starts and ends near the same dot.
- Segmented controls outline the selected option in every theme.
- Move and sort checks folder names before Windows resolves the destination. This catches reserved names on older versions of Windows.
- SpaceTide starts Windows' own programs (File Explorer, PowerShell, uninstallers, the cleanup tools) by their full path. It runs as administrator, and a bare name could start a program of that name lying in the working folder. A Store app with a curly apostrophe in its name can no longer end the quoted text of its uninstall command.
- After a Fast scan, a file Windows stores in its own way (one it compressed itself, a OneDrive file) can be deleted or moved to the Recycle Bin. It was refused as changed since the scan. A file on a mapped network drive is no longer refused because Windows names it by its server.
- Move and sort runs only the plan of what is chosen now. Pressing the button right after typing ran the plan of the text before. An error that stops a move or a rename is said in the summary, and Remove in Rename waits while a rename runs.
- A file time beyond the year 9999 no longer stops the whole preview in Move and sort and in Rename.
- File types knows extensions longer than nine characters (safetensors, msixbundle, regtrans-ms). They were counted as files with no extension.
- Largest files, Search and Explore show a file whose name has a character Windows' own programs never write (a quote, a "<"). One such file among the largest left that page empty. Showing a file type's files turns the regular expression switch off, so the list is not empty.
- A Fast scan stops at a damaged NTFS record or FAT name entry instead of reading past it.
- Recover: a damaged JPEG or ZIP, or a folder that cannot be read, no longer ends the search of a whole drive. Unread folders are counted in the result, and a file whose check or restore fails is marked "not read" while the others go on.
- A saved scan is not written when the scan changed while it was being saved, and files an interrupted save left behind are cleared.
- A saved scan keeps each different name once, however many files share it (index.js, LICENSE). A reopened scan of a whole C: drive (6.9 million entries) takes about 160 MB less memory, its file is 96 MB instead of 126 MB, and it opens sooner.
- A scan keeps its names one byte a letter instead of two; a name with a letter beyond Latin-1 (Japanese, Greek, an emoji) keeps two. A reopened scan of a whole C: drive (6.9 million entries) takes about 50 MB less memory, a fresh scan of it about 130 MB less, and its saved file is 91.6 MB instead of 96.0 MB. Searching it for words takes about a fifth less time (6.7 ms instead of 8.5 for "windows kernel"). A scan saved by an earlier version still opens, and is saved again in the new format; an earlier version does not open scans this one saved, and scans again instead.
- The notification-area icon comes back after File Explorer restarts. Signing out or shutting down closes SpaceTide without the question about the notification area, and a window opened during a background check runs at the usual priority.
- Cleanup: "Show" for a developer folder works when another scan is on show, and a row's button waits until the row is measured. After an uninstall, the freed space is read from the scan on show.
- Explore steps to a folder that still exists when a refresh removes the one on show. The sunburst forgets the pointer's place from before a new layout.
- A scan time typed in the digits of another script is refused instead of failing, and a slow regular-expression search stops within a thousand names.
- Only one copy of SpaceTide waits in the notification area at a time. A copy opened while one waits (from File Explorer's menu, or with a folder to scan) is a plain window that closes when it is closed, and a second start with Windows ends at once.
- A network drive whose server is off no longer holds up the window. The notification-area icon's tooltip is worked out in the background, its menu waits at most 0.3 s for the drive, and a scan of all local drives asks only the local ones about themselves.
- An error before the window shows ends the start with a message, instead of leaving SpaceTide running with no window.
- Move and sort moves a downloaded file to a FAT32 or exFAT drive. Such drives cannot keep the "downloaded from the internet" mark, and the move was refused as a copy that did not read back the same. Any other data stored beside a file that such a drive cannot keep still stops the move, and the message now says which.
- Recover: damaged files whose lists name the same parts again and again, or more parts than any file has, are found damaged at once. A HEIC picture of half a megabyte took 13.7 s in the search of free space and takes 0.1 s, and such a cabinet, TIFF, font or ZIP archive was called complete. A damaged PNG or JPEG that says it is millions of dots across saves nothing, where it could fill the drive with blank rows.
- In a small window, File types shows its last column whole and its rows line up with the column names, Apps & games shows the whole "Open folder" button, Search's first hint stays below the column names, and the list of tools scrolls to the page on show.
- The light theme starts with Mist, a soft sea-gray, so the window no longer glares: the side panel, the page and the cards were near-white and pure white. Its text stands at 7 to 1 and more, as before (the small gray text at 7.7, it was 7.2). Paper, the white one, is still in Settings → Appearance → Light palette, and whoever picked it keeps it. In the light themes, green, amber and red words are a shade deeper where they stood under 4.5 to 1 on the page, the side panel or their own pale tint, such as the title bar's Fast scan pill.
- Cards cut what they hold to their round corners: a list's column names, a scroll bar or a footer no longer square them off. In a dark look a card's edge is quieter, scroll bars are slim until the pointer is on them, and where a list's two scroll bars meet there is no longer a bright mark.
- A click on the regular expression switch of a search box leaves the box lit and the text where you type.
- The sidebar is as wide as you drag its edge, from 184 to 320 points, and double-clicking the edge gives the standard width back. A name too long for it ends in an ellipsis.
- Every list and menu a button opens stands 6 points clear of the button instead of touching it: Explore's Expand, Tree options, Layout, chart and Export menus, the pickers (such as "File count"), Rename's "+ Add a rule" and "Presets…", the tasks menu in the status bar, the "Updating" card and Recover's calendar. The gap is the same when a menu opens above its button for want of room below, and a submenu no longer covers the edge of the menu it opens from.
- Explore: the mouse wheel opens a folder for each notch, every notch counted, and a touchpad's small turns add up to a notch. Notches that come faster than the chart is drawn are taken together, so the chart is drawn once, for the folder the spin ends in. Each folder shows at once instead of fading or growing into place, and the folder list follows once the chart is drawn. A quick spin of twelve notches over a folder ten levels deep went two or three folders down and goes all ten, and each folder is on screen in about 10 ms where it took 20 to 25.
- Explore: a double-click in a chart other than the treemap opens a file in its program, and on a folder it opens that folder once, where it went two folders down. The mouse's back button goes back, as Alt+Left does.
- Explore: up to four charts side by side. The new button beside Color adds one; each has a heading to choose its chart and a button to close it, and all of them follow the same folder and selection.
- Explore has a Free space switch beside the folder map's Levels and above the treemap.
- Explore: a right-click on a row of the folder tree opens its menu without picking the row, so the chart stays where it was. The row stays shaded while its menu is open. "Show in chart" in that menu picks the folder and moves the chart to it, and is greyed out when the chart already shows that folder.
- Explore's Layout menu draws each layout beside its name, and adds "Swap tree and chart", "More room for the tree" and "More room for the chart". The handles that move the tree and the chart look like buttons: a click opens the Layout menu, and a drag shows a compass of the four sides to drop the pane on.
- Dragging a column divider in a list: the columns on its right share the change instead of the nearest one alone, and in Explore's tree none gets narrower than its figures (one was cut down to 24 points). When you let go, the name column takes up or gives back room, so the table fills the view whenever it can. Explore's tree no longer shows a sideways scroll bar for 2 points whenever its vertical one shows.
- Explore: in a scan of several drives (This PC), opening one drive lists that drive alone under "This PC > G:\". The list kept every drive under that path, so another drive's files looked like they were on G:\. Up, Back or This PC in the path list all the drives again, with the folders that were open still open.
- Explore: each pane's move handle shows a four-way arrow and the word "Move", not a column of dots.
- SpaceTide no longer asks for administrator rights at every start. It starts with your own permissions and offers to restart as administrator for Fast scan, or, if you switched Fast scan off, to turn it back on. Turn off "Show reminder at startup" to skip that message. "Fast scan reminder" in Settings brings it back. Started as administrator, Fast scan is on unless you switched it off. "Start as administrator" in Settings asks at every start for those who want it; it is off until switched on, also where an earlier version saved settings.
- The installer puts SpaceTide in Program Files for every user of the PC and asks for administrator rights once. SpaceTide asks for those rights itself, and only administrators can change the program there; in your own folders anything running as you could replace it. A copy an earlier installer put in your own folders is removed first; settings and scans stay. The license, the installer and the program name Zitah LLC as the copyright holder.
- Explore: choose the folder tree's columns with the Columns button under it, in Tree options or with a right-click on the column names, and drag a column name to move it. Besides the usual ones there are On disk, Size, Folders and Type. An installed app is named in a column of its own instead of beside the folder's name, where it could cover it. Reset columns brings back the usual ones.
- Explore no longer has the item details card. Its figures are columns, its buttons are in the item's menu, and its notes show on the name when the mouse is over it: a drive's share of the drive, its free space and the space no scanned file accounts for, a folder much larger than the space it takes, a file with more than one name, and the installed app a folder belongs to. The app column names the launcher an app came with and when it was installed. Uninstall stays in the menu, greyed out with the reason, for an app only its launcher can remove.
- Switches now show which settings take effect immediately, including chart labels, free space, the action log filter and individual rename rules. Checkboxes select drives, days, files and options for the next operation.
- Explore filters: hide folders by name or full path, files by name, size or age, and hidden or system items, or show only files with certain names, with wildcards or regular expressions (Settings → Explore → Filters, or Tree options → Filters). Explore's list, totals and charts follow at once, without scanning again; every other page keeps every file. The footer of the folder list says how much the filters hide, with a menu to pause or clear them.
- The Size proportion bars can take a color for each folder level, each one yours to choose (Settings → Explore → Folder list). Apps & games and the Cleanup preview follow.
- The treemap's light can come from any side, and its brightness, how high the tiles rise, how much flatter the tiles inside a folder are, a grid between the tiles and the color of the selection outline can be set (Settings → Charts → Customize a chart). As they come, the treemap looks as before.
- A scan can run at lower priority, so games and video stay smooth while it reads (Settings → Scanning → Advanced scan options).
- Every running job can be paused, not only a scan. The scan card and each job in the footer have a round Stop and Pause before their names, in one column, so a long or changing title never moves them; a job's progress card has the same Pause beside Cancel. A paused job says so in amber, with a pause sign where its spinner turned and a "Paused" badge by its name. Cleanup, deleting and erasing files, build folders, drive health, Duplicates, Rename, Move and sort, and Recover's search, checks and restores wait before their next file, and their times and estimates leave the pause out. A drive speed test cannot pause; its greyed Pause says why. The scan card's title no longer starts a little to the right when it shows no percentage.
- The top right of the window shows how much memory SpaceTide is using, updated every second and counted as Task Manager counts it. Pointing at it opens a card that says what the figure is, with a graph of the last five minutes, the highest in that time, its share of the PC's memory, what it comes to with the Windows files it shares, the memory set aside for it and what .NET objects hold. Settings → Appearance → Memory use turns it off. The Fast scan switch that was there is gone: Settings → Scanning → How drives are scanned does the same, and Enable Fast scan on a drive card turns it on.
- Explore with charts side by side: a turn of the wheel with the name cloud on show is drawn in about 10 ms where it took one to six seconds, and a quick spin goes through in half a second instead of six or seven. The cloud places the first names with the frame that shows the folder and the rest a few milliseconds at a time while the window has nothing else to do, each name showing as it is placed; the finished cloud is the same. The treemap draws a folder in about 9 ms where it took 35 to 65 ms.
- Search, Largest files, Recover, Rename, Move and sort and the other boxes that search as you type show the results at each key when the search takes under 40 ms, where they waited 140 to 350 ms after the last key. A slower search still waits for a pause, as long as the last one took. In Search over C:\Windows the results show 28 ms after the last key instead of 216.
- Pages open sooner the first time: once the first page is drawn, SpaceTide prepares the code of the others while it has nothing else to do. Explore opens in 133 ms instead of 180 and Changes in 42 instead of 86; the start itself is as quick as before, and the prepared code takes about 10 MB of memory. A page fades in over 80 ms instead of 160.
- Settings is in eight sections, listed beside the page and shown one at a time: General, Appearance, Explore, Charts, Scanning, Scheduled scans, Sizes and lists, and History and data. Each section and card has its icon, and in a narrow window a setting's control goes under its words instead of squeezing them.
- The search in Settings looks through every section at once. It finds a setting by its name, description, choices, card or section, and by other words for it ("night mode" finds Light or dark), whatever the capitals, accents or British spellings. It marks the words it found and says how many settings each section has. When nothing matches, it shows the settings a letter or two off, or offers words to try. Enter goes to the first setting found and Ctrl+F to the box. It takes plain words, so it has no regular expression switch.
- New in Settings: Animations, to show pages and notifications at once instead of fading and sliding them in; Zoom and Sidebar width; Size unit and Decimal places, as Explore's Units menu sets them; Hide empty folders for Explore; and Remember recent searches.
- **Add files or folders…** in Rename and Delete is one view instead of a Browse and a Search section. The list on the left shows the open folder and, once you type a name or set a filter, what a search below it finds; what you tick waits under **Items to add** on the right, where each item says what it adds, and nothing reaches the tool before you choose **Add**. **Add all matching** takes a whole search result, and paths can be typed, pasted or dropped in.
- Rename says what a folder adds. Renaming a folder changes only the folder's own name, so for the folders among the items to add you choose **The folder itself**, **Files inside**, **Folders inside** or any of them, and **Include subfolders** for every depth. One choice holds for all of them, and the arrow beside a folder gives that folder its own. Folders dropped or pasted on the Rename page ask the same before anything is added, and offer your last answer.
- A folder added to Rename is read from the disk once, for the count and for the list. A folder of 100,000 files in 7,600 folders is added with everything in it in 0.14 to 0.2 s where it took 0.5 to 0.6 s, and one of 2.47 million files in 358,000 folders in about 7 s where it took 30 s. Memory rises to about 0.9 GB while that larger folder is added, falls to about 510 MB for its 2.8 million rows once the read is let go, and to about 50 MB when the list is cleared. A large folder that Explore or a tool has already scanned shows its count at once from that scan, and is read when you choose **Add**.

## 1.1.0

- Browse and search available results while other locations are scanning. Overview shows recent scan groups and offers ejection for supported removable drives.
- Explore adds a nested Folder map, customizable chart palettes, and exports of chart images and folder data.
- Inspect NTFS owners and access rules on demand. Filter a permission report and export matching entries across pages.
- Review a list of files before recycling, deleting or overwriting them. The default is the Recycle Bin. Overwrite options include verification.
- Follow active and queued work across panes, stop tasks where they started, and page through long result lists. Explore’s folder tree scrolls continuously.

- **An installer, and a portable copy that keeps its data beside it.**
  - `build.ps1 -Package` makes `dist\SpaceTide-<version>-setup.exe` with Inno Setup 6 (`installer\Spacetide.iss`):
    for the signed-in user only and without administrator rights, into `%LOCALAPPDATA%\Programs\SpaceTide`, with the
    license to read first, a Start menu shortcut, a desktop one if asked for, and an uninstaller in Apps & Features.
    A newer installer updates the one there in place. Uninstalling leaves settings and scans alone, and also removes
    what the app added to File Explorer's menu and to the start with Windows when they start that copy.
  - It also makes `dist\SpaceTide-<version>-portable.zip` (unzipped in `dist\SpaceTide-<version>\`): the program,
    `LICENSE.txt`, `README.txt` and `portable.txt`. With `portable.txt` beside `SpaceTide.exe`, the app keeps its
    settings and scans in a `Data` folder beside it (`Core\AppData.cs`), or in the usual place where that folder
    cannot be made; `SPACETIDE_DATA` still wins over both.
  - What it costs: one look for `portable.txt` the first time the data folder is asked for, about 6 µs. The release
    build is 512 bytes larger (1,573,888 to 1,574,400).
  - Checked: 812 fixtures pass, six of them new (`Cli\Tests\DataFolderFixtures.cs`: no `portable.txt`, a portable
    copy's first and next start, a `Data` folder that cannot be made, `SPACETIDE_DATA`). On a PC: the installer
    installed and uninstalled silently, leaving nothing, and its uninstall removed File Explorer's menu and the start
    with Windows of its own copy only; the portable zip unzipped and `--speed-test` run from it wrote to `Data\`.
- **Rename by what a file says of itself: when a photo was taken, a song's artist and title.**
  - **Date** writes the day a file was last changed, made, or - new - taken: when a photo was taken (EXIF) or a film
    recorded, as the file itself says. **New name** takes `{taken}` (`{taken:yyyy-MM-dd HH.mm.ss}`), `{camera}`,
    `{artist}`, `{title}`, `{album}` and `{track}` (`{track:3}`), under the rule's **Options**; **Ready-made...** has
    "Photos by date taken" and "Songs by their tags".
  - Read: JPEG and the camera raws built on TIFF (CR2, NEF, ARW, DNG, ORF, RW2, PEF, SRW, NRW); MP4, MOV, M4V and
    3GP's recording date; MP3 (ID3 2 and 1.1), FLAC, Ogg and Opus, and M4A tags; a PDF's or PNG's title. HEIC and CR3
    are not read yet. The reader is Recover's (`FoundMeta`), now keeping each part apart (`Core\FileTags.cs`).
  - Read once, the first time a rule asks - up to eight files at a time, with how far it has got under the list - and
    kept while a file's size and last change stay the same. A file only in the cloud is never opened (that would
    download it). A file that does not say what a rule asks keeps its name, and the list says why; under the list
    such files are counted apart from names Windows refuses ("1 does not say what the rules ask").
  - What it costs, measured (`--bench-rename`, six runs each of the build before and this one, in turn, on a busy
    PC): a plan without these rules as before (20,000 files 18.3-23.8 ms before, 18.4-24.2 now; 500,000 made-up
    names, pattern, date and new name 265-651 and 241-563 ms); 20,000 photos with EXIF read in 127-722 ms (from
    Windows' cache), and their new names from `{taken} {camera}` worked out in 21-29 ms against 20-29 from their own
    dates. The release build is 11,264 bytes larger (1,558,016 to 1,569,280). The table is in How it works.
  - Checked: 802 fixtures pass, ten of them new (`Cli\Tests\RenameTagFixtures.cs`: photos, songs and a film written
    to a folder and renamed through the page's own plan; what is said of a file without a date taken, of one in the
    cloud, of a template asking what a file does not say; tags kept and read again) and Recover's own names unchanged;
    `--render out.png --view rename --action "<folder>|date:taken"` and `|name:{taken:yyyy-MM-dd HH.mm.ss} {camera}` on
    two photos with EXIF, a screenshot and a film: the new names, and the reason beside each file that keeps its own.
- **Search narrows down by size, date, kind and folder.** Mixed with words and patterns as you like, written the way
  the well-known search tools write them: `size:>1gb`, `size:10mb..50mb`; `date:today`, `date:7days`, `date:2024`,
  `date:>2024-06-01`, `date:2023..2024` (`dm:` too); `ext:mp4;mkv`; `video:`, `audio:`, `pic:`, `doc:`, `zip:`, `exe:`,
  `code:`; `file:`, `folder:`; `path:steam`, or a word with a backslash for what is in a folder (`downloads\`,
  `2021\*.mov`); `!word` for not, `a|b` for either, `"two words"` as written. A filter that cannot be read says what it
  needs. The same filters work in Largest files' name box and in the filter of "Move and sort", where a folder just
  listed gives the size, date and folder. The Search page names them under its hint while nothing is typed.
  - What it costs, measured (`--bench-search`, 3 million names, three runs each of the build before and this one in
    turn): every search finds the same names as before, and the times overlap run for run on a busy PC (`setup` 6.4-18.0 ms
    before and 5.5-10.3 now, `*.mp4` 12.7-26.2 and 11.7-20.3, `/\d{4}-\d{2}/` 212-312 and 249-326, Largest files
    6.1-9.9 and 5.5-10.2); `size:>3mb` takes 4.6-8.5 ms, `date:7days` 1.8-6.0, `path:holiday` 12.9-19.5. The release
    build is 17,920 bytes larger with the command line below (1,544,704 to 1,562,624). The table is in How it works.
  - Checked: 41 new fixtures - each filter against the same question asked of every entry of the made-up drive one
    at a time, the stretches of time by a clock that stands still, sizes and times that are not, quotes, not, either,
    what the list marks - and `--render ... --view search --action "video: size:>1gb !path:steam"` (17 found in 9 ms).
- **Search and export from a command line.** `SpaceTide.exe --find "*.mp4 size:>1gb" D:\` lists what Search would
  find below a folder, the best match first (`--top`, `--files`, `--folders`), or with `--csv found.csv` writes all of
  it to a file; `--export folders.csv D:\` writes every folder with its sizes and counts - the file Explore's Export
  button writes - and with `--files` every file. Both scan first, as the window does. Four fixtures run them on a
  folder of their own.
- **A page's second choices are pickers, and Rename's rules a list.**
  - **Pickers**: the order of a list, the kind and age of its files, what a chart's colours stand for and which
    size it shows were second and third rows of segments beside a page's main switch. Each is now one button that
    says what is chosen and opens the choices as a list (`Controls\Picker.cs`): Sort on Search and on Apps & games,
    Kind and Age on Largest files, Colour and Size on Explore, Smallest file on Duplicates, Show on Recover. A page
    keeps one row of segments, for its main switch; Largest files has one row of filters, as Search has.
  - **Rename**: one **+ Add a rule** button lists the nine kinds of rule with what each does - they were nine
    buttons in a row under the first rule, ten things to read before the first name was changed. What few need -
    capitals, regular expressions, how a number is padded - waits under a rule's **Options**, and is on show from
    the start when one of them is in use. A rule is taken away with **Remove rule**, in words: a bare x at the end
    of the card was read as closing it. Clear shows only while there is something to clear.
  - **Move and sort**: how a taken name is settled is asked beside the button when a name is taken, not as the
    dialog's last question for every move.
  - **Seen in every look**: a scroll bar's thumb and the outline of a box to type in stand at 3 to 1 against what
    is behind them in all eight looks - the look's line colour taken towards its text until it does - a row pointed
    at or picked is seen as such, and a light look's chosen segment has an edge. The fixtures measure all of it.
  - **A drive's gauge** writes its figure in two colours: what is under the water line in the ink that reads on the
    water, what is above it in the text colour. In one colour, half of "66%" was dark on dark.
  - **Treemap**: a folder's block of small items is a muted tone of its branch, where one slate for all of them
    was lost against the dark frames.
  - **File types**: the folder under the title and "Choose folder..." sit where the Largest files page has them
    (they were 8 and 26 px lower).
  - What it costs, measured for these changes: the looks' first use took 7.1-9.3 ms and takes 8.0-9.2; the treemap
    of C:\Windows (194,668 files) drew in 22-31 ms the first time and 4-7 again, and draws in 25-37 and 5-6; a saved
    scan of C:\Windows was on screen after 177-214 ms and is after 176-188. The release build is 11,264 bytes
    larger (1,533,440 to 1,544,704).
  - Checked: 755 fixtures pass (two new, for what every look must show); `--render-all` passes; `--render out.png
    --demo --view files --choose "Audio|> 3 years"` ends with `PICKER PASSED`; on four files of its own the Rename
    page's `pick:Number`, `options:1` and `drop:1` add the rule, show its switches and take it away again.
- **Pages use the width of the window.** On a wide or maximized window Overview, Cleanup, Changes, Drive health,
  Settings and About each stood in a column at the left - of four different widths - with the rest of the window
  empty. They now stop growing at one of two widths (1,280 for pages of cards, 900 for pages of sentences) and stand
  in the middle beyond it, the room left over shared between both sides.
  - **Overview**: the drive, Linux and "scanned together" cards fill their rows in the same columns, so every row
    ends where the cards above it end; they were cards of a fixed width with a strip left over at the right, a
    different one at every window size. The row of tiles ends there too (it stopped 14 px short).
  - **Drive health**: a drive's figures share the width of its card (none narrower than its text, none wider than
    280), where they left a quarter of it empty; five that do not fit one row stand as three and two.
  - **File types**: the bars are as long as the list has room for. The room used to go to the column of kinds - one
    short word, then a gap of up to 1,300 px before the sizes.
  - **Apps & games**: a name stops growing at 520 px and the location takes the rest, shown whole; the name column
    took it all, so on a wide window a name stood 1,300 px from its size while its folder was cut short. A width
    set by hand for the location is kept.
  - Checked: the fixtures work out the rows of cards for seven widths and the columns with a limit (two new, 753,
    all pass); every page pictured at 2,560 x 1,400, 1,500 x 940 and the smallest window, 1,040 x 640;
    `--render-all` passes as before (the words level with their rows on all 14 pages, both themes, every look).
- **Cleanup measures twice as fast**: everything the page lists in 1.4-1.9 s instead of 2.7-4.0 on the test PC. A
  cache of 103,000 files in tens of thousands of small folders was walked one folder after the other (2.5-3.3 s);
  the folders of a level are now listed side by side (1.1-1.4 s), by as many threads as deleting uses on that drive.
  The same files are found. `--bench-cleanup` times it; it only reads.
- **Move and sort**: when the dialog opens with files of a scan it reads their sizes and dates again on all cores,
  20,000 in 31 ms instead of 189-201; and a plan in which every name gets a number takes 228-277 ms instead of
  305-383, as "is this name taken" is one question to Windows instead of two. The plans are the same.
- **Kinds, File sizes and Timeline draw sooner the first time**: 17-20 ms instead of 32, 11-12 instead of 28-29 and
  29-37 instead of 41-48, on a folder of 2.1 million files - the folder is walked on all cores too, not only counted
  on them.
- **Move and sort works its plan out 35 to 90 times as fast.** The "Move and sort files" dialog works the plan out
  again at every change, and asked Windows twice for each file which drive it is on - about 0.1 ms a time - so
  20,000 files took 4.6-6.3 s. It now asks once a folder, asks nothing of a path in a folder that is not there yet,
  and goes through the files on all cores: 69-132 ms, or 0.3 s when every one of the names has a number added. Each
  plan is the same as before. Whether a path is inside Windows, Program Files or an installed app's folder is told
  without making any text, for each of the apps. `--bench-organize` times it.
- **Largest files on all cores**, at every change of the folder or a filter: the 1,000 largest of 3 million files in
  5-7 ms instead of 40-76, by kind in 11-13 ms instead of 424-442, by name in 15-18 instead of 322-441, by a regular
  expression in 159-173 ms instead of 2.2-2.8 s. The same rows, count and bytes as before; `--bench-search` now
  times the list too.
- **Four charts draw faster the first time**, on a folder of 2.1 million files: Kinds in 31 ms instead of 100-103,
  File sizes 26-29 instead of 36, Timeline 43-49 instead of 54-56, the name cloud 43-48 instead of 57-60 (and 21-24
  instead of 29-30 when drawn again). Their files are put into months, sizes and kinds on all cores, and the name
  cloud tells whether a word fits with plain numbers.
- Words and icons level with their rows. In Cleanup each item's tick and icon stood at the top of its row while its
  size and button were in the middle - 4 px apart on a row of two lines, 13 px on one of three; now all four share the
  middle. Drive health's tick rode 2 px above "Nothing to do", and the note beside "Bigger wins" 3 px above the
  heading's baseline. `--render-all` checks every page for this now (`align.txt`).
- Regular expressions done properly in Rename and Search, and what was found marked in colour.
  - **Search marks what it found** in every name shown: each word, wherever it is; the letters a pattern pins down
    (`*.mp4` marks `.mp4`); a regular expression's every match, each of its `( )` groups in a colour of its own -
    a soft tint behind the letters and a line under them in the group's colour - and the rest of the match in the
    look's accent. A name too long for its column is shortened at the front ("…the beach - IMG_20240715_1407.jpg")
    instead of losing the match at the end; the whole name is in its tooltip.
  - **The best match first, for words and regular expressions alike**: the name itself, then one that starts with
    it, then one where it starts a word (`cat` in `My cat.jpg`, `my_cat`, `holidayCat`; `2024` in `IMG2024`), then
    the rest (`concatenate`). Regular expressions were not ranked at all. The ranking is now worked out on all
    cores while searching, so words became quicker: on 3 million made-up names `setup` 8.7 to 5.1 ms, `e` 17.9 to
    14.0 ms; regular expressions as before.
  - **A pattern that cannot be used says why in plain words**, in Search, Rename and the name filters: "A ( is
    never closed: a ) must end what it holds. For a bracket itself, write \(." instead of .NET's "parsing "(abc" -
    Not enough )'s.". `*.mp4` with `.*` on is told that any text is `.*` and names ending in .mp4 are `\.mp4$`.
    And when nothing is found, a search that reads like the other kind offers it: "Search for it as a regular
    expression", or "Search for *.mp4 as a pattern of names (.* off)".
  - **Rename's replacement**: `\U` and `\L` put what follows in capitals or small letters until `\E`; `\u` and `\l`
    change the next letter only - `\u\L$2, \u\L$1` makes `JOHN SMITH` `Smith, John`. `${name}`, `$&` and the other
    .NET forms work as .NET reads them. A `$3` (or `${year}`) the pattern has no group for is shown as a problem
    before anything is renamed; it used to go into every name as "$3".
  - **Extension too**, a new tick on Replace: the pattern sees the whole name, so its `$` is the end of the
    extension and `\.jpe?g$` can become `.jpg`. Off, as before, the extension is left alone - and when a pattern
    with `\.` in it then changes no name at all, the page says to tick it.
  - **Rename's preview tells where each part of a new name came from**, when a regular expression's Replace is the
    rule (an Extension rule beside it is fine): each group in its colour in the old name and again where the
    replacement puts it - `IMG_20240715_1407` becoming `2024-07-15 Lisbon 1407` shows 2024, 07 and 15 in three
    colours in both - what the match takes out struck through in red, the replacement's own text in green. A group
    the replacement does not use is coloured and struck through. With other rules, the letter-by-letter comparison
    as before.
  - Checked: 15 new fixtures (745, all pass): what is marked for words, patterns and regular expressions (nested and
    named groups); the ranks, and the whole demo scan found in rank order; the plain-words reasons for nine kinds of
    broken pattern; `\U \L \E \u \l`, named groups, `$&`, `$'`, `${1}0` and `$$`; a missing group as a problem;
    Extension too; the preview's parts for a swap, the camera names, an unused group, `$&`, an Extension rule beside
    it, and that it steps aside where it cannot tell it; and in every look, text on each mark at 7.5 to 1 or more
    (9.8 light), the group lines 3.2 to 1 against a card and at least 62 apart. `--render-all` passes as before
    (theme switch, looks, simple view, chart room and input, Settings search). `--bench-search`, four runs each way
    in turn. Looked at: Search with words, `*.mp4` and a regular expression of four groups, dark and light; long
    names shortened at the front; the hint offering the other kind of search; Rename with the camera-name pattern
    and with four groups turned round. Not tried: typing by hand in the running app.

- **Recover names and dates what it finds in free space**: a file found there had no name and no date - those were
  in its record - and came back as "Found 0001.jpg", dated the day it was found. What the file says of itself is
  now read when it is found: when a photo was taken and with what (its camera's EXIF notes), a song's artist and
  title (ID3 tags, FLAC and Ogg comments), when a film was recorded (MP4, QuickTime), a picture's or a document's
  title and date (PNG, PDF). It is listed and restored as "Found 0412 - 2019-04-03 10.20.30 Canon EOS 5D.jpg" or
  "Found 0090 - Nina Simone - Feeling Good.flac", dated that day, and the list shows when it was taken or
  recorded where a deleted file's date would be. On real files laid out as free space: 84 of 116 photos, all 60
  QuickTime films, all 60 FLAC songs and 4 of 8 PDFs say so; the search finds the same files and takes no longer.
  Nothing of it decides whether a file is whole. `--free-space-trial` counts it, and reads every file found again
  to see that it says the same.
- **Photos are checked half as fast again**: taking a JPEG's picture data apart block by block - Recover's check of
  a photo, and how the search of free space finds where one ends - ran at 89-91 MB/s on one processor; it takes the
  bytes from the reader's buffer up to eight at a step and looks codes of up to 11 bits up at once, and runs at
  133-148 MB/s (400 photos, 941 MB). Every verdict is the same as before, damaged copies and what is saved of them
  included (`--check-files --damage`, compared line for line).
- **Drive health** (under "More tools"): every drive in the PC as a card - what it reports about itself, read
  without administrator rights: an NVMe SSD's health log (temperature, spare room, share of its rated life used,
  data errors, power cuts, and the minutes it has spent above its warning and critical temperatures), a SATA
  drive's SMART attributes, IDENTIFY data and device statistics (replaced, waiting and unreadable sectors, cable
  errors, rotation rate), the PCIe or SATA link it runs at and the one it can do, write caching, TRIM, and when
  Windows last optimized each volume. A verdict - "Good", "Keep an eye on it", "Back it up now", or "Not reported"
  for a drive that tells Windows nothing - with its reasons, and what would help in plain words, each with the page
  or Windows tool that does it: cooling, room on a nearly full SSD, a faster slot or port, a cable, write caching,
  TRIM, Optimize Drives, a backup. A hard disk at rest is not woken unless asked. All drives are read at once: five
  (three NVMe SSDs, two SATA disks) in 65-80 ms on an idle PC; a SATA disk that another program reads hard takes
  0.6 s, as its questions wait for the reads to drain.
- **A speed test of any drive**, on the same page and as `--speed-test D:`: large blocks (1 MB, 8 at a time), and
  small ones (4 KB) 32 at a time and one at a time, read and written for 2 seconds each with Windows' cache left
  out, on a test file of its own that Windows removes however the test ends. Requests are kept waiting at the drive
  by an I/O completion port, so "32 at a time" is 32 at the drive. A Samsung 990 PRO on PCIe 4.0 ×4 read 6,991 MB/s
  and wrote 6,819 MB/s in large blocks (its maker says 7,450 and 6,900), the whole test in 9.4 s. Each result is
  kept (the last 12 of each drive; Settings clears them) and set beside the drive's last one and what its
  connection can carry. `--drives` prints the page's readings and advice. The release build grows by 68 KB
  (1,411,584 to 1,480,704 bytes); starting is as fast as before (window after 199-218 ms against 205-268 ms over
  nine runs each in turn, one run of each slower), as the page is made only when it is opened.
- **The search of free space on an SSD is a third faster**: an SSD gets 32 reads at once (a hard disk keeps 4),
  and the readers no longer stand in each other's way. They took their stretches from one shared queue that woke
  every waiting reader at times: 64 readers made the search four times slower, not faster. Now each stretch wakes
  one reader, and none while all are busy; the checkers take their beginnings the same way. On the test PC's NVMe
  SSD, 10 GB of free space took 5.5-5.8 s and takes 3.5 s, the same files found. The command that searches says
  how long it waited for the drive and for its checkers, and takes `--reads-at-once N`; `--bench-free-space` times
  the search on a made-up drive, its reads costing nothing or read from a file (`--from-file`).
- **...and runs further ahead of its checkers**: it kept four beginnings of files for each checker under way
  before it waited for the first, so one slow follow-up - a film, an archive - held up the quick ones behind it,
  and the search of that SSD waited 1.6 of its 3.4 s for checkers that were mostly idle. Now 32 for each, and a
  gigabyte read; each beginning waits with only what it was met with (a few dozen KB for most, where each held
  256 KB) and lets go of it once followed up. On that SSD 10 GB now take 2.8-2.9 s (3.4-3.5 s before), finding the
  same files; on 874 real files laid out in memory, the first time round 1.8-1.9 s (2.5-2.9 s before). A search
  stopped by hand takes in nothing more of what it read ahead.
- **Deleting many at once is fast**: a list of separate files - what Search or Duplicates deletes for good - went one
  file after the other; the files of a drive are now deleted on as many threads as one folder's are, 20,000 files in
  448-490 ms where they took 1,302-1,312. What was deleted then comes out of the scan in one go: every item searched
  and shifted its folder's list on its own before, so a folder of 100,000 selected files held the window for 1.1-1.2 s
  where it now takes 12-16 ms, entry for entry the same; and whether each item is really gone is asked on other
  threads, not on the window's (two calls into Windows an item). The Duplicates page no longer looks for each copy's
  set among all the sets, and takes a copy out of the scan by the entry the search found.
- **Charts no longer hide what is larger after a delete**: a folder emptied by a delete (or a copy that became a hard
  link of size zero) kept its place among its siblings, and the sunburst, icicle and squares charts, which stop at the
  first item too small to draw, left every larger one after it out. Each folder that changes size now moves to its
  place, largest first.
- **Explore's list after a delete**: "Show more" below a folder of more than 250 items skipped one item after an item
  above it was deleted, could bring a deleted item back with a column sort on, and showed an item twice that had
  been opened on its own from further down (from a chart or Search). It now works out from the rows themselves what
  is shown, and counts what is left again after a delete.
- **Search**: sorted by folder, 2 million matches take 79-89 ms where they took 121-172 (a lock and a look-up in every
  comparison, for what only one thread ever compares); "Open all in Rename" and "Move all found" look for every file
  found on another thread instead of holding the window.
- **Moving 3,000 files of one name into one folder** (cover.jpg from every album folder): each file tried every name
  from "cover (2).jpg" up again, each asked of the drive - 4.5 million questions. Each number is now tried once; the
  names come out the same.
- **Fixes**: a Fast scan that could not read every piece of the drive's index (the volume route lets a few go) is no
  longer kept as the starting point of later refreshes, which carried its gaps on for up to 50 refreshes or 3 days.
  When reading straight from the disk failed part-way for one drive, the switch that sent that drive's scan through
  the volume instead was shared by every scan - scans of other drives at the same time were sent the slow way too,
  and two such failures at once could leave it on until the app was closed; it is now the scan's own. A record left
  over from an earlier file whose base record a new file took while the index was read no longer gives the new file
  the old one's size and names (its sequence number is checked; `--bench-mft` holds 53 such records and fails
  without the check). A standard scan that could list a folder only in part now marks it as not read in full
  instead of passing it for complete, and counts the error once. Watching an uninstaller no longer keeps a scan the
  app has replaced in memory for up to half an hour. File types no longer shows a slower, earlier count under the
  folder picked since. And a delete made while a search walked the scan could leave the search's list of what is
  still there marked as current.
- **Scans start listing at once, and Fast scan's checks run on all cores**: a standard scan of an NTFS drive or folder
  read what the change journal still holds (the files being written right now) before it opened its first folder;
  that reading now runs alongside the listing, as it does for Fast scan, its position still taken before anything is
  listed - 16-37 ms off every such scan on the test PC. After a Fast scan has read the drive's index, the check of
  every record's name and parent was two passes on one processor; it is one on all of them, 4-7 ms becoming 0-1 ms
  for 2 million records. Where else the time goes was measured too, and what did not pay was left out (see
  `docs/how-it-works.md`): Fast scan reads the index as fast as the drive gives it (11 GB/s on a PCIe 5 SSD), and a
  standard scan's time is Windows' own, opening folders one after another however many threads ask. A new
  benchmark, `--bench-mft`, Fast-scans a made-up index of 2 million records from memory and, with `--file`, from any
  drive the way Fast scan reads one - no administrator rights needed - checking every entry; the standard scan's
  account of its threads now counts the folders opened by their whole path, which it left out.
- **Long lists sort on all cores**: File Explorer's order of names (the Rename list as a folder's files join it, a
  click on one of its columns, the Organize dialog's Name and Folder columns) and Explore's order by name are
  Windows' own comparisons, made one at a time. A list of more than 16,384 is now sorted in pieces on every core and
  merged: 500,000 names in 120-127 ms where one thread took 0.7-1.2 s, 100,000 in 23-24 ms where it took 115-184. The
  order is the one a single sort gives. What else was tried to make the program faster and smaller - compiled
  regular expressions, the .NET trimmer, more compiling ahead at start - and why it was left out is in
  `docs/how-it-works.md` ("The program itself"). `CONTRIBUTING.md` explains how to measure performance.
- **A quick second click on a Rename column header is no longer lost**: clicked again before the first sort was
  done, the header's arrow turned round but the list stayed as the first click left it. The second click now sorts
  the list both clicks saw, so the list always ends in the order the arrow shows.
- **The search of free space keeps up with fast drives**: every beginning of a file is followed up on another
  processor (half of them, eight at most, each with a reader of its own) while the drive is read on, and taken
  in in the order it lies on the drive, so the same files are found; the search for an archive's end record or a
  document's end marks passes over every byte that cannot matter instead of taking each in turn. On 874 real files
  (5.9 GB) laid out as free space in memory, the search took 23.1 s and takes 5.0 s - 1.2 GB a second - finding
  the same files. On a hard disk the disk is the limit and nothing changes; on the test PC's NVMe SSD, 6.4 s for
  10 GB with one thread following up and 5.7 s with eight - there the drive was what it waited for (above).
  (`--free-space-trial` takes `--checkers N`, and so does `--search-free-space`.)
- **A command's report can no longer end it with "Something went wrong"**: a command run with `--out` wrote its
  report without a thought for the file being in use. Two copies of one search, given the same file, finished in
  the same moment on a real PC; the second said "Something went wrong" after 24 minutes of work and stayed in
  memory without a window. A report whose file is in use is now tried again for a second, then written beside it
  under a name of its own, and where it cannot be written at all the command says so and ends. And whatever goes
  wrong in a command from now on is written to `crash.log` and the command ends: none can be left in memory
  without a window any more - one started as administrator could not be ended by its user then.
- **Duplicates on a hard disk**: a batch's files are read in the order of their numbers in the drive's index (by
  path where a scan has none) instead of the order their sizes give, which is all over the drive, and the first
  look at them goes four files at once there. Measured on an idle 26 TB hard disk, on files nothing had read: the
  first look takes 8.7 ms a file where it took 16.4. A whole search of a hard disk has not been timed with it; on
  an SSD nothing changes. The rest of the app was timed again for this - scan, search, rename, delete, the FAT
  scan, the saved scan - and stands where its measurements put it: what is left there is Windows' own work.
- **Recover**, a new page (under Cleanup in the navigation): deleted files that can still be had back, and an honest
  word about the ones that cannot.
  - **In the Recycle Bin**: your items from a drive, read from the bin's own notes - no administrator rights needed -
    each put back where it was, exactly as it was. Nothing is overwritten: an item whose old name is taken stays in
    the bin, and an item whose contents are gone is said to be gone.
  - **Deleted for good** (NTFS, exFAT and FAT; administrator rights): the drive's own records still name many deleted
    files. They are read the way Fast scan reads a drive - 5.2 million records in 1.5 s on an NVMe drive, 7.4 million
    in 31 s on a 22 TB hard disk - and the files whose space no other file has taken are listed, newest first, with
    the folders they were in where the records still say - and where a deleted folder's own record is already
    another file's, as it is within seconds on a busy drive, from Windows' record of changes, which still names
    it. Items of an emptied Recycle Bin get their old names back from the bin's notes, deleted with them.
  - **Every file is checked before it is called complete.** It is read from the drive in full and judged by what it
    holds, not by its name - some forty kinds of file, each by its own rules:
    - with check sums of their own, worked out again over every byte ("complete"): PNG, ZIP (every .docx, .xlsx,
      .pptx, .jar, .apk), FLAC, Ogg and Opus, GZIP, Windows programs and libraries, fonts, cabinets;
    - made of small parts that must follow one another ("looks complete"): MP3 and AAC, Matroska and WebM, Windows
      Media, MPEG (.ts, .m2ts, .mpg, .vob), Flash video, JPEG, GIF, text;
    - with a layout that must add up ("looks complete"): MP4, MOV, M4A, HEIC, AVIF and JPEG 2000 (down to the
      tables of the index), TIFF and cameras' raw files (.dng, .cr2, .nef, .arw, .orf, .rw2 ...), PDF, RAR, 7-Zip,
      AVI and WAV, AIFF, MIDI, Photoshop, icons, old Office files and .msi, SQLite, BMP, web fonts, disc images.
    Anything else is "cannot be checked" and can be restored all the same. Nothing but zeros: "erased". Cut short
    or partly written over: not complete (see "in part" below). Blank clusters where a kind is packed tight - a JPEG's picture data,
    the film in an MP4 - speak against a file even when it adds up; zeros that are a file's own (a music tag's
    padding, a camera's notes) do not.
  - **What "complete" is worth was measured**, on 22,775 files of the test PC that are there and whole (150 GB),
    each then damaged four ways in memory: a cluster blanked or written over is always noticed in PNG, ZIP, FLAC,
    Ogg, GZIP, MP3 and nearly always in JPEG; in an MP4 film, a TIFF, a PDF or a WAV mostly not - for those "looks
    complete" means "all there, and its index is right". The table is in
    [How it works](docs/how-it-works.md#finding-and-restoring-deleted-files). The same run found the checks' own
    mistakes (SQLite files that grow in steps, InstallShield cabinets, Windows' packed copies of its programs,
    uninstallers, and more), which are put right; what it still called "not complete" were unfinished downloads
    and files made broken on purpose.
  - **A file that is no longer whole is said to be there "in part"** - with how much of it - or "written over",
    when nothing where it was is this file any more. Nothing is made up to fill what is gone; what is left is
    saved in a form that opens:
    - ZIP and every .docx, .xlsx, .pptx, .jar, .apk: the whole file is searched for the header in front of each
      entry; every entry that unpacks to its check sum is written out with a new list of contents - also when the
      list at the end, or the beginning, is gone, and when no entry says its length in front;
    - JPEG (as cameras and phones write it): the picture down to the damage - and, where the camera wrote restart
      marks, everything after the hole as well, each stretch found again and put in its own place by counting back
      from the picture's end or by the number its mark carries; what is missing is plain grey;
    - PNG: the rows down to the damage, the rest blank; MP3 and AAC: the frames that still follow one another;
      FLAC: every frame that passes its check sum, numbered anew - with a new beginning made from what the frames
      say when the old one is gone; Ogg and Opus: the pages that pass theirs; Matroska and WebM: the clusters that
      add up; MPEG transport streams: the packets that begin as they must; text: the rest, with a line where a
      stretch is gone;
    - anything else is kept as it is, with what is missing left blank.
    What is written anew must itself pass the check of its kind before it is kept.
  - **A file that lost some of its clusters to another file is read around them.** Windows is asked again, at the
    moment a file is read, which clusters are in use; those are never read, so nothing of the other file ends up in
    what is restored. Such files were not listed before; now they are, as files that cannot be complete.
  - **On FAT, a file that lay in pieces around another file is put together again when it can prove it.** FAT
    forgets where a deleted file lay beyond its first cluster, and one piece is assumed. Where that piece runs
    into another file's clusters, the free clusters that follow are tried instead, and taken only when the file's
    own check sums come out over every byte that way (or every block of a JPEG, every frame of an MP3 follows the
    one before). A kind that cannot prove it is not put together on a guess.
  - **A JPEG's picture data is taken apart block by block** before the picture is called complete, as a viewer
    does it: anything else in its place stops making sense within a few hundred bytes. A cluster written over in
    the middle of a picture was noticed 99 times in 100 before; now it is noticed wherever it lies in the picture
    data (measured on 1,339 such pictures; a progressive JPEG is still held against its marks only). A picture
    with a large flat part packs to whole clusters of zeros: three such pictures in 2,958 had been called "not
    complete", and are complete now that every block is unpacked.
  - **Data under a text's name is a "maybe", not "not complete"**: one in seven .log files in Windows' own folder
    is no text at all. Text of two bytes a letter is known for text without the mark it should begin with.
  - Measured as before, on damaged copies of real files: of every damaged copy that was noticed, what is left was
    saved (in memory) and held against the checks again. Of 10,451 real files, each damaged four ways, 16,231
    damaged copies were written anew - on average 99% of a FLAC file, 89% of an MP3, 90% of a ZIP, and of a camera's
    JPEG 59% with the damage in its middle and 93% with it at the end - and every one passes as a whole file of
    its kind. One real JPEG was called not complete in these runs: a download that stopped, which another decoder
    refuses as well.
    35 more faults were put into the new code one at a time: the tests caught 27 at once, and a test was added for
    each of the other eight. 47 went into restore points and the search of free space: 43 were caught at once, a
    test was added for two, one changed nothing - its line said what another said too, and is gone - and one is in
    the part of the real-drive check the fixtures cannot run. Seven went into reading in long stretches: five
    caught at once, a test added for one, one changes nothing that can be seen. Four into the looking up of a
    film's pictures: three caught at once, a test added for the fourth. Thirteen into what was done for speed:
    twelve caught at once; the thirteenth lets files be read several at once, which the made-up drives do not
    mind. Four into the order a duplicate search reads in: all caught. Two into writing a command's report: both caught.
    Eight into the checkers and the quicker end searches: three caught at once, tests added for three, two change
    nothing that can be seen. Five into how stretches and beginnings are handed out: all five caught. Three into
    the deeper running ahead: all three caught (188 faults in all, 161 caught at once).
  - **Windows' restore points are looked in too.** Where System Protection is on, Windows keeps the drive as it
    was at certain moments, and a file that was there at one of them can be read from it whole - whatever has
    become of it since: erased by an SSD, its space another file's, its record gone. A deleted file is looked for
    in a point by its number in the drive's index, so what is found is the very file and not another of the same
    name (failing that, by where it was). The list says "Yes - in a restore point" for the file as it was deleted,
    and "Yes - as of 24 Nov" for the file as it was on the day of the point; that one is restored into a folder of
    its own, "As of the restore point". What the drive itself still holds whole is taken from the drive. SpaceTide
    makes no restore points and changes none; where a drive has none, the page says so.
  - **Files whose record is gone are listed all the same where there are restore points to look in**: Windows'
    record of changes still names every deletion for days or weeks, with the file's number. Nothing on the drive
    brings such a file back; a point may hold it.
  - **Search free space**, a button on the page, for the drive picked: every free cluster is read once. Where a
    file of a known kind begins - JPEG, PNG, GIF, WebP, HEIC, TIFF and the raw files of cameras built on it (.cr2,
    .nef, .arw, .dng), PDF, ZIP and with it the Office files, MP3, AAC, FLAC, Ogg, WAV, MP4 and MOV, AVI, Windows
    Media, Matroska, 7-Zip, GZIP - the file itself is asked how long it is, and what that gives must pass the same
    check as any rebuilt file before it is listed. Such files have no name, folder or date left; they are restored
    as "Found 0001.jpg" into "Found in free space". The search shows how far it is and can be stopped.
    - A file in pieces is put together where that can be proven: clusters another file uses are skipped, and a
      file that lay around another deleted file is read again once that one is found (or the index still names
      it), with its clusters passed over. What then adds up is the file.
    - One file does not run on into the next: sound that stops in the middle of a sector is not over, a FLAC must
      have the samples it counts, a GIF's pictures are unpacked, a document's later end mark must point behind the
      end before it, a HEIC must hold the parts its list names.
    - Not found: a file in pieces around data that is no file any more, a JPEG of several passes that lies in
      pieces, a film that does not say how long it is, and anything an SSD has erased. Sound as WAV or M4A, or a
      camera's raw file, is taken on trust between its beginning and its end.
    - Tried on real files that are there, laid out in memory as the free space of a made-up drive, every fifth
      split around clusters in use and every seventh around the file after it: of 1,838 files (7.3 GB, 38 types
      looked for), 1,775 were found byte for byte - 224 of the 227 split around clusters in use, 144 of the 148
      split around another file. 39 of the others were empty archives, 15 came back without a few bytes behind
      their own end, 4 that lay around another file were not put right, 5 were not found or are test pictures.
    - On real drives, with eighteen test files whose place was known (`--verify-undelete --free-space`): on the
      system SSD, where no record was left after a minute and no restore point had them, 10 of the 13 of a kind
      the search knows came back from free space byte for byte, and the other three were no longer there; on a
      hard disk, 11 of the 13.
    - **Read in long stretches, four at once**: the first search of a hard disk read 50 GB of free space at
      30 MB/s. Its own account of a later run: holes of 259 KB on average, a read for each - 40,503 for 10 GB -
      5.5 ms a read, of which the reading is one; and those 10 GB spread over 11.7 TB of the disk, so that every
      hole is a move of the head and a wait for the platter. A drive without moving parts is read up to a megabyte at a
      time, with short runs of clusters in use between the holes read along and not looked at; a file's beginning
      is handed on from what was read instead of being read again; the search for a document's or an archive's
      end gives up after 64 MB that hold nothing of the kind; and four stretches are asked for at once, each
      through a reader of its own, and looked at in the order they lie on the drive. Measured on reads of files
      on an idle hard disk of the same make: holes 256 MB apart take 7.5 ms each one at a time and 5.1 four at
      once; megabytes in a row 205 MB/s either way; on two SSDs 2.6 GB/s one at a time and 6.4 four at once. Timed
      on the 22 TB disk, each run alone, the same five files found every time: reading along up to a megabyte,
      10 GB took 394 s one at a time (the first search, reading along nothing, 241 s) and 222 s four at once;
      four at once reading along up to 256 KB, 64 KB and nothing, 319, 235 and 223 s. A hard disk reads along
      nothing now - with four at once, 223 s for the 10 GB. A FAT or exFAT drive is read one stretch after another as before.
    - **You see what it is doing**: while it searches, the drive as a bar with a mark where each file was found,
      and what was found last, with its pieces; while it restores, the file as a bar - the pieces it lies in on
      the drive, the one being filled in, and what of it is gone.
  - **Checking and restoring are faster**: the page reads the drive one file at a time and weighs what was read
    on up to eight processors at once; the check sum of PNG, ZIP and GZIP is worked out eight bytes at a step (a
    ZIP checked at 119 to 129 MB/s where it was 68 to 69, a GZIP at 110 to 116 for 77 to 79, a PNG at 540 to 800
    for 340 to 360, on the same real files); a file that was checked is not weighed a second time when it is
    restored and the drive gives the same bytes; and a JPEG found in free space is unpacked once, not twice. What
    the page gains on a real drive has not been timed.
  - **Three checks are stricter for every file, deleted or found**: a GIF's pictures are unpacked as a viewer
    unpacks them (a cluster written over in one was noticed 72 times in 100 before, and every time in the new
    measurement); a FLAC that ends with a whole frame but has fewer frames than it counts in front is cut short;
    and a film's pictures are looked up by its index - 300 of them, spread over the film - so that a film with
    something else in its place, or shifted behind a missing piece, is not called complete. Held against real
    files first: of 988 GIFs and 402 FLAC files none is newly "not complete" but two test pictures made odd on
    purpose; of 423 films, two - downloads that never finished, with zeros where a third and more of their
    pictures should be, which had passed as complete.
  - Tried on a real drive, the system SSD of the test PC (`--verify-undelete <folder> --restore-point`): Windows
    made a restore point between the writing and the deleting of eighteen test files. A minute later not one was
    found by its record - each was another file's by then - and all eighteen were read out of the restore point
    byte for byte, found by their number in the index. `--verify-undelete <folder> --free-space` looks in free
    space for each of its files too - it knows where they lay, and accounts for every one; that has not been run
    yet.
  - **Restore writes to another drive**, never the one the files were deleted from, under the folders they were in
    and names that are free; each copy is read back and gets its dates back. **Only files found complete go into
    the folder itself.** A file that is there in part is written only when asked for - picked in the list, or from
    under the new "In part" filter - into "Not complete" there, with a note ("What is missing.txt") that says of
    each what was saved and what is gone; one that cannot be checked goes into "Cannot be checked". Nothing is left
    behind of a file that turned out erased or written over.
  - **What it cannot do is said first.** On an SSD, what is deleted is often erased within seconds (TRIM): the page
    says so for the drive picked, and "Delete permanently?" now says it before you delete. Measured on the test PC:
    every deleted file sampled on two SSDs read as zeros, a third of those on a third SSD; and on two busy drives
    only a fifth to a third of the files deleted within the hour still had their record.
  - Checked without administrator rights on made-up NTFS, FAT12/16/32 and exFAT volumes holding real files (pictures
    written by Windows' own encoders, a ZIP by .NET's packaging): found, sorted by what became of their clusters,
    rebuilt and restored byte for byte, with 60 faults put into the code one at a time (54 caught at once; a test
    was added for each of the other six). What is saved of a damaged picture is read back by Windows' own decoder
    and held against the picture as it was, pixel for pixel. `--verify-undelete <new folder>` does the same on a real drive with eighteen files of its own:
    on a 22 TB hard disk every file came back byte for byte; on an NVMe system drive in use, a minute after
    deleting, seven of ten did, and of the other three it was said why not.
  - The app is about 1.3 MB now (it was just under 1 MB before Recover).

- Twelve charts on Explore instead of four, and a chart can take the whole window or the whole screen and be
  browsed there.
  - Eight new charts, in the menu of a fifth button beside the four there were (the button then shows the chart
    that is on). The C key goes to the next chart, Shift+C to the one before; Settings, Chart lists all twelve.
    - **Bubbles**: every folder a circle whose area is its size, with the circles of what it holds inside it.
    - **Flow**: a band from the folder to each thing in it, as wide as that thing is large, and on from there,
      level by level - where the space goes, followed with the eye.
    - **Squares**: a sheet of squares that each stand for the same amount ("Each square is 304 MB"), so space can
      be counted. A folder's squares lie together, and a line runs around each folder's patch.
    - **Scatter**: the big things as dots - the higher the larger, the further left the longer untouched. Top
      left is what is large and has not changed for years. Large folders are opened up into their parts.
    - **Name cloud**: the names themselves, each written as large as the space it takes.
    - **Timeline**, **File sizes** and **Kinds**: columns of the folder's space by when its files were last
      changed (months, quarters or years, whichever fit), by how large the files are, and by kind of file. Each
      column is split into the folders the space is in.
  - All of them show the folder Explore is in, take its three colourings, and are browsed like the first four: a
    click opens a folder, the strip at the top goes up, the label at the mouse names what is under it, a right
    click has the menu. Folders whose only content is one folder share a circle or a patch ("Users › Alex").
  - The mouse wheel over any chart zooms: forwards one level in, towards what the mouse is over; backwards up one
    level. (With Ctrl it still changes the size of the whole interface.)
  - The button that put the chart on the whole page now gives it the **whole window** - the list of tools and the
    status line step aside too - and a new one beside it, or **F11**, the **whole screen**. The toolbar stays:
    back, up, the path, the chart's switches, and a button back. One line under the chart says what is selected.
    Esc goes back a step at a time; opening another page gives the window back; a window that was maximised is
    maximised again afterwards. While a chart has the window or the screen, the app's notes ("Esc or F11 leaves
    full screen", "Updated in 2 s") come in at the top, just under the page's buttons, and no longer at the
    bottom, where for their few seconds they lay over the legend and the line on what is selected (seen in a
    picture of the real screen; `--render-all` now holds the note clear of both, and of the buttons).
  - Looked up first: what other disk analysers draw (WinDirStat, WizTree, SpaceSniffer, TreeSize, DaisyDisk,
    Filelight, Baobab, QDirStat, JDiskReport, FolderSizes, Disk Savvy, Space Radar and a dozen more). Treemaps
    and sunbursts nearly everywhere, flame graphs in two, pies and bars, a histogram of file sizes or of ages in
    a few. Found in none: squares of a fixed amount, a name cloud, a timeline split by folder. Bands of this kind
    only in a script, size against age in one small tool, nested circles in prototypes and one Mac cleaner. None
    documents a full-screen mode for its chart.
  - Checked: 8 new fixtures (580, all pass): packed circles never overlap and the circle around them holds them
    all (381 circles in 27 sets); the curve the squares follow visits every square once, each next to the one
    before (15 sheets); squares shared out add up to the sheet; a time falls in the right month; the chart chosen
    is read back from the settings, and a name that is no chart gives the sunburst. `--render-all` writes "CHART
    ROOM PASSED": the whole window and the whole screen show and hide what they should, a folder opens in the
    chart and the wheel goes back up, the three column charts each add up to the folder (136,171 files, 43.2 GB
    of C:\Windows), C reaches all twelve, Esc goes back step by step, another page gives the window back.
    `--render out.png --demo --cover-test` puts the window over the real screen for a moment, from a window and
    from a maximised one: it covered the screen exactly (2560x1440), a click at its top reached the page and not a
    title bar, and it came back where it was. On a scan of C:\Windows (263,675 entries) every chart was drawn
    within 50 ms of the click. Looked at: each new chart dark and light, several in the other colourings, on the
    whole window and the whole screen; 9 README pictures made again and 8 new ones.
  - Tried afterwards, what had been left untried:
    - **The wheel zooming in at the mouse, and a click, on every chart.** `--render-all` now writes "CHART INPUT
      PASSED" as well: on each of the twelve charts the wheel turned forwards over the second largest folder drawn
      opens that very folder, backwards goes up again, and a click there opens what is clicked; the menu of charts
      lists the twelve in their order with a line after the fourth, marks the chart on show, and each of its lines
      shows its chart (C:\Windows, and a folder of sources three times running). The place is handed to the page
      and the chart, so the real mouse is left alone. (Mouse messages sent to the off-screen window were tried
      first. WPF also asks Windows where the real mouse is: with someone using the PC, two runs passed on all
      twelve charts and three failed, so that is not what the check does.)
    - **With the real mouse and keyboard on the real screen** (`--render out.png --demo --input-test`, new; one
      screen of 2560x1440, Windows 11 build 26300). One run, made while the PC's owner was playing a game on
      it: the button gave the chart the whole window; F11 covered the screen exactly, and the taskbar was under
      the window at its left end, its middle and its right end; the menu of charts opened above the window there
      and a click in it changed the chart; C and Shift+C; Esc back to the window and to the page; F11 from the
      page and the button back. The wheel opened the folder under the mouse on the whole screen and on nine of
      the twelve charts, and a click opened what was clicked on ten. On Treemap, Timeline and File sizes the wheel
      did nothing, a click on the sunburst and the first click on the menu's button did nothing, and one click
      landed beside its mark: that version left an eighth of a second between putting the mouse somewhere and
      using it, and the owner's hand was on the mouse (a second run's first click landed on a line of text in the
      middle of the window instead of on the button). The test has manners now: it starts only when mouse and
      keyboard have been still for half a minute, puts the mouse and uses it in one go, stops and steps aside the moment either is touched, and gives the
      keyboard back to the window that had it. It first waited nine minutes for a quiet half minute, got none and
      did nothing. Then, with the PC left alone for it: "INPUT TEST PASSED", every line of it. The first click on
      the menu's button opened the menu under the button, wholly on the screen, and made the window the active
      one; a click in it showed Squares; opened again it marked Squares, and Esc closed it. On each of the twelve
      charts the wheel over the second largest folder opened that folder, backwards went up, and a click opened
      what was clicked. Then the whole window, F11, the taskbar under the window at three places, the wheel and
      the menu on the whole screen, C and Shift+C, Esc twice, F11 from the page and the button back. Its
      pictures of the real screen were looked at: the menu on the page and on the whole screen, and no taskbar.
    - **A whole drive** (`--render out.png --scan C:\ --chart-times`, new): C:\ with 2,957,855 files (3.4 million
      entries). The first time, Timeline took 102 ms, File sizes 63 ms and Kinds 185 ms from the click until it
      was drawn; shown again, 2 to 4 ms. Every other chart: 23 ms or less. And D:\, a 22 TB hard disk with
      6,619,377 files (7.4 million entries): Timeline 165 ms, File sizes 101 ms, Kinds 352 ms the first time, 2 to
      5 ms again; every other chart 40 ms or less. So Kinds, the slowest, takes 50 to 65 ms for each million
      files the first time it shows a folder, and again each time that folder is come back to.
  - Still not tried: F11 on a PC with two screens (this one has one), and the taskbar on any Windows but
    Windows 11.

- Settings can be searched, and picking light or dark no longer sends the page back to its top.
  - A search box beside the page's heading. As you type, the settings that have every word stay, capitals or not:
    found in their name, in their sentence, in their choices ("treemap" finds Chart, "weekly" the schedule) or in the
    heading of their card ("appearance" shows that card whole). The rest go, and the cards with none go with them. A
    setting under "2 more settings" is found without the fold being opened. Esc or the cross empties the box, and the
    page is whole again, its folds as they were. "Light or dark" now says "theme" in its sentence, so that word
    finds it beside the themes.
  - Since the themes came, "Light or dark" built the page again to show the themes of the side picked, and that put
    the page back at its top, away from the row just clicked. The heading and the search box now stay and only the
    cards under them are made again, so the page keeps its place - then, and whenever else its cards are made
    again. Opened again from another page it is as it was left, searched words and all, like the other pages (it
    used to start at its top each time); closing to the notification area still makes it anew.
  - Checked: `--render-all` types into the box itself and writes "SETTINGS SEARCH PASSED" - a setting found by a
    choice, by a card's heading, under a fold, by two words; the box and its focus kept while the cards are built
    again; one line between two rows that stay; nothing found said so; the search kept when the page is built again
    or left and opened again; the box emptied and the page as it was. Its theme switch now picks the other side in
    Settings' own "Light or dark": on the page as it was that fails ("Settings scroll kept: False (594 -> 0)"), now
    it passes (594 -> 594). The fixtures pass as before. Not tried: typing by hand in the running app. Developer
    copy: `--render ... --view settings --type "theme"` pictures a search.

- A folder with something protected in it can no longer be deleted: a Linux distro's disk, the disk Docker keeps
  its images on, a profile folder such as Documents.
  - A distro's disk file was protected; the folder it is in was not. Picked together, the question said "1 protected
    item(s) will be skipped" and the folder went all the same, the disk with it - to the Recycle Bin or for good.
    Picked alone, the folder went without a word about it. A folder with a distro's disk file, a WSL 1 distro's
    files or Docker's disk anywhere inside now stays, picked with the disk or without, and says why. What is beside
    the disk in such a folder can still be deleted by itself.
  - Docker Desktop keeps its images, containers and volumes on a second disk file (`docker_data.vhdx`), often the
    largest file on the drive. WSL has no record of it, so nothing protected it: it could be deleted like any file.
    It is now known by where Docker puts it - in `disk` beside the `main` folder of its distro, also where both were
    moved to - and Delete, Duplicates, Rename and Move leave it alone like a distro's own disk.
  - The same for Windows' own folders. Documents, Desktop, Pictures and the others were protected by their exact
    path, so the folder above one could go with it inside: `D:\Sam` with a Documents moved there, or the folder of a
    work OneDrive ("OneDrive - Company") with Desktop and Documents in it. Such a folder now stays, and names what it
    holds. What is inside a profile folder can be deleted as before.
  - One place under two paths. All of this went by the path as it is written down - in WSL's record, in Windows'
    list of profile folders. A folder moved to another drive and linked back (a junction) was therefore not known
    in a scan of that drive, and nothing was known in a scan started through a link or a `subst` letter. Each
    recorded path is now also asked of its drive, and so is the place a scan was started at. Asking opens a file or
    folder for its name only: nothing is read, no distro is started, and nothing on a network or inside a distro is
    asked at all.
  - Checked: 19 new fixtures (572) on dummy files, with made-up distros, a made-up Documents and a junction made
    for it: a folder picked with its disk, without it, and the folder above; Docker's disk and its folders; a WSL 1
    distro's folder; the folder above a profile folder; a distro recorded through a link, and a scan started through
    one; mixed picks deleted for good with every disk and the profile folder still there. With the checks taken out
    the fixtures fail: 5 for the first, as it was reported (1 of 2 protected: the disk, while its folder goes), and
    5 for the profile folder and the two paths. The built app, asked only, on a PC with Docker: the disk, its folder
    and the folders above it stay, and so does `AppData\Roaming\Microsoft` for the Start Menu in it; Docker's log
    folder, the temp folder and a folder inside Documents may go; a `subst` letter is known for the folder it stands
    for. `--render-all` on a scratch folder still writes "DELETE PASSED". Docker's place for its disk when it was
    moved is read from Docker's own program files (`disk\docker_data.vhdx` in the folder of its distro); only the
    place it has by itself was there to try. Not tried: deleting a real distro's or profile's folder through the
    window (nothing real was deleted). Still not recognised: this PC's own folders in a scan over a network path
    to it (`\\pc\c$`), which is not asked.

- Themes to choose from, and it starts with the easiest to read.
  - Settings, Appearance: "Light or dark" (or follow Windows), then a **Dark theme** and a **Light theme**, chosen
    separately - each from four, shown with a patch of its colours. Dark: Graphite, Deep tide, Midnight, Ember.
    Light: Paper, Sand and foam, Sepia, Frost. A pick shows at once, on every page, where the page is.
  - **Graphite** and **Paper** are what the app starts with, because they are the easiest to read. Measured the way
    the accessibility guidelines measure it (1 to 21): ordinary text stands at 15 to 1 and more against what it is
    written on, the second, greyer text at 9 to 1 and more, and the small grey captions at 7.3 and 7.2 to 1 - they
    were at 5.0 (Deep tide) and 4.7 (Sand and foam), the faintest thing on any page. Neither is pure black or pure
    white, which glare for many people; Midnight is there for those who want the most contrast.
  - Deep tide and Sand and foam are the two looks the app had, colour for colour. Whoever had them gets Graphite or
    Paper at the next start, and can pick the old one back in Settings.
  - A theme is thirteen colours - its surfaces, lines, three text colours, accent, link colour and the fill of its
    main button; the other forty follow from those the same way in each. The drive gauges and the treemap's folder
    headings take the theme's colours too (they had two fixed sets).
  - Checked: 11 new fixtures hold every theme to 4.5 to 1 for all text, links, the signal colours and the
    letters on buttons, and the two defaults to 7 to 1 for all text - and that no theme of a side has clearer small
    text than its default, but for the one on pure black. `--render-all` puts all eight on in turn through the
    window ("LOOKS PASSED": the colours are the theme's, no page is built again, none keeps a colour of the theme
    before) with two pictures of each. Looked at: Overview, Explore and Settings in all eight; a treemap, a dialog
    and a list in three. Not tried: picking one by hand in the running app.

- The buttons are flat. The main button of a page or a dialog (Scan, Open results, Find duplicates, Rename) was
  filled with a gradient from mint to sky blue, which made a wide button a stripe of colour. It is one calm fill
  now - a deeper tone of the accent with white letters, in both looks - and the bright accent is kept for small
  things: icons, marks, bars. The pointer over any button fades a light veil in instead of switching it on, the
  corners are a touch tighter, and the mark beside the page you are on is one colour too. The website's main button
  matches. 17 screenshots are made again; the smoke test's theme switch covers the two new colours.

- Both ways to delete wherever files are listed, and a simple view of the core tools.
  - **Delete...** on Explore (in the details of what is selected), Search and Largest files opens the two ways there
    are: "Move to Recycle Bin" and "Delete permanently...". Each asks first. The permanent one names what goes, says
    that it cannot be undone and - on an SSD that erases what is deleted - that no recovery program will bring it
    back. The keys are File Explorer's: Del to the Recycle Bin, Shift+Del for good. The right-click menus have both
    entries too, with the keys beside them. Explore had both in its right-click menu only; Search had neither a
    button nor a key; Largest files had the Recycle Bin alone.
  - Search and Largest files delete everything picked at once - files and folders together - as one job with its
    progress and Cancel. Something picked that lies inside a folder picked too goes with the folder and is counted
    once. (Recycled together before, the file was taken off the scan's totals a second time, until the next scan.)
  - Duplicates: "Remove ticked copies..." offers the same two ways. Copies deleted for good are compared byte for
    byte with the kept one first, like recycled ones, and one copy of each file always stays.
  - What was protected stays protected either way: the Windows folder, system and profile folders, a Linux distro
    and its disk, the scanned folder itself. Not on the Rename page: Del there takes a file off the list, as before,
    and nothing on the disk changes.
  - **Simple view**: its tools are now Overview, Explore, Search and Rename - what the app is for. Largest files and
    Cleanup are under "More tools" with the rest, and a folder's details no longer name tools the list leaves out.
    "More tools" also answers a screen reader that selects it; it answered only a click.
  - One routine now does both kinds of deleting for every page (Explore had its own), and members nothing called are
    gone (two events nobody listened to among them): the program is 1,023 KB. The README and the website now say
    "about 1 MB" where they said "under 1 MB": keeping it small is the aim, a line at a megabyte is not, and the next
    feature of any size would have crossed it.
  - Checked: 4 new fixtures (542) - what of a selection may go, several deleted as one job, the totals afterwards,
    a job stopped before it began. `--render-all` on a scratch folder deletes files of its own through the window
    and writes "DELETE PASSED" (taken off the disk and the scan; a new scan agrees). The app itself, driven through
    its buttons on scratch files: Search, "Delete 3...", both entries of the menu, the question asked, the three
    files gone and the fourth still there; and Duplicates, one of two copies deleted for good, the other kept.
    Not tried: the Recycle Bin way on real files by these scripts (it is the code that was there, now shared),
    Del and Shift+Del pressed on a keyboard, a delete stopped half way, anything as administrator.

- A simple view for a first start, and a start that is lighter and a little quicker.
  - **Simple view.** A first start shows four tools instead of ten (which four changed since: see above).
    Explore is the list, the chart and the way back up, without its row of switches (which chart, what the colours
    and the sizes mean, export); Overview is the drives, without the Linux cards and the "What you can do" tiles.
    "More tools" under the list shows everything, and is remembered; "Fewer tools" goes back, and Settings,
    Appearance, "Simple view" is the same switch. Nothing is switched off by it: a tool opened another way - Ctrl+F,
    "Open in Rename", a right-click - opens as before and joins the list. Someone with settings from an earlier
    version keeps every tool, as they had it; "Restore default settings" gives the simple view.
  - **Memory.** Opening or saving a scan left a 2 MB buffer behind for every processor thread, for as long as the
    app ran: 62 MB on a PC with 32 threads, most of what it held while it waited in the notification area. A scan's
    blocks now go through one small buffer (64 KB) for each thread at work, let go of when the save or the load is
    done. With a scan of 204,000 entries on screen the app's own data is 44 MB instead of 90 MB, and with the window
    closed 7 MB instead of 69 MB (private memory 176 MB instead of 239 MB with the scan open). Saving and opening a
    scan of 3.3 million entries takes as long as it did - about 0.18 s and 0.1 s; timed in turn with the version
    before, 25 times each and three times over, neither is ahead by more than one run differs from the next.
  - **Start.** The methods a start compiles are noted in a small file beside the settings (`start.jit`, 2 KB) and,
    from the second start on, compiled ahead on the other processors while the window is made. Timed in turn with
    the version before, on the same data, twelve starts each: the window is there after 205 ms instead of 217 ms,
    and a saved scan of 204,000 entries is on screen 274 ms after that instead of 316 ms. (Measured with the display
    asleep, which adds to both; with it awake, the version before had drawn its first page 267 ms after it was
    started.)
  - **Size.** 1,021 KB with all of this in it (it was 1,023 KB): what only the tests and checks call is left out of
    the app - reads of a made-up index, the drive-read checks' helpers, a few of the developer commands' own - and
    two methods nothing called are gone. There is little left to take: half the program is its code, the other half
    the names and the text it shows.
  - Looked at and left alone: an occasional pause of 0.2-0.4 s on a page turned out to be Windows' own drawing
    waiting on a display that was asleep, not the app; the pages themselves answer in 5 to 150 ms on that scan.
  - Developer copy: `--reopen-test` also says how long the start took and what it holds; `--tray-test` lists every
    array of 1 MB or more still held once the window is closed (none now), and its last step waits until the reopened
    window has finished updating and saving - it used to count the watched scans in the moment the saved one was
    being replaced, and failed now and then - and no longer passes with nothing to check; `--render-all` goes
    through the simple view by its own switch and writes "SIMPLE VIEW PASSED"; `--render ... --simple` pictures it.
    4 new fixtures (538): a first start, settings from before, a value that is neither, and the choice saved.

- Linux distros (WSL) can be looked inside - when asked, and only then.
  - Overview has a card for every distro: the size its disk file (`ext4.vhdx`) has grown to on the Windows drive,
    read from the registry and the file, with nothing started. "Look inside" scans the distro; a scan found other
    disks mounted in it (Docker Desktop keeps its images on one) and the card offers a look inside each.
  - Looking inside starts the distro if it is not running, and says so. Nothing else does: a saved scan of a distro
    is not brought up to date when the app starts, by a check, by a schedule, or for the notification-area icon's
    text - only by F5.
  - The distro lists itself: one command in it (`find -xdev`, written by find itself where it is GNU's, through
    `stat` where it is BusyBox's) gives every file of the one file system the folder is on, with the room each
    really takes. That is the distro's own disk and nothing else - not the Windows drives mounted under `/mnt`, which
    a scan through `\\wsl.localhost` counts a second time without ending for minutes. A file with several names is
    counted once; mounted folders and files are shown as links and take no room. The scan card and the status bar
    call it a "Linux scan" - neither a Fast scan nor a standard one.
  - View only: nothing inside a distro can be deleted, renamed, moved or replaced by links from SpaceTide, and on the
    Windows drive a distro's disk file cannot be deleted from the app (it is the whole distro; "wsl --unregister"
    removes one).
  - Measured on Docker Desktop's distro: itself (810 entries) in 0.1-0.2 s, the same files and bytes as counted by
    hand in it; its data disk (2.2 million entries, 172 GB) in 101 s the first time and 32 s the second. Not tried:
    a distro with GNU find from end to end (none is installed here - its lines are in the fixtures as findutils 4.9.0
    wrote them in a container), a WSL 1 distro, and a distro that was stopped when asked. 32 new fixtures (534).
  - Other Linux and Mac file systems on a drive (ext4, Btrfs, APFS) are still not read: Windows cannot open them.

- Scans on a schedule (Settings, In the background, "Scan automatically"): every hour, 6 hours, 12 hours or day as
  before - or every day at a time, on chosen days of the week at a time, or on a day of the month at a time (the 31st
  is the last day of a shorter month). "What is scanned" can add every drive of this PC to your last scan and your
  sets, each drive as a scan of its own with its own history; a drive never scanned gets its first scan at its first
  scheduled time, not the minute the setting is made. The page says the schedule in words and when the next one is.
  - They run while SpaceTide is open or waits in the notification area, as the checks did; a time that passes while
    it is not running (the PC was off) is made up for once, at the next chance - not once for every time missed.
  - One scan that cannot be made (its drive was unplugged) no longer holds up the others, and is not tried again
    every minute: it waits for its next time.
  - The rules are checked by the fixtures: times of day, weekdays, month ends, missed times, and that a schedule is
    read back from the settings file as written (earlier versions' "every N hours" is still read, and still
    written for them). Developer copy: `--render ... --view settings --schedule "weekly 68 01:00"` pictures the rows.
- A scan opened before the list of installed apps had been read stayed in memory while the window waited in the
  notification area: the empty list every start begins with held on to it. It lets go now.
- So did the scan on screen whenever one page was the only user of one of the theme's colours - the sunburst, of the
  file icon's. A brush that follows a theme switch is not frozen, and WPF keeps the single user of such a brush alive
  for as long as the brush lives, which here is as long as the app does; several users it only remembers weakly. Each
  of these brushes now has a first user of its own that is never let go of (a pen nothing draws with), so no page is
  ever the only one. Measured on the .NET Framework's WPF apart from the app: one user of an unfrozen brush kept in a
  static field stays alive, with the pen it is collected, and a change of colour still reaches it. `--tray-test`
  passes again (a scan of 204,000 entries: 90 MB of managed memory with the window open, 65-69 MB once it waits in
  the notification area), and names the type of each link when something still holds the scan.

- A slow scan can no longer be taken for a fast one. The switch in the title bar and the scan card both showed a
  lightning bolt and the words "Fast scan" whichever way the drive was read, told apart by one small word.
  - The switch is green with the bolt only while Fast scan is what scans use. Otherwise it is an amber pill with a
    clock: "Fast scan is off - scans are slow" - or, while a drive Fast scan cannot read is scanned with Fast scan on,
    "This scan: standard, slow".
  - The scan card says "Fast scan" in green, or "Standard scan (slow)" in amber with the reason under it: not running
    as administrator (with the button that restarts with Fast scan), Fast scan switched off, a file system Fast scan
    cannot read (ReFS, a network drive), or Fast scan having failed on the drive. A scan that will be slow says so
    before its first folder is read; "Fast scan" appears only once the scan itself reports it.
  - Afterwards the toast and the status bar always name the kind of scan ("Standard scan in 41 s"), and a standard
    scan's toast says why it was not a Fast scan. About says whether Fast scan is on, not only whether the app has
    administrator rights; Settings says when its choice cannot take effect without them; Overview no longer promises
    "a few seconds" with Fast scan off.
- Every drive shows its file system as a badge on Overview (NTFS, exFAT, FAT32, ReFS; a drive Windows calls "FAT" is
  named FAT12 or FAT16), how a scan will read it - Fast scan, or the standard scan (slow) with the reason in its tip -
  and "TRIM on" where the drive erases what is deleted. The file system is also in "Choose what to scan", on the scan
  card and in the status bar.
- The pictures of the README and the website are made by one script (`docs\screenshots\make.ps1`, from the developer
  copy's made-up drive), so they can be made again after any change that shows; new ones of the Rename page and of
  the scan card. Developer copy: `--render ... --dialog scan|scan-slow|scan-off|scan-other` pictures the scan card.
- Looked at, and left as it is: the standard scan. On a drive of 2.8 million files it takes 19 s with one thread,
  7.3 s with four and no less with 8 to 64 - opening a folder is where the threads wait, inside Windows
  (`docs/how-it-works.md`).

- **Rename**, a page of its own (under Search in the navigation): new names for many files at once, built to be fast.
  It is the one place that renames: Search, Largest files and Explore have "Open in Rename", which sends their files
  there, and the dialog ("Move and sort files") only moves and sorts now.
  - The files come from a folder (with its sub folders, if ticked), a file dialog, files copied in File Explorer
    (Ctrl+V), a drop on the page (not with administrator rights: Windows lets nothing be dropped on such a window) -
    or from "Open in Rename" on the other pages. Up to 500,000 files at a time.
  - The rules are a short list, carried out from the top, each on what the one before made of the name, each with a
    tick to switch it off: Replace (text in any case or matching, or a regular expression - the .* switch, or written
    /between slashes/), Add text, Remove characters, Number (from any start, any digits, per folder if asked), Date
    (last changed, or made), Letter case (Sentence case is new), Extension, Tidy up, and New name (placeholders such
    as {date} {folder} {n}). "Ready-made..." adds the rules of a common job in one click - date and number, web
    friendly names and the other quick choices the dialog had. Numbers follow the order of the list.
  - The list shows each name and what it becomes as the rules are typed, compared letter by letter: what goes struck
    out in red, what comes marked in green (the colours of Simplest File Renamer's comparison in the light theme,
    turned for the dark one). Every column sorts by a click on its header - State brings what cannot be renamed to
    the top, and each such row says why. After a run the list shows what was done, with Undo beside it.
  - Fast (measured on 20,000 files; `docs/how-it-works.md` has the tables and what was tried): each folder is listed
    once instead of the disk being asked about every file; a name is worked on in a buffer of the thread's own, so a
    new name costs one string and an unchanged one none; names are looked up by a hash worked out once; a rename is
    one visit to the file through its open folder, where Windows itself refuses a name that is taken; folders are
    renamed in, and put back, four at a time. Working out the new names: 16 ms instead of 0.7-0.9 s (100,000 names:
    17-22 ms). Renaming: 1.6-2.9 s instead of 4.2-5.4 s in one folder, 1.1-1.8 s instead of 3.6-4.9 s in 200
    folders. Undo, from Settings too: 1.1-1.2 s instead of 3.5-4.9 s in 200 folders.
  - As safe as before: nothing is overwritten (a taken name gets " (2)", or the file is left out), names Windows
    would refuse are caught first, Windows, Program Files, AppData and the folders of installed apps and games are
    not touched, every file renamed is written down as it is done, and Undo puts back only what is unchanged. A file
    that is left out keeps its name, and the preview knows it: a file that was to take that name is left out with it.
  - The scan follows when the page is left: what changed is read again once, however many runs there were.
  - The fixtures check the rules, the plan and the list on made-up folders, and real renames and undos in the test
    folder, through the open folder and the plain way. Developer copy: `--bench-rename <empty folder>` times the
    page's engine (both ways) and the planning of up to 500,000 names; `--render ... --view rename --action
    "folder|rule|..."` pictures the page and can type in a rule, sort, press Rename and Undo; `--press RenameBtn`
    presses a page's button and `--sort NameColumn` clicks a column header before the picture.

- Search takes regular expressions: the .* button beside the box makes what is typed one, and a search written
  /between slashes/ is one anyway - in Search, in Largest files' name filter and in the dialog's. They are matched
  on the scan's names where they lie, without a string made per file, each thread with a pattern object of its own
  (one shared by all threads was 4 to 23 times as slow): on a real C: drive of 3.29 million names
  `^[a-z]+_\d+\.(dll|exe)$` took 108 ms as the first search and 57 ms after that; 29-457 ms for five patterns on 3
  million made-up names. A pattern that is not valid says why; one that takes too long on a name ends the search
  with a note.
- Search with words and patterns is quicker: a word's first letter is looked for in both its cases instead of every
  character being turned to upper case, and when far more is found than shown the rows shown are picked out instead
  of everything found being sorted. One letter typed (2 million of 3 million made-up names found): 18 ms instead of
  70; `setup` 10-12 ms, `*.mp4` 11-12 ms. Developer copy: `--bench-search` times words, patterns and regular
  expressions on made-up names.
- Every list sorts by a click on any of its column headers. New: Search (all that was found is put in that order,
  not only the rows shown, in step with Best match / Largest / Newest; names sort as people read them, IMG2 before
  IMG10) and the preview of the "Move and sort files" dialog.
- "Move and sort files" asks two things - which files, where they go - and shows a file's name once, with where it
  goes beside it. It no longer renames (the Rename page does); a name taken where a file goes still gets " (2)".
- The note after a refresh says "1 folder had changed", not "1 folders".
- Fast scan of exFAT and FAT drives (FAT12, FAT16, FAT32: USB sticks, SD and camera cards, external disks), as
  administrator: the folders are read straight from the drive instead of being opened one by one through Windows -
  one level at a time, each folder's first 4 KB first (then the rest of those that go on), in the order they lie
  on it, 32 reads at once on an SSD, a few on a stick or card, one at a time with neighbours merged on a spinning
  disk, through the disk under the volume when both read the same (a mounted FAT volume answers reads of itself one
  at a time). Measured on two test drives of 4,474 folders on virtual disks, two runs: 1.4-2.3x faster than the standard scan
  of a drive just attached, entry for entry the same, files made, renamed and deleted a moment before included; not yet measured on a
  USB stick or a card. Long names, 8.3 names in
  lower case, folders in pieces, exFAT folders with and without a FAT chain, exFAT checksums and UTC offsets are
  read as Windows reads them. A scan of one folder reads only the folders on the way to it. Anything that does not
  add up (not FAT, a chain that loops or leaves the drive, two folders sharing clusters) and the drive is read the
  standard way instead, with a note; damaged entries are left out and counted. Scan sets use it per folder.
  - The fixtures write made-up FAT12/16/32 and exFAT volumes and check every entry is read back as written, damaged
    and broken ones included, and that the same files on FAT32 and exFAT give the same scan.
  - Developer copy: `--check-fat E: [--fresh]` (administrator) compares the Fast scan of a real drive with its
    standard scan, entry for entry, and times both.
  - Tightened since, the list read unchanged entry for entry: a folder longer than its first 4 KB is read on in
    growing steps within its last cluster instead of to the end of it (exFAT with 128 KB clusters: 129 MB read
    instead of 220 MB for 20,000 folders), reads go straight into the folder's buffer or one the thread keeps (less
    than half the memory gone through), the pieces of the allocation table a level needs are fetched ahead, and
    taking the entries apart costs a third of what it did on exFAT. Counted and timed on large made-up volumes in
    memory (developer copy: `--bench-fat`); nearly every folder still costs a read of its own, so FAT32 and spinning
    disks gain little, and no real stick, card or disk has been read with this version yet.

- The app is **SpaceTide** ("disk space, over time"): `SpaceTide.exe`, data in `%LOCALAPPDATA%\SpaceTide`, and
  `SPACETIDE_DATA` points the data folder elsewhere.
- A new look in two themes: "Deep tide" (dark) and "Sand and foam" (light), or follow Windows' setting, switched live
  from Settings. New logo and icon.
- Readable main buttons: their text took the page's text colour (white on the light end of the old gradient, about
  2:1 contrast). Labels now take the button's own colour: 7.7-11:1 in the dark theme, 5.4-6.5:1 in the light one.
- Growth history keeps every scan, for ever, by default. Each scan after the first stores only what changed since the
  one before (a few KB instead of about 250 KB for a whole drive). Settings can thin older scans out, delete scans past
  an age, or delete a drive's history; the Growth page can delete a single scan.
- Growth page: a tide chart of every recorded scan (day / week / month / year / all). Click any scan to compare it with
  now, Shift+click a second one to compare two earlier scans; arrow keys step through them.
- The window starts at about half the screen (three quarters of its width and height), centred, and is always placed
  fully on screen. Sizes saved by earlier versions (nearly the whole screen) are not restored once.
- Duplicates: the folder to search takes the whole width of the bar and the whole field is the "change" button.
- Explore: "Open" (with the program Windows has for the file, without administrator rights) and "PowerShell here" on
  items; on a whole-drive scan the drive's own entry says how much is free and how much is used by nothing the scan
  could see (restore points, shadow copies, other users' files).
- Overview: each drive is drawn as a tide gauge, filled to how full it is (coral when little room is left).
- Growth comparisons against a scan made without administrator rights leave out folders that scan could not read,
  instead of listing them as deleted, and say how many were left out.
- A scan is recorded in the history after its results are on screen, not while they are drawn (the work of finding
  what changed could pause the first paint by up to a second).
- The automated tests, the checks and benchmarks (`--selftest`, `--verify-*`, `--bench*`, ...) and the window's
  screenshot and timing modes are no longer part of the app: `.\build.ps1 -Tests` builds the developer copy with
  them in `bin\Tests`, and the app, asked for one, says where it is. Code nothing called was removed, and the
  icon's images are packed tighter (the same pixels, 23 KB instead of 32 KB). With this and everything below it in
  this list the program was 764 KB - it was 684 KB before all of it; with the developer tools it would have been
  1,016 KB. (With everything above as well - the Rename page, the exFAT and FAT reader, the background checks and
  schedules, the trial of finding deleted files, Linux distros, the simple view, deleting either way - it is
  1,023 KB.)
- In the background (Settings, all off by default): keep SpaceTide in the notification area when the window is
  closed; check the drive every hour, 6 hours or day (the last scan is brought up to date and added to the growth
  history, at background priority); a Windows notification when used space grows by 1, 5 or 20 GB between checks
  or the drive gets almost full; start with Windows in the notification area (without a permission prompt). While
  the window is closed no scan is held in memory: about 45 MB instead of 600 MB with a 1.4-million-entry scan.
- Fixed: a page that was built again (after a theme switch) stayed in memory with the scan it showed, held by
  app-wide events and by the list columns' width tracking; the save tasks of a session also kept every saved scan.
- Lists sort by a click on a column header (again for the other way round, an arrow shows which): Explore sorts
  each folder's contents by name, size, files, last change or recent data; Largest files by any column; Installed
  apps by any column, in step with its Largest / Name / Recently installed switch.
- Duplicates: the sets can be sorted (most space, name, newest, most copies), and the buttons that tick copies for
  removal say so ("Tick for removal, keeping the newest / oldest / shortest path") instead of looking like a sort.
- Optional "Analyze with SpaceTide" in File Explorer's right-click menu of folders and drives (Settings, off by
  default; it writes only to the user's own registry and follows the program when it moves).
- Several drives and folders as one scan: "Scan all drives", several folders picked at once (Ctrl+click), or any
  drives and folders from anywhere in "Drives and folders from anywhere, together". Every drive is read at the same
  time as the others, a drive with several of the folders only once; the folders are the entries at the top of
  Explore. Overview keeps a card for each such set to open or scan again. A set is always scanned again in full (F5
  too); the change journal is used for single drives and folders only.
- Growth compares a scan only with earlier scans of exactly the same drives and folders: a set has a history of its
  own (adding or removing a folder starts a new one), and each drive and folder in it also continues its own history.
  A set scanned while one of its drives was not connected leaves that drive out of the comparison and is not added
  to the set's history.
- Scheduled checks keep every set on Overview up to date as well as the last scan, each on its own clock; the ones
  not on screen are checked without the window at background priority and give way when you start a scan. A
  notification about a set opens that set's growth. The app opens with the scan last on screen (before, the newest
  saved scan - which a check of another one would now change).
- Growth: a calendar to go back to any earlier scan - days with scans are marked, the month arrows skip to months
  that have any, and a day's scans are listed with their times.
- Switching the theme recolours the window in place: the page, where it is scrolled to and what is selected all stay
  (before, every page was built again and Settings jumped back to its top). The dark theme is the default; a "Follow
  Windows" saved by an earlier version starts dark until a theme is chosen in Settings.
- Growth: four figures at the top (the size now, the growth since the first scan, in the last 30 days, and in a
  typical week or day), and the changed folders can be filtered by name, by grew or shrank, and by the size of the
  change (1 MB and up to 1 GB and up). Each folder shows its name with the folder it is in below it and "then -> now";
  the list shows 40 at a time, and the totals count each change once.
- One search field everywhere (Largest files, Installed apps, Growth): a magnifier, a hint, a clear button, and Esc
  to clear.
- Explore: the names on the charts can be switched off (the tag button beside the chart choice, or N) to see only
  the shapes; the choice is remembered. The bars, a ranked list, always show their names.
- Treemap: folders whose only content is one folder (Program Files (x86) > Steam > steamapps) share one title strip
  instead of stacking a strip each, and the space goes to what is inside.
- Fixed: a Steam game whose folder was not in the scan (installed in a Steam library on another drive, or deleted
  by hand) was shown on Steam's own folder, with the game's name and Uninstall button, because every Steam game
  uninstalls through `steam.exe`. An app is now shown on its own folder or on none, and Steam's folder is Steam's.
  Games keep their Uninstall button in Installed apps either way, and on their own folder in Explore.
- Installed apps include games from Battle.net and the Epic Games Launcher, which keep their own lists instead of
  telling Windows (so "Apps & features" misses them too). They get their folder, size and Uninstall button like any
  other app: Battle.net games uninstall with Battle.net's own uninstaller; for Epic games, which have no uninstaller
  to start from outside, the button opens the Epic Games Launcher and says to uninstall the game from its Library.
- Faster scans: .NET Framework no longer checks permissions on every call into Windows (millions per scan), which
  took a quarter to a third off the processor time SpaceTide's own code spends on a standard scan.
- Installed apps: an app Windows marks as not removable (Microsoft Edge) has no Uninstall button, as in Windows'
  own Settings, and says why on hover. The Uninstall buttons down the list are plain until pointed at, instead of a
  column of red.
- At the window's usual size: Explore's details scroll instead of being cut off at the bottom, and the size in the
  middle of the sunburst gets smaller instead of being cut ("446..."); Largest files shows names in full (the
  name column now counts the icon in front of it); File types uses the one-word names the filters use, so nothing is
  cut, with the full name on hover; XAML and .resources files count as code.
- Overview: the banner takes less room once there are results below it, and a drive whose last scan was one
  folder on it says so ("Last scan here: ...") and offers "Scan C:" instead of "Scan again".
- Apps & games (was Installed apps): games are recognised by the store or launcher behind them (Steam, Battle.net,
  Epic, GOG, EA, Ubisoft Connect, Riot, the Xbox app), and the page shows All, Apps, Games or Store apps.
- The list keeps itself up to date: an app or game installed or uninstalled anywhere else (Steam, Windows' Settings,
  its own uninstaller) appears or goes within seconds, and when its folder was in the scan and is gone, the scan is
  updated and says how much was freed - as after an uninstall started from SpaceTide.
- Growth: scans close together in time (scan, clean up, scan again) get room on the chart, so a change between them
  is a visible slope instead of a vertical line hidden at the right edge; "from" and "to" stay readable.
- Duplicates: the first pass reads the start and the end of a file in one open, with more readers. Measured: a
  folder's first search is slow because Windows' antivirus checks each file the first time it is opened (280-900
  files a second on this PC, against 15,000-39,000 when searching the same folder again); `--bench-dupes` in the
  developer copy shows where a search's time goes.
- The cleaning progress card keeps one width while the file it names changes.
- Search (new page, Ctrl+F): every file and folder of the scan by name, as you type - a few words, or a pattern such
  as `*.mp4`; best match, largest or newest first. About 60 ms for a million names.
- File types shows the folder you are in, with its path to widen it and "Choose folder..." - not only the whole drive -
  and Explore has a "File types" button for the selected folder.
- Start-up: the saved scan's page is made while the file loads, the "Opening your last scan" card stays until the page
  is drawn (before, the window looked hung for a moment), bringing it up to date runs at lower priority, and a turning
  "Updating" sign in the title bar says so. Measured on a million-entry scan: the longest the window could not respond
  went from 370-450 ms to 200-280 ms, and now always behind the card.
- Text size: Ctrl and + or - (or Ctrl and the mouse wheel) make everything larger or smaller, Ctrl+0 goes back; the
  size is remembered. Explore's chart can fill the whole page (the new button beside the chart choice; Esc goes back).
- Activity colours: older than three years is violet instead of grey, so a folder of old files no longer looks dead.
  Explore's path keeps the folder you are in visible when it is too long for its room.
- Duplicates: sets appear as they are confirmed, the largest sizes first, instead of all at the end; stopping keeps
  what was found so far.
- Overview: "Choose what to scan..." opens one dialog for everything - drives, a folder, or folders from any drives -
  where paths can also be typed or pasted (D:\Bob; C:\Larry\Sanders). It replaces the folder picker that could only
  pick several folders inside one folder, and the separate "together" link. A saved set's card has an "Edit" button.
- Bringing the last scan up to date at start can now be done behind the page, with the scan's own progress card (as
  F5), or not at all (Settings, When SpaceTide starts). The "Updating" sign in the title bar opens a panel with its
  progress, Stop, and "Don't update at start".
- The first time the window is closed, SpaceTide asks whether to close or to wait in the notification area, and
  remembers the answer (Settings changes it).
- Largest files: every filter in force is shown under the filters - kind, age, name - each with an x to take it off,
  and "Clear all". The name filter takes the Search page's patterns (*.rsc), and a type picked on File types is written
  into it, where it can be seen and changed, instead of a hidden filter named only in the page's title.
- Settings say what "Automatic" parallel workers means on this PC (and that it is the standard scan's), and how
  many the scan on screen used; the change-tracking helper's setting says plainly what it does.
- Duplicates, as an administrator: files are read straight from the drive instead of being opened one by one, which
  Windows' antivirus checks first. A file is opened for its attributes only, Windows says where its data lies, and
  those clusters are read from the volume. On by default; Settings, Scanning, "Find duplicates by reading the drive
  directly" switches it off. A search of fewer than 500 files reads them the normal way.
  - A whole search of a home folder on a real PC (907,000 files, 3,070 to read, files of 1 MB and more): 7.7 s
    instead of 28.0 s, with the same 900 sets and 5.83 GB either way. The first and last 16 KB took 3.8 s instead of
    24.4 s; the full contents (9.45 GB) 3.8 s against 3.5 s.
  - Measured on a real PC as an administrator, 400 cold files each way: the first and last 16 KB in 47-77
    microseconds a file, against 4.6 ms the normal way (59-97 times as fast). The first batch of direct reads in a
    run was slow, though: 1.1 s in one run and 5.1 s in another, while later reads took 16-150 microseconds each.
    The cause is not known; the first read through each volume handle is not it (0 ms).
  - Whole files: 3.5 GB in 1.4 s against 3.0 s; there the drive is the limit.
  - Two Chromium cache files read differently in an earlier run: 264 KB set aside, 12-16 KB written. Past that a
    file reads as zeros, while the drive still holds what was there before. Such files are now read the normal way,
    by how far the file's record in the index says it was written. On the next run: 1,978 files and 177 whole files
    compared, none different, and both cache files read the normal way for that reason.
  - Not handled: a file a running program is changing in memory (databases write through mapped views and change
    no date until they close the file). Asking Windows who has a file open takes about 3.4 ms, as long as the open it
    would save. At worst a duplicate is missed, or a set is shown whose removal is then refused ("content differs
    now"): removing a copy still compares it byte for byte with the kept copy, both opened the normal way.
  - In the developer copy: `--check-drive-reads <folder> [--also "file|file"]` (administrator) times each way and each
    part on separate cold files and compares the two ways file by file; `--bench-dupes <folder> --drive-reads` runs a
    search with it; `--bench-dupe-open <folder>` times the opens without administrator rights.
- For contributors: `Snapshots.cs` and `MainWindow.xaml.cs` are split into parts named after what each does (the
  largest file is now about 500 lines), and how-it-works.md records what was measured about native code and the
  shortcuts that were rejected.
- `build.ps1 -Package` removes earlier builds from `dist` and writes `BUILD.txt` (build time and commit), so what is
  there is always the current build.
- The user guide shows example drives generated by the developer build.
- Cleanup: tick the items to clean and press "Clean selected" - all the safe ones start ticked, as "Clean all safe
  items" did. The Recycle Bin and items marked REVIEW can be ticked too. One confirmation lists what goes. The line
  under the bar says what is selected, how much more waits for an app to be closed, and has "Select all safe" and
  "Select none".
- Sharper text in message boxes, the "Choose what to scan" dialog, the notification at the bottom of the window and
  right-click menus. Their shadow was an effect on the card itself, which made WPF draw the text into a bitmap first;
  it now comes from a plain border behind the card, and the dialog windows place text on whole pixels.
- Growth: the size filters (1 MB+ and so on) no longer jump to a second line when the summary beside them is long;
  the summary has a line of its own under the filters. Folder paths in both lists sit under their names at any window
  width (they were centred in the extra room).
- Explore: the actions for the selected item are two rows that stay put - Open folder, Copy path and Recycle; then
  Largest files, File types and Find duplicates - instead of wrapping into an odd third row.
- Overview: "Find any file" (Search) is one of the things you can do; tile titles wrap in a narrow window instead of
  being cut off.
- Link-style buttons ("Clear all", "Select all safe") are in the link colour; the app-wide text style had painted them
  like plain text.
- Settings: "Delete saved scans" is greyed out when there are none.
- The README and the website lead with Search, and show Largest files' filters, "Choose what to scan" and Cleanup's
  ticks (new screenshots of the made-up drive).
- Rename and move many files at once, from Search (every file found, or the ones selected - Search can now select
  several) and from Largest files. One dialog with a live preview of every change, and what will not be done and why.
  - Rename: a template for the new name - {name}, {n} (numbered, in list, name or date order), {date}, {folder},
    {kind} - then find and replace (or a pattern), letter case, and .JPG to .jpg. Quick choices: date and number,
    name and number, folder and number, tidy up names ("Copy of ", " (1)", dots and underscores).
  - Move: into folders beside each file - by kind (Images, Video, Documents...), year, year and month, or your own
    template - or into another folder, also on another drive, keeping their folders if asked (to free space).
  - Safe by design: nothing is ever overwritten (a taken name gets " (2)", or the file is skipped); nothing under
    Windows, Program Files, ProgramData, AppData or an installed app's or game's folder is touched, nor moved into;
    Windows' hidden files (desktop.ini) stay; cloud-only files are not moved out of their folder. Each step is checked
    again just before it is done, and a file that changed since the preview is skipped. To another drive a file is
    copied, compared byte for byte, and only then removed here; the room there is checked first.
  - Undo: in the dialog, and later from Settings (Stored on this PC), for the last runs.
- Search and Largest files: the summary under the list no longer runs under the buttons in a narrow window.
- Rename and sort, polished into one dialog of three questions - which files, their names, where they go - names and
  places in one run (rename by date *and* sort into year folders on D:, say), with the choices kept for the session.
  - **The files of a folder**: pick a folder (or type or paste its path), its own files or with its sub folders, all
    or only some (`*.jpg`). Opened from Explore's right-click menu ("Rename and sort the files in here..."), from
    the Search page before searching, or from the dialog itself.
  - **Where they go**: where they are, or another folder (Choose... or a typed path, another drive too), sorted into
    sub folders or not. The preview names the new folder by the part that changes ("Holiday photos\Images").
  - More quick choices: date in front, date and time (as cameras name photos), number in front, web friendly
    (lower case, dashes), and back to the names as they are. Each row's label is level with its controls.
  - The button says what it will do: "Rename 300 files", "Sort 8 files into folders", "Move 12 files (4.2 GB)".
- Search and Largest files make picking several plain: a line under the list says how (Ctrl+click, Shift+click,
  Ctrl+A, right-click), then how many are picked; the buttons say what they act on ("Rename 3 selected...", "Move
  all found...", "Copy 3 paths", "Recycle 3"), and the ones for a single item wait until one row is picked. The bar
  is hidden while there are no results.
- A right-click menu on the rows picked: for one item the usual menu (Open, Show in Explore, Open in File Explorer,
  PowerShell here, Copy path, Recycle, Properties) plus Rename and Move or sort; for several, rename, move or sort,
  copy their paths and recycle them all at once. A right-click on a row that is not picked picks it first, as File
  Explorer does.
- One set of buttons across the app: the accent button for the main thing to do, one ordinary button for everything
  else, and the same button in red for what removes something. (There were four or five looks before: filled,
  see-through, smaller grey ones and two reds.)
- Every dialog closes with the x at its top right (or Esc). Dialogs that do something - Rename and sort, Choose what
  to scan - no longer have a Cancel button beside their main one; questions keep their answers (Recycle / Cancel).
- "Scan all drives" is always offered, on Overview and first in Choose what to scan - with one drive it is that drive
  and says so, and a drive added later is included. Before, it showed only on a PC with several drives.
- The Growth page is now **Changes** ("Changes over time" at its top): it shows what shrank as much as what grew.
  Settings' "Growth history" is "Scan history", and the page's icon is the history clock.
- Rename and sort, opened from Search, has the search itself at the top: change it there and the files and the
  preview follow (more than 50,000 matches: it says to add a few letters instead of refusing to open).
- Recent searches: the Search page offers the last twelve while its box is empty, one click each, with Clear (or
  right-click one to remove it); Settings > Stored on this PC clears them too. A search counts once it is used
  (Enter, a result opened, Rename or Move) or left on screen with results for two seconds; typing on in the same
  search replaces it rather than adding every step.
- The notification-area icon's menu: what it keeps an eye on at the top (free space, when it was last checked and how
  often it is), then Open, Search (Ctrl+F), Check now, Changes, Free up space, Settings and Exit, with icons.
- Fewer things at once, nothing taken away - one rule across the app: a button with nothing to act on yet is hidden
  and appears when it applies; a button held back for a reason (protected, needs administrator rights) stays,
  greyed, and says why.
  - Search and Largest files: Rename and Move (and Export) keep fixed places at the right; Copy path, Open folder,
    Show in Explore and Recycle appear to their left once rows are picked (the one-item ones for exactly one).
  - Rename and sort: Replace and letter case fold under "More name options" (open by themselves when one of them is
    set, as Tidy up names and Web friendly do); Numbers shows while the new name has {n} in it.
  - Settings: the options most people leave alone fold under "N more settings" in their section - the helper that
    follows changes while the app is closed; parallel workers, F5 and direct reads for duplicates; sizes and units;
    how long scans are kept and the list of recorded drives. A fold with a changed setting in it starts open.
    "Tell me when used space grows by" shows once there are checks to send it, "Start with Windows" once the
    notification-area icon is on.
  - Cleanup: a row with nothing to clean has no Clean button (its room is kept, so the sizes stay in line).
- Fixed: a name with an underscore lost it on a button (IMG_2024 showed as IMG2024, read as a shortcut key), and
  links written as text in a page took the text colour instead of the link colour.
- Fixed: a command written after another switch (`SpaceTide.exe --no-elevate --fixtures X`) opened the window
  instead of running the command, and a folder after a switch (`--no-elevate D:\Photos`) was not scanned. The order
  of the arguments no longer matters.

## 1.0.0 - first release

- NTFS Master File Table scanner (administrator) and parallel `NtQueryDirectoryFile` scanner (everyone, every file system).
- Explore view with sunburst and cushion treemap; colour by folder, file type or activity; on-disk vs. logical size.
- Installed apps (classic, per-user and Microsoft Store) matched to their folders, with measured sizes and uninstall.
- Growth page: compare with earlier scans, and rank folders by recently written data.
- Duplicate finder with byte-for-byte verification, Recycle Bin or hard-link replacement.
- Cleanup page for temp files, update caches, browser / app / developer caches, error reports, Recycle Bin,
  plus DISM component cleanup, hibernation, Windows.old, restore points and CompactOS shortcuts.
- Largest files and file types reports.
- Parallel permanent delete and cleanup (about 6x faster than deleting one file at a time) with live progress and Cancel.
- Project build folders on the Cleanup page (node_modules, bin/obj, target, virtual environments, framework caches),
  with last-change dates and parallel delete.
- The last scan is saved and loaded again in about 0.26 s at start-up; F5 rescans and keeps your place.
- Uninstalls are followed up: when the app's registry entry or folder disappears, the charts update and the freed
  space is shown.
- Moving a very large folder to the Recycle Bin offers the much faster permanent delete instead.
- Settings are remembered (window position, chart type, colour mode, size metric, growth window, always run as
  administrator); CSV export of folders and largest files.
- Refresh from the NTFS change journal (no admin rights needed): F5 and app start-up list only the folders that
  changed since the saved scan - milliseconds instead of a full rescan - and fall back to a full scan whenever the
  journal cannot vouch for the whole period. Ctrl+F5 scans everything again. `--verify-refresh` compares a refresh
  with a full scan entry by entry.
- Refreshes also cover what the journal cannot see: files that programs keep open and keep writing (their folders
  are listed on every refresh until they are closed), the folders of the 1,000 largest files, and - on whole-drive
  scans - a cross-check against the drive's used space that falls back to a full scan when the two drift apart.
- Optional background helper (`--follow`, off by default) that keeps the record of changed folders going while the
  app is closed, so a saved scan can still be refreshed after the journal has moved on.
- Fast scan reads straight from the physical disk when that returns the same bytes as the volume: 4.1-4.9 s
  instead of 5.8-5.9 s for the whole test drive on a busy PC (measured side by side by the elevated self-test).
- With the faster tree building, a whole-drive Fast scan now takes 2.8-3.4 s on the test PC (5.2 s for the first
  one after starting), checked against the drive's used space (99.96%) and a standard scan folder by folder.
- Fast refresh: F5 after a Fast scan reads only the index entries that changed (those the change journal names,
  NTFS' own files, files being written, the largest files, what the app itself removed) and works the rest out as
  a full Fast scan does; any doubt means a full Fast scan. On the test drive: 0.46-0.92 s instead of 2.5-2.6 s,
  and identical to a full Fast scan entry for entry in four rounds (`--verify-fast-refresh`, administrator).
  Also checked on a made-up index (`--test-mft`, part of `--fixtures`).
- Fixed: for a hard-linked file whose long names all sit in overflow entries of the index, two Fast scans - or a
  scan and a refresh - could count it at different names (185 files between two scans on the test drive, up to
  1,021 after refreshes), which moved its size from one folder to another. The names are now taken in the order
  of the index; two scans in a row now agree on every entry.
- Fast scan of the whole test drive: 2.5-2.6 s (was 2.8-3.5 s). The hard-link step no longer builds a list per
  file or a text object per name, a scan sets its arrays up for what the last scan of the drive needed, and two
  steps of building the folder tree use several cores (checked against the plain method entry by entry,
  `--test-tree`).
- `--verify-fast-refresh` also compares the Fast scan name by name with a standard scan of the same drive:
  3.35 million names in both, none in only one of them.
- A refresh no longer lets a full memory clean-up interrupt it, and lays out the last scan's entries while Windows
  opens the volume.
- Saved scans are stored in compressed blocks: a fifth of the size, same loading time.
- Growth history is compressed harder, recorded after refreshes too, and thins itself out with age.
- Settings page: start-up, scanning, interface size, chart, units, history and storage in one place.
- The window fits the screen it starts on, and the interface scales down automatically on small screens.
- Folder "newest change" times are now taken from each folder itself, so two scans of an unchanged folder agree.
- Hard-link pass of the folder scan rewritten (bitmap by file record instead of a hash table, no path strings).
- Two more charts on the Explore page - an icicle chart and ranked bars split into their contents - next to the
  sunburst and the treemap, with a one-click switcher. The sunburst has wider, labelled inner rings; the treemap
  gathers specks into one labelled block per folder; a legend names the colours; chart text is larger.
- Cleaning shows which folders are affected before it starts and, while it runs, a progress bar, what has been
  freed and the file being removed. It can be stopped, and cleaning several items ends with a summary.
- Installed apps: each app's folder is located on the drive itself (no scan needed), installer caches and shared
  folders are no longer mistaken for the app, and apps that registered no location are matched by folder name.
- Lists fit their window: columns size themselves to their content, the less important ones give way on a narrow
  window, the buttons at the end of a row stay in view, and widths set by dragging are remembered.
- Largest files can be listed for any folder: a button on every folder in Explore, a clickable path above the
  list, and a folder chooser.
- The two ways of reading a drive are simply called Fast scan and Standard scan in the app.
- The saved scan is on screen as soon as the app starts and is brought up to date behind the page (from Windows'
  record of changes, or with another Fast scan when running as administrator) instead of making you wait.
- Calmer pages: one primary button per page, quiet buttons on rows, shorter texts, a one-line status bar.
- The Fast scan indicator in the title bar is a switch: a click turns Fast scan off or on (without a restart when
  the app already has administrator rights), and it stays in step with the Settings page.
- Notifications are a light card with a shadow that slides in, instead of a dark box that blended into the page,
  and they stay longer the more they say.
- Sunburst: names also run across the ring where that fits better than along the arc, a label at the mouse names
  whatever is under it, and inside a folder the centre shows an "Up" button all the time. The treemap and the
  icicle chart name smaller tiles and blocks too; the legend lists up to ten items.
- Fast scan is on by default: the app asks Windows for administrator rights at start (only on accounts where that
  is a Yes/No question). Saying No, the switch in the title bar or the Settings page turn it off.
- Results first: after a scan the page is shown at once, and saving the scan, the growth snapshot and tidying up
  memory happen after it has been painted. The wait between the end of a whole-drive scan and its results went
  from 1.2-2.2 s to 0.25-0.6 s.
- Building the folder tree uses all cores: 0.24-0.46 s instead of 0.36-0.95 s for 3 million entries under the same
  load, and every entry verified equal to the previous way of adding up.
- `--largest [path] [--top N]`: the biggest files below a folder as a table on the command line.
- The program file is smaller (634 KB instead of 671 KB, with more in it): the icon was stored in it twice.
- `SPACETIDE_DATA` moves the app's data folder (portable use, tests).
- Command-line benchmark, self-test and fixture-test modes.
