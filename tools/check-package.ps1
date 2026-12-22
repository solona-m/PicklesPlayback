# Pre-publish check, run by the release workflows (and optionally by hand). Runs under Windows
# PowerShell 5.1 and pwsh. Every failure writes one line naming the check, then exits 1; nothing is ever
# swallowed. PackageCheckScriptTests runs this against synthetic zips.
#
#   & ./tools/check-package.ps1 -Zip latest.zip -Version 2612.12.0.0 -Changelog $env:Changelog -MaxBytes 4MB
#
# It refuses uncommitted changes: the version (yyMM.<commit count>) can't tell a dirty build from the commit.
param(
    [Parameter(Mandatory = $true)][string]$Zip,
    [Parameter(Mandatory = $true)][string]$Version,
    [string]$Changelog = '',
    [Parameter(Mandatory = $true)][long]$MaxBytes,
    [string]$RepoRoot = '',
    [switch]$AllowDirty
)

# Resolved here, not in the param default: Windows PowerShell 5.1 leaves $PSScriptRoot empty there.
if (-not $RepoRoot) { $RepoRoot = Split-Path -Parent $PSScriptRoot }

function Fail([string]$check, [string]$message) {
    [Console]::Error.WriteLine("check-package: $check - $message")
    exit 1
}

# CRLF and LF compare equal, surrounding whitespace is ignored, and $null, a missing key and "" are all "".
function Normalize($value) {
    return (([string]$value) -replace "`r`n", "`n").Trim()
}

if (-not $AllowDirty) {
    $dirty = & git -C $RepoRoot status --porcelain 2>$null
    if ($LASTEXITCODE -ne 0) { Fail 'clean tree' "git status failed in $RepoRoot" }
    if ($dirty) { Fail 'clean tree' 'uncommitted changes; commit, run the full suite, rebuild, then check again' }
}

if (-not (Test-Path -LiteralPath $Zip -PathType Leaf)) { Fail 'zip' "$Zip does not exist" }
$full = (Resolve-Path -LiteralPath $Zip).Path

Add-Type -AssemblyName System.IO.Compression.FileSystem
$entries = @()
$manifestText = $null
$archive = [System.IO.Compression.ZipFile]::OpenRead($full)
try {
    foreach ($e in $archive.Entries) {
        $entries += [pscustomobject]@{ Name = $e.FullName; Length = $e.Length }
        if ($e.FullName -ceq 'PicklesPlayback.json') {
            $reader = New-Object System.IO.StreamReader($e.Open(), [System.Text.Encoding]::UTF8)
            try { $manifestText = $reader.ReadToEnd() } finally { $reader.Dispose() }
        }
    }
} finally {
    $archive.Dispose()
}

# Size first: a bloated package (stray files slipping in) is the likeliest regression.
$size = (Get-Item -LiteralPath $full).Length
if ($size -gt $MaxBytes) {
    $largest = ($entries | Sort-Object Length -Descending | Select-Object -First 10 |
                ForEach-Object { '{0} ({1:N0} bytes)' -f $_.Name, $_.Length }) -join ', '
    Fail 'size' ("latest.zip is {0:N0} bytes, over the {1:N0}-byte limit. Largest entries: {2}" -f $size, $MaxBytes, $largest)
}

if ($null -eq $manifestText) { Fail 'PicklesPlayback.json' 'there is no PicklesPlayback.json at the root of the zip' }
if (-not ($entries | Where-Object { $_.Name -ceq 'PicklesPlayback.dll' })) { Fail 'PicklesPlayback.dll' 'there is no PicklesPlayback.dll at the root of the zip' }
# The bundled Fredoka font is under the SIL OFL 1.1, which must travel with it.
if (-not ($entries | Where-Object { $_.Name -ceq 'Fredoka-OFL.txt' -and $_.Length -gt 0 })) { Fail 'licence' 'there is no Fredoka-OFL.txt at the root of the zip (the bundled font''s licence)' }
# Headphone mode's NVorbis and NAudio are MIT: their licences travel in THIRD-PARTY-NOTICES.txt.
if (-not ($entries | Where-Object { $_.Name -ceq 'THIRD-PARTY-NOTICES.txt' -and $_.Length -gt 0 })) { Fail 'licence' 'there is no THIRD-PARTY-NOTICES.txt at the root of the zip (the NVorbis and NAudio licences)' }
# The in-game QA harness (docs/qa-harness.md) is for local builds only: its class name is in the DLL's metadata when it is in.
$archive = [System.IO.Compression.ZipFile]::OpenRead($full)
try {
    $stream = $archive.GetEntry('PicklesPlayback.dll').Open()
    $bytes = New-Object System.IO.MemoryStream
    try { $stream.CopyTo($bytes) } finally { $stream.Dispose() }
} finally {
    $archive.Dispose()
}
if ([System.Text.Encoding]::GetEncoding(28591).GetString($bytes.ToArray()).Contains('QaHarness')) {
    Fail 'qa harness' 'PicklesPlayback.dll was built with the QA harness (is QaHarness set in the environment?); build without it'
}
# Files that must never ship: runtime assemblies .NET already has, and the packages' XML docs.
$stray = @($entries | Where-Object {
    $leaf = ($_.Name -split '/')[-1]
    $leaf -like 'System.*.dll' -or $leaf -ieq 'Microsoft.Win32.Registry.dll' -or $leaf -ieq 'NVorbis.xml' -or $leaf -like 'NAudio*.xml'
} | ForEach-Object { $_.Name })
if ($stray.Count -gt 0) { Fail 'stray files' ("the zip holds files that must not ship: " + ($stray -join ', ')) }

$manifest = $manifestText | ConvertFrom-Json
if ($manifest.InternalName -cne 'PicklesPlayback') { Fail 'InternalName' "the manifest's InternalName is '$($manifest.InternalName)', not 'PicklesPlayback'" }
if ([string]$manifest.AssemblyVersion -ne $Version) {
    Fail 'AssemblyVersion' "the manifest's AssemblyVersion is '$($manifest.AssemblyVersion)', expected '$Version'"
}

$shipped = $null
if ($manifest.PSObject.Properties['Changelog']) { $shipped = $manifest.Changelog }
if ((Normalize $shipped) -cne (Normalize $Changelog)) {
    Fail 'Changelog' "the manifest's Changelog does not match the one given (was a rebuild missing the Changelog environment variable?)"
}

Write-Host ("check-package: OK - {0:N0} bytes, PicklesPlayback {1}" -f $size, $Version)
