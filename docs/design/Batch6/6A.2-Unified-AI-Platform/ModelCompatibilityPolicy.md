# Batch 6A.2 — Default Generation Model Compatibility Policy

## Compatibility Tiers
Every discovered or registered model is classified into an explicit `AiModelCompatibilityTier`:
1. **`ConfirmedCompatible`:** Established text input/output, established system/developer instruction support, supported academic request contract, and not an image-only, embedding-only, audio/TTS, video, or experimental/non-system-instruction preview model.
2. **`RequiresVerification`:** Newly discovered, custom, or experimental/preview models (e.g., `antigravity-*`, `gemini-4-*`, `gemini-helium`, `gemini-omni*`, `gemma-*`, custom endpoint models) whose system-instruction or academic contract support has not been confirmed. Never shown in the default confirmed-compatible list without explicit opt-in/verification.
3. **`Unsupported`:** Confirmed embedding-only, image-only (`imagen-*`, `dall-e-*`, `gpt-image-*`, `nano-banana*`), video (`veo-*`), TTS/audio (`*-tts`), or attribution-only (`aqa`) models for general text generation.

## Provenance Categories
- `LiveProviderDiscovery`: Returned by authenticated provider discovery endpoint.
- `OfficialPresetMetadata`: Seeded from documented official provider presets before first discovery.
- `ManualConfiguration`: Explicitly entered by the researcher.
- Development fixtures are strictly confined to automated test projects and never loaded into production catalogues.

## Execution Guarantee
- Any model listed as `ConfirmedCompatible` in Default Generation Model can be selected, saved, and used by all inheriting research tasks.
- The exact selected `ModelId` is persisted, displayed consistently across AI Providers, General Settings, and Research Writer, transmitted verbatim to the provider, attributed in usage records, and tracked in model-specific health.
- Models that reject `systemInstruction` / developer instructions (HTTP 400) return an actionable incompatibility explanation recommending confirmed compatible models, with zero blind HTTP 400 retries and zero silent substitution.
