<#
.SYNOPSIS
    Builds SpaceTide.  Requires Visual Studio 2019/2022 or the free "Build Tools for Visual Studio"
    (MSBuild + C# compiler).  The .NET Framework 4.8 Developer Pack is optional.

.EXAMPLE
    .\build.ps1                 # Release build -> src\Spacetide\bin\Release\SpaceTide.exe
    .\build.ps1 -Configuration Debug
    .\build.ps1 -Tests          # also builds src\Spacetide\bin\Tests\SpaceTide.exe, the developer copy: the same
                                # program plus the tests (--fixtures), the checks and benchmarks (--selftest,
                                # --verify-*, --bench*) and the screenshot and timing modes (--render-all,
                                # --scan-test, --tray-test), which the app leaves out to stay small
    .\build.ps1 -Package        # also builds local packages for release verification (dist is never committed):
                                # dist\SpaceTide-<version>-setup.exe, the installer (needs Inno Setup 6), and
                                # dist\SpaceTide-<version>-portable.zip, the portable copy, which is also unzipped
                                # in dist\SpaceTide-<version>\, ready to run. Older packages in dist are removed
                                # first, so what is there is always this build; dist\BUILD.txt says when and from what.
#>
param(
    [ValidateSet('Release', 'Debug')] [string] $Configuration = 'Release',
    [switch] $Package,
    [switch] $Tests,
    [string] $SignedExecutable
)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$project = Join-Path $root 'src\Spacetide\Spacetide.csproj'

function Find-MSBuild {
    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    if (Test-Path $vswhere) {
        $path = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
        if ($path) { return $path }
    }
    $cmd = Get-Command msbuild.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw 'MSBuild was not found. Install "Build Tools for Visual Studio" (free) from https://visualstudio.microsoft.com/downloads/'
}

# Inno Setup 6's compiler, which makes the installer: where its own uninstall entry says it is (it installs for one
# user or for all), else on the PATH.
function Find-InnoCompiler {
    foreach ($key in 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
                     'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1',
                     'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\Inno Setup 6_is1') {
        $dir = (Get-ItemProperty $key -ErrorAction SilentlyContinue).InstallLocation
        if ($dir -and (Test-Path (Join-Path $dir 'ISCC.exe'))) { return Join-Path $dir 'ISCC.exe' }
    }
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw 'Inno Setup 6 was not found, and -Package needs it for the installer. Install it (free): winget install --id JRSoftware.InnoSetup -e'
}

# a text file for people on Windows: with Windows' line ends, whatever the checkout has
function Copy-Text([string] $from, [string] $to) {
    $text = [IO.File]::ReadAllText($from) -replace "`r?`n", "`r`n"
    [IO.File]::WriteAllText($to, $text, (New-Object Text.UTF8Encoding $false))
}

if ($SignedExecutable -and -not $Package) { throw '-SignedExecutable requires -Package.' }
$iscc = if ($Package) { Find-InnoCompiler }    # before anything is built or removed
$msbuild = Find-MSBuild
Write-Host "Using $msbuild"
& $msbuild $project /nologo /m /v:minimal /p:Configuration=$Configuration /p:Platform=AnyCPU /restore:false
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }

$exe = Join-Path $root "src\Spacetide\bin\$Configuration\SpaceTide.exe"
Write-Host "Built $exe"

if ($Tests) {
    & $msbuild $project /nologo /m /v:minimal /p:Configuration=$Configuration /p:Platform=AnyCPU /restore:false `
        '/p:Tests=true' '/p:OutputPath=bin\Tests\' '/p:IntermediateOutputPath=obj\Tests\'
    if ($LASTEXITCODE -ne 0) { throw "Test build failed ($LASTEXITCODE)" }
    Write-Host "Built $(Join-Path $root 'src\Spacetide\bin\Tests\SpaceTide.exe') (the developer copy: --help lists its tests and checks)"
}

if ($Package) {
    # dist holds what is handed out for a version, all made together from the same build - so none can be newer
    # than another:
    #   SpaceTide-<version>-setup.exe      the installer (installer\Spacetide.iss)
    #   SpaceTide-<version>-portable.zip   the portable copy: the program, its licenses, README.txt and portable.txt,
    #                                      which makes it keep its settings and scans in a Data folder beside it
    #   SpaceTide-<version>\               the same files, ready to run
    # plus SHA256SUMS.txt with the check sums of the installer and the zip.
    $version = (Get-Item $exe).VersionInfo.ProductVersion
    if ($SignedExecutable) {
        $signed = Get-Item -LiteralPath $SignedExecutable
        if ($signed.Name -ne 'SpaceTide.exe' -or $signed.VersionInfo.ProductName -cne 'SpaceTide' -or
            $signed.VersionInfo.ProductVersion -cne $version) { throw 'Signed app does not match this release.' }
        $signature = Get-AuthenticodeSignature -LiteralPath $signed.FullName
        if ($signature.Status -ne 'Valid' -or -not $signature.TimeStamperCertificate) {
            throw 'Packaging the signed release requires a valid, timestamped app signature.'
        }
        $exe = $signed.FullName
    }
    $dist = Join-Path $root 'dist'
    $folder = Join-Path $dist "SpaceTide-$version"
    $zip = Join-Path $dist "SpaceTide-$version-portable.zip"
    $setup = Join-Path $dist "SpaceTide-$version-setup.exe"
    # only one build in dist: the packages of earlier builds (also under the app's old name) go first
    New-Item -ItemType Directory -Force $dist | Out-Null
    Get-ChildItem $dist -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -like 'SpaceTide-*' -or $_.Name -like 'SystemCleaner-*' -or $_.Name -in 'SHA256SUMS.txt', 'BUILD.txt' } |
        ForEach-Object {
            try { Remove-Item $_.FullName -Recurse -Force -ErrorAction Stop }
            catch { throw "Could not remove $($_.FullName). Close SpaceTide if it is running from there, then run this again." }
        }
    New-Item -ItemType Directory -Force $folder | Out-Null
    try { Copy-Item $exe $folder -Force -ErrorAction Stop }
    catch { throw "Could not replace $folder\SpaceTide.exe. Close SpaceTide if it is running from there, then run this again." }
    Copy-Text (Join-Path $root 'LICENSE.md') (Join-Path $folder 'LICENSE.txt')
    Copy-Text (Join-Path $root 'THIRD-PARTY-NOTICES.txt') (Join-Path $folder 'THIRD-PARTY-NOTICES.txt')
    Copy-Text (Join-Path $root 'installer\README.txt') (Join-Path $folder 'README.txt')
    Copy-Text (Join-Path $root 'installer\portable.txt') (Join-Path $folder 'portable.txt')
    $files = 'SpaceTide.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt', 'README.txt', 'portable.txt' | ForEach-Object { Join-Path $folder $_ }
    Compress-Archive -Path $files -DestinationPath $zip
    & $iscc /Q "/DSourceExe=$exe" "/DAppVersion=$version" "/DOutputDir=$dist" "/DOutputName=$([IO.Path]::GetFileNameWithoutExtension($setup))" (Join-Path $root 'installer\Spacetide.iss')
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $setup)) { throw "The installer was not made (Inno Setup said $LASTEXITCODE)." }
    $sums = foreach ($f in $setup, $zip) { "$((Get-FileHash $f -Algorithm SHA256).Hash)  $(Split-Path $f -Leaf)" }
    $sums | Set-Content (Join-Path $dist 'SHA256SUMS.txt')
    $commit = try { (git -C $root rev-parse --short HEAD 2>$null) } catch { $null }
    $dirty = try { if (git -C $root status --porcelain --untracked-files=no 2>$null) { ' plus uncommitted changes' } else { '' } } catch { '' }
    "SpaceTide $version, built $(Get-Date -Format 'yyyy-MM-dd HH:mm') from commit $(if ($commit) { $commit } else { 'unknown' })$dirty" |
        Set-Content (Join-Path $dist 'BUILD.txt')
    Write-Host "Packaged $setup (the installer), $zip (portable) and $folder (the same, ready to run)"
    $sums | ForEach-Object { Write-Host "SHA-256 $_" }
}
