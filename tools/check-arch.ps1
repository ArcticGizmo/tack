# check-arch.ps1  -  asserts every published binary is built for the architecture its package claims.
#
# Run:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\check-arch.ps1 -Dir publish -Arch arm64
#
# Reads the machine type from each exe's PE header, so a leg that quietly produced the other architecture
# (a wrong -r, a stale file left in the publish dir) fails before Velopack packs it onto the wrong channel.
# ASCII only, no BOM.
param(
    [Parameter(Mandatory)] [string] $Dir,
    [Parameter(Mandatory)] [ValidateSet('x64', 'arm64')] [string] $Arch
)
$ErrorActionPreference = 'Stop'

function Get-PeArch([string] $Path) {
    $fs = [IO.File]::OpenRead($Path)
    try {
        $br = [IO.BinaryReader]::new($fs)
        $fs.Position = 0x3C
        $fs.Position = $br.ReadInt32() + 4   # past the "PE\0\0" signature to IMAGE_FILE_HEADER.Machine
        switch ($br.ReadUInt16()) {
            0x8664  { 'x64' }
            0xAA64  { 'arm64' }
            0x014C  { 'x86' }
            default { 'unknown' }
        }
    }
    finally { $fs.Dispose() }
}

$bad = 0
foreach ($name in 'tack.exe', 'tack-shim.exe') {
    $p = Join-Path $Dir $name
    if (-not (Test-Path -LiteralPath $p)) { Write-Host "  MISSING  $name"; $bad++; continue }
    $got = Get-PeArch $p
    if ($got -eq $Arch) { Write-Host "  ok       $name is $got" }
    else { Write-Host "  WRONG    $name is $got, expected $Arch"; $bad++ }
}
if ($bad -gt 0) { throw "$bad binaries in $Dir are missing or not $Arch." }
