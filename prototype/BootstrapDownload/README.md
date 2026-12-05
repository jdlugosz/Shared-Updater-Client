<!-- Shared Updater Client (Bootstrap prototype) - prototype/BootstrapDownload/README.md
     <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt. -->

# PowerShell bootstrap download prototype

`BootstrapDownload.exe` runs the sibling `Download.ps1` using the Windows PowerShell 5.1 that ships with Windows. It waits for the download and reports its outcome through the process exit code.

| Code | Outcome |
| --- | --- |
| `0` | Download saved successfully |
| `1` | Other failure, such as invalid arguments, HTTP failure, timeout, digest mismatch, or destination conflict |
| `2` | Windows reported a policy block starting PowerShell, or PowerShell rejected or restricted the script |

Use `BootstrapDownload.exe [--restricted] <https-url> <destination> [sha256]`. The destination must be a new file in an existing directory that supports Windows Internet zone metadata. The downloader uses HTTPS, caps the transfer at 256 MiB, and saves the complete file with its Windows Internet zone marker. When a SHA-256 is supplied, a mismatch prevents the file from being published at the destination. The prototype ends at download completion.

The unsigned prototype uses `RemoteSigned` for its child process. Group Policy takes precedence. `--restricted` instead selects `Restricted` for that process to exercise the script-blocked return code. A Windows GUI caller should pass `CREATE_NO_WINDOW` when launching the console probe.

## Build and test

Run `Build.ps1` from this directory or supply its full path. It uses Visual Studio C++ Build Tools to build a native x64 executable and copies `Download.ps1` beside it under `bin`.

Copy `bin\BootstrapDownload.exe` and `bin\Download.ps1` to the same local folder on the Windows 10 VM. Use a direct file copy so the unsigned prototype can run under `RemoteSigned`. From a PowerShell prompt in that folder, use the published Launcher ZIP as a test fixture.

```powershell
$url = 'https://updates.dlugosz.enterprises/downloads/launcher/1.1.0.20/Launcher-R1.1.0.20-windows-x64.zip'
$sha = '6f3cc5a21998643f5e4ab68ba864ed01ff7d6a942d69b65cdbcb81e617e54b72'
$output = Join-Path $env:TEMP ("bootstrap-test-$([Guid]::NewGuid().ToString('N')).zip")

.\BootstrapDownload.exe --restricted $url $output $sha
$LASTEXITCODE  # Expected 2

.\BootstrapDownload.exe $url $output $sha
$LASTEXITCODE  # Expected 0 when script execution is allowed
Get-FileHash -LiteralPath $output -Algorithm SHA256
```
