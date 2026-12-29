# Part B architecture and implementation map

Starting point: clean C# desktop repository at 08e30a5fabf057320fae23de554127a04c6556c7 on checkpoint/desktop-research-workflows-20261229, matching the existing GitHub development branch. No repository/parent AGENTS.md applied. The fresh baseline passed its Release build and all 647 tests.

## Canonical stores retained

QuestionnaireWorkbenchService remains the only manager for questionnaire entities, questions, response datasets, classifications and approved mappings. New authoring, amendment, restoration, duplication and content-review partials extend that service. No parallel questionnaire database or researcher profile system was added.

ResearchAlignmentService remains the Part A authority for current approved plans, component identities and planning history. ResearchEvidenceLifecycleService reuses those entries/revisions for explicitly reviewed objective-support decisions and reuses ProjectEvidenceService, the source library and research notes for evidence references. Availability and achievement remain separate states.

## Application layer

- QuestionnaireBulkParser: atomic parse preview, original-line errors, stable draft IDs, sections/metadata, spreadsheet rows and structured grids.
- QuestionnaireInstrumentDesign/ResponseRules: local approval/content review, stable sections, discrete forward branching, consent, typed validation and structure-only preview.
- QuestionnaireGenerationContracts: explicit operation/count/population/stage/model configuration and typed editable output; mappings remain suggestions.
- QuestionnaireQuestionTypes: preserve authored types and route compatible aliases to existing analysis; structured ranking/grid analysis is explicitly unavailable.
- QuestionnaireInstrumentRendering: one respondent/researcher structure renderer shared by standalone export and appendix insertion.
- ResearchAlignmentMatrix/Views: actual-link projection and seven grouped views, preserving independent instruments.
- ResearchEvidenceLifecycle: source-scoped availability, actual findings, simulation labels and explicit human support reviews with dependency fingerprints.

## Persistence and services

Canonical question/option/mapping entities remain authoritative. Instrument design JSON carries sections, rules, attribution, grid structure and content decisions. Append-only instrument snapshots pin collection-time structure; raw response values are retained. Additive EF migrations add snapshot/receipt tables and applicability disposition. Durable generation receipts prevent silent provider replay. Independent batch keys preserve successful instruments while failed instruments are retried.

Analysis changes filter route/historical non-applicability before existing calculators and expose unsupported structured types; arithmetic engines were not replaced. Writer context is approval/currentness scoped, excludes raw answers and local-only source detail, labels simulation/legacy data, and includes fresh human support review only.

## Existing infrastructure reused

AI generation uses IAiGenerationService and Research Assistant route overrides, retaining entitlement/accounting/provider abstractions. ContextBudgetAndCitationServices remains the actual Writer prompt builder. AcademicDocxExporter, AcademicPdfExporter, document export profiles and AcademicDocumentCompiler pagination remain the export engine. ResearchAnalysisReportService inserts structure into an existing permitted appendix, tagged with source identity for duplicate prevention.

## Desktop layer

The existing QuestionnairesDataViewModel and page remain the entry points. Partials add loaded/revision-guarded metadata, manual-plan creation, bulk preview, scoped generation, batch plans, per-item/section/bulk review, stable sections and route preview, matrix/evidence navigation, independent duplication and single/multiple approved export. Workspace switches clear private previews and cancel generation. Visual/manual acceptance remains paused.

## Original root causes addressed

Bulk metadata was formerly treated as wording and duplicate text silently disappeared; the visible bulk action also referenced a nonexistent command. Structural saves could omit collected items and reinterpret old rows. Approval and versioned structure were not separate from response data. Different export/appendix builders omitted different instrument components. These paths now share validated contracts and canonical persistence, with tests covering real behavior and generated artifacts.

Known semantic/recovery/interface limitations and unrelated release blockers remain explicit in RemainingIssues.md. No original researcher project, acceptance database, launcher or authentication setting was changed. No Part C publishing or unrelated statistical engine development was performed.
