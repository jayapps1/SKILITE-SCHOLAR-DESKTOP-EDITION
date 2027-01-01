# Batch 6A.3 — Interface Specification

## Access-Method Card Selector (Top of AI Providers)
Three selectable cards with clear active highlight:
- **Personal API** — *Your API keys*
- **Skilite Cloud AI** — *Managed AI*
- **Local AI** — *Your computer (Ollama)*

Selecting a card switches the active view exclusively to that access method's configuration panel while preserving all other methods' saved settings independently.

## Panel A — Personal AI Configuration (`IsPersonalApiMode`)
- Default AI Provider selector + simplified Connection status (`Connected` / `Not Connected` / `Connection Failed` / `Disabled`).
- Default Generation Model selector (confirmed compatible models, clean display) + readiness (`Ready` / `Not Tested` / `Action Required` / `Unavailable`).
- Default Embedding Provider & Model selector + readiness.
- Single primary **Save Configuration** button.
- Collapsed **Customize AI for Specific Tasks** expander showing customized count (or `"All research tasks use your general AI configuration."`), with friendly task list + `Save Customizations` + `Reset All to General Defaults`.
- Collapsed **Advanced Technical Settings & Model Diagnostics** expander (timeouts, limits, Restore Recommended Settings, excluded/experimental model diagnostic info).
- **My AI Providers** section with `[+ Add Provider]` and clean 2-button cards (`Manage` + `Test Connection`), with secondary actions (`Refresh Models`, `Set as General Default`, `Enable / Disable`, `Remove`) inside a clean Manage/overflow expander.
- **Usage & Balances** section (personal provider usage + official DeepSeek/OpenRouter balances or honest `"Balance unavailable from provider."`).

## Panel B — Skilite Cloud AI (`IsSkiliteCloudMode`)
- Displays ONLY managed commercial service info: Connection, Account, Server-Verified Subscription, Available Credits/Allowance, `AI Management: Automatic — managed by Skilite`, Available Plan Capabilities, and `[Manage Subscription]` / `[Refresh Account Status]` / `[Connect to Skilite Cloud]`.
- ZERO personal API keys, personal provider cards, or personal model selectors.

## Panel C — Local AI (`IsLocalAiMode`)
- Displays ONLY Ollama local runtime configuration: Runtime (`Ollama`), Connection status, Local Server URL (`http://localhost:11434`), `[Connect & Discover Models]`, Default Local Generation Model, Default Local Embedding Model, `[Save Configuration]`, collapsed `Customize AI for Specific Tasks`, and collapsed `Advanced Local Settings`.
- ZERO personal provider balances or Cloud subscription controls.

## General Settings & Research Writer
- **General Settings:** Access-method-aware read-only `AI Research Configuration` summary (`Personal API` / `Skilite Cloud AI` / `Local AI`) + single `Manage AI Configuration` button.
- **Research Writer:** Concise access-method-aware strip (`AI: Google Gemini · gemini-2.5-flash` / `AI: Skilite Cloud` / `AI: Local · llama3.1`), optional independent-override tag, and `[Manage AI]` button.
