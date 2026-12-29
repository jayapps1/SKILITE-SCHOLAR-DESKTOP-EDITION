$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$applicationPath = Join-Path $repositoryRoot 'SkiliteScholar.Desktop\bin\Release\net10.0-windows\SkiliteScholar.Desktop.exe'
$acceptanceRoot = Join-Path $PSScriptRoot 'InteractiveData'
if (-not (Test-Path -LiteralPath $applicationPath -PathType Leaf)) {
    throw 'Build the desktop application in Release before starting acceptance.'
}
if (Get-Process -Name 'SkiliteScholar.Desktop' -ErrorAction SilentlyContinue) {
    throw 'Close the existing desktop application before starting isolated acceptance.'
}
$applicationProcess = Start-Process -FilePath $applicationPath -WorkingDirectory $repositoryRoot -ArgumentList @('--data-root', ('"{0}"' -f $acceptanceRoot)) -WindowStyle Normal -PassThru
Write-Output "Started acceptance process $($applicationProcess.Id). Data folder: $acceptanceRoot"
