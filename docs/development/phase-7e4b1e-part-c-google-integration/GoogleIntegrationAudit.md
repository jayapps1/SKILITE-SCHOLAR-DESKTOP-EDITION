# Part C pre-implementation audit

Repository root: D:/SkiliteScholarDesktop. Starting branch: checkpoint/desktop-research-workflows-20261229. Starting HEAD and verified existing remote branch: 4d48e6c8d01b83f21e596aff3cb3ced81fc5176f. Clean initial working tree; no duplicate Part B checkpoint is needed. Upstream origin/checkpoint/desktop-research-workflows-20261229 is 0 ahead/0 behind. No commands were run in the Java repository.

Part B report, remaining issues, final test results and the 88-file source manifest were inspected. All source hashes match. The fresh Part C baseline Release build passed with zero warnings/errors; EF reports no pending model changes. Fresh unfiltered baseline testing completed before implementation: 689 passed, zero failed/skipped. The gaps below are the historical pre-implementation findings, not a list of capabilities still absent from the final source.

## Reusable implementation inventory

| Component | Observed implementation | Reuse/refactoring decision |
| --- | --- | --- |
| GoogleOAuthService | Installed browser flow, PKCE S256, loopback state validation, encrypted per-researcher credential records, refresh/revoke, live connection test | Extend scopes/permission coverage and session checks; retain secure store and existing read-only paths |
| JavaBackedGoogleOAuthService | Existing optional Java-backed authentication with configured direct desktop fallback | Preserve compatibility; publishing must use explicitly configured direct desktop OAuth and never require a new backend |
| GoogleFormsAndSheetsService | Owned imports, stable external IDs, question mappings, paginated Forms retrieval, Sheets previews, idempotent upserts, protected cleaned overrides, remote-unavailable flags | Reuse canonical import and parsing; add durable publication/sync orchestration, complete retrieval checks, revision/provenance and safe reconciliation |
| QuestionnaireWorkbenchService | Stable local identities, authorization, design approval, immutable instrument history, response applicability, mapping/classification, simulation stickiness | Keep canonical store; reuse exact publication snapshots instead of a parallel questionnaire model |
| SettingsViewModel.Google | Account identity, permissions, connection tests, diagnostics, disconnect and recovery actions | Extend opt-in publication permissions and truthful direct-configuration guidance |
| QuestionnairesDataViewModel | Existing preview selection, Check All/Clear All, imports, sync, authoring and analysis navigation | Add publication/lifecycle/reconciliation panels and response-aware actions using existing themes |
| ResearchAlignmentService / evidence lifecycle / Writer | Approved planning, mappings, dataset staleness and structure-only context | Add verified collection-stage metadata; never infer achievement or send raw answers |
| Existing tests | Mocked Google HTTP/OAuth, encrypted persistence, imports, pagination, overrides, schema change, isolation and Writer integrity | Preserve assertions and add service/persistence/ViewModel coverage |

## Confirmed source-level gaps requiring behavioral regression tests

- No Forms publishing API, publication receipts, external operation recovery or independent Sheets writer exists.
- Read-only scopes cannot authorize publishing. No installed client can safely conceal a distributed client secret; PKCE remains the security boundary.
- The import-confirm property depends on IsNotBusy. Selection notifications occur during RunBusyAsync, but the derived property is not notified when busy state finishes. Reproduce QA-60 using actual ViewModel commands before claiming it fixed.
- Forms pagination stops after 200 pages without proving completion. An incomplete result must never be treated as a complete reconciliation/deletion inventory.
- forceFullReconciliation is not used by the current Forms refresh path; all refreshes retrieve all responses. No bounded transient retry policy is present.
- External refresh fetches responses without checking current Form structure, and old responses are not pinned to a verified published revision.
- Remote updates overwrite raw values without retaining a previous-value revision. Raw values are truncated/trimmed; new processing must preserve them or explicitly quarantine oversized input.
- Content-based duplicate heuristics must not exclude distinct external response IDs merely because answers match. The 133/150 historical discrepancy remains unproven; only authorized record comparison can establish its cause.
- Existing dashboard entry actions do not distinguish manual entry from externally collected responses (QA-59), and independent lifecycle dimensions need explicit presentation (QA-61).

## Implementation plan within Part C

Extend the canonical Google service using a testable HTTP transport, deterministic compatibility plan, durable operation receipts, immutable published snapshots, external question mappings, response change history and reconciliation summaries. Keep external resource creation non-retrying after ambiguous outcomes; reconcile by an app-created resource recovery reference. Verify structure before accepting responses, and block structural conflicts. Use separate independent mirror tabs with RAW values and stable IDs; never call them native linked destinations. Provide native-link verification/manual setup and optional reviewed Apps Script guidance without executing arbitrary scripts.

No live forms, spreadsheets, account changes or respondent submissions are authorized during development. All provider calls in tests must be mocked. Manual/live acceptance remains pending. QA-01 through QA-87, including QA-33/34 and QA-62 through QA-87, remain tracked; unrelated issues are not resolved by this phase.
