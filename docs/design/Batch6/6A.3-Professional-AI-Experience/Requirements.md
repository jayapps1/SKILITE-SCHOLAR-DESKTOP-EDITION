# Batch 6A.3 — Requirements

## Objective
Transform AI Providers and General Settings into a simple, commercial-quality AI configuration platform with:
1. **Strict Access-Method Separation:** Selecting `Personal API`, `Skilite Cloud AI`, or `Local AI` displays ONLY the settings relevant to that access method. Each method preserves its saved configuration independently.
2. **True Managed Cloud AI:** In `Skilite Cloud AI` mode, show only account connection, server-verified subscription, available credits, `AI Management: Automatic — managed by Skilite`, plan capabilities, and `Manage Subscription` / `View Usage` / `Refresh Account Status`. Zero personal API keys, personal provider cards, or personal model selectors.
3. **Eliminate Remaining Alphabetical Model Fallbacks (`API-19`):** Fix `SectionAiDraftService.cs:2039`, `ResearchContextEngine.cs:405`, and `DiagramStudioService.cs:411` to resolve through `IAiModelRoutingService.ResolveEffectiveRouteAsync` (and never alphabetical `Models.FirstOrDefault`).
4. **Simplified Researcher-Facing UX:** Clear connection terms (`Connected`, `Connecting`, `Not Connected`, `Connection Failed`, `Disabled`), simplified readiness (`Ready`, `Not Tested`, `Action Required`, `Unavailable`), 2-button Saved Provider cards (`Manage` + `Test Connection`, secondary actions in overflow/Manage), collapsed `Customize AI for Specific Tasks`, collapsed `Advanced Technical Settings`, and zero noisy internal exclusion counters on the main screen.
5. **General Settings & Research Writer Sync:** Access-method-aware concise read-only summaries in General Settings and Research Writer that update automatically and clear superseded errors on configuration change.
6. **Preservation:** All 1,108 Batch 6A.2 baseline tests, 0 warnings/errors, 0 pending EF Core migrations, native image generation, security/isolation boundaries, and read-only Java repo (`D:\research-assistant-api`).
