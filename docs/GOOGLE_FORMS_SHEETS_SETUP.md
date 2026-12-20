# Google Forms & Google Sheets Integration Setup Guide

Skilite Scholar Desktop Edition integrates with **Google Forms** and **Google Sheets** using browser-based **OAuth 2.0 Authorization Code flow with PKCE (S256)** and a loopback redirect (`http://127.0.0.1:<ephemeral-port>/callback/`).

> **Security & Privacy Notice**
> - Never commit OAuth client secrets, access tokens, or refresh tokens to GitHub.
> - Tokens are stored encrypted per local researcher profile via **Windows DPAPI**, completely separate from your local phone-number + TOTP login.
> - Skilite Scholar requests **read-only** Forms and Sheets scopes only (`forms.body.readonly`, `forms.responses.readonly`, `spreadsheets.readonly`). Full Google Drive access is never requested.
> - Previously imported questionnaires and responses remain accessible offline.

---

## 1. Create or Select a Google Cloud Project

1. Open [Google Cloud Console](https://console.cloud.google.com/).
2. Create a new project (e.g., `skilite-scholar-desktop`) or select an existing project.

## 2. Enable Required Google APIs

Navigate to **APIs & Services → Library** and enable:
1. **Google Forms API** (`forms.googleapis.com`)
2. **Google Sheets API** (`sheets.googleapis.com`)

## 3. Configure the OAuth Consent Screen

Navigate to **Google Auth Platform → Branding / Audience** (or **APIs & Services → OAuth consent screen**):
1. Choose **External** (or **Internal** if restricted to a single Google Workspace university domain).
2. Enter:
   - App name: `Skilite Scholar Desktop`
   - User support email & developer contact email.
3. Under **Data Access / Scopes**, add only these read-only scopes:
   - `openid`
   - `email`
   - `https://www.googleapis.com/auth/forms.body.readonly`
   - `https://www.googleapis.com/auth/forms.responses.readonly`
   - `https://www.googleapis.com/auth/spreadsheets.readonly`
4. **Development Test Users:** While publishing status is **Testing**, add every researcher / team test Google account under **Test users**.
5. **Production Verification:** Before publishing to general external users outside your test list, submit Google's OAuth app verification (privacy policy URL, homepage URL, and short scope justification video demonstrating read-only import of research questionnaires and survey responses).

## 4. Register a Desktop App OAuth Client

1. Go to **APIs & Services → Credentials → Create Credentials → OAuth client ID**.
2. Application type: **Desktop app**.
3. Name: `Skilite Scholar Windows Desktop`.
4. Copy the generated **Client ID** (and optional **Client Secret** for installed desktop apps).
   - Google automatically allows loopback redirects (`http://127.0.0.1:<port>/callback/`) for Desktop App clients.

## 5. Configure Skilite Scholar Desktop Locally

Set the environment variables on your development machine (never commit these values to source control):

```powershell
$env:SKILITE_GOOGLE_OAUTH_CLIENT_ID = "<YOUR_DESKTOP_CLIENT_ID>.apps.googleusercontent.com"
# Optional if required by your Google Cloud Desktop client:
$env:SKILITE_GOOGLE_OAUTH_CLIENT_SECRET = "<YOUR_DESKTOP_CLIENT_SECRET>"
dotnet run --project SkiliteScholar.Desktop
```

---

## 6. Live Integration Test Procedure (Requires Authorized Google Test Account)

Automated unit and acceptance tests run offline against deterministic mocked Google HTTP responses. To verify live Google connectivity with an actual authorized account:

1. Configure `SKILITE_GOOGLE_OAUTH_CLIENT_ID` (and optional `SKILITE_GOOGLE_OAUTH_CLIENT_SECRET`) from Section 5.
2. Launch `SkiliteScholar.Desktop`, sign in to a local researcher profile, and open a workspace.
3. Navigate to **Questionnaires and Data**.
4. Click **Sign in with Google** and authorize read-only Forms/Sheets access in the system browser.
5. **Google Forms Test:**
   - Paste an authorized Google Forms editor URL (`/forms/d/<FORM_ID>/edit`) owned by or shared with your test account.
   - Verify **Preview Google Form** shows the title, question count, response count, and flags any PII fields (e.g., Email/Name) for default exclusion.
   - Confirm import, submit 1 new response in Google Forms, click **Refresh Responses**, and verify the response count increments without creating duplicates.
6. **Google Sheets Test:**
   - Paste an authorized Google Sheets URL (`/spreadsheets/d/<SPREADSHEET_ID>/edit`) owned by or shared with your test account.
   - Select a worksheet tab and optional unique Row ID column, preview, and commit import.
   - Verify offline access by disconnecting from the internet and reopening the dataset.
7. Click **Disconnect Google** to revoke tokens and clear local DPAPI credentials.
