# Root causes and extension strategy

The existing manager was designed around imported questionnaire variables and response datasets. It can already create a response-free questionnaire, but does not model instrument approval separately from collection. Part B adds authoring metadata to that canonical entity rather than replacing its identity or manager.

The original bulk parser normalized every non-empty line as question wording and silently deduplicated repeated wording. Structured TYPE/OPTIONS blocks therefore lost their intended meaning. The replacement produces a non-persisting preview, preserves original error lines, blocks the entire malformed append and reserves duplicate wording for explicit quality review. The existing visible bulk-add button also referenced a nonexistent command; its binding now points to the implemented command.

Instrument changes originally rewrote the current canonical question graph and could cascade-delete response values for omitted questions. New immutable structure snapshots and response-version pinning preserve provenance, while deletion of questions with collected responses is blocked. Exhaustive amendment classification and historical-version analysis remain under development.

An early EF scaffolding command used stale Debug output and produced an empty migration. Reviewing the generated operations exposed it. That uncommitted scaffolding was removed; the tracked HEAD snapshot was restored byte-for-byte, the Infrastructure Release project rebuilt, and EF regenerated the migration from that verified basis. The retained migration adds only authoring state/design columns, a nullable respondent instrument-version identity and an immutable revision table/index. Historical migration files were not rewritten. All intermediate diagnostics remain local for provenance.


## Subsequent investigation notes

- The full interim run exposed a null Blocks collection in an existing Writer appendix. Duplicate detection now handles legacy empty content without suppressing the original regression test.
- Consent validation correctly gained a distinct missing-refusal rule. The focused test now asserts each actual blocker rather than accepting an outdated count.
- Old response-bearing edit fixtures used an unrestricted structural save. The new amendment contract intentionally requires reason, impact review and an exact-content fingerprint. Fixtures assert the legacy call is rejected, then exercise the reviewed contract while retaining original mapping/staleness checks.
- Existing scale option scoring assumed one-based positions. Authored minimum offsets and persisted NumericValue must be respected; historical projection also compares scores to avoid reinterpreting prior measurements. Latest changes require final regression verification.
- Treating Short Text/Long Text as the same authored enum discarded form semantics. Additional authoring enums are retained and compatible analysis aliases are resolved only at the analysis boundary. Ranking and grids have explicit unsupported-analysis behavior.
- Local raw-response cleaning used a helper that trimmed/truncated source text. The local manual collection path now preserves raw text and explicitly rejects storage overflow; cleaned values remain separate.
- Separate preview/export/appendix text builders omitted different parts of the instrument. A shared structure-only renderer now covers introduction, instructions, consent, sections, response rules, grid tables, navigation and closing text. Large/multiple artifact inspection remains pending.

## Existing unrelated release blockers retained

1. Background cache-cleanup database query can execute before initialization completes. Investigation and regression testing are still required; this Part B work does not claim to fix it.
2. EF Core default/sentinel warning for ResearchWritingPreferences.ExplanationDepth remains outstanding for investigation and regression testing before final release acceptance.

No original researcher project or acceptance database is a reproduction fixture for either issue.


## Final review corrections

Previously documented study population/purpose updates used the legacy metadata path without preserving instrument history or invalidating local approval. The path now snapshots an existing declaration (or explicitly approved structure), pins prior rows and resets approval. Old responses receive a historical-review disposition under changed context while their stored raw values are retained. First-time annotation of undocumented legacy context cannot reconstruct prior collection metadata; that legacy limit remains explicit.

The routing regression now covers both all-exit unreachable sections and bypass of a middle section. A duplicate test-local name was caught by compilation and corrected without removing either assertion. Known consent wording retains its explicit screening classification confidence after question-mark normalization. Direct authorship/construct/attribution editors preserve loaded metadata and require reloading a stale design before editing existing metadata.


The final call-path review found that guided whole-questionnaire analysis directly invokes the shared descriptive routine. A guard only in RunAnalysisAsync was insufficient for ranking/grid types: a valid structured answer could otherwise become a nominal frequency table. The shared routine now refuses these unsupported structures, and the typed-authoring integration fixture asserts both public single-item and whole-questionnaire paths fail without tables while compatible scale items still succeed.


Grid validation now measures selection bounds against configured columns rather than the flat option list. Single-answer structures reject impossible multi-selection limits, and negative maximum counts are rejected. The typed persistence fixture creates an actual grid with a one-selection-per-row rule before testing both analysis entry paths.
