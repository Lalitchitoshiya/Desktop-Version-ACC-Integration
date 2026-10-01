# ACC Water Connector — Current Implementation and Project Record

> **Note (2026-09-29):** the hosted server described below (Connector.Api, PostgreSQL, localhost:5000, upload_to_acc/download_from_acc scripts) has been retired and removed. The current product is the desktop connector; see specs 15-20.

Date: 7 September 2026  
Baseline: branch `ACC-viewer-in-connector`, commit `20cb76c`  
Audience: project team, reviewers, managers, and developers

## 1. Purpose and evidence

This document records what has been built to connect InfoWorks WS Pro with Autodesk Construction Cloud (ACC), how it works, and what remains. It is based on the current source code, repository specs, and the reported development/demo history.

“Implemented” means code exists in this baseline. It does not mean production-ready or complete hydraulic fidelity. Historical sample checks and user demonstrations are identified separately from checks performed today. Earlier branch experiments are not assumed to exist here.

The older connector and Ruby READMEs contain stale Phase 1 statements, obsolete script names, and overly broad round-trip claims. Use this document for current implementation status; the specs remain the requirements record.

## 2. Problem and intended value

Distributed water modelling teams exchange local files and shared-drive copies, making it difficult to identify the latest approved model, avoid conflicting edits, track responsibility, or share useful information with BIM teams.

The connector provides a shared model/version catalogue backed by ACC file storage, desktop upload/download scripts, review and checkout controls, and browser visualization of a generated IFC companion.

Expected business benefits are less manual file handling, clearer review accountability, easier access to model properties, and reduced dependence on having WS Pro installed just to inspect the exported network. These benefits have not yet been quantified in a production deployment.

## 3. Architecture and technology

```text
InfoWorks WS Pro
  Ruby toolbar actions / scripts
          |
          | HTTP requests: source upload, catalogue lookup, download request
          v
ASP.NET Core Connector API <------ Browser dashboard
  |       |                            |
  |       +-- PostgreSQL               +-- Embedded Autodesk APS Viewer
  |           catalogue, versions,             |
  |           reviews, checkout, audit        | authorized derivative requests
  |
  +-- APS authentication
  +-- ACC Data Management / OSS storage
  +-- CSV or INP -> NetworkGraph -> DXF and IFC
  +-- APS Model Derivative -> SVF2 ----------- Autodesk derivative services
```

| Component | Current implementation |
|---|---|
| Desktop integration | Ruby running inside InfoWorks WS Pro |
| Connector | C#, ASP.NET Core, .NET 10 |
| Database access | Entity Framework Core and Npgsql |
| Database | PostgreSQL; local PostgreSQL 18 service used for this setup |
| Dashboard | HTML, CSS, vanilla JavaScript |
| Dashboard schematic map | SVG rendered from network data |
| Interactive model viewer | Autodesk APS Viewer JavaScript SDK |
| Source exchange | Sectioned WS Pro CSV; limited direct EPANET INP support |
| Visualization companions | DXF schematic and IFC4 |
| Translation | APS Model Derivative, SVF2 output |
| Development identity | X-Dev-User header and seeded project roles |
| Autodesk authorization | APS application/user token service |

The PostgreSQL database stores workflow information and references to ACC files. ACC stores uploaded source and companion files. The IFC is a visualization representation, not a replacement hydraulic database.

## 4. Implementation status

| Capability | Current status and boundary |
|---|---|
| Upload WS Pro network to ACC | Implemented through Ruby and Connector API |
| Project/model selection | Registered connector catalogue; project name in upload script |
| Model auto-registration | Implemented within an existing registered project; needs permitted role and valid folder |
| Automatic ACC project registration | Earlier self-service work reverted; no POST project-registration route in this baseline |
| Version history | Implemented in connector database and dashboard |
| Approved-version retrieval | Implemented; scripts warn when falling back to an unapproved version |
| Checkout / release / expiry | Implemented as connector collaboration controls |
| Submit / approve / reject | Implemented with review events |
| Audit and export | Implemented; dashboard polls project activity |
| Local download | Implemented |
| Import downloaded source into WS Pro | Implemented for supported fields, with important omissions |
| WS Pro toolbar buttons | Reported configured using Custom Actions; configuration is local to the desktop |
| Dashboard selection for WS Pro | In-memory selection queue implemented |
| Button automatically opens browser picker | Planned, not implemented |
| IFC custom properties | Implemented through carried CSV properties and grouped property sets |
| ACC and connector visualization | IFC/DXF pipeline implemented; embedded viewer manually confirmed by user |
| Push notifications / metadata comparison | Planned in specs, not established as implemented here |
| Other hydraulic tools / GIS exchange | Future scope |
| PNG companion | Separate historical branch work; not part of this baseline |

## 5. Upload workflow: WS Pro to ACC

1. Open the intended network in WS Pro.
2. Run the configured upload toolbar action or Ruby script.
3. The script queries the connector catalogue and resolves the configured project.
4. It matches the network name, or MODEL_NAME_OVERRIDE, to a registered model.
5. If enabled and permitted, it registers a missing model in that project using a valid ACC folder.
6. It obtains a change description, using the configured fallback where dialogs are unavailable.
7. It walks WS Pro tables and writes a temporary sectioned CSV.
8. It sends the file and source information as multipart/form-data to POST /api/v1/models/{modelId}/versions.
9. The API validates identity, membership/role, model existence, and required upload fields.
10. The API uploads source bytes through ACC Data Management and OSS signed-S3 upload.
11. It extracts metadata and a network graph from the submitted file.
12. It generates/uploads DXF and IFC companions and submits translation jobs independently.
13. It records the connector version, metadata, companion references, and translation status.
14. It writes the audit event and releases the uploader's checkout where applicable.
15. The script receives the result; the dashboard refreshes through activity polling.

Source storage, companion uploads, and database persistence are separate operations. A successful source upload does not guarantee successful visualization, and failures can leave cloud artifacts requiring reconciliation.

### ACC services involved

- Data Management creates the storage reference and Docs item/version.
- OSS provides a signed S3 upload URL.
- The connector transfers file bytes and completes the upload.
- Model Derivative translates visualization companions.
- Connector version numbers must not be assumed identical to ACC item version numbers: file naming and item lineage also matter.

### Upload script configuration

Current files are `upload_to_acc p1.rb` and `upload_to_acc p2.rb`.

| Setting | Purpose |
|---|---|
| CONNECTOR_URL | Running connector address |
| USER_EMAIL | Development identity used for API calls |
| PROJECT_NAME | Connector project name to target |
| MODEL_NAME_OVERRIDE | Optional registered model name instead of active network name |
| AUTO_REGISTER | Allow missing model registration |
| DEFAULT_FOLDER_URN | ACC destination folder for registration |

Changing PROJECT_NAME alone is insufficient if the destination is not registered or the selected folder belongs to another project. Existing models retain their stored folder reference.

## 6. Download and return to WS Pro

### Download only

`download_from_acc.rb` resolves the configured model/project, selects the approved version or warned fallback, requests its download endpoint, follows the signed Autodesk URL, and saves a local file under Downloads/acc-models.

### Open in WS Pro

1. Select a model/version on the dashboard and click Open in WS Pro.
2. The connector queues the selection.
3. Create and open an empty target network in WS Pro.
4. Run `open_from_acc.rb` through the toolbar or Network menu.
5. The script consumes a queued selection, otherwise uses its configured fallback model.
6. It requests the selected source download and retrieves the bytes.
7. It parses supported CSV or INP content.
8. It writes supported fields through WS Pro row objects inside a transaction.
9. Inspect the output and validate the imported model before using it.

The open script downloads independently; running the download-only script first is unnecessary. Retrieval brings bytes to the desktop, but the open script is not a guaranteed persistent local-file archive.

**The return path uses source CSV/INP, not IFC. There is no IFC-to-WS-Pro importer here.**

The current INP import path omits pump/valve import and many hydraulic settings, and does not implement complete unit conversion. CSV import skips complex/derived fields and reports field failures. A completed import is not proof of a complete simulation-ready round trip.

The picker queue is volatile and includes an any-user fallback for the demo. It needs per-request, per-user isolation before team use.

## 7. Visualization workflow

### Preparation

Submitted CSV/INP -> NetworkGraphExtractor -> IfcWriter -> IFC in ACC -> Model Derivative translation -> SVF2 available.

The IFC translation request uses conversionMethod v4 because the project's earlier loader test produced an empty result with the default path. DXF translation is a separate track.

### Viewing inside the connector

1. Dashboard polls /versions/{versionId}/translation-status for pending jobs.
2. Successful IFC translation enables the 3D View button.
3. The button selects that version's IFC derivative reference.
4. The frontend requests /api/v1/aps/viewer-token.
5. APS Viewer loads the Autodesk document and its 3D geometry.
6. Users navigate and select elements to inspect exported properties.
7. The Viewer callback requests fresh tokens as needed.
8. Expired user authorization may require signing in again through /api/auth/login.

Schematic opens the DXF alternative. Opening an existing view does not regenerate the model. Exporter changes require generating a new companion to appear in the Viewer.

The dashboard uses Autodesk's Viewer technology; it is not the entire ACC web application and need not have identical settings or controls.

### Why IFC followed DXF

DXF provided a visible schematic, but its geometry-derived Length represented the drawn segment, not necessarily the hydraulic pipe length. XDATA did not appear in the project's tested translation, so text labels were added.

IFC supports attached property sets, allowing hydraulic length, diameter, identity, and other carried properties to be displayed separately from geometric measurements. This improves inspection without claiming the geometry is survey-accurate.

## 8. Current entity and geometry mapping

| WS Pro table | Graph meaning | IFC entity in this baseline |
|---|---|---|
| wn_node | Junction | IfcFlowFitting |
| wn_reservoir | Storage tank | IfcTank |
| wn_fixed_head | Fixed-head reservoir | IfcTank, identified by type/description |
| wn_transfer_node | Transfer node | IfcFlowFitting |
| wn_well | Well | IfcFlowFitting |
| wn_hydrant | Hydrant | IfcFlowFitting |
| wn_pipe | Pipe link | IfcPipeSegment.RIGIDSEGMENT |
| wn_pst | Pump-station link | IfcPipeSegment.RIGIDSEGMENT |
| wn_valve / wn_float_valve / wn_non_return_valve | Valve link | IfcPipeSegment.RIGIDSEGMENT |
| wn_meter | Meter link | IfcPipeSegment.RIGIDSEGMENT |
| wn_open_channel | Not in current LinkTables | Not emitted through that mapping |
| wn_pump | Pump catalogue/unit information | No separate mapped geometry |

Semantic IfcPump/IfcValve/IfcFlowMeter experiments from another branch are not present in this baseline.

Geometry uses straight cylinders between endpoint nodes and symbolic node cylinders. X/Y come from graph coordinates. Z is recorded elevation minus the minimum recorded elevation; missing values go to the base plane. Node markers and pipe radii are symbolic. Bends/spatial_data are not reconstructed by the current IFC writer.

Therefore:
- A pipe's displayed hydraulic Length can differ from its geometric measurement.
- Schematic X/Y and real elevation can have different scale assumptions.
- A reservoir head is not necessarily a physical ground elevation.
- Disk-shaped tank markers are not detailed tank solids.
- IFC GUIDs are newly generated, not stable cross-version asset identifiers.

## 9. Metadata preservation

Three implemented stages:
1. Carry eligible CSV fields on graph nodes and links.
2. Assign readable labels and selected units through PropertyCatalogue.
3. Attach fields to grouped IFC property sets.

| Property set | Examples |
|---|---|
| Pset_ACCWaterIdentity | Element/asset identity, system type, connections |
| Pset_ACCWaterHydraulics | Length, diameter, roughness, Hazen-Williams C |
| Pset_ACCWaterLevels | Ground, bottom, minimum and top levels |
| Pset_ACCWaterQuality | Bulk and wall reaction coefficients |
| Pset_ACCWaterOperations | Duty head and available operating fields |
| Pset_ACCWaterAsset | Pressure rating, construction details, notes |
| Pset_ACCWaterOther | Eligible uncatalogued fields under original names |

A catalogue entry does not ensure a property exists in the source or reaches a mapped object. Pump-unit curves and other nested structures require additional export/join work.

Empty values, flags, geometry blobs, and opaque WSStructure values are excluded from carried properties. The Ruby export replaces commas/newlines, so it is not lossless. Display formatting rounds decimal strings to at most six decimal places. Unit labels need further verification across real projects and configurations.

Direct INP processing provides core graph fields but not the expanded CSV property coverage. No measured “half of all properties” coverage guarantee has been established.

## 10. Connector data model and key APIs

| Entity | Responsibility |
|---|---|
| Project | ACC hub/project references and connector name |
| User / ProjectMembership | Identity and project role |
| Model | Name, ACC folder, approved version pointer |
| ModelVersion | Source reference, metadata, review state, companion references/status |
| CheckoutState | Active holder and expiry |
| ReviewEvent | Review actions and comments |
| AuditEvent | Project activity and actor snapshot |

Key routes, relative to /api/v1:

| Route | Purpose |
|---|---|
| GET /projects | Accessible registered projects |
| GET/POST /projects/{id}/models | List/register models |
| GET /models/{id} | Model details |
| GET/POST /models/{id}/versions | History/upload |
| GET /models/{id}/versions/latest-approved | Approved selection and fallback information |
| GET /versions/{id}/download | Signed download redirect |
| GET /versions/{id}/translation-status | Refresh companion translation state |
| GET/POST/DELETE /models/{id}/checkout | Inspect/acquire/release checkout |
| POST /versions/{id}/submit, /approve, /reject | Review transitions |
| GET /versions/{id}/review-events | Review history |
| GET/POST /wspro/pick | Consume/queue desktop selection |
| GET /projects/{id}/activity | Dashboard refresh cursor |
| GET /projects/{id}/audit-events[/export] | Audit records/export |
| GET /aps/viewer-token | Browser Viewer authorization |

Connector approvals are separate from ACC native review workflows. Download audit events record the download request/link issuance, not proof that the browser or WS Pro completed the download.

Missing-file detection preserves history and flags affected versions; it is not continuous synchronization with all external ACC changes.

## 11. Local run and manual verification

Prerequisites: installed .NET SDK, running PostgreSQL, configured connection string, APS settings in user-secrets, correct ACC project/folder access, and completed Autodesk authorization for real ACC access. Do not put secrets or tokens into documentation or Git.

From D:\ACC Integration\connector:

```powershell
dotnet build AccWaterConnector.slnx --configuration Debug --no-incremental
dotnet run --no-build --project src/Connector.Api --urls http://localhost:5000
```

The explicit URL is useful because launchSettings currently specifies port 5010. Existing start-dashboard.bat starts port 5000; keep its server process alive. If rebuilding reports an executable lock, stop the existing connector instance before rebuilding.

Manual check sequence:
1. Open http://localhost:5000 and confirm projects load.
2. Upload a small WS Pro test network to a confirmed test folder.
3. Check source reference, version, metadata, and audit event.
4. Wait for IFC translation and open 3D View.
5. Select known nodes/pipes and compare exported properties with WS Pro.
6. Check checkout and submit/approve/reject using suitable demo roles.
7. Queue the version and import into an empty WS Pro network.
8. Compare IDs, counts, endpoints, coordinates, units, levels, and hydraulic settings; record omissions.

A validation report should preserve exact source/export/IFC versions and checksums, object-by-object matches, numeric tolerances, and import warnings. Validate structure and translated properties separately from visual similarity.

### Evidence available

- Today: full Debug solution build passed, zero errors, five warning instances.
- Today: health, dashboard and project-list HTTP checks passed.
- Earlier user confirmation: embedded Viewer displayed geometry after Autodesk reauthorization.
- Historical Net1/Net2/Net3 comparison work: useful sample evidence, not a fresh comprehensive certification in this documentation task.
- Complete object/parameter fidelity through WS Pro -> source -> ACC -> WS Pro remains unproven.

Outstanding build warnings: Microsoft.OpenApi 2.6.0 vulnerability (NU1903) and ASP.NET analyzer exceptions (AD0001).

## 12. Security and reliability work remaining

- Replace development header identity with real per-user authentication/authorization.
- Restrict diagnostics and arbitrary APS proxy/delete routes before deployment.
- Limit browser token permissions and access to the token endpoint.
- Move refresh-token storage out of build output into protected persistent storage.
- Serialize refresh operations and handle authorization expiry consistently.
- Add durable, isolated picker requests with cancellation and timeout.
- Introduce managed database migrations rather than relying on EnsureCreated.
- Reconcile partial uploads, external ACC changes, and source/companion lineage.
- Address dependency warnings and strengthen automated regression validation.
- Validate upload/download limits, errors, and concurrent version creation.

APS access-token refresh is implemented. It cannot guarantee permanent access if consent, refresh credentials, or Autodesk permissions change.

## 13. Roadmap and development record

The specs define six phases; development advanced into visualization before all intervening phases were complete.

| Phase | Scope | Current interpretation |
|---|---|---|
| 1 | WS Pro upload, ACC connection, history | Working development implementation |
| 2 | Checkout, review, audit | Implemented; production hardening remains |
| 3 | Notifications and comparison | Remaining scope |
| 4 | Additional hydraulic tools | Planned |
| 5 | Cross-tool/GIS exchange | Planned |
| 6 | DXF and IFC visualization | Implemented with fidelity gaps and improvements pending |

Recent recorded milestones:
- C#/.NET replaced the earlier Node scaffold by user decision.
- Ruby integration chosen before headless IExchange automation.
- Upload/download, dashboard, collaboration controls and toolbar use demonstrated.
- DXF introduced schematic viewing, followed by IFC for property inspection.
- Eligible CSV properties gained labels and grouped IFC property sets.
- Main received metadata work in merge commit 1bc306e.
- Embedded Viewer authorization improvements committed in 20cb76c on ACC-viewer-in-connector.

Next priorities:
1. Browser picker launched by the Load from ACC toolbar action, followed by automatic import.
2. Source export/import fidelity: nested pump data, unit conversion, complete object identity.
3. Correct semantic IFC types and missing table mappings.
4. Coordinate/geometry policy and optional better tank/node visualization.
5. Dashboard map property inspection and table parity with server extraction.
6. Repeatable IFC schema, translated-property and actual WS Pro reimport regression checks.
7. Security/reliability work before multi-user deployment.
8. Notifications, comparison, and wider tool support according to agreed scope.

## 14. Source map

| Area | Repository location |
|---|---|
| Requirements index | SPEC.md |
| Architecture / data model / phases | specs/08-architecture.md, 09-data-model.md, 10-phasing.md |
| Metadata and visualization specs | specs/13-metadata-schema.md, 14-cad-visualization.md |
| Desktop scripts | plugins/infoworks-wspro/ |
| Upload/history/translation routes | connector/src/Connector.Api/Http/Endpoints.cs |
| Collaboration/picker/audit routes | connector/src/Connector.Api/Http/Phase2Endpoints.cs |
| Database entities | connector/src/Connector.Api/Domain/Entities.cs |
| APS storage/auth/translation | connector/src/Connector.Api/Acc/ |
| Graph, IFC, DXF, metadata catalogue | connector/src/Connector.Api/Metadata/ |
| Dashboard and Viewer | connector/src/Connector.Api/wwwroot/index.html |
| Startup and diagnostic routes | connector/src/Connector.Api/Program.cs |
| Local launcher | start-dashboard.bat |
| Earlier planning record | docs/8-day-workflow.md |

This document is a baseline snapshot. Update it when behavior changes; avoid marking a feature complete solely because a spec, comment, or older branch describes it.

