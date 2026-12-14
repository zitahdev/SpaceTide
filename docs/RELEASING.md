# SpaceTide Windows releases

## Code signing policy

Zitah LLC builds, signs and publishes SpaceTide's Windows downloads: the full app, its installer and portable ZIP,
and the free demo. The official downloads come from [spacetide.app](https://www.spacetide.app/#get). Every
executable, including the copy inside the portable ZIP, carries a valid, timestamped signature from Zitah LLC before
it is published. Copies you build yourself from this source are unsigned.

Zitah LLC maintains SpaceTide through [zitahdev](https://github.com/zitahdev). The maintainer reviews outside
changes, reviews the source revision of each release and approves its signing. Ordinary CI builds the app and runs
the fixtures; it publishes no binaries. [Privacy policy](https://www.spacetide.app/privacy)

`scripts/check-release.ps1` checks the finished files before they are published: the product name and version, a
valid timestamped signature from Zitah LLC on the app and the installer, and the portable ZIP's contents. It prints
the SHA-256 of each download for the site.

## Verify a download

Check the installer and the app extracted from the portable ZIP. Both must show `Valid`, Zitah LLC as the signer and
a timestamp.

```powershell
Get-AuthenticodeSignature .\SpaceTide-*-setup.exe, .\SpaceTide.exe |
    Select-Object Path, Status, SignerCertificate, TimeStamperCertificate
```

Compare each download with the SHA-256 the site shows beside it, using `Get-FileHash <download> -Algorithm SHA256`.

## Reporting false positives

- Submit a Defender false positive through the [Microsoft file submission portal](https://www.microsoft.com/wdsi/filesubmission). For a site listing, use the [Google Search Console Security Issues report](https://support.google.com/webmasters/answer/9044101) to request review.
