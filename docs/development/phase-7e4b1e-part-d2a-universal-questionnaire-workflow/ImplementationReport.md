# Phase 7E.4B.1E Part D.2A — Universal questionnaire workflow

## A. Executive summary

IMPLEMENTED AND AUTOMATED VERIFICATION COMPLETE — MANUAL ACCEPTANCE PENDING.

The ordinary workflow is create/import questionnaire → Analyse Entire Questionnaire → review actual consolidated results → approve appropriate findings → use approved current evidence in Research Writer. Existing services, identities and authentication/data isolation remain authoritative. No later specialist phase was started.

## B. Baseline

Root `D:/SkiliteScholarDesktop`; branch `checkpoint/desktop-research-workflows-20261229`; origin `https://github.com/jayapps1/SKILITE-SCHOLAR-DESKTOP-EDITION.git`. Starting HEAD `26eabe03077c73e8e050eacc72aeadf29f5d32c9` is the documentation follow-up to D.2 feature `c77a48c15c0c6ab6c406f194f3f0b42805c72e90`. Initial authenticated fetch matched with zero divergence and a clean tree. All 53 D.2 source hashes matched. A fresh complete Release build passed with zero warnings/errors, EF was consistent, and all 864 baseline tests passed (760 application,70 desktop,34 cloud) before feature source changes. Earlier failed build/timing attempts remain recorded; no previous-phase result was substituted for current testing.

## C. Existing usability findings

The baseline calculator already supported entire-questionnaire descriptive summaries, but ordinary manager controls exposed advanced scopes and transient per-item results. Complete automatic persistence, consolidated review and a Writer readiness/return path were missing. See ExistingWorkflowAudit.md for retained components and corrections.

## D. Universal research workflow

The new coordinator validates ownership/eligibility, loads existing historical projections, reuses conservative classification/mapping suggestions and invokes existing calculators without AI. Ordinary analysis requires no objectives, research questions, variable or method selection. Advanced tools remain available. Independent instruments retain independent provenance and denominators. No inferential method is selected indiscriminately. Non-questionnaire methodologies remain valid. UniversalResearchArchitecture.md describes source identity and explicit limits.

## E. Findings and persistence

One transaction saves the complete aggregate and source-bound item findings using existing ResearchAnalysisRuns; no schema migration is needed. Tables, chart specifications, counts, limitations, descriptive drafts, reviewed relationship IDs and simulation provenance persist. Repeated current requests reuse saved results. Academic-only changes can reuse unchanged calculations. Changed responses/context invalidate current approval without deleting historical values. Consolidated WPF review supports edits, exclusions and explicit bulk approval; automatic save does not grant academic approval.

## F. Research Writer integration

Lightweight section/template/purpose/methodology readiness pauses the original writing action when evidence needs analysis/review. Navigation saves manuscript edits and returns to the original owned section without automatic paid generation. The existing context/Writer pipeline includes only relevant current approved genuine finding IDs. Explicit continue-without-findings removes questionnaire statistical context. Budget pressure omits whole findings visibly. Supported explicit insertion reuses existing report tables/charts/interpretation and preserves manuscript text/provenance; full report assembly is deferred.

## G. Verification

Fresh full solution Release build: passed, zero warnings/errors. Fresh unfiltered regression: **907 passed**, zero failed/skipped. 790 application; 34 cloud; 83 desktop. All 864 exact baseline case names are retained; 43 additional executed cases, including parameterized cases. All 38 changed/new source/test/WPF hashes match before/after verification. EF reports no pending model changes; historical migration and legacy saved-result regressions pass with no new migration. Coverage CSV maps 69 requested behaviors to actually executed cases, distinguishing backend integration, retained regressions and command transport doubles.

CrossDisciplineVerification.json maps six discipline fixtures plus non-questionnaire research and ten requested workflow scenarios. Composition of existing import/sync/export, real coordinator and headless commands is identified honestly; these are not ten interactive app runs. Original Writer/context integration uses mocked providers and verifies real saved values, unapproved/stale exclusion, whole-finding budget omission and one original generation request. Fault injection proves atomic rollback/retry; real synthetic database reload verifies persistence. Deterministic operations make zero AI calls. No original researcher database was migrated or modified. No app window, new researcher account, live Google action or paid AI request occurred.

Measured synthetic whole-analysis calls (excluding setup): Engineering 52.47 ms, Environmental studies 87.61 ms, Marketing 40.37 ms, Social science 53.42 ms, Agriculture 54.28 ms, Education 28.53 ms. These are small local fixtures, not production scale, provider latency or visual performance certification. The unchanged baseline cold-start timing investigation remains open in RemainingIssues.md. FinalTestResults.json records exact suite times/log hashes; IntermediateVerification.json preserves unsuccessful candidates and corrections.

Reproduce: `dotnet build SkiliteScholar.sln -c Release`, then `dotnet test SkiliteScholar.sln -c Release --no-build --no-restore --settings docs/development/phase-7e4b1e-part-d2a-universal-questionnaire-workflow/Verification.runsettings`. Real Windows DPAPI regressions require the normal Windows profile. All databases used for these tests are disposable synthetic fixtures.

The resumed full regression completed with exit code 0 in `FinalResumedComplete`; all 864 baseline names and all 43 added D2A cases were verified directly against the final TRX files. An earlier resumed attempt ended without an application TRX and was not counted. The repeated Release build passed with `--no-restore` after an approved normal-profile restore: the initial sandbox restore was blocked by socket permissions, and normal-profile compilation could not overwrite a sandbox-created Desktop obj artifact. The successful final compilation used those restored packages inside the sandbox. These environment failures and log hashes are retained in IntermediateVerification.json and FinalTestResults.json. No source, assertion, threshold, test runner setting or migration changed during this resumption. The EF command used an explicit disposable design-only database path and performed no database update.

## H. Practical testing

Manual/live/visual acceptance remains PAUSED / PENDING; no screenshots were fabricated. The unchanged existing isolated launcher, separate data root, database and authentication are preserved. ManualAcceptanceChecklist.md provides exact launcher steps and remaining researcher actions.

## I. Git verification

The reviewed feature checkpoint `7ff2145696999a65a6636456c75f27bff64bf0f8` (`feat: complete universal questionnaire analysis and Writer evidence workflow`) was committed and pushed to the existing `checkpoint/desktop-research-workflows-20261229` branch. Its parent is `26eabe03077c73e8e050eacc72aeadf29f5d32c9`. The checkpoint contains 61 reviewed files: 38 frozen source/test/WPF files, 22 sanitized documentation/evidence/settings files and the transient WPF project ignore rule. All 38 current source hashes still match. The authenticated post-push `git ls-remote` returned exactly `7ff2145696999a65a6636456c75f27bff64bf0f8`; the tree was clean with zero ahead/behind. Main remains `12c15a4d364251e6bfea697b48e0c270c8dc9d37` locally and remotely.

GitVerification.json records the actual observed feature receipt. This report and receipt are committed in a documentation-only follow-up; its final hash and remote equality are recorded in the completion response and ignored GitVerification.final.json. No verified source bytes change in that follow-up. Only the explicit reviewed whitelist was staged; no private databases, profiles, credentials, raw logs or test artifacts were published. No force push, history rewrite, main merge, Java change, deployment or production release occurred. Manual acceptance remains paused.

## J. Remaining issues

QA-33, QA-34 and the historical 133/150 discrepancy remain unresolved. No whole roadmap issue is closed by a limited integration. Conservative semantic/readiness limits, partial report insertion recovery and manual acceptance are documented in RemainingIssues.md. No Java changes, main merge, force push, deployment or production release.
