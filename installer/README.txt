SpaceTide, portable
===================

SpaceTide shows what is filling your disk and helps you clear it: a fast disk space analyzer and cleanup tool
for Windows 7 SP1 to Windows 11.

Website: https://www.spacetide.app


How to run it
-------------
Start SpaceTide.exe. There is nothing to install: it runs on the .NET Framework 4.8 that Windows 10 and 11 have.
It asks for administrator rights at start, for Fast scan. Say No and everything else still works, more slowly.

Keep the files of this folder together. You can move the whole folder, or put it on a USB stick.


Where it keeps its settings and data
------------------------------------
Because portable.txt is beside SpaceTide.exe, SpaceTide keeps its settings, saved scans and history in a Data
folder beside it, made the first time it starts. If that folder cannot be made (a read-only drive, for example),
it uses the normal location instead: %LOCALAPPDATA%\SpaceTide. Delete portable.txt to always use the normal
location.


Check the download
------------------
The page you downloaded the zip from shows its SHA-256. In PowerShell, run:

    Get-FileHash $HOME\Downloads\SpaceTide-*-portable.zip

It must print the same SHA-256 (in capital letters).


License
-------
SpaceTide uses the Functional Source License (FSL-1.1-MIT) in LICENSE.txt. You may use it at home or at work,
but not sell it or offer it in a competing commercial product. Each release becomes MIT-licensed two years after
it comes out. The icon and xxHash notices are in THIRD-PARTY-NOTICES.txt.
