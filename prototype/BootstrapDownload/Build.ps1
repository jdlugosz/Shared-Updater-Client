# Shared Updater Client (Bootstrap prototype) - prototype/BootstrapDownload/Build.ps1
# <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

$ErrorActionPreference = 'Stop'
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$install = & $vswhere -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if ($LASTEXITCODE -ne 0 -or !$install) {
    throw 'Visual Studio Build Tools with the x64 C++ workload are required.'
}

$vcvars = Join-Path $install 'VC\Auxiliary\Build\vcvars64.bat'
$compilerCommand = 'call "{0}" && cl /nologo /W4 /WX /O2 /EHsc /MT /std:c++17 /Fobin\BootstrapDownload.obj /Febin\BootstrapDownload.exe BootstrapDownload.cpp' -f $vcvars

Push-Location -LiteralPath $PSScriptRoot
try {
    New-Item -ItemType Directory -Path 'bin' -Force | Out-Null
    & $env:ComSpec /d /c $compilerCommand
    if ($LASTEXITCODE -ne 0) {
        throw "BootstrapDownload build failed (exit code $LASTEXITCODE)."
    }
    Copy-Item -LiteralPath 'Download.ps1' -Destination 'bin\Download.ps1'
}
finally {
    Pop-Location
}
