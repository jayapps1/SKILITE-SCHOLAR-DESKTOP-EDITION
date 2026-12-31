# Batch 6A — Interface Specification (Designs A1–A4 & Health Dashboard)

> **Provenance note:** Designs A1, A2, A3, A4 and the AI Providers & Health dashboard were supplied as textual specifications in the Batch 6A prompt and Mandatory Addendum. No separate binary image or Figma design files were attached to the conversation. The wireframes below faithfully translate the supplied specifications into implementation constraints consistent with Skilite Scholar Desktop's existing WPF/Fluent design system.

## Design A1 — Unified AI Configuration & Providers & Health Dashboard

```text
+----------------------------------------------------------------------------------+
| AI Providers & Health                                   [+ Add Provider] [Refresh]|
+----------------------------------------------------------------------------------+
| AI Access Method                                                                 |
|  (o) Personal API — Active: Google Gemini (gemini-2.5-flash)                     |
|  ( ) Skilite Cloud AI — Connected (Companion Plan · Managed AI Available)        |
+----------------------------------------------------------------------------------+
| Active Defaults                                                                  |
|  Generation Default: Google Gemini · gemini-2.5-flash · [Healthy · 142 ms]       |
|  Embedding Default:  Google Gemini · text-embedding-004 · [Healthy]              |
+----------------------------------------------------------------------------------+
| Usage & Allowance Warnings (non-intrusive banner when >= 70% / low balance)      |
|  [!] Local daily requests at 75% (150 / 200) · Provider balance unavailable      |
+----------------------------------------------------------------------------------+
| Saved Personal Providers                                                         |
|  +----------------------------------------------------------------------------+  |
|  | Google Gemini (Default Gen, Default Emb)            [Healthy] 19:45 UTC    |  |
|  | Model: gemini-2.5-flash | Balance: Balance unavailable from provider       |  |
|  | Local usage: 14 req today · ~18,400 tokens                                 |  |
|  | [Test Connection] [Refresh Usage] [Set Gen Default] [Set Emb Default] [...] |  |
|  +----------------------------------------------------------------------------+  |
|  +----------------------------------------------------------------------------+  |
|  | DeepSeek (Disabled)                                 [Disabled]             |  |
|  | Model: deepseek-chat | Balance: $4.20 USD (Provider-reported)              |  |
|  +----------------------------------------------------------------------------+  |
+----------------------------------------------------------------------------------+
| Skilite Cloud Account (Managed AI)                                               |
|  Status: Connected | Active Access: Personal API | Plan: Companion               |
|  Managed AI: Enabled (12 / 100 daily requests used · Server-verified)            |
+----------------------------------------------------------------------------------+
| [>] Advanced Settings (Timeouts, Token Caps, Concurrency, Warning Thresholds)    |
+----------------------------------------------------------------------------------+
```

## Design A2 — Central AI Request Coordination
See [AIProviderArchitecture.mmd](AIProviderArchitecture.mmd). All AI-enabled modules route through `IAiGenerationService` / `IAiEmbeddingService` (`AiExecutionService`) -> `IAiModelRoutingService` (access-method-enforced) -> `IAiCapabilityValidator` -> `IAiProviderHealthService` -> `IAiProviderFactory` -> `IAiUsageService`.

## Design A3 — Intelligent Context Budgeting & Oversized Request Recovery
See [ContextBudgetingWorkflow.mmd](ContextBudgetingWorkflow.mmd).

```text
+----------------------------------------------------------------------------------+
| [!] Context Exceeds Model Input Budget (No Request Sent)                         |
| Estimated input: 14,200 tokens | Reserved output: 2,048 | Effective limit: 8,192 |
| Major contributors:                                                              |
|  - Target section & framework: 2,400 tokens (Essential)                          |
|  - Academic source passages:   8,900 tokens (6 passages)                         |
|  - Related previous writing:   2,900 tokens (Omitted)                            |
| Recovery options: Narrow selected sources · Lower output length · Select larger  |
| model (e.g., Gemini 2.5 Flash) · Your current draft has been preserved.          |
+----------------------------------------------------------------------------------+
```

## Design A4 — Workspace Deletion Confirmation Dialog

```text
+----------------------------------------------------------------------------------+
| Delete workspace?                                                                |
| Workspace: "Digital Student Attendance Management System" (Local only)           |
|                                                                                  |
| This workspace contains:                                                         |
|  - 18 manuscript sections (4,250 words)                                          |
|  - 12 academic references · 2 questionnaires (45 responses)                      |
|  - 4 figures · 3 tables · 6.4 MB local workspace files                           |
|                                                                                  |
| Permanent deletion cannot be undone from the local database. To preserve this    |
| workspace in read-only mode instead, choose Archive Instead.                     |
| [ ] Keep workspace files on disk                                                 |
| [ ] I understand permanent local deletion cannot be undone                       |
| Verification: [ 6-digit authenticator code / DELETE for Guest ]                  |
|                                                                                  |
|              [Archive Instead]        [Cancel]        [Delete Workspace]         |
+----------------------------------------------------------------------------------+
```

## Theme & Contrast Rules (Light & Dark)
- All surfaces use `CardBackgroundBrush`, `SurfaceBackgroundBrush`, `BorderSubtleBrush`.
- All text uses `TextPrimaryBrush`, `TextSecondaryBrush`, `TextMutedBrush`.
- Semantic status badges use theme-aware `SuccessBrush`, `WarningBrush`, `DangerBrush`, `PrimaryBrush`.
- Zero hardcoded `#000000` text or `#FFFFFF` card backgrounds in modified XAML.
