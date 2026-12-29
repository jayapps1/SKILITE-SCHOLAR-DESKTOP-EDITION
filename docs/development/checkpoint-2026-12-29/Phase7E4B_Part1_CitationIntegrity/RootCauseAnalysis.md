> Archived development report. Source: `TestOutputs/Phase7E4B_Part1_CitationIntegrity/RootCauseAnalysis.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Confirmed defects and limits of the evidence

## Confirmed in source and isolated behavior

1. Apply Selected Changes wrote `AcademicSource` directly but bypassed the reference library cache invalidation path. It recorded no bibliographic audit revision. Added atomic source/history writes and local metadata notifications.
2. `MarkAsResearcherConfirmed` previously bypassed protected-field checks. Explicit replacement approval is now required even when the approved result is to be marked confirmed.
3. Re-extraction with `preserveManualOverrides=false`, and suspicious title/author cleanup branches, could replace individually confirmed fields. Explicit field confirmation now remains protected in those branches.
4. Metadata review lacked proposal-ID idempotency and traceable rollback. Added operation IDs, payload matching, optimistic version rejection and revision-aware rollback.
5. A database commit followed by a failed record reload could appear to be an unsuccessful correction. Added an explicit saved-but-refresh-pending exception/state, and separate feedback in correction views.
6. IEEE bibliography text contains bare DOI tokens. The DOCX hyperlink renderer recognized full URLs only, so actual IEEE DOI relationships were absent. Actual package assertions exposed this defect. The renderer now links bare DOI text to its own DOI URL without changing citation-style text.
7. DOI extraction stopped at closing parentheses, truncating legitimate identifier punctuation. Balanced delimiters are retained and raw extracted tokens remain available. Multiple front-matter DOI candidates are no longer automatically selected.
8. Crossref `article-number` was assigned to `PageRange` when pages were absent. A separate nullable article-number field now travels through review, storage, formatting and interchange. Printed pages are never inferred from DOI suffixes.
9. Authoritative metadata changes could leave inactive/open view projections and generated bibliography metadata stale. Added targeted updates with stale revision rejection, preservation of pending editor buffers, and invalidation of a stale paginated preview.
10. Newly introduced bibliographic audit rows would have cascaded away during an existing duplicate merge. Merge now transfers those rows and retains original-reference/revision provenance.

## Not established about the original practical report

The original researcher database, V2 document and source attachments were not opened or changed. The first historical divergence for Taju/Masalha is therefore unconfirmed. Plausible causes include a previously incorrect stored DOI, an earlier candidate application, or a stale view/copy; none is labeled the confirmed historical cause. The existing compiler resolves sources by stable IDs; no index-based DOI swapping was established in that path.

The supplied printed page range 221-232 and the DOI suffix 642-653 remain independent fixture values. The isolated regression proves preservation of this rule; it does not prove that the original stored records were repaired. The Ohanu title correction uses the supplied full title as approved fixture evidence and never reconstructs missing publication facts from a DOI.

## Independent metadata principles

Crossref distinguishes page numbers from article/e-location identifiers and warns against non-title content inside titles: [Crossref bibliographic metadata guidance](https://www.crossref.org/documentation/principles-practices/best-practices/bibliographic/). The implementation keeps those values distinct. BibTeX uses an `eid` field for the supported article-number roundtrip. RIS uses the application's documented C7 article-number convention; interoperability with each external reference manager still requires acceptance.
