> Archived development report. Source: `TestOutputs/Phase7E4B_Part1_CitationIntegrity/ImplementationReport.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Phase 7E.4B continuation: Part 1 implementation and verification

**Part 1: implemented citation lifecycle corrections with manual acceptance pending. Overall Phase 7E.4B remains PARTIALLY IMPLEMENTED.** This report applies to the desktop implementation and named isolated test behaviors. It does not certify the original practical manuscript or all seven continuation parts.

## 1. Initial implementation assessment

The repository already contained the previous save/recovery, current-inventory, rich-table and Word roundtrip improvements. The starting tree had **136 status entries**, with HEAD `12c15a4d364251e6bfea697b48e0c270c8dc9d37`; it was not a clean baseline. The new baseline build passed with zero warnings/errors and the complete baseline suite passed **562/562** (518 application, 34 cloud, 10 Windows). Existing unrelated changes were preserved. No applicable repository/parent AGENTS.md was found. Evidence: `git-status-start.txt`, `head-start.txt`, `Baseline`, `build-baseline.log`.

## 2. Confirmed root causes

Apply bypassed cache invalidation and durable bibliographic history; marking fields confirmed could bypass replacement protection; forced extraction could overwrite confirmed fields; open consumers retained copied metadata; a committed save followed by a reload failure looked like a failed save. Actual package tests also exposed missing hyperlinks for bare IEEE DOI text. DOI parsing truncated balanced punctuation, and Crossref article numbers were incorrectly treated as page ranges. The added audit model required explicit history transfer during duplicate merge. See `RootCauseAnalysis.md` for the precise scope of each finding.

## 3. Unconfirmed hypotheses

The original researcher's database, attachments and V2/V3/V4 files were not inspected or changed. The historical first divergence for Taju/Masalha and the actual earlier count discrepancy remain unconfirmed. No index-based swapping was established in the current compiler. Synthetic fixture success is not evidence that the original data was repaired.

## 4. Existing services reused

The existing source ingestion/extraction, unified library, reconciliation, identity validator, scholarly provider integrations, Citation Finder, structured anchors, formatting engine, compiler, exporters, recovery dashboard and DI remain authoritative. `CitationLifecycleMap.md` maps sources, projections, historical snapshots and consumers. New event/navigation helpers, audit history and inventory summaries extend these services; they do not form a second citation database or formatting engine.

## 5. Exact source files modified

`AffectedFilesAndMethods.csv` lists the Part 1 source files and affected methods/members, including both additive migrations and generated model files. It separates this task's changes from the much larger preexisting dirty tree. Tests and evidence live in the same desktop repository; no Java/React source, original researcher material, credentials, commit or push was involved.

## 6. Metadata synchronisation implementation

Selected fields and authors, normalized identifiers, provenance, optimistic version and bibliographic audit row now commit atomically. Operation IDs make identical repeated Apply submissions idempotent and reject a reused ID with different payload. Protected replacement requires explicit approval. Save success and saved-but-refresh-pending are distinct states. Direct reference/source editing also records history; rollback writes a new revision and rejects intervening changes to affected fields.

Identity-only notifications target reference/library/Writer/final-editor/source-detail projections. Latest-revision, researcher and workspace checks reject obsolete results. Pending prose and metadata forms are preserved. Generated bibliography refresh replaces only generated blocks, retaining live body objects. A corrected paginated preview is invalidated until recompiled. Metadata-dependent caches are separate from embeddings; reference-specific evidence invalidation preserves unrelated references. In-flight invalidation cannot repopulate old metadata.

Retrieval constructs current bibliographic context from canonical records; stored extraction chunks and embeddings remain text-dependent. A deterministic correction does not invoke an AI provider. Accepted prose is retained, with title/author/year narrative advisories for recognizable old untagged mentions. This advisory cannot prove every affected factual claim has been found.

## 7. Citation Finder behaviour preserved

Existing investigation, candidate comparison, selected fields, explicit protection override and preview/copy formatting remain. Approval includes proposal identity and evidence identity/provider, then reloads the stored record. Candidate investigation never automatically changes metadata. Review navigation can open the exact authorized reference using a one-shot scoped target. Reopening uses canonical current metadata; no automatic paid investigation is triggered. Saved-refresh errors tell the researcher that persistence succeeded before refreshing failed.

## 8. Citation identity corrections

`AcademicSource.Id` remains the publication identity; display indices, labels and titles never substitute for it. Paragraph/group/rich-table identity is preserved through saving, numbering, styles, compilation and supported roundtrips. Inventory labels distinguish stored rows, visible group appearances, work mentions, unique publications, disconnected rows, legacy unknown visibility, bibliography entries and link-record instances in saved versions.

Ordinary save preserves disconnected rows and source records. Writer exposes an explicit reconnect-at-caret action for an existing resolvable anchor. It rechecks the disconnected state, reuses that anchor/group, flushes through existing save controls and makes no guessed reassignment. The service regression restores a two-work group without adding rows. Missing-reference and ambiguous historical associations remain review-required. Interactive caret placement/restart acceptance remains pending.

## 9. DOI validation improvements

Valid DOI syntax is distinct from publication identity. Local duplicate/conflict comparison and current cached provider evidence compare title, authors, year and venue before accepting a correction or authorizing conflict-free export. Known mismatches block export; an unavailable provider leaves verification pending. Researcher-confirmed and citation-ready UI badges do not imply a registry-verified DOI.

Exact-identifier evidence is isolated by researcher/workspace/reference/revision and normalized DOI, records provider/time, and expires after 24 hours. It is an in-memory cache, not permanent registry certification. Existing provider timeout/retry/cancellation controls remain; tests use controlled HTTP/services, not live scholarly/paid calls. A fresh offline compile makes no network request or automatic metadata edit.

## 10. PDF metadata extraction corrections

Balanced DOI punctuation is preserved with raw tokens; unmatched trailing citation delimiters are removed only from normalized identifiers. Reference-list candidates remain distinct from publication front matter. Multiple eligible front-matter DOIs require review rather than arbitrary selection. Existing contamination/truncation checks and the approved full Ohanu-title fixture are covered. Confirmed fields survive reprocessing and even forced re-extraction. General PDF reading order, every ligature, affiliation/header and arbitrary multiline-title defect is not universally solved.

## 11. Bibliography generation corrections

Current reference IDs resolve to canonical records independently of order. Grouped works remain separate publications; numeric ordering and author-date disambiguation retain existing policies. SourceType is no longer indiscriminately forced to journal article by JSON import. Printed pages remain independent of DOI suffixes. Article/e-location identifiers have a separate field through provider, review, storage, formatting, BibTeX eid and RIS C7. Crossref distinguishes these fields: [bibliographic metadata guidance](https://www.crossref.org/documentation/principles-practices/best-practices/bibliographic/).

Taju's approved DOI and pages 221-232 coexist with Masalha's separate DOI in actual output. Corrections are generic production logic; these names/identifiers appear only in isolated regression fixtures. AI-authored strings do not replace structured bibliography records.

## 12. Citation style verification

All **eight installed styles** are exercised for publication identity and unchanged stored metadata. Existing numeric ordering, author-year sorting/disambiguation and partial-scope tests remain passing. Reference settings now use the shared installed-style catalog. Article numbers display separately from pages, including absent-venue metadata. This is not exhaustive certification of external style manuals or every institution/Starter/settings interaction; those remain acceptance scope.

## 13. Export verification

Actual full and partial DOCX/PDF files are generated and their content checked. Native DOCX relationships are inspected so each displayed DOI points to its own DOI URL, including bare IEEE DOI text. PDF text is read from actual files. Unicode authors, independent pages and correct Taju/Masalha associations are asserted. Actual BibTeX/RIS files are reimported through the supported parser; article numbers survive separately from pages. Historical files retain their hash and a later export under the same requested name receives a separate file with current metadata.

`Sample.docx`, `Sample.pdf`, `Sample.bib`, `Sample.ris` and partial samples are copied from the latest successful main fixture. `ExportIntegrityResults.json` and `artifact-provenance.json` identify their exact source paths. External Microsoft Word opening/editing and independent reference-manager compatibility remain pending; package assertions are not interactive verification.

## 14. Database and migration changes

Two additive migrations introduce `ReferenceMetadataRevisions` (unique reference/revision and operation keys) and nullable `AcademicSource.ArticleNumber`: `20261228003854_AddReferenceMetadataRevisionHistory` and `20261228065351_PreserveBibliographicArticleNumbers`. Audit entries capture identity, actor, old/new fields, evidence provider, origin, timestamp, operation and rollback relation. Duplicate merge transfers audit provenance before deletion.

Migrations run only through isolated fixtures. No production migration, destructive recreation or original database health certification was performed. An initially empty development migration was replaced with the correct Release-model generation; intermediate logs remain. The model-only EF consistency check reports no changes since the latest migration (`model-consistency.log`). No new package dependency was introduced.

## 15. Researcher isolation verification

Actual foreign-workspace references and a different authenticated researcher are rejected. History/rollback/reconnect queries authorize the workspace and bind section/reference identity. Cached evidence and notifications include owner/workspace identity. Tests retain existing entitlement/security/DPAPI suites and use isolated SQLite stores and synthetic attachments. No authentication, ACL, credit or provider control was relaxed.

## 16. Performance implications

A correction refreshes the affected reference projection and metadata caches; it does not rebuild unrelated document embeddings. Source detail retains loaded text/attachments rather than rereading them. Existing indexing tests verify vector reuse and unchanged AI usage after a confirmed metadata correction. An aggregate citation refresh and Writer health refresh may still traverse the active manuscript; true dependency-based incremental integrity scans remain outside this change. Version-history counting is explicit/on request. No cold/warm timing, memory-leak or broad performance improvement is claimed.

## 17. Automated test results

Final clean Release build: **11 projects, 0 warnings, 0 errors** (`build-acceptance-final.log`). Complete unfiltered final solution run (`FinalVerified`, `tests-final-verified.log`): **559 application + 34 cloud + 13 Windows = 606 passed, 0 failed, 0 skipped**. Baseline: 562 passed. The first complete current run (`Final`, `tests-final.log`) retained 605 passed/1 failed before the explicit-protection fixture correction. Final per-project TRX counters and full named outcomes are in `FinalTestResults.json`. Commands used existing restored assets (`--no-restore`) and Release outputs (`--no-build` for tests). DPAPI tests ran in the normal user security context against isolated fixtures; no security assertion was relaxed.

The full baseline and final runs are unfiltered. Intermediate failures are retained: a new DOI relationship assertion exposed missing hyperlinks; the later focused run exposed EF author relationship-fixup duplication in audit snapshots and absent-venue article-number omission. Production code was corrected and assertions retained. A compilation error in the extended indexing test was fixed by importing EF's existing async extensions. The complete run also exposed a legacy acceptance fixture relying on mark-confirmed as implicit protected replacement permission. It now asserts rejection before explicitly approving replacement and retains all prior stable-ID/attachment/persistence assertions. No prior assertion was removed or security setting weakened to obtain a pass.

`RequirementToTestCoverage.csv` classifies T01-T45 and R01-R23. Classification applies to the named behavior and evidence, with explicit limitations; it is not a blanket phase release certificate. `MetadataRevisionTests.json`, `CitationIdentityTests.json`, `ProjectTypeCoverage.csv` and exact TRX files contain the underlying cases.

## 18. Interactive verification results

Signed-in WPF flows, operating-system clipboard interaction, keyboard/screen-reader behavior, Microsoft Word and third-party reference-manager acceptance were **not performed** in this continuation. Real Windows view-model tests and STA FlowDocument tests passed independently; they do not establish interactive usability. No WPF/Word screenshots were fabricated. Rendered PDF inspection, if performed, is recorded separately below and concerns only the named output pages.

Windows.Data.Pdf rendered actual pages 0 and 5 of the six-page sample. Page 5 was visually inspected: Taju and Masalha retain separate DOI values, pages 221-232 remain with Taju, and the Unicode author Garc?a displays correctly, with no observed clipping/overlap on this bibliography page. The declaration page also rendered cleanly. Images are `FinalSamplePage0.png` and `FinalSampleBibliography.png`; this is not a whole-document or WPF visual audit.

## 19. Remaining implementation gaps

Continuation on 2026-12-28: actual sample PDF pages 1-4 were rendered with Windows.Data.Pdf and visually inspected, extending the earlier pages 0/5 evidence to all six sample pages. Acknowledgements and the heading-only introduction/literature pages show no observed clipping or overlap. The methodology page displays grouped citations [1]–[3] in prose, its table caption and a dark table cell without observed clipping or overlap. This sparse synthetic sample does not establish broad layout coverage. Image paths and SHA-256 hashes are recorded in `visual-evidence-continuation.json`; `FinalSamplePage1.png` through `FinalSamplePage4.png` retain the renders. Rendering used a process-scoped execution-policy override after the default script invocation was blocked; no persistent policy was changed. Interactive acceptance remains pending; see `InteractiveAcceptanceChecklist.md`.

`RemainingIssues.md` records current limits. General PDF cleanup, arbitrary narrative factual-claim association, full external style conformance, interactive multi-view synchronization/reconnection and external manager acceptance are incomplete or pending. Evidence caches intentionally expire and are memory-only. Historical snapshot counts are record instances, not unique works or an automatic retirement taxonomy. Missing-reference reconnection never guesses a substitute. The broader 7E.4B items from the earlier report remain outside this citation-only continuation.

## 20. Manual acceptance instructions

Use an isolated copy. Open a known reference in Finder, select only approved fields, explicitly approve protected replacement, Apply twice, reopen/restart, and verify history. Keep pending Writer/final-editor/source form edits while correcting another reference. Confirm current picker/tooltip/copy output, group counts, legacy/disconnected labels and bibliography. Test save failure/retry and concurrent approvals. Restore a selected metadata revision and verify citations remain connected. Reconnect a known disconnected group at a chosen caret, save/reopen, and inspect placement. Leave missing or ambiguous identities for review.

Export full and selected sections in all required styles. Open DOCX in Word without repair; inspect DOI text and click targets, Unicode, rich tables and page/article fields. Inspect actual PDF bibliography pages and import BibTeX/RIS into the intended external manager. Verify an old export remains unchanged. Review offline/unverified and provider-conflict states without treating network failure as invalidity. Never apply this procedure to original researcher files until the researcher explicitly chooses it.

## 21. Recommended next implementation action

Complete isolated interactive Part 1 acceptance and resolve any defects it reveals. Do not certify all Phase 7E.4B, begin Part 2 or Phase 7E.5, or regenerate/correct the original practical workspace from these automated results. A researcher-controlled practical export can follow explicit acceptance using copied material and a new filename.
