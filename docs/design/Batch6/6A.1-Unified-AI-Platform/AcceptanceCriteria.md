# Batch 6A.1 — Acceptance Criteria & Practical Scenarios

## Automated Gates
- Preserve all **1,099** baseline tests (0 failures, 0 skipped, 0 warnings, 0 errors, 0 pending EF changes).
- Add targeted automated tests covering:
  - Single authoritative configuration & provider-neutral labels.
  - Model discovery capability filtering and recommended model ranking (preventing `aqa`/`gemma-*` selection over `gemini-2.5-flash`).
  - Gemini request serialization (`models/` normalization, camelCase `inlineData`, Gemma `systemInstruction` handling) and HTTP 400 error body parsing/redaction (zero blind retries).
  - Independent connection vs generation vs embedding operational readiness (`API-08`).
  - Ollama local runtime detection, model discovery, generation, embeddings, and unreachable guidance.
  - Automatic recommended defaults and preservation of explicit overrides.
  - Development launcher project-specific process ownership filtering (`DEV-01`).

## Practical Acceptance Scenarios (`B6A1-A` through `B6A1-Q`, appended to preserved 75-scenario register -> 92 total)
All scenarios remain `Pending / Not Executed` until interactive verification with the researcher:
- `B6A1-A`: AI Providers as the sole editable configuration interface.
- `B6A1-B`: General Settings concise read-only summary and Open AI Providers navigation.
- `B6A1-C`: Adding a personal API key with provider-aware labels.
- `B6A1-D`: Discovering and selecting compatible generation models.
- `B6A1-E`: Discovering and selecting compatible embedding models.
- `B6A1-F`: Successful live Gemini generation in Research Writer.
- `B6A1-G`: Actionable provider rejection message on invalid model/request.
- `B6A1-H`: Independent Connection Verified vs Generation Not Verified / Ready health states.
- `B6A1-I`: Managed Cloud AI explicit selection and entitlement display.
- `B6A1-J`: Local Ollama runtime detection and model discovery.
- `B6A1-K`: Local Ollama text generation.
- `B6A1-L`: Local Ollama embeddings.
- `B6A1-M`: Provider health and allowance warnings in AI Providers and Research Writer.
- `B6A1-N`: Configuration persistence after application restart.
- `B6A1-O`: Light and dark mode visual check across modified screens.
- `B6A1-P`: Repeated BAT launcher startup without Cloud API / Desktop DLL locking (`DEV-01`).
- `B6A1-Q`: Preservation of existing researcher data and credentials.
