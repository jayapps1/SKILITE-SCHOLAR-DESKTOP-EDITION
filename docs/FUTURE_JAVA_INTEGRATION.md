# Future Java Backend Integration Strategy

**Desktop Application:** Skilite Scholar Desktop Edition (`https://github.com/jayapps1/SKILITE-SCHOLAR-DESKTOP-EDITION`)  
**Target Shared Commercial Backend:** Skilite Scholar Java Research Assistant (`https://github.com/jayapps1/AI-research-assistant`)

---

## 1. Architectural Principle

The current standalone semester release ships with its own self-contained ASP.NET Core cloud reference backend (`SkiliteScholar.Cloud.*`) so the desktop application can be developed, tested, and demonstrated independently without modifying or depending on the Java backend.

Because the desktop application strictly follows **Clean Architecture** and communicates with remote services exclusively through Application-layer contracts in `SkiliteScholar.Application`, transitioning to the shared Java backend in a future commercialization phase requires **swapping HTTP adapter implementations in `SkiliteScholar.Infrastructure`** rather than rewriting WPF Views, ViewModels, or Domain entities.

> **Important:** The semester edition remains completely standalone and offline-capable. No live network coupling to the Java repository is active in this release.

---

## 2. Audit of Existing Replaceable Interfaces

The following contracts already exist in `SkiliteScholar.Application` and are ready to be backed by Java REST adapters without introducing duplicate abstractions:

| Capability Area | Existing Desktop Contract (`SkiliteScholar.Application`) | Current Adapter (`SkiliteScholar.Infrastructure`) | Future Java Backend Integration Strategy |
| --- | --- | --- | --- |
| **Cloud Identity & Account Linking** | `ICloudConnectionService`, `ICloudAccountService`, `IOidcPkceAuthenticator` (`Cloud/CloudContracts.cs`) | `CloudConnectionService`, `OidcPkceAuthenticator`, `CloudGatewayClient` | Point `OidcAuthority` / `OidcClientId` to the shared production OIDC provider (or Spring Security OAuth2 Authorization Server) and adapt device-linking/PoP endpoints (`/api/v1/account/devices/*`) to the Java identity controller. Local desktop TOTP secrets remain strictly offline in Windows DPAPI. |
| **Managed AI Gateway** | `ICloudAiGatewayClient`, `IAiProvider` (`SkiliteCloudProvider`) (`Cloud/CloudContracts.cs`, `AI/AiContracts.cs`) | `CloudGatewayClient`, `SkiliteCloudProvider` | Map `GenerateTextAsync`, `GenerateEmbeddingsAsync`, and `GetManagedModelsAsync` to the Java AI gateway endpoints while preserving server-side provider credentials, model allowlists, and `X-Idempotency-Key` headers. |
| **Subscriptions & Entitlements** | `ICloudEntitlementService`, `ICloudBillingService` (`Cloud/CloudContracts.cs`, `Cloud/BillingClientContracts.cs`) | `CloudConnectionService`, `CloudBillingService` | Map `/api/v1/billing/dashboard`, `/plans`, `/quote`, `/subscription/*` to the Java `SubscriptionController` / `PlanCatalogController` preserving versioned plan definitions, Starter/Companion/Platinum tiers, and Monthly/Annual intervals in integer minor units (pesewas). |
| **AI Credit Usage & Purchasing** | `ICloudUsageService`, `ICloudBillingService` (`Cloud/CloudContracts.cs`, `Cloud/BillingClientContracts.cs`) | `CloudConnectionService`, `CloudBillingService` | Map `/api/v1/usage/summary`, `/credit-packages`, and credit top-up checkout flows to the Java append-only credit ledger service, preserving separate Monthly Subscription vs. Purchased Credit buckets and idempotent annual monthly resets. |
| **Payment Services (Paystack)** | `ICloudBillingService` (`InitializeSubscriptionCheckoutAsync`, `InitializeCreditPackageCheckoutAsync`, `VerifyPaymentAsync`, `DownloadReceiptAsync`) | `CloudBillingService` | Reuse the exact Paystack-hosted browser checkout workflow backed by the Java Paystack service and HMAC-SHA512 webhook processor. Desktop never handles Paystack secrets, card numbers, or Mobile Money OTPs. |
| **Cloud Storage & Workspace Sync** | `IDesktopWorkspaceSyncService` (`Cloud/DesktopSyncContracts.cs`) | `DesktopWorkspaceSyncService` | Map incremental workspace manifest push/pull, content-hash conflict detection, quota checks, and immutable backup/restore endpoints (`/api/v1/storage/*`) to the Java object-storage sync service (S3-compatible). |

---

## 3. Proposed Lightweight Future Contracts (When Needed)

Only **one** capability area currently lacks a remote cloud contract on the desktop side because it is currently local-only:

- **Cloud Notifications & Support Services (Future Phase 7+):**
  - Current desktop `INotificationService` handles local in-app toast notifications only.
  - When connecting to the Java backend's support/notification service, introduce a small optional `ICloudSupportAndNotificationClient` in `SkiliteScholar.Application.Cloud` for renewal reminders, billing alerts, and priority Platinum support tickets — keeping local `INotificationService` untouched.

---

## 4. API Versioning & Desktop-to-Server Workspace Mapping

1. **API Versioning:**
   - All remote desktop calls use explicit URI versioning (`/api/v1/...`) and send `X-Correlation-Id` and `X-Skilite-Device-Token` headers.
   - When integrating with the Java backend, maintain a contract compatibility layer (adapter DTOs) in `SkiliteScholar.Infrastructure.Cloud` so minor JSON field-name differences (e.g., `camelCase` vs `snake_case`, enum strings vs integer codes) are translated cleanly without touching `SkiliteScholar.Application` or `SkiliteScholar.Desktop`.
2. **Desktop-to-Server Workspace Mapping:**
   - Local workspaces already use stable client-generated GUIDs (`Workspace.Id`) mapped via `LocalWorkspaceSyncMapping` (`LocalWorkspaceId` ↔ `CloudWorkspaceId`, `LastSyncedRevision`, `LastSyncedUtc`, `SyncEnabled`).
   - This mapping table isolates local SQLite primary keys from remote Java/PostgreSQL identifiers, allowing safe multi-device linking, offline edits, and conflict resolution without migrating local databases.
3. **Configuration Switching (Zero Code Changes for Endpoints):**
   - `CloudGatewayClientOptions` supports environment-variable overrides (`SKILITE_CLOUD_BASE_URL`, `SKILITE_CLOUD_OIDC_AUTHORITY`, `SKILITE_CLOUD_OIDC_CLIENT_ID`), allowing staging and production builds to target the Java backend cleanly while keeping development isolated.
