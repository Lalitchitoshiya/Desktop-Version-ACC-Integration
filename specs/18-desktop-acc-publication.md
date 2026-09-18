# 18 - Desktop ACC publication

Status: implemented and synthetically verified; live pilot pending.

## Scope and user flow

Select an inspected export and prepare it locally. Connect Autodesk with publication permission (data:read data:write data:create; no client secret). Browse account/project/folder, choose a stable publication name, then Publish prepared package. A native confirmation displays the resolved destination, exact file names, existing item/new-item behavior, and package identity before cloud writes.

Publication creates versions of three named ACC files: <name>.source.csv/inp, <name>.viewable.ifc, and <name>.publication.json. The third file is committed last and records exact source and viewable version IDs and checksums. Consumers must use this record rather than assume matching version numbers or latest folder entries are a complete pair. Reusing the same name in the same folder means updating that lineage; duplicate/ambiguous names must block. Changing name/source extension creates different items, explicitly visible before confirmation.

## Integrity and recovery

- Read package by trusted preparation ID under the local workspace, never a WebView-supplied path.
- Reverify manifest request/preparation identity, source/companion length and SHA-256. Keep verified bytes as the upload snapshot; reject files above the declared single-part limit.
- Persist a journal per package/user/app/destination/name before writes. Repeating a completed operation does not create more versions.
- Record intent before creating each Docs item/version. A lost response or process interruption requires read-only reconciliation by the exact storage object ID across paginated versions; never blindly repeat a possibly committed version POST.
- If reconciliation cannot establish the result, show Needs reconciliation and stop; a retry may repeat read-only reconciliation. No force/reupload button bypasses this.
- Successfully committed file versions survive later failure/cancellation. Resume skips them. A partial pair is not Published; no automatic cloud rollback/deletion.
- Upload storage/bytes before creating a Docs version. A failed precommit attempt may leave unreferenced storage; later attempts can allocate fresh storage. Do not claim orphan cleanup.
- Use DPAPI user tokens; APS bearer token only goes to developer.api.autodesk.com. Signed S3 PUT uses a separate unauthenticated client, validated HTTPS Amazon storage host, and disabled redirects. Do not persist signed URLs or tokens in journals/errors.
- Serialize publication with account changes. Bind journals to the user and application. Current UI selection changes must not alter confirmed in-flight destination/package.
- Cancellation is cooperative; cloud versions already created remain recorded/recoverable.
- Progress distinguishes preparation, storage, byte upload, version commit, partial/resumed results and translation. Do not equate upload success with review-ready geometry.

## Translation

After source/viewable/pair record are committed, submit SVF2 3D translation with conversionMethod v4. Record submission and check the manifest on explicit status refresh. Publication remains valid if translation fails/pends; translation success alone is not proof of nonempty geometry or property fidelity. Embedded Viewer and automated geometry/property comparison remain subsequent work; ACC browser review is a pilot acceptance step.

## Verification and boundaries

Synthetic HTTP tests must cover source/viewable pairing, repeated operation, existing versions, denied access, hash failures before cloud writes, cancellation/partial completion, lost commit response reconciliation, unresolved outcomes, signed-host rejection and absence of bearer tokens on S3 requests. WPF smoke must verify publication controls do not write without explicit confirmation.

Live pilot requires user-selected provisioned ACC test folder and approved OAuth scopes. No live upload is performed by implementation tests. Shared approvals/checkouts, simultaneous multi-desktop publication serialization, 2 GB/multipart transfers, source import and project-wide catalogue remain future requirements.

References:
- https://aps.autodesk.com/blog/uploading-file-acc-using-net-sdk
- https://aps.autodesk.com/blog/direct-s3-net-samples
- https://aps.autodesk.com/blog/model-derivative-api-ifc-svf2-translation-method-v4-and-migration-tips

## Evidence (2026-09-17)

16 synthetic publication checks pass, including new/existing versions, exact pairing, repeat prevention, lost-response reconciliation across paginated versions, unresolved outcomes, tampered input, signed-host rejection, denied access, cancellation and resume. 34 authentication checks pass, including explicit write consent and scope persistence. WPF smoke confirms publication stays disabled without authorization/destination. No live ACC writes were performed.
