param(
    [string]$StationeersDir = "",
    [switch]$LaunchPad,
    [string]$LaunchPadModsDir = "",
    [switch]$SkipBepInEx,
    [switch]$SkipDotNet,
    [switch]$SkipAntigravity,
    [switch]$SkipLogin,
    [switch]$SkipCompanionDownload,
    [switch]$UpdateCompanion,
    [switch]$BuildCompanion,
    [string]$CompanionVersion = "latest",
    [string]$RepoSlug = "JSmithRobotics/stationeers-ai",
    [string]$BepInExVersion = "5.4.23.2"
)

$ErrorActionPreference = "Stop"

function Refresh-SessionPath {
    $machinePath = [System.Environment]::GetEnvironmentVariable("Path", "Machine")
    $userPath = [System.Environment]::GetEnvironmentVariable("Path", "User")
    $env:Path = "$machinePath;$userPath"
}

function Find-StationeersDir {
    $candidates = @(
        "C:\Program Files (x86)\Steam\steamapps\common\Stationeers",
        "C:\Program Files\Steam\steamapps\common\Stationeers"
    )

    $vdfCandidates = @(
        "C:\Program Files (x86)\Steam\steamapps\libraryfolders.vdf",
        "C:\Program Files\Steam\steamapps\libraryfolders.vdf"
    )

    foreach ($vdf in $vdfCandidates) {
        if (Test-Path $vdf) {
            $lines = Get-Content $vdf
            foreach ($line in $lines) {
                if ($line -match '"path"\s+"([^"]+)"') {
                    $libPath = $matches[1] -replace '\\\\', '\'
                    $candidates += (Join-Path $libPath "steamapps\common\Stationeers")
                }
            }
        }
    }

    foreach ($dir in $candidates) {
        if (Test-Path (Join-Path $dir "rocketstation.exe")) {
            return $dir
        }
    }
    return $null
}

$RepoRoot = Split-Path -Parent $PSScriptRoot

if ([string]::IsNullOrWhiteSpace($StationeersDir)) {
    $StationeersDir = Find-StationeersDir
}

if ([string]::IsNullOrWhiteSpace($StationeersDir) -or -not (Test-Path (Join-Path $StationeersDir "rocketstation.exe"))) {
    throw "Could not find Stationeers install folder. Pass -StationeersDir 'C:\Path\To\Stationeers'."
}

Write-Host "Stationeers directory: $StationeersDir"

$BepInExDll = Join-Path $StationeersDir "BepInEx\core\BepInEx.dll"
if (-not $SkipBepInEx -and -not (Test-Path $BepInExDll)) {
    $zipName = "BepInEx_win_x64_$BepInExVersion.zip"
    $url = "https://github.com/BepInEx/BepInEx/releases/download/v$BepInExVersion/$zipName"
    $tempZip = Join-Path $env:TEMP $zipName

    Write-Host "Downloading BepInEx $BepInExVersion from $url..."
    Invoke-WebRequest -Uri $url -OutFile $tempZip -UseBasicParsing

    Write-Host "Extracting BepInEx into $StationeersDir..."
    Expand-Archive -Path $tempZip -DestinationPath $StationeersDir -Force
    Remove-Item -Path $tempZip -Force
} elseif (Test-Path $BepInExDll) {
    Write-Host "BepInEx already installed at $BepInExDll"
} else {
    Write-Warning "Skipping BepInEx download; ensure BepInEx\core\BepInEx.dll exists before building."
}

function Test-DotNetSdk {
    if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
        return $false
    }
    $sdks = & dotnet --list-sdks 2>$null
    return -not [string]::IsNullOrWhiteSpace(($sdks -join ""))
}

if (-not (Test-DotNetSdk)) {
    if (-not $SkipDotNet -and (Get-Command winget -ErrorAction SilentlyContinue)) {
        Write-Host ".NET SDK (dotnet) not found. Installing Microsoft.DotNet.SDK.8 via winget..."
        winget install --id Microsoft.DotNet.SDK.8 --exact --source winget --accept-package-agreements --accept-source-agreements
        Refresh-SessionPath
    }
    if (-not (Test-DotNetSdk)) {
        throw ".NET SDK (dotnet) is not installed or not on PATH. Install .NET 8 SDK (or open a new PowerShell window after install) to build StationeersAiMod.dll."
    }
}

$Csproj = Join-Path $RepoRoot "mod\StationeersAiMod.csproj"
Write-Host "Building StationeersAiMod..."
dotnet build $Csproj -c Release -p:StationeersDir="$StationeersDir"
if ($LASTEXITCODE -ne 0) {
    throw "dotnet build failed with exit code $LASTEXITCODE"
}

$BuiltDll = Join-Path $RepoRoot "mod\bin\Release\StationeersAiMod.dll"
$BepInExPluginsDir = Join-Path $StationeersDir "BepInEx\plugins"

if ($LaunchPad) {
    if ([string]::IsNullOrWhiteSpace($LaunchPadModsDir)) {
        $LaunchPadModsDir = Join-Path $env:USERPROFILE "Documents\My Games\Stationeers\mods"
    }
    $TargetDir = Join-Path $LaunchPadModsDir "StationeersAI"
    $AboutSrcDir = Join-Path $RepoRoot "mod\About"
    $AboutDestDir = Join-Path $TargetDir "About"
    New-Item -ItemType Directory -Force -Path $AboutDestDir | Out-Null
    Copy-Item -Path (Join-Path $AboutSrcDir "About.xml") -Destination $AboutDestDir -Force

    # Avoid loading two copies if the mod was previously installed directly in BepInEx\plugins
    $legacyDll = Join-Path $BepInExPluginsDir "StationeersAiMod.dll"
    if (Test-Path $legacyDll) {
        Remove-Item -Path $legacyDll -Force
        Write-Host "Removed legacy $legacyDll to prevent double-loading with LaunchPad."
    }
    foreach ($legacyFile in @("stationeers-ai.exe", "stationpedia.json")) {
        $legacyPath = Join-Path $BepInExPluginsDir $legacyFile
        $targetPath = Join-Path $TargetDir $legacyFile
        if (Test-Path $legacyPath) {
            if (-not (Test-Path $targetPath)) {
                Move-Item -Path $legacyPath -Destination $targetPath
                Write-Host "Moved $legacyFile to $TargetDir"
            } else {
                Remove-Item -Path $legacyPath -Force
            }
        }
    }
} else {
    $TargetDir = $BepInExPluginsDir
    New-Item -ItemType Directory -Force -Path $TargetDir | Out-Null
}

Copy-Item -Path $BuiltDll -Destination $TargetDir -Force
Write-Host "Installed StationeersAiMod.dll to $TargetDir"

$BepInExCfg = Join-Path $StationeersDir "BepInEx\config\BepInEx.cfg"
if (Test-Path $BepInExCfg) {
    $cfgContent = Get-Content -Path $BepInExCfg -Raw
    if ($cfgContent -match '(?m)^HideManagerGameObject\s*=\s*false\b') {
        $updatedCfg = $cfgContent -replace '(?m)^HideManagerGameObject\s*=\s*false\b', 'HideManagerGameObject = true'
        Set-Content -Path $BepInExCfg -Value $updatedCfg -NoNewline
        Write-Host "Set HideManagerGameObject = true in $BepInExCfg"
    }
}

if ($BuildCompanion) {
    if (-not (Get-Command cargo -ErrorAction SilentlyContinue)) {
        throw "Rust cargo is not installed or not on PATH."
    }
    Write-Host "Building stationeers-ai companion binary..."
    Push-Location (Join-Path $RepoRoot "companion")
    try {
        cargo build --release
        if ($LASTEXITCODE -ne 0) {
            throw "cargo build failed with exit code $LASTEXITCODE"
        }
    } finally {
        Pop-Location
    }
    Write-Host "Built companion binary at companion\target\release\stationeers-ai.exe"
}

$CompanionExe = Join-Path $RepoRoot "companion\target\release\stationeers-ai.exe"
$InstalledCompanionExe = Join-Path $TargetDir "stationeers-ai.exe"
if (Test-Path $CompanionExe) {
    Copy-Item -Path $CompanionExe -Destination $TargetDir -Force
    Write-Host "Installed stationeers-ai.exe to $TargetDir"
} elseif (-not $SkipCompanionDownload -and ($UpdateCompanion -or -not (Test-Path $InstalledCompanionExe))) {
    $releaseUrl = if ($CompanionVersion -eq "latest") {
        "https://github.com/$RepoSlug/releases/latest/download/stationeers-ai.exe"
    } else {
        "https://github.com/$RepoSlug/releases/download/$CompanionVersion/stationeers-ai.exe"
    }
    Write-Host "Downloading stationeers-ai.exe from $releaseUrl..."
    try {
        Invoke-WebRequest -Uri $releaseUrl -OutFile $InstalledCompanionExe -UseBasicParsing
        Write-Host "Installed stationeers-ai.exe to $TargetDir"
    } catch {
        Write-Warning "Could not download stationeers-ai.exe from $releaseUrl ($($_.Exception.Message)). You can build it locally with -BuildCompanion."
    }
}

if (-not $SkipAntigravity) {
    if (-not (Get-Command agy -ErrorAction SilentlyContinue)) {
        Write-Host "Antigravity CLI (agy) not found. Installing..."
        if (Get-Command winget -ErrorAction SilentlyContinue) {
            winget install --id Google.AntigravityCLI --exact --source winget --accept-package-agreements --accept-source-agreements
            if ($LASTEXITCODE -ne 0) {
                Write-Warning "winget install failed (exit code $LASTEXITCODE); falling back to official install script..."
                Invoke-RestMethod https://antigravity.google/cli/install.ps1 | Invoke-Expression
            }
        } else {
            Invoke-RestMethod https://antigravity.google/cli/install.ps1 | Invoke-Expression
        }
        Refresh-SessionPath
        if (-not (Get-Command agy -ErrorAction SilentlyContinue)) {
            Write-Warning "agy was installed, but is not on PATH in this session yet. Open a new PowerShell window and run 'agy login'."
        }
    } else {
        Write-Host "Antigravity CLI (agy) is already installed."
    }
}

if (-not $SkipLogin -and (Get-Command agy -ErrorAction SilentlyContinue)) {
    $reply = Read-Host "Sign in to Antigravity now using 'agy login'? [Y/n]"
    if ([string]::IsNullOrWhiteSpace($reply) -or $reply -match '^[Yy]') {
        agy login
        if ($LASTEXITCODE -ne 0) {
            Write-Warning "agy login exited with code $LASTEXITCODE. You can retry later by running 'agy login'."
        }
    }
}

Write-Host ""
Write-Host "Next steps:"
if ($LaunchPad) {
    Write-Host "  1. Launch Stationeers and enable 'Stationeers AI (Antigravity IC10)' in StationeersLaunchPad."
    Write-Host "  2. Press F8 or open an IC10 editor to show the AI panel."
} else {
    Write-Host "  1. Launch Stationeers (it will auto-start stationeers-ai.exe if installed in BepInEx\plugins)."
    Write-Host "  2. Press F8 or open an IC10 editor to show the AI panel."
}
