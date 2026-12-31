# Batch 6A.2 — Configuration Precedence

## Authoritative Effective-Model Resolution Order
1. **Explicit Per-Request Override** (only when researcher explicitly overrides BOTH provider and model in an authorized dialog; if only `ProviderProfileId` is supplied without `ModelId`, it resolves through steps 2–3 for that profile rather than alphabetical `FirstOrDefault`).
2. **Workspace-Scoped Independent Task Assignment** (`AiModelAssignments` where `ResearcherId == current`, `WorkspaceId == activeWorkspace`, `TaskRole == requestedRole`).
3. **Account-Scoped Independent Task Assignment** (`AiModelAssignments` where `ResearcherId == current`, `WorkspaceId == null`, `TaskRole == requestedRole`).
4. **General Configuration Default**:
   - For `RagEmbeddings`: `AiTaskRole.GeneralEmbeddingDefault` assignment -> else default embedding profile's recommended embedding model.
   - For `ImageGeneration`: explicit `AiTaskRole.ImageGeneration` assignment -> else enabled profile's confirmed native image-generation model (never a text-only model).
   - For all inheriting text-generation roles: `AiTaskRole.GeneralGenerationDefault` assignment -> else default generation profile's `ConfirmedCompatible` recommended generation model.
5. **Strict Access-Method Boundary:** Never silently cross `Personal API` <-> `Local AI (Ollama)` <-> `Skilite Cloud AI`.
6. **Invalid Assignment Handling:** If an explicit independent assignment points to a disabled profile or incompatible model, surface an actionable error and offer `Reset to General Default` — never silently substitute another paid model.
