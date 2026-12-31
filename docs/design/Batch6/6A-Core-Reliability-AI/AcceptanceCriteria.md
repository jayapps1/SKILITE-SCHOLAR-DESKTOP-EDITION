# Batch 6A — Acceptance Criteria & Practical Acceptance Register

## Automated Verification Gates
- All **1,086** existing baseline automated test executions preserved with 0 failures and 0 skips.
- New targeted automated tests added and passing for:
  - Workspace deletion lifecycle (empty, populated with sync receipts / Google collection / questionnaires / findings / versions / figures / tables / citations, foreign ownership rejection, locked session, cancellation, concurrent deletion, locked files, rollback, DB reload, library refresh).
  - Personal & Managed Cloud AI configuration and routing (Gemini without OpenAI key, independent gen/emb defaults, disabled provider, missing credentials, legacy migration compatibility, persistence, researcher isolation, Cloud connected while Personal API active, explicit Managed Cloud AI selection, subscription plan normalization, no silent fallback, capability mismatch).
  - Personal API Health & Monitoring Addendum (untested vs healthy status, non-billable lightweight checks, DeepSeek/OpenRouter balance parsing vs `"Balance unavailable from provider."`, configurable 70%/85%/95%/100% and low-balance warnings, stale health timestamps, separate personal/managed usage accounting).
  - Intelligent Context Budgeting & Request Diagnostics (model-specific context window limits, output reservation, duplicate passage removal, essential vs optional prioritization, approved evidence preservation, simulated evidence exclusion, oversized rejection before provider call with actionable diagnostics, no duplicate paid calls, no provider calls for deterministic operations).

## Practical Acceptance Scenarios (Appended to Preserved 59-Scenario Register -> 75 Total)
All 59 Batch 1–5 scenarios remain `Pending / Not Executed`. Batch 6A adds 16 scenarios (`B6A-A` through `B6A-P`), all initialized as `Pending / Not Executed` until interactive execution with the researcher:

- **B6A-A:** Launch the application using the existing development launcher and verify required services.
- **B6A-B:** Create and delete an empty disposable workspace.
- **B6A-C:** Create and delete a populated disposable workspace containing representative research dependencies.
- **B6A-D:** Simulate deletion failure and verify recoverable state.
- **B6A-E:** Verify another researcher's workspace and shared resources remain protected.
- **B6A-F:** Configure a supported personal provider without an OpenAI key and inspect all relevant status displays.
- **B6A-G:** Verify generation and embedding provider selection across relevant modules.
- **B6A-H:** Connect Skilite Cloud while retaining personal AI as the active access method.
- **B6A-I:** Explicitly select managed Cloud AI and verify entitlement, routing and usage behaviour.
- **B6A-J:** Verify disabled provider, missing configuration and unavailable service handling.
- **B6A-K:** Generate using a substantial but valid research context and inspect request diagnostics.
- **B6A-L:** Test an oversized context and verify safe optimisation or actionable rejection.
- **B6A-M:** Restart the application and verify provider configuration persistence.
- **B6A-N:** Inspect all modified screens in light and dark modes.
- **B6A-O:** Verify deterministic operations do not consume AI credits.
- **B6A-P:** Verify no existing research data, credentials or private files are exposed or modified by testing.
