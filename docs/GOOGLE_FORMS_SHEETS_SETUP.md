# Google Forms & Google Sheets Integration — Managed OAuth Guide

Skilite Scholar Desktop Edition uses a **centrally managed Google OAuth 2.0 Desktop Application client** configured by the platform administrator or deployment environment.

> **Key Security & Usability Principles**
> - **No Researcher Cloud Setup Required:** Researchers never create Google Cloud projects, enable APIs, enter OAuth Client IDs/Secrets, or import JSON credential files.
> - **Public Native Desktop Client Model:** A Windows desktop OAuth client is treated as a public client protected by **Authorization Code + PKCE (S256)**, ephemeral loopback redirects (`http://127.0.0.1:<port>/callback/`), and constant-time OAuth `state` validation. Embedded client secrets are never treated as a security boundary and are never displayed in the UI.
> - **Per-Researcher DPAPI Token Isolation:** Access and refresh tokens are encrypted via **Windows DPAPI** (`ISecureCredentialStore`) per local researcher profile, completely independent of local phone-number + TOTP authentication.
> - **Read-Only Minimal Scopes:** Only `openid`, `email`, `forms.body.readonly`, `forms.responses.readonly`, and `spreadsheets.readonly` are requested. Full Google Drive access is never requested.
> - **Offline Fallback & Data Preservation:** If Google OAuth is not configured or the device is offline, Skilite Scholar displays `"Google integration is currently unavailable. Contact the platform administrator or import an Excel or CSV file instead."` All previously imported questionnaires, datasets, objective mappings, and manuscripts remain accessible offline. Disconnecting Google never deletes imported research data.

---

## Part A — Platform Administrator / Deployment Configuration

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
3. Click **Connect Google Account** and approve the read-only Forms and Sheets permissions in your browser.
4. Click **Test Connection** to verify live Google authentication and granted read-only permissions.
5. Open **Questionnaires and Data** to import owned or shared Google Forms (`/forms/d/<FORM_ID>/edit`) or Google Sheets (`/spreadsheets/d/<SPREADSHEET_ID>/edit`), preview questions and responses, and use **Refresh Responses** to synchronise new submissions safely.
6. To revoke access at any time, click **Disconnect** in Settings or the Workbench. Your previously imported questionnaires and datasets remain safely stored offline.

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
