# Batch 6A.3 — Acceptance Criteria

1. Selecting `Personal API`, `Skilite Cloud AI`, or `Local AI` renders ONLY that access method's controls; Cloud mode exposes zero personal API keys, personal model selectors, or personal provider cards.
2. Switching access methods preserves saved Personal API credentials and Local AI configuration independently.
3. `SectionAiDraftService`, `ResearchContextEngine`, and `DiagramStudioService` NEVER fall back to alphabetical `Models.FirstOrDefault`; all resolve via `IAiModelRoutingService.ResolveEffectiveRouteAsync` so selecting `gemini-pro-latest` or `gemini-2.5-flash` executes that exact model (eliminating `API-19` Antigravity mismatch).
4. Provider connection states display simple commercial terminology (`Connected`, `Connecting`, `Not Connected`, `Connection Failed`, `Disabled`) and readiness displays (`Ready`, `Not Tested`, `Action Required`, `Unavailable`).
5. Saved Provider cards display 2 primary buttons (`Manage`, `Test Connection`) with secondary actions inside a clean Manage/overflow section.
6. `Customize AI for Specific Tasks` is collapsed by default, shows customized task count or `"All research tasks use your general AI configuration."`, and supports one-click Reset All.
7. General Settings and Research Writer display access-method-aware concise summaries synchronized automatically via `IAiConfigurationChangeNotifier`, and stale Writer errors clear when configuration changes.
8. All 1,108 baseline tests + new Batch 6A.3 tests pass with 0 warnings, 0 errors, and 0 pending EF Core migrations.
