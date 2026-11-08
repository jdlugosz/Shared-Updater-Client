param(
    [ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')]
    [string] $Version = '1.0.4',
    [string] $DotNet = 'dotnet',
    [string] $Wix = 'wix',
    [string] $NetfxExtension = 'WixToolset.Netfx.wixext',
    [string] $BalExtension = 'WixToolset.Bal.wixext',
    [string] $NuGetConfig,
    [switch] $AcceptWixEula,
    [string] $BaFunctionsInclude = "$PSScriptRoot\..\.local\installer\wixtoolset.wixstandardbootstrapperapplicationfunctionapi-7.0.1\lib\native\include",
    [string] $BootstrapperInclude = "$PSScriptRoot\..\.local\installer\wixtoolset.bootstrapperapplicationapi-7.0.1\build\native\include"
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$BaFunctionsInclude = (Resolve-Path -LiteralPath $BaFunctionsInclude).Path
$BootstrapperInclude = (Resolve-Path -LiteralPath $BootstrapperInclude).Path

function Invoke-BuildTool {
    param([string] $Tool, [string[]] $Arguments)

    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Tool failed with exit code $LASTEXITCODE."
    }
}

Push-Location -LiteralPath $PSScriptRoot
try {
    $wixVersion = Invoke-BuildTool $Wix @('--version')
    if ($wixVersion -notmatch '^7\.0\.1(\+|$)') {
        throw 'Use WiX 7.0.1 with the matching Netfx and Bal extensions.'
    }

    $project = Join-Path (Split-Path $PSScriptRoot) 'src\Updater\Updater.csproj'
    $publishDir = Join-Path $PSScriptRoot "obj\$Version\publish"
    $outputDir = Join-Path $PSScriptRoot "bin\$Version"
    $nativeDir = "obj\$Version"
    New-Item -ItemType Directory -Force -Path $outputDir, $nativeDir | Out-Null

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vcvars = Invoke-BuildTool $vswhere @('-latest', '-products', '*', '-requires',
        'Microsoft.VisualStudio.Component.VC.Tools.x86.x64', '-find', 'VC\Auxiliary\Build\vcvars64.bat')
    if (!$vcvars) {
        throw 'Visual Studio C++ Build Tools with x64 support are required.'
    }
    $identityDll = Join-Path $nativeDir 'GenerateInstallationId.dll'
    $compile = 'call "{0}" && cl /nologo /W4 /WX /O2 /MT /LD /std:c++17 /Fo{1}\GenerateInstallationId.obj /Fe{2} GenerateInstallationId.cpp bcrypt.lib msi.lib' -f
        $vcvars, $nativeDir, $identityDll
    Invoke-BuildTool $env:ComSpec @('/d', '/c', $compile)
    $scopeDll = Join-Path $nativeDir 'DetectSetupScope.dll'
    $compile = 'call "{0}" && cl /nologo /W4 /WX /O2 /MT /LD /std:c++17 /I"{1}" /I"{2}" /Fo{3}\DetectSetupScope.obj /Fe{4} DetectSetupScope.cpp msi.lib advapi32.lib' -f
        $vcvars, $BaFunctionsInclude, $BootstrapperInclude, $nativeDir, $scopeDll
    Invoke-BuildTool $env:ComSpec @('/d', '/c', $compile)

    $publishArgs = @('publish', $project, '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'false', '-o', $publishDir, "-p:Version=$Version")
    if ($NuGetConfig) {
        $publishArgs += "-p:RestoreConfigFile=$NuGetConfig"
    }
    Invoke-BuildTool $DotNet $publishArgs

    $config = Get-Content -LiteralPath (Join-Path $publishDir 'Updater.runtimeconfig.json') -Raw | ConvertFrom-Json
    $desktop = $config.runtimeOptions.frameworks | Where-Object { $_.name -eq 'Microsoft.WindowsDesktop.App' }
    $minimumVersion = [version] $desktop.version
    $runtime = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'desktop-runtime-x64.json') -Raw | ConvertFrom-Json
    $runtimeVersion = [version] $runtime.version
    $runtimeUri = [uri] $runtime.url
    if ($minimumVersion.Major -ne 10 -or $runtimeVersion.Major -ne $minimumVersion.Major -or
        $runtimeVersion.Minor -ne $minimumVersion.Minor -or $runtimeVersion -lt $minimumVersion -or
        $runtimeUri.Scheme -ne 'https' -or $runtimeUri.Host -ne 'builds.dotnet.microsoft.com' -or
        $runtime.size -le 0 -or $runtime.sha512 -notmatch '^[0-9a-fA-F]{128}$') {
        throw 'The pinned Microsoft runtime download does not match the published updater requirements.'
    }
    $runtimeFileName = $runtimeUri.Segments[-1]
    $msiSource = Join-Path $PSScriptRoot 'Updater.msi.wxs'
    $bundleSource = Join-Path $PSScriptRoot 'Updater.bundle.wxs'

    $wixBuild = @('build', '-arch', 'x64', '-wx', '-pdbtype', 'none', '-ext', $NetfxExtension)
    if ($AcceptWixEula) {
        $wixBuild += @('-acceptEula', 'wix7')
    }
    $msi = Join-Path $outputDir "SharedUpdaterClient-$Version-win-x64.msi"
    $setup = Join-Path $outputDir "SharedUpdaterClient-Setup-$Version-win-x64.exe"
    # Preserve the upgrade family for the 1.0.0 Just me test package.
    Invoke-BuildTool $Wix ($wixBuild + @(
        '-d', 'UpgradeCode={BB8D5AD4-FD25-4BFB-8ECF-D206C779D928}',
        '-d', "Version=$Version", '-d', "PublishDir=$publishDir", '-d', "RuntimeVersion=$minimumVersion",
        '-d', "IdentityActionPath=$(Join-Path $PSScriptRoot $identityDll)", '-o', $msi, $msiSource))
    Invoke-BuildTool $Wix ($wixBuild + @('-ext', $BalExtension,
        '-d', 'DisplayName=Shared Updater Client Setup',
        '-d', 'UpgradeCode={BD0799C1-472D-423B-809A-914AC80BEC77}', '-d', "Version=$Version", '-d', "MsiPath=$msi",
        '-d', "ScopeActionPath=$(Join-Path $PSScriptRoot $scopeDll)",
        '-d', "RuntimeVersion=$minimumVersion", '-d', "RuntimeUrl=$runtimeUri",
        '-d', "RuntimeSize=$($runtime.size)", '-d', "RuntimeHash=$($runtime.sha512)",
        '-d', "RuntimeFileName=$runtimeFileName", '-o', $setup, $bundleSource))
}
finally {
    Pop-Location
}
