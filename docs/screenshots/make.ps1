<#
.SYNOPSIS
    Makes the pictures of the README and the website again, all of them, from the developer copy
    (.\build.ps1 -Tests builds it). Run it after a change that shows on screen:

        .\docs\screenshots\make.ps1            # every picture
        .\docs\screenshots\make.ps1 search     # only the ones named

    The pictures show a made-up drive, made-up drives on Overview and made-up photos on the Rename page - nothing
    of this PC. Cleanup shows the made-up drive's Temp and cache folders.
    Settings and history are read from and written to a scratch folder that is removed afterwards, never the real
    ones. The Rename page lists real files, so a few empty ones are made in that scratch folder and shown under a
    drive letter of their own (subst), which is taken away again.
#>
param([string[]] $Only)
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$root = Split-Path (Split-Path $here -Parent) -Parent
$exe = Join-Path $root 'src\Spacetide\bin\Tests\SpaceTide.exe'
if (-not (Test-Path $exe)) { throw "The developer copy is not built: run .\build.ps1 -Tests first ($exe)." }

$scratch = Join-Path ([IO.Path]::GetTempPath()) ('spacetide-pictures-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Force $scratch | Out-Null
$env:SPACETIDE_DATA = Join-Path $scratch 'data'
$letter = $null

function Run([string[]] $arguments) {
    $p = Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw "SpaceTide $($arguments -join ' ') ended with $($p.ExitCode)" }
}

# 1500 x 882 in the app's own units: 1875 x 1102 pixels on a screen set to 125%, the size the pages reference
function Shot([string] $name, [string[]] $more) {
    if ($Only -and $Only -notcontains $name) { return }
    $file = Join-Path $here "$name.png"
    Run (@('--render', "`"$file`"", '--demo', '--size', '1500x882', '--no-elevate') + $more)
    if (-not (Test-Path $file)) { throw "$name.png was not made" }
    Write-Host "  $name.png"
}

try {
    # the made-up drive's history, for the Changes page: eight weeks of scans, and a cleanup just before the last one
    Run @('--demo-history', 'demo', '--drop', '60', '--out', "`"$(Join-Path $scratch 'history.txt')`"", '--no-elevate')

    Shot 'explore-default'        @('--view', 'explore')
    Shot 'explore-sunburst'       @('--view', 'explore', '--chart', 'sunburst', '--chart-beside')
    Shot 'explore-sunburst-light' @('--view', 'explore', '--theme', 'light', '--chart', 'sunburst', '--chart-beside')
    Shot 'explore-charts'         @('--view', 'explore', '--chart', 'sunburst', '--chart-beside', '--add-charts', 'treemap,foldermap')
    Shot 'explore-treemap'        @('--view', 'explore', '--treemap', '--folder', '"C:\Users\Alex"', '--select', '"C:\Users\Alex\Videos"')
    Shot 'explore-treemap-light'  @('--view', 'explore', '--treemap', '--theme', 'light', '--chart-beside', '--folder', '"C:\Users\Alex"', '--select', '"C:\Users\Alex\Videos"')
    Shot 'explore-pie'            @('--view', 'explore', '--chart', 'pie')
    Shot 'explore-pie3d'          @('--view', 'explore', '--chart', 'Pie3D', '--enlarge')
    Shot 'schedule'               @('--view', 'settings', '--section', 'schedule', '--schedule', '"every 6"', '--schedule-drives', 'CD')
    Shot 'explore-classic'        @('--view', 'explore', '--theme', 'classicdark', '--action', 'classic-treemap')
    Shot 'appearance'             @('--view', 'settings', '--theme', 'classic', '--section', 'appearance')
    Shot 'explore-folder-map'     @('--view', 'explore', '--chart', 'foldermap')
    Shot 'explore-icicle'         @('--view', 'explore', '--chart', 'icicle')
    Shot 'explore-bars'           @('--view', 'explore', '--chart', 'bars')
    # the charts from the "more charts" menu; two of them as they fill the window and the screen
    Shot 'explore-bubbles'        @('--view', 'explore', '--chart', 'bubbles', '--enlarge')
    Shot 'explore-flow'           @('--view', 'explore', '--chart', 'flow', '--fullscreen', '--folder', '"C:\Users\Alex"', '--delay', '4500')
    Shot 'explore-squares'        @('--view', 'explore', '--chart', 'squares')
    Shot 'explore-scatter'        @('--view', 'explore', '--chart', 'scatter')
    Shot 'explore-cloud'          @('--view', 'explore', '--chart', 'cloud', '--folder', '"C:\Users\Alex"')
    Shot 'explore-timeline'       @('--view', 'explore', '--chart', 'timeline')
    Shot 'explore-sizes'          @('--view', 'explore', '--chart', 'sizes')
    Shot 'explore-kinds'          @('--view', 'explore', '--chart', 'kinds')
    Shot 'activity-treemap'       @('--view', 'explore', '--treemap', '--color', 'age')
    Shot 'overview'               @('--view', 'home', '--fake-drives')
    Shot 'overview-light'         @('--view', 'home', '--fake-drives', '--theme', 'light')
    Shot 'choose-what-to-scan'    @('--view', 'home', '--fake-drives', '--dialog', 'set')
    Shot 'search'                 @('--view', 'search', '--action', '"*.mp4"')
    Shot 'permission-report'      @('--dialog', 'permissions')
    Shot 'delete-files'           @('--view', 'delete', '--action', 'preview')
    Shot 'copy-move'              @('--view', 'copy', '--action', 'preview')
    Shot 'largest-files'          @('--view', 'files', '--action', 'video+old')
    Shot 'file-types'             @('--view', 'types')
    Shot 'growth'                 @('--view', 'changes', '--action', 'oldest')
    Shot 'growth-light'           @('--view', 'changes', '--action', 'oldest', '--theme', 'light')
    Shot 'cleanup'                @('--view', 'clean')
    Shot 'scanning'               @('--view', 'explore', '--treemap', '--dialog', 'scan')
    Shot 'scanning-slow'          @('--view', 'explore', '--chart', 'sunburst', '--chart-beside', '--dialog', 'scan-slow')
    # Recover lists made-up deleted files: on a hard disk, most of them complete; on an SSD, nearly all erased
    Shot 'recover'                @('--view', 'recover', '--action', 'demo')
    Shot 'recover-locations'      @('--view', 'recover', '--action', 'demo', '--fake-drives', '--dialog', 'set', '--dialog-target', 'C:\|D:\')
    Shot 'recover-ssd'            @('--view', 'recover', '--action', 'ssd')
    # ... and the card that shows while a file is written: the pieces it lies in, and the one being filled
    Shot 'recover-restoring'      @('--view', 'recover', '--action', 'restoring')
    Shot 'recover-searching'      @('--view', 'recover', '--action', 'searching')
    # Drive health: the made-up PC's three drives - an NVMe SSD, a hard disk, a USB drive - and their speed tests
    Shot 'drive-health'           @('--view', 'drives')
    # ... the hard disk's card, a test halfway, and every reading of the SSD (for the website)
    Shot 'drive-health-disk'      @('--view', 'drives', '--locations', 'D:\', '--scroll', '"WDC WD20EZAZ-00GGJB0"')
    Shot 'drive-health-testing'   @('--view', 'drives', '--action', 'testing')
    Shot 'drive-health-readings'  @('--view', 'drives', '--folds-open', '--scroll', '"Fewer readings"')

    # the Rename page: holiday photos as a camera names them, under a drive letter of their own
    if (-not $Only -or $Only -contains 'rename') {
        $photos = Join-Path $scratch 'photos\Lisbon 2024'
        New-Item -ItemType Directory -Force $photos | Out-Null
        $taken = Get-Date '2024-07-15 09:12:00'
        foreach ($n in 1407, 1421, 1428, 1435, 1442, 1449, 1456, 1463, 1470, 1477, 1484, 1491, 1498, 1505, 1512, 1519, 1526, 1533, 1540, 1547, 1554, 1561, 1568) {
            $f = Join-Path $photos "IMG_20240715_$n.JPG"
            [IO.File]::WriteAllBytes($f, (New-Object byte[] (2400 + $n)))
            (Get-Item $f).LastWriteTime = $taken.AddMinutes($n - 1400)
        }
        foreach ($other in 'Copy of notes.txt', 'holiday_plan.v2.docx', 'tickets.pdf') { [IO.File]::WriteAllBytes((Join-Path $photos $other), (New-Object byte[] 900)) }
        $letter = [char[]]'RSTUVWXYZ' | Where-Object { -not (Test-Path "$($_):\") } | Select-Object -First 1
        if (-not $letter) { throw 'No free drive letter for the Rename picture.' }
        subst "$($letter):" (Join-Path $scratch 'photos') | Out-Null
        Shot 'rename' @('--view', 'rename', '--action', ('"' + "$($letter):\Lisbon 2024" + '|replace:/^IMG_(\d{4})(\d\d)(\d\d)_/=$1-$2-$3 Lisbon |ext' + '"'))
    }
}
finally {
    if ($letter) { subst "$($letter):" /d | Out-Null }
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
    if ((Test-Path -LiteralPath $scratch) -and (Split-Path (Resolve-Path -LiteralPath $scratch).Path -Parent) -eq $tempRoot -and
        (Split-Path $scratch -Leaf) -match '^spacetide-pictures-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
Write-Host "Pictures are in $here."
