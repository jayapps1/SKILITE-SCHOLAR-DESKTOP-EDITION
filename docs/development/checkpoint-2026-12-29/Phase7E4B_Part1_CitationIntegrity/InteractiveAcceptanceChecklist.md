> Archived development report. Source: `TestOutputs/Phase7E4B_Part1_CitationIntegrity/InteractiveAcceptanceChecklist.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Part 1 interactive acceptance record

Status: PENDING. Use an isolated synthetic workspace or a researcher-approved copy. Do not use original researcher material. This checklist records outstanding acceptance; no row is a claimed pass.

User direction, 2026-12-28: interactive manual acceptance is PAUSED until the Intelligent Research Alignment Engine and questionnaire generation functionality have been implemented. Preserve the launcher, separate data root, authentication controls and existing testing database. Do not create further researcher accounts or modify original researcher projects. The startup cache-cleanup failure and EF ExplanationDepth default/sentinel warning require investigation and regression testing before final release acceptance; neither is resolved by the recorded startup success.

Launch preparation on 2026-12-28: `StartIsolatedAcceptance.ps1` launched Release process 11952 with `--data-root` pointing to this directory's `InteractiveData` folder. Startup logged completion at 17:25:41 UTC and the new isolated database was created. No signed-in workspace or visual interaction is claimed. Create a local test account through the normal authentication flow, then a synthetic workspace; use the same launcher for restart checks. Close the app before relaunching. This profile contains no copied researcher data. Do not commit the profile: account setup may place authentication material there.

The launch option retains the default profile when omitted and rejects invalid overrides rather than falling back. The desktop test project passed 18/18 after this change (`StartupIsolation/startup-isolation.trx`); the previous 606-test solution run was not repeated. Fresh startup logged a background cache cleanup failure before database initialisation completed, followed by successful startup. This observation remains unresolved and is not an acceptance pass; see `StartupAcceptanceNotes.md`.

Record application build/commit, workspace identity, tester, UTC date and evidence paths before execution. The existing 606 passing automated tests remain separate evidence; they were not rerun for this documentation and rendering continuation.

| Check | Procedure and expected result | Status |
| --- | --- | --- |
| Metadata persistence | In Finder, approve selected fields and explicit protected replacement; Apply twice, reopen and restart. Values persist and history has one logical revision. | Pending |
| Pending edits | Keep unsaved prose and metadata forms open while correcting another reference. Prose and form edits survive; relevant current views refresh. | Pending |
| Save/refresh failure | Exercise controlled save failure/retry and saved-but-refresh-pending behavior. UI distinguishes persistence failure from refresh failure. | Pending |
| Concurrent approval | Review competing corrections in two views. Stale approval is rejected without overwriting newer fields. | Pending |
| Rollback | Restore an approved revision; citations remain connected. An intervening affected-field change prevents stale rollback. | Pending |
| Reconnect | Place caret explicitly, reconnect an existing disconnected group, save and restart. Placement and original group identity persist without duplicate rows. Missing/ambiguous references remain review-required. | Pending |
| Current projections | Compare picker, tooltip, copy output, bibliography and inventory scope labels after correction. Confirm expected canonical metadata and scoped counts. | Pending |
| Keyboard and clipboard | Complete Finder/reconnect controls using keyboard; check focus, screen-reader labels and actual clipboard paste. | Pending |
| Word | Open full and selected-section DOCX exports in Microsoft Word without repair; inspect/click DOI links, Unicode, rich tables, pages and article numbers. | Pending |
| External manager | Import BibTeX and RIS into the intended reference manager; inspect publication associations, pages and article numbers. Record application/version. | Pending |
| Offline/provider state | Inspect unavailable and conflicting provider evidence. Unavailability remains pending; known conflicts block export appropriately. | Pending |
| Historical export | Export with the same requested name after correction. Prior file hash remains unchanged and the new file has current metadata. | Pending |

For every row, record actual result, evidence and any defect before marking pass/fail. PDF rendering alone cannot complete these rows. No tool for driving the signed-in WPF interface was available during this continuation; running desktop/Word processes had empty main-window titles. Phase 7E.4B remains PARTIALLY IMPLEMENTED, with Part 1 interactive acceptance pending.
