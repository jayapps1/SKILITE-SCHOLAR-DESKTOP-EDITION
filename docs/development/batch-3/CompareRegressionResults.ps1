param(
    [string]$BaselineDirectory = 'TestOutputs/Batch3/Baseline',
    [string]$FinalDirectory = 'TestOutputs/Batch3/FinalCandidate',
    [string]$OutputFile = 'TestOutputs/Batch3/RegressionComparison.json'
)
$ErrorActionPreference = 'Stop'

function Read-Results([string]$Directory) {
    $files = @(Get-ChildItem -LiteralPath $Directory -Filter '*.trx')
    if ($files.Count -ne 3) { throw "Expected exactly three project receipts in $Directory." }
    foreach ($file in $files) {
        [xml]$document = Get-Content -LiteralPath $file.FullName -Raw
        foreach ($result in $document.TestRun.Results.UnitTestResult) {
            [pscustomobject]@{ Name = [string]$result.testName; Outcome = [string]$result.outcome }
        }
    }
}

$baseline = @(Read-Results $BaselineDirectory)
$final = @(Read-Results $FinalDirectory)
if ($baseline.Count -ne 961) { throw "Expected 961 baseline cases, found $($baseline.Count)." }
if (@($baseline | Where-Object Outcome -ne 'Passed').Count -gt 0) { throw 'Baseline contains non-passing cases.' }
if (@($final | Where-Object Outcome -ne 'Passed').Count -gt 0) { throw 'Final run contains failed or unexecuted cases.' }
$missing = @($baseline | Where-Object { $_.Name -notin $final.Name } | Select-Object -ExpandProperty Name)
if ($missing.Count -gt 0) { throw "Missing baseline cases: $($missing -join ', ')" }
$added = @($final | Where-Object { $_.Name -notin $baseline.Name } | Select-Object -ExpandProperty Name)
$receipt = [ordered]@{
    BaselineCases = $baseline.Count
    FinalCases = $final.Count
    PreservedBaselineCases = $baseline.Count
    AddedCases = $added
    FailedOrSkipped = 0
    VerifiedUtc = [DateTime]::UtcNow.ToString('o')
}
$receipt | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $OutputFile -Encoding UTF8
$receipt | ConvertTo-Json -Depth 5
