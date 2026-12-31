# Batch 6A.2 — Requirements

## Objective
Deliver a unified, authoritative, researcher-friendly AI platform where a researcher can:
1. Configure one **General AI Configuration** (Access Method, Default Generation Provider & Model, Default Embedding Provider & Model, Automatic Technical Configuration) and save it once.
2. Select **any confirmed compatible Default Generation Model** and have that exact model propagate to all inheriting research modules (Research Writer, AI Assistant, Research Starter, Questionnaire Generation, Diagram Generation, Literature Review, Methodology, etc.) and match the exact transmitted model, usage record, and health status.
3. Configure **Independent AI Task Routing** in grouped, human-readable categories without exposing raw programming enum identifiers, preserving explicit independent assignments when General Configuration changes.
4. Discover genuine provider models dynamically with traceable provenance, capability-aware filtering (Confirmed Compatible vs Unverified/Experimental vs Unsupported), and automatic catalogue refresh.
5. Support **Native Image Generation** independently from Vision Input and Structured Diagram Generation, with explicit asset provenance and academic integrity labels.
6. Run a real **Refresh All** operation with progress, cancellation, and capability-specific, model-specific **Health & Usage** synchronization across AI Providers, General Settings, and Research Writer.
7. Preserve all 1,103 Batch 6A.1 baseline tests, zero warnings/errors, EF Core model consistency, security/isolation boundaries, and the strictly read-only Java repository (`D:\research-assistant-api`).
