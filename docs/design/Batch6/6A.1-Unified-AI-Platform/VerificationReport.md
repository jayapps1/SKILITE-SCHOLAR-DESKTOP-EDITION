# Batch 6A.1 — Verification Report

## 1. Automated Regression Results (Unfiltered Release)

| Test Project | Batch 6A Baseline | Batch 6A.1 Final | Delta | Failed | Skipped | Warnings / Errors | TRX Receipt |
|---|---:|---:|---:|---:|---:|---|---|
| `SkiliteScholar.Tests` | 968 | **972** | +4 | 0 | 0 | 0 / 0 | `TestOutputs/Batch6A1/FinalVerifiedRegression/core_tests.trx` |
| `SkiliteScholar.Desktop.Tests` | 97 | **97** | 0 | 0 | 0 | 0 / 0 | `TestOutputs/Batch6A1/FinalVerifiedRegression/desktop_tests.trx` |
| `SkiliteScholar.Cloud.Tests` | 34 | **34** | 0 | 0 | 0 | 0 / 0 | `TestOutputs/Batch6A1/FinalVerifiedRegression/cloud_tests.trx` |
| **Total** | **1,099** | **1,103** | **+4** | **0** | **0** | **0 / 0** | All 1,099 baseline executions preserved |

## 2. EF Core Migration Consistency

- Command: `dotnet ef migrations has-pending-model-changes --project SkiliteScholar.Infrastructure --configuration Release --no-build`
- Result: **`No changes have been made to the model since the last migration.`** (Exit code `0`, no schema changes required).

## 3. Existing Test Adaptation Note

- `SkiliteScholar.Tests/Writer/VisualAttachmentAndMultimodalTests.cs` (`MultimodalAdapters_ConstructProviderSpecificImagePayloads_AndManagedCloudRejectsCleanly`): updated Gemini multimodal payload assertion from legacy snake_case `"inline_data"` to Gemini v1beta canonical camelCase `"inlineData"` and added explicit `"mimeType":"image/png"` assertion alongside the existing base64 payload check. Original multimodal acceptance requirement remains intact and strengthened.

## 4. Defect Verification Classification

| Defect | Root Cause Verified | Implementation & Automated Verification | Live / Interactive Acceptance |
|---|---|---|---|
| `API-03` | Alphabetical `FirstOrDefault` picked `aqa`/`gemma-*` (rejects `systemInstruction` with HTTP 400); `inline_data` snake_case; discarded JSON `error.message` | **Verified (Mocked HTTP Contracts)** via `Batch6A1UnifiedAiPlatformTests` | **Pending** (requires researcher-supplied live Gemini key: `B6A1-F`) |
| `API-04` | Legacy Settings view still rendered competing editable AI provider selector | **Verified** (removed duplicate form from `SettingsView.xaml`, replaced with read-only summary) | **Pending** (`B6A1-A`, `B6A1-B`) |
| `API-05` | Duplicate editable AI config between Settings and AI Providers | **Verified** (`AI Providers` is sole editable interface; Settings links to it) | **Pending** (`B6A1-A`, `B6A1-B`) |
| `API-06` | Hardcoded OpenAI credential labels in legacy Settings form | **Verified** (removed legacy form; provider-aware labels in `AiProvidersView`) | **Pending** (`B6A1-C`) |
| `API-07` | No capability-filtered Generation/Embedding ComboBoxes bound to discovered models | **Verified** (`AvailableGenerationModels` & `AvailableEmbeddingModels` + `SaveActiveModelSelectionsCommand`) | **Pending** (`B6A1-D`, `B6A1-E`) |
| `API-08` | `GET /models` discovery conflated with generation readiness | **Verified** (independent `ConnectionReadiness`, `GenerationReadiness`, `EmbeddingReadiness`, `Balance`) | **Pending** (`B6A1-H`) |
| `API-09` | Hardcoded `"Use Personal API (OpenAI)"` button in `SettingsView.xaml` | **Verified** (changed to `"Use Personal API"`) | **Pending** (`B6A1-C`) |
| `API-10` | Misleading `(Planned)` labels in `AiProviderConfigurationService.SupportedProviders` | **Verified** (removed `(Planned)` for implemented Gemini, Anthropic, Ollama adapters) | **Pending** (`B6A1-J`, `B6A1-K`, `B6A1-L`) |
| `UX-07` | Technical parameters exposed by default without sensible defaults | **Verified** (`AiModelRecommendationPolicy.GetRecommendedDefaults`, collapsed `Advanced Configuration`, `Restore Recommended Settings`) | **Pending** (`B6A1-A`, `B6A1-O`) |
| `DEV-01` | Running `SkiliteScholar.Cloud.Api`/`Desktop` locked Release DLLs (`MSB3027`/`MSB3021`) | **Verified (Script Contract)** via `Start-SkiliteScholar-Dev.bat` + `scripts/Start-SkiliteScholar-Dev.ps1` | **Pending** (`B6A1-P`) |

## 5. Practical Acceptance & Visual Capture Status

- Consolidated register: `docs/design/Batch6/6A.1-Unified-AI-Platform/ConsolidatedAcceptance.csv` (**92 scenarios**: 75 preserved Batch 1–6A + 17 new Batch 6A.1 scenarios `B6A1-A` through `B6A1-Q`, all `Not Executed / Pending`).
- Interactive GUI screenshots and live paid-API calls were **not** fabricated or executed headlessly; they remain pending interactive researcher verification.
