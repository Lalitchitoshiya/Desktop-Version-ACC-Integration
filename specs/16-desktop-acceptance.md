# 16 — Desktop Phase 1 Acceptance Evidence

Last updated: 2026-09-15
Scope: [Phase 1 requirements](15-desktop-application.md), [phase plan](10-phasing.md)
Status: automated local checks passed; real WS Pro and clean-machine checks pending

## Executed evidence

Development environment: Windows x64, .NET SDK 10.0.400, .NET 10 runtime, Microsoft.Web.WebView2 1.0.4191.47. Baseline repository commit `def5af7`; results apply to this uncommitted Phase 1 implementation.

| Check | Requirements | Result |
|---|---|---|
| Existing server baseline (historical; server removed 2026-09-29) | P1.2 | Builds before changes. Existing OpenAPI vulnerability and ASP.NET analyzer warnings observed. |
| Shared library + desktop/server build | P1.1–2 | Builds with shared metadata library and standalone desktop projects. Parser source moved without behavioural edits. |
| Local integration suite | P1.3–8 | 23 checks passed using real loopback HTTP and synthetic data: missing/wrong credentials, Origin/Host/dev-header rejection, local-only capability, activation dispatch, 2 nodes/1 link, warning retention, duplicate/conflicting requests, invalid/empty data, unreadable fields, traversal, exact receipt lookup, disk reload, interrupted receive, streaming size limit, and content-type rejection. |
| WPF/WebView2 smoke | P1.1, P1.3, P1.11 | Actual window loads local HTML/JS/CSS; receipt displays 2 recognized nodes / 1 link; HTML-like name remains text; external navigation blocked; screenshot captured and visually inspected. |
| Actual executable lifecycle | P1.10 | Startup, duplicate launch activation/exit, normal close and session-file cleanup passed. |
| Real WS Pro action | P1.9–10 | Pending. No standalone Ruby executable available in development shell; no real WS Pro network was exported during these checks. |
| Clean-machine install and cloud workflows | Future phases | Not executed; not claimed by Phase 1 results. |

Synthetic fixture: two `wn_node` rows (N1/N2) and one `wn_pipe` row (N1→N2), embedded in the test source. Parser units/CRS warnings remain visible. The oversize test generates bytes in small buffers; it does not prove large real-model parsing/import performance.

## Reproduce

Run from the desktop repository root:

```powershell
dotnet build connector/AccWaterConnector.slnx
dotnet run --project connector/tests/Connector.Desktop.Checks -- ./artifacts/desktop-checks
dotnet run --project connector/tests/Connector.Desktop.Checks -- --ui ./artifacts/desktop-checks
./connector/tests/Invoke-DesktopLifecycle.ps1 -Executable ./connector/src/Connector.Desktop/bin/Debug/net10.0-windows/Connector.Desktop.exe -EvidenceDirectory ./artifacts/desktop-checks
```

UI/lifecycle checks briefly open and close test windows. The lifecycle check refuses to run while an existing connector is open. Test sources/receipts are user-restricted; screenshots and result summaries contain only synthetic data. Generated evidence is excluded from Git.

## Manual WS Pro acceptance checklist

1. Build/start this repository's desktop executable; open a disposable copy of a known source network in WS Pro.
2. Run `export_to_desktop.rb` or configure it as **Inspect in Desktop**. Verify no source network changes.
3. Confirm the expected name, WS Pro version, node/link counts and coverage warnings in the desktop window.
4. Close the connector; run the action again and confirm it launches this repository's executable.
5. Open two WS Pro instances and export different networks. Verify distinct requests/receipts and correct names, with no fallback to another export.
6. Record WS Pro version, Ruby/library availability, fixture counts, actual result and any errors. Do not paste session credentials into reports.

Only after this checklist passes should the real WS Pro handoff be marked accepted. Local synthetic tests do not establish that result.

## Phase 2 access and preparation evidence (2026-09-17)

User screenshot confirms live Autodesk sign-in after replacing the HTTP 410 legacy profile endpoint. Thirty synthetic authentication/discovery checks pass; live ACC folder access is not yet evidenced.

Phase 2B1: 18 preparation checks pass covering CSV/INP packages, exact source bytes, viewable checksums and element/property coverage, persisted reports, changed/missing source, unreadable fields, missing geometry/endpoints, duplicates, coincident endpoints, international-text blocking and cancellation without package commit. All 23 local bridge checks pass. WPF smoke exercised Prepare for ACC and produced a package without cloud requests; screenshot inspected. Legacy API builds against the moved Core conversion types with pre-existing package/analyzer warnings.

Real WS Pro source comparison, real-model preparation, live ACC publication and clean-machine deployment remain pending.
## Desktop publication evidence (2026-09-17)

16 synthetic publication checks and 34 authentication checks pass. New publication controls pass the WPF smoke test, including disabled publication without consent/destination. This verifies implementation behavior against simulated responses, not live Autodesk acceptance. Test project/folder access, write consent, real file versions, translation output and hydraulic property fidelity remain user pilot checks.

## Upload popup evidence (2026-09-18)

WPF smoke passes automatic incoming-export popup/preparation, history isolation, receipt replay before window load, queue deduplication, active model isolation, existing-package reuse, publication gating explanations and return to dashboard. Popup screenshots inspected. Synthetic fixture only; actual WS Pro toolbar invocation and live cloud publication remain manual acceptance checks.
