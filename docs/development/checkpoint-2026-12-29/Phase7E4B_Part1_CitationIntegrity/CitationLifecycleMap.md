> Archived development report. Source: `TestOutputs/Phase7E4B_Part1_CitationIntegrity/CitationLifecycleMap.md`. Machine-specific paths are redacted. Referenced raw logs, databases, exports and images remain local and are intentionally excluded from Git. Historical results are not the new checkpoint verification.

# Citation lifecycle and authority

The authoritative publication is `AcademicSource.Id`. `WorkspaceId` links to `Workspace.OwnerResearcherId`; bibliography positions and displayed citation numbers never identify a publication.

```mermaid
flowchart TD
  PDF[Uploaded source and immutable attachment] --> Extract[BibliographicMetadataExtractor]
  Import[BibTeX / RIS / EndNote] --> Parser[ReferenceMetadataParser]
  Registry[Crossref / DataCite / OpenAlex / publisher evidence] --> Finder[ScholarlyCitationFinderService]
  Extract --> Review[Field comparison and researcher approval]
  Parser --> Review
  Finder --> Review
  Review --> Reconcile[ReferenceReconciliationService]
  Reconcile --> Source[AcademicSource and AcademicAuthors]
  Reconcile --> History[ReferenceMetadataRevisions]
  Source --> Anchor[DocumentCitationAnchor.ReferenceId]
  Anchor --> Inventory[CurrentCitationInventory]
  Inventory --> Cite[DocumentCitationService]
  Source --> Compiler[AcademicDocumentCompiler]
  Cite --> Compiler
  Compiler --> Word[AcademicDocxExporter]
  Compiler --> PDFOut[AcademicPdfExporter]
  Source --> Interchange[UnifiedReferenceLibraryService BibTeX / RIS]
```

## Exact implementations and registrations

- Ingestion, managed copies, extraction/chunks, reprocessing: `Infrastructure/Sources/AcademicSourceService.cs` (`ImportFilesAsync`, `AttachOrReplaceDocumentAsync`, `ReprocessSourceAsync`, `ReExtractMetadataAsync`, `UpdateMetadataAsync`). Actual text extraction remains `DocumentTextExtractor.cs`; document/chunk/attachment entities remain `Domain/Sources/SourceDocumentModels.cs`.
- PDF/front-matter and DOI classification: `Infrastructure/Sources/BibliographicMetadataExtractor.cs`. Original extracted text and attachments remain separate from cleaned/proposed metadata. Reference-list DOIs are classified separately; ambiguous multiple front-matter candidates require review.
- Import/reimport: `Infrastructure/Sources/ReferenceMetadataParser.cs`. Library import delegates to this existing parser, then maps the accepted record onto an authorized `AcademicSource`.
- Public providers and HTTP retry/timeout/SSRF controls: `Infrastructure/Citations/ScholarlyMetadataEnrichmentService.cs`. Exact DOI lookup accepts the requested normalized DOI only. This task did not perform live scholarly lookups for its regression fixtures.
- Citation Finder: `Infrastructure/Citations/ScholarlyCitationFinderService.cs`, `Desktop/ViewModels/Pages/ReferencesCitationsViewModel.CitationFinder.cs`. Candidates and preview strings are prospective data; the researcher chooses fields before Apply.
- Apply and history/rollback: `ReferenceReconciliationService.cs` and `.History.cs`. Selected fields, authors, normalized identifiers, provenance, version and audit row are committed by one EF SaveChanges transaction. Proposal IDs support repeat submissions without duplicate revisions. Rollback creates a new revision and rejects fields changed since the selected revision.
- Canonical library: `UnifiedReferenceLibraryService.cs`; direct Source Library metadata editing uses the same source entity, records bibliographic history, and publishes metadata notifications. No additional reference database or citation engine was added.
- Refresh: `Application/Citations/ReferenceMetadataChanges.cs`; DI singleton in `Infrastructure/DependencyInjection.cs`. Writer, Reference Library, Source Library and Export Documents subscribe with workspace/identity checks. Source retrieval reads current metadata when constructing evidence; metadata corrections do not regenerate embeddings.
- Counts and grouping: `CurrentCitationInventory.cs`, `DocumentCitationService.cs`. Stored rows, visible group appearances, work appearances, unique visible IDs, disconnected links, legacy unknown visibility and version-snapshot link instances are distinct units. Saved-version instance counts are loaded explicitly; they do not imply intentional retirement of a disconnected row.
- Compile/export: compiler joins `ReferenceId` to current `WorkspaceReferenceDto` by ID. Each export recompiles current records. Compiled snapshots, generation evidence and already-exported files are historical data and are not rewritten.
- Context: `SemanticRetrievalService` loads source titles/authors/year/DOI alongside current chunks. Its query embedding cache is independent of reference metadata. `ResearchStarterContextService` caches research configuration, not a copied bibliography. Writing prompts consume the authorized retrieval evidence; accepted prose is not rewritten by metadata correction.
- Style authority: `CitationStyleCatalog`, `CitationFormattingEngine`, document citation style and compiler override resolution. All eight installed styles are covered by identity-preservation tests. Detailed external style-manual conformance is not established by those tests.

## Duplication and snapshots

Academic source summaries and workspace reference DTOs are projections of the same row. Citation anchors retain stable reference IDs. Citation labels in structured runs are presentation caches. Generated evidence snapshots, document version snapshots and compiled export snapshots preserve their historical context. The new revision-bound provider cache stores evidence, not a competing authoritative record; cached evidence is compared with the current publication before verification or export decisions.

Metadata revisions are distinct from attachment `SourceRevision` records. A duplicate merge transfers bibliographic history before deleting the secondary source, preserving origin/reference provenance. Original external DOCX/PDF files and attachment contents are not modified by approved metadata updates.

Disconnected-anchor review queries resolve retained rows against authoritative structured run IDs and represented group identities. Explicit Writer reconnection inserts the same original anchor at the caret, then uses the existing durable save path. Unknown legacy representation and missing-reference mappings are not guessed.
