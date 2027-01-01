# Batch 6A.3 — Mandatory Source Audit

## Starting Repository State
- **Branch:** `checkpoint/desktop-research-workflows-20261229`
- **HEAD:** `7eebaad9659ff4ef798db1162d1f705a9b50009b` (synced `0/0` with `origin`)
- **Baseline:** 1,108 passed (977 Core + 97 Desktop + 34 Cloud), 0 failed, 0 skipped, 0 warnings, 0 errors, 0 pending EF Core migrations.
- **Java Repo (`D:\research-assistant-api`):** Untouched at `068b47486b40d5f0eddeca9d51911059836dffda`.

## Exact Forensic Findings
1. **Why Research Writer STILL displayed `Model "antigravity-preview-05-2026" on "Google Gemini" does not support required academic system/developer instructions` after selecting `gemini-pro-latest`:**
   - `SkiliteScholar.Infrastructure/Writer/SectionAiDraftService.cs:2039`: `ResolveSelectedProviderAndModelAsync` executed `chosen?.Models.FirstOrDefault(m => m.SupportsTextGeneration)?.ModelId`. Because `AiProviderProfileDto.Models` is sorted alphabetically, this returned `antigravity-preview-05-2026`, which `SectionAiDraftService.cs:443` then passed as a non-empty `effectiveModelId` inside `new AiExecutionRouteOverride(request.PreferredProviderProfileId, effectiveModelId, taskRole)`.
   - Because `effectiveModelId` was non-empty, `AiExecutionServices.cs` treated it as an explicit researcher override and skipped `ResolveEffectiveRouteAsync`, hitting the Batch 6A.2 preflight rejection for `antigravity-preview-05-2026`.
2. **Two Additional Alphabetical Fallback Bugs Discovered in Same Audit:**
   - `SkiliteScholar.Infrastructure/Assistant/ResearchContextEngine.cs:405`: `profile.Models.FirstOrDefault(m => m.SupportsTextGeneration)?.ModelId`.
   - `SkiliteScholar.Infrastructure/Diagrams/DiagramStudioService.cs:411`: `chosen?.Models.FirstOrDefault(m => m.SupportsTextGeneration)?.ModelId`.
3. **Managed Cloud & Local AI Separation Gap (`API-20`):**
   - `AiProvidersView.xaml` displayed the same Personal API provider/model selectors regardless of whether `Personal API`, `Skilite Cloud AI`, or `Local AI` was active.
4. **Provider Card & Terminology Clutter (`API-21`, `API-22`, `UX-10`, `UX-11`):**
   - `AiProvidersView.xaml` rendered 7 simultaneous action buttons per provider card, displayed `"32 experimental/unverified models excluded"` on the main configuration panel, and used raw status strings (`Not verified`, `ConnectionSuccessful`).
