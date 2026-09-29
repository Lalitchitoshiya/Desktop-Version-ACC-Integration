# 15 — Desktop Application: Phase 1

Status: Implemented local foundation; real WS Pro acceptance pending
Last updated: 2026-09-15
Repository: `D:\ACC integration for desktop version`
Reviewed baseline: `def5af7`
Related: [phase plan](10-phasing.md), [acceptance evidence](16-desktop-acceptance.md)

## Confirmed direction and scope

C#/.NET/WPF with WebView2 inside a standalone Windows application is the user's confirmed choice. The dashboard is bundled HTML/CSS/JavaScript, loaded locally in the WPF window. WebView2 does not need an HTTP server. A protected loopback listener owned by the same application handles WS Pro Ruby communication.

Phase 1 milestone: launch application → export active network from WS Pro → receive local source → inspect recognized counts and warnings. A manual file picker permits independent local testing.

Autodesk sign-in, project/folder selection, ACC upload/download, cloud translation, network import, approvals, checkouts and team audit are not implemented in this local milestone. This follows the user's decision to defer sign-in and live cloud operations. No cloud authentication bypass or server credential distribution is introduced.

The existing functional requirements remain a future backlog. This module overrides historical hosted-server deployment assumptions only for the local phase; it does not declare cloud workflow parity. Later live ACC operations require supported Autodesk authentication. Shared collaboration requires a validated shared authority, not independent workstation databases.

## Requirements

| ID | Requirement |
|---|---|
| P1.1 | Deliver a standalone WPF window with WebView2 and bundled assets. Local inspection must run without the old connector server, PostgreSQL, Docker or Autodesk connectivity. |
| P1.2 | Extract existing metadata parser/model/interface code into a reusable C# library consumed by the desktop application. Preserve parser behaviour in this phase. |
| P1.3 | Display source name/version, request ID, checksum, file size, recognized node/link counts, parse errors and coverage warnings. Never label local inspection as upload, import or complete fidelity validation. |
| P1.4 | Bind the local HTTP bridge to `127.0.0.1` on an available dynamic port. Authenticate with an unpredictable ephemeral session credential, distinct from Autodesk tokens. Reject foreign browser origins, development identity headers and unexpected hosts. |
| P1.5 | Store session bootstrap and local data under restricted current-user/session application data. Same-user processes are within the trust boundary. Do not expose the bearer credential to page JavaScript, URLs or logs. |
| P1.6 | Stream CSV/INP source bodies with a 64 MiB Phase 1 limit and one active receiver. Do not assemble a full multipart file in Ruby or send file contents through WebView2 messages. The inherited 2 GB future target is not established. |
| P1.7 | Bind each export to a request ID, client instance, network name, tool version, filename, unreadable-field count and source checksum. Same-ID identical retries return the saved result; differing intent/bytes are conflicts. |
| P1.8 | Save source bytes and inspection receipts in local storage. Interrupted receives must not create completed receipts. Reload recent receipts after restart. Incomplete/corrupt state is not silently treated as successful. |
| P1.9 | Use user-triggered Ruby within an open WS Pro session. Export the active network without changing it. Propagate unreadable-field counts as warnings; complex-field fidelity and normalized delimiters remain explicit limitations. |
| P1.10 | Start at most one owner per Windows user session. A duplicate launch activates the owner and exits. Normal shutdown stops its listener and removes its session descriptor. The Ruby action may launch the configured desktop executable. |
| P1.11 | Restrict WebView2 navigation to the packaged page, deny new windows/downloads/permissions and host-object access, and insert source data as text. Load no remote Viewer scripts in Phase 1. |
| P1.12 | Provide reproducible local integration, UI and lifecycle tests plus a manual WS Pro checklist. Distinguish development-machine results from real WS Pro and clean-machine acceptance. |

## Implementation

- [Desktop project](../connector/src/Connector.Desktop/Connector.Desktop.csproj): WPF application lifecycle and WebView2 inspection screen.
- [Bridge](../connector/src/Connector.Desktop.Bridge/DesktopBridge.cs): local HTTP, session auth, capabilities, export receipt and activation.
- [Inbox](../connector/src/Connector.Desktop.Bridge/ExportInbox.cs): bounded receive, checksum, conflict detection and saved inspection results.
- [Core](../connector/src/Connector.Core/Connector.Core.csproj): parser/model/interface files moved from the former API project; namespace renamed to Connector.Core.Metadata on 2026-09-29 after the server was removed.
- [Ruby action](../plugins/infoworks-wspro/export_to_desktop.rb): independent local action. The legacy server upload/download scripts were removed on 2026-09-29.
- [Run guide](../connector/src/Connector.Desktop/README.md): runtime prerequisites and operator steps.

This local JSON inbox is not the future durable cloud-operation journal. SQLite selection, cloud retries, migration, identity mapping and shared team-state authority remain separate design work.

## Local bridge contract

All routes require `Authorization: Bearer <local-session-token>`. No CORS access or development identity fallback is provided.

| Route | Behaviour |
|---|---|
| `GET /desktop/v1/capabilities` | Reports local inspection enabled, ACC disconnected, maximum size. |
| `POST /desktop/v1/activate` | Activates the owner window; returns 204. |
| `POST /desktop/v1/exports/{requestId}` | Receives an `application/octet-stream` CSV/INP body. Percent-encoded UTF-8 headers: `X-Network-Name`, `X-Source-Version`, `X-Client-Instance`, `X-File-Name`. Optional `X-Unreadable-Fields` defaults to zero. Returns 200 only after saving a local receipt. |
| `GET /desktop/v1/exports/{requestId}` | Retrieves that receipt; unknown ID returns 404. Reading never consumes another request. |

Receipt states: `Inspected` or `NeedsAttention`. Neither is a cloud publication or an engineering-validity certificate. Errors use `{ error, message, details }`; rejection statuses include 400 invalid input, 401 unauthenticated, 403 forbidden, 404 unknown receipt, 409 conflicting/busy/unreadable receipt, 413 size limit, 415 content type, and 500 local storage failure.

## Decisions and remaining gates

| Decision | Status |
|---|---|
| C#/.NET/WPF + WebView2 | Confirmed by user; local UI verified. Autodesk Viewer integration remains later work. |
| No hosted connector dependency | Confirmed; local tests run without it. |
| Skip sign-in for local MVP milestone | Confirmed; no live ACC capability is claimed. |
| WS Pro integration | Existing Ruby interface reused; actual embedded-library availability and toolbar execution still need target-machine verification. |
| Local storage | JSON inspection receipts and source staging for Phase 1; later SQLite/schema decisions open. |
| Distribution | Development build only. Signed/self-contained installer, runtime packaging and supported OS/WS Pro matrix pending. |
| Shared project state | Must validate a supported Autodesk-hosted mechanism before claiming team approvals/checkouts/audit parity. |
| Capacity and fidelity | 64 MiB receive guard tested; broader capacity, full property retention, import and simulation readiness are unverified. |

### Desktop account verification correction (2026-09-17)

The desktop PKCE flow must verify identity using https://api.userprofile.autodesk.com/userinfo and read the OIDC sub identifier and optional name. Reject a missing/blank sub; do not save an authenticated session until verification succeeds. The legacy /userprofile/v1/users/@me endpoint returned HTTP 410 during user testing after successful token exchange and must not be used by the desktop connector. Authentication regression checks must cover the current endpoint, identity mapping, and missing-subject rejection. Live reconnection remains a user acceptance check.

Reference: https://aps.autodesk.com/en/docs/profile/v2/reference/restapireference/oidcuserinfo/


### Quiet WS Pro export action (2026-09-24)
`export_to_desktop.rb` writes its own status messages directly to `%LOCALAPPDATA%\CCTech\AccWaterConnectorDesktop\logs\export-to-desktop.log` using the companion `quiet_output.rb`. Host stdout/stderr are never reassigned, redirected or closed. Third-party and host output is not intercepted. Routine output does not use WS Pro's Script Output viewer; failures are logged and shown using a native WS Pro message box. No success dialog is added; continue in the desktop popup. If the log cannot be created the action stops with an error dialog. This does not hide/close host windows or guarantee that WS Pro will not create its own output window. Verify that behavior manually in WS Pro 2026.3.1. Retrieval scripts are unchanged. No desktop rebuild is required.
