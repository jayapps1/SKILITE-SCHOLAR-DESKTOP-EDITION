> Archived development report. Source: `TestOutputs/Phase7E4B_IntegrityRegression/CompletionReport.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Phase 7E.4B implementation and verification report

**Current implementation classification: PARTIALLY IMPLEMENTED.**

The requested target label is **RELEASE CANDIDATE - PRACTICAL V5 ACCEPTANCE PENDING**. This report does not certify that the entire phase meets that release gate: the coverage matrix explicitly records remaining implementation work as well as manual acceptance. Automated passing counts are evidence for the tested behavior only.

## 1. Executive result

Implemented focused corrections in the existing architecture for Writer save races, disconnected citation preservation, current citation analytics, rich table inline identities, local publication identity findings, contextual technology decisions, numbered figure detection, and grouped integrity review. The implementation also now covers cross-editor flush protections, identity-preserving grid/anchored tables, shared caption/numbering, verified editable Word rich-table roundtrip, and timing-based Gantt parsing/rendering. No original workspace corrections, full V5 generation, live paid AI calls, Java edits, commits, or pushes were performed.

## 2. Repository baseline

HEAD: `12c15a4d364251e6bfea697b48e0c270c8dc9d37`. Starting working-tree entries: **119**. The tree was already substantially modified. Starting evidence: `git-status-start.txt`. Ending evidence: `git-status-end.txt`. No repository or parent `AGENTS.md` was found. Existing project boundaries and DI were retained. `architecture-map.json` locates the requested implementations; it is a location map, not evidence that every method was exhaustively audited.

## 3. Starting test baseline

Complete unfiltered `dotnet test SkiliteScholar.sln -c Release --no-restore`: desktop **475 passed / 2 failed / 0 skipped**, cloud **34 passed / 0 failed / 0 skipped**. The two profile tests failed in Windows DPAPI under the sandbox. Both passed when rerun outside the sandbox against isolated fixtures; no security control or assertion was relaxed. Baseline TRX files and the two-test recheck are under `Baseline`.

## 4. Practical defect register and coverage

`RequirementToTestCoverage.csv` and `defect-register.json` account for every UAT-V4-001 through UAT-V4-024 with observed issue, classification, implementation, behavioral evidence and limitations. The supplied practical V4 symptoms were treated as regression input. The original V4 DOCX and live researcher database were not inspected or modified, so this report does not establish the precise historical origin of each of the actual 44 relationships or the actual 36-count discrepancy.

## 5. Confirmed shared root causes

- `ResearchWriterViewModel.SaveCurrentSectionCoreAsync` previously cleared the dirty state after an awaited save without checking whether the editor changed during that save. Manual save and autosave could also overlap.
- `ManuscriptRecoveryService.AssessHealthAndPreviewRecoveryAsync` previously calculated concentration from **all stored anchor rows**, whereas bibliography/compiler logic filtered against structured content.
- Recovery marked absent inline anchors as `DeterministicSafe` and eligible for automatic pruning. Normal section persistence also deleted disconnected anchors, even when representation loss could have caused the disconnection.
- `StructuredTableRow` contained string cells only; editor serialization and citation traversal could not preserve table inline identities.
- `ResearchDecisionGovernor` used a nearby-text window and first string occurrence; these could exempt a real commitment near literature or treat literature/future/negative mentions as current choices.
- Figure promise detection depended on selected phrases and whether any figure existed in the section, without validating a particular numbered target.
- The recovery UI selected the first snapshot without distinguishing historical accepted backups from unsaved edits.

## 6. Existing architecture investigation

Existing save, recovery, version, citation, reference, decision, quality, figure, table, compiler and export services were reused. Added `CurrentCitationInventory` is a deterministic policy helper, not a parallel citation engine. Added rich-cell traversal remains in existing structured contracts. No replacement research/editor/export/AI system was introduced. The complete required class-location map is `architecture-map.json`. Exact files, methods, changes and verification scope are listed in `AffectedFilesAndMethods.csv`.

## 7. Append persistence

Existing `SectionAiDraftService.ApplyPreviewToSectionAsync` already persists accepted Append content and provenance. Its existing concurrency, authorization, preview identity and idempotency controls remain. Writer now refuses acceptance when flushing existing edits failed. No generation retry is triggered by save failure. Existing behavioral acceptance/idempotency suites remain applicable; WPF repeated-click interaction still needs manual acceptance.

## 8. Replace persistence

Existing confirmed Replace persists directly and captures the previous content. Its historical recovery snapshot is retained and now classified separately from unsaved edits. Existing safe Replace/idempotency tests exercise service persistence and recovery. No original manuscript replacement was performed.

## 9. Selected-block acceptance

The existing selected-block acceptance path still uses curated structured blocks and durable application. It now stops after an unsuccessful flush and refreshes local integrity after success. No blanket acceptance of unapproved previews was added. Interactive selected-block editing remains PENDING MANUAL ACCEPTANCE.

## 10. Manual edit autosave

Writer retains its 2.5-second debounce and revision-aware serialized saves. Structure Editor and Final Document Editor now debounce at two seconds, serialize durable saves, preserve edits made during an in-flight save, and retain dirty buffers after failure. Simultaneously dirty views require explicit reconciliation. Real Windows view-model tests cover failures, newer edits, concurrent flushes and queued saves; rapid WPF typing remains manual acceptance.

## 11. Save concurrency and editor state

Writer save completions verify loaded workspace and section identity before updating editor state. Save requests use the workspace associated with the loaded section, including when workspace context has already changed. Section navigation and supported explicit mutation paths stop when unsaved edits remain. The existing application-service optimistic concurrency controls remain intact. Multiple editor instances and closure/logout races still need focused acceptance.

## 12. Save status

`Saving changes...`, unsaved, saved, conflict, and failure/retry messages reflect the Writer operation. A recovery-stored success message is shown only after recovery persistence succeeds. A stale save does not mark newer edits saved. Current WPF save status controls were reused; screen-reader and keyboard acceptance remain pending.

## 13. Navigation, compilation and export flushing

Page transitions, workspace changes, voluntary logout and normal application closure await active editor flush. Failed persistence blocks compilation/export and keeps edits available. Concurrent transition requests coalesce and late completion verifies source page/session identity. Forced lock/signout proceeds immediately. Windows tests exercise the real editor and navigation view models with controlled service transport; interactive closure and restart acceptance remains pending.

## 14. Recovery state

`DocumentRecoverySnapshotDto.State` distinguishes `UnsavedEdits`, `HistoricalAcceptedRevision`, and `AlreadyPersisted`, using persisted content and save/capture times. The Writer banner selects unsaved edits only. No schema migration was needed. Recovery states and snapshot ownership are covered by `RecoveryStates_DistinguishPersistedUnsavedAndHistoricalContent`.

## 15. Restore Edits and Discard

Restoring unsaved content enters the existing autosave debounce. Successful exact-revision saves clear the corresponding stale banner. Service saves retire only snapshots captured before the save cutoff; `SavingOlderContent_PreservesNewerRecoverySnapshot` verifies a newer snapshot remains available. Historical snapshots remain returned by the existing service for recovery. The existing Discard interaction was retained; historical and unsaved recovery UX still needs manual acceptance.

## 16. Citation lifecycle

Normal save no longer deletes disconnected citation rows. The authoritative structured traversal now includes paragraphs, lists and rich table cells. Underlying references remain untouched. Existing tests formerly requiring destructive pruning now explicitly assert retained rows, absent current bibliography usage, preserved library records and continued rollback behavior. No assertions were simply removed to mask failures.

## 17. Disconnected citation recovery

Missing inline representation is now a review-required finding, excluded from bulk safe fixes. Researchers retain the row identity and reference for history/reconnection. The new UI can open the existing reference workflow. A complete evidence-backed reconnect/retire preview, historical association taxonomy and selective ambiguous correction UI remain outstanding.

## 18. Citation counts

`CurrentCitationInventory.CountWorks` is reused by Reference Library and bibliography counts. It counts individual distinct works in a visible group, preserves repeated appearances in separate prose, includes rich table cells and excludes disconnected rows from structured sections. Saved empty structured sections count zero. Legacy `{}`/malformed-content sections retain an explicit stored-row fallback rather than silently losing citations. Health concentration consumes bibliography counts. This is a current active manuscript scope, not an assertion that every partial-export scope is identical.

## 19. Rich table citations

Backward-compatible RichCells preserve supplied inline identity and formatting across WPF serialization, grid changes, anchored-table updates, label refresh, compilation and editable DOCX. Live WPF table capture retains assigned identities across repeated autosaves and separates copied tables that share metadata. Grid edits keep identities only for unchanged or unambiguous exact linked labels; ambiguous changes are rejected for researcher review. Anchored updates check section concurrency and persist atomically; the dialog stays open on failure. Integration tests verify current labels, native table runs, grouped citations and roundtrip identity. Complex external Word edits and source-attribution citation UX remain acceptance work.

## 20. Publication identity

The existing local validator is now exposed on `IBibliographicIdentityService` and invoked by the health scan. Conflicts and offline-unverified publication identity have distinct actions/indicators. No registry request or automatic metadata edit occurs in a scan. Unique incorrect DOI identities require independent metadata; a local scan cannot certify them from syntax alone. Exchanged DOI heuristics remain reviewable evidence, not authorization to swap researcher data.

## 21. Citation Finder and metadata integration

Existing Citation Finder, inspector and reconciliation services are retained. Local contaminated/truncated titles now contribute review-only metadata findings alongside DOI conflicts and offline-unverified identity. Navigation opens References & Citations. Exact reference preselection, trusted registry caches and propagation across every open tool remain incomplete.

## 22. Evidence quality

Existing evidence sufficiency and claim coverage analyzers remain in place. Concentration now uses current counts; high frequency is not treated as proof of claim support. No arbitrary minimum reference quota was added. Broader pre-generation evidence readiness and retrieval quality were not redesigned in this change.

## 23. Decision context

Technology checks now examine mentions beyond the first occurrence and respect sentence/contrastive-clause boundaries. Literature, reviewed systems, excluded/rejected choices, future work and tentative choices are protected; citations do not automatically exempt an explicit current-project commitment. This focused improvement covers database/mobile/rejected-choice checks. Other governed categories retain earlier heuristics.

## 24. Literature false-positive protection

Behavioral theory cases cover the practical mobile-application literature sentence, reviewed MySQL systems, exclusion, future recommendation, an unapproved Android commitment, mixed literature/current clauses, cited current commitments and a later current commitment after an earlier literature mention. Tests assert actual findings, not source strings.

## 25. Researcher inputs

No sample sizes, institutions, schedules, technologies, supervisor decisions or empirical results were invented. Existing Research Starter and decision workflows remain. Missing input completion remains RESEARCHER INPUT REQUIRED and academic adequacy remains ACADEMIC REVIEW REQUIRED.

## 26. Parent/child academic differentiation

Existing chapter controls and repetition tests were retained. No new semantic writing engine or paid rewrite was added. Semantic parent/child differentiation beyond existing deterministic analysis remains incomplete and must be assessed on a controlled practical document.

## 27. Visual preference enforcement

Existing text/table/diagram preference directives and researcher review remain. Improved missing-target findings do not generate diagrams automatically. Comprehensive post-provider enforcement for every preference remains incomplete; retained references to approved existing visuals still require practical acceptance.

## 28. Academic object numbering

New tables receive stable identities. Shared numbering orders inline and registered tables in the complete manuscript and preserves labels in partial exports. Current structured rich content overrides stale registered row strings. Unique full-caption/full-matrix matching reconnects legacy tables; ambiguous candidates are not guessed. Figures continue to use the existing figure service. Universal inline REF fields and every custom/export-exclusion policy remain incomplete.

## 29. Captions

Compilation-copy caption normalization removes numeric prefixes from table metadata and consolidates explicitly matched adjacent prose captions without mutating saved prose. Citation-bearing paragraphs are retained. Native Word and PDF output share the resulting canonical label/caption. Caption regressions and native XML checks cover the supported cases; arbitrary AI-generated or ambiguous captions remain reviewable.

## 30. Cross-references

Generic numbered `Figure`/`Fig.` mentions are checked against complete active manuscript figure labels, preventing an unrelated local figure from hiding a missing target and allowing a valid figure in another section. The practical combined Table 2.1/Figure 2.1 sentence is detected. Plurals/ranges, appendices, equations, unregistered objects, export-specific excluded targets and stable Word REF fields remain incomplete.

## 31. Diagram quality

Gantt SVG and PNG now share timing coordinates, wrapped labels, colors and canvas dimensions. PNG output no longer silently clamps large canvases. Above the pixel budget, complete SVG/source remain available and the UI explicitly reports unavailable PNG. Native parsing preserves supported explicit/after timing, overlapping activities and zero-duration milestones; unsupported timing returns no parsed model. Complex ER routing and Unicode bitmap-font parity remain outstanding.

## 32. Evidence & Figures

Existing insertion services are retained. Supported integrity findings can open Diagram Studio, and existing section navigation remains. Exact finding-specific insertion context, visual relevance review, and a full missing-visual recovery flow remain incomplete.

## 33. Schedules

Added deterministic schedule validation for identity, missing/reversed boundaries, milestone ranges, unknown/self/circular dependencies and typed finish/start relationships with lag or lead. Approved dates remain unchanged; relative schedules require explicit day/week positions. No default two-week duration or fabricated calendar date is supplied. The table retains complete input; generated source records dependency metadata while plotting approved boundaries. Dependency arrows and a full typed-dependency editing UI remain outstanding. Duration units and duration-bearing milestone midpoint placement follow the supported subset of the [Mermaid Gantt specification](https://mermaid.js.org/syntax/gantt.html).

## 34. Enumeration consistency

No general milestone-count/narrative-enumeration correction was implemented. Requires further deterministic analysis and academic-context review. No text was silently rewritten.

## 35. Preliminary pages

Existing export profiles/preflight suites retained. Sample PDF pages were rendered with Windows.Data.Pdf. A new full researcher-facing inclusion summary was not implemented. Institution-specific preliminary requirements remain configuration and manual acceptance items.

## 36. Grouped integrity dashboard

The existing dashboard groups findings by action, section and severity into collapsed expanders. Added text search, severity filtering, and displayed filtered/total/informational/review counts. Individual findings remain available without truncation. Expand-all, chapter/reference grouping, selection UX and virtualization need further work. WPF build success is not interactive verification.

## 37. Actionable commands

Go to Section remains. Open Review Tool navigates applicable findings to existing References & Citations, Research Starter or Diagram Studio after flushing edits. These routes do not yet select the exact reference or highlight the exact excerpt. Missing table findings are not a complete table-recovery wizard.

## 38. Automatic scans

Successful Writer manual/automatic saves and both AI acceptance paths trigger a local refresh. Cancellation and workspace/editor revision checks reject obsolete results; scans do not modify manuscript state or trigger generation. Refresh currently reruns a full scan: dependency-based incremental invalidation across every tool is outstanding.

## 39. Correction review and recovery

Safe bulk correction now shows the actual selected structural fixes before confirmation and supplies `ExpectedDocumentRevision`. The service rejects stale previews and rechecks revision before transaction mutation; existing protected backup creation remains mandatory. Disconnected citation rows are never included in this safe set. A stale-preview integration test preserves changed researcher text.

## 40. Compilation and export

Compiler and native DOCX tables preserve rich cell formatting and citation identities. Shared numbering covers inline and registered tables across full/partial exports. Caption consolidation works on compilation copies, preserving stored prose. Editable Word import verifies citation/table bookmarks against existing workspace and section identities, retains rich tables and grouped references, and rejects foreign section mapping. Integration tests export actual DOCX/PDF, inspect native XML/bookmarks and reimport/commit verified rich content. Interactive Word and complex external-document acceptance remain pending.

## 41. Database and migration status

No migration was added by this work. Existing latest migration remains `20261226085445_PromoteReferenceScopeMetadataColumns`. Automated fixtures use isolated SQLite databases and existing migrations. No destructive recreation or migration of the original researcher database was performed. No original-database health certification is claimed.

## 42. Security and privacy

No credential, auth, provider, entitlement, billing or isolation controls were weakened. Recovery capture additionally verifies that the section belongs to the authorized document/workspace. Tests remain isolated. API credentials and participant data were not inspected or logged. Existing security suites are included in the unfiltered run; this is not an external penetration-test certification.

## 43. AI and credits

All newly added paths are deterministic/local and contain no provider invocation. Existing mocked AI acceptance/accounting suites are included. No live paid request was made. Save failure does not retry generation. This phase did not add a fresh matrix for every provider/streaming interruption mode.

## 44. Performance

Baseline and final existing-suite compilation/duplicate/DOCX/PDF metrics are collected separately. No broad performance improvement is claimed. These are elapsed measurements under concurrent test load; they are not formal cold/warm distributions, UI startup timings, SQLite query counts or a sustained memory/leak audit. An intermediate preflight timing failure is retained in its TRX rather than hidden.


The slower full-suite sample prompted an isolated rerun of the existing scale benchmark; it passed, including actual output boundary markers. For the 244-page / 46,203-word tier:

| Operation | Baseline (ms) | Current full suite (ms) | Current isolated recheck (ms) |
| --- | ---: | ---: | ---: |
| Compile | 422 | 1831 | 381 |
| Duplicate scan | 447 | 813 | 293 |
| DOCX export | 140 | 367 | 137 |
| PDF export | 1027 | 2247 | 714 |

The load-sensitive spread does not establish a causal improvement or regression. Both samples are retained in performance-comparison.json, with the full-suite source snapshot in full-suite-benchmark-current.json and isolated test evidence under PerformanceRecheck.

## 45. Large benchmark

Existing scale suite generates actual rendered lengths over 50, 100 and 200 pages and checks boundary markers in actual DOCX/PDF output. Final results are in `performance-comparison.json` and provenance-linked benchmark artifacts. The earlier synthetic benchmark does not cover every newly requested mixed-media/history/rich-citation stress dimension; the full new mixed-content acceptance benchmark remains incomplete.

## 46. Coverage matrix

See `RequirementToTestCoverage.csv`. IMPLEMENTED AND AUTOMATICALLY TESTED applies to the named behavior only; PARTIALLY IMPLEMENTED identifies missing integration. No aggregate count is used to certify all thirty acceptance criteria.

## 47. New regression tests

Phase7E4BIntegrityRegressionTests covers current 94-visible/130-stored policy, rich citation/table identity, stale corrections, title/DOI findings, contextual decisions, recovery states, shared numbering/captions and editable Word roundtrip. Phase7E4BScheduleTests covers timing, units, unsupported/cyclic input, typed dependency constraints and SVG/PNG dimensions. The new Windows Desktop.Tests project tests real editor/navigation view-model persistence behavior using controlled transport, plus actual STA-thread WPF table serialization and stable identity capture. Existing destructive-pruning expectations became non-destructive preservation expectations. A prior Week 7-8 milestone fixture was corrected to an activity; a dedicated test now rejects ranged milestones.

## 48. Complete final test results

Complete unfiltered solution verification (ReleaseVerification): **518 application tests passed, 34 cloud tests passed, 9 Windows editor tests passed; 561 total, zero failed, zero skipped**. The subsequent desktop-only table serializer identity change is verified by the complete Windows project in DesktopFinal; application/cloud source remained unchanged after their passing run. The complete final Windows project passed **10/10**, including the real WPF table identity regression. Latest complete per-project total: **562 passed, 0 failed, 0 skipped** (518 application + 34 cloud + 10 Windows). See final-test-results.json for exact per-project evidence. No filtered result is substituted for an unfiltered project result.

The CompleteCurrent run exposed a duration-bearing Mermaid milestone compatibility regression. The parser was corrected to preserve dependency timing and render its marker at the specified interval midpoint; the original regression assertion was retained and a focused midpoint test added. Final verification is recorded after that correction.

Intermediate evidence is retained: `Final` contains the run that exposed missing legacy blocks; `Verified` contains the run that exposed two cross-account artifact-overwrite failures and the outdated 13-indicator assertion. Artifact tests now use unique run directories without changing ACLs or security settings. An overlapping build hit locked test DLLs; builds and final suites were subsequently sequenced.

## 49. Release build

The solution now contains 11 projects, including the Windows desktop behavior test project. The schedule build completed with zero warnings and zero errors; see build-schedule.log. Final corrected Release build: 11 projects, zero warnings, zero errors (build-release-final.log; prior corrected build in build-release-verified.log). All 13 focused schedule/compatibility tests passed after the milestone correction (schedule-compatibility.log). The complete unfiltered suite is recorded separately.

## 50. Actual artifact paths

Root: `<repo>\TestOutputs\Phase7E4B_IntegrityRegression\`.

`artifact-manifest.json` lists exact absolute paths, sizes, hashes and provenance for generated/collated artifacts. The citation sample is in `Artifacts\Run-...\`; earlier `Artifacts\CitationRichTable.docx/.pdf` and PDF raster pages are preserved. `FinalSuiteArtifacts` contains the final copied synthetic proposal, report, alternative-discipline, diagram and scale artifacts regenerated by the existing suites; `final-artifact-provenance.json` records their source paths/timestamps. `ExistingSuiteArtifacts` retains earlier copies. None is the researcher's original V2/V3/V4 or a regenerated V5.

## 51. Interactive application verification

**PENDING MANUAL ACCEPTANCE.** Microsoft Word COM activation failed with HRESULT 0x80070520 (logon session unavailable); no document was opened or changed. Package-level Word roundtrip tests passed independently. The real WPF application was built but not driven through a signed-in researcher workflow. No interactive save/recovery/dashboard/editor behavior is claimed from service assertions.

## 52. Screenshots and actual rendered pages

No application or Microsoft Word screenshots were fabricated. Windows.Data.Pdf rendered actual citation-table PDF pages; cover, acknowledgements, TOC and body/table page were inspected. The body sample shows `Evidence [1]` within its table without observed clipping or overlapping text. The regenerated Project_Gantt.png was also inspected: both activity labels, approved date offsets, complete bars and the time axis fit the canvas. These are rendered outputs, not WPF screenshots, and not a visual audit of every page or diagram. Reusable rendering source is `RenderPdfPage.ps1`; no persistent execution-policy change was made.

## 53. Technical limitations

Remaining gaps include true dependency-based incremental scans; acknowledgement invalidation and exact finding highlighting/selection; comprehensive citation lifecycle/history reconciliation; trusted online metadata verification caches; generalized multilingual decision analysis and universal object references; complete preference enforcement; narrative enumeration checks and typed schedule UI/dependency arrows; complex diagram routing/Unicode bitmap parity; a new comprehensive mixed-content benchmark; interactive WPF/Word and practical V5 acceptance. Implemented cross-editor flush, rich table identities, numbering and verified Word roundtrip should not be listed as wholly absent, but their interactive acceptance remains pending.

## 54. Manual acceptance

On an isolated copy: test rapid typing/save failure/retry and section/workspace/account changes; accept Append/Replace/selected blocks and reopen; restore/discard correctly classified recovery; search/filter/expand grouped findings; compare citation inventory and exports; inspect DOI candidates before any correction; test all visual preferences and missing-target recovery; inspect diagrams, captions and preliminary inclusion; open DOCX in Word without repair, edit/reimport; inspect PDF tables/media/Unicode across the full output. Keep original researcher files untouched until the researcher expressly confirms edits.

## 55. Controlled V5 verification procedure

First close the outstanding implementation gaps and complete isolated acceptance. Then the researcher may choose to copy the practical workspace, review metadata/decisions, accept only approved changes, insert explicitly selected visuals, save/reopen and export under a new filename. Reconcile citation counts by documented scope and inspect actual objects in Word/PDF. Do not regenerate or correct the original workspace automatically.

## 56. Next-phase recommendation

Do **not** start Phase 7E.5 or certify full 7E.4B completion from this report. Finish the listed 7E.4B implementation gaps and practical acceptance first. Requested eventual classification: **RELEASE CANDIDATE - PRACTICAL V5 ACCEPTANCE PENDING**; current overall evidence remains **PARTIALLY IMPLEMENTED**.
