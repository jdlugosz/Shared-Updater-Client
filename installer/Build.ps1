param(
    [ValidatePattern('^\d{1,3}\.\d{1,3}\.\d{1,5}$')]
    [string] $Version = '1.0.0',
    [string] $DotNet = 'dotnet',
    [string] $Wix = 'wix',
    [string] $NetfxExtension = 'WixToolset.Netfx.wixext',
    [string] $BalExtension = 'WixToolset.Bal.wixext',
    [string] $NuGetConfig
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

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
    if ($wixVersion -notmatch '^5\.0\.2(\+|$)') {
        throw 'Use WiX 5.0.2 with the matching Netfx and Bal extensions.'
    }

    $project = Join-Path (Split-Path $PSScriptRoot) 'src\Updater\Updater.csproj'
    $publishDir = Join-Path $PSScriptRoot "obj\$Version\publish"
    $outputDir = Join-Path $PSScriptRoot "bin\$Version"
    New-Item -ItemType Directory -Force -Path $outputDir | Out-Null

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

    $scopes = @(
        @{
            Scope = 'perUser'; Label = 'Just me'; FileLabel = 'JustMe'
            MsiUpgradeCode = '{BB8D5AD4-FD25-4BFB-8ECF-D206C779D928}'
            BundleUpgradeCode = '{BD0799C1-472D-423B-809A-914AC80BEC77}'
        },
        @{
            Scope = 'perMachine'; Label = 'All users'; FileLabel = 'AllUsers'
            MsiUpgradeCode = '{C096CB0F-82DA-4302-AC01-340125EAD5D4}'
            BundleUpgradeCode = '{1EC9E902-460A-4B1B-B745-3F2BAB2FDCE7}'
        }
    )

    foreach ($target in $scopes) {
        $label = $target.FileLabel
        $msi = Join-Path $outputDir "SharedUpdaterClient-$Version-win-x64-$label.msi"
        $setup = Join-Path $outputDir "SharedUpdaterClient-Setup-$Version-win-x64-$label.exe"
        Invoke-BuildTool $Wix @('build', '-arch', 'x64', '-wx', '-pdbtype', 'none', '-ext', $NetfxExtension,
            '-d', "Scope=$($target.Scope)", '-d', "UpgradeCode=$($target.MsiUpgradeCode)",
            '-d', "Version=$Version", '-d', "PublishDir=$publishDir", '-d', "RuntimeVersion=$minimumVersion",
            '-o', $msi, $msiSource)
        Invoke-BuildTool $Wix @('build', '-arch', 'x64', '-wx', '-pdbtype', 'none', '-ext', $NetfxExtension, '-ext', $BalExtension,
            '-d', "DisplayName=Shared Updater Client Setup ($($target.Label))",
            '-d', "UpgradeCode=$($target.BundleUpgradeCode)", '-d', "Version=$Version", '-d', "MsiPath=$msi",
            '-d', "RuntimeVersion=$minimumVersion", '-d', "RuntimeUrl=$runtimeUri",
            '-d', "RuntimeSize=$($runtime.size)", '-d', "RuntimeHash=$($runtime.sha512)",
            '-d', "RuntimeFileName=$runtimeFileName", '-o', $setup, $bundleSource)
    }
}
finally {
    Pop-Location
}
