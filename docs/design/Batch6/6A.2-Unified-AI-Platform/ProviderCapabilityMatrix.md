# Batch 6A.2 — Provider Capability Matrix

| Provider | Auth | Model Discovery | Text Gen | System Instr | Embeddings | Vision Input | Native Image Gen | Balance / Quota | Verification Status |
|---|---|---|---|---|---|---|---|---|---|
| **OpenAI** | Bearer API key | `GET /models` | Yes | Yes | Yes | Model-dep. | Yes (`POST /images/generations`) | Unavailable via standard key | Implemented · Contract-tested (Live pending) |
| **Google Gemini** | `x-goog-api-key` | `GET /models` (paginated) | Yes | Model-dep. (excl. Gemma/experimental) | Yes | Model-dep. | Model-dep. (Imagen / Gemini Image) | Unavailable via standard key | Implemented · Contract-tested (Live pending) |
| **DeepSeek** | Bearer API key | `GET /models` | Yes | Yes | No | No | No | Official `GET /user/balance` | Implemented · Contract-tested (Live pending) |
| **Anthropic Claude** | `x-api-key` | `GET /models` | Yes | Yes (`system`) | No (Unsupported) | Yes | No | Unavailable via standard key | Implemented · Contract-tested (Live pending) |
| **OpenRouter** | Bearer API key | `GET /models` | Yes | Yes | Model-dep. | Model-dep. | No | Official `GET /auth/key` | Implemented · Contract-tested (Live pending) |
| **Groq** | Bearer API key | `GET /models` | Yes | Yes | No | Model-dep. | No | Unavailable | Implemented · Contract-tested (Live pending) |
| **Mistral AI** | Bearer API key | `GET /models` | Yes | Yes | Yes (`mistral-embed`) | Model-dep. | No | Unavailable | Implemented · Contract-tested (Live pending) |
| **Ollama (Local)** | None (loopback) | `GET /api/tags` | Yes | Yes | Yes (`/api/embed`) | Model-dep. | No | Local runtime (no API billing) | Implemented · Contract-tested (Live pending) |
| **Custom OpenAI-Compat** | Bearer / None | `GET /models` | Yes | Unverified until tested | Model-dep. | Model-dep. | Unverified | Unavailable | Implemented · Contract-tested |
| **Skilite Cloud AI** | Cloud Session | Managed catalog | Yes | Yes | Yes | No | No | Server-verified entitlement | Implemented · Contract-tested (Live pending) |
