# Part D.2 architecture audit and final disposition

The mandatory audit preceded implementation. Starting HEAD `201b3839814a5ad963e769c23dc0bca1074493e1` is the documentation-only child of D.1 feature `52c6ecd1a8be76c8c507d35f05f7d303e93f780b`. The authenticated existing branch/origin matched with zero divergence and a clean tree. All 22 D.1 source hashes matched. A fresh Release build passed with zero warnings/errors; all 809 baseline cases passed before application changes. See BaselineVerification.json for actual provenance.

| Responsibility | Existing architecture retained | D.2 integration |
| --- | --- | --- |
| Canonical context | ResearchStarter, ResearchObjective, ResearchQuestion; stable GUIDs and many-to-many question links | Active owned projection, lifecycle markers/history and revision-aware cached reads; no second canonical store |
| Proposals / decisions | ResearchAlignmentService, ResearchAlignmentEntry/Revision, LocalResearchAlignmentPlanner | Same service extended with reviewed manuscript components, impact, provenance, archive/restore and typed scope |
| Legacy questionnaire-first planning | ResearchIntelligenceService | Explicit approval now shares canonical revisions/history/notifications; no destructive replacement; admin items excluded |
| Writer generation | SectionAiDraftService/provider routing/context/consent/usage and existing rich-text preview | Typed manuscript/component envelope, exact approved reuse without AI, durable generation claim/recovery |
| Writer acceptance | Existing section concurrency, backups, versioning/citations and transaction | Manuscript + selected canonical decisions + receipt commit together; rollback/retry and prose-only route |
| Manual manuscript | Existing SaveSectionContent/autosave | Explicit saved-source review, conservative extraction and stable reconciliation; no accepted chapter rewrite |
| Questionnaire/analysis | Existing D.1 five-area manager, selectors, planning, matrix and statistical engine | Owner-scoped post-commit refresh; existing calculations/responses retained; archived active targets excluded |
| Read projections | QuestionnaireManager, analysis, manuscript review, literature coverage and traceability | Active-only context reads; historical labels/IDs retained without citation or statistical redevelopment |
| Persistence | Existing SQLite/EF stores and canonical/alignment tables | One additive receipt table for review and component-generation operations; historical synthetic upgrade tested |
| UI / caches | Existing workspace ownership, WPF dispatcher and memory caches | Context subscription coalesces events, defers while busy, rejects late foreign reads, preserves dirty drafts and unrelated caches |

The original audit found omitted canonical children were physically removed, Writer acceptance had no canonical write in its transaction, module selectors refreshed mainly on workspace load, and no dedicated committed-component event existed. Final corrections are documented in SynchronisationRootCauseAnalysis.md. No original research/acceptance database, account/authentication flow or launcher was modified. The Java repository was outside all mutations.
