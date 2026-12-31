# Batch 6A.1 — Automatic Intelligent Configuration Policy

1. **Zero Technical Setup for Ordinary Researchers:** Selecting a provider preset populates its official endpoint, authentication method, sensible timeout (`60s` cloud / `120s` local Ollama), concurrency (`2` cloud / `1` local Ollama), and conservative token/spending guardrails automatically.
2. **Recommended Model Selection:** After model discovery, Skilite Scholar filters discovered models by capability (`SupportsTextGeneration` vs `SupportsEmbeddings`) and ranks general-purpose academic models first (e.g., `gemini-2.5-flash` > `gemini-2.5-pro` > `gemini-2.0-flash` before `aqa`/`gemma-*`/image-only models; `gpt-4o-mini` / `gpt-4.1-mini` for OpenAI; `claude-sonnet-4-5` for Anthropic; `deepseek-chat` for DeepSeek; `nomic-embed-text` / `text-embedding-004` / `text-embedding-3-small` for embeddings).
3. **Preserve Explicit Researcher Choices:** Existing valid model selections and researcher spending limits are never silently overwritten or increased.
4. **Restore Recommended Settings:** Available inside collapsed `Advanced Configuration` with explicit confirmation.
5. **No Silent Fallback:** Failure of a personal, local, or cloud provider never silently switches to another paid provider or crosses privacy/billing boundaries.
