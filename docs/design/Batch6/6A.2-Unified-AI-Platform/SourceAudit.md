# Batch 6A.2 — Pre-Implementation Source Audit

## Verified Repository & Baseline State
- **Branch:** `checkpoint/desktop-research-workflows-20261229`
- **HEAD:** `a1a0f1ca953a55ac2cbece5a3d69a88150e7ffbc` (synced `0/0` with `origin`)
- **Baseline Tests:** 1,103 passed (972 `SkiliteScholar.Tests` + 97 `SkiliteScholar.Desktop.Tests` + 34 `SkiliteScholar.Cloud.Tests`), 0 failed, 0 skipped, 0 warnings, 0 errors, 0 pending EF migrations.
- **Java Repo (`D:\research-assistant-api`):** Untouched at `068b47486b40d5f0eddeca9d51911059836dffda`.

## Exact Forensic Findings
1. **Why Research Writer sent `antigravity-preview-05-2026`:**
   - `SkiliteScholar.Infrastructure/AI/AiExecutionServices.cs:540-563`: When `routeOverride.ProviderProfileId` is set (as passed by Research Writer) and `routeOverride.ModelId` is empty, the coordinator bypassed `IAiModelRoutingService.ResolveRouteAsync` and executed `profile.Models.FirstOrDefault(m => m.SupportsTextGeneration)?.ModelId`.
   - `SkiliteScholar.Infrastructure/AI/MultiProviderServices.cs:775`: `MapProfileDtoAsync` orders `p.Models` alphabetically by `ModelId`. Google's live `GET /v1beta/models` returns experimental preview models including `antigravity-preview-05-2026`, which sorts alphabetically before `gemini-2.5-flash`.
2. **Why General Settings displayed `antigravity-preview-05-2026`:**
   - `SkiliteScholar.Desktop/ViewModels/Pages/SettingsViewModel.Ai.cs:98`: Directly executed `activePersonal.Models.FirstOrDefault(m => m.SupportsTextGeneration)?.ModelId` instead of querying the authoritative effective-model resolver.
3. **Why AI Providers displayed `gemini-2.5-flash` without saving a true General Default:**
   - `SkiliteScholar.Desktop/ViewModels/Pages/AiProvidersViewModel.cs:162-168`: Selected `AvailableGenerationModels.FirstOrDefault()` from `AiModelRecommendationPolicy` on UI load, ignoring persisted assignments.
   - `AiProvidersViewModel.cs:253-270`: `SaveActiveModelSelectionsAsync` only wrote `AiTaskRole.ResearchAssistant` and `AiTaskRole.AiDraftGeneration`, leaving all other task roles unconfigured and leaving no distinct `GeneralGenerationDefault` vs independent overrides.
4. **Why Active Defaults showed `Healthy` while Generation failed and Embeddings were `Not verified`:**
   - `SkiliteScholar.Infrastructure/AI/AiProviderHealthService.cs:132,138`: Formatted `ActiveGenerationSummary` and `ActiveEmbeddingSummary` using `defaultGen.HealthState` (connection status) instead of `GenerationReadiness` and `EmbeddingReadiness`.
5. **Why Refresh & Refresh Health & Usage appeared nonfunctional:**
   - `AiProvidersViewModel.cs:292-297`: `RefreshHealthAndUsageAsync` only called `GetDashboardAsync(refreshProviderBalances: true)` without testing connections, discovering models, reloading profiles/assignments, refreshing Cloud entitlements, or showing progress/timestamps.
6. **Why raw enum names appeared in Independent Task Routing:**
   - `AiProvidersViewModel.cs:59`: `TaskRoles = Enum.GetValues<AiTaskRole>()` bound directly to XAML without human-readable labels or category grouping.
7. **Native Image Generation Audit:**
   - `AiTaskRole` currently has `DiagramGeneration` (Mermaid/structured text) and `MultimodalAnalysis` (vision input), but no dedicated `ImageGeneration` role or native image-generation adapter contract (`IAiImageGenerationAdapter` / `GenerateImageAsync`). Batch 6A.2 introduces dedicated `AiTaskRole.ImageGeneration`, explicit `SupportsImageGeneration` capability classification, and official OpenAI (`POST /images/generations`) & Gemini (`POST /models/{model}:predict` / `generateContent` image output) contracts while strictly preserving Diagram Studio's editable Mermaid/structured workflows.
