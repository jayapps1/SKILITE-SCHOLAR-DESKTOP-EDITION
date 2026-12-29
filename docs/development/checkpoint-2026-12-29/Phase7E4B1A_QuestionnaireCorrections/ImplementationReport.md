> Archived development report. Source: `TestOutputs/Phase7E4B1A_QuestionnaireCorrections/ImplementationReport.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Phase 7E.4B.1A questionnaire corrections

**Priority workflow implemented with isolated automated verification and manual acceptance pending. Overall status remains PARTIALLY IMPLEMENTED; see RemainingIssues.md.** No original researcher project was opened, migrated or corrected. Other continuation phases are paused.

## Changes

The existing questionnaire manager now has study population/purpose/simulation settings and a local bulk mapping review. Original question IDs are preserved on new CSV/Excel imports. Administrative fields remain stored, are classified separately and are excluded from ordinary summaries by default. Demographic and written-response items remain independently identifiable. Researchers can correct classifications and retain manual mappings.

Invalid cells are reported separately from missing responses. A field requiring correction returns a review result without discarding successfully calculated results for other items. Recognized test-data acknowledgement headers keep legacy datasets visibly simulated even before their new simulation column has been explicitly configured.

Guided analysis supports an entire questionnaire, selected items, demographics, mapped objectives, mapped research questions, questionnaire sections and written responses. Selected/all questionnaire batches preserve individual sample sizes, missing values and population/purpose provenance. A population filter and explicit compatible-item comparison editor are available. Comparisons validate types/categories/scale bounds and require researcher review of meaning, populations, sampling and intention. No raw samples are pooled and total submissions are explicitly distinguished from unique participants. Background item processing reports progress and supports cancellation before any finding is saved. Advanced methods use familiar names and show their requirements; reliability requires explicitly chosen related items.

Results retain questionnaire IDs, question IDs, dataset revision, calculation parameters, counts, values and approval status. Selecting a batch item opens its existing table/chart/finding workflow. Save derives objective/research-question links from current mappings. Changes to one questionnaire flag that questionnaire's saved findings as stale without invalidating other questionnaires.

Writer receives current approved aggregate findings across the authorized workspace, with questionnaire identity, population, purpose and values. Diagnostic views retain stale/unapproved records, while writing context filters them out. Simulation labels survive custom chart captions, interpretation insertion and real DOCX/PDF exports. Generated academic captions/source notes stay concise; full IDs and parameters remain in stored analysis provenance. Chart insertion preserves image aspect ratio. Quotation saves require verbatim supporting responses. Questionnaire instruments can be appended to existing Appendix destinations. UI removal archives rather than deletes; restore retains the original questionnaire identity.

## Architecture and database

RootCauseAnalysis.md identifies the confirmed defects and reused services. The existing statistical math, Google integrations, document services, exporters, authentication, workspace isolation, entitlements and credit controls remain in use. No package dependency or paid AI request was added.

Migration `20261228133401_QuestionnaireClassificationAndMappingReview` adds questionnaire simulation/population/purpose and question classification/mapping review metadata. Existing rows have conservative defaults. DatasetRevision is an optimistic concurrency token; no additional destructive schema operation is required. Migration/model checks use the design-time model; migrations execute only in isolated test stores. No production database update was run.

## Verification

Baseline logs and TRX files are preserved in `Baseline`. The recorded baseline build passed with zero warnings/errors; its full test run included a preflight timing failure (8,920 ms). Final counters and exact named outcomes are collected in `FinalTestResults.json`. Intermediate failures and logs are retained, including the EF bulk-insert regression, cross-questionnaire caption collision, empty-appendix payload and false broken-diagram classification for native statistical charts. Sandbox DPAPI failures were reproduced successfully in the normal user context without changing security assertions. The preflight timing failure recorded in the baseline also passed in the normal full run. No assertion was removed to pass them.

The exact requested restore-enabled build encountered restricted NuGet access. All eleven projects restored from the existing local package cache without new dependencies. The final build uses `--no-restore`; the complete solution test command uses `-c Release --no-build`. `model-consistency.log` records the EF model comparison.

Fixtures exercise a 150-response/35-item questionnaire plus an administrative field, original Q01/Q35 identity, 120/20/10 synthetic role distribution, missing values, written responses, repeated import, bulk approvals, manual mapping retention, two questionnaires with Q01, independent denominators, shared objective mappings, stale results, approved Writer context, cancellation, 10/35/100-item questionnaires and genuine DOCX/PDF exports carrying simulation labels. Existing statistical tests provide independent expected values and existing Google/security/citation suites remain in the full solution run. Artifacts are isolated and provenance-linked; they are not the original practical manuscript.

`RequirementToTestCoverage.csv` classifies T01–T55 by named evidence and limitations. Sample tables, charts and simulated exports are under `Artifacts`. Machine-readable summaries distinguish a test's outcome from unperformed acceptance.

## Acceptance

No signed-in WPF screenshots or Microsoft Word interaction were fabricated. Review RemainingIssues.md before practical use. In an isolated copy: import, confirm classifications/simulation, auto-map, bulk review, analyse the entire questionnaire, review individual results, approve selected findings, insert into an appropriate institutional section, save/reopen and inspect DOCX/PDF. Repeat with two independent questionnaires and confirm separate denominators and purposes. Do not treat requirements collection as successful evaluation or total submissions as unique participants.


## Status review on 2026-12-28

The phase already has implementation and isolated verification; it is not complete or release accepted. Completed work was preserved. Interactive manual acceptance is paused by user instruction until the Intelligent Research Alignment Engine and questionnaire generation functionality have been implemented. No additional interactive researcher accounts were created and no original researcher projects or existing interactive test database were changed during this review. No unrelated development phase was begun.

| Requested capability | Actual implementation status | Verification and limits |
| --- | --- | --- |
| Automatic questionnaire classification | Implemented as conservative local field classification with researcher override. | Administrative, demographic, screening and research-item classification fixtures pass. Original labels/values survive; arbitrary eligibility/consent wording still requires review. This classifies fields, not an unrestricted semantic interpretation of study design. |
| Automatic objective mapping | Implemented as local wording-overlap suggestions with confidence and explicit review. | Bulk-mapping fixture verifies suggestions, retained manual mappings, changed-meaning review and reopen. Semantic alignment and causal/study-design equivalence are not established. |
| Bulk mapping approval | Implemented. | Selected-item review, revision checks, classification override and persistence are tested. Live external resync acceptance remains pending. |
| Whole-questionnaire analysis | Implemented. | 10/35/100-item scenarios, unmapped items, written responses, missing/invalid responses and cancellation are tested without requiring a secondary variable. |
| Dynamic variable selection | Implemented for guided scope and method-dependent primary/secondary selections. | Desktop routing verifies secondary-variable requirements and guided scopes. Pairwise correlation and one-predictor regression remain the installed limits; no correlation matrix or multiple-predictor calculator is claimed. |
| Simplified statistical analysis | Implemented through guided actions, familiar method labels, requirements and batch item review. | Routing tests and existing independent expected-value statistical tests pass. General usability awaits manual acceptance. |
| Multiple independent questionnaires | Implemented. | Separate IDs, repeated Q01 labels, populations, purposes, revisions, denominators and stale-finding isolation are tested. Independent comparison rejects sample pooling. Total submissions do not establish unique participants. |
| Cross-questionnaire findings synthesis | Partially implemented. | Shared-objective review displays current approved evidence with population/purpose and compatibility warnings; explicit compatible-item comparisons retain independent summaries. Automated agreement/disagreement/contradiction interpretation remains incomplete. Shared mappings alone do not establish comparable evidence. |
| Research Writer findings integration | Implemented. | Current approved aggregate findings from independent questionnaires enter Writer context; stale/unapproved findings are excluded. Actual table/chart/interpretation insertion, instrument appendices and DOCX/PDF exports are tested. |
| Simulated dataset protection | Implemented for tested workflows. | Sticky simulation designation, legacy acknowledgement recognition, opt-in analysis and visible Writer/chart/export labels are tested. No claim is made that arbitrary mislabelled genuine/simulated data can be detected automatically. |

This continuation corrected the existing evidence collector's invalid tuple-key lookup and selection of the final full test run. UTF-16 build logs are now decoded correctly. It preserves earlier failures and selects `FinalComplete` rather than treating the earlier failed Writer fixture as the final outcome. Refreshed coverage and artifact summaries derive from actual retained TRX and artifact files, without changing acceptance classifications to conceal partial functionality.

Current targeted verification used existing Release outputs with `--no-build --no-restore`: questionnaire/statistics checks **16 passed**, and the separate Writer/export regression **1 passed**, zero failures/skips (`StatusReview/questionnaire-status-review.trx`, `StatusReview/writer-status-review.trx`). The existing desktop run after startup isolation passed **18/18**, including questionnaire routing; its evidence is in the citation continuation's `StartupIsolation/startup-isolation.trx`. These are separate runs, not a new combined solution run. The retained full questionnaire-phase run is **622/622** (573 application, 34 cloud, 15 desktop). No new full solution run was performed for this status review.

Outstanding startup issues are open requirements for final release acceptance: (1) background cache-cleanup database query failure before database initialisation completes; (2) EF Core default/sentinel warning concerning `ResearchWritingPreferences.ExplanationDepth`. Both require investigation and regression testing. The isolated launcher, data root, authentication controls and existing test database are preserved. Details are in `../Phase7E4B_Part1_CitationIntegrity/StartupAcceptanceNotes.md`.

Functional and verification limits in `RemainingIssues.md` remain applicable, including automated cross-questionnaire interpretation, original source response reconciliation, chart coverage and external/manual acceptance. This report does not certify the Intelligent Research Alignment Engine or questionnaire generation functionality.

## Recorded results

Final build evidence: `build-export-layout.log`; warnings: 0, errors: 0. Selected full test evidence: `FinalComplete`; 622 passed, 0 failed, 0 not executed, 622 total across 3 TRX files. These are the recorded outcomes, not a claim that unperformed practical acceptance passed. `FinalTestResults.json` retains all earlier runs.
