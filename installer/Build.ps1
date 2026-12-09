# Shared Updater Client (Setup) - installer/Build.ps1
# <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

param(
    [ValidatePattern('\A[0-9]{1,3}\.[0-9]{1,3}\.[0-9]{1,5}(?:\.[0-9]{1,5})?\z')]
    [string] $Version = '1.2.1.0',
    [string] $DotNet = 'dotnet',
    [string] $Wix = 'wix',
    [string] $NetfxExtension = 'WixToolset.Netfx.wixext',
    [string] $BalExtension = 'WixToolset.Bal.wixext',
    [string] $NuGetConfig,
    [switch] $AcceptWixEula,
    [string] $BaFunctionsInclude = "$PSScriptRoot\..\.local\installer\wixtoolset.wixstandardbootstrapperapplicationfunctionapi-7.0.1\lib\native\include",
    [string] $BootstrapperInclude = "$PSScriptRoot\..\.local\installer\wixtoolset.bootstrapperapplicationapi-7.0.1\build\native\include",
    [scriptblock] $SignArtifact,
    [string] $LauncherArchiveSigningCertificate,
    [string] $UpdaterSetupSigningCertificate,
    [string] $LauncherArchiveReleaseSigningCertificate,
    [string] $UpdaterSetupReleaseSigningCertificate,
    [scriptblock] $SignBatch
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
if ($SignArtifact -and $SignBatch) {
    throw 'Specify either -SignArtifact or -SignBatch.'
}
$signingEnabled = $SignArtifact -or $SignBatch
$parsedVersion = [version]$Version
if ($parsedVersion.Major -gt 255 -or $parsedVersion.Minor -gt 255 -or $parsedVersion.Build -gt 65535) {
    throw 'Version components exceed Windows Installer field limits.'
}
if ($parsedVersion.Revision -ge 0 -and ($parsedVersion.Build -gt 255 -or $parsedVersion.Revision -gt 255)) {
    throw 'For major.minor.patch.revision, use patch and revision values from 0 through 255.'
}
# MSI compares three fields. Pack the last two into its 16-bit build field
# so MSI and Updater see the same order within each four-part release series.
$msiVersion = if ($parsedVersion.Revision -lt 0) { $parsedVersion.ToString(3) }
    else { '{0}.{1}.{2}' -f $parsedVersion.Major, $parsedVersion.Minor, (256 * $parsedVersion.Build + $parsedVersion.Revision) }
$BaFunctionsInclude = (Resolve-Path -LiteralPath $BaFunctionsInclude).Path
$BootstrapperInclude = (Resolve-Path -LiteralPath $BootstrapperInclude).Path
function Resolve-VerificationCertificate {
    param([string] $Path, [string] $Option, [switch] $RequireRsa)

    if (!$Path) { return }
    $Path = (Resolve-Path -LiteralPath $Path).Path
    if ([Security.Cryptography.X509Certificates.X509Certificate2]::GetCertContentType($Path) -ne 'Cert') {
        throw "$Option requires a public DER certificate."
    }
    $encoded = [Convert]::ToBase64String([IO.File]::ReadAllBytes($Path))
    $publisher = [Security.Cryptography.X509Certificates.X509Certificate2]::new($Path)
    try {
        if ($publisher.HasPrivateKey -or $encoded -cne [Convert]::ToBase64String($publisher.RawData)) {
            throw "$Option requires a DER file containing only the public certificate."
        }
        if ($RequireRsa) {
            $rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($publisher)
            if (!$rsa) { throw "$Option requires a certificate with an RSA public key." }
            $rsa.Dispose()
        }
        return $Path
    }
    finally {
        $publisher.Dispose()
    }
}

$verificationCertificates = [ordered]@{
    LauncherArchiveSigningCertificate = Resolve-VerificationCertificate $LauncherArchiveSigningCertificate '-LauncherArchiveSigningCertificate' -RequireRsa
    LauncherArchiveReleaseSigningCertificate = Resolve-VerificationCertificate $LauncherArchiveReleaseSigningCertificate '-LauncherArchiveReleaseSigningCertificate' -RequireRsa
    UpdaterSetupSigningCertificate = Resolve-VerificationCertificate $UpdaterSetupSigningCertificate '-UpdaterSetupSigningCertificate'
    UpdaterSetupReleaseSigningCertificate = Resolve-VerificationCertificate $UpdaterSetupReleaseSigningCertificate '-UpdaterSetupReleaseSigningCertificate'
}

function Invoke-BuildTool {
    param([string] $Tool, [string[]] $Arguments)

    & $Tool @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Tool failed with exit code $LASTEXITCODE."
    }
}

function Invoke-ArtifactSigning {
    param([string[]] $Paths)

    if ($SignBatch) {
        & $SignBatch $Paths | Out-Host
    }
    foreach ($path in $Paths) {
        if ($SignArtifact) {
            & $SignArtifact $path | Out-Host
        }
        $signature = Get-AuthenticodeSignature -LiteralPath $path
        if ($signature.Status -ne 'Valid' -or !$signature.SignerCertificate -or !$signature.TimeStamperCertificate) {
            throw "Signing did not produce a trusted, timestamped signature on $path ($($signature.Status))."
        }
        $signature
    }
}

function Confirm-PackagedClient {
    param([string] $Msi, [string] $PayloadDirectory, [string[]] $Names, [string] $InspectionDirectory)

    $layout = Join-Path $InspectionDirectory 'payload.wxs'
    Invoke-BuildTool $Wix (@('msi', 'decompile', $Msi, '-x', $InspectionDirectory, '-o', $layout) + $wixEula) | Out-Host
    [xml]$manifest = Get-Content -LiteralPath $layout -Raw
    $files = $manifest.GetElementsByTagName('File', $manifest.DocumentElement.NamespaceURI)
    foreach ($name in $Names) {
        $entries = @($files | Where-Object { $_.GetAttribute('Name') -ceq $name })
        if ($entries.Count -ne 1 -or $entries[0].GetAttribute('Id') -cnotmatch '\A[A-Za-z_][A-Za-z0-9_.]*\z') {
            throw "The signed MSI does not contain exactly one $name."
        }
        $extracted = Join-Path (Join-Path $InspectionDirectory 'File') ($entries[0].GetAttribute('Id'))
        $signedHash = (Get-FileHash -LiteralPath (Join-Path $PayloadDirectory $name)).Hash
        if ((Get-FileHash -LiteralPath $extracted).Hash -cne $signedHash) {
            throw "The signed MSI contains different bytes for $name."
        }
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
    $packageDir = $outputDir
    if ($signingEnabled) {
        $signedDir = Join-Path $outputDir 'signed'
        if (Test-Path -LiteralPath $signedDir) {
            throw "A signed build already exists at $signedDir. Use a new version for a new release."
        }
        $workDir = Join-Path $PSScriptRoot "$nativeDir\signing-$([guid]::NewGuid().ToString('N'))"
        $packageDir = Join-Path $workDir 'package'
        New-Item -ItemType Directory -Path $packageDir | Out-Null
    }

    $vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
    $vcvars = Invoke-BuildTool $vswhere @('-latest', '-products', '*', '-requires',
        'Microsoft.VisualStudio.Component.VC.Tools.x86.x64', '-find', 'VC\Auxiliary\Build\vcvars64.bat')
    if (!$vcvars) {
        throw 'Visual Studio C++ Build Tools with x64 support are required.'
    }
    $identityDll = Join-Path $nativeDir 'GenerateInstallationId.dll'
    $compile = 'call "{0}" && cl /nologo /W4 /WX /O2 /MT /LD /std:c++17 /Fo{1}\GenerateInstallationId.obj /Fe{2} GenerateInstallationId.cpp bcrypt.lib msi.lib advapi32.lib' -f
        $vcvars, $nativeDir, $identityDll
    Invoke-BuildTool $env:ComSpec @('/d', '/c', $compile)
    $scopeDll = Join-Path $nativeDir 'DetectSetupScope.dll'
    $compile = 'call "{0}" && cl /nologo /W4 /WX /O2 /MT /LD /std:c++17 /I"{1}" /I"{2}" /Fo{3}\DetectSetupScope.obj /Fe{4} DetectSetupScope.cpp msi.lib advapi32.lib user32.lib shell32.lib' -f
        $vcvars, $BaFunctionsInclude, $BootstrapperInclude, $nativeDir, $scopeDll
    Invoke-BuildTool $env:ComSpec @('/d', '/c', $compile)

    $publishArgs = @('publish', $project, '-c', 'Release', '-r', 'win-x64',
        '--self-contained', 'false', '-o', $publishDir, "-p:Version=$Version")
    if ($NuGetConfig) {
        $publishArgs += "-p:RestoreConfigFile=$NuGetConfig"
    }
    foreach ($pin in $verificationCertificates.GetEnumerator()) {
        if ($pin.Value) { $publishArgs += "-p:$($pin.Key)=$($pin.Value)" }
    }
    Invoke-BuildTool $DotNet $publishArgs

    $payloadDirectory = $publishDir
    $clientNames = 'Updater.exe', 'Updater.dll'
    if ($signingEnabled) {
        $payloadDirectory = Join-Path $workDir 'payload'
        Copy-Item -LiteralPath $publishDir -Destination $payloadDirectory -Recurse
        # Updater.dll contains the product verification certificates. Sign the
        # assembly and its apphost before Windows Installer captures their bytes.
        $clientPaths = foreach ($name in $clientNames) { Join-Path $payloadDirectory $name }
        $payloadSigners = foreach ($signed in (Invoke-ArtifactSigning $clientPaths)) {
            $signed.SignerCertificate.Thumbprint
        }
    }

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

    $wixEula = @()
    if ($AcceptWixEula) {
        $wixEula = @('-acceptEula', 'wix7')
    }
    $wixBuild = @('build', '-arch', 'x64', '-wx', '-pdbtype', 'none', '-ext', $NetfxExtension) + $wixEula
    $msi = Join-Path $packageDir "SharedUpdaterClient-$Version-win-x64.msi"
    $setup = Join-Path $packageDir "SharedUpdaterClient-Setup-$Version-win-x64.exe"
    $bundle = $setup
    # Preserve the upgrade family for the 1.0.0 Just me test package.
    Invoke-BuildTool $Wix ($wixBuild + @(
        '-d', 'UpgradeCode={BB8D5AD4-FD25-4BFB-8ECF-D206C779D928}',
        '-d', "Version=$Version", '-d', "MsiVersion=$msiVersion", '-d', "PublishDir=$payloadDirectory", '-d', "RuntimeVersion=$minimumVersion",
        '-d', "IdentityActionPath=$(Join-Path $PSScriptRoot $identityDll)", '-o', $msi, $msiSource))
    if ($signingEnabled) {
        $null = Invoke-ArtifactSigning $msi
        Confirm-PackagedClient -Msi $msi -PayloadDirectory $payloadDirectory -Names $clientNames `
            -InspectionDirectory (Join-Path $workDir 'msi-inspection')
        # Burn retains the build-time filename for its elevated and cached engine.
        $bundle = Join-Path $workDir ([IO.Path]::GetFileName($setup))
    }
    Invoke-BuildTool $Wix ($wixBuild + @('-ext', $BalExtension,
        '-d', 'DisplayName=Shared Updater Client Setup',
        '-d', 'UpgradeCode={BD0799C1-472D-423B-809A-914AC80BEC77}', '-d', "Version=$Version", '-d', "MsiPath=$msi",
        '-d', "ScopeActionPath=$(Join-Path $PSScriptRoot $scopeDll)",
        '-d', "RuntimeVersion=$minimumVersion", '-d', "RuntimeUrl=$runtimeUri",
        '-d', "RuntimeSize=$($runtime.size)", '-d', "RuntimeHash=$($runtime.sha512)",
        '-d', "RuntimeFileName=$runtimeFileName", '-o', $bundle, $bundleSource))

    if ($signingEnabled) {
        $engine = Join-Path $workDir 'BurnEngine.exe'
        Invoke-BuildTool $Wix (@('burn', 'detach') + $wixEula + @($bundle, '-engine', $engine))
        $null = Invoke-ArtifactSigning $engine
        Invoke-BuildTool $Wix (@('burn', 'reattach') + $wixEula + @($bundle, '-engine', $engine, '-o', $setup))
        $signature = Invoke-ArtifactSigning $setup
        if (@($payloadSigners | Where-Object { $_ -cne $signature.SignerCertificate.Thumbprint }).Count) {
            throw 'The installed Client executables must be signed by the same certificate as Setup.'
        }
        $certificate = [IO.MemoryStream]::new($signature.SignerCertificate.RawData)
        try {
            $fingerprint = (Get-FileHash -InputStream $certificate).Hash
        }
        finally {
            $certificate.Dispose()
        }
        [IO.Directory]::Move($packageDir, $signedDir)
        Write-Output "Signed packages: $signedDir"
        Write-Output "LAUNCHER_UPDATER_SIGNER_SHA256=$fingerprint"
    }
}
finally {
    Pop-Location
}
