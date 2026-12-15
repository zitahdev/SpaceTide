# Using SpaceTide

Start on **Overview** and choose a drive or folder. Open **Explore** to see which folders take up the most space, or **Search** to find a file by name. The sidebar lists cleanup, recovery and drive health under **Tools**. The screenshots in this guide use sample data.

Click the sidebar button to the left of the SpaceTide logo or press **Ctrl+B** to give the current page the full window width.
Use the same button or shortcut to bring the sidebar back. SpaceTide remembers its width and whether you left it open.

Drag a divider to give a pane more room, or focus it and use the arrow keys. Double-click to restore automatic
sizing. For a wider target, open **Settings → Appearance → Divider size**.

In **Rename**, the divider appears when you have multiple rules open. In **Recover**, expand the drive details
during a multi-drive search to divide space between the drives and the results. A divider disappears when there
is no room to move it. Toolbars, filters and action buttons fit their contents. **Overview** and **Drive health**
scroll as whole pages. You can still rearrange their sections.

Choose **Arrange layout** in the title bar. Arrows on each section show where it can move. Drag **Rename rules**
onto **File list**, for example, to put the rules at the top. Hold the mouse button down to see both sections
slide into place. For an instant preview, turn off **Settings → Appearance → Animations**.
Release to swap them or press **Esc** during the drag to cancel. You can also focus a section and use the arrow keys.
SpaceTide saves each page's layout as you change it. Use **Reset layout** in the bar above the page to restore
its original positions and sizes. Choose **Done** or press **Esc** to finish arranging.

## What it does

- **Scans fast.** A whole drive with millions of files in seconds - about three on the test PC, with
  administrator rights and an NVMe drive; about ten without. Press **F5** to refresh. SpaceTide reads just the changes when the drive has a usable change journal.
- **Choose your tools.** SpaceTide starts with the full toolbar and sidebar. **Fewer tools** switches to compact
  controls and keeps Overview, Explore, Search and Rename in the sidebar. Choose **More tools** to restore the full list.
- **Browse scans** groups Overview, Explore, Search, Largest files, File types and Changes. Their header selects the
  scan location. Search and Largest files use the Explore scan. **Tools** groups Rename, Copy / Move, Delete, Duplicates,
  Cleanup, Recover, Apps & games and Drive health. Each tool shows its own files, locations or devices.
- SpaceTide dims the window behind a modal dialog. Click the dimmed area or the **×** at the top right to dismiss it.
- In **Rename** and **Delete**, choose **Add files or folders…**. One list shows the open folder. Tick the
  files and folders you want; your ticks stay while you open other folders, search and change pages.
  Double-click a folder to open it, or use its arrow, and go back with **Up**. **Add this folder** takes the
  open folder itself.
- Type in **Search by name** to search every folder below the open one, or turn on **Show filters** to narrow
  the list by kind or size. **Add all matching** takes every match on every page at once; untick a row to leave
  it out. Where there is no scan yet, the search covers the open folder and **Scan now** reads the folders
  inside it.
- Everything you ticked waits under **Items to add** on the right, each item with what it will add. Use **×**
  beside an item to remove it and **Clear** to start over. You can also drop items there, or type or paste
  paths and choose **Add**. Separate paths with semicolons or new lines. The button at the bottom right says how
  many items go to the tool; nothing is added until you choose it, and closing the dialog adds nothing.
- To look somewhere else, change **Look in**. **Scan now** reads only locations without a scan.
  When results come from several scans, the date shown is the oldest. Use **Refresh scan** to check
  all selected locations for changes. **Stop scan** cancels a read.
- **Duplicates** and **Recover** have a location button at the top of the pane. Each tool keeps its own
  locations. Select drives, browse for folders or paste paths, then choose **Use locations**.
  You can paste several paths on separate lines or separate them with semicolons. Put quotes around any path
  that contains a semicolon. **Shift+Enter** starts another line. **Enter** applies your choices.
  If one location includes another, SpaceTide shows which folders it already covers and searches them once.
  Remove a parent to keep just the folders you chose inside it. **Clear** resets the current selection in the
  dialog. Press **Esc** or click **×** to close it without changing the pane.
- In **Delete**, each folder stays together in one row showing its size and the number of files and subfolders it contains.
  When a scan supplies those counts, Delete checks the folder again before confirmation. While reading a
  folder, Delete shows the counts so far. **Pause**, **Resume** and **Stop review** are available on the page and in the task footer.
  Stopping discards the batch under review and keeps the items already listed. Select items or filter the list
  to review the intended batch. Choose the method and open the review below the list. Delete defaults to the Recycle Bin
  and shows the paths and method before confirmation. **Clear list** in the queue footer empties the queue. To take only some
  items off it, select their rows and press **Del**, or right-click and choose **Remove from list**. Nothing on the
  disk changes. The line under the list says how many items are shown and how much they hold.
  If Windows reports a file is in use, SpaceTide continues with the other confirmed items. It shows the
  failed path and reason and leaves that row in the list. Close the program using the file and review it
  again. A folder goes to the Recycle Bin as one item. A permanent delete can remove some of its contents
  before encountering a locked file. Add that folder again to review what remains.
- **Size** in Delete and in **Add files or folders…** offers presets and a **Custom…** editor. Choose how to match,
  enter the size and unit, then select **Apply size**. For a range, enter a minimum and maximum. The **Size** button
  shows the applied filter. **Duplicate files** uses the same editor for its **Smallest file** setting.
- In **Rename**, renaming a folder changes only the folder’s own name. When a folder is among the **Items to
  add**, choose under **From each folder, add** what you mean: **The folder itself**, **Files inside**,
  **Folders inside**, or any of them together. **Include subfolders** takes what is inside at every depth.
  With several folders, the arrow beside one gives that folder a choice of its own: the files of one folder,
  only the name of another. The boxes then apply to the other folders, and **Same as the other folders** in
  that menu puts a folder back with them. Each folder shows exactly how many items it adds, and items already
  in the list are skipped. Dropping or pasting a folder on the Rename page asks the same question before
  anything is added and offers your last answer. Files alone are added at once.
  **Filter listed names** limits the rename to matching rows. The **Name** and **New name** columns update while you
  edit a rule. Select a numbered rule to see its settings below the rules list. Use **Remove rule** for one rule
  or **Clear rules** to remove them all and keep the preview list. **Clear list** at the bottom right empties the preview. To take only some
  items off it, select their rows and press **Del**, or right-click and choose **Remove from list**.
- **Duplicate files** shows the set count, reclaimable space, and marked copies in the list footer.
  Check copies individually or apply a keep rule below the list. Checks stay in place as you browse or sort.
  Removal and hard-link actions appear below the list when there are marked copies to change.
  **Clear list** there discards the results. Press **Enter** to start Duplicate files or open a ready Rename or Delete review.
- **Delete with confirmation.** In Explore, **Delete…** opens a confirmation with the item's full path and size.
  Use the item menu or Shift+Delete to review permanent deletion. Search, Largest files and Duplicates also
  offer both actions for the selected items.
- **Says how it is scanning.** Fast scan shows a green bolt; the slower standard scan shows an amber clock, the words
  "Standard scan (slow)" and the reason - on every drive before you scan it, on the scan itself, and in the status
  bar afterwards. Each drive also shows its file system (NTFS, exFAT, FAT32, FAT16, ReFS...) and whether it is an
  SSD with TRIM on, which erases what is deleted.
- **Finds any file, as you type.** Every file and folder the scan found, by name, searched in milliseconds - no index
  to build or wait for. Words, patterns such as `*.mp4`, or regular expressions - narrowed down by size, date, kind
  and folder (`size:>1gb`, `date:7days`, `video:`, `downloads\`), with `!` for not and `|` for either. See
  [below](#find-any-file-instantly).
- **Shows where the space went.** Explore offers fifteen charts. The toolbar starts with sunburst, treemap,
  folder map and bars. Open the chart menu for pie, 3D pie, icicle, bubbles, flow, squares, scatter, name cloud, timeline,
  file sizes and kinds. The charts use color to show depth, folder, file type or recent activity.
  [Compare up to four charts](#ways-to-look-at-a-folder) or open a chart full screen. Browse the same folder in
  every chart as you click or zoom.
- **Shows how it changes over time.** When scan history is enabled, each scan records what changed. Pick any
  earlier scan - on the chart or on a calendar - and see which folders grew, filtered by name, direction and size.
- **Scans what you choose.** A drive, all drives, or any folders from any drives - picked, or typed and pasted as
  paths (`D:\Photos; C:\Projects`) - read at the same time and shown as one scan, with a history of its own.
  In Explore, **This PC** opens all ready local drives in one tree and chart. The location picker in Explore,
  Search, Largest files, File types, Duplicates, Rename, Delete and Recover also accepts a mix of folders and drives.
  Plug in a USB drive or memory card to scan it from Overview. Choose **Eject…** on its card when you’re finished.
- **Browse during a scan.** Open a folder from the list or treemap while the progress bar runs at the bottom.
  A standard scan gives that folder priority. You can switch pages and return with **Browse scan**.
  The scan footer names the scan method for the group. Expand its location list to see each drive's method and elapsed time.
  During a multi-drive scan, Overview marks each drive **Ready** as its results become available. Changes lets you
  open that drive's history immediately. The combined comparison appears when every requested location is ready.
  A whole-drive treemap can include free space. **F5** checks the Windows change journal when available.
  **Ctrl+F5** starts a full scan.
- **Looks inside Linux (WSL), when you ask.** Each distro has a card on Overview with the size its disk file has
  grown to on your Windows drive - known without starting anything. **Look inside** starts the distro if it is not
  running and has it list its own files, in seconds: its own disk only, not the Windows drives mounted in it, with
  other disks it has mounted (Docker's images, for one) offered separately. SpaceTide only looks there - nothing in a
  distro is changed from here, and nothing but that button ever starts one.
- **Renames files and folders in bulk.** The **Rename** page puts the items you pick, find or paste in one
  preview. Use rules to replace text, add a date or number, change letter case, or use file details such as a photo's
  date and camera or a song's artist and title. Every new name
  shows as you type, with what goes struck out in red and what comes marked in green; 20,000 files were worked out in
  under 20 ms and renamed in about two seconds on a desktop PC with an NVMe drive. See [below](#rename-many-files).
- **Moves and sorts them too.** What a search finds, the files you pick, or a whole folder's - into folders by kind,
  year or month, or to another folder or drive. Every change is shown first - worked out for 20,000 files in about a
  tenth of a second, again at each change. Undo restores the verified files whose original names are free.
- **Copies and moves, checked.** **Copy / Move** reads every copy back from the drive and compares it while it
  copies - 100,000 small files in 9 s on the test PC, where File Explorer took 161 s. A move removes an original
  only after its copy is checked. See [below](#copy-and-move-files).
- **Finds the big things.** The largest files in any folder, with filters you can always see and take off - the
  1,000 largest of 3 million files in under 20 ms, filtered by kind, age or name; space by file type, for the whole
  drive or one folder; apps and games (Steam, Battle.net and Epic games too) with their real size and an Uninstall
  button, a list that updates itself when something is uninstalled elsewhere; and project build folders such as
  `node_modules`.
- **Finds duplicates quickly.** **Find duplicates** checks the chosen drives and folders for current files.
  Enable **Use existing scan** to reuse scanned locations and read only missing ones. SpaceTide shows
  the oldest scan date and checks matching file contents during the search. Files added or resized since the scan can
  be missed in this mode.
  Turn on **Show filters** and choose **Custom…** under **Smallest file** to enter a minimum in bytes, KB, MB, GB or TB. Sizes come from the scan,
  so only files that could be copies are read. As an administrator it reads
  them straight from the drive, skipping the antivirus check on every file: on the test PC a home folder of
  900,000 files took 8 seconds instead of 28.
- **Review what takes up space before cleaning.** Cleanup shows the locations it will clear. The two Temp folders
  and all other cleanup items start unselected. Use Ctrl+click to select individual rows or Shift+click for a range.
  Use **Choose folders** to pick individual Temp folders, then review
  the exact paths and eligible size before confirming permanent deletion.
- **Gets deleted files back - and says which ones it can.** The **Recover** page puts back what is in the Recycle
  Bin exactly as it was, and looks for files that were deleted for good: in the drive's own records, in Windows'
  restore points and, when you ask, in the free space itself. Each file is read in full and checked before it is
  called complete; what the drive has erased is called erased. Of a file that is no longer whole, what is left
  can be saved in a form that opens - kept apart from the complete files. See [below](#recover-deleted-files).
- **Keeps an eye on your drives.** **Drive health** reads what each drive says about itself - no administrator
  rights needed: its temperature and the time it has spent too hot, how worn it is, hours on, data written,
  damaged sectors, and whether it runs at full speed in its slot or port. It says what would help - cooling, room,
  a faster slot, Windows' own upkeep - and times the drive with a speed test, kept so the next one can be set
  beside it. See [below](#drive-health).
- **Easy to read, and yours to color.** Choose from seven dark and seven light palettes, or use **Classic**
  or **Classic dark**. SpaceTide can follow Windows to switch between your selected light and dark palettes.
  The default palettes are Graphite and Mist. Even the small gray text has 7 to 1 contrast against its
  background, and no surface is white. Scroll bars and text box borders
  have at least 3 to 1 contrast in these palettes. Choose Paper for a bright white background.
  Adjust text size with Ctrl and + or −.
- **Keeps watch, if you want.** It can wait in the notification area and scan on a schedule you set - every few
  hours, or daily, weekly or monthly at a time; your last scan and your sets, or every drive - and tell you when
  they grew a lot, using a few tens of MB while the window is closed.
- **Small and private.** The portable app runs from a single executable. No account, no ads, no telemetry - nothing
  is sent anywhere.

<a id="twelve-ways-to-look-at-a-folder"></a>

## Ways to look at a folder

![Bubbles on the whole window: every folder a circle, with what it holds inside it](screenshots/explore-bubbles.png)

Sunburst, Treemap, Folder map and Bars are the default toolbar shortcuts. Drag the buttons to reorder them.
To choose a different four, open the **chart-type dropdown → Arrange chart shortcuts** or **Settings → Charts → Chart shortcuts**.
Drag any chart into the first four positions, or select it and use **Move up** and **Move down**, then save.
The compact chart menu and the C and Shift+C keys follow the same order.
Press N to toggle labels on the first chart.

In the treemap, click a file to select it in the tree. Scroll up to select its parent and
scroll down to return to the child. Double-click a file to zoom into its containing folder, or double-click a
folder label to zoom into that folder. Ctrl+wheel up zooms to the selection, Ctrl+wheel down goes up one
folder, and a middle-click resets the zoom. Right-click for the item's actions and zoom controls.
Collapsing a folder in the tree keeps the treemap at its current zoom and clears the highlight if the
selected row is hidden.
In the other charts a click selects an item and opens a folder. A double-click on a file opens it in its
program; on a folder it opens that folder once, as a click does. Each notch of the wheel away from you opens the
folder under the pointer, and each notch towards you goes up one folder. Every notch counts, so a quick spin goes
as many folders as it turned. The mouse's back button goes back, as **Alt+Left** does. In the first chart’s settings,
**Hide folder list and navigation** gives all the charts more room. Choose **Full screen** on a chart to see
just that chart. F11 opens the first chart full screen. Esc restores the previous layout.

Choose **Add chart** at the top right of the chart area, even in simple view. It stays there when you rearrange
the charts. On a narrow pane, look for the chart with a plus sign. Every chart’s **…** menu also offers
**Add chart**. You can compare up to four charts.
SpaceTide picks the next unused shortcut. Use the dropdown above any chart to change it. For example,
compare two Sunbursts with one colored by file type and the other by activity.

![Three charts of the same folder with Sunburst above Treemap and Folder map](screenshots/explore-charts.png)

Drag between charts to give one more room. The charts also adapt to the shape of the pane when you resize the
window. In **Arrange layout**, drag one chart onto another to exchange their positions. The footer legend belongs to chart 1.
Choose **Export** and select a chart by number and name to save a PNG or copy the image. In simple view,
choose **Tree options → Export**.

To save results as a CSV, choose the scope you need.

- **Search** and **Largest files** have **All matches → Export current view to CSV…**. It includes every result
  on every page with the current filters applied, even if you have selected just a few rows.
- **Explore → Export → Export current view to CSV…** saves the open folder and all its contents at every depth.
  It respects Explore filters and the **Hide empty folders** setting. Collapsing folders does not exclude their contents.
- **Export full scan to CSV…** on **Overview** or in **Explore → Export** includes every scanned location,
  file and folder, including empty folders, regardless of view filters.

Choose a file name and where to save it. Sizes are in bytes. If you stop the export, any existing CSV stays intact.

Choose **Full screen** in a chart's **…** menu to
show that chart by itself. The menu sits to the right of the type picker. Use **Show labels**
(**Show sizes** for Name cloud) and the chart’s other display options there. In Sunburst, Treemap, Folder map
and Icicle, **Levels** controls how much detail you see. Files in deeper folders still count toward the totals.
SpaceTide remembers these choices for each chart type in each pane.
Treemap shows as many levels as fit by default. For a simpler view, choose **1 level**, **2 levels** or
**3 levels**. Choose **Custom…** to enter a limit from 1 to 25, or **Automatic** to restore the default.
Click × to close any chart.
When you close the last one, Explore fills the pane with the folder tree. Choose **Show chart** to restore the
visualization. All open charts show the same folder. A click, a double-click or the wheel in any chart moves all
of them, and the list follows. SpaceTide remembers the open charts and whether the chart pane is visible.

Open **Layout** and pick **Left of tree**, **Right of tree**, **Above tree** or **Below tree**.
Explore starts with the folder tree above the treemap, each taking half the available height.
Drag the divider to adjust the split. Click a column heading to sort and click again to reverse the order.
SpaceTide automatically saves the split, chart position, chart choices, columns and sort order for the next session.

You can also choose **Arrange layout** and drag the tree or chart to an edge. With several charts open,
drag **All charts** in the center of the chart area to move them together. The highlighted outline shows where
the group will land. The other outline shows the new position and size of the tree.
Right-click an item for what you can do with it: open it, copy its path, find its largest files, kinds of files
and duplicates, uninstall the app it belongs to, or move it to the Recycle Bin. Rest the mouse on a name for
what the columns do not say, such as a drive's free space. **Columns** under the tree adds figures to the list.
Drag the divider at the right of any table heading to resize that column. SpaceTide remembers the width for
each table. Double-click a divider to restore the automatic width, and scroll sideways to reach columns beyond
the pane. In Explore, **Columns → Reset columns** restores the default widths and order.

In the folder tree, a computer represents the whole group of scanned locations. Each drive has a disk icon
and folders have gold tabs. File icons show the kind of file, such as a musical note for audio or a zipper
for archives. A plain page means SpaceTide doesn't recognize the file type.

Right-click the treemap and open **Treemap options** to toggle the legend. On whole drives, the treemap shows
free space by default when measuring size on disk. You can also include unaccounted occupied space. The
**Free space** switch above the treemap turns the drive's free space on or off.
Files too small to distinguish at the current zoom share a tile.

A blue outline around a folder name and the map marks the current zoom. The highlighted tree row is the selected
item. By default, **Size Proportion** shows its share of the parent with a muted bar and its share of the browsed
location with a bright bar. **% of folder** and **% of location** give the percentages. Point at the bar to see
both in narrow layouts. **Last 30 days** shows the bytes in recently written files for a 30-day scan window.

Under **Settings → Explore → Folder list**, try the controls on the example folders.

- **Compare bars with** can show either share on its own or both together. The percentage columns stay available.
- **Bold large folders** emphasizes names at or above a share of the browsed location. A 10% threshold uses
  a tenth of the total size in size mode or a tenth of the files in file count mode. The default is **Off**.
- **Bar color** defaults to **By folder level**. Select a swatch to change
  a level's color. Apps & games and the Cleanup preview use the first level's color.

**Ignore a file or folder throughout SpaceTide.** Right-click one or more items and choose **Add to ignore list**.
In **Settings → Ignore list**, browse for files or folders, or paste a full path and press Enter. Ignoring
`C:\Projects\Build` covers its contents and leaves a folder named **Build** elsewhere visible. Select paths
and choose **Remove selected** or press Delete to include them again. **Clear list** asks for confirmation.

Explore, Search, Largest files and exports use the filtered results. SpaceTide still reads and saves the
complete scan, so removing an exclusion can show items again without a rescan. History keeps its original
totals. Ignoring a path never deletes it. Copy skips ignored contents. To move, rename or delete items in a
folder containing ignored paths, select the other items inside it individually. Removing an exclusion does
not add items back to a file tool's queue.

To leave things out of Explore alone, open **Tree options → Filters → Edit filters…** or **Settings → Explore → Filters**.
Hide folders by name, such as `node_modules`, or one folder by its full path. Hide files by name (`*.tmp`), size
or age, hide hidden or system items, or show only files with certain names. Separate patterns with semicolons.
The `.*` switch in any of the three pattern fields turns regular expressions on or off for all three.
The list, the totals and the charts leave out what the filters hide as soon
as you change them, without scanning again. These filters have no effect on other pages or saved scans. While filters
are set, the footer of the folder list says how much they hide and has a menu to pause or clear them. A scan
that is still running is shown whole until it finishes.

**Folder map** shows each folder inside its parent, with direct files grouped in a single tile. Blue bands
mark nesting depth. Labels give the percentage of the containing folder. On a whole drive measured by
allocated space, a magenta tile shows free space and a gray tile accounts for used space outside the scan.
Use **… → Levels** to choose the depth and **… → Show drive free space** to toggle the drive’s free and
unaccounted space. The color key gives every level its own band, with shorter labels when space is tight.

![Folder map with nested folders, grouped files, and drive free space](screenshots/explore-folder-map.png)

**Pie** compares files and folders directly inside the open folder. Each slice includes everything inside
that item. Hover over a slice for its name, size and share. In **Settings → Charts**, choose a solid pie or
a ring with a small or large opening.

Choose **Settings → Charts → Use classic treemap** to place a shaded extension map below the tree.
Choose **File types** beside the legend for the full breakdown in that folder. The legend samples the scan
to pick colors quickly. The File types page counts all files, including small ones.

The treemap colors files by extension by default. **Color → File types** groups related formats such as videos
and images, **Items** colors each file or folder at the current level, and **Activity** shows when files changed.
In Sunburst, **Folders** draws folder branches. Their sizes include the files they contain. Files directly in the
current folder share one **Files here** slice.
**Files** colors individual files and mutes folders. Sunburst uses the available space for its visible rings
and adds names where they fit. Point at a slice for its name and size, or use the folder list to see each item.
Choose **More** in the chart legend when the available width cannot show every key in two rows.
Open **Settings → Charts → Customize a chart** and pick a chart to see a live sample.
Set the default **color mode** there or choose a mode for one pane from **… → Color** in Explore. Each chart type
has its own palette. Folder map colors always represent folder depth, and you can edit each level’s color.
Choose **Classic** for a blue, red and green palette. With **Extensions** on the treemap, the largest
extensions get the first colors. On a whole drive viewed by size on disk, Classic shows free space in gray
and unaccounted used space in pale yellow when those tiles are enabled.
Other options include Sunburst rings, Scatter dot size, Treemap lighting and Folder map depth.
For the treemap, drag the dot of **Treemap light direction** to where the light comes from
(Glow and Cushion keep their own), set the brightness, how high the tiles rise and how much flatter the tiles inside
a folder are, draw a grid between the tiles, or choose the color of the selection outline. **Custom** starts with the palette on screen.
Use **Shared color presets** to save the current colors or apply a saved palette to the chart you’re editing.
Every saved preset is available to every Explore chart and works with any of that chart’s color modes.
To remove a saved palette, click **Delete preset…** beside the dropdown. The dialog selects the
current preset when one is active. You can choose any saved preset there and confirm its removal.
Any chart using it returns to its original colors (**Prism** for Treemap). Folder labels sit on top of the treemap,
so toggling **Labels** keeps every tile in place.

| Flow: where the space goes, level by level (full screen) | Squares: space you can count |
|---|---|
| ![Flow chart on the whole screen: bands from each folder to what is in it](screenshots/explore-flow.png) | ![Squares: each square is the same amount of space](screenshots/explore-squares.png) |
| **Scatter: top left is large and long untouched** | **Name cloud: the bigger the name, the more space** |
| ![Scatter: size against last change](screenshots/explore-scatter.png) | ![Name cloud of a folder](screenshots/explore-cloud.png) |
| **Timeline: when the data was last changed** | **File sizes: a few huge files or many small ones** |
| ![Timeline: space by year of last change, split by folder](screenshots/explore-timeline.png) | ![File sizes: space by size of file](screenshots/explore-sizes.png) |

Kinds, the twelfth, has the same columns by kind of file - video, pictures, programs and so on.

## Find any file, instantly

![Search: every file and folder on the drive by name, as you type](screenshots/search.png)

The scan already holds the name of every file and folder on the drive, so **Search** (Ctrl+F, from any page)
answers as you type: about 10 ms for a word among 3 million names on a 16-core desktop PC. There is no index to build first or to wait
for, and every folder the scan read is in it - not only the places Windows indexes. Press F5 first to include files
made since the scan.

- **A few words** find names that contain all of them, in any order: `budget 2025`.
- **A pattern** finds a kind of file: `*.mp4`, `IMG_20??*`, `*.iso`.
- **A regular expression** works with the `.*` button on or between slashes, as in `/^IMG_\d{4}\.jpe?g$/`.
  Plain text like `report` matches anywhere in a name. Use `^report$` for the whole name.
  A red warning explains a syntax error. An amber warning means the expression can match empty text.
  For example, `report|` matches every name because the alternative after `|` is empty.
- **Filters**, mixed with words and patterns as you like - written the way the well-known search tools write them:

  | Write | To find |
  |---|---|
  | `size:>1gb`, `size:<500kb`, `size:10mb..50mb`, `size:empty` | by size (1 KB is 1,024 bytes) |
  | `date:today`, `date:7days`, `date:2024`, `date:>2024-06-01`, `date:2023..2024` (`dm:` too) | by last change |
  | `ext:mp4;mkv` | by extension |
  | `video:`, `audio:`, `pic:`, `doc:`, `zip:`, `exe:`, `code:` | by kind |
  | `file:`, `folder:` | only files, only folders |
  | `path:projects`, or a word with a backslash: `downloads\`, `2021\*.mov` | by the folders above |
  | `!draft`, `jpg\|png`, `"two words"` | not, either, as written |

  A filter that cannot be read says what it needs (`size:` needs a size, such as `size:>1gb`). A size or a date is
  one number compared, so `size:>1gb` among 3 million names takes a few milliseconds.
- **What it found is marked** in every name: each word, the letters a pattern pins down, a regular expression's
  match - and each of its `( )` groups in a color of its own, underlined. A long name is shortened at the front
  rather than lose the match at the end.
- **Best match, largest or newest** first - or click any column header to sort all that was found by it; files,
  folders, or both. The best match is the name itself, then a name that starts with it, then one where it starts a
  word (`cat` in `My cat.jpg` before `concatenate.txt`) - for a regular expression too.
- From a result, choose **Open folder**, **Copy path**, or **Show in Explore** to see it among its neighbors.
- Press **Ctrl+C** to copy selected paths, one per line. **Ctrl+Shift+C** quotes each path. Right-click
  and choose **Copy as** for names only or containing folders. Each containing folder appears once.
  You can also right-click a chart item. On **File types**, right-click to copy the extension or its row.
- **Pick several** with Ctrl+click, Shift+click or Ctrl+A, and **right-click** them for everything you can do at once.
- The list footer shows the match count on the left and **Previous** and **Next** on the right when results span multiple pages.
- Select results to reveal **Rename** and **Move** below the list. **All matches** in the footer applies to the full search,
  including results on other pages. **Export current view to CSV…** in that menu saves all matching files and
  folders. **Rename** opens the name preview. **Move** sends the matching files to
  **Copy / Move**, where you choose the destination and review the move. To rename or sort a folder from Explore,
  use its right-click menu.

The same search works on **Largest files**. Check several entries under **Kind** to include files of any selected kind.
Use **Last changed** for recent or older files. For a specific date range, type a filter such as
`date:2024-01..2024-06` in the search field. Active filters appear above the list. The footer shows the match count, total size,
and paging controls when needed. Select individual files or choose **All matches** to rename or move every file
that passes your filters. On a list with several pages, **This page** includes every file on the current page.
Use **×** on a **Filtered by** chip to remove that filter, or **Clear filters** to restore the defaults.
When the chips no longer fit, open the **active filters** menu to see or remove individual filters.
Search, Apps & games, Recover, Changes, Explore, **Add files or folders…** and Permission report show active filters the same way.

## Inspect NTFS permissions

Select a file or folder in Explore and choose **Permissions**, or right-click an item in Search or Largest files
and choose **Inspect NTFS permissions**. The inspector reads the current owner and access rules. Select **Explicit**
or **Inherited** to focus on one source. **Copy SDDL** copies the Windows security descriptor.

Open **Permission report** to review a folder’s immediate contents, all its scanned folders, or its full scanned
branch. You can also select several Search or Largest files results and report on just those items. Selecting a row
shows its owner, inheritance and full rules beside the list. Search by account name or SID. **Filters** includes
owner, allow or deny, specific rights, inheritance and unreadable items. **Export report** saves matching rules to
Excel, CSV, HTML or text. For SID-only reports, turn off **Look up permission account names** in Settings.

![SpaceTide permission report showing a selected folder’s owner, inherited permissions and explicit allow and deny rules](screenshots/permission-report.png)

<a id="rename-many-files"></a>

## Rename files and folders

![Rename: a pattern turns camera names into dated ones - each of its groups in a color of its own in both names, what goes in red and what comes in green](screenshots/rename.png)

**Rename** previews new names for files and folders in batches of any size your PC can handle. Paste copied items from
File Explorer with **Ctrl+V**, drop them on the pane, or use **Add files or folders…**. When a folder is
among them, SpaceTide asks what to add from it: **The folder itself**, **Files inside**, **Folders inside**,
and **Include subfolders** for every depth. The choice applies to all folders being added, unless you give a
folder its own with the arrow beside it, and the dialog shows how many items that is before you add them. A
large folder that Explore or a tool has already scanned shows its count at once, with the time of that scan,
and is read from the disk when you choose **Add**, so the preview holds what is in it now. Files you picked
individually are added with any of these options. Each file appears once. Folder rows change the folder
name and carry their contents with them. Any file or nested folder also queued for renaming keeps its own
preview row. Extension rules apply to file rows. **Previous** and **Next** step through 250 rows by default.
Change **Rename preview** under **Settings → Sizes and lists → Entries per page**. Rules and the Rename action apply
to matching items across every page.

In **Add files or folders…**, drives and protected folders carry a shield. Hover over it to see why.
Ticked, they show **Contents only**: their own names stay, and **Files inside** or **Folders inside** adds
what is in them. **Folders inside** skips protected folders and folders already in the preview. With
**Include subfolders** it also finds eligible folders deeper inside.

- **Start with the list or the rules.** Rename opens with an empty list. Choose **+ Add a rule** or **Presets…**
  below the list to start a sequence. **Guide to rules and variables** shows a worked example, each rule's
  purpose and what you can insert. Long sequences scroll separately so the buttons stay within reach.
- **Follow one name.** Each rule uses the result of the previous step. If you choose a rule before adding files,
  the preview uses a sample name. With files listed, the example follows the first item on the current page that will change.
  Select another file to preview its name. Selection leaves the batch unchanged. If a row says **Select to preview**,
  choose **Preview all names** to read the remaining details and check for conflicts before renaming.
- **Arrange rules.** Select a rule to edit it. The arrows or **Alt+Up** and **Alt+Down** move it one place.
  Hold **Ctrl** while clicking an arrow to move it to the top or bottom. **Duplicate rule** inserts an editable
  copy just below it. Switch a rule off to compare the results without losing its settings. The chevron on
  the bottom row folds the rules away to give the preview more room. The rules still apply.
- **Add a rule.** Replace text (or a regular expression), add text, remove characters, number the files,
  add the date they were last changed, made or - a photo or a film - taken, change the letter case or the extension,
  tidy up (`Copy of`, ` (2)`, dots and underscores), or build a whole new name from parts such as
  `{date modified} {folder} {number}`. **+ Add a rule** lists them
  with what each does. **Options** includes settings such as matching capitals or padding a number.
  Its label shows how many are in use when closed. On a **New name** rule,
  **Insert variable…** adds the chosen field at the cursor or replaces selected text. A variable stands for a
  value that changes with each item. Type spaces, dashes and any words you want to keep between variables.
  Type `{` to see choices with examples. Try `{dat` to compare dates, or `{number:` to pick how many digits
  to use. Pick a suggestion with the mouse or use ↑ and ↓, then Tab or Enter. Esc closes the list.
  The line below the editor explains each one and shows its value for the example. File extensions stay.
  **Presets…** groups editable recipes under **Dates and numbering**, **Photos and videos**, **Music tags**,
  **Name cleanup**, and **Extensions**. Pick one to add its rules after the rules you have already filled in.
  The first new rule opens for editing.
- **Choose a date.** Use **Presets… → Dates and numbering → Date modified and number** for the Windows
  date and a running number. Use **Photos and videos → Date taken and number** for a date recorded inside
  each file. On a scan, the recorded date might be the day someone scanned the photo. Select a row to see
  which date supplied its name. An unavailable date leaves that item unchanged.

  | Variable | Where the value comes from | Example |
  | --- | --- | --- |
  | `{date modified}` or `{date}` | Windows date modified, shown under **Last change** | `2024-07-15` |
  | `{date created}` or `{created}` | Windows date created on this drive, which can change when copying | `2024-07-16` |
  | `{date taken}` or `{taken}` | Photo EXIF original date, then digitization date if needed. Videos use the creation date in the movie header. | `2024-07-12` |
  | `{date taken or modified}` | Prefer the photo or video date. If it's missing, use Windows date modified. Select an item to see which date was used. | `2024-07-15` |
  | `{number}` or `{n}` | Position in list order, padded to fit the last number | `001` |
  | `{folder number:3}` | Number in list order starting at 1 in each folder. The optional `:3` gives at least three digits. | `001` |
  | `{name}` | Name after earlier rules, without its extension | `IMG_1234` |
  | `{original name}` | Name before any rules, without its extension | `IMG_1234` |
  | `{size bytes}` | File size in bytes from the folder listing. Folders have no file size. | `245760` |
  | `{folder}` | Containing folder | `Holiday` |
  | `{file type}` or `{kind}` | File type group | `Images` |
  | `{extension}` or `{ext}` | Extension as extra text without the dot. The file still keeps its extension. | `JPG` |
  | `{camera model}` or `{camera}` | Camera model recorded in the photo | `Canon EOS 5D` |
  | `{artist}`, `{album}`, `{track number}` (also `{track}`) | Artist, album and track number from media tags | `03` for track 3 |
  | `{title}` | Title embedded in a media file, PNG or PDF | `Blue Skies` |

  **Insert variable… → Date, time and number formats** offers ready-made formats. For example,
  `{date taken:yyyy-MM-dd HH.mm.ss} {number:3}` gives a name like `2024-07-12 14.32.07 001.tif`. To add a date
  to the existing name without using a template, choose **+ Add a rule → Date** and pick the source.
- **Save your own rules.** Use **New name** to build a custom template, or configure any rule. Choose
  **Save preset…**, enter a name and save the selected rule or all rules in order, including their switches.
  Find them under **Presets… → My presets**. Individual rules also appear under **+ Add a rule → My rules**.
  You can edit the added copies freely. Save under the same name to replace a preset or use
  **Presets… → Delete preset…** to remove it. Both ask first.
- **If a rule fails**, choose **Fix rule** beside the explanation. Correct it or turn it off. A broken
  pattern pauses the preview for the whole batch. A missing detail such as a track number stops later
  steps for that item only. Select the item to see where the sequence stopped.
- **Reading file details.** Listing files, using Windows dates and numbering the list do not open files.
  When an enabled rule needs a detail inside a file, SpaceTide automatically samples up to eight eligible
  files starting on the current page. Select another file for an example. The status below the list shows how
  many files still need checking. **Rename** stays disabled until **Preview all names** finishes checking
  the remaining files and their proposed names. **Stop preview** keeps the details already
  read. The text below the list identifies the rule and the details it needs. The progress count covers
  files that need opening for this preview. Already checked items, folders and unrelated file types do
  not count toward that total. The full preview checks for name conflicts before you can confirm a rename.
  SpaceTide reads when a photo was taken and with what camera (EXIF, in JPEG, TIFF and the camera raws
  built on TIFF: CR2, NEF, ARW, DNG, ORF, RW2, PEF, SRW, NRW), when a film was recorded (MP4, MOV, M4V, 3GP), a song's
  artist, title, album and track (MP3 with ID3 2 or 1.1, FLAC, Ogg and Opus, M4A), a PDF's or a PNG's title. It is read
  the first time a rule asks for it and kept while the file stays the same.
  Large full previews on local fixed NTFS drives remember photos with no usable tags across launches.
  SpaceTide stores up to 1 MiB of fingerprints in `rename-empty-photos-v1.bin` in its data folder.
  The file contains no names, paths, dates, tags or photo contents. You can delete it with SpaceTide
  closed to force a fresh read. Photos with tags and files that have changed are read again.
  The photo reader checks up to the first 64 KB and accepts dates from 1980 through two days ahead. A
  file only in the cloud (OneDrive and the like) is never opened, as that would download it. A file that does not say
  what a rule asks keeps its name. The list shows the reason, such as “Missing date taken”. HEIC photos and Canon's
  CR3 are not read yet.
- **Change extensions.** **Lowercase** and **Uppercase** change the case of the existing extension. To change
  `.jpeg` and `.jpe` to `.jpg`, choose **Replace extension**, enter `jpeg; jpe` in **From** and `jpg` in **to**.
  Leave **From** blank to apply the new extension to all files. This changes filenames only.
- **Regular expressions.** Turn on `.*` inside the Replace rule's **Find** field. `$1`, `${name}` and `$&` bring
  back what the pattern found. Use `\U$1` for uppercase, `\L` for lowercase, or `\u` and `\l` to change the first letter only (`\u\L$2, \u\L$1` makes `JOHN SMITH`
  `Smith, John`). **Include extension** (under the rule's **Options**) lets the pattern see the whole name, so
  `\.jpe?g$` can become `.jpg`. A `$3` the pattern has no group for is pointed out before anything is renamed, not
  written into every name.
- **Every change, as you type.** The list shows each name and what it becomes - what goes struck out in red, what
  comes marked in green; with a regular expression, each of its groups in a color of its own in the old name and
  again where it lands in the new one - and says of every file that cannot be renamed why not: the name is taken,
  Windows does not allow it, the file is in a protected place.
- **In the order you want.** Numbers follow the list: click a column header to sort it by name, new name, date,
  folder, or by what cannot be renamed.
- **Nothing is overwritten.** A name that is taken gets ` (2)`, or the file is left out - your choice.
  Drive roots, profile folders such as Desktop, Program Files and known installation folders keep their names.
  You can rename ordinary items inside them, including a game’s add-ons. Check that the program can find them
  under their new names. Windows permissions still apply. Windows system files remain protected.
- **Undo.** Open **Settings → History and data → Undo history** to browse past runs with **Previous**
  and **Next**. SpaceTide keeps all runs by default. You can keep the newest 100, 1,000, or 10,000 runs instead.
  Removing an old record ends Undo for that run. Set the number shown on each page in **Settings → Sizes and lists → Entries per page**.
  Undo skips missing, changed or replaced items and items whose original names are now taken. You can retry a
  partial Undo after resolving the remaining conflicts. Restore recycled items from the Recycle Bin. Permanent deletions cannot be undone.

How it is this fast is in [How it works](how-it-works.md#renaming-many-files-fast).

## Copy and move files

**Copy / Move** is under **Tools**. It copies or moves files and folders
to another folder or drive, and checks every copy.

![The Copy / Move page: files and folders listed, where they go, and what happens to a file that is already there](screenshots/copy-move.png)

- **Add files or folders…** opens the same picker as Rename and Delete: tick files and folders in one list, search
  it, and review the **Items to add**. Anything can be picked to copy, a whole drive too. You can also drop files on
  the page, or paste them with **Ctrl+V**. A folder goes with everything in it. In Explore, Search and the other
  lists, right-click what you selected and choose **Add to Copy / Move…**.
- The list is the one Delete has. **Filter listed names** and **Size** narrow it. What they leave is what is copied
  or moved, or select rows to take only those. To take rows off the list, select them and press **Del**, or
  right-click and choose **Remove from list**; **Clear list** empties it. A folder whose size has not been measured
  shows **Unknown**. Choose **Any size** to include those folders.
- **To** is the folder they go into. It is made if it is not there.
- With **Move**, choose **Sort into** to group files by kind, year last changed, or year and month. **Custom**
  accepts a folder pattern such as `{kind}\{date:yyyy}`. Choose **Sort in current folders** to make subfolders
  beside each file, or **Keep folder structure** to recreate the paths below the common parent at the destination.
  Sorting a folder moves its files, including those in subfolders, and leaves the original directories in place.
- For sorted moves and moves sent from results, **Review move…** shows the destinations and files that will stay
  in place. Choose **Skip it** or **Keep both** for name conflicts. For more than 65,536 files, the preview shows
  the first group. Confirming includes every group. Each is checked before it moves.
- **Copy** leaves the originals where they are. **Move** takes them away. Within one drive nothing is copied and it
  is done at once. To another drive, an original is removed only after its copy has been read back from the drive:
  a move that fails or is stopped half-way loses nothing, and every file is whole in one of the two places.
- **If a file is already there**, SpaceTide skips it, replaces it, replaces it if it is older, or keeps both (the
  copy gets a number). With **Skip it**, running the same copy again adds only what is missing. Before anything is
  replaced SpaceTide says how many files and how much, and asks.
- **Verify each copy** reads each copy back from the drive and compares it with the original while the copy runs,
  not in a second pass. A copy that differs is removed and reported. A move always verifies.
- **Stop** ends the run and leaves no half-written file. What could not be copied is listed at the end with the
  reason, and stays in the list to try again.
- Windows, Program Files and folders an installed program needs cannot be moved. They can be copied.

How it is this fast is in [How it works](how-it-works.md#copying-and-moving-fast).

### Copy or move from File Explorer

Turn on **Settings → General → Copy and move in File Explorer**. Right-click one file or folder and
choose **Copy with SpaceTide…** or **Move with SpaceTide…**. On Windows 11, look under **Show more options**.

Choose the destination in the compact window. Review both paths, then select **Copy** or **Move**.
SpaceTide skips files that are already there. Read-back verification starts on for copies and is required
before removing an original on a cross-drive move. You can pause, resume or stop the transfer.

Use **Copy / Move** in the main window for several selections or to decide how to handle existing files.
To remove the two shortcuts, turn off the same setting before moving or deleting a portable copy.

## Recover deleted files

![Recover: deleted files, each one checked before it is called complete](screenshots/recover.png)

**Recover** is for the file that was deleted by mistake. It deletes nothing, and writes nothing to the drive it
looks at. Use **Choose locations** to combine local drives and folders and see their Recycle Bin items.
Use **Look for deleted files** to search for permanently deleted files. A folder selection includes files
whose original path is known. Select a whole drive to also look for files whose names and folders are gone.
Save files recovered from **Permanently deleted** to a drive outside the selection. [See the recovery location picker](screenshots/recover-locations.png).

- **In the Recycle Bin.** Your items from a drive, each put back where it was, exactly as it was - no administrator
  rights needed. Nothing is overwritten: an item whose old name is taken now stays in the bin.
- **Permanently deleted.** A drive's own records still name many deleted files (NTFS, exFAT and FAT, administrator
  rights). The search includes unused records that a normal scan can skip. On a large hard drive it can
  take longer. While reading a large NTFS index, SpaceTide estimates the time left for that step. Hover over
  the progress bar to see the bytes read. Checking the files takes additional time. The list includes original
  names and folders where the records still contain them.
- **Checked before it is called complete.** Each file is read from the drive in full and judged by what it holds,
  not by its name. Kinds that carry check sums of their own - PNG, ZIP (so every .docx, .xlsx and .pptx), FLAC, Ogg
  and Opus, GZIP, Windows programs, fonts, cabinets - have them worked out again over every byte: **complete**.
  Kinds made of parts that must follow one another and add up - JPEG, GIF, TIFF and cameras' raw files, MP3 and
  AAC, MP4 and MOV, Matroska and WebM, Windows Media, MPEG, AVI and WAV, PDF, RAR, 7-Zip and more: **looks complete**
  (no check sum covers all of such a file, so damage in the middle may not show; how often it does was measured
  for each kind, see [How it works](how-it-works.md#finding-and-restoring-deleted-files)). Anything else:
  **cannot be checked** - it can still be restored. Nothing but zeros: **erased**.
- **What is left of a file that is no longer whole.** A file that was partly written over or erased is listed as
  **in part**, with how much of it is there. The lost bytes are gone, and nothing is made up to fill them - but
  the rest can be saved in a form that opens: the entries of a ZIP, .docx or .xlsx that still pass their check
  sums, with a new list of contents; a JPEG down to the damage, and with the camera's restart marks also
  everything after it, each part in its own place, the gap plain gray; the rows of a PNG; the frames of MP3, AAC
  and FLAC, the pages of Ogg, the clusters of a Matroska film; text with a line where a stretch is gone. Other
  kinds are kept as they are. Clusters that are another file's now are never read. (One guess is made, on FAT:
  that a file ran in pieces around another file's clusters - and it is kept only when the file's own check sums
  prove it.)
- **In Windows' restore points.** Where System Protection is on, Windows keeps the drive as it was at certain
  moments. A deleted file that was there when a point was made is read from it whole - also one an SSD has erased
  since, one whose space another file has taken, and one whose record is gone, of which only Windows' record of
  changes still knows the name. The list says which you get: **in a restore point** is the file as it was
  deleted; **as of 24 Nov** is the file as it was on that day, without what was changed in it later. SpaceTide
  makes no restore points and changes none; it reads the ones that are there, and says so when there are none.
- **Search free space.** A file whose record is gone may still lie where it lay. On request, every free cluster
  of the drive is read once. Where a picture, a document, a song, a film or an archive of a known kind begins,
  the file itself says how long it is, and what that gives must pass the same check as any other file before it
  is listed. Clusters that another file uses are skipped, which puts a file together again that lay around one;
  and a file that lay around another deleted file is put together once that one is found. Such files come back
  without the name and folder they had, but named and dated by what they say themselves where they say it - when
  a photo was taken and with what, a song's artist and title, when a film was recorded, a document's title
  ("Found 0412 - 2019-04-03 10.20.30 Canon EOS 5D.jpg"); else "Found 0001.jpg". The search takes as long as reading the free space does
  - the drive is read in long stretches for it - and can be stopped. While it runs you see the drive as a bar,
  with a mark where each file was found, and what was found last.
- **Restored to another drive.** Never the one the files were deleted from - anything written there could land on
  the very file you want back. Each copy is read back. **Only files found complete go into the folder you pick;**
  one that is there in part is written only when you ask for it, into a folder of its own ("Not complete") with a
  note that says what is missing; one that cannot be checked goes into "Cannot be checked"; a file as it was on
  the day of a restore point goes into "As of the restore point", and one found in free space into "Found in free
  space". Of a file that is erased or written over, nothing is left behind. While a file is written you see it as
  a bar: the pieces it lies in on the drive, and the one that is being filled in.

![Restoring: the file as a bar, piece by piece](screenshots/recover-restoring.png)


What it cannot do, said before you count on it:

- **An SSD erases what is deleted**, often within seconds. On the test PC every deleted file sampled on two SSDs
  read as nothing but zeros; on a third, about a third did. Nothing on the drive brings an erased file back - only
  the Recycle Bin, a backup, File History or a restore point made while the file was there do. A hard disk keeps a
  deleted file until its space is used again; USB sticks and memory cards usually do too.
- **A busy drive forgets fast.** Of the files deleted within the last hour on two drives in daily use, only a fifth
  to a third still had their record - the rest had been given to new files, and with the record goes the name.
  Such a file can still be in a restore point, or turn up without its name in the search of free space.
- **Files in very many pieces** lose the list of where they lay when they are deleted. The search of free space
  puts a file together that lay around clusters in use, or around another deleted file it finds - not one whose
  pieces lie around data that is no file any more - and finds nothing of a film that does not say how long it is.
  Sound as WAV or M4A, or a camera's raw file, found there is taken on trust between its beginning and its end.
- **Not all of it has been tried on a real drive yet.** Finding files by a drive's records, rebuilding and
  restoring them has; so has a restore point: on a system drive that had given every record of eighteen deleted
  test files to other files within a minute, all eighteen came back from one, byte for byte. The search of free
  space is tried on made-up drives - and on 1,838 real files laid out as one, a fifth of them in pieces: 1,775 were
  found byte for byte, and 39 of the others were empty archives. On real drives, with eighteen test files whose
  place was known: on a system SSD that had no record left of any of them, 10 of the 13 of a kind the search knows
  came back from free space byte for byte (the other three were no longer there); on a hard disk, 11. The first search of a
  hard disk went through 30 to 42 MB of free space a second: its free space lay in small holes far apart, and
  each was a move of the head. It reads in long stretches since, four of them asked for at once - on an idle hard
  disk that fetched holes half again as fast, on SSDs two and a half times. On the 22 TB disk, each run alone: 10 GB in
  223 s, against 241 s for the first search - reading along the files between the holes, tried too, bought that
  disk nothing. An SSD's free space lies in small holes too, and it gets 32 reads at once: on the test PC's NVMe
  SSD, 10 GB of free space now go through in 2.8 to 2.9 s, where four reads at once took 5.5 to 5.8 s.

So: the sooner, the better - and save nothing new to the drive until you have your file back. The page says which
of this applies to the drive you picked, and "Delete permanently?" says it before you delete. How it works, and
the measurements, are in [How it works](how-it-works.md#finding-and-restoring-deleted-files).

## Drive health

![Drive health: each drive's temperature, wear and connection, what would help it, and its speed](screenshots/drive-health.png)

**Drive health** (under **Tools**) shows every drive in the PC as a card: what kind it is and how it is
connected, and what it reports about itself - read without administrator rights, in a fraction of a second. Choose drives or folders to show the physical drives behind them. **Show all** returns to the whole computer.

- **A verdict, with its reasons.** "Good", "Keep an eye on it" or "Back it up now" - decided only by what the drive
  itself counts as damage or wear: an SSD's spare room and its own warnings, sectors a hard disk had to replace or
  cannot read, a drive that predicts its own failure. A drive that tells Windows nothing (most USB drives and
  memory cards) is said to, never called good.
- **The figures that matter**: temperature (and, on an NVMe SSD, the hours it has spent above its warning and
  critical temperatures), the share of its rated life used, hours on, data written, and its connection - PCIe 4.0
  ×4, SATA 6 Gb/s - with what it could do in a faster slot or port. Every other reading is one click away.
- **What would help**, in plain words, each with the page or Windows tool that does it: cooling for a drive that
  runs hot, room on an SSD that is nearly full (an SSD writes more slowly and wears faster then), a faster slot or
  port, a cable that has had transfer errors, write caching or TRIM switched off, a hard disk that Windows has not
  optimized or that is fragmented, a drive old enough to keep its backup current. **Open Optimize Drives** lets
  you choose a volume in Windows and review its maintenance schedule.
- **Faster rescans** on local NTFS volumes. **All readings** shows whether Windows tracks file changes and the
  journal’s target size. **Enable faster rescans** explains the disk space needed and asks before enabling tracking.
- **A speed test**, the way the well-known disk speed tests do it: large blocks, and small ones 32 at a time and
  one at a time, read and written, with Windows' cache left out - about 15 to 30 seconds, with a test file of its
  own that is removed afterwards. Results are set beside the drive's last test and what its connection can carry.
  (Like any file written, the test file can take the place of deleted files you might still want back: test
  another drive first.)
- **A resting hard disk is left resting**: it is shown with what Windows already knows, and woken only when you ask.

How it reads each kind of drive, the speed test's method, and the measurements are in
[How it works](how-it-works.md#drive-health-and-speed).

## Changes over time

![Changes page: four figures, a chart of every scan, and the folders that changed](screenshots/growth.png)

The figures at the top show changes in drive usage over time. **Day** shows the current scan's calendar date,
from 00:00 to 23:59. The chart draws a dot at each scan's time and needs two scans on that date to draw a line.
The chart range controls which scans you see. **What changed** uses the selected **From** and **To** scans,
including scans outside the chart range. Select **All** to see the full history.

Select **From** or **To**, then click a scan dot.
You can also drag either marker. In **Scan history**, select **From** or **To**, then choose a date. Choose a time
if the day has several scans. The same endpoint stays active until you select the other. To remove a saved scan,
use the delete button beside its time. Below the chart, each change is counted in the folder where it happened.

Open **Action log** in the window footer to see which files SpaceTide changed on this PC. Search for a name or path,
or select **Removed only** to see what was recycled or permanently deleted. For duplicate actions, the entry
also names the copy kept. Removal records begin with this version. Existing move and rename logs are included.

| Color by activity: red was written today | Every drive at a glance |
|---|---|
| ![Treemap colored by how recently files changed](screenshots/activity-treemap.png) | ![Overview with three drives](screenshots/overview.png) |
| **Largest files, filtered by kind and age** | **Choose what to scan** |
| ![Largest files: videos not changed for a year](screenshots/largest-files.png) | ![Drives and folders from any drive, picked or typed](screenshots/choose-what-to-scan.png) |
| **Cleanup: select what goes** | **Light theme** |
| ![Cleanup page with no selection and a Choose folders button for Temp](screenshots/cleanup.png) | ![Explore in the light theme](screenshots/explore-sunburst-light.png) |
| **A Fast scan says so** | **And so does a slow one, with the reason** |
| ![Browse folders during a Fast scan with progress at the bottom](screenshots/scanning.png) | ![Live folder sizes during a standard scan with progress and Cancel at the bottom](screenshots/scanning-slow.png) |

## Settings

Under **General → Display language**, keep **Use Windows display language** or choose a language by its native name.
Restart SpaceTide to apply the change. Unsupported languages fall back to English. This choice affects interface text
only. It leaves file names, search syntax and your regional date and number formats alone. Translations are in preview.

Settings saves each change as you make it. The nine sections are grouped by task.

- **Application** includes General, Appearance and Sizes and lists. In **Sizes and lists**, the example file
  shows how the size and **Last change** columns will look. Choose age, date, local date and time, or include
  seconds. This date setting applies to Explore, Search, Largest files and Rename.
  Under **Entries per page**, each list has its own setting. Enter the default shown under a list's name
  to reset just that list. Smaller pages in Recover still let SpaceTide check files on later pages.
- **Explore results** includes Explore and Charts. Preview folder proportions and highlights, set filters
  or adjust chart shortcuts and palettes.
- **Scans and storage** includes Scanning, Ignore list, Scheduled scans and History and data. Set the scan method,
  priority and refresh behavior. Use **Ignore list** to exclude files and folders from results and file tools.
  **History and data** shows how much space saved results and snapshots use
  when present. Undo history has its own controls.

In the full app, **Scheduled scans** previews three upcoming local times. Choose **Interval** for checks
every 1, 6, 12 or 24 hours from each location’s last scan or check. Or set a daily, weekly or monthly time.
Choose **Selected drives** and tick each drive you want to follow. An empty selection scans nothing.
A disconnected drive is skipped. A different volume on the same letter does not inherit the selection.

Turn on **Keep running in the system tray** to continue checking after closing the window.
**Start in the tray at sign-in** also enables the tray and starts SpaceTide with standard permissions
when you sign in to Windows. While SpaceTide is closed or the PC is asleep, scans wait. A missed check
runs once when the app can run again. Choose **Scan history** here to see scheduled runs, including
unchanged checks and failures. The general **Scan history** lists all scans.

Enable **Record every scan** to compare folder sizes in **Changes**. Equal measurements stay level.
A brief highlight follows the line without changing the readings. Use the **Scheduled scans** shortcut
on Changes or in the tray to adjust the schedule.

![Scheduled scans and the next three local times](screenshots/schedule.png)

With the tray enabled, **General → Background work → Low space warning** lets you set a threshold of 5%, 10%
(the default), 15% or 20% free. A warning repeats only after space recovers and drops below the threshold
again. **Disk space alerts** can also warn about growth between checks.

Choose **Appearance → Classic** for white lists, thin borders, blue highlights and square corners.
**Classic dark** uses charcoal panes and the same compact layout. Both use muted colors for folder levels.
The tighter spacing fits more rows at the same text size. Switching back restores your previous palette and
spacing. To use the same spacing and square corners with another theme, turn on **Classic layout** under
**Size and layout**. **Interface size** and **Zoom** scale the entire interface in either layout.

Under **Motion and status**, **Task animation** controls the small task icons. **Progress bars** has
separate choices for a sweep, blocks, a moving chomper or a static bar. **Automatic** uses a sweep unless
the task animation is set to **Still**. The moving icon follows the fill when the total is known. It travels
back and forth while SpaceTide is discovering the work. Time remaining appears once there is enough progress
to estimate it and resets when the task pauses or starts a new phase.

To find a setting, type in the search box at the top of the page, or press Ctrl+F. The search looks through every
section at once: each setting's name, description and choices, its card and section, and other words for it, so
"night mode" finds **Light or dark**. Capitals and accents don't matter, and British spellings work. The words
are marked where they were found, and the list of sections says how many settings each one has. When nothing
matches, settings a letter or two off are shown instead. Press Enter to go to the first setting found.

**General → Restore defaults** puts every preference back as it was at first. Saved locations, results, history,
recent searches and chart presets are kept.

## Safety

- Nothing is deleted without a confirmation that shows exactly what, and how much.
- In Explore, **Delete…** and Delete open the Recycle Bin confirmation. **Delete permanently…** in the item menu
  and Shift+Delete open a separate confirmation for permanent removal.
- Cleanup permanently deletes eligible files in the locations listed in its confirmation. Temp can contain exports
  and unfinished work. Files qualify when both their creation and last change were at least 24 hours ago, even if
  you still need them. Windows can prevent deletion of a locked file. For the big Windows items Cleanup opens
  Windows' own tools.
- SpaceTide protects Windows, Program Files and profile folders such as Documents, Desktop and Pictures. It also
  protects folders that contain those locations. Items inside the Windows folder are protected too. Elsewhere,
  eligibility is checked for each item. In Explore and when adding items to Delete, a blue shield on the item's icon
  means SpaceTide blocks deletion. When adding items to Rename, it marks folders SpaceTide won't rename. Hover
  anywhere on the icon to see why.
- Shortcuts to other folders (junctions and symbolic links) are never followed.
- A Linux distro (WSL) is only looked at: nothing inside one is deleted, renamed or moved from here, its disk file on
  the Windows drive cannot be deleted from the app - nor a folder that file is in, nor the disk Docker keeps its
  images on - and no check, schedule or start of the app ever starts a distro.
- The duplicate finder always keeps one copy, and compares every copy byte for byte right before it acts -
  opened the normal way, even when the search read the files straight from the drive.
- Recover only reads the drive it looks at. Restored files are written to another drive, under names that are free;
  putting an item back from the Recycle Bin never overwrites what is there now.
- Before a permanent delete on an SSD, the confirmation says that a recovery program may not bring the file back.
- Opening Drive health reads the drives. Creating a change journal requires confirmation and administrator rights.
  The speed test writes one test file, which Windows removes when the test ends.

## Command line

```
SpaceTide.exe D:\                       open the app and scan a folder or drive
SpaceTide.exe --largest C:\ --top 20    list the 20 largest files below a folder
SpaceTide.exe --find "*.mp4 size:>1gb" D:\           what Search finds, as a table (--csv found.csv: all of it, as a file)
SpaceTide.exe --export folders.csv D:\                every folder with its sizes, as a CSV file (--files: every file)
SpaceTide.exe --drives                  every drive's health, temperature and connection, and what would help it
SpaceTide.exe --speed-test D:           how fast a drive reads and writes (a test file of its own, removed after)
```

`--find` and `--export` scan first, the same way the window does, then answer from that scan. Command-line
CSV reports use UTF-8 and give sizes in bytes. `--largest` gives the same answer as
`Get-ChildItem C:\ -Recurse -File | Sort-Object Length -Descending`, many
times faster (3 seconds instead of 75 on `C:\Windows`). Add `--on-disk` to rank by space actually used, or
`--skip-hidden` to leave out hidden files. Pipe the output (`| more`) so the prompt waits for it.
