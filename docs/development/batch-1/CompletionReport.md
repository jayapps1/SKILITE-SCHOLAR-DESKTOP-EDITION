# Batch 1 completion report

## 1. Executive summary and readiness

Automated verification passed — manual acceptance pending.

Eight corrective items strengthen the existing research workflow without replacing established services. General assistant and Writer generation prompts exclude simulated approved statistics while labelled local simulation review/export remains available; whole-workflow freshness is shared with general context retrieval; prompts follow actual research disciplines; questionnaire data has an explicit instruction boundary; retrospective question proposals avoid presumed causality; context cannot return after a session change; the existing Analysis activity exposes automatic saved analysis before specialist configuration; and consolidated findings retain the questionnaire's original section headings.

Manual/live/visual acceptance is **PENDING**. This report does not classify the product as commercially ready or authorize a release. Batch 2 has not started.

## 2. Initial implementation audit

See ImplementationAudit.md for repository evidence, source causes, classifications and retained functionality. The initial source already implemented approved research alignment, many-to-many relationships, independent instruments, deterministic whole-questionnaire analysis, atomic persistence, findings review, dataset freshness, Writer readiness and return navigation. These were audited and retained rather than rebuilt.

Fresh unchanged baseline: **907 passed, zero failed, zero skipped**: application 790, desktop 83, cloud 34. The normal Windows profile was required by real DPAPI credential tests. Earlier sandbox/interrupted runs were not counted as successful baseline results.

## 3. Confirmed defects and source-code causes

| ID | Functionality / expected behavior | Previous behavior and verified cause | Correction and regression | Status |
|---|---|---|---|---|
| B1-01 | Generation excludes simulated statistical values while preserving labelled local review/export | General context legitimately retained labelled simulation summaries, but ResearchPromptBuilder and FormatReadablePreview also rendered their statistical values | Both provider prompt formatters exclude simulation values; section-specific Writer readiness remains strict. Local review/export summaries remain labelled. Batch1_GeneralAssistantRetainsLabelledLocalSimulationButExcludesItsValuesFromGeneration; Batch1_PromptAndWriterPreviewExcludeSimulatedApprovedFindingsAtTheirBoundaries; unchanged PriorityQuestionnaires_ApprovedWriterContextAcrossDatasets_SimulatedDocxPdfExports | Automated verification passed |
| B1-02 | Current approved findings retain valid calculation, review and parent provenance | General summaries checked dataset/canonical integers but missed same-revision source/review changes and missing aggregate parents | Existing calculation/review authority is shared through IsCurrentAsync with owned parent identity checks. General summaries mark affected children stale and reject mismatched embedded workspace/instrument identity. Batch1_GeneralEvidenceSummaryHonoursWholeAnalysisFingerprintsAndParentProvenance (four cases) | Automated verification passed |
| B1-03 | Academic context follows the actual discipline and section | Main prompt always called itself software-engineering; prompt/Writer preview used software-default document-purpose guidance; Starter warned every discipline about a missing software solution | Reuse ResearchDecisionGovernor's discipline decision in Starter and both prompt paths; add template/section, objective/question and natural paragraph guidance. Batch1_UnspecifiedDisciplineDoesNotAcquireSoftwareImplementationRequirements (proposal/report); Batch1_StarterOnlyRequestsSoftwareSolutionContextForASoftwareStudy (education/software) | Automated verification passed |
| B1-04 | Imported instrument/analysis content remains reference data | System rule explicitly enumerated literature/project/template blocks but omitted questionnaire metadata/findings | Explicit all-context untrusted-data rule including questionnaire labels, interpretations, custom fields and embedded delimiters. Batch1_ImportedQuestionnaireInterpretationsAreDataAndNeverSystemInstructions | Automated verification passed |
| B1-05 | Proposed research questions disclose collection stage and avoid unsupported causal assumptions | Multi-item suggestion branch omitted the retrospective disclaimer and framed questionnaire themes as influences on outcomes | Common retrospective disclaimer for both branches; neutral pattern/research-purpose framing. Batch1_InstrumentDerivedQuestionsDiscloseCollectionStageWithoutAssumingCausality (one/two items before/after collection) | Automated verification passed |
| B1-06 | Context remains within the initiating unlocked session | Engine checked authentication at entry but returned after asynchronous services without checking the initiating researcher/session | Capture researcher and session, observe cancellation and reject lock/sign-out/account switch/replacement session before returning. Batch1_ContextCannotReturnAfterItsResearcherSessionChanges (four cases) | Automated verification passed |
| B1-07 | Four understandable activities lead to automatically saved analysis | Main navigation omitted Analysis; its retained panel foregrounded specialist scope controls and the transient legacy command | Expose existing Analysis route; saved whole-questionnaire command first; specialist controls in a collapsed expander. Batch1_PrimaryAnalysisNavigationUsesSavedWholeWorkflowWithoutSpecialistConfiguration plus existing headless workflow regressions and WPF compilation | Automated verification passed; visual acceptance pending |
| B1-08 | Consolidated findings follow original questionnaire sections | Review grouped only analytical categories; saved child JSON preserved question wording but not section headings | Add an optional section-heading field to existing child metadata and the finding DTO; group the existing review view by section, retaining independent analytical categories. Batch1_WholeAnalysisRetainsOriginalInstrumentSectionsAcrossDatabaseReload and the expanded primary-navigation/grouping command test | Automated verification passed; visual acceptance pending |

## 4. Corrections implemented

All changes are within the desktop solution's existing Infrastructure, Desktop and test projects. No parallel research database, placeholder service, new provider, unsupported statistical procedure or speculative commercial feature was introduced. The questionnaire and context changes remain offline deterministic operations. No AI call is needed to load approved objectives, count responses, check fingerprints, calculate tables, generate ordinary charts or save findings.

## 5. Research alignment improvements

Existing canonical objectives/questions, explicit many-to-many links, archived identity protection, impact review and researcher support decisions are retained. Questionnaire-derived suggestions remain proposals requiring review; post-collection proposals are consistently labelled retrospective/exploratory. No approved objective/question or manuscript was automatically replaced. The new prompt rules preserve the distinction between objectives, academic research questions and instrument items and prohibit achievement claims based solely on mappings.

## 6. Questionnaire workflow improvements

Primary navigation now presents Questionnaires, Responses, Analysis and Research Findings. The primary Analysis action uses the existing complete coordinator, saves automatically and opens findings grouped by the instrument's original section. Section headings for new runs are preserved in the existing child JSON alongside original question wording. Analytical categories remain independent. Legacy metadata without a stored heading falls back to the available instrument heading/category; no unavailable historical heading is reconstructed. Selected-objective/item/section and specialist tools remain inside advanced controls. Independent instruments keep their populations, datasets, mappings and saved findings. ResearchRulesAndCoverage.md identifies the retained import, classification and review authorities.

## 7. Statistical validation and reconciliation

Existing calculators remain authoritative for categorical frequencies, ordinal/Likert summaries, numeric descriptions, multiple responses and written-response review. This batch changes evidence eligibility/freshness rather than mathematical formulas. Missing/invalid/excluded answers, possible duplicates, consent/routing and denominators remain covered by existing regressions.

The historical 133/150 discrepancy is **unresolved: original source/import history unavailable**. Synthetic reconciliation fixtures cannot diagnose its historical cause. This is a missing-evidence investigation, not a confirmed import defect. No private respondent database was opened to manufacture a diagnosis.

## 8. AI prompt and research context improvements

Simulation-value exclusion applies to both provider prompt-formatting boundaries, including requests without a Writer section. Labelled local simulation summaries and explicit simulated exports remain available under their existing contracts. Whole-workflow findings must have current owned aggregate provenance. Local source values are read only to recompute existing fingerprints and are not serialized into provider summaries. Current research data is reloaded through existing services; historical calculations remain immutable.

Prompts explicitly treat imported questionnaire wording, labels, interpretations, custom fields and embedded delimiters as untrusted data. Template semantics remain authoritative; the new guidance does not impose fixed chapter numbering. Existing retrieval relevance, citation identities, token budgeting and whole-finding omission remain intact. A prompt contract test verifies policy construction and separation; it does not certify the behavior of every external model against arbitrary injections.

## 9. Research Writer integration

Writer continues to use the existing research-context snapshot and section evidence readiness. Its readable context applies the same simulation boundary and discipline-aware document-purpose directive as the main prompt. Existing current-approved selection, explicit continue-without-findings, saved tables/charts/provenance and return-to-section behavior remain covered by regression. Manuscript insertion and researcher acceptance remain explicit operations.

## 10. UI/UX simplification

The existing Analysis panel is reused. Its primary action performs whole-questionnaire analysis and automatic saving. Detailed scope/population/method settings are optional. A short workflow line states Import Questionnaire → Analyse Questionnaire → Review Findings → Use in Research. Existing resources, wrapping, keyboard access keys, progress, cancellation and findings review controls remain in use. XML/WPF compilation and headless commands are automated checks; layout, light/dark themes and accessibility still require interactive acceptance.

## 11. Academic writing corrections

Added guidance requires paragraph-level argument development, natural transitions, precise discipline-appropriate terminology and preservation of citations, uncertainty and limitations. It discourages mechanical ordinal introductions and unsupported causal language. Results/discussion/conclusion/recommendation guidance uses approved current genuine evidence and acknowledged gaps. No live generated manuscript was evaluated in this batch; actual prose quality remains an acceptance observation.

## 12. Security and research integrity

The engine rejects a changed or locked session at its final return boundary, including a replacement session for the same researcher. Existing ownership checks and protected credential services are retained. No cryptographic implementation, credential protection or authentication mechanism was changed. No confidential responses, complete provider prompts, real tokens or credentials were added to documentation/logging. Automated fixtures contain synthetic data and test-only identities. No paid provider request, live Google mutation or message to a third party was made.

## 13. Database changes and migration safety

No entity, EF configuration, model snapshot or migration changes are required. An optional section heading is added to existing child-run JSON and the application finding DTO; old JSON remains readable. Existing tables and immutable run history remain in place. Parent/source validation is read-only. Final EF model verification and persistence/migration regressions are recorded in Verification.json after execution. EF tooling uses an explicit disposable design database path and never updates an original researcher database.

## 14. Files modified and maintainability

The change set consists of the existing questionnaire manager/workflow ViewModels and two XAML panels; the finding application contract; the context engine, prompt builder, readable-context formatter and Starter context service; ResearchIntelligenceService; three QuestionnaireWorkflowService partials; three targeted test files; the README; and this batch's audit, acceptance guide, research rules, report and verification records. The exact reviewed file list and source hashes are recorded in Verification.json. XML documentation explains the shared freshness contract and section provenance; concise comments explain local-only fingerprinting, simulation boundaries, discipline-sensitive warnings and session revalidation.

## 15. Automated tests

Baseline: 907/907 passed, no failures/skips. New defect reproduction against the original implementation: 15 failed, 2 passed. The first corrected application run passed 16/17; its classification fixture was then corrected to set ClassificationConfirmed so it changes the effective reviewed role rather than an ignored unconfirmed hint. No existing test or threshold was removed or weakened. Two additional preview assertions cover discipline-aware Writer formatting.

The first candidate passed all 18 new targeted cases, but its complete regression finished with **924 passed, 1 failed, zero skipped**: the existing labelled-simulation review/export contract that blanket context exclusion broke. The implementation was corrected to retain labelled local summaries and apply the empirical restriction at both actual provider prompt boundaries; the existing regression remains unchanged. The new general-context case verifies both preservation of local simulation provenance and exclusion of its values from generated prompts. Two further cases cover discipline-appropriate Starter warnings, and one covers original section history.

The corrected candidate passed **22 focused checks**, zero failed/skipped: 21 application cases (20 new cases and the unchanged simulation/export regression) plus one new desktop command/grouping case. Its unfiltered regression passed: **928 passed, zero failed, zero skipped** (810 application, 84 desktop, 34 cloud). All 907 exact baseline case names were retained, with 21 additional executed cases. All 16 frozen source/test/XAML hashes matched after verification. The cloud project has no matching focused cases; zero-match targeted output is not counted as executed coverage. Raw TRX/logs remain in ignored TestOutputs/Batch1, not in the public repository.

## 16. Release build

The corrected candidate's fresh full solution Release build with --no-restore **passed with zero warnings and zero errors**, exit code 0. Its fresh EF model check reports **no pending model changes**, exit code 0. Actual log/TRX hashes, suite times and source hashes are recorded in Verification.json. EF tooling uses the disposable design-only path. No prior checkpoint build is substituted for this batch's build.

## 17. Manual acceptance

**PENDING**. ManualAcceptance.md covers scenarios A–H plus simulation/session integrity using the existing isolated launcher. No interactive WPF acceptance, live provider acceptance or visual/theme approval is claimed from automated tests. Original research workspaces and the existing isolated launcher remain unchanged.

## 18. Git checkpoint and remote backup

Root: D:/SkiliteScholarDesktop. Origin: https://github.com/jayapps1/SKILITE-SCHOLAR-DESKTOP-EDITION.git. Verified visibility: public; default branch: main. Visibility, ownership, permissions and protection settings were not changed. Public backups expose source/IP under the user's explicit source-backup authorization; private researcher data and credentials remain excluded.

Branch: checkpoint/desktop-research-workflows-20261229. Initial local/remote commit: 9d122b0bb02f48ff51a96d9031ca1e25d3d00fa1, clean, ahead/behind 0/0. Pre-implementation backup: 6c0c0ff4cd71340ac019771326857d616188e3a6, pushed and authenticated remote hash verified before production-source correction. Final implementation commit: 79ad3131dc57b495a30b6767a6bcd145ac8a79bd. The push succeeded and authenticated git ls-remote returned the identical feature hash. The feature tree was clean with ahead/behind 0/0. GitVerification.json records this observed receipt. The receipt and completion report are backed up in a documentation-only follow-up; its later final HEAD and authenticated remote equality are recorded in ignored TestOutputs/Batch1/GitVerification.final.json and the completion response. All 16 verified source hashes remain unchanged in that follow-up.

Only reviewed source/tests and sanitized documentation were staged. Generated logs/TRX, test data, databases, profiles, credentials, local caches and sensitive research content are excluded. No force push, reset, clean, history rewrite, main merge, production release or Java-repository operation occurred. Main remains 12c15a4d364251e6bfea697b48e0c270c8dc9d37 locally and remotely; the documentation follow-up is also checked after its push. The Java repository has not been modified or used.

## 19. Remaining issues and limitations

- Researcher-led WPF/live/visual acceptance remains pending.
- Historical 133/150 reconciliation needs the original evidence and import decisions.
- QA-33 cache cleanup initialization and QA-34 EF preference default/sentinel remain previously documented investigations, not fixes claimed by this batch. No compiler/model warning is inferred to resolve their runtime reports.
- Deterministic wording-based classification/mapping and section-purpose matching remain conservative suggestions, not semantic proof or methodological sufficiency. Researchers retain substantive academic decisions.
- Context assembly must read the local response graph to validate fingerprints; production-scale performance remains a manual/load-testing observation. No production-scale speed claim is made.
- Existing cross-process SQLite contention/retry and partial report insertion recovery limits remain under prior documentation. This batch does not claim to close the complete QA roadmap.

## 20. Recommended next corrective batch

Complete the isolated acceptance guide, collect exact failures and prioritize the resulting confirmed corrections. Retain diagram simplification/integration, image placement, institutional template extraction/sync, figure/table numbering, bibliography formatting, export layout and advanced document-wide coherence for the subsequent consolidated corrective batch. Do not start Batch 2 or declare release readiness automatically.
