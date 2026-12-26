#Requires -Version 7.0
[CmdletBinding()]
param(
    [string]$Version = ""
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Fail([string]$Message) {
    Write-Error $Message
    exit 1
}

function Find-Iscc {
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) {
        return $cmd.Source
    }

    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        (Join-Path ${env:ProgramFiles(x86)} "Inno Setup 6\ISCC.exe"),
        (Join-Path $env:ProgramFiles "Inno Setup 6\ISCC.exe")
    )
    $found = @($candidates | Where-Object { $_ -and (Test-Path -LiteralPath $_ -PathType Leaf) })

    if ($found.Count -gt 0) {
        return $found[0]
    }

    return $null
}

function New-BackendResources([string]$Out, [string]$FileVersion, [string]$ProductVersion) {
    # Icon + version info only; the backend deliberately ships without a manifest.
    & go run github.com/tc-hib/go-winres@v0.3.3 simply `
        --arch amd64 `
        --out $Out `
        --manifest none `
        --icon "assets/logo/TsundereRoute.ico" `
        --file-version $FileVersion `
        --product-version $ProductVersion `
        --file-description "TsundereRoute" `
        --product-name "TsundereRoute" `
        --copyright "DarkTama" `
        --original-filename "TsundereRoute.exe"
    if ($LASTEXITCODE -ne 0) {
        Fail "go-winres failed (exit code $LASTEXITCODE)."
    }
}

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
Push-Location $repoRoot
try {
    if (-not (Get-Command go -ErrorAction SilentlyContinue)) {
        Fail "Go toolchain ('go') not found on PATH."
    }
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        Fail ".NET SDK ('dotnet') not found on PATH."
    }
    $isccPath = Find-Iscc
    if (-not $isccPath) {
        Fail "Inno Setup 6 compiler ('ISCC.exe') not found on PATH, in %LOCALAPPDATA%\Programs\Inno Setup 6, or in Program Files."
    }

    if ([string]::IsNullOrWhiteSpace($Version)) {
        $rawVersion = (& git describe --tags --always 2>&1)
        if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($rawVersion)) {
            Fail "Failed to determine version from 'git describe --tags --always'. Pass -Version explicitly."
        }
        $rawVersion = ($rawVersion | Out-String).Trim()
    } else {
        $rawVersion = $Version.Trim()
    }

    $displayVersion = $rawVersion -replace '^v(?=\d)', ''
    $displayVersion = $displayVersion -replace '[\\/:*?"<>|\s]+', '-'

    $numericVersion = "1.0.0.0"
    $semverVersion = "1.0.0"
    if ($displayVersion -match '^(\d+)\.(\d+)\.(\d+)(?:-(\d+)-g[0-9a-fA-F]+)?') {
        $major = $Matches[1]
        $minor = $Matches[2]
        $patch = $Matches[3]
        $rev = if ($Matches[4]) { $Matches[4] } else { "0" }
        $numericVersion = "$major.$minor.$patch.$rev"
        $semverVersion = "$major.$minor.$patch"
    } elseif ($displayVersion -match '^(\d+)\.(\d+)$') {
        $numericVersion = "$($Matches[1]).$($Matches[2]).0.0"
        $semverVersion = "$($Matches[1]).$($Matches[2]).0"
    }

    $distDir = Join-Path $repoRoot "dist"
    $distAppDir = Join-Path $distDir "app"
    $distUiDir = Join-Path $distAppDir "ui"
    $distTrayDir = Join-Path $distAppDir "tray"
    $backendExe = Join-Path $distAppDir "TsundereRoute.exe"
    $issPath = Join-Path $repoRoot "installer\TsundereRoute.iss"
    $setupExe = Join-Path $distDir "TsundereRoute-Setup-$displayVersion.exe"

    if (-not (Test-Path -LiteralPath $issPath -PathType Leaf)) {
        Fail "Inno Setup script not found at '$issPath'."
    }

    Write-Host "==> Building TsundereRoute v$displayVersion (assembly $numericVersion)" -ForegroundColor Cyan

    if (Test-Path -LiteralPath $distAppDir) {
        Remove-Item -LiteralPath $distAppDir -Recurse -Force
    }
    New-Item -ItemType Directory -Force -Path $distAppDir | Out-Null
    New-Item -ItemType Directory -Force -Path $distUiDir | Out-Null
    New-Item -ItemType Directory -Force -Path $distTrayDir | Out-Null

    Write-Host "==> Building Go backend (windowsgui) -> $backendExe" -ForegroundColor Cyan
    $ldflags = "-H=windowsgui -s -w -X main.version=$displayVersion"
    # Stamp the build version into the committed .syso, then put the committed
    # one back so building never dirties the worktree.
    $sysoPath = Join-Path $repoRoot "cmd/tsundereroute/rsrc_windows_amd64.syso"
    $committedSyso = [System.IO.File]::ReadAllBytes($sysoPath)
    try {
        New-BackendResources "cmd/tsundereroute/rsrc" $numericVersion $displayVersion
        & go build -trimpath -ldflags $ldflags -o $backendExe ./cmd/tsundereroute
        if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $backendExe -PathType Leaf)) {
            Fail "Go build failed (exit code $LASTEXITCODE)."
        }
    } finally {
        [System.IO.File]::WriteAllBytes($sysoPath, $committedSyso)
    }

    Write-Host "==> Publishing WinUI 3 app (win-x64 self-contained) -> $distUiDir" -ForegroundColor Cyan
    & dotnet publish "ui/TsundereRoute.UI" `
        -c Release `
        -r win-x64 `
        --self-contained `
        -p:Platform=x64 `
        "-p:Version=$semverVersion" `
        "-p:AssemblyVersion=$numericVersion" `
        "-p:FileVersion=$numericVersion" `
        "-p:InformationalVersion=$displayVersion" `
        -o $distUiDir
    if ($LASTEXITCODE -ne 0) {
        Fail "dotnet publish failed (exit code $LASTEXITCODE)."
    }

    $uiExe = Join-Path $distUiDir "TsundereRoute.UI.exe"
    if (-not (Test-Path -LiteralPath $uiExe -PathType Leaf)) {
        Fail "Published UI executable not found at '$uiExe'."
    }
    $winAppSdkMarker = Join-Path $distUiDir "Microsoft.WindowsAppRuntime.dll"
    if (-not (Test-Path -LiteralPath $winAppSdkMarker -PathType Leaf)) {
        Fail "Self-contained WinAppSDK runtime ('Microsoft.WindowsAppRuntime.dll') missing in '$distUiDir'."
    }
    $priMarker = Join-Path $distUiDir "TsundereRoute.UI.pri"
    if (-not (Test-Path -LiteralPath $priMarker -PathType Leaf)) {
        Fail "WinUI resource index ('TsundereRoute.UI.pri') missing in '$distUiDir'."
    }

    # The NativeAOT linker finds the C++ tools through vswhere, which is not always on PATH.
    $installerDir = Join-Path ${env:ProgramFiles(x86)} "Microsoft Visual Studio\Installer"
    if ((Test-Path -LiteralPath $installerDir) -and ($env:Path -notlike "*$installerDir*")) {
        $env:Path += ";$installerDir"
    }

    Write-Host "==> Publishing tray (NativeAOT, win-x64) -> $distTrayDir" -ForegroundColor Cyan
    & dotnet publish "ui/TsundereRoute.Tray" `
        -c Release `
        -r win-x64 `
        "-p:Version=$semverVersion" `
        "-p:AssemblyVersion=$numericVersion" `
        "-p:FileVersion=$numericVersion" `
        "-p:InformationalVersion=$displayVersion" `
        -o $distTrayDir
    if ($LASTEXITCODE -ne 0) {
        Fail "dotnet publish (tray) failed (exit code $LASTEXITCODE)."
    }

    $trayExe = Join-Path $distTrayDir "TsundereRoute.Tray.exe"
    if (-not (Test-Path -LiteralPath $trayExe -PathType Leaf)) {
        Fail "Published tray executable not found at '$trayExe'."
    }
    $trayIcon = Join-Path $distTrayDir "Assets\Tray\tray-ok-dark.ico"
    if (-not (Test-Path -LiteralPath $trayIcon -PathType Leaf)) {
        Fail "Tray icons missing in '$distTrayDir'."
    }
    # Debug symbols are not shipped.
    Get-ChildItem -LiteralPath $distTrayDir -Filter *.pdb -File | Remove-Item -Force

    Write-Host "==> Building Inno Setup installer -> $setupExe" -ForegroundColor Cyan
    if (Test-Path -LiteralPath $setupExe) {
        Remove-Item -LiteralPath $setupExe -Force
    }
    & $isccPath `
        "/DAppVersion=$displayVersion" `
        "/DNumericVersion=$numericVersion" `
        "/DDistAppDir=$distAppDir" `
        $issPath
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $setupExe -PathType Leaf)) {
        Fail "Inno Setup compilation failed (exit code $LASTEXITCODE)."
    }

    $setupInfo = Get-Item -LiteralPath $setupExe
    Write-Host "==> Build complete: $($setupInfo.FullName) ($([Math]::Round($setupInfo.Length / 1MB, 2)) MB)" -ForegroundColor Green
} finally {
    Pop-Location
}
