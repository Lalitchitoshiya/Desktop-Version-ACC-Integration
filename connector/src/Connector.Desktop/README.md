# Desktop connector - local preparation and ACC access

Repository: **D:\ACC integration for desktop version**

Standalone C#/.NET 10 WPF application with WebView2. It receives and inspects WS Pro exports, prepares local source/viewable packages, and supports Autodesk sign-in plus read-only ACC browsing. Confirmed source/viewable publication, version association, resume and translation submission are implemented. Exact CSV source download and integrity validation are enabled; WS Pro import remains disabled; live publication acceptance is pending.

## Build and run

From the repository root:

```powershell
dotnet build connector/src/Connector.Desktop
dotnet run --project connector/src/Connector.Desktop --no-build
```

Or launch [Connector.Desktop.exe](bin/Debug/net10.0-windows/Connector.Desktop.exe). Close the running connector before rebuilding.

Development prerequisites: .NET 10 SDK; this framework-dependent build requires the .NET 10 Windows Desktop and ASP.NET Core runtimes plus Microsoft Edge WebView2 Runtime. Signed/self-contained installation is later work.

WPF owns the window. WebView2 loads bundled UI files. The protected loopback listener receives WS Pro requests and stops with the application; no hosted connector, Docker or PostgreSQL is required.

## Upload popup workflow

Run export_to_desktop.rb from WS Pro (toolbar setup remains queued). The connector comes forward and opens **Upload model to ACC**. It prepares the received export automatically, or reuses an existing prepared package for the same inspection.

1. Review the model name/counts and expand **Model preparation and warnings** if warnings or blockers are reported.
2. Select **Sign in to publish** only when publishing authorization is needed. Saved authorization is reused; connected accounts load automatically when the popup opens.
3. Select ACC account, project, top folder, and any nested folder. Set the publication name.
4. Click **Publish / Resume to this folder**, review the native destination/file confirmation, then approve.
5. Follow progress and use **Check translation** after publication.

The disabled Publish button now explains what is missing. No cloud write happens merely by exporting, opening the popup, or preparing. Close is unavailable during active operations; use the appropriate Cancel control first. Distinct incoming exports queue rather than replace the active model. Loading historical inspections does not open popups automatically; choose **Upload to ACC...** to reopen the selected inspection. Reopening preserves the prepared package and resume identity.

The popup is modal inside the standalone WPF/WebView2 application. Detailed dashboard controls below remain available for inspection and troubleshooting. See [popup specification](../../../specs/19-desktop-upload-popup.md).

## Inspect and prepare a network

1. Start the connector and open the network in WS Pro.
2. Run [export_to_desktop.rb](../../../plugins/infoworks-wspro/export_to_desktop.rb) manually through Run Ruby Script. Toolbar configuration is still queued.
3. Alternatively, choose **Select CSV / INP export** in the connector.
4. Review source identity, recognized node/link counts and warnings.
5. Click **Prepare for ACC** in the selected inspection.
6. Review the result, blockers and package directory. Prepared means locally generated; nothing has been uploaded.

The script locates the debug executable relative to its repository. Set ACC_DESKTOP_EXE before starting WS Pro to use a different build. The old upload_to_acc p1.rb remains a server workflow.

Preparation verifies the saved source checksum and blocks incomplete inspection, missing coordinates/endpoints, duplicate identifiers, non-finite values, coincident endpoints, or non-ASCII text unsupported by the current writer. Supported properties travel into the viewable, but complex fields, link semantics, units/CRS and INP metadata still have limitations.

Each successful preparation creates a new immutable directory with source.csv/source.inp, network.ifc and manifest.json. The manifest records the source request, hashes, file sizes, counts and warnings. Reselecting an inspection restores its last report. Restored reports describe a past preparation; later transfer code must reverify files. Cancel/retry does not modify previous packages.

## Connect Autodesk

Register an APS **Desktop, Mobile, Single-Page App** using the exact callback:

```text
http://localhost:49157/oauth/callback
```

In **Account connection settings**, enter the public Client ID and callback, then **Save settings** and **Connect Autodesk**. Sign in yourself in the system browser. The desktop uses PKCE, requires no client secret, requests data:read for browsing, and adds data:write/data:create only through Enable publishing. Existing read-only sessions must complete this additional consent.

After **Connected: [name]**, use **Load ACC accounts**, select an account/project/top folder, and browse nested folders. The app must be provisioned for the relevant ACC account and your Autodesk user must have access. Successful sign-in alone does not prove folder or write access.

The browser callback message only confirms response receipt. The desktop completes token exchange, verifies identity at the current UserInfo endpoint, and saves an encrypted session. The old userprofile/v1 endpoint returned HTTP 410 and has been replaced.

## Local storage

Root: %LOCALAPPDATA%/CCTech/AccWaterConnectorDesktop/session-<WindowsSessionId>/, restricted to the current Windows user and LocalSystem.

- session.json: local Ruby bridge credential; never share it.
- aps-settings.json: public Client ID and callback.
- autodesk-session.bin: account/tokens protected by Windows DPAPI for the current user.
- autodesk-status.txt: application-authored diagnostic status only; no tokens or provider response bodies.
- exports/: exact received source bytes and inspection receipts.
- packages/: committed source/viewable preparation packages; .partial directories are uncommitted.
- preparation-reports/: latest preparation result per inspection.
- publications/: durable operation journals containing version/storage IDs and transfer outcomes, not tokens or signed URLs.
- webview/: the local browser profile.

The source receive limit remains **64 MiB**. This is not the inherited 2 GB target. Automatic retention/cleanup is not implemented. Preparing a package does not prove complete hydraulic fidelity, ACC translation success, or simulation readiness.

## Verification

```powershell
dotnet run --project connector/tests/Connector.Desktop.Checks -- ./artifacts/desktop-checks
dotnet run --project connector/tests/Connector.Desktop.Checks -- --autodesk ./artifacts/desktop-checks
dotnet run --project connector/tests/Connector.Desktop.Checks -- --prepare ./artifacts/desktop-checks
dotnet run --project connector/tests/Connector.Desktop.Checks -- --publish ./artifacts/desktop-checks
dotnet run --project connector/tests/Connector.Desktop.Checks -- --ui ./artifacts/desktop-checks
```

Evidence: 23 local bridge checks, 34 synthetic Autodesk authentication/discovery checks, 18 local preparation checks, and 16 synthetic publication checks passed. No live ACC writes were performed during these checks. WPF smoke verifies local preparation, bundled UI, safe rendering and account settings. The legacy server builds with its existing Microsoft.OpenApi vulnerability and analyzer warnings.

User screenshot confirms live Autodesk sign-in. ACC project/folder browsing, real-model preparation, live publication, counts/fidelity and clean-machine acceptance remain pending.

See [phase plan](../../../specs/10-phasing.md), [desktop requirements](../../../specs/15-desktop-application.md), [acceptance evidence](../../../specs/16-desktop-acceptance.md) and [publication preparation](../../../specs/17-desktop-publication-preparation.md).

## Publish the prepared model to ACC

1. Select the local inspection and click Prepare for ACC. Resolve blockers and review warnings.
2. Click Enable publishing and complete Autodesk browser consent. This requests data:read data:write data:create; it does not publish anything.
3. Load ACC accounts, select project and top folder, then open a nested folder if required.
4. Choose a stable publication name using letters, numbers, hyphens or underscores. Reusing this name in this folder adds versions to the same named files.
5. Click Publish / Resume to this folder. The native confirmation shows the resolved project/folder, package ID and exact filenames, including whether each adds a version to an existing item. Verify these before confirming.
6. Watch upload progress. The source, viewable and publication record each get a version ID. Use the publication record's exact source/viewable IDs, never matching numeric version numbers or a guess based on latest entries.
7. Translation is submitted separately. Click Check translation to refresh. A successful manifest still needs manual geometry/property review in ACC.

Files: <name>.source.csv/inp, <name>.viewable.ifc and <name>.publication.json. The publication record is committed last. The direct upload limit is 256 MiB per prepared artifact; source reception remains 64 MiB. No multipart/2 GB support is claimed.

If interrupted, keep the same prepared package, publication name, destination and Autodesk identity, then Publish / Resume. Completed file versions are reused. If a version POST outcome was lost, the connector searches ACC versions by the exact storage object ID. Unresolved outcomes stop with Needs reconciliation rather than sending a duplicate. Do not delete the local journal to bypass this gate. Preparing again creates a new package and a different operation, not a resume.

After restart, reselect the saved inspection, its existing preparation report, destination and publication name, then Publish / Resume to recover the result and enable translation status checks. If translation submission failed after publication, resume the published package to retry submission. Cloud versions survive cancellation; there is no automatic cloud rollback or unreferenced-storage cleanup.

Concurrent publication by several desktops is not serialized. Shared approvals/checkouts, independent model catalogue, embedded Viewer, broader import mappings and full fidelity checks remain later work. See [publication specification](../../../specs/18-desktop-acc-publication.md).
## Load from ACC

Open a new, empty WS Pro network and run `plugins/infoworks-wspro/open_from_acc.rb`
(keep the other `.rb` helpers beside it). The script starts or reuses the desktop app
(`ACC_DESKTOP_EXE` overrides its path) and stays running until the import finishes.

1. In the popup, connect Autodesk if needed and choose the ACC account, project, folder,
   publication and exact version.
2. Click **Open in WS Pro**. The connector downloads the source, checks its SHA-256,
   validates the CSV, checks that the target network is empty and matches field types
   against the installed WS Pro schema.
3. If units/coordinates cannot be confirmed automatically, tick the confirmation that
   source and target use matching units, coordinate grid and elevation reference, then
   click **Open in WS Pro** again.
4. Approve the native final confirmation. Ruby claims the job once, runs a trial import
   that is rolled back, then imports and commits, and reads every value back.
5. The popup shows **Committed** with the verified row count. Save the network in WS Pro.

Blockers (unsupported tables/fields, missing structures, non-empty target) appear beside
**Open in WS Pro**; troubleshooting details stay collapsed unless there is a blocker.
Supported tables: nodes, transfer nodes, fixed heads, reservoirs, pipes, pump stations,
pumps, and valve/PRD curves (existing identical target curves are reused).

A cancellation after the claim requests rollback. **OutcomeUnknown** means stop: inspect
the target (`inspect_import_target.rb`) before any retry, and never delete a journal to
bypass the lock. Local records live under `retrievals/`, `downloads/`, `imports/` and
`import-result-<requestId>.json`; no APS tokens reach Ruby. See
[spec 20](../../../specs/20-desktop-acc-retrieval-import.md) for full rules.

WS Pro caches loaded Ruby helpers: fully restart WS Pro after updating any plugin `.rb`
file. In the WS Pro application, Ruby garbage collection ends an open transaction, so
`typed_import.rb` pauses GC for the duration of each transaction.


### Quiet WS Pro export action (2026-09-24)
`export_to_desktop.rb` writes its own status messages directly to `%LOCALAPPDATA%\CCTech\AccWaterConnectorDesktop\logs\export-to-desktop.log` using the companion `quiet_output.rb`. Host stdout/stderr are never reassigned, redirected or closed. Third-party and host output is not intercepted. Routine output does not use WS Pro's Script Output viewer; failures are logged and shown using a native WS Pro message box. No success dialog is added; continue in the desktop popup. If the log cannot be created the action stops with an error dialog. This does not hide/close host windows or guarantee that WS Pro will not create its own output window. Verify that behavior manually in WS Pro 2026.3.1. Retrieval scripts are unchanged. No desktop rebuild is required.


### WS Pro output-file sharing violation
Both Ruby entry points launch the desktop process with child stdin/stdout/stderr redirected to the Windows null device and other descriptors closed. This prevents the long-lived connector from inheriting the script output handles. Parent streams remain untouched. After updating, close any connector started by older code and restart WS Pro before testing auto-launch. This addresses a suspected handle-inheritance cause; a live WS Pro test is required to confirm resolution.


### Configured model context for automatic import checks
Fresh exports contain WS Pro native-unit provenance. Where runtime CRS discovery is unavailable, an administrator can configure verified per-network context in `%LOCALAPPDATA%/CCTech/AccWaterConnectorDesktop/model-contexts.json`:

```json
{"profiles":[{"target":{"databaseGuid":"<actual GUID, lowercase without braces>","networkType":"<actual model type>","networkId":123},"coordinateSystem":"<verified CRS or uniquely named local reference>","elevationDatum":"<verified height reference>","profileRevision":"<configuration revision>"}]}
```

Use actual identities from `session-<id>/wspro-capabilities.json`, never names alone. Configure the original source and intended target separately after checking their actual settings. The profile is explicit configuration, not a live GeoPlan reading; update it whenever the network's coordinate settings change. No default profile is installed. Matching source export metadata and current target profile skip routine technical entry; old exports require re-export or manual evidence.

Readback now runs after commit as well as before it. A post-commit verification failure reports OutcomeUnknown and prevents retries. Ruby waits while the request is active, and exits on blocked/cancelled/completed jobs. Automatic GeoPlan refresh and a real D3-to-D2 import still need live validation.


Target curves: Open in WS Pro accepts targets with no network objects and readable
valve/PRD curve definitions. Curves match by ID and full supported contents; identical
records are reused, missing definitions created, conflicts reported beside Open.
Original curves are fingerprinted throughout the request and preserved across trial
and failure rollback. Restart WS Pro after updating Ruby helpers to clear cached
modules. Actual D5 target content comparison occurs when the updated action runs;
mock checks do not establish live import success. Existing units/CRS checks remain.


### Saved source/target context confirmation
When captured source and live target profiles match, the connector proceeds with
its existing automatic context check. Known unit/CRS/datum conflicts always block.
If metadata is incomplete, the Open popup offers one explicit compatibility
confirmation. Native WS Pro exports do not require typed technical evidence; the
user must verify matching units, grid/origin/scale and elevation reference first.
This records an attestation, not measured settings; it never assigns a projection
or transforms coordinates. Non-native/legacy files still require descriptive evidence.
A remembered attestation is stored locally under `model-context-confirmations`,
bound to SHA-256 of the source, target database/type/ID, both captured contexts,
and Autodesk user/application. It is never shared across changed source bytes,
targets, profiles or accounts. The exact binding is rechecked before preparation
and before/after final confirmation. A stale checkbox cannot authorize another file.
Use **Verify settings again** after any external WS Pro setting changes: missing
live projection access means those changes cannot always be detected automatically.
Existing named network profiles in `model-contexts.json` continue to be included
in new exports by the Ruby helper. Generic pair confirmations are deliberately not
promoted to named export profiles: they do not establish a CRS or datum name.
This change does not itself confirm D6 settings or complete a live import.


### Net2 transfer-node support
`wn_transfer_node` is supported as a distinct node type, requiring `node_id`, `x`,
`y` and `z`. Its IDs participate in cross-type uniqueness and pipe/station endpoint
validation. Installed WS Pro schema matching validates additional populated scalar
values and flags. Transfer nodes are created before dependent links and included
in read-back/count checks, qualification rollback and failure rollback. Original
compatible target curve definitions remain preserved. Unsupported populated fields
still block; no fields are silently discarded to imitate the older web importer.

Acceptance fixture: `D8.source (desktopN2).csv` has 34 ordinary nodes, one transfer
node (ID 1), one tank, 40 pipes and 14 curve definitions. Pipe ID 1 connects 1 to 2.
Source validation must no longer report unsupported transfer tables or missing
endpoints. Unit/coordinate confirmation remains independent. This change does not
recover Net2 demand patterns, transfer inflow schedules or water-quality settings
absent from the CSV, and does not establish complete simulation equivalence.

Manual check: after rebuilding, fully restart WS Pro to reload Ruby helpers. Use a
separate empty test network (not the unresolved D6 target), run `open_from_acc.rb`,
select the D8 publication/version and complete context/final confirmation. Verify
34 nodes + 1 transfer node + 1 tank and 40 pipes, supported properties and unchanged
reused curves. Keep WS Pro and connector open. If an import becomes OutcomeUnknown,
inspect the local diagnostic before any retry; do not clear its journal.
