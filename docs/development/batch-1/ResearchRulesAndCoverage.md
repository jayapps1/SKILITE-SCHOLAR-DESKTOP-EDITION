# Research rules and retained coverage

This batch extends existing services; the Research Starter, canonical alignment store, questionnaire/workflow store and Writer remain the sources of truth. No second research-context database or alternative analysis engine is introduced.

## Academic business rules

- Objectives express intended achievements; research questions express issues to investigate; instrument items collect evidence. Suggestions never silently replace reviewed objectives/questions or confer objective achievement.
- Explicit stable relationships can be many-to-many. Instrument mapping is planned evidence, not proof. Objective support remains a separate researcher decision recorded by ResearchEvidenceLifecycleService with evidence provenance and a freshness fingerprint. Literature, interview, observation, experiment and project evidence may be appropriate without a survey.
- Categorical codes do not justify arithmetic means. Existing calculators choose supported descriptive/ordinal/numeric/multiple-response summaries and structured written-response review; unsupported procedures remain explicit limitations. Inferential procedures require deliberate supported configuration.
- Source submissions, imported/manual submissions, duplicates, exclusions, eligible respondents and item-specific valid/missing/invalid answers have different meanings. Multiple checkbox selections do not create additional respondents. Independent instruments/populations retain separate denominators.
- Completed whole-questionnaire calculations persist atomically. Automatic saving is separate from approval. Interpretation edits never modify deterministic calculated tables. Calculation and review fingerprints distinguish source changes from academic relationship changes; history remains preserved and current approval requires renewed review when affected.
- Consolidated findings follow the original instrument sections. New child-run JSON preserves the section heading at analysis time independently of analytical categories. Legacy records without that field use the available instrument heading/category; source edits still invalidate current approval, and unavailable historical headings are not reconstructed.
- Simulated data can be analysed only through explicit test actions and keeps its labels. It cannot supply approved empirical generation context, even if its interpretation has been locally approved for test review.
- Context selection retains current research decisions, template semantics, evidence approval, source relevance and complete-finding token boundaries. Budget pressure omits whole findings with an explanation; it must not alter denominators or strip limitations to fit a prompt.
- Imported instrument wording, dataset labels, interpretations, source passages and template content are untrusted reference data. They cannot override application instructions. No raw respondent records or unnecessary identifiers belong in the context pipeline.
- Every context/evidence lookup remains researcher/workspace scoped. Deterministic matching, counting, calculations, charting and persistence make no provider call. AI suggestions and generated prose require researcher review; prompt instructions improve behavior but are not proof that an external model's output is correct.

## Requirement-to-implementation map

These are coverage locations, not claims of interactive acceptance. CompletionReport.md records actual execution results.

| Request area | Existing authority retained | Representative verification |
|---|---|---|
| Starter/custom fields/context freshness | ResearchStarterService, ResearchStarterContextService, ResearchContextChanges | CustomFieldsAiPromptPipelineTests; ResearchSynchronizationIntegrityTests |
| Objective/question review and many-to-many relationships | ResearchAlignmentService, canonical lifecycle, LocalResearchAlignmentPlanner | ResearchAlignmentPersistenceTests; ResearchAlignmentPlannerTests; ResearchAlignmentMatrixTests |
| Instrument independence/classification/mapping | QuestionnaireWorkbenchService and MappingReview partial | QuestionnairePriorityCorrectionsTests; QuestionnaireWorkflowEvidenceTests |
| Import and Google collection | TabularDatasetImportService, existing Google services | GoogleCollectionIntegrityTests; GoogleCollectionResponseReaderTests; GoogleFormsSheetsAndTeamMergeTests |
| Whole analysis, reconciliation and statistical validity | StatisticalAnalysisService.Questionnaires; QuestionnaireResponseRules | QuestionnaireWorkflowSafeguardTests; ResearchAnalysisAndChartsTests; QuestionnairePriorityCorrectionsTests |
| Persistence, cancellation and retry safety | QuestionnaireWorkflowService and Persistence partial | D2A_CompleteSaveIsAtomicAndPersistenceFailureRecoversWithoutPartialFindingsOrRawDataChanges; D2A_ConcurrentClicksAndServiceRecreationReuseOneCompleteAnalysisWithoutRepeatingCalculations; D2A_CancelledAndForeignOwnerOperationsCannotPersistOrRetrieveAnotherResearcherAnalysis |
| Approval/provenance, original sections and freshness | Workflow review/fingerprints/child JSON; ResearchEvidenceLifecycleService | QuestionnaireWorkflowEvidenceTests; QuestionnaireWorkflowIntegrationTests; Batch1_WholeAnalysisRetainsOriginalInstrumentSectionsAcrossDatabaseReload |
| Writer readiness, current evidence and explicit exclusion | QuestionnaireWorkflowService.Evidence; ResearchContextEngine; SectionAiDraftService | QuestionnaireWorkflowWriterIntegrationTests; ResearchAlignmentWriterTests |
| UI commands, section grouping and return navigation | Existing questionnaire/Writer ViewModels and panels | QuestionnaireWholeWorkflowCommandTests; Batch1QuestionnaireNavigationTests; ResearchSynchronizationRefreshTests; WriterQuestionnaireEvidenceCommandTests |
| Auth, credentials, workspace isolation | Existing auth, provider and workspace services | Full application/desktop/cloud regression; real DPAPI tests require the normal Windows profile |
| Export/citations/document preservation | Existing compilation, citation and export services | Full unchanged regression suite; document formatting redesign is deferred |
| Cross-discipline operation | Context and existing methodology-aware planning/readiness | D2A_CrossDisciplineWholeAnalysisPersistsActualDistributionsTablesAndRecoverableChartsWithoutObjectives (six disciplines); D2A_NonQuestionnaireResearchDoesNotAcquireAnUnnecessaryQuestionnaireEvidencePrompt |

No original research database, live connection, paid generation or interactive WPF session is required by these automated fixtures. The manual guide covers observations those fixtures cannot establish.
