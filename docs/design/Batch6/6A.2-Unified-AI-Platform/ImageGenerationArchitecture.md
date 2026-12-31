# Batch 6A.2 — Native Image Generation Architecture

## Strict Capability Separation
1. **Text Generation** (`AiTaskRole.GeneralGenerationDefault`, `AiDraftGeneration`, etc.): Academic prose & analysis.
2. **Structured Diagram Generation** (`AiTaskRole.DiagramGeneration`, `DiagramRefinement`): Editable Mermaid/UML/ERD source code in Diagram Studio — preserved intact, never replaced by raster images.
3. **Image & Document Interpretation / Vision** (`AiTaskRole.MultimodalAnalysis`): Reading/analyzing uploaded visual evidence. Vision input NEVER implies image output.
4. **Native Image Generation** (`AiTaskRole.ImageGeneration`): Generating proposed raster illustrations using confirmed image-generation models (`gpt-image-1`, `dall-e-3`, `imagen-*`, `gemini-*-image*`).

## Execution & Provenance Pipeline
1. Resolve `AiTaskRole.ImageGeneration` via the authoritative effective-model resolver.
2. Validate `SupportsImageGeneration == true` (reject text-only or vision-only models with actionable guidance).
3. Validate researcher consent, access-method boundaries, and local/cloud usage limits.
4. Invoke provider-specific `IAiImageGenerationAdapter` (`OpenAiNative`: `POST /images/generations`; `GeminiNative`: `POST /models/{model}:predict` for Imagen or `generateContent` with `responseModalities: ["IMAGE"]` for Gemini Image models).
5. Validate returned image bytes & MIME type, persist as workspace-owned asset with explicit `IsAiGeneratedIllustration = true`, `ProviderName`, `ModelId`, `GeneratedUtc`, and academic integrity disclaimer ("Proposed AI-generated illustration — not empirical research evidence or an observed screenshot").
6. Record image-operation usage in `AiUsageRecord` under `AiOperationType.ImageGeneration` with accurate model attribution.
