# Google Forms & Google Sheets Integration — Shared Java Backend & Managed OAuth Guide

Skilite Scholar Desktop Edition supports two centrally managed OAuth modes so ordinary researchers **never** create Google Cloud projects or enter OAuth credentials:

1. **Shared Java Platform Backend Mode (Recommended — Phase 2B):** Reuses the existing Google Web OAuth client already configured in the Skilite Java backend (`D:\research-assistant-api`, default `http://localhost:8096`). The desktop app never embeds or receives the Java Google Client Secret or Google access/refresh tokens; the Java backend owns OAuth consent, encrypted token storage, refresh, revocation, and authorized Forms/Sheets API reads.
2. **Direct Managed Desktop OAuth Fallback (Optional — Phase 2A):** If `SKILITE_GOOGLE_OAUTH_CLIENT_ID` is explicitly set in the desktop deployment environment, the desktop app uses native PKCE loopback OAuth directly.

> **Key Security & Usability Principles**
> - **No Researcher Cloud Setup Required:** Researchers never create Google Cloud projects, enable APIs, enter OAuth Client IDs/Secrets, or import JSON credential files.
> - **Zero Secret or Token Exposure to Desktop (Shared Java Mode):** In Shared Java mode, `GOOGLE_OAUTH_CLIENT_ID`, `GOOGLE_OAUTH_CLIENT_SECRET`, and Google access/refresh tokens remain strictly on the Java backend. Desktop stores only an explicit per-researcher Skilite Platform session link in **Windows DPAPI** (`ISecureCredentialStore`), completely independent of local phone-number + TOTP authentication.
> - **Single-Use OAuth Launch Tickets:** Desktop requests a 120-second single-use launch ticket from `POST /api/v1/integrations/google/desktop/authorize/ticket` and opens the system browser to `/api/v1/integrations/google/desktop/authorize/launch?ticket=...`, reusing the existing Java callback URI without modifying Google Cloud Console redirect URIs.
> - **Read-Only Minimal Scopes:** Only `openid`, `email`, `forms.body.readonly`, `forms.responses.readonly`, and `spreadsheets.readonly` are requested. Full Google Drive access is never requested.
> - **Offline Fallback & Data Preservation:** If the Java backend is unreachable (`Backend unavailable`) or Google OAuth is not configured (`Integration unavailable`), Skilite Scholar remains fully usable offline with Excel/CSV import and manual entry. All previously imported questionnaires, datasets, objective mappings, and manuscripts remain accessible offline. Disconnecting Google or unlinking the Skilite Platform account never deletes imported research data.

---

## Part A — Shared Java Backend Mode (Default when `SKILITE_GOOGLE_OAUTH_CLIENT_ID` is unset)

### 1. Start the Existing Java Backend
Ensure the Java backend (`D:\research-assistant-api`) is running with its existing Google OAuth environment variables (`GOOGLE_OAUTH_CLIENT_ID`, `GOOGLE_OAUTH_CLIENT_SECRET`, and optional `GOOGLE_OAUTH_REDIRECT_URI` defaulting to `http://localhost:8096/api/v1/integrations/google/oauth/callback`):

```powershell
# Started from IntelliJ IDEA (with existing Google OAuth env vars) or Maven on port 8096
# Health / availability check (exposes no secrets):
# GET http://localhost:8096/api/v1/integrations/google/desktop/availability
```

### 2. Optional Desktop Endpoint Override
By default, Desktop connects to `http://localhost:8096`. For staging or production deployments, configure an **HTTPS** URL (non-loopback HTTP is rejected automatically):

```powershell
$env:SKILITE_JAVA_BACKEND_URL = "https://api.skilitescholar.example"
dotnet run --project SkiliteScholar.Desktop
```

---

## Part A2 — Optional Direct Managed Desktop OAuth Fallback (Standalone Mode)

### 1. Create or Select a Google Cloud Project
1. Open [Google Cloud Console](https://console.cloud.google.com/).
2. Create or select the project managed for Skilite Scholar Desktop.

### 2. Enable Required Read-Only APIs
Navigate to **APIs & Services → Library** and enable:
1. **Google Forms API** (`forms.googleapis.com`)
2. **Google Sheets API** (`sheets.googleapis.com`)

### 3. Configure the OAuth Consent Screen
Navigate to **Google Auth Platform → Branding / Audience** (or **APIs & Services → OAuth consent screen**):
1. Select **External** (or **Internal** for a single-organisation Google Workspace deployment).
2. Add only these minimal read-only scopes:
   - `openid`
   - `email`
   - `https://www.googleapis.com/auth/forms.body.readonly`
   - `https://www.googleapis.com/auth/forms.responses.readonly`
   - `https://www.googleapis.com/auth/spreadsheets.readonly`
3. **Development / Testing:** While in **Testing** mode, add authorized Google test accounts under **Test users**.
4. **Production Consent Verification:** Before publishing for general external researchers, complete Google's OAuth consent verification (homepage URL, privacy policy URL, and read-only scope justification demonstrating research survey import).

### 4. Register a Desktop App OAuth Client
1. Go to **APIs & Services → Credentials → Create Credentials → OAuth client ID**.
2. Application type: **Desktop app**.
3. Copy the **Client ID** (and optional **Client Secret** only if required by Google's Desktop client configuration).
4. Never commit credentials, access tokens, or refresh tokens to GitHub.

### 5. Supply Environment Configuration to the Desktop Deployment

```powershell
$env:SKILITE_GOOGLE_OAUTH_CLIENT_ID = "<MANAGED_DESKTOP_CLIENT_ID>.apps.googleusercontent.com"
# Optional — only where required by the configured Google Desktop OAuth client:
$env:SKILITE_GOOGLE_OAUTH_CLIENT_SECRET = "<MANAGED_DESKTOP_CLIENT_SECRET>"
dotnet run --project SkiliteScholar.Desktop
```

---

## Part B — Researcher Connection Instructions

1. Sign in to your local Skilite Scholar Desktop profile (phone number + TOTP, or Guest for offline work).
2. Open **Settings → Google Forms & Sheets Integration** (or open **Questionnaires and Data** directly).
3. If status displays **Account linking required**, enter your Skilite Platform email and password (plus 6-digit authenticator code if enabled on your platform account) and click **Link Account**.
4. Click **Connect Google Account** and approve the read-only Forms and Sheets permissions in your browser.
5. Return to the desktop application and click **Test Connection** to verify live Google authentication and granted read-only permissions.
6. Open **Questionnaires and Data** to import owned or shared Google Forms (`/forms/d/<FORM_ID>/edit`) or Google Sheets (`/spreadsheets/d/<SPREADSHEET_ID>/edit`), preview questions and responses, and use **Refresh Responses** to synchronise new submissions safely.
7. To revoke access at any time, click **Disconnect Google** (or **Unlink Platform Account**) in Settings. Your previously imported questionnaires, datasets, and local TOTP profile remain safely stored offline.

---

## Part C — Live Integration Testing Procedure (Authorized Google Test Account)

Automated unit and acceptance tests run deterministically offline against mocked HTTP responses. To verify live Google connectivity with an actual authorized test account:

1. Configure `SKILITE_GOOGLE_OAUTH_CLIENT_ID` (and optional `SKILITE_GOOGLE_OAUTH_CLIENT_SECRET`) as described in Part A.
2. Launch `SkiliteScholar.Desktop` and sign in to a local researcher profile.
3. Navigate to **Settings → Google Forms & Sheets Integration**:
   - Confirm status displays **Not connected** (not **Integration unavailable**).
   - Click **Connect Google Account** and complete browser PKCE consent with a configured Test User account.
   - Confirm status displays **Connected** along with the connected Google email and read-only scopes.
   - Click **Test Connection** and verify live authentication succeeds.
4. Navigate to **Questionnaires and Data**:
   - Paste an authorized owned or shared Google Form editor URL and click **Test Connection** (verifies both auth and resource permission), then **Preview Google Form** and **Confirm & Import Google Form**.
   - Paste an authorized owned or shared Google Sheet URL, preview tabs/rows, and commit import.
   - Submit 1 additional response remotely, click **Refresh Responses**, and verify idempotent upsert without duplicating respondents.
5. Disconnect internet access and verify all imported questionnaires, responses, and objective mappings remain fully accessible offline.
6. Click **Disconnect** and confirm local DPAPI tokens are removed while imported datasets remain intact.
