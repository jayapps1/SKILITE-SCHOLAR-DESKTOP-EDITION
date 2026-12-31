# Batch 6A — Resumable Implementation Status

**Active Branch:** `checkpoint/desktop-research-workflows-20261229`  
**Starting Commit:** `e2359f89ff82a30649386b44b6ea109df3d748bb`  
**Java Repository (`D:\research-assistant-api`):** Read-only, untouched.

| Checkpoint | Scope | Status | Commit | Notes |
|---|---|---|---|---|
| **6A.0** | Audit, design package, pre-implementation checkpoint | **Completed** | `c9121fe` | Root causes verified for `FUNC-01`, `UX-01`, `API-01`, `API-02`, `AI-07`. All 10 design package files created. |
| **6A.1** | Workspace deletion lifecycle, impact summary, UX diagnostics & tests | **Completed** | Pending commit | Fixed `FUNC-01` (leaf-to-root deletion of all 6 Restrict-FK tables + auxiliary workspace records inside SQLite tx with FK enforcement intact, concurrent-delete guard, pre-commit session validation) and `UX-01` (`WorkspaceDeletionImpactDto` + actionable failure diagnostics). 3/3 new + 13/13 existing workspace tests passing. |
| **6A.2** | Unified AI configuration, access-method routing, plan formatting, Health/Balance/Warning Addendum & tests | **Pending** | — | Unify `SettingsViewModel` / `AiProvidersViewModel`, enforce access-method separation in `ResolveRouteAsync`, implement `IAiProviderHealthService` + balance/quota/warnings + Light/Dark UI. |
| **6A.3** | Intelligent context budgeting, deduplication, oversized-request recovery, redacted diagnostics & tests | **Pending** | — | Implement model-aware `AiContextBudgetCalculator`, deduplication in `ContextBudgetService`, `AiRequestDiagnosticsDto`, update `SectionAiDraftService` & `ResearchConversationAndGenerationService`. |
| **6A.4** | Full Release build, complete unfiltered regression suite, acceptance register update & GitHub push | **Pending** | — | Verify >= 1,086 passing tests, 0 failures, 0 warnings, 0 pending EF changes, update docs, push to origin. |
