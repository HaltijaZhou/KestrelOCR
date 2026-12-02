param(
    [string]$Configuration = "Release",
    [string]$Runtime = "win-x64",
    [string]$OutputDir = "publish/win-x64"
)

$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $repoRoot
try {
    if (Test-Path $OutputDir) {
        Remove-Item -Recurse -Force $OutputDir
    }

    Write-Host "Publishing Kestrel.App (Framework-Dependent, $Configuration, $Runtime)..." -ForegroundColor Cyan
    dotnet publish "src/Kestrel.App/Kestrel.App.csproj" `
        -c $Configuration `
        -r $Runtime `
        --self-contained false `
        -o $OutputDir

    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }

    # Include license and third-party notices so every binary distribution carries them
    Copy-Item -Path (Join-Path $repoRoot "LICENSE.txt") -Destination $OutputDir -Force
    Copy-Item -Path (Join-Path $repoRoot "THIRD-PARTY-NOTICES.md") -Destination $OutputDir -Force
    $licenseDir = Join-Path $OutputDir "licenses"
    New-Item -ItemType Directory -Path $licenseDir -Force | Out-Null
    Copy-Item -Path (Join-Path $repoRoot "licenses/*") -Destination $licenseDir -Force

    # Verify zero ONNX weights or model caches exist in the publish output
    $onnxFiles = Get-ChildItem -Path $OutputDir -Recurse -Filter "*.onnx" -ErrorAction SilentlyContinue
    if ($onnxFiles -and $onnxFiles.Count -gt 0) {
        $paths = ($onnxFiles | Select-Object -ExpandProperty FullName) -join "`n"
        throw "Publish verification failed: found forbidden .onnx model files in '$OutputDir':`n$paths"
    }

    $allFiles = Get-ChildItem -Path $OutputDir -Recurse -File
    $totalBytes = ($allFiles | Measure-Object -Property Length -Sum).Sum
    $totalMb = [Math]::Round($totalBytes / 1MB, 2)

    Write-Host "Publish succeeded: $($allFiles.Count) files, $totalMb MB total, 0 .onnx files." -ForegroundColor Green
}
finally {
    Pop-Location
}
