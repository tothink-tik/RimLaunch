# Read-only. Hash the exact ZIP and both included EXEs without extracting, running or submitting them.
[CmdletBinding()]
param([Parameter(Mandatory=$true)][string]$Archive)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$package = Get-Item -LiteralPath $Archive
if ($package.PSIsContainer -or $package.Extension -ne '.zip') { throw 'Expected a release ZIP' }

function Get-RimLaunchDigest([string]$Name, [System.IO.Stream]$Stream) {
    $digest = (Get-FileHash -Algorithm SHA256 -InputStream $Stream).Hash.ToLowerInvariant()
    [pscustomobject]@{
        File = $Name
        SHA256 = $digest
        ReportLookup = 'https://www.virustotal.com/gui/file/' + $digest
    }
}

$source = [System.IO.File]::OpenRead($package.FullName)
try {
    $result = @(Get-RimLaunchDigest $package.Name $source)
    $source.Position = 0
    $zip = [System.IO.Compression.ZipArchive]::new($source, [System.IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        foreach ($name in @('RimLaunch.exe','RimLaunch.Mcp.exe')) {
            $entries = @($zip.Entries | Where-Object { $_.FullName -eq $name })
            if ($entries.Count -ne 1 -or $entries[0].Length -le 0 -or $entries[0].Length -gt 256MB) {
                throw "Missing, duplicate or unexpected entry: $name"
            }
            $stream = $entries[0].Open()
            try { $result += Get-RimLaunchDigest $name $stream }
            finally { $stream.Dispose() }
        }
    } finally { $zip.Dispose() }
    $result
} finally { $source.Dispose() }
