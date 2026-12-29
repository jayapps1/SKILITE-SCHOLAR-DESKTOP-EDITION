> Archived development report. Source: `TestOutputs/Phase7E4B1E_PartA_ResearchAlignment/PerformanceInvestigation.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Preflight timing investigation

The full `FinalCurrent` run retained a failure in the existing submission-preflight regression: 6,354 ms against its unchanged `< 5,000 ms` compilation assertion. Earlier complete runs in this continuation passed the same assertion. The failure is retained rather than replaced with a focused pass or a relaxed threshold.

Inspection confirmed that `AcademicDocumentCompiler` invokes `ManuscriptReviewService.RunOfflineReviewAsync` during preflight. The new alignment integration initially requested a full alignment projection even when a workspace had no questionnaire or alignment entries, duplicating canonical Starter reads already performed by the integrity review.

The integration now checks whether questionnaire/planning records exist. When they do, the full alignment review remains authoritative. When neither exists, it reuses the already-loaded canonical Starter and the same `LocalResearchAlignmentPlanner.Audit` rules. This removes unnecessary instrument/finding projection and repeated authorization/context loading in the unused-feature path; it does not cache stale metadata or remove audit rules. Archived questionnaires also trigger the full path.

Validation uses the original preflight regression and the actual Writer/integrity integration regression, followed by another complete unfiltered Release suite. Exact results are recorded in `FinalTestResults.json`, `PreflightVerified` and `FinalAfterPreflight`. No test assertion, performance threshold, security control or project-parallelism setting was changed. Passing this named check is not a general cold/warm performance benchmark or proof that timing variation is eliminated.
