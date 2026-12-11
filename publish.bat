@echo off
setlocal

:: Started from a PowerShell 7 terminal, this script inherits pwsh's PSModulePath, and the Windows PowerShell
:: 5.1 calls below then can't load their own modules: Get-FileHash is "not recognized", and the checksum step
:: would write an empty SHA256SUMS.txt. Clearing it (local to this script) lets 5.1 use its own. (Found in perch.)
set PSModulePath=

:: Usage: publish.bat [version] [arch]   - either order, both optional
::   version  defaults to the Version in Directory.Build.props
::   arch     defaults to x64. arm64 builds the native Windows-on-ARM package, packed on Velopack's
::            "win-arm64" channel (Tack-win-arm64-Setup.exe, releases.win-arm64.json, ...). x64 stays on the
::            default "win" channel, so its file names - and every existing install's update feed - are unchanged.
set VERSION=
set ARCH=x64
:parse_args
if "%~1"=="" goto args_done
if /i "%~1"=="x64" (
    set ARCH=x64
) else if /i "%~1"=="arm64" (
    set ARCH=arm64
) else (
    set VERSION=%~1
)
shift
goto parse_args
:args_done

if "%VERSION%"=="" (
    for /f "tokens=*" %%i in ('powershell -NoProfile -Command "(Select-Xml -Path Directory.Build.props -XPath \"//Version\").Node.InnerText"') do set VERSION=%%i
)

if "%VERSION%"=="" (
    echo Error: Could not determine version. Pass as argument: publish.bat 1.2.3 [x64^|arm64]
    exit /b 1
)

set RID=win-%ARCH%
if "%ARCH%"=="arm64" (
    set PACK_ARCH_ARGS=--runtime win-arm64 --channel win-arm64
) else (
    set PACK_ARCH_ARGS=
)

:: One publish dir per arch, emptied first, so a previous build of the other arch (same file names, other
:: machine code) can never be packed into this one.
set PUBDIR=publish\%RID%\
if exist "%PUBDIR%" rmdir /s /q "%PUBDIR%"

echo Building tack v%VERSION% for %RID%...

:: The console CLI (tack.exe) - the Velopack mainExe, which hosts the install/update/uninstall hooks.
dotnet publish src\Tack.Cli\Tack.Cli.csproj -c Release -r %RID% --self-contained true ^
    -p:PublishSingleFile=true ^
    -p:EnableCompressionInSingleFile=true ^
    -p:DebugType=embedded ^
    -p:Version=%VERSION% ^
    -o %PUBDIR%

if %ERRORLEVEL% neq 0 (
    echo Build failed - tack.
    exit /b %ERRORLEVEL%
)

echo Publishing tack-shim (NativeAOT) ...

:: tack-shim is the per-tool proxy, copied under each tool name at reshim time. Published into the SAME dir
:: as tack.exe so Velopack packs both together. It runs on every tool call,
:: so NativeAOT gives the best cold start - but AOT needs the Visual Studio "Desktop development with C++"
:: workload for the native linker (and, for arm64, its ARM64 build tools). When that's missing (common on a
:: fresh dev box) the AOT publish can't link, so fall back to a self-contained single-file build below so
:: LOCAL packaging still works. CI releases (release.yml, on runners that have the workload) stay AOT.
dotnet publish src\Tack.Shim\Tack.Shim.csproj -c Release -r %RID% -p:Version=%VERSION% -o %PUBDIR%

if %ERRORLEVEL% neq 0 (
    echo.
    echo NativeAOT publish failed - falling back to a self-contained single-file tack-shim so local
    echo packaging can proceed. This local build has a slower shim cold-start than a CI/AOT release;
    echo install the C++ workload from https://aka.ms/nativeaot-prerequisites for an AOT-equivalent build.
    echo.
    dotnet publish src\Tack.Shim\Tack.Shim.csproj -c Release -r %RID% --self-contained true -p:PublishSingleFile=true -p:PublishAot=false -p:EnableCompressionInSingleFile=true -p:Version=%VERSION% -o %PUBDIR%
)

if %ERRORLEVEL% neq 0 (
    echo tack-shim publish failed.
    exit /b %ERRORLEVEL%
)

echo Packaging ...

:: --shortcuts None - tack is a console CLI, so no Desktop / Start Menu shortcuts.
vpk pack --packId Tack --packTitle "Tack" --packVersion %VERSION% --packDir %PUBDIR% --mainExe tack.exe --shortcuts None --outputDir releases\ %PACK_ARCH_ARGS%

if %ERRORLEVEL% neq 0 (
    echo Pack failed. Is the vpk CLI installed, at the version Tack.Cli.csproj pins? Run: dotnet tool update -g vpk --version 1.2.158
    exit /b %ERRORLEVEL%
)

echo Writing checksums ...

:: Mirrors the SHA256SUMS.txt that release.yml publishes, so install.ps1 can be pointed at a local pack.
:: LF-terminated, lower-case hex, sha256sum's own format. Hashes EVERYTHING currently in releases\ except
:: the manifest itself (a local dir accumulates older versions' nupkgs and both arches, unlike CI's clean
:: per-run set). Fails, rather than writing an empty manifest, if nothing could be hashed.
powershell -NoProfile -Command "$ErrorActionPreference = 'Stop'; $d = Resolve-Path 'releases'; $lines = @(Get-ChildItem -File -LiteralPath $d -Exclude 'SHA256SUMS.txt' | Sort-Object Name | ForEach-Object { '{0}  {1}' -f (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant(), $_.Name }); if ($lines.Count -eq 0) { throw 'nothing to hash' }; [System.IO.File]::WriteAllText((Join-Path $d 'SHA256SUMS.txt'), ($lines -join [char]10) + [char]10); Write-Host ('  ' + $lines.Count + ' files hashed')"

if %ERRORLEVEL% neq 0 (
    echo Checksum generation failed.
    exit /b %ERRORLEVEL%
)

echo.
echo Release artifacts for %RID% ready in: releases\
echo Upload to: https://github.com/ArcticGizmo/tack/releases/new?tag=v%VERSION%
echo   Include SHA256SUMS.txt -- install.ps1 refuses to install a release without it.
