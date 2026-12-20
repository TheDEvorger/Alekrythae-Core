#requires -Version 5.1
<#
 Fail-closed audit for the compiled Windows release directory.
 Refuses machine/user artifacts, reparse points and unexpected file formats.
 Does not claim to detect every possible secret inside compiled third-party binaries.
#>
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$PackageDirectory)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($PackageDirectory).TrimEnd('\', '/')
if (-not (Test-Path -LiteralPath $root -PathType Container)) {
    throw 'Release staging directory does not exist.'
}
$required = @(
    'Alekrythae Core.exe',
    'Alekrythae Core.dll',
    'Alekrythae Core.deps.json',
    'Alekrythae Core.runtimeconfig.json',
    'Ensure-WebView2.ps1',
    '.alekrythae-core-root',
    'KALDIR_ALEKRYTHAE_CORE.ps1',
    'KALDIR_ALEKRYTHAE_CORE.cmd'
)
foreach ($name in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $root $name) -PathType Leaf)) {
        throw "Required release component missing: $name"
    }
}
$forbiddenParts = '(^|[/\\])(?:\.git|\.vs|\.vscode|obj|bin|test-output|TestResults|KozmikData|EBWebView|BrowserProfile|WebView2Data|WebView2Profile|User Data|Logs|CrashLogs|Cache|node_modules|secrets)([/\\]|$)'
$forbiddenNames = '(?i)(?:^|[/\\])(?:\.env(?:\..+)?|Thumbs\.db|Desktop\.ini|[^/\\]+\.(?:log|pdb|dmp|mdmp|hdmp|core|db|db3|sqlite|sqlite3|alekdata|bak|backup|tmp|user|pfx|p12|pem|key|kdbx|pubxml|zip|7z|rar|tar|snk|etl|trace))$'
# For arbitrary binaries, naming/content cannot prove the absence of every secret.
# For human-readable publisher-generated files, reject machine-bound strings or token formats.
$privateText = @(
    '(?i)[A-Z]:\\Users\\',
    '(?i)/(?:home|Users)/[a-z0-9_.-]+/',
    '-----BEGIN (?:RSA |EC |OPENSSH |DSA |ENCRYPTED )?PRIVATE KEY-----',
    'github_pat_[A-Za-z0-9_]{30,}',
    'gh[pousr]_[A-Za-z0-9_]{30,}',
    '(?<![A-Z0-9])(?:AKIA|ASIA)[A-Z0-9]{16}(?![A-Z0-9])'
)
$checked = 0
foreach ($entry in Get-ChildItem -LiteralPath $root -Force -Recurse) {
    if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw "Release contains a reparse point: $($entry.Name)"
    }
    $full = [IO.Path]::GetFullPath($entry.FullName)
    if (-not $full.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Release item escaped staging root.'
    }
    $relative = $full.Substring($root.Length + 1).Replace('\', '/')
    if ($relative -match $forbiddenParts -or $relative -match $forbiddenNames) {
        throw "Sensitive/generated item in publish output: $relative"
    }
    if ($entry.PSIsContainer) { continue }
    $checked++
    # Only known publish formats are allowed. Fail closed when MSBuild introduces new artifacts.
    $extension = [IO.Path]::GetExtension($full).ToLowerInvariant()
    if ($extension -notin @('.dll','.exe','.json','.ps1','.cmd','.png','.ico','.css','.js','.dat','.xml','.txt','.pak','.bin','.wasm') -and
        $relative -ne '.alekrythae-core-root') {
        throw "Unexpected release file extension: $relative"
    }
    if ($extension -in @('.json','.ps1','.cmd','.css','.js','.xml','.txt') -and $entry.Length -lt 8MB) {
        $value = [IO.File]::ReadAllText($full)
        foreach ($pattern in $privateText) {
            if ([regex]::IsMatch($value, $pattern)) {
                throw "Possible private data in release text file: $relative"
            }
        }
    }
}
if ($checked -lt $required.Count) { throw 'Release audit found an unexpectedly small payload.' }
Write-Host "[OK] Release payload audit: $checked files; no blocked paths or plaintext indicators."
