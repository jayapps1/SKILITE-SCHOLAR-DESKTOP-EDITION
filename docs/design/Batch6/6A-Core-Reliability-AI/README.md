# Batch 6A — Core Reliability, Unified AI Provider Architecture, Intelligent Context Budgeting & Provider Health

**Authorised Implementation Root:** `D:\SkiliteScholarDesktop`  
**Java Web Edition (`D:\research-assistant-api`):** Strictly read-only (untouched).  
**Starting Verified Commit:** `e2359f89ff82a30649386b44b6ea109df3d748bb` (`checkpoint/desktop-research-workflows-20261229`)  
**Starting Automated Baseline:** 1,086 passing tests (955 `SkiliteScholar.Tests`, 97 `SkiliteScholar.Desktop.Tests`, 34 `SkiliteScholar.Cloud.Tests`), 0 failures, 0 skipped, 0 warnings, 0 errors, no pending EF Core model changes.

## Package Contents

- [Requirements.md](Requirements.md) — Functional, architectural, security, health-monitoring, and UI/UX requirements for Batch 6A and its Mandatory Addendum.
- [DefectRegister.md](DefectRegister.md) — Verified source-code root causes and resolutions for `FUNC-01`, `UX-01`, `API-01`, `API-02`, `AI-07`, and scoped `CTX-01` / `UI-01` / `UI-02`.
- [InterfaceSpecification.md](InterfaceSpecification.md) — Faithful wireframe translations of Designs A1, A2, A3, A4, and the AI Providers & Health dashboard (note: no separate binary design files were attached to the prompt; specifications are derived faithfully from the supplied textual design descriptions).
- [AIProviderArchitecture.mmd](AIProviderArchitecture.mmd) — Unified AI configuration, routing, capability validation, and health/usage architecture (Design A2).
- [ContextBudgetingWorkflow.mmd](ContextBudgetingWorkflow.mmd) — Intelligent context deduplication, prioritization, model-aware budgeting, and oversized-request recovery (Design A3).
- [WorkspaceDeletionLifecycle.mmd](WorkspaceDeletionLifecycle.mmd) — Safe, ownership-enforced, dependency-ordered workspace deletion and file cleanup lifecycle.
- [AcceptanceCriteria.md](AcceptanceCriteria.md) — Automated verification criteria and the 16 practical acceptance scenarios (`B6A-A` through `B6A-P`) appended to the preserved 59-scenario consolidated register.
- [ImplementationStatus.md](ImplementationStatus.md) — Continuously updated resumable checkpoint tracker (`6A.0`–`6A.4`).
- [VerificationReport.md](VerificationReport.md) — Build, EF Core, automated regression, provider capability matrix, and acceptance verification receipts.
