# Shared Updater Client (Bootstrap prototype) - prototype/BootstrapDownload/Download.ps1
# <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

param(
    [string] $Uri,
    [string] $Destination,
    [string] $ExpectedSha256
)

# App Control can allow a script to start with its .NET API access restricted.
if ($ExecutionContext.SessionState.LanguageMode -ne 'FullLanguage') {
    exit 12
}

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$request = $response = $body = $file = $partial = $null
$ownsPartial = $false
$result = 0
try {
    $source = $null
    if (![Uri]::TryCreate($Uri, [UriKind]::Absolute, [ref] $source) -or
        !$source.IsWellFormedOriginalString() -or $source.Scheme -ne 'https' -or
        !$source.Host -or $source.UserInfo -or $source.Fragment) {
        throw 'An absolute HTTPS download URL is required.'
    }
    if ($ExpectedSha256 -and $ExpectedSha256 -notmatch '\A[0-9a-fA-F]{64}\z') {
        throw 'The expected SHA-256 must contain 64 hexadecimal digits.'
    }

    $target = [IO.Path]::GetFullPath($Destination)
    if ([IO.File]::Exists($target) -or [IO.Directory]::Exists($target)) {
        throw 'The destination already exists.'
    }
    $directory = [IO.Path]::GetDirectoryName($target)
    if (![IO.Directory]::Exists($directory) -or [IO.Path]::GetFileName($target).Contains(':')) {
        throw 'The destination must be a file in an existing directory.'
    }

    # Use the inbox .NET Framework transport and the initiating user's default proxy.
    $request = [Net.WebRequest]::Create($source)
    $request.AllowAutoRedirect = $false
    $request.Timeout = 30000
    $request.ReadWriteTimeout = 15000
    $request.MaximumResponseHeadersLength = 16
    $elapsed = [Diagnostics.Stopwatch]::StartNew()
    $response = $request.GetResponse()

    $maxBytes = 256MB
    $expectedLength = $response.ContentLength
    if ($response.StatusCode -ne [Net.HttpStatusCode]::OK -or $expectedLength -gt $maxBytes) {
        throw 'The server did not return an acceptable download.'
    }

    $body = $response.GetResponseStream()
    $partial = [IO.Path]::Combine($directory, ".updater-$([Guid]::NewGuid().ToString('N')).partial")
    $file = [IO.File]::Open($partial, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
    $ownsPartial = $true
    $buffer = [byte[]]::new(64KB)
    $total = 0L
    while ($true) {
        $count = $body.Read($buffer, 0, $buffer.Length)
        $total += $count
        if ($elapsed.Elapsed.TotalSeconds -gt 120 -or $total -gt $maxBytes -or
            ($expectedLength -ge 0 -and $total -gt $expectedLength)) {
            throw 'The download exceeded its size or time limit.'
        }
        if ($count -eq 0) {
            break
        }
        $file.Write($buffer, 0, $count)
    }
    if ($expectedLength -ge 0 -and $total -ne $expectedLength) {
        throw 'The response ended before reaching the declared size.'
    }

    $file.Flush()
    $file.Dispose()
    $file = $null
    if ($ExpectedSha256 -and (Get-FileHash -LiteralPath $partial -Algorithm SHA256).Hash -ne $ExpectedSha256) {
        throw 'The file did not match the expected SHA-256.'
    }
    Set-Content -LiteralPath $partial -Stream Zone.Identifier -Encoding Ascii -Value '[ZoneTransfer]', 'ZoneId=3'
    [IO.File]::Move($partial, $target)
    $ownsPartial = $false
}
catch {
    [Console]::Error.WriteLine($_.Exception.GetBaseException().Message)
    $result = 1
}
finally {
    foreach ($resource in $file, $body, $response) {
        if ($null -ne $resource) {
            try { $resource.Dispose() } catch {}
        }
    }
    if ($ownsPartial) {
        try { [IO.File]::Delete($partial) } catch {}
    }
}

exit $result
