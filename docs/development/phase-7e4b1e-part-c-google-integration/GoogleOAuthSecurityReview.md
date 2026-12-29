# Pre-implementation Google OAuth security review

Retain the installed-application PKCE/loopback/state flow, existing DPAPI-backed per-researcher credential store and local authentication. A public desktop client ID is deployment configuration; no confidential client secret is to be embedded. Preserve existing read-only import permissions and request new write permissions only through explicit account authorization.

App-created Forms/Sheets operations can use drive.file according to the documented operation scopes. Existing spreadsheet editing may require a separate explicit spreadsheets grant; no sharing or ownership changes are implied. Resource access must still be verified. Direct publishing must not treat the Java platform access token as a Google resource token.

Planned controls: actor/session checks before saving or returning credentials; granted-scope coverage verification; safe expired/revoked/offline recovery; no raw server error bodies, OAuth codes, tokens or authorization URLs in diagnostics; safe local credential removal even if remote revocation cannot be confirmed. Never describe local removal as confirmed remote revocation unless the provider succeeded.

Google account identity and granted permissions must be displayed before explicit publication authorization. Every publication/sync operation remains owner/workspace scoped. No live account connection or Google resource mutation is authorized by development testing.

Official scope/flow references: https://developers.google.com/identity/protocols/oauth2/native-app ; https://developers.google.com/workspace/forms/api/reference/rest/v1/forms/create ; https://developers.google.com/workspace/forms/api/reference/rest/v1/forms.responses/list ; https://developers.google.com/workspace/sheets/api/reference/rest/v4/spreadsheets/create .

## Implemented and automated checks

Opt-in drive.file, same-researcher checks, refresh scope rechecking, sanitized transport errors, captured-profile credential deletion on failed/cancelled revocation, owned receipts/history/private payloads and host allowlisting are implemented. Tests exercise protected persistence and refresh, revoked refresh redaction, reduced grants, offline/cancelled disconnect, unrelated-profile preservation and cross-workspace private review rejection. Browser OAuth and real consent/revocation remain live acceptance items. No tokens, OAuth URLs/codes, private responses or Google resource identities appear in this report.
