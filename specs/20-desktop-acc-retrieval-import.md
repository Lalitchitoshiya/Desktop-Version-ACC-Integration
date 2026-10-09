# 20 - Desktop Phase 3: ACC retrieval and WS Pro import

Status: Steps 1-6 implemented with automatic scalar/structured matching, D1 pump/station/curve handling and a combined Open action. Real WS Pro acceptance and Step 7 operator reconciliation remain pending.
Last updated: 2026-09-23
Repository: D:\ACC integration for desktop version
Related: [phase plan](10-phasing.md), [desktop bridge](15-desktop-application.md), [publication contract](18-desktop-acc-publication.md), [upload popup](19-desktop-upload-popup.md).

## Objective and boundaries

Run Load from ACC in an open WS Pro network, select an exact published source version in the desktop application, validate it, explicitly confirm the empty target, import the supported data through Ruby, and report read-back verification. No hosted connector, PostgreSQL, localhost:5000, development-user headers, direct database-file editing or embedded APS client secret.

This document defines the full target workflow. Steps 1-6 are implemented for the explicit mapping below. Ruby imports only after typed preflight, native confirmation and a durable single-use claim. Upload requirements remain unchanged.

### First increment (3A)
- Retrieve sectioned WS Pro CSV sources published by the desktop connector under spec 18.
- Discover publications by browsing accessible accounts/projects/folders and version histories of publication-record items. No separate shared catalogue is assumed.
- Select a particular publication-record version and resolve its exact source item/version and checksum.
- Import only an explicitly mapped, validated subset of WS Pro tables/fields into an empty target.
- Source downloads are read-only cloud operations. Import changes only the confirmed local WS Pro network.
- A clean import means agreement for the declared supported subset, not full native database restoration or simulation readiness.

### Subsequent increment (3B)
EPANET INP import requires a separate field/units/semantic mapping and acceptance fixtures covering pumps, valves, demands, patterns, curves and controls. In 3A, INP publications may be identified but Import must be disabled with an explanation. Never use the legacy script's pump/valve-skipping path as an accepted import.

### Out of scope
Merging or overwriting existing networks; automatic network creation; continuous sync; full database/complex-field reconstruction; shared approvals/checkouts; choosing latest-approved without a verified approval authority; distribution/installers; editing .wspm, .DAT or .wdb files. Intermediate visualization files are not engineering import sources.

## User workflow

1. User creates and opens an empty network in WS Pro and runs open_from_acc.rb.
2. Ruby validates target identity and checks emptiness; it connects to or starts the desktop application, then registers a uniquely identified retrieval request.
3. Desktop opens Load from ACC. Sign-in is requested only when needed; existing permitted user sessions are reused.
4. User selects account, project, folder, publication and publication-record version. Show model name, record version/date, source identity and any known limitations.
5. Desktop downloads the selected record and its exact source version, validates integrity, and stages a bounded local package atomically.
6. Ruby obtains the verified source and performs target-specific preflight using an explicit field/type/dependency mapping. No writes occur during preflight.
7. Desktop shows the source, target, expected counts and omissions. User explicitly confirms import for this request/package/target/preflight combination.
8. Ruby rechecks the active target and emptiness, then applies the plan in a transaction and verifies supported values by reading them back.
9. Desktop shows the result, source/version identity, target and any omissions/errors. Downloaded is never displayed as Imported.

Preparation, browsing, downloading and importing must have distinct progress states. Closing/cancelling the picker before import does not change WS Pro. Multiple requests are queued; an incoming request must not replace another request's target or source.

## Requirements

| ID | Requirement |
|---|---|
| P3.01 | Reuse the current-user/session loopback bridge and startup mechanism. Authenticate every route; reject foreign origins, unexpected hosts and development identity headers. Do not expose local or APS tokens to WebView2, source files or logs. |
| P3.02 | Bind a request to a UUID, Windows session, WS Pro process/client instance, WS Pro version and stable database/network identity. Network name alone is insufficient. If the supported Ruby interface cannot establish/recheck identity, block import until a supported design is validated. |
| P3.03 | Capture the active network before selection; immediately before writing confirm the current active network still has the same identity. Check every relevant model-data table, including reservoirs, fixed heads, pump stations, valves, pumps/curves, demands and controls. Failure to inspect a required table is a blocker, not evidence of emptiness. Document benign system defaults separately. |
| P3.04 | Browse paginated accessible accounts, folders and publication-record item versions through APS Data Management. Use data:read for retrieval; do not require additional write consent. Preserve existing upload authorization without downgrading it. |
| P3.05 | Select an exact publication-record version. Do not assume source, viewable and record share a numeric version number. Do not select a newer source tip if the recorded version is unavailable. |
| P3.06 | Validate record schema 1.0 and required identities against spec 18, resolve the referenced source item/version in the selected project, and verify its item association and supported CSV type. The record's original folder may differ if files were moved; 3A blocks moved/cross-project or ambiguous associations with a clear explanation. |
| P3.07 | Display approval as Not verified unless an authoritative review source is implemented. Publication or successful translation is not approval. Never silently fall back from an unavailable selected version to a draft or another version. |
| P3.08 | Stream source downloads with a 64 MiB maximum; bound record JSON to 1 MiB. Enforce limits on actual bytes even when Content-Length is absent or wrong. Apply network timeouts/cancellation. Validate SHA-256 against the selected record before marking Downloaded. |
| P3.09 | Obtain download locations only through trusted Autodesk API responses for the selected version. Never fetch a URL or filesystem path supplied by the record or WebView2. Use a separate unauthenticated storage HTTP client, disable automatic redirects, and validate supported HTTPS storage hosts/region patterns against documented API behaviour during implementation. APS bearer credentials go only to the intended Autodesk API origin. |
| P3.10 | Persist bytes and a manifest in restricted local storage by request/package ID. Write .partial artifacts then atomically commit verified packages. Recheck integrity before Ruby consumes them. Do not reuse source data after an Autodesk account switch without revalidating access. |
| P3.11 | Preflight the complete source before any target writes. Validate table/header structure, unique identities, references, numeric types, supported units and explicit mappings. Do not generically assign strings to every writable field or silently skip errors. |
| P3.12 | Present every excluded table/field and affected record count. Unsupported populated engineering data blocks 3A import. Only explicitly classified administrative/derived fields may be omitted without blocking; any engineering omission permitted in a later increment requires scoped consent and a Partial result. |
| P3.13 | Confirmation binds the immutable source hash/version, request ID, target identity and preflight-plan hash. Changed selections/plans/targets invalidate confirmation. Ruby may not import from an unconfirmed or expired request. |
| P3.14 | Before transaction commit, verify created IDs, counts, endpoint references and all mapped supported field values. Roll back on required-field, row-write or verification failure. Never commit a best-effort subset and print SUCCESS. |
| P3.15 | Check cancellation before writes and between rows. During import cancellation requests rollback; do not label Cancelled until Ruby acknowledges the result. Treat transaction rollback behaviour as an embedded-WS-Pro validation gate. |
| P3.16 | Persist an import claim before mutation and reject a second claim. Reading status/source must not consume another request. Duplicate request/result messages with identical identity are idempotent; changed content conflicts. |
| P3.17 | If Ruby disconnects/crashes after claiming import or loses acknowledgement around commit, show Outcome unknown. Never automatically reimport into that target. Recover using read-only target verification and an explicit reconciliation result; otherwise require a new empty target and a new user-confirmed request. |
| P3.18 | Report source record/item/version IDs, checksum, target identity, expected/created/verified counts by table and structured omissions/errors. Distinguish Completed, Partial, Failed, Cancelled and Outcome unknown. A zero-row import cannot be Completed. |
| P3.19 | Keep source selection/download separate from import authorization. After app/WS Pro restart, restore download history, but require a new live Ruby target handshake, preflight and confirmation. A stale confirmation never triggers writes. |
| P3.20 | Preserve upload functionality and existing journals. No live ACC writes are required by automated retrieval tests. User-triggered imports may not modify the repository's database files directly. |

## Source support and fidelity policy

The exporter serializes scalar values as text and normalizes commas/newlines; complex objects may be stringified. A valid source checksum proves downloaded-byte integrity, not fidelity to the original native database.

The initial mapping must be implemented as an explicit allowlist and tested against the installed WS Pro Ruby interface. The following is the planned support boundary, not a claim of completed mapping:

| Source data | Phase 3A policy |
|---|---|
| wn_node, wn_fixed_head, wn_reservoir | Candidate supported node types: stable IDs, coordinates and explicitly mapped engineering scalar fields. Any required field not yet mapped blocks that fixture. |
| wn_pipe | Candidate supported pipe type: endpoints, stable suffix/identity, length, diameter and explicitly mapped materials/hydraulic fields. Validate references and parallel-link identities. |
| wn_pst, wn_pump and pump curves | Explicit implementation gate. Pump curves are definitions; stations are spatial links. Preserve required associations and complex performance data before accepting pump-containing sources. Until validated, block rather than drop pumps. |
| Valve types, valve curves, demand profiles, controls, simulation settings and other engineering tables | Require dedicated typed/dependency mappings and fixtures. Populated unsupported data blocks import. They are not silently ignored because they are outside the visualization graph. |
| Nested arrays/structures, bends, curve triplets, demand categories, blob references | Not reconstructable from arbitrary to_s output. Block affected engineering content until the export/import contract provides validated serialization. |
| Flags, derived fields and administrative metadata | Classify each omitted field explicitly; list the rationale and counts. Do not blanket-ignore flags if they carry engineering meaning. |
| Missing units or CRS | Require an explicit supported interpretation confirmed against target settings; never infer actual units from metadata schema defaults. Record assumptions. |
| Unknown populated table/field | Block unless explicitly mapped or classified as harmless metadata. Empty unused sections may be ignored and reported. |
| INP, viewable IFC, native .wspm/database folders | Not accepted as Phase 3A engineering import sources. INP support is Phase 3B. |

For each allowed field document source type/unit, destination field/type/unit, parsing rules, required/default policy and verification tolerance. IDs/enums/text/counts require exact comparison; numerical tolerances must be defined per field rather than one permissive global threshold.

The earlier D1 publication contains pump data. It is not automatically a valid first full-import fixture merely because publication/preparation succeeded. Start with a deliberately bounded fixture and extend coverage explicitly.

## Original bridge contract design (implemented route names in Step 6 below)

All routes require the existing session bearer token and strict request ownership checks. JSON/status limits and polling intervals must be bounded. Do not put secrets in URLs.

| Route | Purpose |
|---|---|
| POST /desktop/v1/retrievals/{requestId} | Ruby registers immutable target intent. Same ID/intent returns existing state; conflicting intent returns 409. Opens/queues the download popup. |
| GET /desktop/v1/retrievals/{requestId} | Owner polls status, selected identities and safe result metadata. Reading has no side effects. |
| GET /desktop/v1/retrievals/{requestId}/source | Owner streams the verified source only when ready; response includes package ID/hash. Never accepts a filesystem path. |
| POST /desktop/v1/retrievals/{requestId}/preflight | Ruby submits target identity, source/package hash, import-plan hash, expected counts, blockers and exclusions. Confirmation is possible only for an acceptable plan. |
| POST /desktop/v1/retrievals/{requestId}/claim | Atomically claim the confirmed request immediately before transaction execution. Require fresh target identity and matching immutable plan/package. |
| POST /desktop/v1/retrievals/{requestId}/result | Ruby records commit/rollback/unknown outcome and verification details. Identical retries are accepted without repeating import. |
| POST /desktop/v1/retrievals/{requestId}/cancel | Request cancellation; state depends on whether Ruby has claimed import. |

UI messages use request IDs and typed actions for selection/download/confirmation. They cannot manufacture a Ruby result or authorize a different active target. Local same-user applications remain inside the trust boundary.

State progression:
Requested -> Selecting -> Downloading -> Downloaded -> Preflighting -> AwaitingConfirmation -> ReadyToImport -> Importing -> Completed.
Blocked/Failed and Cancelled are explicit alternate outcomes. Partial is reserved for explicitly accepted limitations; first increment does not intentionally commit unsupported engineering omissions. OutcomeUnknown is required after an uncertain import commit. Downloaded/preflighted does not imply confirmed.

## Failure and recovery behaviour

| Condition | Required result |
|---|---|
| Not signed in/token expired | Prompt/refresh through existing authentication; no WS Pro changes. |
| No project/folder access or selected version removed | Explain access/not-found; keep exact selection identity, no fallback. |
| Wrong schema/association/hash, unsupported format, size overflow | Block and retain safe diagnostic metadata; never expose partial bytes as import-ready. |
| Download interrupted | Discard/quarantine only that request's partial file; allow a fresh download of the same version. No byte-range resume is required in 3A. |
| Nonempty/changed/unidentifiable target | Stop before writes; require a fresh empty target handshake and confirmation. |
| Unsupported populated engineering content | Show affected tables/fields and block before transaction. |
| Required write/read-back failure | Roll back; Failed only with known rollback outcome, otherwise OutcomeUnknown. |
| Desktop closes during import / commit acknowledgement lost | Retain journal; no automatic retry; reconcile read-only. |
| Cancellation after known commit | Preserve Completed and explain that committed changes were not undone. Do not label the committed import Cancelled. |

## Acceptance checks

Automated tests use synthetic cloud responses and isolated workspaces; Ruby protocol/import tests use mocks plus actual embedded-Ruby acceptance below.

| ID | Evidence required |
|---|---|
| A3.01 | Cold start, existing/minimized window, queued requests and pre-WebView readiness all open the correct request without changing its target. |
| A3.02 | Paginated record-version discovery selects exact source version when source/record version numbers differ and newer tips exist. |
| A3.03 | Missing/ambiguous/moved references, malformed record, cross-project reference, tampered hash and unsupported format block. |
| A3.04 | Streaming size limits, network cancellation, signed-host/redirect rejection and absence of APS tokens on storage requests. |
| A3.05 | Wrong owner/session/request, duplicate intent, conflicting result, account switch and expired confirmation cannot trigger import. |
| A3.06 | Nonempty targets containing only tanks, valves, stations or definitions are rejected; unreadable tables do not pass emptiness. Active-network switch invalidates confirmation. |
| A3.07 | Explicit mapping tests cover IDs, pipe endpoints, parallel links, numbers, units, defaults and allowed metadata exclusions. Populated unsupported pump/curve/control data blocks. |
| A3.08 | Inject field/write/read-back errors and cancellation; verify rollback and truthful result counts. Never report zero imported rows as success. |
| A3.09 | Duplicate claims/results, disconnects before/after commit and restart do not execute an import twice; uncertain outcomes remain visibly unresolved. |
| A3.10 | Regress existing preparation/publication and upload popup behaviour. |

Manual acceptance on WS Pro 2026.3.1:
- Use the embedded Ruby version reported by WS Pro (the observed error trace used Ruby 2.4.0); syntax/library calls must work there. Do not assume modern standalone Ruby features.
- Verify supported database/network identity properties, target emptiness classification, field types and the explicitly confirmed trial/rollback/final-commit sequence on a disposable network before real project use.
- Publish a supported fixture to the designated ACC test folder; record the selected publication/source version IDs, source hash and expected data.
- Run Load from ACC with connector closed, choose that version, inspect preflight, confirm a fresh empty target and verify counts/connectivity/fields after import and reopening the network.
- Test D1 or other richer models against the declared mapping; if complex pump/control data cannot be restored, record Blocked rather than weakening acceptance.
- Demonstrate cancellation and target changes without damaging existing work.
- Record evidence separately from implementation status. Full simulation equivalence is not an exit claim.

## Implementation sequence

1. [x] Define Phase 3 specification, source policy, bridge proposal and acceptance checks (this document).
2. [x] Add Ruby-to-desktop retrieval registration/startup and request ownership (handoff only; embedded WS Pro acceptance pending).
3. [x] Add ACC publication/version picker and read-only discovery (live ACC acceptance pending).
4. [x] Add bounded exact-source download, integrity checks and staging (live ACC acceptance pending).
5. [x] Implement target identity, comprehensive exposed-table emptiness checks and explicit target acknowledgement (embedded WS Pro acceptance pending; final import approval follows preflight).
6. [x] Implement typed CSV preflight/import, evidence, final confirmation, runtime rollback qualification and durable claim/result handling. Real WS Pro acceptance remains Step 8.
7. [ ] Implement read-back comparison, durable outcomes and reconciliation.
8. [ ] Complete automated/real-WS-Pro acceptance and operator documentation.
9. [ ] Specify and implement INP expansion separately (3B).

### Files expected to change in implementation
- plugins/infoworks-wspro/open_from_acc.rb (replace the legacy server workflow).
- Connector.Desktop.Bridge/DesktopBridge.cs and new retrieval state/package services.
- Connector.Autodesk/AccDiscovery.cs and a new read-only retrieval service.
- Connector.Desktop/MainWindow.xaml.cs, a new retrieval controller and download UI assets.
- Connector.Desktop.Checks and Ruby import fixtures/harness.
- Desktop README and acceptance evidence.
- export_to_desktop.rb only if shared startup extraction is justified; preserve its current behaviour.

### Decisions/gates to resolve during implementation
Exact supported WS Pro target identity accessors; scalar/table mapping and dependency order; valid system-default tables in empty networks; rollback/read-back behaviour; units/CRS representation; trusted storage URL patterns; maximum wait/cancellation UX in embedded Ruby. These are implementation gates, not permission to skip validation or claims that APIs already exist.

## Step 2 implementation (2026-09-22)

Implemented POST /desktop/v1/retrievals/{requestId} and owner-scoped GET of the same route. Registration JSON is bounded to 16 KiB; fields are requestId, clientInstanceId, processId, windowsSessionId, networkName, targetHandle and sourceToolVersion. GET requires X-Client-Instance in addition to the session bearer token. Registration validates a live process in the current Windows session. Same-user processes remain within the existing trust boundary; claimed process/client identifiers are correlation, not independent OS authentication.

Persist receipts under restricted retrievals/<requestId>.json. State is HandoffOnly or Cancelled, with importEnabled=false and targetVerified=false. Identical retries return the receipt without reopening it; conflicting intents return 409. Historical receipts do not reopen on application startup. Closing the popup persists cancellation through the trusted WPF controller.

Capabilities expose retrievalHandoff=true and retrievalImport=false. Ruby checks these before registering and returns immediately after acknowledgement. The Ruby object_id targetHandle is invocation-local diagnostic information, NOT a stable database/network identity or permission to import. The script only reads the target name; stable identity, comprehensive emptiness checks, target recheck and long-lived import handshake remain Step 5 gates. No download, claim, preflight, result or HTTP cancellation routes are enabled yet.

Incoming requests are buffered until WebView readiness and queued while another retrieval/upload modal is active. Minimized windows are restored; target text is rendered as text, not HTML. Selection/import buttons are disabled and the current limitation is explicit. Cross-workflow queueing preserves the active modal; no strict global FIFO across upload and retrieval queues is claimed.

Verification: isolated build passed with zero warnings/errors; 16 retrieval protocol checks and 23 existing bridge checks passed. Real WPF/WebView2 checks passed for startup buffering, minimized activation, escaped target text, duplicate suppression, queueing, cancellation and upload coexistence. No live ACC calls or WS Pro writes were made. Embedded Ruby 2.4 execution and real WS Pro launch remain manual acceptance; no standalone Ruby executable was available.

Manual check: close the connector, open a new empty network in WS Pro, run the updated open_from_acc.rb. Expect automatic desktop startup, a Load from ACC handoff popup naming the target, disabled selection/import controls, and a console acknowledgement explicitly stating no download/import. Close request; rerun Ruby to create a new request. If an older connector is running, close it before retrying. This is not Phase 3 completion.

## Step 3 implementation (2026-09-22)

The retrieval popup now browses accounts, projects, top/nested folders, connector publication records and paginated record versions through read-only APS Data Management calls. Only .publication.json items are candidates; names do not establish package validity. Version labels include version number, creation timestamp where available and exact version ID. Confirmation rechecks folder membership and exact version availability without substituting the latest version.

Per-request browsing contexts are bound to the Autodesk user and application. Navigation clears the persisted selection; changing account settings or reconnecting clears browsing context. Account-list warnings remain visible but do not block accounts actually returned by Autodesk; project, folder and version listing warnings still block selection. Unlisted account IDs remain rejected. Selected receipts use PublicationSelected and contain ClientId, UserId, HubId, ProjectId, FolderId, ItemId, VersionId, ItemName, VersionNumber and CreatedAt. ImportEnabled and TargetVerified remain false. Ruby accepts HandoffOnly or PublicationSelected acknowledgements and returns immediately. This selection is the publication-record version; resolving its exact source version, package validation, approval evidence and download remain Step 4/later work.

Verification: 16 picker, 16 retrieval, 34 authentication and 16 publication checks passed against synthetic endpoints. Real WPF/WebView checks passed, including selecting an older record version, ignoring stale responses, clearing selections, disabled download/import and existing upload/retrieval coexistence. Build passed without warnings/errors. No live ACC requests or WS Pro writes were made.

Manual Step 3 check: run open_from_acc.rb in WS Pro, connect Autodesk if needed, load accounts, select project and folder, choose a connector publication and exact record version, then click Use selected version. Confirm the displayed exact version ID. Download/import must remain disabled. Close request cancels it; rerun Ruby for a new request. Live ACC and embedded Ruby acceptance remain pending.

Step 3 correction: the connected button now reads Reconnect Autodesk and popup status always reflects account messages. Regional/account discovery warnings no longer disable returned accounts. Verified by 17 synthetic picker checks and WPF popup regression checks; live user verification remains pending.

## Step 4 implementation (2026-09-22)

After Use selected version, Download and validate source rechecks the current request/account and exact record selection. It resolves the selected record through project-scoped item/version endpoints, checks version-to-item and item-to-folder relationships, and obtains storage identifiers from the API, never from record-supplied URLs. The record must use schema 1.0 and conversionMethod v4, valid package/export UUIDs, unambiguous source/viewable identities and SHA-256 values, and the selected hub/project/folder. Duplicate JSON properties are rejected. Renamed, moved or cross-project associations block this increment. Source and viewable exact versions are both checked; only the CSV source bytes are downloaded. INP remains unsupported with explicit guidance.

API metadata and publication JSON are bounded to 1 MiB. Source bytes stream with a 64 MiB limit, enforced on actual bytes even without a truthful Content-Length. Empty/truncated downloads, redirects, malformed records, missing versions, hash mismatch and cancellation cannot produce an accepted package. The operation has a five-minute deadline; APS calls retain their 60-second timeout. Cancel operation stops the active download; retry starts a fresh download of the same selected version, never a latest-version fallback or byte-range resume.

Storage uses GET /oss/v2/buckets/{bucket}/objects/{object}/signeds3download?useCdn=false, accepting complete single-URL responses only. Supported hosts are HTTPS AWS S3 endpoints (global or regional, virtual-hosted or path-style) under amazonaws.com, without user information, fragments or non-443 ports. CDN/other hosts fail closed. The separate storage client has no APS bearer headers/cookies and follows no redirects. Reference: https://aps.autodesk.com/blog/data-management-oss-object-storage-service-migrating-direct-s3-approach and https://github.com/autodesk-platform-services/aps-directToS3 . Additional regional/CDN forms require validation before support.

The restricted workspace stores downloads/<retrieval-request-id>/<download-id>/{source.csv,publication.json,manifest.json}. Each attempt writes a generated .partial directory, verifies SHA-256, then atomically renames the directory. Failed attempts clean only their own generated staging files. Interrupted application termination may leave a .partial directory, which is never recognized as a verified package. The manifest records user/client/selection, publication package identity, exact source version, hash and size; no tokens or signed URLs are persisted. Retries create distinct attempts. Receipts persist Downloaded and a download summary with importEnabled=false and targetVerified=false. Changing selection clears active download readiness; historical files are not reused. Rechecking persisted source integrity before Ruby consumption remains mandatory when that later route is implemented. No source delivery/import endpoint is exposed in Step 4.

Verification: 24 synthetic download checks, 17 picker checks, 16 retrieval protocol checks and 16 publication regression checks passed. WPF/WebView checks verify selection enables download, busy controls prevent concurrent downloads, exact source identity appears on success, and import stays disabled. Build passed without warnings/errors. Live ACC downloads and embedded WS Pro execution remain manual acceptance; tests made no live cloud calls or WS Pro writes.

Manual check: run open_from_acc.rb, choose D1's publication record/version, click Use selected version, then Download and validate source. Expect Downloaded and checksum verified, source version ID, byte count and SHA-256. This establishes package integrity only, not engineering field support or import readiness. D1 pump data still requires the later typed preflight. No network rows should change; Import remains disabled. Repeat with cancellation and an unsupported INP publication to verify clear blocked/cancelled status.
## Step 5 implementation (2026-09-22)

Ruby captures a baseline identity using WSApplication.current_database.guid and current_network.model_object.type/id, then enumerates current_network.table_names and row_objects(name).length. These documented API members are the chosen adapter; availability in the installed WS Pro 2026.3.1 UI requires live acceptance. No name, object_id, file path or inferred GUID fallback is accepted. Identity and table enumeration are rechecked after each snapshot. Reference: https://boards.autodesk.com/infowater/items/infoworks-ws-pro-exchange-api .

Every exposed table is counted, not just nodes and pipes. Missing/unreadable counts, changed schema, duplicate names, unavailable identity or any populated table block target acknowledgement. wn_node and wn_pipe are minimum schema checks; the baseline enumeration must match each fresh enumeration. No system-default exemptions are currently validated. Populated defaults are reported as blockers until explicitly classified. Separate control objects or scenarios outside this model-network adapter are not authorized for mutation; subsequent typed preflight must block unsupported content and define any expanded target identity before writing it.

The updated Ruby action stays active for up to 15 minutes, polling every 500 ms. Desktop advertises retrievalTargetCheck=true. Owner-scoped GET/POST /desktop/v1/retrievals/{id}/target-check use the existing loopback token and X-Client-Instance. POST JSON is bounded to 64 KiB; initial registration retains the 16 KiB limit. Challenges are in-memory, expire after 60 seconds and bind a random check UUID to the downloaded attempt. The first answer wins; completed/cancelled challenges cannot replay. Existing same-user trust limits still apply: this is not independent OS attestation of the Ruby process.

After download, Check and confirm empty target rehashes local source bytes, requests a live snapshot and shows a native Yes/No dialog (default No) containing source model/version/hash and target database/type/ID plus table count. On Yes it obtains a second fresh snapshot and rehashes the source before persisting TargetReview. Changes, refusal, timeout or cancellation cannot authorize import. Close request cancels the request and ends Ruby polling; a completed acknowledgement also ends the handshake. Rerun Ruby for a new session after acknowledgement or the 15-minute deadline.

This is deliberately a target acknowledgement, NOT final import authorization. A preflight-plan hash cannot exist until Step 6. Receipts remain Downloaded with importEnabled=false and targetVerified=false; TargetReview contains source hash/version/download ID, stable target identity, checked/expiry timestamps and a scope explicitly excluding import. The two-minute expiry bounds the historical acknowledgement; no consumer currently treats it as authority. Selection changes or cancellation clear it. It is not restored as actionable UI state after restart/account changes. Later import must perform a new live check, source-integrity check and explicit confirmation bound to the completed preflight plan as required by P3.13. Never repurpose this acknowledgement as permission to write.

Verification: 28 target-policy/bridge checks, 24 download checks and 16 retrieval regression checks passed. WPF/WebView checks verify the target button enables only after download, disables while busy, displays acknowledgement and never enables Import. Normal/isolated builds pass. No standalone Ruby executable is available: embedded Ruby syntax/execution, actual identity accessors, table coverage/default classification and the native confirmation interaction remain manual acceptance. No live WS Pro data was modified.

Manual Step 5 check: close the old connector; open a new empty WS Pro model network and run the updated open_from_acc.rb (keep target_inspection.rb beside it). Leave the Ruby action running. Select/download the source, click Check and confirm empty target, review the native source/target dialog and choose Yes. Expect a fresh second check and Target acknowledged, with Import still disabled. Test a nonempty network (including one with only a reservoir/valve/station/definition), a missing identity accessor and a declined confirmation; each must block or remain unacknowledged. Do not remove defaults to force a pass; record reported tables for classification. Completing target checks does not establish D1 pump-data import support.
## Step 6 implementation (2026-09-22)

Step 6 is implemented for the explicit wspro-node-pipe-v1 subset. Real WS Pro acceptance remains Step 8; this does not establish full-model restoration or simulation equivalence. The historical Step 2-5 notes above describe those earlier increments.

### Source and target preflight

Run engineering preflight rehashes the downloaded CSV and reports structure, counts, typed values, references, blockers and exclusions. It remains read-only. Limits are 64 MiB source, 1 MiB per line, 100,000 rows and 2,048 distinct issues. Unknown populated tables or fields block, including flags and zero values. Empty fields/sections are reported as exclusions. Missing required fields, duplicate identities, invalid/nonfinite values, nonpositive dimensions and missing endpoints block.

| Table | Required fields | Destination types and comparison |
|---|---|---|
| wn_node | node_id; x, y, z | String identifier; finite Double coordinates/elevation; exact read-back. |
| wn_pipe | us_node_id, ds_node_id, link_suffix; length, diameter | String identity components; positive Double dimensions; exact read-back. |

No defaults, units conversion, coordinate transformation or engineering-field omissions are applied. Ruby verifies the installed field names and WSFieldInfo.data_type exactly. Different installed types require an explicit mapping revision. Pump/station/curve, reservoir, fixed-head, demand, control and other populated unsupported data still block. D1 remains an unsuitable full-import fixture under this mapping.

Because legacy CSV lacks unit/CRS metadata, source-only preflight reports units_crs_unverified. Before Prepare typed import, the user must describe native-unit and matching coordinate-system/elevation-datum evidence and explicitly attest it applies to this source and target. This is user-supplied evidence, not automatic discovery or independent validation. The evidence is bound to the downloaded source and target and shown again in the final native confirmation. Do not guess units from schema defaults.

Prepare typed import requires a fresh Ruby target snapshot and creates a source/plan/account/target-bound job. Ruby receives exact bytes, independently checks hashes, validates types/references/transaction methods and checks every exposed table is empty. It returns Ready or Blocked. Ready expires after two minutes and does not authorize writes.

### Confirmation and execution

Import into WS Pro checks the source and target again, then shows a native confirmation with source version/hash, expected count, target database/type/ID, units/CRS evidence and the trial rollback procedure. Declining cancels the unclaimed job. Confirming triggers another live target check before issuing a short-lived Confirmed state.

Ruby acquires one durable execution grant. After the claim it:
1. Rechecks identity/emptiness and creates nodes before pipes in a trial transaction.
2. Reads back identities, all mapped values and table counts, then rolls back and verifies all tables are empty.
3. Repeats creation and verification in a fresh transaction and commits only if checks and cancellation tests pass.

The trial is explicitly disclosed and authorized by the final confirmation. It qualifies read-back/rollback on the installed adapter for this operation; it does not replace disposable-network acceptance. No guessed transaction_end fallback is used. Failures attempt rollback and verify restoration. Uncertain begin/rollback/commit outcomes cannot be treated as safe success. Missing transaction methods block before mutation.

### Implemented bridge and durable state

Every route requires the current loopback bearer credential plus X-Client-Instance ownership. APS tokens never reach Ruby.

| Route below /desktop/v1/retrievals/{requestId} | Behaviour |
|---|---|
| GET /import-job | Safe job state/hash/target/result metadata; may be null before download/preparation. |
| GET /import-source/{jobId} | Exact bounded source for an active matching job; no caller-controlled path. |
| GET /import-plan/{jobId} | Exact UTF-8 typed plan, maximum 32 MiB; independently hashed by Ruby. |
| POST /import-preflight | Bounded 64 KiB report with matching hashes, fresh target and blockers. |
| POST /import-claim | Persist a single claim before returning execute=true. Duplicate claims return execute=false. |
| POST /import-result | Bounded claim-bound outcome; identical retry is idempotent, conflicting result rejected. |

Cancellation is a trusted native controller operation, not an unprotected HTTP endpoint. The Step 5 acknowledgement never grants import permission. The general retrieval receipt keeps importEnabled=false; per-job confirmation and a one-time grant are the authority. Capabilities add retrievalImportProtocol=true.

Job states: Preflighting -> Ready -> Confirmed -> Claimed -> Committed / RolledBack / FailedBeforeWrite / OutcomeUnknown. Blocked and pre-claim Cancelled are alternate states. A zero-row or inconsistent verified-count Committed result is rejected.

Journals live at imports/<requestId>.json, written through a flushed .partial file and atomic replacement. The journal binds exact source version/hash, plan bytes/hash, request/download/boot/account identities, target, evidence, claim and result. Ruby also saves import-result-<requestId>.json before sending the result. No result retry repeats model writes.

Cancellation after claim requests rollback and preserves the claim until Ruby reports an outcome. A bounded wait without a result becomes OutcomeUnknown. A connector restart invalidates unclaimed jobs and marks unresolved claims unknown when read. Same-target unresolved claims prevent a new execution grant. Never delete journals or repeat an uncertain import to bypass this lock. Step 7 still owns the operator reconciliation/history workflow and post-restart read-only comparison; Step 6 supplies the required durable exclusion and truthful outcomes.

The Ruby action polls for up to 15 minutes before execution and remains active through the transaction. The native import wait is bounded to ten minutes; cancellation gives Ruby a further bounded window to acknowledge rollback. Close the request and rerun the action after a pre-claim expiry. After a claim, inspect the recorded outcome before starting another request.

### Verification and manual acceptance

Passed: 31 import coordinator checks; 32 source preflight checks; 28 target checks; 24 download checks; 16 retrieval checks; WPF/WebView2 checks including evidence gating, Ready enabling Import and edited evidence disabling it. Twelve Ruby transaction and six worker checks ran in an isolated host using the installed Ruby 2.4.3 runtime with mock networks/transport. They cover rollback, ineffective/missing rollback, write/read-back/type errors, cancellation, uncertain commit, source tampering and no duplicate execution. These are not real WS Pro transaction acceptance.

Manual sequence:
1. Open a disposable empty WS Pro network. Keep open_from_acc.rb, target_inspection.rb, typed_import.rb and import_worker.rb together and run open_from_acc.rb.
2. Select an exact publication version and Download and validate source.
3. Run engineering preflight. Use a fixture containing only the documented supported fields. Do not strip real model data merely to force a pass.
4. Verify actual native units and matching CRS/datum, enter evidence, check the attestation and choose Prepare typed import.
5. When Ready, choose Import into WS Pro, inspect the native confirmation and authorize the disclosed trial and final import.
6. Verify the Committed result, counts, connectivity and mapped values in WS Pro; save and reopen the disposable network. Test failures/cancellation separately before real project use.

No live ACC writes or real WS Pro network mutations were performed during implementation.

## Step 6 update — automatic scalar matching (2026-09-23)

The active mapping contract is now `wspro-schema-scalars-v2`; the v1 field allowlist described in the earlier implementation notes is superseded. This update changes the desktop import path only, not ACC publication/download or the CSV exporter.

- C# validates section/header structure, required identity/geometry fields, unique node identities across node types, pipe references and source integrity. It preserves every additional populated field as a candidate, including flags and zero values, rather than rejecting unfamiliar field names.
- Supported object creation/dependency contracts are `wn_node`, `wn_fixed_head`, `wn_reservoir` and `wn_pipe`. This table boundary is intentional: generic table names alone do not establish dependencies for pumps/stations/curves. Fixed heads and reservoirs require node_id/x/y; nodes additionally require z; pipe identity/dimensions remain required.
- During Prepare typed import, Ruby matches each candidate name against `net.table(name).fields` and `WSFieldInfo.data_type`. String and Flag remain text; Boolean accepts explicit true/false, 1/0, yes/no or y/n; Short/Long use bounded integer conversion; Double/Single use finite numeric conversion. Single is normalized explicitly to its destination precision. Invalid syntax, overflow and numeric underflow block. Unknown fields/types, Date, GUID, arrays and structures are reported as unsupported rather than silently skipped.
- The destination schema fingerprint is retained by the Ruby worker and rechecked before claiming an import. Converted values are rebuilt deterministically from the immutable, hashed source-bound plan; no manual field mapping is requested.
- A scalar schema type does not prove writability. The explicitly authorized trial transaction verifies actual assignments and read-back. Flags are assigned after principal fields. Read-only/rejected assignments name the table/field, trigger rollback, and must pass empty-target restoration before a RolledBack outcome is recorded.
- Compatibility errors identify table, field and affected row count (bounded to 127 distinct diagnostics). Unknown populated fields are not classified as harmless. Empty cells remain explicit exclusions because the legacy CSV cannot distinguish null from empty.
- Required target identity/emptiness checks, units/CRS evidence, single-use claims, cancellation, trial rollback, final verification and uncertain-outcome locks remain in place. This is scalar reconstruction, not proof of full hydraulic simulation equivalence or validation of every optional foreign-key relationship.

D1 is still expected to block on populated pump/station/curve tables and structured data. This update removes the hard-coded scalar-field restriction; it does not recreate structured information already lost by the exporter's `to_s` serialization.

Verification: 32 C# source preflight, 31 import coordinator and 28 target checks; 12 Ruby transaction, 6 worker and 24 scalar-schema checks. Tests cover scalar conversion, flags, zero/false preservation, missing fields, unsupported types, overflow/underflow, schema changes, rejected setters/rollback, and reservoir/pipe dependency order. Real WS Pro acceptance remains a separate disposable-network check.

Schema API reference: [Autodesk WS Pro Exchange API](https://boards.autodesk.com/infowater/items/infoworks-ws-pro-exchange-api). Supported field data types come from its WSFieldInfo section; writability is tested transactionally rather than inferred from an undocumented schema property.

## Step 6 update — structured records and Open in WS Pro (2026-09-23)

Current contract: `wspro-structured-v3`. This supersedes the v2 scalar-only restriction for the supported D1 tables. Installed WS Pro acceptance is still required; mock tests do not establish complete simulation equivalence.

### Verified legacy-source limitation

Inspection of the actual 46,010-byte D1 source found literal `#<WSStructure:0x...>` cells in pump triplets, station pump lists, demand-related structures and valve/pressure-reducing curves. These are object descriptions, not serialized records. Source preflight now reports `source_structure_missing` with the exact field and an instruction to re-export the original network. Do not reconstruct guessed curves or infer an empty collection from a pointer description.

### Export and import contract

`csv_values.rb` preserves arrays and structures as `CCTECH_JSON_V1:` plus strict Base64-encoded JSON inside the existing sectioned CSV cells. Arrays carry a kind and values; structures carry a kind and rows keyed by the actual child field names. Delimiter/newline-containing text is encoded as a scalar value. Scalar columns remain compatible with the existing CSV convention. Nil cells retain the legacy blank convention.

The exporter enumerates structure child metadata and actual row contents recursively; it does not call to_s on collection objects. Unreadable/unsupported values abort export with a table/field error instead of becoming silent blanks. Keep csv_values.rb beside export_to_desktop.rb and typed_import.rb.

The importer checks destination child schemas, converts their scalar types, sizes structures with length=, assigns child records and calls structure.write before row.write. Numeric arrays support the new encoding and safe parsing of legacy numeric bracket/semicolon arrays; no eval is used. Limits include four levels of structure nesting, 100,000 entries per collection, existing 1 MiB source-line and 64 MiB source limits. Unknown types, incompatible child schemas, read-only destination metadata and malformed/missing structure records block. Setter and deep read-back failures roll back.

Supported identities now include:
- wn_node, wn_fixed_head, wn_reservoir: node_id.
- wn_pipe and wn_pst: upstream/downstream node IDs and link_suffix.
- wn_pump: id, with nonempty structured triplets.
- wn_valve_curve and wn_prd_curve: curve_id, with nonempty structured curve records.

Definitions are created before nodes and spatial links. Pump station pumps must include pump_curve_id values resolving to supplied pump definitions. Nodes must resolve before any spatial link. Every imported scalar, array element and structured subfield is compared after write. Existing target emptiness/identity checks, evidence, trial rollback, single-use claim, cancellation and unknown-outcome protection remain mandatory. Other model/control tables and optional relationships without dedicated validation are not claimed as supported.

API references: [WSStructure and WSFieldInfo](https://boards.autodesk.com/infowater/items/infoworks-ws-pro-exchange-api), [pump data](https://help.autodesk.com/cloudhelp/2025/ENU/WSPro-Help/files/GUID-EABD72A1-0733-48B0-AEFF-969D142084A6.htm), [station pump references](https://help.autodesk.com/cloudhelp/2025/ENU/WSPro-Help/files/GUID-EA8BDA5F-75DA-4CA8-93C6-B0C194077FDC.htm).

### User workflow

Run open_from_acc.rb in an open empty test network -> popup -> account/project/folder/publication/version -> **Open in WS Pro**. One native action selects the exact version, downloads if needed, verifies the checksum and performs source preflight. If blocked, Details opens with the blockers. Empty source fields are explicitly labeled informational exclusions.

When source/target units and coordinates cannot be established from the package, the context section opens for verified user evidence; Open continues after that evidence is supplied. Ruby validates the destination and returns readiness internally, followed by the existing native final confirmation. No writes occur merely by selecting a file or clicking Open before confirmation. Individual download/preflight/prepare/import controls remain inside Details for troubleshooting; they are not the primary workflow.

A repeated Open can reuse the same verified local download for the same source/account. It never reuses a previous execution grant. Declined confirmation records cancellation; completed or uncertain claims cannot be executed again.

### Verification and next manual check

Passed: 32 source preflight, 31 import coordinator, 25 preparation, 16 publication regression checks; WPF tests exercise the Open command's selected-version binding and busy controls. Ruby mock tests include 12 transaction, 6 worker, 23 scalar and 11 structured checks. Structured checks cover export contents, text preservation, pump/station/curve/array creation, dependency order, deep read-back rollback, missing references and legacy/malformed cells. No live ACC upload or WS Pro mutation was performed by these tests.

For D1: run the updated export_to_desktop.rb on the ORIGINAL complete WS Pro source and publish a new version through the existing upload workflow. Then open a disposable empty target, run updated open_from_acc.rb, select the NEW publication version and use Open in WS Pro. Inspect native field compatibility, structures, connectivity and persisted values in WS Pro before accepting the real adapter. The old publication remains blocked because its missing structure contents cannot be recovered.


### Single-action retrieval popup (2026-09-23)

This supersedes the earlier individual diagnostic controls. Run `open_from_acc.rb`, choose the ACC organization, project, folder, publication and exact version, then click **Open in WS Pro**. This is the only model-opening action. Remove Use selected version, Download and validate source, Run engineering preflight, Check and confirm empty target, Prepare typed import and Import into WS Pro from the UI, including expanded details.

The desktop orchestrates selection, verified download, source validation, live empty-target checks, schema compatibility, final confirmation and the transactional Ruby import. Opening details is read-only and shows progress, actual blockers and separately collapsed informational empty-field exclusions. Source/target unit and coordinate evidence is requested when unavailable; do not infer compatibility or bypass blockers. After supplying missing context, the user continues with the same Open in WS Pro action. A final confirmation remains before writes. Success is shown only after verified commit; cancellation, rollback and uncertain outcomes remain reported distinctly.

Acceptance: exact selected versions are preserved; no individual step buttons exist; Open locks during execution; automatic progress and actionable errors are displayed safely; supplied context reaches the combined action; successful imports display the committed result. Existing import/rollback checks remain applicable. Real WS Pro import acceptance is still required.


### Idle import polling contract
Before an import job exists, the authenticated owner-scoped GET import-job endpoint returns HTTP 200 with application/json and literal `null`. Ruby keeps waiting without writes. For older desktop builds, an empty successful body is accepted only on this read-only poll. Malformed/non-object jobs fail with a route-specific diagnostic; claim responses remain strict and are never replayed. Regression checks cover the real HTTP body and Ruby idle polling followed by a normal import job.


### Empty structured fields
A structure with a verified zero length is serialized as an explicit empty structure even when child metadata is unavailable. The importer may accept this empty structure without child metadata, retaining its existing writability, transaction and readback checks. Populated structures still require child metadata; no records may be silently discarded. Export serialization failure occurs before desktop handoff and must explicitly distinguish this failed request from any earlier prepared upload.


### Minimal picker UI (2026-09-24)
Normal opening displays selection controls and Open in WS Pro. Technical details are hidden unless actual data blockers occur. Empty-field exclusions are recorded in the local preflight.json instead of rendered in the popup. Missing verified units/CRS reveals a compact conditional settings confirmation, not an apparent import failure. No automatic metadata matching is claimed: current exports lack that metadata, and reliable source/target coordinate access remains to be implemented and validated. Existing checks and final import confirmation remain enforced.


### Native context and completion qualification (2026-09-24)
Fresh exports carry a bounded first-line `## cctech-context=` base64 JSON record with unitMode `wspro-native`. Coordinate system and elevation datum remain unknown unless explicitly configured per exact database/network identity in `%LOCALAPPDATA%/CCTech/AccWaterConnectorDesktop/model-contexts.json`. Profiles require coordinateSystem, elevationDatum, profileRevision and target (databaseGuid, networkType, networkId). This is deployment-supplied evidence, not an automatic reading of GeoPlan projection. Profile changes must accompany any actual coordinate-setting change. No profiles are provisioned with guessed values. Older exports still need manual evidence or re-export.

Exact matching nonempty source/target profiles allow the normal evidence form to be skipped. Live target reports refresh the profile at every pre-import target check. Mismatches retain manual review. Existing final confirmation and transactional checks remain.

The importer reads back geometry and supported properties again after commit. Mismatch after commit reports OutcomeUnknown and never retries or attempts rollback. Terminal import results disable Open. Ruby exits for blocked/cancelled as well as completed import jobs; the arbitrary 15-minute picker wait is removed so the request owner controls its lifetime. Connection errors still terminate the action.

Live acceptance remains incomplete: native computer-use transport was unavailable during implementation. D2 is the user-designated empty target; source/target projection and height datum are not yet confirmed. `wspro-capabilities.json` records read-only refresh/coordinate method names from the installed runtime; no guessed UI API is invoked. Automatic GeoPlan refresh is pending verified runtime support. No actual WS Pro rows have been written by this implementation session.


### Compatible target curve definitions
An import target must contain no network objects. Existing `wn_valve_curve` and
`wn_prd_curve` definitions are permitted only after full readable content inspection.
The Ruby snapshot fingerprints all fields and ordered structured points, sorted by
curve ID; the desktop rejects a changed baseline throughout preparation and claim.
Source definitions match by table and ID, then by destination-typed contents:
identical definitions are reused, missing definitions created, conflicts block with
table, ID and differing field names. Populated target-only fields are conflicts.
Built-in definitions (`user_defined=false`) may have empty point collections.
Other original target definitions remain untouched. Qualification rollback and
failure rollback must restore the exact original baseline, not an empty database.
Final verification checks source rows and preservation of all original curves;
created and reused counts together equal verified source counts. Blockers appear
beside Open in WS Pro; detailed reports remain available for troubleshooting.
Mock tests do not establish live WS Pro acceptance. D5 live validation is pending.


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


### Uncertain rollback diagnostics
Import failures retain stage/table/key/field, original exception, rollback exception,
pre-import table baseline and read-only post-failure snapshot in the local Ruby result.
The desktop receives a bounded actionable message and preserves OutcomeUnknown.
`inspect_import_target.rb` reads the active target and compares table counts and
original curve fingerprints with matching unresolved journals. It writes only a
local diagnostic report; it never commits, rolls back, deletes rows, clears locks
or authorizes a retry. Matching observations do not establish all transaction state
or recover exception details discarded by an older build. Live investigation needed.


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


### WS Pro UI transactions and Ruby garbage collection (2026-09-29)
In the WS Pro 2026 UI (not WSProExchange), a Ruby garbage collection while a network
transaction is open ends that transaction and discards its rows; subsequent writes
fail with "objects may only be added/updated when a transaction is active" and
rollback reports "no active transaction". Failure points are therefore random and
depend on allocation volume (HTTP polling, JSON, read-back). Evidence: `transaction_probe.rb`
in the UI failed on forced `GC.start` after one row and on per-row HTTP after 15 rows;
`replay_plan_probe.rb` replaying the D8 plan without the connector failed at row 1.
The same plan commits under WSProExchange.

The importer therefore runs a full collection immediately before each
`transaction_begin` and keeps GC disabled until that transaction is rolled back or
committed (including failure rollbacks), then restores the previous GC state. No
explicit GC may run inside a transaction. Memory is bounded by the existing 100,000-row
limit. Mock checks assert GC is paused during every transaction write and resumed
afterwards; UI acceptance uses the `fix_importer_like_gc_paused` probe trial and a
fresh D8 import after restarting WS Pro to reload helpers.

Live result (2026-09-29, WS Pro 2026 UI, after the GC fix): Load from ACC of the D8
publication into new empty network D14 (request 5848e5a6-7983-4e18-a40c-4f529f95b132)
reported Committed with 90 verified rows: created 1 transfer node, 34 nodes,
1 reservoir, 40 pipes; reused 6 valve and 8 PRD curves. Persistence after save/reopen
is recorded separately. Earlier D6/D9 OutcomeUnknown journals remain unresolved (Step 7).


### Protocol cleanup (2026-09-29)
- Capabilities now return only the flags Ruby reads: `retrievalHandoff`, `retrievalTargetCheck`
  and `retrievalImportProtocol` (all true). `localInspection`, `maxBytes`, `accConnected` and the
  obsolete `retrievalImport=false` were removed. `open_from_acc.rb` reuses the capabilities
  fetched during connection instead of requesting them twice.
- `GET /desktop/v1/exports/{id}` and `GET /desktop/v1/retrievals/{id}` were removed; no Ruby
  script used them. Receipts remain owner-checked inside the desktop process.
- The import-job poll no longer accepts an empty body; only literal `null` means "no job yet".
  An empty or malformed body fails without writes.
- `ImportPlan.ImportEnabled` was removed; import authority is the per-job confirmation and claim.
- Semicolon-separated numeric arrays are still parsed: desktop exports before `CCTECH_JSON_V1`
  used that form and such publications remain in ACC.


### One-click Open in WS Pro (2026-10-06)
For a WS Pro-native export loaded into a WS Pro target (both contexts `wspro-native`,
no known unit/CRS/datum conflict), the settings confirmation is recorded automatically
("values copied unchanged into an empty WS Pro target") and the native final
confirmation dialog is removed: clicking **Open in WS Pro** is the user's confirmation.
Identity/emptiness and context binding are still re-checked live immediately before
the job is confirmed; the single-use claim, trial rollback, read-back verification and
OutcomeUnknown protection are unchanged. Legacy or non-native sources still require the
settings confirmation. A committed import shows "✓ Imported". This supersedes the final
confirmation requirement in P3.13 and the Step 6 notes for native sources.
