# Skilite Scholar Desktop Edition

A standalone, offline-first Windows desktop AI research assistant built exclusively for **Software Development** academic projects using **.NET 10, C#, WPF, Clean Architecture, SQLite, and Entity Framework Core**.

---

## Main Features

- **Guest Mode & Starter Default:**
  - **Continue as Guest** for immediate offline manual research (workspaces, templates, source library, keyword search) with all AI operations restricted until registration.
  - **Free Starter Account** with passwordless local phone-number + Google Authenticator (TOTP) registration, 10 single-use recovery codes, transactional guest workspace transfer, and unlimited Personal & Local AI provider configuration.
- **Researcher-Owned Workspaces & Research Starter:**
  - Multi-researcher local data isolation, workspace CRUD/archive/restore, and a 6-step Research Starter capturing project context, objectives, research questions, and 9 dynamic custom field types.
- **Dynamic Research Template Engine:**
  - Built-in software development thesis template, manual template builder, and institutional **DOCX & PDF template importers** with heading/TOC detection and hierarchy editing.
- **Academic Source & Project Evidence Libraries + Local SQLite RAG:**
  - Distinct Academic Sources and Project Evidence libraries with local text extraction (PDF/DOCX), chunking, explicit researcher-authorized embedding generation, persistent SQLite vectors, and hybrid/semantic retrieval with evidence provenance.
- **Research Context Engine & AI Research Assistant:**
  - Three-panel workspace-scoped AI assistant combining Research Starter, active template section guidance, retrieved evidence passages, and validated provisional citations.
- **Dynamic Multi-Provider AI Registry:**
  - Real protocol adapters for **OpenAI**, **Google Gemini**, **Anthropic Claude**, **OpenAI-compatible providers** (DeepSeek, OpenRouter, Groq, Mistral, Custom), **Ollama (Local AI)**, and **Managed Skilite Cloud AI**.
  - Personal API keys are stored strictly per researcher using **Windows DPAPI** (never plaintext SQLite, logs, or caches).
- **Optional Skilite Cloud, Subscriptions & Paystack Billing:**
  - Streamlined existing-TOTP + **ECDSA P-256 Proof-of-Possession** device linking alongside branded passwordless Keycloak 26 OIDC (SMS OTP + Cloud Authenticator TOTP).
  - Server-managed **Starter**, **Companion** (GHS 45/mo or GHS 450/yr), and **Platinum** (GHS 120/mo or GHS 1,200/yr) plans, Ghana statutory tax quotes (NHIL, GETFund, VAT), Paystack-hosted checkout (test mode), append-only AI credit ledger with 12-month credit scheduling for annual subscribers, add-on credit packages, and cloud workspace sync/backups.
- **Professional Desktop UI:**
  - Light, Dark, and System themes, collapsible navigation sidebar, memory & disk caching with background cleanup, and responsive WPF layouts.

---

## Technology Stack

- **Desktop:** .NET 10 LTS, C#, WPF, XAML, CommunityToolkit.Mvvm, Microsoft.Extensions.Hosting, Serilog
- **Persistence:** SQLite, Entity Framework Core 10 (24 Desktop migrations; 6 Cloud migrations), PostgreSQL-ready cloud schema
- **Documents & Security:** DocumentFormat.OpenXml, PdfPig, Otp.NET, QRCoder, Windows DPAPI, ECDSA P-256 PoP
- **Cloud Reference Backend:** ASP.NET Core Web API (.NET 10), OpenAI .NET SDK, Paystack REST API + HMAC-SHA512 webhooks
- **Local Dev Identity:** Keycloak 26.1.0 (Docker Compose) + custom Java 21 passwordless Phone/Cloud-TOTP SPI & branded theme
- **Testing:** xUnit (244 automated tests across Desktop and Cloud suites)

---

## Clean Architecture

```text
SkiliteScholar.sln
├── SkiliteScholar.Domain                # Pure desktop domain entities & enums (no WPF/EF dependencies)
├── SkiliteScholar.Application           # Use cases, service contracts, feature-access policy, DTOs
├── SkiliteScholar.Infrastructure        # EF Core SQLite, DPAPI store, AI adapters, RAG, cloud clients
├── SkiliteScholar.Desktop               # WPF shell, views, ViewModels, themes, DI host
├── SkiliteScholar.Tests                 # 210 automated Desktop unit & integration tests
├── SkiliteScholar.Cloud.Domain          # Cloud identity, billing, credit ledger, storage entities
├── SkiliteScholar.Cloud.Application     # Cloud gateway, Paystack, phone/TOTP, sync contracts
├── SkiliteScholar.Cloud.Infrastructure  # Cloud EF Core, Paystack gateway, credit ledger, S3/local storage
├── SkiliteScholar.Cloud.Api             # ASP.NET Core Web API (v1 endpoints, JWT/Device auth, webhooks)
├── SkiliteScholar.Cloud.Tests           # 34 automated Cloud unit & HTTP integration tests
├── dev-oidc/                            # Isolated local Keycloak 26 Docker setup, Java SPI & branded theme
└── docs/                                # Architecture & integration guides (e.g. FUTURE_JAVA_INTEGRATION.md)
```

---

## Prerequisites

- **Windows 10 / 11** (required for WPF and Windows DPAPI credential protection)
- **.NET 10 SDK** (`10.0.x`)
- **Optional (for local Cloud OIDC testing):** Docker Desktop
- **Optional (only if rebuilding the Keycloak Java SPI):** JDK 21 and Apache Maven 3.9+

---

## Setup & Startup Commands

### 1. Restore & Build

```powershell
dotnet restore SkiliteScholar.sln
dotnet build SkiliteScholar.sln
```

### 2. Run the Desktop Application (Offline / Starter / Guest Mode)

```powershell
dotnet run --project SkiliteScholar.Desktop
```

The desktop SQLite database (`%LOCALAPPDATA%\SkiliteScholar\Database\skilite_scholar.db`) and cache directories are created and migrated automatically on startup.

### 3. Run Optional Local Cloud Backend, Managed Multi-Provider AI & Paystack Test Mode

Configure your Paystack **test** secret key and optional operator-owned Managed AI upstream keys using `.NET User Secrets` (never commit secrets to Git or embed them in the desktop client):

```powershell
# Paystack test mode (preserved across provider updates)
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "Paystack:SecretKey" "<YOUR_PAYSTACK_TEST_SECRET_KEY>"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "Paystack:UseMockGateway" "false"

# Managed multi-provider upstream routing (set only the providers you want enabled)
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:UpstreamProvider" "Multi"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:OpenAiApiKey" "<YOUR_MANAGED_OPENAI_KEY>"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:DeepSeekApiKey" "<YOUR_MANAGED_DEEPSEEK_KEY>"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:GeminiApiKey" "<YOUR_MANAGED_GEMINI_KEY>"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:AnthropicApiKey" "<YOUR_MANAGED_ANTHROPIC_KEY>"

# Optional: configure task-specific managed research agents per plan tier
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:AllowedGenerationModels:0" "deepseek-chat"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:AllowedGenerationModels:1" "gpt-4o-mini"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:AllowedGenerationModels:2" "gpt-4.1-mini"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:AllowedGenerationModels:3" "claude-sonnet-4-5"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:TaskRoutes:LiteratureReview:Provider" "DeepSeek"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:TaskRoutes:LiteratureReview:CompanionModelId" "deepseek-chat"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:TaskRoutes:LiteratureReview:PlatinumModelId" "claude-sonnet-4-5"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:TaskRoutes:DiagramDesign:Provider" "OpenAI"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:TaskRoutes:DiagramDesign:CompanionModelId" "gpt-4o-mini"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "CloudGateway:TaskRoutes:DiagramDesign:PlatinumModelId" "gpt-4.1-mini"
```

In production, supply the same keys via protected environment variables (`CloudGateway__OpenAiApiKey`, `CloudGateway__DeepSeekApiKey`, `CloudGateway__GeminiApiKey`, `CloudGateway__AnthropicApiKey`) or a secret manager (Azure Key Vault / AWS Secrets Manager). Production automatically prevents accidental `Fake` upstream responses.

Start the local Cloud API:

```powershell
$env:ASPNETCORE_ENVIRONMENT = "Development"
dotnet run --project SkiliteScholar.Cloud.Api --urls http://0.0.0.0:5280
```

### 4. Optional: Start Local Keycloak OIDC Identity Provider

```powershell
# Only needed if rebuilding the SPI JAR from source:
mvn -f dev-oidc/keycloak-phone-auth/pom.xml clean package -DskipTests

# Start Keycloak 26 on http://localhost:8085 (realm: skilite-dev):
docker compose -f dev-oidc/docker-compose.yml up -d
```

---

## Database Initialization

- **Desktop Database:** Automatically initialized and migrated at startup by `DatabaseInitializer` using EF Core migrations in `SkiliteScholar.Infrastructure/Persistence/Migrations`.
- **Cloud Database:** Automatically initialized at startup in `SkiliteScholar.Cloud.Api/Program.cs` (SQLite in `Development`; configure `CloudDatabase:Provider = Postgres` and a protected connection string for production).

---

## Running Automated Tests

```powershell
dotnet test SkiliteScholar.sln --verbosity minimal
```

Automated tests use in-memory or isolated SQLite databases, deterministic fake AI providers/adapters, and mock Paystack gateways. Real Windows DPAPI credential tests require the normal Windows user profile. For current verification status, Release commands and retained-case verification, see the [Batch 2 report](docs/development/batch-2/CompletionReport.md); the [Batch 1 report](docs/development/batch-1/CompletionReport.md) preserves its original checkpoint.

The research workflow is Import Questionnaire → Analyse Questionnaire → Review Findings → Use in Research. Analysis saves complete results automatically; findings require researcher review before empirical writing use. See the [research rules and architecture map](docs/development/batch-1/ResearchRulesAndCoverage.md) and [isolated manual acceptance guide](docs/development/batch-1/ManualAcceptance.md). Interactive acceptance remains pending.

Batch 2 adds discipline selection and context, optional limited-permission Google resource selection, accurate read/write capability descriptions, initialization-safe cleanup and correct explicit Concise preference persistence. See the [researcher workflow](docs/development/batch-2/ResearcherWorkflow.md) and [consolidated acceptance register](docs/development/batch-2/ConsolidatedAcceptance.csv). Batch 1 manual acceptance was deferred by the researcher; all unexecuted practical checks remain Pending. No commercial release acceptance is claimed.

---

## Current Implementation Status

- **Completed:** Phases 1 through 10A:
  - Passwordless TOTP authentication, Guest Mode, Starter Default, Centralized Feature Authorization, and ECDSA P-256 Device Proof-of-Possession.
  - Researcher-owned workspaces, Research Starter, Dynamic PDF/DOCX Template Engine, Academic Source & Project Evidence Libraries, Local SQLite RAG, Research Context Engine, Multi-Provider AI Registry, Monthly/Annual Subscriptions & 12-Month Credit Scheduling, Cloud Workspace Sync & Backups.
  - **Phase 7A–7C — Native WPF Research Writer, Unified Reference Library, Citation Engine, Version History & Manuscript Review:**
    - Template-driven manuscript outline, Word-like `FlowDocument` editor with XAML-free JSON v1 persistence, live inline citation re-rendering (IEEE, APA 7th, Harvard UK, Vancouver), Add Reference multi-flow (PDF/DOCX/TXT paper upload synced directly with Sources & Evidence, BibTeX/RIS/EndNote/JSON import, Crossref/OpenAlex lookup, manual entry), Section/Document Version History & diff restore, deterministic offline + optional AI Manuscript Review, Research Traceability Matrix, and real persisted Workspace Overview progress metrics.
  - **Phase 8 Final — Intelligent Diagram Studio & Research Writer Figure Integration:**
    - Offline deterministic native vector rendering engine (`NativeDiagramRenderingEngine` + `DiagramPngRasterizer`, `SkiliteVectorEngine-2.0`) producing sanitized SVG and full text-bearing PNG rasters (node labels, UML attributes/methods, sequence lifelines/messages, chart axes/values/legends) across 23 UML, Software Engineering, Academic Research, and Data Chart types with zero CDN dependencies.
    - Three-panel collapsible Diagram Studio with starter templates, supported Mermaid subset/native DSL editing, revision history & restore, AI diagram generation & refinement, SVG/PNG/JSON export, and 10 diagram quick commands (`/diagram`, `/flowchart`, `/architecture`, `/uml`, `/erd`, `/chart`, `/usecase`, `/sequence`, `/activity`, `/dfd`).
    - Approved direct report insertion (`DocumentFigureAnchor`), dynamic Continuous & Chapter-Based Figure numbering (`Figure 1` / `Figure 3.1`), automatic List of Figures, explicit synchronization of pinned visual revisions, and Manuscript Review integrity checks for missing captions, broken artifacts, and outdated diagram revisions. Saving a source diagram does not automatically replace an approved manuscript image.
  - **Phase 8A — Literature Review Matrix, Comparative Analysis, Evidence-Grounded Synthesis & Dynamic Academic Tables:**
    - Workspace-scoped `LiteratureMatrix` & `LiteratureMatrixRow` persistence (`ILiteratureMatrixService`, EF Core migration #18) supporting both **Literature Review Matrix** (15 standard columns) and **Comparative Analysis of Existing Systems** (14 technical criteria) plus dynamic user-defined columns (add, rename, reorder, remove).
    - Canonical `AcademicSource` population distinguishing full-text extracted papers from metadata-only entries, offline manual editing for Guest & Registered users, evidence-grounded AI extraction with `"Not Found"` honesty and passage/page provenance, categorized Research Gaps (`ResearchGapRecord`), objective-based literature coverage, 10-mode AI literature synthesis, and CSV / OpenXML `.xlsx` / JSON export.
    - Dynamic academic table management (`IDocumentTableService`, `DocumentTableAnchor`) with Continuous (`Table 1`) & Chapter-Based (`Table 2.1`) numbering, dynamic **List of Tables**, linked-matrix update synchronization, 5 literature quick commands (`/literature`, `/compare`, `/relatedworks`, `/researchgap`, `/synthesis`), and Manuscript Review integrity checks for missing table captions, broken/outdated linked tables, unreviewed matrix findings, and unresolved research gaps.
  - **Phase 9A & 9B — Academic Document Compilation, Professional Formatting & DOCX/PDF Export:**
    - Centralized, deterministic, offline (0 AI credits) `AcademicDocumentCompiler` producing immutable `CompiledDocumentSnapshot` artifacts with two-pass pagination shared by both the Desktop Document Preview and PDF Export.
    - Persistent workspace-scoped Academic Cover Page Designer & Institutional Formatting Presets (`DocumentExportProfile`, EF Core migration #19) supporting A4/Letter/Legal, Portrait/Landscape, custom margins, typography, hidden cover page numbers, Roman preliminary numbering (`i`, `ii`, ...), and Arabic main numbering (`1`, `2`, ...).
    - Flexible export scopes (Individual Section, Individual Chapter, Selected Chapters, Complete Project) with explicit partial-export citation numbering policies (Preserve Complete Document Numbering vs Renumber Within Selection) and integrated pre-export Manuscript Review validation distinguishing blocking technical errors from academic warnings.
    - Native editable Microsoft Word `.docx` exporter (`AcademicDocxExporter` via `DocumentFormat.OpenXml 3.5.1` — real heading styles, updatable TOC Word fields, repeated-header native tables, embedded PNG figures, Roman/Arabic Word section breaks) and commercial-safe native PDF 1.4 exporter (`AcademicPdfExporter` — selectable text, FlateDecode embedded RGB diagram images, vector tables, clickable TOC `/GoTo` links, `/Outlines` bookmarks, and optional DRAFT watermarks), with atomic temp-file finalization, native Print dialog, and persistent `DocumentExportHistoryRecord` tracking.
  - **Phase 10A — Application-Wide Stabilization, Offline Help & About, Security & Installer Readiness Audit:**
    - Resolved XAML converter resource key mismatches across `LiteratureMatrixView`, `ExportDocumentsView`, and `HelpAboutView` (guarded by automated XAML audit regression test).
    - Marked all 15 primary navigation modules `IsAvailable = true` in `NavigationCatalog`, wired live persisted `DocumentCount`, `DiagramCount`, and recent export entries into `DashboardService`, and completed offline `Help & About` guidance.
    - Verified zero hardcoded secrets, zero WebView2/GDI+/Office runtime dependencies, and 100% permissive commercial-safe NuGet licenses (see [docs/INSTALLER_READINESS_AND_AUDIT.md](docs/INSTALLER_READINESS_AND_AUDIT.md)).
    - **Bibliographic Identity, Metadata Reconciliation & Safe Duplicate Merge (Java-Parity Upgrade, EF Core Migration #20):**
      - `BibliographicMetadataExtractor` extracts multi-line academic titles, multiple authors, publication years from front matter (never PDF `CreationDate`), and section-classified DOI candidates (front matter vs References/Bibliography), rejecting contaminated OS/app author names (`Windows`, `Microsoft Word`, `Administrator`, printer names).
      - `BibliographicIdentityAndQualityService` & `ReferenceReconciliationService` enforce provenance-ranked metadata protection, `RejectedDoisJson` persistence, concurrency-guarded metadata review proposals, and bidirectional reconciliation (Metadata-first paper attachment & Paper-first citation import).
      - `UnifiedReferenceLibraryService.MergeReferencesAsync` performs transactional safe merging with physical paper relocation (`Sources\{PrimaryId:D}\`), revision-number conflict resolution, and complete reassignment across citations, RAG chunks/embeddings, Literature Matrix rows, figures, and tables.
    - **Authoritative Multi-Provider AI Routing, Configurable Task-Specific Research Agents, Managed Multi-Provider Cloud AI & Assistant UI Redesign:**
      - Unified `AiExecutionService`, `ResearchContextEngine`, `ResearchConversationAndGenerationService`, `SemanticRetrievalService`, and `EmbeddingIndexService` onto the single dynamic `IAiModelRoutingService` + `IAiProviderProfileService` + `IAiProviderFactory` pipeline, eliminating hardcoded OpenAI dependencies so DeepSeek, Gemini, Anthropic, OpenRouter, Ollama, and Skilite Cloud execute through the exact same adapters used for connection testing.
      - Connected specialized research agents (`AiTaskRole`: Research Assistant, Academic Writing, Writing Improvement, Literature Review, Research Methodology, Diagram Design, Technical Documentation, Manuscript Review, and RAG Embeddings) across both personal Starter configurations and server-managed `CloudGateway:TaskRoutes` (`GET /api/v1/ai/task-routes`) with `ManagedDeepSeekUpstreamProvider`, explicit multi-provider routing, and a Production fake-upstream guard.
      - Redesigned `AiAssistantView` with a collapsible searchable conversation sidebar, top Provider/Model/Mode/Credits selector bar, dedicated WPF `Grid` row permanently pinned bottom composer (`Ctrl+Enter`), auto-collapsing suggested prompts, and a collapsible/resizable (`GridSplitter`) right Context Panel using user-friendly display names.
    - **Explicit Document Types, Template-Driven Research & Workspace Deletion Correction (EF Core Migration #21):**
      - Added `ResearchDocumentType` (`ProjectProposal`, `ResearchProposal`, `FinalYearProjectReport`, `ResearchReport`, `Thesis`, `Dissertation`, `CourseworkReport`, `TechnicalReport`, `CustomDocument`) persisted on `Workspace` via additive migration #21 (`AddWorkspaceDocumentType`), preserving existing workspaces as `FinalYearProjectReport`.
      - Extended `BuiltInSoftwareTemplateFactory` and `ResearchTemplateService` with editable document-type-specific built-in templates (proposals with work plan/budget/planned methodology; reports/theses/dissertations/coursework/technical/custom variants without imposing a universal 5-chapter layout), and upgraded `WorkspacesView` with a guided 5-section creation workflow supporting Built-In, Institutional PDF/DOCX Upload, and Manual templates offline.
      - Integrated `ResearchDocumentType` into `ResearchContextEngine`, `ResearchPromptBuilder`, `ResearchContextService`, and `SectionAiDraftService` to differentiate planned proposals from completed evidence-based reports and prevent fabricated implementation or evaluation results.
      - Fixed permanent workspace deletion (`WorkspaceService`, `AuthenticationService`, `TotpService`, `WorkspacesViewModel`, `WorkspacesView`): centered modal deletion dialog with Archive/Backup alternatives, explicit warning that preserving disk files alone is not a complete restorable backup, TOTP pre-validation without burning lockout attempts, distinct expired/replayed/invalid diagnostics, Guest workspace deletion via explicit `DELETE` confirmation, transactional cleanup of `WorkspaceSyncMappings` / `LocalSyncedItemStates` / `AiModelAssignments` without touching remote cloud backups, and `EnumDisplayConverter` replacing raw PascalCase enum labels in `ResearchWriterView`.
      - Refined `ReferencesCitationsView` as a clean metadata & citation workspace (Sources & Evidence is the single paper-upload module), replaced duplicate-creating BibTeX/RIS/EndNote import with selected-reference metadata updates + multi-entry picker + side-by-side field review, exposed `OriginalFileName` on source & reference cards/inspectors, added EndNote Tagged (`.enw`) parsing, and updated `Open Original Paper` to launch the actual PDF/DOCX file directly.
- **Batch 3 academic writing:** Shared academic policy and review warnings, current bounded manuscript context, scoped conversational follow-ups, citation-safe selected revision, bounded continuation and interruption recovery are documented in the [researcher workflow](docs/development/batch-3/ResearcherWorkflow.md) and [architecture notes](docs/development/batch-3/WritingArchitecture.md). Interactive/provider and qualitative acceptance remain pending in the [consolidated register](docs/development/batch-3/ConsolidatedAcceptance.csv).
- **Batch 4 visual research:** Studio exposes upload, AI generation and manual creation, preserved originals and reviewable section associations. Writer uses verified attachments, capability-aware image transmission, approved figure locations and stable references. Inserted revisions remain pinned until explicit synchronization. See the [workflow](docs/development/batch-4/ResearcherWorkflow.md), [architecture and WebView2 deployment](docs/development/batch-4/VisualArchitecture.md) and [format support](docs/development/batch-4/SupportedFormats.md). Draw.io/PlantUML/PDF originals use supplied exported images; Mermaid supports the existing native subset. All [43 practical acceptance scenarios](docs/development/batch-4/ManualAcceptance.md) remain pending.
- **Next Planned Milestones:**
  - **Phase 10B:** Self-Contained Windows Executable Publication, Installer Packaging & Release Verification.
  - **Deferred Until After Examinations:** Server-side Administration & Commercial Policy Management Portal (Phase 6G) and full commercialization migration to the shared Java backend (see [docs/FUTURE_JAVA_INTEGRATION.md](docs/FUTURE_JAVA_INTEGRATION.md)).
