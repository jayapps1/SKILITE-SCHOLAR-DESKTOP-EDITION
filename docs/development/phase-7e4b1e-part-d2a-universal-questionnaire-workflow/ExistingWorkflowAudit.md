# Existing workflow audit

The audited D.2 baseline already supplied questionnaire creation/import, versioned instrument design, conservative classification, reviewed mapping, Google collection/synchronization, supported descriptive/statistical methods, chart rendering, saved individual analyses, advanced analysis review, Writer context, report insertion and export. These services and stores remain authoritative.

The ordinary manager still exposed advanced scope selectors and a sequence of per-item review/save operations. Entire-questionnaire calculation returned transient results; it did not atomically save a complete source-bound run plus independently reviewable findings. Writer lacked a section-specific questionnaire readiness gate and a safe return ticket.

D.2A coordinates those services through IQuestionnaireWorkflowService, reuses ResearchAnalysisRuns with backward-compatible metadata, and promotes a direct analysis/findings path. The existing individual analysis/review/export and specialist selectors remain available in Advanced Research Tools. No duplicate statistical, mapping, canonical research, credential or document store was introduced. See the coverage CSV for new versus retained checks.
