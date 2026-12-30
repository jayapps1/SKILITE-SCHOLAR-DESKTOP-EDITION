# Batch 2 acceptance gate and non-destructive audit

## Superseding researcher authorization

The subsequent **Batch 2 — Authorisation to Resume Implementation** request explicitly supersedes the original section 2 manual-acceptance gate. Dependent Batch 2 implementation is now authorized. Batch 1 manual acceptance and commercial release acceptance remain Pending; no manual result is inferred from this authorization. [ResumeAuthorization.md](ResumeAuthorization.md) records the current development authority and verification/checkpoint obligations. The audit and original gate outcome below are retained as historical evidence.

## Original audit outcome (historical)

**GATED — AUDIT AND ACCEPTANCE PREPARATION ONLY. Batch 2 implementation has not started.**

The Batch 2 request, section 2, states: “If researcher acceptance has not been completed, perform the non-destructive audit and prepare the necessary acceptance checks, but stop before implementing dependent Batch 2 changes.”

The tracked [Batch 1 acceptance checklist](../batch-1/ManualAcceptance.md) marks every scenario Pending. The [completion report](../batch-1/CompletionReport.md) and Git receipt also explicitly retain manual/live/visual acceptance as Pending. No dated researcher acceptance outcomes were available during this audit. A request for the actual outcomes was presented; silence is not acceptance. The instruction to begin Batch 2 does not itself establish that the stated acceptance gate has passed.

No application source, UI, tests, dependencies, database models, migrations, production data or repository settings were changed. No app window, Google account connection, live publication, synchronisation or paid AI operation was launched. Existing researcher workspaces and the Java repository were not accessed or modified.

## Repository and backup audit

| Item | Observed value |
|---|---|
| Root | `D:/SkiliteScholarDesktop` |
| Origin | `https://github.com/jayapps1/SKILITE-SCHOLAR-DESKTOP-EDITION.git` |
| Visibility / default branch | Public / main, rechecked through the GitHub connector |
| Active branch | `checkpoint/desktop-research-workflows-20261229` |
| Initial local and authenticated remote HEAD | `7466e8873d5ecbc6cbbdd1d14484afb45bddf30a` |
| Batch 1 implementation commit | `79ad3131dc57b495a30b6767a6bcd145ac8a79bd` |
| Initial working tree / divergence | Clean; ahead 0, behind 0; no unpushed commits |
| Fetch | Succeeded after permission to update protected `.git/FETCH_HEAD` |
| Local and remote main | `12c15a4d364251e6bfea697b48e0c270c8dc9d37` |
| Pre-implementation source backup | Existing synchronized `7466e88` preserves the exact audited application source. Audit documents are prepared locally; their documentation-only checkpoint is blocked by the approval-review failure described below |
| Outgoing scope | Only this audit, acceptance preparation and sanitized verification metadata |

The repository remains public. Source/IP pushed there is publicly accessible under the researcher's explicit desktop-backup authorization. Private accounts, credentials, response records, research documents, raw logs and databases are excluded. Visibility, permissions, ownership and branch protection were not changed. No force push, history rewrite, main merge, release or Java operation occurred. There is no Batch 2 implementation commit or new audit checkpoint. The last verified remote source checkpoint remains `7466e8873d5ecbc6cbbdd1d14484afb45bddf30a`.

### Git checkpoint blocker

The request to stage exactly the three reviewed audit documents was **not executed**. Automatic approval review could not complete because the workspace was out of credits. The review explicitly classified this as a review failure, not a determination that the action was unsafe. No alternate staging or remote-writing method was used to bypass that check. No audit commit or push succeeded; the three audit documents remain local and untracked. Restore approval-review capacity or obtain appropriate guidance before retrying the already-authorized Git action.

## Baseline evidence verification

The current application tree is unchanged from the Batch 1 documentation checkpoint. The retained evidence was inspected rather than treated as a fresh execution:

- Three historical unfiltered TRX receipts substantiate **928 passed, zero failed, zero skipped**: 810 application, 84 desktop, 34 cloud.
- Their hashes match the tracked Batch 1 verification record. The Release build log, unfiltered test log and EF model-check log hashes also match.
- All 16 Batch 1 source/test/XAML hash records match current files. That historical JSON stores its records under `SourceHashes.value`; the audit reads the actual entries rather than treating the wrapper as a path record.
- The retained Release build reports zero warnings/errors and the retained EF check reports no pending model changes. No new build, test suite or EF command was run for this documentation-only gated audit.
- No existing test, threshold, runsettings file or application source was modified. Fresh verification of the actual then-current baseline remains mandatory before dependent implementation resumes.

`AuditVerification.json` records the checked evidence and explicitly reports zero fresh test executions. Historical automated success does not satisfy researcher-led WPF acceptance.

## Existing Google implementation: reuse inventory

| Area | Actual source authority and observed behavior | Assessment / remaining acceptance |
|---|---|---|
| Account connection | `GoogleOAuthService`: system-browser authorization-code/PKCE flow, loopback callback, state checking and per-researcher protected token records | Implemented backend; browser cancellation, account identity and actual deployment configuration still need acceptance |
| Expiry, refresh and revocation | `GetValidAccessTokenAsync`, scope checks, refresh persistence, disconnect/revoke and captured-researcher checks | Existing implementation and regression coverage; do not claim live renewal/revocation was exercised in this audit |
| Credential/configuration boundary | `GoogleOAuthOptions` and DI read administrator/deployment configuration; existing secure store protects per-researcher tokens | Configuration dependency, not proof of a broken connection. Actual values were not read. Production consent/verification status was not established |
| Normal Google UI | Settings provides connected-account/status/capability information, reconnect, disconnect, connection tests and separate diagnostics | Working controls already exist; privacy wording and route clarity need correction/review after the gate |
| Forms/Sheets import | `GoogleFormsAndSheetsService`: authorized editor-link/ID inspection, question parsing, section/type/options metadata, Sheets tabs/values and response import | Implemented resource-by-link access; no general account-wide Form/Sheet picker was found in the audited contracts/UI. Treat picker discovery as an unimplemented workflow capability, not an OAuth failure |
| Publishing | `Publishing` partial and `GooglePublicationCompiler`: researcher authorization, readiness fingerprint, protected snapshots, durable intent, concurrency controls, verified structure, publish-state readback and actual `responderUri` validation | Substantial existing implementation; preserve it. Live account restrictions, actual supported types and respondent access remain unverified |
| Response spreadsheets | `Spreadsheets` partial and `GoogleNativeLinkSetupScript`: independent mirrors, native-link readback and optional fixed researcher-reviewed setup script | Distinct capabilities already exist; an independent mirror must not be described as the native response destination |
| Synchronisation | `CollectionSync`: source-scoped stable response IDs, retained raw revisions/cleaned decisions, quarantine/conflict records, dataset revision updates and last-success metadata | Implemented coordinator; actual source/account sync is pending. Missing remote records are marked for review rather than automatically deleted |
| Retries and errors | `GoogleCollectionTransport`: bounded GET retries for transient failures/rate limits; ambiguous writes are not automatically replayed; sanitized failures | Implemented for this transport; legacy import paths have separate HTTP/error handling and must be evaluated separately, not assumed identical |
| Independent instruments | Publication, operation, dataset, mapping and history records are scoped by researcher/workspace/questionnaire/source | Existing data model and tests support separation; retain the scopes and independent denominators |
| Optional platform route | Existing Java-backed compatibility adapters remain alongside direct desktop OAuth | Desktop-side compatibility is not authority to modify Java. Which route the installed deployment uses needs explicit acceptance |

Representative retained regression files include `ManagedGoogleOAuthAndTestConnectionTests`, `GoogleOAuthRecoveryTests`, `GoogleCollectionIntegrityTests`, `GoogleCollectionRecoveryAndOwnershipTests`, `GoogleCollectionSpreadsheetLifecycleTests`, `GooglePublicationConcurrencyAndHistoryTests`, `GoogleCollectionTransportTests` and `GooglePublishedCollectionSyncTests`. Their mocked HTTP operations are not live Google verification. Existing real-DPAPI tests require the normal Windows profile.

### Google API and deployment boundaries

The Forms REST resource exposes `linkedSheetId` as output-only; it does not offer a native response-destination setter. Existing manual/researcher-reviewed linking should be retained rather than inventing an endpoint. [Google Forms REST reference](https://developers.google.com/workspace/forms/api/reference/rest/v1/forms).

Apps Script provides `Form.setDestination`. The existing desktop implementation generates fixed setup text for a researcher to review and run; this audit did not execute it. [Google Apps Script Form reference](https://developers.google.com/apps-script/reference/forms/form).

Desktop OAuth applications are public clients and cannot rely on a distributed secret remaining confidential. Existing system-browser/loopback/PKCE and protected local credentials are reusable; deployment must still supply appropriate client configuration, API access and consent settings. No Google application approval or production verification is claimed. [Google desktop OAuth guidance](https://developers.google.com/identity/protocols/oauth2/native-app).

## Research Starter and alignment audit

The existing Starter supports saving a draft independently of Mark Ready, custom fields, separate objectives/questions, shared context snapshots, reviewed recommendations, amendment/impact review and multiple planning starting points. `ResearchStarterService`, `ResearchStarterContextService`, `ResearchAlignmentService`, `LocalResearchAlignmentPlanner` and the evidence/Writer services should remain authoritative.

The actual UI still presents a step-based project workflow, states that the discipline is fixed to Software Development, gives software-only examples for project type and foregrounds a proposed software solution. The restriction is also represented in the model: `ResearchDiscipline` currently has only `SoftwareDevelopment`, and `Workspace` defaults/creates that value. This is a confirmed UI/model mismatch with the broader text-based profile and context/planning support, not merely a label to replace. It does not prove that all backend research support is absent. After acceptance, examine backward-compatible discipline semantics before deciding whether any schema/data migration is actually necessary; reuse the existing draft, custom-field and recommendation machinery.

## Audit register and deferred corrective work

| ID | Classification | Verified source evidence / limitation | Required next check; current status |
|---|---|---|---|
| B2-AUD-01 | Confirmed UI/model discipline mismatch | `ResearchStarterView.xaml` uses fixed software wording; `WorkspaceEnums.ResearchDiscipline` contains only SoftwareDevelopment and `Workspace` sets that value despite broader profile/planning text | After gate, reproduce ordinary education/documentary flows and review backward-compatible discipline semantics as well as UI simplification; preserve custom fields and existing workspaces. **Unchanged; implementation gated** |
| B2-AUD-02 | Confirmed capability/privacy wording mismatch | Settings' normal Google privacy copy claims read-only-only permissions and that Google files are never modified; existing publisher and opt-in app-file scope support authorized creation/writes | After gate, align normal copy/capabilities with actual granted permissions and selected route. **Unchanged; implementation gated** |
| B2-AUD-03 / QA-33 | Previously reported runtime defect; static ordering risk remains | `App.OnStartup` starts the host before `StartupCoordinator.RunAsync`; cleanup worker waits four seconds rather than a database-readiness signal; cleanup telemetry reaches `SettingsService.GetOrCreateAsync` and `ApplicationSettings` | Reproduce with disposable first-run initialization delayed beyond four seconds; inspect cancellation, repeated initialization, shutdown and protected files. No startup reproduction or repair performed. **Unresolved** |
| B2-AUD-04 / QA-34 | Previously reported runtime warning; sentinel candidate remains | Writing preferences configure database default Balanced; enum Concise is CLR zero, Balanced is one; no explicit sentinel is configured on this owned preference | Capture model warning/SQL in an isolated fixture; insert/reload explicit Concise, Balanced and Comprehensive, then test updates/restart/legacy migration. No new runtime reproduction or repair performed. **Unresolved** |
| B2-AUD-05 | Workflow capability gap requiring scope/UX review | Authorized access by pasted Form/Sheet URL/ID exists; a general resource picker was not found | Check desired discovery scope and account-authorized file selection without broadening permissions unnecessarily. **Not an established Google API failure; implementation gated** |
| B2-AUD-06 | Configuration / live evidence gap | Source supports administrator-configured direct OAuth and optional existing platform compatibility; no consent-console or installed configuration evidence was inspected | Verify chosen route, appropriate client configuration and actual consent status privately. **Not classified as an application defect** |
| B2-AUD-07 | Corrected expectation / original source verification outstanding | Researcher reports 133 current Form responses and identifies 150 as an intended simulated target | Do not use 150 as source truth or claim missing rows. Compare authorized source/export/import stages if provided. **No demonstrated software defect** |

QA-33/QA-34 are not closed by the old clean build, matching hashes or static inspection. No migrations/default changes, cleanup execution or speculative fixes were introduced. Existing cleanup tests cover expiry, LRU, locked files, path rejection and protected research data; they do not establish correct host/database startup ordering.

## Historical response-count clarification

The latest researcher clarification supersedes an expectation that the source must contain 150 responses. **133 is the researcher-reported current source count; 150 was a planned simulated count.** This audit did not access the private original Form/export/import records, so it does not independently certify a source or imported total.

If authorized original records show 133 at both source and import, classify the old discrepancy as **NON-DEFECT: expected simulation target differed from actual source**. Until that comparison is available, describe the evidence limitation without repeatedly reporting a confirmed import defect. Do not infer whether the 133 responses are genuine or simulated from these numbers alone; retain each dataset's recorded provenance and simulation designation. Universal counts/eligibility/duplicate reconciliation remain necessary.

## Acceptance preparation and resumption conditions

[AcceptancePreparation.md](AcceptancePreparation.md) provides a dated Batch 1 results template and the future Batch 2 scenarios. The existing launcher was inspected and still supplies its separate `InteractiveData` root via `--data-root`; it was not changed or launched.

To resume dependent implementation, obtain the researcher's actual dated outcomes and explicit acceptance of the relevant context, import, analysis, review, Writer, persistence, general-purpose and usability workflows. Record failures honestly and agree which blocking Batch 1 corrections are authorized. Then re-audit the then-current tree, establish a fresh baseline, create/verify the required source backup and implement verified corrections incrementally. New changes must preserve the 928 existing cases and add targeted regressions before full Release/test/model verification.

## Original audit scope and stop condition (superseded)

The local audit adds only `AcceptanceGateAndAudit.md`, `AcceptancePreparation.md` and `AuditVerification.json`. There is no Batch 2 source implementation, fresh automated pass claim, manual acceptance claim or production release. The existing synchronized source checkpoint is preserved. The new audit documents have not been committed or pushed because staging was blocked by the approval-review failure. Stop at the Batch 1 acceptance gate; do not proceed into dependent Batch 2 work or Batch 3.

The continuation request supersedes this historical implementation stop. The normal staging retry succeeded on resumption; a fresh build, baseline, EF check and verified pre-implementation checkpoint are required before source corrections. The prior review failure was not bypassed. The final Batch 2 completion report will record subsequent implementation and Git results; Batch 3 remains out of scope.
