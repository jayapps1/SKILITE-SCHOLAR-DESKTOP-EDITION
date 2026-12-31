# Batch 6A — Verification Report

**Status:** Pre-implementation baseline verified; Batch 6A verification pending completion of Checkpoints 6A.1–6A.4.

## Starting Baseline (Verified at `e2359f89ff82a30649386b44b6ea109df3d748bb`)
- Release build: **0 warnings, 0 errors** (all 11 projects).
- EF Core model check: **No pending model changes.**
- Automated tests: **1,086 passed, 0 failed, 0 skipped** (`955` `SkiliteScholar.Tests`, `97` `SkiliteScholar.Desktop.Tests`, `34` `SkiliteScholar.Cloud.Tests`).

## Provider Capability & Billing Visibility Matrix (Audited)
| Provider | Protocol Adapter | Connection Test (Non-Billable) | Model Discovery | Official Balance / Quota API | Official Billing / Console Link |
|---|---|---|---|---|---|
| **OpenAI** | `OpenAiNative` | `GET /models` | Yes (`GET /models`) | Unavailable from standard API key | `https://platform.openai.com/settings/organization/billing/overview` |
| **Google Gemini** | `GeminiNative` | `GET /models` | Yes (`GET /models`) | Unavailable from standard API key | `https://aistudio.google.com/apikey` |
| **Anthropic Claude** | `AnthropicNative` | `GET /models` | Yes (`GET /models`) | Unavailable from standard API key | `https://console.anthropic.com/settings/billing` |
| **DeepSeek** | `OpenAiCompatible` | `GET /models` | Yes (`GET /models`) | **Supported** (`GET /user/balance` -> balance & currency) | `https://platform.deepseek.com/usage` |
| **OpenRouter** | `OpenAiCompatible` | `GET /models` | Yes (`GET /models`) | **Supported** (`GET /auth/key` -> limit & usage) | `https://openrouter.ai/credits` |
| **Groq** | `OpenAiCompatible` | `GET /models` | Yes (`GET /models`) | Unavailable from standard API key | `https://console.groq.com/settings/billing` |
| **Mistral AI** | `OpenAiCompatible` | `GET /models` | Yes (`GET /models`) | Unavailable from standard API key | `https://console.mistral.ai/billing/` |
| **Custom OpenAI-Compatible** | `OpenAiCompatible` | `GET /models` | Best-effort (`GET /models`) | Unavailable (endpoint-dependent) | Configured by researcher |
| **Ollama (Local)** | `OllamaLocal` | `GET /api/tags` | Yes (`GET /api/tags`) | Local runtime (no provider billing) | Local host |
| **Skilite Cloud AI (Managed)** | `SkiliteCloudManaged` | Server entitlement & connection check | Server allowed-model list | **Server-authoritative** (`ICloudEntitlementService` & `ICloudUsageService`) | Managed in Skilite Cloud Account |

## Final Batch 6A Verification
*To be populated upon completion of Checkpoint 6A.4.*
