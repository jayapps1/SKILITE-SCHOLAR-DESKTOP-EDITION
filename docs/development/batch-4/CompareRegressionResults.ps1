param(
    [string]$BaselineDirectory = 'TestOutputs/Batch4/BaselineNormalProfile',
    [string]$FinalDirectory = 'TestOutputs/Batch4/FinalCandidate',
    [string]$OutputFile = 'TestOutputs/Batch4/RegressionComparison.json'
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
if ($baseline.Count -ne 992) { throw "Expected 992 baseline cases, found $($baseline.Count)." }
if (@($baseline | Where-Object Outcome -ne 'Passed').Count -gt 0) { throw 'Baseline contains non-passing cases.' }
if (@($final | Where-Object Outcome -ne 'Passed').Count -gt 0) { throw 'Final run contains failed or unexecuted cases.' }
# Compare an ordinal multiset: display names differing only by letter case are
# distinct, and any duplicate executions must retain their original multiplicity.
$remaining = [System.Collections.Generic.Dictionary[string,int]]::new([StringComparer]::Ordinal)
foreach ($result in $final) {
    if (-not $remaining.ContainsKey($result.Name)) { $remaining[$result.Name] = 0 }
    $remaining[$result.Name]++
}
$missing = [System.Collections.Generic.List[string]]::new()
foreach ($result in $baseline) {
    if (-not $remaining.ContainsKey($result.Name) -or $remaining[$result.Name] -eq 0) { $missing.Add($result.Name) }
    else { $remaining[$result.Name]-- }
}
if ($missing.Count -gt 0) { throw "Missing baseline executions: $($missing -join ', ')" }
$added = @($remaining.Keys | Sort-Object | ForEach-Object { for ($i = 0; $i -lt $remaining[$_]; $i++) { $_ } })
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
