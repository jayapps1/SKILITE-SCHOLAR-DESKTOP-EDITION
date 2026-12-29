> Archived development report. Source: `TestOutputs/Phase7E4B1E_PartA_ResearchAlignment/RootCauseAnalysis.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Confirmed gaps and changes

| Confirmed starting gap | Extension |
| --- | --- |
| Wording-overlap mapping cannot connect some related constructs. | Explainable local construct vocabulary adds challenges/discrepancies and usability/ease cues alongside wording overlap; optional approved AI can propose structured recommendations. Neither is a validated probability or automatic approval. |
| Starter had no durable suggestion/instrument review collection. | Add revision-aware proposal entries, editable instrument payloads and explicit per-entry decisions. |
| Questionnaire-first planning lacked grouped academic recommendations. | Read every active authorized instrument's structure, exclude non-research/PII fields and group supported constructs rather than produce one academic question per item. Label recommendations retrospective/exploratory when collection has begun. |
| Evidence plans could be confused with achieved objectives. | Distinct evidence/instrument proposals and explicit planning-only Writer labels; no completion state is inferred from approval. Technical objectives receive artefact/verification recommendations instead of forced survey evidence. |
| Starter edits did not consistently flag planning dependencies. | Transactional prior-plan snapshots, impact fingerprints, affected mapping review and existing revision-driven stale findings. |
| Generated component IDs could be untrusted. | Validate authorized identities and endpoint types before saving provider output; never obey instructions embedded in research text. |
| Repeated planning requests could create duplicate proposals/calls. | Workspace generation gate, stable decision keys and durable successful-generation receipts. Rejected/manual decisions survive recommendation reruns. Failed/invalid/cancelled requests do not commit proposals. |

These are architecture findings from the inspected code, not a retrospective diagnosis of original researcher projects. The cache-startup and ExplanationDepth defects remain in the separate defect register and are outside this implementation.

Implementation regressions identified and corrected during this continuation:

- Approved plans initially reached the readable preview but not the separate prompt builder. The actual prompt assertion failed; the builder and context revision hash were corrected and the assertion retained.
- Approved finding titles can carry favourable outcome information despite containing no raw response rows. Optional planning payloads now exclude finding components entirely, as well as owner/session IDs. A canonical-finding sentinel fixture verifies this at the provider boundary.
- The stale-proposal approval guard also prevented rejecting an outdated/orphaned suggestion. Rejection now requires current workspace ownership, preview fingerprint and entry version, while retaining historical endpoints without applying them. Approval still validates current endpoints and the recommendation revision.
- Generic assessment wording initially inherited an overly broad post-use rule. Baseline service assessment now remains distinct from usability/implemented-intervention evaluation. Unknown stage evidence prompts review; explicitly pre-use evidence cannot establish post-use evaluation. Business and stage-classification regressions retain both boundaries.
