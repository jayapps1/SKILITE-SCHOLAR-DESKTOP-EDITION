> Archived development report. Source: `TestOutputs/Phase7E4B1E_PartA_ResearchAlignment/ImplementationReport.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Phase 7E.4B.1E — Part A: Research Starter and alignment

**Production planning/review functionality implemented; overall Part A is PARTIALLY IMPLEMENTED, with manual acceptance paused and specific limits below.** This is not certification of the complete research-intelligence workflow or readiness to release all three parts. No original researcher project, profile or interactive testing database was modified. No questionnaire generation, Google publishing, new statistical engine, Diagram Studio work, deployment or Java/React change was performed.

## 1. Initial architecture assessment

The starting tree was already extensively dirty. HEAD and exact initial status are retained in `head-start.txt` and `git-status-start.txt`. Existing Starter objectives/questions already have stable GUIDs and many-to-many links, manual input, custom fields, governed decisions, revisions, transaction/concurrency controls and context services. Questionnaire classification, independent datasets, mapping approval, revisions, simulation and approved statistical context were reused. `ArchitectureMap.md` identifies the new gaps and extension points. No applicable repository/parent AGENTS.md was found.

The fresh baseline Release solution build passed with zero warnings/errors. Its sandbox test run encountered two Windows DPAPI failures; a separate normal-user-context full run passed **573 application + 34 cloud + 18 desktop = 625**, zero failures/skips. This is a new full baseline run, not a retrospective addition of the earlier independent 622-test questionnaire run and 18-test desktop run. All intermediate logs/TRX remain available.

## 2. Existing functionality reused

The canonical Starter, questionnaire workbench, local classification/mapping review, statistical engine, findings approval, revision-based staleness, template identities, Writer context/prompt builder, integrity dashboard, AI abstraction, authentication, workspace authorization and DI remain authoritative. New alignment entries extend these systems; they are not a replacement Starter or parallel questionnaire manager. No new package dependency was introduced.

## 3. Intelligent Research Starter

**IMPLEMENTED — MANUAL ACCEPTANCE PENDING.** A grouped expander in the existing Starter offers manual, assisted and existing-project planning modes, task selection, local/optional-AI review, editable recommendation text, individual approval/rejection, source selection and clear busy/cancel status. Tasks cover aim, objectives, academic questions, combined objectives/questions, selected-component review, methodology, populations, instruments, questionnaire-first review and missing-alignment checks.

The existing manual fields and custom fields remain. Pending forms must save successfully before recommendation operations. A separate manual-impact action retains unsaved edits while reading saved dependencies. New edits made during an approval are retained instead of being overwritten by the post-save reload. Replacement requires explicit approval/impact review; no success is reported before persistence. Interactive accessibility, layout, themes and racing navigation/edit acceptance remain paused.

## 4. Bidirectional relationships

**IMPLEMENTED AND AUTOMATICALLY TESTED for the named canonical relationships; PARTIALLY IMPLEMENTED for the complete generalized relationship experience.** Objective/question links use existing stable identities and support many-to-many associations. Item mappings continue to use canonical objective/question/template GUIDs. Instrument plans carry many objective/question IDs and an explicit optional questionnaire link. Evidence requirements identify their objective. Current finding projections retain linked objective/question IDs. Proposal entries retain source/target identity, explanation, method, input fingerprint, confidence category, review status and optimistic version.

Existing canonical relationships are preserved when content is edited without an explicit replacement list. Reordering display positions does not change planning identity or the metadata fingerprint. Suggested, approved, manual, rejected, review-required, outdated and superseded states are represented; the complete matrix and a general arbitrary-edge editing interface remain outside this Part A UI. Institutional-section links are retained by ID; exhaustive section navigation is not certified.

## 5. Questionnaire-first planning

**IMPLEMENTED AND AUTOMATICALLY TESTED for named rules and privacy boundaries.** Planning reads every active authorized questionnaire's wording, sections, type/options, purpose, population and existing mapping identities. It excludes administrative, demographic, screening, excluded and potential-PII items from academic construct generation. Supported wording is clustered into construct-level proposals rather than one academic question per questionnaire item. Original questionnaire wording and identifiers are never rewritten by this workflow.

Only a collection-started boolean is needed from respondents. No response values or respondent identities enter the planning projection or provider prompt. Recommendations made after collection are explicitly retrospective/exploratory proposals and cannot be silently installed as original objectives. General semantic clustering beyond the documented vocabulary remains limited.

## 6. Semantic recommendation

**PARTIALLY IMPLEMENTED.** Local construct vocabulary complements lexical overlap, including challenges/discrepancies and usability/ease relationships. Explanations and non-probabilistic confidence categories require researcher review. Context includes the documented scope, methodology, population, purpose and dataset revision. Pre-use or undocumented-stage responses cannot be approved as post-use evaluation mappings merely because a provider reports confidence.

Optional AI generates typed proposals through the existing provider abstraction after explicit transmission approval. Invalid/unauthorized IDs and endpoint types are rejected before saving proposals. Mocked provider tests establish orchestration, not real semantic quality. No planning-component embedding index was added or silently generated; existing document embeddings are not falsely treated as validated planning matches. Arbitrary contradictions, causality and academic equivalence are not universally solved.

Final privacy hardening excludes approved finding components (including outcome-bearing titles) and ownership/session IDs from the optional provider payload. Document/implementation stages remain in planning context and its revision fingerprints. The mocked-provider fixture checks that a locally available favourable-finding sentinel, private row code and researcher-identity field are absent from the actual provider prompt.

Domain safeguards distinguish baseline assessment from post-use evaluation. Generic assessment of existing services does not require a software implementation or post-use intervention. Usability and explicitly post-use/implemented-intervention objectives retain the post-use evidence guard. Missing administration-stage documentation is review-required; an explicitly pre-use instrument supporting post-use evaluation is a serious inconsistency. Named business-baseline and unknown-versus-pre-use regressions cover these distinctions.

## 7. Multiple-questionnaire integration

**IMPLEMENTED AND AUTOMATICALLY TESTED for named workflows.** The projection considers all active questionnaires within the authorized workspace and preserves each GUID, population, purpose, revision, original item identity, simulation label and approved mappings. Repeated Q01 labels remain independent. No responses or denominators are pooled. Existing questionnaire analysis and unrelated-finding revision behavior remain in the full regression suite.

The legacy workbench remains authoritative for importing, synchronizing and editing datasets. Alignment history captures the instrument structure before `SaveQuestionsAsync` changes wording/options/mappings; it does not copy respondent answers. Comprehensive historical capture across every external sync/import route remains a limitation.

## 8. Instrument recommendations

**IMPLEMENTED — MANUAL ACCEPTANCE PENDING.** Durable plans describe instrument type, population/evidence corpus, purpose, objective/question IDs, constructs, stage, rationale and limitations. Local recommendations include survey/interview plans, interviews, document analysis, observations, experiments, design artefacts, implementation verification and evaluation/usability protocols as indicated by documented purpose. Technical/literature/qualitative objectives are not forced into questionnaires.

Researchers can approve/reject recommendations, edit plan details, add a custom plan, link an existing questionnaire and propose compatible combined plans. Combination rejects differing types, populations, collection stages or questionnaire links, retains source plans and creates a new proposal. It never merges samples. Part B can read approved typed plans. This UI does not generate full questionnaires or publish instruments. It is not an exhaustive recommendation taxonomy for every discipline-specific instrument.

## 9. Evidence planning

**PARTIALLY IMPLEMENTED.** Objective-linked evidence requirements and approved instrument plans are durable. The summary distinguishes objectives with approved plans from those still requiring planning. Existing datasets/approved findings remain separately identifiable. Technical objectives recommend appropriate artefact/verification evidence; evaluation requires appropriate stage context. A planned instrument never marks an objective achieved.

A full dedicated evidence-lifecycle evaluator covering every collected/analysed/sufficient/achieved state and arbitrary non-questionnaire evidence is not implemented. General objectives and hypotheses continue through the existing manual/custom-field/governed planning facilities; no dedicated automatic hypothesis-generation or hypothesis-to-instrument editor was added.

## 10. Alignment validation

**PARTIALLY IMPLEMENTED.** Deterministic audit covers missing planning components as recommendations, exact duplicate objectives, unlinked academic questions, grouped unmapped-item warnings, missing instrument populations, wording/construct scope-review cues, some methodology/instrument conflicts, technical-opinion limitations, evaluation-stage inconsistencies and dependencies needing review. Optional hypotheses/questions are not made universal blocking requirements. Warnings are grouped per instrument and the integrity integration caps supplemental issues.

Findings identify a component/destination and explain an action in ordinary language. The full matrix, exact control-level navigation for every issue, arbitrary semantic contradictions, robust near-duplicate detection and comprehensive unsupported-claim analysis remain incomplete.

## 11. Revisions and change impact

**IMPLEMENTED AND AUTOMATICALLY TESTED for persistence, stale checks and named changes; PARTIALLY IMPLEMENTED for exhaustive impact/restoration.** Impact previews query actual objective/question links, item mappings, questionnaire IDs, approved finding links, institutional section IDs and instrument dependencies. Counts do not infer links in untagged prose. Decisions and canonical plan changes commit with snapshots in the same transaction.

The manual save path also requires a current impact fingerprint for alignment-managed protected content, or Ready plans after collection. Collected-data amendments need an explicit prospective/corrective/exploratory reason. Affected mappings require review and only affected questionnaire revisions advance, retaining response rows and historical findings. Entry-specific dependency fingerprints include relevant context and isolate unrelated questionnaires. Stale recommendation versions and previews are rejected. No accepted chapter is regenerated.

Planning revision history is inspectable in storage/tests; a dedicated revision-restoration UI and exhaustive reverse impact navigation are not implemented. Broader multi-process/cross-view concurrency acceptance remains pending.

Stale approval remains blocked, while a current authorized review can reject an outdated or orphaned proposal without applying its historical endpoints. That discard path has regression coverage. Pending recommendations currently require regeneration after a whole-plan fingerprint change; a dependency-selective pending refresh is incomplete.

Stored researcher-established demographic mappings are excluded from automatic recommendation inputs but included in dependency counts. Objective and questionnaire impact queries use the actual stored mapped-item identities rather than only the research-item planning projection. Institutional-section counts currently derive from questionnaire/template mappings; generalized direct-section and parent/revision impact propagation remain incomplete.

## 12. Research Writer context

**IMPLEMENTED AND AUTOMATICALLY TESTED for the named integration.** The Context Engine, readable preview, context revision hash and actual prompt builder include current approved evidence/instrument plans. Rejected, pending and dependency-stale recommendations are excluded from authoritative supplemental context. Plans are explicitly distinguished from completed work; links to simulated questionnaires retain simulation labels. Existing canonical Starter context, questionnaire metadata and current approved findings continue through their established services.

Supplemental plans participate in the token budget; an oversized supplement is omitted with a notice rather than truncating away limitations. The integrity dashboard receives local alignment findings. The integration test checks actual prompt inclusion, rejection exclusion, zero local AI usage and retained manuscript content. No general Writer redesign was performed.

## 13. AI providers and credit management

**IMPLEMENTED AND AUTOMATICALLY TESTED for orchestration; live provider/model quality and billing acceptance remain pending.** All optional requests use the existing generation service and its configured routing, authorization, quotas and accounting. Workspace gates prevent concurrent duplicate calls within the desktop process. Durable successful-generation receipts and decision keys preserve deduplication across service recreation and retain manual/rejected decisions.

The Starter resolves and displays the research-assistant task route/profile/model, pins that reviewed route in the request and requires refreshed provider information before optional generation. Refresh clears transmission consent. Irrelevant component selections are normalized away for generation-task identity.

Failures/invalid IDs/cancellation do not commit proposals. Explicit retries after failed provider work remain possible; no claim is made that a provider refunds a failed/cancelled call. Planning text is treated as untrusted data, identifiers are workspace-validated and respondent rows are not transmitted. `AIUsageVerification.md` documents the boundary. No paid AI or embedding call was made in tests.

## 14. Database changes

**IMPLEMENTED AND AUTOMATICALLY TESTED.** Migration `20261228175107_AddResearchAlignmentPlanning` adds two planning/history tables and indexes. Existing model identities, datasets, mappings, responses and migration history remain. Entry versions are optimistic concurrency tokens. The upgrade regression starts at the previous questionnaire migration and checks preserved records after applying the additive migration. EF's model-only check reports no pending changes. See `MigrationVerification.md` and exact TRX.

## 15. Security and isolation

**IMPLEMENTED AND AUTOMATICALLY TESTED for named authorization and input boundaries.** Service entry points authorize an authenticated/unlocked owner, scope queries by workspace/researcher and recheck identity before writes. Workspace status participates in preview fingerprints. Foreign/unknown workspace and generated component IDs are rejected. Existing auth, entitlement, credit and provider services remain in place; no security assertion was weakened.

All fixtures use synthetic isolated stores. The user closed the running isolated acceptance app normally to release build files; its launcher, data root, authentication and existing database were preserved. No new interactive account was created. No original project/profile migration, commit or push was performed.

## 16. Project and discipline coverage

**PARTIALLY IMPLEMENTED / VERIFIED.** Rules do not gate by a software-only catalogue or chapter number. Named fixtures cover business/customer satisfaction, agricultural stakeholders, engineering/design, implementation, qualitative interviews, literature/document research, experiments/observations and attendance/usability wording. Existing template/document-stage suites remain applicable.

This is not exhaustive certification of every installed discipline, institutional template, renamed section, health study design or external model. `ProjectTypeCoverage.csv` states named evidence and limits. Researcher-supplied institutions, populations and research stages are preserved rather than invented.

## 17. Automated verification

Exact counters and outcomes are in `FinalTestResults.json`; T01–T50 mapping is in `RequirementToTestCoverage.csv`. Focused runs are separate from full solution runs. Build logs retain an initial test-code compilation correction, a file-lock build failure caused by overlapping baseline tests, and the new Writer-prompt assertion failure. The missing prompt integration was fixed while retaining its assertion; no prior meaningful assertion was removed.

The final result is recorded in `VerifiedResults.md` after completion of the full Release run. Original-questionnaire and citation regression outcomes are included there via the unfiltered suite. No interactive pass is inferred from these results.

`FinalCurrent` retained one preflight timing failure (6,354 ms against the unchanged 5,000 ms assertion). Investigation found unnecessary full alignment metadata projection in the preflight integrity path for workspaces without questionnaires/planning entries. That path now reuses the already-loaded canonical Starter with the same audit rules; instrument-aware workspaces retain the full review. The unchanged preflight test and full instrument-aware Writer/integrity test then passed together (2/2). The subsequent full run is recorded separately as `FinalAfterPreflight`; see `PerformanceInvestigation.md`. No project-parallelism setting or assertion was relaxed.

## 18. Remaining limitations

`RemainingIssues.md` is authoritative for uncompleted acceptance and scope limits. Part A is not a validated semantic research adviser for every study. The explicit partial items above must not be relabelled complete by passing mocked tests. The two startup defects and other existing defect registers remain open for separate work.

## 19. Manual acceptance

**PAUSED BY USER.** `ManualAcceptanceChecklist.md` records the deferred workflow. No signed-in WPF screenshots, Word interaction, accessibility pass, original-data reconciliation or practical semantic-quality assessment was fabricated. Comprehensive acceptance will follow the user's alignment-engine/questionnaire-generation sequence.

## 20. Readiness for Part B

Approved instrument plans and stable planning IDs are available for later consumption. The complete matrix, full questionnaire generation, publishing and later Writer improvements were not begun. Part B can build on these foundations, but Part A's partial functional/impact/semantic coverage and paused acceptance are not a release certificate. Do not certify the complete intelligence workflow or regenerate original research from these automated results.

## Final verification recorded on 2026-12-29

The completed unfiltered `FinalDomainVerified` run records **595 application + 34 cloud + 18 desktop = 647 passed, 0 failed, 0 skipped**. This is one actual complete run, not a combination of focused or historical totals. Its 22 new alignment cases include the domain-stage safeguards, legacy demographic impact counts, privacy/provider boundaries, stale/orphaned rejection, persistence, upgrade preservation and actual Writer/integrity integration. The final recorded Release solution build (`build-final-domain-ready.log`) passed with **0 warnings and 0 errors**. The model check reports no pending EF changes.

The application run spanned the paused session and completed on resumption without stopping or restarting its process. Its recorded elapsed time is **4 h 56 m**, with several hours-long individual case durations. These timings are retained and do not establish normal runtime or a performance improvement. Earlier complete/focused runs and the 6,354 ms preflight timing failure remain independently recorded. No assertion, timing threshold or project-parallelism setting was weakened.

`FinalTestResults.json`, `ResearchAlignmentTests.json`, `RequirementToTestCoverage.csv`, `source-manifest.json` and `VerifiedResults.md` contain the collected evidence. Part A remains **PARTIALLY IMPLEMENTED** for the functional limits stated above; passing automated tests do not complete those capabilities or the paused manual acceptance. The isolated launcher, data root, authentication controls and existing acceptance database remain preserved. Original researcher projects were not opened or modified.
