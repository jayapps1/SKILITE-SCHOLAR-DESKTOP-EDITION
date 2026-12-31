# Batch 6A.2 — Acceptance Criteria

1. Selecting and saving any confirmed-compatible Default Generation Model persists `GeneralGenerationDefault`, updates AI Providers, General Settings, and Research Writer simultaneously, and transmits that exact model on inheriting tasks.
2. Switching between multiple confirmed-compatible models updates all inheriting tasks while preserving explicit independent task assignments.
3. `AiExecutionServices` never falls back to alphabetical `FirstOrDefault` when `ProviderProfileId` is supplied without `ModelId`.
4. Models that do not support system/developer instructions (e.g., `antigravity-preview-05-2026`, `gemma-*`) are excluded from the default confirmed-compatible list and rejected with actionable guidance on HTTP 400 with zero blind retries.
5. Independent Task Routing displays grouped human-readable task names (zero raw enum identifiers), `Use General Default` vs `Custom Provider and Model`, individual Reset, and bulk `Reset All Assignments to General Defaults`.
6. Paginated model discovery updates catalogues with explicit provenance while preserving valid selections.
7. Native Image Generation is separated from Vision Input and Diagram Studio, validates `SupportsImageGeneration`, and records asset provenance and usage.
8. `Refresh All` performs real connection tests, model discovery, balance/quota checks, local usage reload, and Cloud status sync with live progress, cancellation, and timestamp.
9. Health summaries display model-specific, capability-specific readiness (`GenerationReadiness`, `EmbeddingReadiness`, `ImageGenerationReadiness`, `VisionReadiness`) consistently across all views — never showing `Healthy` for failed generation or untested embeddings.
10. All 1,103 baseline tests + new Batch 6A.2 tests pass with 0 failures, 0 skipped, 0 warnings, 0 errors, and 0 pending EF Core model changes.
