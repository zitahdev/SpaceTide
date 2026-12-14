# Check the exact files that will be handed to users. Return names and SHA-256 values for the site.
param(
    [Parameter(Mandatory)] [string] $Directory,
    [Parameter(Mandatory)] [ValidatePattern('^\d+\.\d+\.\d+(?:\.\d+)?$')] [string] $Version,
    [string] $ExpectedPublisher = 'Zitah LLC',
    [switch] $AllowUnsignedPreview
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$setup = Get-Item -LiteralPath (Join-Path $Directory "SpaceTide-$Version-setup.exe")
$zip = Get-Item -LiteralPath (Join-Path $Directory "SpaceTide-$Version-portable.zip")
$exe = Get-Item -LiteralPath (Join-Path $Directory 'SpaceTide.exe')
foreach ($file in $exe, $setup) {
    # Inno Setup pads its VERSIONINFO strings with spaces.
    $product = ([string] $file.VersionInfo.ProductName).TrimEnd(' ')
    $productVersion = ([string] $file.VersionInfo.ProductVersion).TrimEnd(' ')
    if ($product -cne 'SpaceTide' -or $productVersion -cne $Version) {
        throw "Unexpected product or version in $($file.Name)."
    }
    $sig = Get-AuthenticodeSignature -LiteralPath $file.FullName
    if ($AllowUnsignedPreview -and $sig.Status -eq 'NotSigned') { continue }
    if ($sig.Status -ne 'Valid' -or -not $sig.TimeStamperCertificate -or
        $sig.SignerCertificate.GetNameInfo('SimpleName', $false) -cne $ExpectedPublisher) {
        throw "$($file.Name) requires a valid, timestamped signature from $ExpectedPublisher (status $($sig.Status))."
    }
}
$appHash = (Get-FileHash -LiteralPath $exe.FullName -Algorithm SHA256).Hash
$archive = [IO.Compression.ZipFile]::OpenRead($zip.FullName)
try {
    $expected = 'SpaceTide.exe', 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt', 'README.txt', 'portable.txt'
    if ($archive.Entries.Count -ne $expected.Count) { throw 'Unexpected portable ZIP contents.' }
    foreach ($name in $expected) {
        if (-not $archive.GetEntry($name)) { throw "Missing $name in the portable ZIP." }
    }
    $stream = $archive.GetEntry('SpaceTide.exe').Open()
    try { $inside = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
    if ($inside -ne $appHash) { throw 'The portable ZIP contains a different executable.' }
} finally { $archive.Dispose() }
foreach ($file in $setup, $zip, $exe) {
    [pscustomobject]@{ Name = $file.Name; Path = $file.FullName; Bytes = $file.Length
        Hash = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
}
