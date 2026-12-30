# Batch 3 audit and baseline

Authorized scope: improve the existing desktop Assistant, Research Context Engine, Writer, academic policies and generation lifecycle. Batch 1/2 manual acceptance remains deferred, not passed. No Java operation, live/paid generation, main merge, force push or release is authorized by this work.

Initial clean local/remote checkpoint: `4cdfe948c56c0132a7728fcf7f9ca72663e023a5`, development branch `checkpoint/desktop-research-workflows-20261229`. Source implementation remains `7a696957dfaefac2e14281e3c6b5c6cf3e6170d8`. Local/remote main starts at `12c15a4d364251e6bfea697b48e0c270c8dc9d37`. Fetch succeeded; branch divergence is 0/0. Existing backup already preserves the untouched source. The fresh Release build passed with zero warnings/errors; EF reported no model changes. The complete fresh baseline passed all 961 cases (839 application, 88 desktop, 34 cloud), zero failed/skipped, before production corrections. Pre-implementation documentation checkpoint `face611b6f918d9a4ca8dfafd17a595e145bc895` was pushed and remotely verified; application source remained unchanged.

## Existing implementation to retain

- `ResearchConversationAndGenerationService`: persistent scoped conversations, consent, structured responses, citation identity checks, provider routing and generation provenance.
- `ResearchContextEngine` / `ResearchContextService`: current Starter/template context, bounded retrieval, approved genuine findings, simulation exclusion, Writer exclusions, researcher/session checks and revision hashes.
- `SectionAiDraftService`: scoped section generation, content planning, decision governance, request-local evidence markers, preview/explicit acceptance, citation resolution, optimistic concurrency, structured content, recovery and output-limit continuation.
- `AcademicContentPlanner`, `AcademicQualityAnalyzer`, `AcademicCompletenessAnalyzer`, `ContinuationMergeEngine`: purpose-aware guidance, artefact/repetition checks, deterministic completeness and overlap handling.
- `FileDraftGenerationCheckpointStore`: atomic researcher/workspace-scoped private recovery files. Existing provider adapters and usage accounting remain authoritative.

## Confirmed source paths requiring correction and regression reproduction

| ID | Observed source cause | Planned correction |
|---|---|---|
| B3-GEN-01 | Automatic continuation clamps configured zero to one; cumulative continuation count has no current-operation distinction | Honor zero; report operation and historical attempts separately; bounded no-progress stopping |
| B3-GEN-02 | Continuation calls `BuildSectionPrompts` with its default software classification and discards the context-bearing user prompt | Rebuild current disciplinary/evidence context and use it in continuation |
| B3-GEN-03 | Continuation does not validate preview/request scope or current document version before a provider call | Validate scope and concurrency before transmission; preserve the existing draft on rejection |
| B3-GEN-04 | Recovery substitutes current section version for the captured version and resets usage/history | Retain original version, accounting and request metadata; prevent silent overwriting of intervening edits |
| B3-GEN-05 | Checkpoint failure is swallowed; failure continuations lose usage/status/progress visibility | Expose persistence failure; preserve partial content and accounted attempts; explicit safe retry |
| B3-CTX-01 | First academic passage can exceed budget unconditionally; oversized core context has no fail-closed provider boundary | Respect configured limits, disclose omissions and block oversized core transmission |
| B3-UI-01 | Assistant loaders and send results can update current UI after asynchronous workspace/profile changes; context-change handler assumes an Application dispatcher | Clear scoped state, cancel work and reject late results in both application and headless command paths |
| B3-WRITE-01 | Selected-text revision exists in the service and a dedicated UI action; normal apply omits its target and the preview does not retain its original selection | Retain captured selection in preview and forward it on explicit acceptance; preserve surrounding manuscript and citations |
| B3-WRITE-02 | Natural-writing guidance exists but does not cover the full reviewed coherence/preservation contract; historical quality findings are not measured scores | Extend shared policies and deterministic review, retain reviewable warnings and prepare honest qualitative evaluation |

Six unchanged-production reproductions failed as expected: zero auto limit, lost continuation context, mismatched preview scope, recovery version/usage loss, failed-continuation usage loss and discarded partial provider output. The first lifecycle correction run passed 43 cases; the expanded Batch 3 selection passed 29 (26 application, 3 desktop). Final receipts and any later review corrections are recorded in the completion report. Historical ACAD observations remain improvement targets rather than universal reproducible output defects. No prompt policy can guarantee a 9/10 writing score.
