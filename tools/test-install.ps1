# test-install.ps1  -  regression suite for install.ps1 and the release pipeline.
#
# Run:  powershell -NoProfile -ExecutionPolicy Bypass -File tools\test-install.ps1
#
# Ported from perch. It loads install.ps1's functions (without running the installer) and asserts the
# encoded "lessons": every pipeline file stays pure ASCII with no BOM and parses; the SHA256SUMS parser
# handles text- and binary-mode entries and fails closed; and the byte[]-vs-string manifest decode is
# actually required. ASCII only, no BOM.

$ErrorActionPreference = 'Stop'
$here = if ($PSScriptRoot) { $PSScriptRoot } else { Split-Path -Parent $MyInvocation.MyCommand.Path }
$root = Split-Path -Parent $here

$script:pass = 0
$script:fail = 0
function Check([string]$name, [bool]$cond) {
    if ($cond) { $script:pass++; Write-Host "  PASS  $name" -ForegroundColor Green }
    else { $script:fail++; Write-Host "  FAIL  $name" -ForegroundColor Red }
}
function CheckThrows([string]$name, [scriptblock]$sb, [string]$like) {
    try { & $sb | Out-Null; Check $name $false }
    catch { Check $name ([string]::IsNullOrEmpty($like) -or "$($_.Exception.Message)" -like "*$like*") }
}

# --- Load install.ps1's functions without running the entrypoint or the #Requires directive. ---
$installPath = Join-Path $root 'install.ps1'
$src = Get-Content -Raw -LiteralPath $installPath
$src = $src -replace '(?m)^#Requires.*$', ''
$src = $src -replace '(?m)^Install-Tack\s+.*$', ''
Invoke-Expression $src

# --- 1. Encoding + parse across the whole release pipeline -----------------------------------------
Write-Host "`n[1] Encoding and parse (release pipeline is ASCII, BOM-free, parses)"
$pipeline = @(
    'install.ps1',
    'publish.bat',
    'run.bat',
    'tools\test-install.ps1',
    'tools\bench-shim.ps1',
    'tools\check-arch.ps1',
    '.github\workflows\release.yml',
    '.github\workflows\ci.yml'
)
foreach ($rel in $pipeline) {
    $p = Join-Path $root $rel
    if (-not (Test-Path $p)) { Check "$rel exists" $false; continue }
    $bytes = [IO.File]::ReadAllBytes($p)
    $firstNonAscii = -1
    for ($i = 0; $i -lt $bytes.Length; $i++) { if ($bytes[$i] -gt 127) { $firstNonAscii = $i; break } }
    Check "$rel is pure ASCII" ($firstNonAscii -lt 0)
    $hasBom = ($bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF)
    Check "$rel has no BOM" (-not $hasBom)
    if ($rel -like '*.ps1') {
        $errs = $null
        [void][System.Management.Automation.Language.Parser]::ParseFile($p, [ref]$null, [ref]$errs)
        Check "$rel parses cleanly" ($errs.Count -eq 0)
    }
}

# --- 2. Get-ExpectedHash: text + binary mode, fail-closed -------------------------------------------
Write-Host "`n[2] Get-ExpectedHash"
$h1 = 'a' * 64
$h2 = 'b' * 64
$sums = "$h1  Tack-win-Setup.exe`n$h2 *Tack-win-Portable.zip"
Check "text-mode entry resolves"   ((Get-ExpectedHash -Sums $sums -Name 'Tack-win-Setup.exe' -Tag v1) -eq ('A' * 64))
Check "binary-mode (*) entry resolves" ((Get-ExpectedHash -Sums $sums -Name 'Tack-win-Portable.zip' -Tag v1) -eq ('B' * 64))
CheckThrows "missing entry throws (fail-closed)" { Get-ExpectedHash -Sums $sums -Name 'not-listed.exe' -Tag v1 }
CheckThrows "an HTML 404 body throws"            { Get-ExpectedHash -Sums '<!DOCTYPE html><html>Not Found</html>' -Name 'Tack-win-Setup.exe' -Tag v1 }

# --- 3. Manifest byte[] vs string decode (the IWR .Content lesson) ---------------------------------
Write-Host "`n[3] Manifest decoding requires the UTF8 decode"
$manifestText  = "$h1  Tack-win-Setup.exe`n"
$manifestBytes = [System.Text.Encoding]::UTF8.GetBytes($manifestText)
$decoded = if ($manifestBytes -is [byte[]]) { [System.Text.Encoding]::UTF8.GetString($manifestBytes) } else { [string]$manifestBytes }
Check "decoded manifest resolves"  ((Get-ExpectedHash -Sums $decoded -Name 'Tack-win-Setup.exe' -Tag v1) -eq ('A' * 64))
# Skipping the decode stringifies the array to "97 97 ..." which matches no hash line:
CheckThrows "undecoded byte[] matches nothing" { Get-ExpectedHash -Sums ([string]$manifestBytes) -Name 'Tack-win-Setup.exe' -Tag v1 }

# --- 4. Get-AssetUrl --------------------------------------------------------------------------------
Write-Host "`n[4] Get-AssetUrl"
$release = [pscustomobject]@{
    tag_name  = 'v1'
    html_url  = 'https://github.com/ArcticGizmo/tack/releases/tag/v1'
    assets    = @([pscustomobject]@{ name = 'Tack-win-Setup.exe'; browser_download_url = 'https://example/download' })
}
Check "resolves a present asset" ((Get-AssetUrl -Release $release -Name 'Tack-win-Setup.exe') -eq 'https://example/download')
CheckThrows "throws for a missing asset (e.g. no SHA256SUMS.txt)" { Get-AssetUrl -Release $release -Name 'SHA256SUMS.txt' }

# --- 5. Architecture: detection, the requested build, and the Setup asset (ported from perch) --------
Write-Host "`n[5] Architecture"
# An x64 PowerShell on ARM64 Windows sees PROCESSOR_ARCHITECTURE=AMD64; the registry value is the truth.
Check 'ARM64 registry value wins over an emulated x64 process' ((ConvertTo-TackArch -Machine 'ARM64' -Wow64 '' -Process 'AMD64') -eq 'arm64')
Check 'native ARM64 PowerShell' ((ConvertTo-TackArch -Machine 'ARM64' -Wow64 '' -Process 'ARM64') -eq 'arm64')
Check 'x64 machine' ((ConvertTo-TackArch -Machine 'AMD64' -Wow64 '' -Process 'AMD64') -eq 'x64')
Check '32-bit PowerShell on ARM64, registry unreadable, uses PROCESSOR_ARCHITEW6432' ((ConvertTo-TackArch -Machine '' -Wow64 'ARM64' -Process 'x86') -eq 'arm64')
Check 'registry unreadable falls back to the process' ((ConvertTo-TackArch -Machine $null -Wow64 $null -Process 'ARM64') -eq 'arm64')
Check 'nothing known defaults to x64' ((ConvertTo-TackArch -Machine '' -Wow64 '' -Process '') -eq 'x64')
$hostArch = Get-NativeArch
Check "Get-NativeArch on this host returns a shipped build ($hostArch)" ($hostArch -in 'x64', 'arm64')

Check 'no request takes the native arch (arm64)' ((Resolve-TargetArch -Requested '' -Native 'arm64') -eq 'arm64')
Check 'no request takes the native arch (x64)' ((Resolve-TargetArch -Requested $null -Native 'x64') -eq 'x64')
Check 'x64 can be forced on ARM64 (emulation)' ((Resolve-TargetArch -Requested 'x64' -Native 'arm64') -eq 'x64')
Check 'case and the AMD64 alias are accepted' ((Resolve-TargetArch -Requested ' AMD64 ' -Native 'arm64') -eq 'x64')
Check 'arm64 on ARM64' ((Resolve-TargetArch -Requested 'ARM64' -Native 'arm64') -eq 'arm64')
CheckThrows 'refuses arm64 on an x64 machine' { Resolve-TargetArch -Requested 'arm64' -Native 'x64' } 'only runs on ARM64'
CheckThrows 'refuses an unknown arch' { Resolve-TargetArch -Requested 'x86' -Native 'x64' } "Unknown architecture 'x86'"

$both    = [pscustomobject]@{ assets = @([pscustomobject]@{ name = 'Tack-win-Setup.exe' }, [pscustomobject]@{ name = 'Tack-win-arm64-Setup.exe' }) }
$x64Only = [pscustomobject]@{ assets = @([pscustomobject]@{ name = 'Tack-win-Setup.exe' }) }
$pick = Select-SetupAsset -Release $both -Arch 'arm64'
Check 'ARM64 picks the ARM64 installer' ($pick.Name -eq 'Tack-win-arm64-Setup.exe' -and $pick.Arch -eq 'arm64')
$pick = Select-SetupAsset -Release $both -Arch 'x64'
Check 'x64 keeps the original installer name' ($pick.Name -eq 'Tack-win-Setup.exe' -and $pick.Arch -eq 'x64')
$pick = Select-SetupAsset -Release $x64Only -Arch 'arm64'
Check 'ARM64 on a pre-ARM64 release falls back to x64 and says so' ($pick.Name -eq 'Tack-win-Setup.exe' -and $pick.Arch -eq 'x64')

# --- 6. An existing install is not overwritten without -Force -------------------------------------
Write-Host "`n[6] Assert-NotInstalled"
$fakeRoot = Join-Path ([IO.Path]::GetTempPath()) ("tack-install-test-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    New-Item -ItemType Directory -Path $fakeRoot | Out-Null
    Check 'no install: nothing to refuse' ($null -eq (Assert-NotInstalled -Root $fakeRoot))
    New-Item -ItemType Directory -Path (Join-Path $fakeRoot 'current') | Out-Null
    Set-Content -LiteralPath (Join-Path $fakeRoot 'current\tack.exe') -Value ''
    CheckThrows 'an install is refused, pointing at tack update' { Assert-NotInstalled -Root $fakeRoot } 'tack update'
    Check '-Force goes ahead (with a warning)' ($null -eq (Assert-NotInstalled -Root $fakeRoot -Force 3>$null))
}
finally {
    Remove-Item -LiteralPath $fakeRoot -Recurse -Force -ErrorAction SilentlyContinue
}

# --- 7. The release gate names the assets install.ps1 and tack update rely on -----------------------
Write-Host "`n[7] release.yml requires both architectures"
$releaseYml = Get-Content -Raw -LiteralPath (Join-Path $root '.github\workflows\release.yml')
foreach ($asset in 'Tack-win-Setup.exe', 'Tack-win-arm64-Setup.exe', 'releases.win-arm64.json') {
    Check "release gate requires $asset" ($releaseYml -match [regex]::Escape($asset))
}
Check 'the ARM64 leg packs on the win-arm64 channel' ($releaseYml -match '--channel win-arm64')

# --- 8. The real manifest publish.bat writes (only if a local pack exists) --------------------------
Write-Host "`n[8] Local releases\SHA256SUMS.txt (skipped if you haven't run publish.bat)"
$localSums = Join-Path $root 'releases\SHA256SUMS.txt'
if (Test-Path $localSums) {
    $mBytes = [IO.File]::ReadAllBytes($localSums)
    $mText  = [System.Text.Encoding]::UTF8.GetString($mBytes)
    $noBom  = -not ($mBytes.Length -ge 3 -and $mBytes[0] -eq 0xEF -and $mBytes[1] -eq 0xBB -and $mBytes[2] -eq 0xBF)
    Check "manifest has no BOM" $noBom
    Check "manifest is LF-only (no CR)" (-not ($mText -match "`r"))
    Check "manifest does not list itself" (-not ($mText -match '(?m)\s+SHA256SUMS\.txt\s*$'))
    Check "install.ps1 would accept the packed Setup" (
        [bool]((Get-ExpectedHash -Sums $mText -Name 'Tack-win-Setup.exe' -Tag local) -match '^[0-9A-F]{64}$'))
}
else {
    Write-Host "  (skip) run publish.bat first to validate the real manifest" -ForegroundColor DarkGray
}

Write-Host ""
if ($script:fail -gt 0) {
    Write-Host ("FAILED: {0} checks failed, {1} passed." -f $script:fail, $script:pass) -ForegroundColor Red
    exit 1
}
Write-Host ("OK: all {0} checks passed." -f $script:pass) -ForegroundColor Green
