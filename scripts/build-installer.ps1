<#
.SYNOPSIS
    Publishes Kestrel OCR (framework-dependent) and builds the Inno Setup installer.

.DESCRIPTION
    Runs scripts/publish-framework-dependent.ps1, then compiles installer/KestrelOcr.iss
    with the Inno Setup command-line compiler (ISCC.exe). The resulting setup executable
    is written to publish/installer/.

.PARAMETER Configuration
    Build configuration passed to dotnet publish. Default: Release.

.PARAMETER Runtime
    Target runtime identifier. Default: win-x64.

.PARAMETER PublishDir
    Publish output directory, relative to the repository root. Default: publish/win-x64.

.PARAMETER IsccPath
    Explicit path to ISCC.exe. When omitted, the script searches PATH and the standard
    Inno Setup 6/5 install locations under Program Files.

.PARAMETER SkipPublish
    Reuse the existing publish output instead of running dotnet publish again.

.EXAMPLE
    pwsh -File scripts/build-installer.ps1

.EXAMPLE
    pwsh -File scripts/build-installer.ps1 -SkipPublish
#>
param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$PublishDir = "publish/win-x64",
    [string]$IsccPath = "",
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    # 1. Locate the Inno Setup command-line compiler, preferring the newest version
    if (-not $IsccPath) {
        $candidates = @()

        $installRoots = @($env:ProgramFiles, ${env:ProgramFiles(x86)})
        if ($env:LOCALAPPDATA) {
            $installRoots += (Join-Path $env:LOCALAPPDATA "Programs")
        }

        # Newest major version first, so a newer machine-wide install beats an older user-level one
        foreach ($version in @("7", "6", "5")) {
            foreach ($root in $installRoots) {
                if ($root) {
                    $candidates += (Join-Path $root "Inno Setup $version\ISCC.exe")
                }
            }
        }

        # Fall back to whatever the uninstall registry records, newest version first
        $uninstallRoots = @(
            "HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
            "HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
            "HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall"
        )
        $registryCandidates = @()
        foreach ($registryRoot in $uninstallRoots) {
            if (-not (Test-Path $registryRoot)) { continue }
            Get-ChildItem $registryRoot -ErrorAction SilentlyContinue | ForEach-Object {
                $entry = Get-ItemProperty $_.PSPath -ErrorAction SilentlyContinue
                if ($entry.DisplayName -like "Inno Setup*" -and $entry.InstallLocation) {
                    $registryCandidates += [pscustomobject]@{
                        Path    = (Join-Path $entry.InstallLocation "ISCC.exe")
                        Version = $entry.DisplayVersion
                    }
                }
            }
        }
        $candidates += $registryCandidates |
            Sort-Object -Property @{ Expression = { try { [version]$_.Version } catch { [version]"0.0" } } } -Descending |
            Select-Object -ExpandProperty Path

        $IsccPath = $candidates |
            Where-Object { $_ -and (Test-Path $_) } |
            Select-Object -Unique |
            Select-Object -First 1

        # Last resort: whatever iscc.exe resolves to on PATH
        if (-not $IsccPath) {
            $onPath = Get-Command iscc.exe -ErrorAction SilentlyContinue
            if ($onPath) {
                $IsccPath = $onPath.Source
            }
        }
    }
    if (-not $IsccPath -or -not (Test-Path $IsccPath)) {
        throw "Inno Setup compiler (ISCC.exe) was not found. Install it with 'winget install JRSoftware.InnoSetup' or pass -IsccPath <path-to-ISCC.exe>."
    }
    Write-Host "Using Inno Setup compiler: $IsccPath" -ForegroundColor Cyan

    # 2. Warn when the app version and the installer version have drifted apart
    $issPath = Join-Path $repoRoot "installer/KestrelOcr.iss"
    $propsPath = Join-Path $repoRoot "Directory.Build.props"
    $propsMatch = Select-String -Path $propsPath -Pattern "<Version>([^<]+)</Version>" | Select-Object -First 1
    $issMatch = Select-String -Path $issPath -Pattern '#define MyAppVersion "([^"]+)"' | Select-Object -First 1
    if ($propsMatch -and $issMatch) {
        $appVersion = $propsMatch.Matches[0].Groups[1].Value.Trim()
        $setupVersion = $issMatch.Matches[0].Groups[1].Value.Trim()
        if ($appVersion -ne $setupVersion) {
            Write-Warning "Version mismatch: Directory.Build.props is '$appVersion' but KestrelOcr.iss is '$setupVersion'. Update both before releasing."
        }
    }

    # 3. Publish the framework-dependent app
    if ($SkipPublish) {
        $exePath = Join-Path $PublishDir "KestrelOCR.exe"
        if (-not (Test-Path $exePath)) {
            throw "Publish output not found at '$PublishDir'. Run this script without -SkipPublish first."
        }
        Write-Host "Skipping publish; reusing '$PublishDir'." -ForegroundColor Yellow
    }
    else {
        $publishScript = Join-Path $PSScriptRoot "publish-framework-dependent.ps1"
        Write-Host "Publishing Kestrel.App (Framework-Dependent, $Configuration, $Runtime)..." -ForegroundColor Cyan
        & $publishScript -Configuration $Configuration -Runtime $Runtime -OutputDir $PublishDir
    }

    # 3b. Ensure license artifacts exist even when reusing an older publish directory
    foreach ($artifact in @("LICENSE.txt", "THIRD-PARTY-NOTICES.md")) {
        Copy-Item -Path (Join-Path $repoRoot $artifact) -Destination $PublishDir -Force
    }
    $publishLicenseDir = Join-Path $PublishDir "licenses"
    New-Item -ItemType Directory -Path $publishLicenseDir -Force | Out-Null
    Copy-Item -Path (Join-Path $repoRoot "licenses/*") -Destination $publishLicenseDir -Force

    # 4. Compile the installer
    Write-Host "Compiling installer from '$issPath'..." -ForegroundColor Cyan
    & $IsccPath $issPath
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC failed with exit code $LASTEXITCODE."
    }

    # 5. Verify the setup executable was produced
    $installerDir = Join-Path $repoRoot "publish/installer"
    $setup = Get-ChildItem -Path $installerDir -Filter "KestrelOCR-Setup-*.exe" -File -ErrorAction SilentlyContinue |
        Sort-Object LastWriteTime -Descending |
        Select-Object -First 1
    if (-not $setup) {
        throw "ISCC reported success but no setup executable was found in '$installerDir'."
    }

    $sizeMb = [Math]::Round($setup.Length / 1MB, 2)
    Write-Host "Installer built: $($setup.FullName) ($sizeMb MB)" -ForegroundColor Green
}
finally {
    Pop-Location
}
