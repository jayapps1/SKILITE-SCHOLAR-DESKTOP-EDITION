# Batch 6A — Requirements Specification

## 1. Scope Boundaries
Batch 6A addresses core reliability, unified AI provider architecture, personal API health and usage monitoring, and intelligent context budgeting. Broader Research Starter redesign (`6B`), Questionnaire intelligence (`6C`), Reference/Citation Finder (`6D`), Templates/Diagrams (`6E`), application-wide UI/UX (`6F`), and consolidated interactive acceptance (`6G`) remain deferred to their respective batches.

## 2. Workspace Deletion Lifecycle (`FUNC-01`, `UX-01`)
- Verify active researcher ownership and re-validate researcher/session before committing destructive changes.
- Prevent deletion via stale UI selections and reject duplicate concurrent deletion attempts for the same workspace.
- Delete all workspace-owned dependent rows in deterministic leaf-to-root order inside a single database transaction without disabling SQLite foreign-key enforcement (`PRAGMA foreign_keys = ON`).
- Preserve shared/other-researcher resources and never delete remote cloud workspaces or backups silently during local deletion.
- Provide `GetDeletionImpactAsync` returning actual counts (sections, words, sources, questionnaires/datasets, figures/tables, local storage bytes, cloud sync status) for the confirmation UI.
- Return actionable, non-technical error explanations with diagnostic reference IDs on database or filesystem failure, preserving recoverable state.

## 3. Unified AI Configuration & Routing (`API-01`, `API-02`)
- Present two clearly distinguishable AI access methods: **Personal API** and **Skilite Cloud AI**.
- Never label Personal API mode as "OpenAI" when another personal provider (e.g., Google Gemini, Anthropic Claude, DeepSeek, Ollama, OpenRouter, Groq, Mistral, Custom) is configured as default.
- Preserve legacy OpenAI credentials and configuration safely via non-destructive migration; never show "Not Configured" when a valid personal provider is active.
- Normalize server-verified subscription plan names (never expose raw numeric enum values).
- Never confuse a connected Skilite Cloud account with an active Managed Cloud AI access method.
- Enforce strict separation in `ResolveRouteAsync`: Personal API routes only to enabled personal profiles; Skilite Cloud AI routes only to `SkiliteCloudManaged`. Never silently fall back between Personal API and Managed Cloud AI or between paid personal providers.

## 4. Personal API Health, Balance/Quota & Intelligent Warnings (Mandatory Addendum)
- Central `IAiProviderHealthService` integrated with authoritative provider profiles, usage accounting, and cloud entitlements.
- Expose per-connection configuration status, authentication status, connection health (`Untested`, `Healthy`, `Degraded`, `AuthFailed`, `RateLimited`, `Unavailable`, `Disabled`), latency, last verified timestamp, last successful generation timestamp, recent failure category, rate-limit/quota/balance data, and local usage limits.
- Never classify a provider as `Healthy` merely because an API key is saved.
- Use lightweight, non-billable verification endpoints (`GET /models`, `GET /api/tags`, server entitlement status) and never send research content during health checks.
- Integrate official balance/quota endpoints only where supported (`DeepSeek /user/balance`, `OpenRouter /auth/key`, `Skilite Cloud` server entitlements); honestly display `"Balance unavailable from provider."` with official billing links for providers without balance APIs.
- Intelligent warning thresholds (configurable; defaults: `70%` approaching, `85%` low, `95%` critical, `100%` exhausted; plus configurable low-balance threshold in reported currency for monetary-balance providers), clearly distinguishing provider-reported limits from local Skilite Scholar limits/estimates.

## 5. Intelligent Context Budgeting & Request Diagnostics (`AI-07`, `CTX-01`)
- Compute model-aware effective input budgets using verified model context windows and output reservations rather than trapping high-context models behind small hardcoded caps.
- Deduplicate repeated passages/instructions before trimming optional context.
- Prioritize essential context (current instruction, target section, academic integrity rules, approved framework, required evidence) over optional context (related writing, additional passages, older conversation turns).
- Preserve approved evidence boundaries and exclude simulated data from empirical claims.
- Keep the pre-transmission final size gate strictly intact; when a request still exceeds budget, provide actionable diagnostics (estimated input, reserved output, effective limit, top contributors, concrete recovery options) without sending any paid request.
- Provide an optional, redacted AI Request Diagnostics view (no API keys, session tokens, personal identifiers, or raw sensitive prompts).

## 6. Theme & Accessibility (`UI-01`, `UI-02`)
- Every screen and dialog modified in Batch 6A must use shared WPF `DynamicResource` theme brushes with high contrast in both Light and Dark modes.
