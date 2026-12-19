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
- **Persistence:** SQLite, Entity Framework Core 10 (13 Desktop migrations; 6 Cloud migrations), PostgreSQL-ready cloud schema
- **Documents & Security:** DocumentFormat.OpenXml, PdfPig, Otp.NET, QRCoder, Windows DPAPI, ECDSA P-256 PoP
- **Cloud Reference Backend:** ASP.NET Core Web API (.NET 10), OpenAI .NET SDK, Paystack REST API + HMAC-SHA512 webhooks
- **Local Dev Identity:** Keycloak 26.1.0 (Docker Compose) + custom Java 21 passwordless Phone/Cloud-TOTP SPI & branded theme
- **Testing:** xUnit (185 automated tests across Desktop and Cloud suites)

---

## Clean Architecture

```text
SkiliteScholar.sln
├── SkiliteScholar.Domain                # Pure desktop domain entities & enums (no WPF/EF dependencies)
├── SkiliteScholar.Application           # Use cases, service contracts, feature-access policy, DTOs
├── SkiliteScholar.Infrastructure        # EF Core SQLite, DPAPI store, AI adapters, RAG, cloud clients
├── SkiliteScholar.Desktop               # WPF shell, views, ViewModels, themes, DI host
├── SkiliteScholar.Tests                 # 154 automated Desktop unit & integration tests
├── SkiliteScholar.Cloud.Domain          # Cloud identity, billing, credit ledger, storage entities
├── SkiliteScholar.Cloud.Application     # Cloud gateway, Paystack, phone/TOTP, sync contracts
├── SkiliteScholar.Cloud.Infrastructure  # Cloud EF Core, Paystack gateway, credit ledger, S3/local storage
├── SkiliteScholar.Cloud.Api             # ASP.NET Core Web API (v1 endpoints, JWT/Device auth, webhooks)
├── SkiliteScholar.Cloud.Tests           # 31 automated Cloud unit & HTTP integration tests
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

### 3. Run Optional Local Cloud Backend & Paystack Test Mode

Configure your personal Paystack **test** secret key using `.NET User Secrets` (never commit secrets to Git):

```powershell
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "Paystack:SecretKey" "<YOUR_PAYSTACK_TEST_SECRET_KEY>"
dotnet user-secrets --project SkiliteScholar.Cloud.Api set "Paystack:UseMockGateway" "false"
```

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

All 206 automated tests (`175` Desktop + `31` Cloud) run offline using in-memory/isolated SQLite databases, fake AI providers, and mock Paystack gateways.

---

## Current Implementation Status

- **Completed:** Phases 1 through 7C:
  - Passwordless TOTP authentication, Guest Mode, Starter Default, Centralized Feature Authorization, and ECDSA P-256 Device Proof-of-Possession.
  - Researcher-owned workspaces, Research Starter, Dynamic PDF/DOCX Template Engine, Academic Source & Project Evidence Libraries, Local SQLite RAG, Research Context Engine, Multi-Provider AI Registry, Monthly/Annual Subscriptions & 12-Month Credit Scheduling, Cloud Workspace Sync & Backups.
  - **Phase 7A — Native WPF Research Writer:** Template-driven hierarchical manuscript outline, Word-like rich-text editor (`FlowDocument` + safe XAML-free versioned JSON v1 persistence), independent Light Paper / Follow Theme toggle, debounced autosave + crash recovery snapshots, non-destructive template sync with archive confirmation, validated local image & table insertion, and Saved AI Draft insertion with citation provenance preservation.
  - **Phase 7B Final — Unified Reference Library, Citation Engine & Advanced AI Draft Assistant:**
    - Canonical workspace-scoped Reference Library backed directly by `AcademicSource` with 13 reference types, BibTeX/RIS/EndNote/JSON import preview & commit, BibTeX/RIS export, Crossref/OpenAlex metadata enrichment preview, duplicate detection & lossless merge, and cited-reference deletion protection.
    - Deterministic offline Citation Formatting Engine supporting **IEEE**, **APA 7th Edition**, **Harvard (Cite Them Right UK variant)**, and **Vancouver**, with dynamic first-occurrence numbering across assembled document order, same-author-same-year (`a`/`b`) disambiguation, structured `DocumentCitationAnchor` persistence, and automatic bibliography & diagnostics.
    - Integrated Research Writer AI Draft Assistant with 13 section actions, 7 Natural Academic Writing styles, searchable multi-select Selected Sources checklist, Selected-Text targeted editing with stale-selection detection, 6 functioning Academic Quick Commands (`/cite`, `/table`, `/matrix`, `/summary`, `/objectives`, `/requirements`), pre-transmission evidence preview, credit-safe preview acceptance (0 extra credits), automatic AI citation-to-anchor conversion, and nested subsection generation.
  - **Phase 7C — Live Inline Citations, Document Version History, Manuscript Review & Research Traceability:**
    - Live in-place inline citation re-rendering inside `FlowDocument` & structured JSON (`StructuredInlineRun.CitationAnchorId`) when citation style, numbering, section order, or reference metadata changes.
    - Persistent Section & Full-Document Version History (`ResearchDocumentVersion`) with named protected checkpoints, line-level diff comparison, automatic pre-restore backups, historical citation integrity validation, and retention pruning that never deletes protected checkpoints.
    - Centralized Manuscript Review & Academic Consistency Engine (deterministic offline checks at 0 AI credits + optional non-destructive AI recommendations, outdated-finding detection, resolve/dismiss lifecycle).
    - Project-scoped Research Traceability Matrix (linking Objectives, Questions, Sections, References, Evidence, Requirements, Findings, and Phase 8 Diagram extension points) and real persisted Research Progress Dashboard in Workspace Overview.
- **Next Planned Milestones:**
  - **Phase 8+:** Diagram Studio (Mermaid.js architecture/UML/ERD/flowcharts + `/diagram` quick commands), Literature Review Matrix, Automatic Figure/Table Numbering, and DOCX/PDF Manuscript Export.
  - **Deferred Until After Examinations:** Server-side Administration & Commercial Policy Management Portal (Phase 6G) and full commercialization migration to the shared Java backend (see [docs/FUTURE_JAVA_INTEGRATION.md](docs/FUTURE_JAVA_INTEGRATION.md)).
