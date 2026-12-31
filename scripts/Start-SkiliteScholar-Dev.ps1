<#
.SYNOPSIS
    Safe project-scoped development launcher for Skilite Scholar Desktop Edition (Batch 6A.1 / DEV-01).
.DESCRIPTION
    1. Detects ONLY running SkiliteScholar.Desktop and SkiliteScholar.Cloud.Api processes owned by this repository root.
       Never terminates unrelated dotnet processes or kills arbitrary processes by port.
    2. Requests graceful shutdown, waits for exit, and verifies target Release DLLs are unlocked.
    3. Builds SkiliteScholar.sln in Release configuration.
    4. Starts the newly built SkiliteScholar.Cloud.Api and waits for /health readiness.
    5. Launches the newly built SkiliteScholar.Desktop.exe.
#>
[CmdletBinding()]
param(
    [switch]$SkipBuild,
    [switch]$SkipCloudApi,
    [string]$CloudHealthUrl = "http://localhost:5180/health",
    [int]$ShutdownTimeoutSeconds = 12
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot "..")).Path
$SolutionPath = Join-Path $RepoRoot "SkiliteScholar.sln"
$CloudApiExe = Join-Path $RepoRoot "SkiliteScholar.Cloud.Api\bin\Release\net10.0\SkiliteScholar.Cloud.Api.exe"
$DesktopExe = Join-Path $RepoRoot "SkiliteScholar.Desktop\bin\Release\net10.0-windows\SkiliteScholar.Desktop.exe"

function Test-IsProjectOwnedProcess {
    param(
        [string]$ProcessName,
        [string]$ExecutablePath,
        [string]$CommandLine,
        [string]$ExpectedRepoRoot
    )
    $normRoot = $ExpectedRepoRoot.TrimEnd('\') + '\'
    $isTargetName = $ProcessName -in @("SkiliteScholar.Desktop", "SkiliteScholar.Desktop.exe", "SkiliteScholar.Cloud.Api", "SkiliteScholar.Cloud.Api.exe")
    if ($isTargetName) {
        if (-not [string]::IsNullOrWhiteSpace($ExecutablePath) -and $ExecutablePath.StartsWith($normRoot, [System.StringComparison]::OrdinalIgnoreCase)) {
            return $true
        }
        if (-not [string]::IsNullOrWhiteSpace($CommandLine) -and $CommandLine.IndexOf($normRoot, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) {
            return $true
        }
        return $false
    }

    if ($ProcessName -in @("dotnet", "dotnet.exe") -and -not [string]::IsNullOrWhiteSpace($CommandLine)) {
        $isSkiliteEntry = ($CommandLine -match "SkiliteScholar\.Cloud\.Api\.dll|SkiliteScholar\.Desktop\.dll")
        $isUnderRepo = $CommandLine.IndexOf($normRoot, [System.StringComparison]::OrdinalIgnoreCase) -ge 0
        return ($isSkiliteEntry -and $isUnderRepo)
    }

    return $false
}

function Get-ProjectOwnedRunningProcesses {
    $matches = @()
    $cimProcs = Get-CimInstance Win32_Process -ErrorAction SilentlyContinue
    foreach ($p in $cimProcs) {
        if (Test-IsProjectOwnedProcess -ProcessName $p.Name -ExecutablePath $p.ExecutablePath -CommandLine $p.CommandLine -ExpectedRepoRoot $RepoRoot) {
            $matches += $p
        }
    }
    return $matches
}

function Test-FileUnlocked {
    param([string]$Path)
    if (-not (Test-Path $Path)) { return $true }
    try {
        $fs = [System.IO.File]::Open($Path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::ReadWrite, [System.IO.FileShare]::None)
        $fs.Dispose()
        return $true
    }
    catch {
        return $false
    }
}

Write-Host "[Skilite Scholar Dev] Repository root: $RepoRoot" -ForegroundColor Cyan

# Step 1-4: Detect and gracefully stop ONLY project-owned Desktop & Cloud API processes
$running = @(Get-ProjectOwnedRunningProcesses)
if ($running.Count -gt 0) {
    Write-Host "[Skilite Scholar Dev] Found $($running.Count) project-owned process(es). Requesting graceful shutdown..." -ForegroundColor Yellow
    foreach ($procInfo in $running) {
        $proc = Get-Process -Id $procInfo.ProcessId -ErrorAction SilentlyContinue
        if ($null -ne $proc) {
            if ($proc.MainWindowHandle -ne [IntPtr]::Zero) {
                [void]$proc.CloseMainWindow()
            }
            else {
                Stop-Process -Id $proc.Id -ErrorAction SilentlyContinue
            }
        }
    }

    $deadline = (Get-Date).AddSeconds($ShutdownTimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $stillRunning = @(Get-ProjectOwnedRunningProcesses)
        if ($stillRunning.Count -eq 0) { break }
        Start-Sleep -Milliseconds 400
    }

    $remaining = @(Get-ProjectOwnedRunningProcesses)
    if ($remaining.Count -gt 0) {
        Write-Host "[Skilite Scholar Dev] Stopping remaining project-owned background process(es)..." -ForegroundColor Yellow
        foreach ($r in $remaining) {
            Stop-Process -Id $r.ProcessId -Force -ErrorAction SilentlyContinue
        }
        Start-Sleep -Milliseconds 600
    }

    $finalCheck = @(Get-ProjectOwnedRunningProcesses)
    if ($finalCheck.Count -gt 0) {
        Write-Error "Could not safely stop running Skilite Scholar processes. Save any open work, close Skilite Scholar manually, and re-run this launcher."
        exit 1
    }
}

# Step 5: Verify target Release DLLs are unlocked before building
$lockTargets = @(
    (Join-Path $RepoRoot "SkiliteScholar.Cloud.Api\bin\Release\net10.0\SkiliteScholar.Cloud.Application.dll"),
    (Join-Path $RepoRoot "SkiliteScholar.Desktop\bin\Release\net10.0-windows\SkiliteScholar.Domain.dll")
)
foreach ($dll in $lockTargets) {
    if (-not (Test-FileUnlocked -Path $dll)) {
        Write-Error "Build target '$dll' is still locked by another process. Close any external tools holding this file and retry."
        exit 1
    }
}

# Step 6: Build Release solution
if (-not $SkipBuild) {
    Write-Host "[Skilite Scholar Dev] Building Release solution..." -ForegroundColor Cyan
    & dotnet build $SolutionPath --configuration Release --no-restore
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Release build failed with exit code $LASTEXITCODE."
        exit $LASTEXITCODE
    }
}

# Step 7-9: Start Cloud API and verify readiness
if (-not $SkipCloudApi -and (Test-Path $CloudApiExe)) {
    Write-Host "[Skilite Scholar Dev] Starting SkiliteScholar.Cloud.Api..." -ForegroundColor Cyan
    Start-Process -FilePath $CloudApiExe -WorkingDirectory (Split-Path $CloudApiExe) -WindowStyle Minimized
    $ready = $false
    for ($i = 0; $i -lt 20; $i++) {
        Start-Sleep -Milliseconds 500
        try {
            $resp = Invoke-WebRequest -Uri $CloudHealthUrl -UseBasicParsing -TimeoutSec 2 -ErrorAction Stop
            if ($resp.StatusCode -eq 200) { $ready = $true; break }
        }
        catch { }
    }
    if ($ready) {
        Write-Host "[Skilite Scholar Dev] Cloud API ready at $CloudHealthUrl" -ForegroundColor Green
    }
    else {
        Write-Warning "Cloud API did not respond at $CloudHealthUrl within 10s; Desktop will still start in offline-capable mode."
    }
}

# Step 10: Launch Desktop application
if (-not (Test-Path $DesktopExe)) {
    Write-Error "Desktop executable not found at '$DesktopExe'."
    exit 1
}
Write-Host "[Skilite Scholar Dev] Launching Skilite Scholar Desktop..." -ForegroundColor Green
Start-Process -FilePath $DesktopExe -WorkingDirectory (Split-Path $DesktopExe)
exit 0
