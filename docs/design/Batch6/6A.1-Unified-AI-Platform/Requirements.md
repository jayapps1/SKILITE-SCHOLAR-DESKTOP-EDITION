# Batch 6A.1 — Complete AI Platform Unification Requirements

## Scope
Corrective extension to Batch 6A delivering a single authoritative AI management experience, repairing live Google Gemini generation (`API-03`), eliminating duplicate/inconsistent AI settings (`API-04`–`API-10`, `UX-07`), separating connection health from operational generation/embedding readiness (`API-08`), completing Ollama local AI & provider integrations, adding automatic intelligent configuration defaults, adding a compact Research Writer AI status indicator, and resolving the development launcher DLL-locking lifecycle (`DEV-01`).

## Key Requirements
1. **Single Authoritative AI Page:** `AI Providers & Health` is the sole editable AI configuration page. `General Settings` displays only a concise read-only AI summary with a direct **Open AI Providers** button (preserving account, security, appearance, storage, backup, and cloud account linking).
2. **Clear Three-Way Access Method:** Present **Personal API**, **Skilite Cloud AI**, and **Local AI (Ollama)** with exactly one active access method and zero silent cross-boundary fallback.
3. **Provider-Aware Labels:** Remove hardcoded OpenAI labels (`"Use Personal API (OpenAI)"`, `"Enter or replace OpenAI API key"`, `"(Planned)"` on implemented providers).
4. **Capability-Filtered Model Discovery & Selection:** Populate compatible generation models and compatible embedding models immediately after discovery; preserve valid selections; prefer general-purpose generation models (e.g., `gemini-2.5-flash`) over specialized/unsupported models (`aqa`, `gemma-*`, image-only).
5. **Gemini HTTP 400 Repair:** Normalize `models/` prefix, handle `systemInstruction` safely for Gemma models, use canonical `inlineData`/`mimeType` camelCase for vision attachments, parse redacted Google JSON `error.message`, map HTTP 400/401/403/404/429 accurately, and never retry an unchanged HTTP 400.
6. **Independent Operational Readiness:** Separate Connection/Discovery status from Generation Readiness and Embedding Readiness (`Connection: Verified`, `Generation: Not verified / Ready / Failed`, `Embedding: Ready / Unsupported`).
7. **Automatic Intelligent Configuration:** Provider-aware defaults with collapsed Advanced Configuration and a confirmed **Restore Recommended Settings** action.
8. **Research Writer Compact AI Status:** Show active provider, active model, readiness, quota warning, and a **Manage AI** shortcut without duplicating full settings.
9. **Safe Development Launcher (`DEV-01`):** Detect and gracefully stop ONLY project-owned `SkiliteScholar.Desktop` / `SkiliteScholar.Cloud.Api` processes, verify DLL unlock before Release build, start Cloud API, verify health, and launch Desktop.
