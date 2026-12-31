# Batch 4 audit and baseline

Implementation is authorised while all 30 Batch 1–3 practical acceptance scenarios remain Pending. Commercial acceptance remains Pending. Final verification and remaining acceptance are recorded in CompletionReport.md.

## Repository

Root: `D:\SkiliteScholarDesktop`. Branch: `checkpoint/desktop-research-workflows-20261229`. Origin: `https://github.com/jayapps1/SKILITE-SCHOLAR-DESKTOP-EDITION.git`. Connected GitHub metadata confirms public visibility and default branch `main`.

Initial HEAD and independently read remote development hash: `ce735ec7251ee7fe4913998357b4e3d0a6e2c2b5`. Main local/remote: `12c15a4d364251e6bfea697b48e0c270c8dc9d37`. Fetch completed; divergence 0/0; initial working tree clean, no outgoing commits. Java was not accessed. No AGENTS.md was found in the repository or its drive parent.

## Fresh verification

Release `dotnet build SkiliteScholar.sln -c Release --no-restore` passed: zero warnings/errors. Infrastructure design-time EF check reported no pending model changes. Raw receipts remain ignored under `TestOutputs/Batch4`. First complete unfiltered sandbox baseline: 992 cases, 984 passed, eight failed, zero skipped. The failures were three DPAPI user-profile errors, four loopback HttpListener errors and the existing preflight timing assertion (5409 ms). This receipt is retained as failed. The unchanged unfiltered rerun under the approved normal Windows profile passed all 992 cases (867 application, 91 desktop, 34 cloud), zero failed/skipped. This baseline completed before production edits. The documentation-only pre-implementation checkpoint 3743ae9708d857d554494c2985efdec3e0646907 was pushed and its actual remote hash read back.

## Source observations requiring corrective verification

| Area | Actual source observation | Implication |
|---|---|---|
| SVG import | `VisualAttachmentService.InspectImageHeader` checks a regex against only the first 16,384 bytes | Active content later in a file and external resources can evade validation |
| Attachment trust | Save/insert check the DTO workspace ID but trust its file path, hash and metadata | Must validate managed storage and actual content at service boundaries |
| Evidence library | Visual lookup checks `Evidence/Visuals` and `Evidence`, but project evidence uses `Evidence/{evidenceId}` | Existing imported images can appear unavailable |
| Classification | Visual mapping falls back to SystemArchitecture, including ConceptualFramework | General research visuals can be mislabelled |
| Preview | Zoom commands change a number; Image has no zoom binding and a fixed maximum height | Controls do not actually magnify the visual |
| Revision preservation | Studio save and restore automatically sync all linked figures | Approved manuscript occurrences can change without separate review |
| Figure list | BuildListOfFigures resolves current artifact image paths even for older synced revisions | Export consumers can receive the latest image rather than the approved occurrence |
| Destination | Studio initializes destination to the first document section | Unrelated section can be silently selected |
| Async scope | Studio loads and generation apply results without captured session/workspace guards | Late private results can repopulate another workspace |
| Consent | Studio initializes external transmission consent to true | Consent must require a current explicit choice |

## Reuse boundaries

Keep DiagramArtifact/DiagramRevision/DocumentFigureAnchor, ProjectEvidence, VisualAttachmentService, DocumentFigureService, native rendering, ResearchContextService and Writer multimodal generation. Existing Writer supports multiple staged images and deterministic approved figure insertion. Existing source parser is a supported subset, not evidence of universal Mermaid/PlantUML compatibility. Native Draw.io source rendering and PDF page rasterization must not be advertised without actual implementation.

The isolated acceptance launcher was inspected: it passes `--data-root` into a separate ignored InteractiveData directory. It has not been run. No real manuscripts, diagrams, private databases, provider prompts or credentials were opened.
