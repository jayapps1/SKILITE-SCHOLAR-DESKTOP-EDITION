# Batch 1 implementation audit

Initial root: `D:/SkiliteScholarDesktop`. Origin: `https://github.com/jayapps1/SKILITE-SCHOLAR-DESKTOP-EDITION.git`.
Initial branch: `checkpoint/desktop-research-workflows-20261229`; local and authenticated remote HEAD: `9d122b0bb02f48ff51a96d9031ca1e25d3d00fa1`; ahead/behind 0/0; clean tree.
Main: `12c15a4d364251e6bfea697b48e0c270c8dc9d37`. GitHub reports public visibility and default branch main. Public backups expose source/IP; visibility and permissions remain unchanged under the user's explicit backup authorization. No outgoing local commits existed. Existing ignore rules exclude private databases, credentials, research files, logs and generated test output.

## Existing implementation retained

ResearchStarterContextService supplies revision-keyed snapshots and dynamic fields. ResearchAlignmentService and canonical lifecycle maintain reviewed relationships and history. QuestionnaireWorkbenchService supports instrument ownership, classification, mappings, imports and independent datasets. QuestionnaireWorkflowService already orchestrates deterministic whole-instrument analysis, atomic persistence, retry identities, revision checks and reviewed findings. ResearchContextEngine, ResearchPromptBuilder and SectionAiDraftService already integrate approved evidence with Writer. WPF has simplified workflow commands, consolidated findings and Writer readiness/navigation. Existing statistical, citation, export, authentication and provider services remain authoritative.

## Confirmed corrective candidates

| ID | Class | Source cause | Expected correction |
|---|---|---|---|
| B1-01 | Implementation / research integrity | ResearchContextEngine filters IsSimulated only when WriterDocumentSectionId exists; ResearchPromptBuilder still renders simulated approved summaries | Exclude simulated findings in every generation path, with a second prompt-boundary check |
| B1-02 | Implementation / freshness | ResearchIntelligenceService checks dataset/canonical revisions but not whole-workflow calculation/review fingerprints | Use the existing workflow freshness authority for general assistant summaries too |
| B1-03 | Academic writing / universal operation | ResearchPromptBuilder always identifies as a software-engineering assistant | Follow actual discipline/methodology; add concise section/evidence and natural prose rules |
| B1-04 | Implementation / imported-content boundary | System untrusted-data rule enumerates literature/project/template blocks but omits questionnaire metadata and findings | Explicitly classify all supplied research data as data rather than instructions |
| B1-05 | Academic proposal integrity | Multi-item questionnaire-derived question suggestions omit retrospective disclosure and assert influence | Apply retrospective disclosure to every post-collection proposal and avoid unsupported causal wording |

Baseline execution is in progress before implementation. Each candidate requires targeted regression verification; final status and any additional confirmed defects are recorded in CompletionReport.md. No feature is declared missing merely because it appeared in the request.

## Unresolved evidence and deferred scope

The historical 133/150 discrepancy cannot be diagnosed without its original source/export, import decisions and dataset revision. Existing synthetic reconciliation tests establish behavior, not the historical cause. Do not access or publish private respondent data. QA-33/QA-34 remain investigations until reproduced. Interactive WPF/live Google/provider acceptance remains pending. Diagram/template/layout/citation redevelopment and Batch 2 remain deferred.
