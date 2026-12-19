# Phase 10A — Security, Licensing & Windows Installer Readiness Audit

**Application:** Skilite Scholar Desktop Edition  
**Baseline:** Phases 1–10A (`net10.0-windows`, 19 Desktop EF Core migrations, 6 Cloud migrations)  
**Purpose:** Prepare for Phase 10B Windows executable and installer publication without requiring end users to install Visual Studio Code, the .NET SDK, Docker, Keycloak, or PostgreSQL.

---

## 1. Windows Target & Self-Contained Publication Requirements

- **Primary Windows Target:** `win-x64` (Windows 10 version 1809+ and Windows 11 64-bit). Optional secondary target: `win-arm64`.
- **Runtime Strategy:** Publish as **self-contained** (`--self-contained true -r win-x64`) so end users do **not** need to pre-install the .NET 10 Desktop Runtime or .NET SDK.
- **Recommended Publish Command (for Phase 10B):**
  ```powershell
  dotnet publish SkiliteScholar.Desktop/SkiliteScholar.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishReadyToRun=true -p:IncludeNativeLibrariesForSelfExtract=true -o artifacts/publish/win-x64
  ```
- **Zero External Infrastructure for Local Research:** End users can run Guest Mode, Starter local TOTP authentication, Workspaces, Research Starter, Templates (Built-in / DOCX / PDF), Sources & Evidence, Reference Library, Local RAG, Research Writer, Diagram Studio, Literature Review Matrix, and DOCX/PDF Export completely offline with **no Docker, Keycloak, PostgreSQL, or Microsoft Word installed**.

---

## 2. Native Dependencies & Rendering Audit

| Capability | Implementation | External / Native Runtime Required? |
|---|---|---|
| Desktop UI | WPF (`net10.0-windows`) | None beyond Windows + self-contained .NET 10 |
| Embedded Browser / WebView2 | **Not used** | **No WebView2 Runtime required** |
| Local Database | `Microsoft.EntityFrameworkCore.Sqlite` (`e_sqlite3.dll` bundled automatically) | None (bundled in publish output) |
| Diagram SVG & PNG Rendering | Pure managed C# (`NativeDiagramRenderingEngine` + `DiagramPngRasterizer`) | **None** (no GDI+, no Skia, no Mermaid CDN) |
| DOCX & XLSX Export | `DocumentFormat.OpenXml 3.5.1` (pure managed C#) | **None** (no Microsoft Office / Word required) |
| PDF Reading (Sources & Templates) | `PdfPig 0.1.16` (pure managed C#) | **None** |
| PDF Generation (Phase 9 Export) | Pure managed C# (`AcademicPdfExporter`, PDF 1.4 Type1 + FlateDecode RGB) | **None** (no AGPL/commercial PDF SDK) |
| Local Credential Encryption | Windows DPAPI (`System.Security.Cryptography.ProtectedData`, `CurrentUser`) | Built into Windows |

---

## 3. Third-Party Package License Audit (Commercial Viability)

All NuGet dependencies in the Desktop solution use permissive, commercial-friendly licenses (**zero GPL/AGPL dependencies**):

- `CommunityToolkit.Mvvm` (8.4.2) — **MIT**
- `DocumentFormat.OpenXml` (3.5.1) — **MIT**
- `Microsoft.EntityFrameworkCore.*` (10.0.*) — **MIT**
- `Microsoft.Extensions.*` (10.0.*) — **MIT**
- `OpenAI` (2.15.0) — **MIT**
- `Otp.NET` (1.4.1) — **MIT**
- `PdfPig` (0.1.16) — **Apache-2.0**
- `QRCoder` (1.9.0) — **MIT**
- `Serilog` / `Serilog.Sinks.File` / `Serilog.Extensions.Logging` — **Apache-2.0**
- `System.Security.Cryptography.ProtectedData` (10.0.0) — **MIT**

---

## 4. Application Data, Upgrades & Database Migration Strategy

- **Local Data Root:** `%LOCALAPPDATA%\SkiliteScholar\` (per-user, writable without Administrator elevation).
  - `Database\skilite_scholar.db` — SQLite database; `DatabaseInitializer` runs `Database.MigrateAsync()` automatically on startup, applying all 19 additive EF Core migrations safely while preserving existing researcher accounts, workspaces, manuscripts, citations, diagrams, matrices, and export history.
  - `Workspaces\<ResearcherId>\<WorkspaceId>\` — isolated per-researcher/per-workspace files (Sources, Templates, Diagrams, Exports).
  - `Cache\` — disposable disk cache (cleanup never touches `Database\` or `Workspaces\`).
  - `Logs\` — rolling Serilog diagnostics (secrets, API keys, TOTP secrets, and recovery codes are never logged).
- **Installer Behavior (Phase 10B):** Install binaries into `%LOCALAPPDATA%\Programs\Skilite Scholar` (per-user Inno Setup / MSIX) or `C:\Program Files\Skilite Scholar` (per-machine) without touching `%LOCALAPPDATA%\SkiliteScholar` during upgrades or optional uninstalls.

---

## 5. Security Audit Findings

- **Hardcoded Secrets Scan:** Passed — zero hardcoded API keys, Paystack secrets, DB passwords, or private tokens found in tracked source files.
- **Credential Protection:** Personal AI API keys, local TOTP secrets, and cloud device signing keys are protected via Windows DPAPI (`DataProtectionScope.CurrentUser`).
- **Workspace & Guest Isolation:** Every workspace-scoped service enforces `ICurrentUserContext` session lock state and `OwnerResearcherId` ownership; Guest Mode is strictly blocked from all AI features and credential storage.
- **Confirmed Phase 10A Stabilization Defects Fixed:**
  1. **XAML Runtime Crash Prevention:** Fixed mismatched converter resource keys (`BooleanToVisibilityConverter`, `InverseBooleanToVisibilityConverter`, `NullToVisibilityConverter` → `BoolToVisibility`, `InverseBoolToVisibility`, `NullToVisibility`) in `LiteratureMatrixView.xaml`, `ExportDocumentsView.xaml`, and `HelpAboutView.xaml`, backed by a permanent XAML audit test.
  2. **Navigation Availability Flags:** Updated `NavigationCatalog.cs` so all 5 implemented research modules (`Research Writer`, `Diagram Studio`, `Literature Review Matrix`, `References and Citations`, `Export Documents`) report `IsAvailable = true` instead of `(planned)`.
  3. **Real Dashboard Metrics:** Replaced hardcoded `DocumentCount = 0` and `DiagramCount = 0` in `DashboardService.cs` with live SQLite queries and added recent export records to `RecentActivity`.
  4. **Offline Help & About Module:** Completed `HelpAboutViewModel` & `HelpAboutView` with all 12 offline workflow guides, keyboard shortcuts, recovery guidance, privacy details, and quick-open Data/Logs folder actions.
