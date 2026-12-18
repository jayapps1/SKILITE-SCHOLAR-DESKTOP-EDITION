# Skilite Scholar Cloud API & Local OIDC Development Guide

Standalone ASP.NET Core Web API gateway providing standards-based OpenID Connect account linking, revocable desktop device sessions, Paystack test-mode checkout, server-authoritative subscriptions/credits, and cloud workspace sync for **Skilite Scholar Desktop Edition**.

## 1. Start Local OpenID Connect Identity Provider (Keycloak Dev)
Requires Docker Desktop running locally:
```powershell
docker compose -f D:\SkiliteScholarDesktop\dev-oidc\docker-compose.yml up -d
```
Verify OIDC discovery metadata (wait ~15–25s on first boot):
```powershell
curl.exe http://localhost:8085/realms/skilite-dev/.well-known/openid-configuration
```
- **OIDC Authority:** `http://localhost:8085/realms/skilite-dev`
- **Authorization Endpoint:** `http://localhost:8085/realms/skilite-dev/protocol/openid-connect/auth`
- **Token Endpoint:** `http://localhost:8085/realms/skilite-dev/protocol/openid-connect/token`
- **Public Desktop Client ID:** `skilite-scholar-desktop` (PKCE S256 required, zero client secret)
- **Registered Callback URI:** `http://127.0.0.1:48123/callback/`
- **Token Audience:** `skilite-scholar-cloud-api`
- **Scopes:** `openid profile email`
- **Local Dev Test User (development only):** `researcher@skilite.dev` / `DevPassword123!` (or register a new dev user on the Keycloak sign-in page).

## 2. Configure Paystack Test Secret (User Secrets — Never Commit)
```powershell
dotnet user-secrets set "Paystack:SecretKey" "sk_test_YOUR_KEY" --project D:\SkiliteScholarDesktop\SkiliteScholar.Cloud.Api
dotnet user-secrets set "Paystack:UseMockGateway" "false" --project D:\SkiliteScholarDesktop\SkiliteScholar.Cloud.Api
```

## 3. Start Skilite Scholar Cloud API (Development)
```powershell
dotnet run --project D:\SkiliteScholarDesktop\SkiliteScholar.Cloud.Api --urls http://localhost:5280
```
Verify health:
- `GET http://localhost:5280/health/live`
- `GET http://localhost:5280/health/ready`

## 4. Launch Skilite Scholar Desktop Edition
```powershell
dotnet run --project D:\SkiliteScholarDesktop\SkiliteScholar.Desktop
```
1. Sign in locally with your phone number and 6-digit TOTP authenticator.
2. Open **Plans & Billing** (or click **Upgrade** in the top toolbar).
3. Select **Upgrade to Companion** or **Upgrade to Platinum**.
4. Enter your fresh 6-digit local TOTP code and click **Continue to Online Sign-In**.
5. Sign in via Keycloak in your system browser (`researcher@skilite.dev` / `DevPassword123!`).
6. Return to Skilite Scholar Desktop — your selected plan is preserved and the server-quoted **Checkout Review** opens automatically.
7. Click **Continue to Paystack Checkout**, complete the Paystack test payment in your browser, then click **Verify Payment** in Desktop.

## Production Separation
Production deployments must NEVER use `dev-oidc/realm-skilite-dev.json`, SQLite, or Paystack test keys. Configure production PostgreSQL, your production HTTPS OIDC authority, server OpenAI key, S3-compatible storage, and live Paystack credentials exclusively through protected environment variables or a secret manager (see `appsettings.Example.json`).
