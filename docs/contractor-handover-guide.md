# Kanizu Contractor Handover Guide / 施工・外注向け引渡しチェックガイド

This bilingual guide explains how contractors and station-model maintainers run the **Contractor Handover Check**, interpret **Handover Receipts** (`PASS` / `PASS_WITH_WAIVERS` / `FAIL`), optimize **Top-10 Heaviest Families**, request maintainer waivers in `handover/waivers.json`, and run the **Zero-Open `.rvt` Receipt Verifier** without opening Revit.

本ガイドでは、外注・施工担当者および駅モデル管理者が **Contractor Handover Check（引渡しチェック）** を実行し、**引渡しレシート**（`PASS`／`PASS_WITH_WAIVERS`／`FAIL`）を読み取り、**3D ポリゴン上位 10 ファミリ**を改善し、`handover/waivers.json` による管理者免除を申請・運用し、さらに Revit を開かずに `.rvt` を検証する **Zero-Open `.rvt` Receipt Verifier** を実行する手順を説明します。

---

## 1. Overview & Handover Workflow / 概要と引渡しワークフロー

Before submitting a station `.rvt` file (and its linked models or station folder) to Kanizu, contractors run **Handover Check** inside Revit. The check:

駅モデル `.rvt`（およびリンクモデル／駅フォルダ）を Kanizu 側へ納品する前に、Revit 上で **Handover Check** を実行します。本チェックは以下を自動で検証します：

1. **Saved-State & Version Lock (`Document.GetDocumentVersion()` + `BasicFileInfo`)**: Refuses to issue a passing receipt if the document has unsaved in-memory edits (`document.IsModified == true`), has never been saved, or if `BasicFileInfo` on disk cannot be verified before and after creating the scratch copy.
2. **Readiness Rules (`KZ-PARAM-*`, `KZ-TPL-*`, `KZ-FLOOR-*`, `KZ-RFA-*`, `KZ-ELEM-*`, `KZ-VIEW-*`)**: Verifies all 19 frozen shared-parameter GUIDs, standard floor types/materials, loaded families, QA schedules, `GIS Export` view template, and zero Forma Companion showcase contamination (`KZ-ELEM-005`).
3. **Federation Rules (`KZ-FED-001`–`009`)**: Mandatory in Project mode — verifies Japan Plane Rectangular CRS (`EPSG:6669`–`6687`), 3-control-point shared-coordinate pose consistency, unique `ModelId`s (anti Save-As cloning), `level_id` uniqueness, 15–150 mm near-miss level drift, 3D Tiles level-key collisions, and station-folder double-publishing. If federation checks fail to run, no waiver (including `KZ-FED-008`) can mask the failure.
4. **Scratch-Copy 2D & 3D Export Verification (`KZ-HO-001`, `KZ-HO-002`)**: Copies the saved `.rvt` to a sibling scratch file beside the host `.rvt` (preserving relative Revit link paths and reloading any loaded non-showcase links), opens the disposable copy detached, and runs the **actual** 2D GeoPackage exporter (`FloorGeoPackageExporter`, with loaded links and `requireCompleteLinkCoverage: true`, requiring non-empty feature output for **every** selected `GIS_*` view) and 3D Tiles exporter (`Tiles3DExportCoordinator`, at **`Fine` LOD with zero decimation**, including all loaded non-showcase links and failing on any skipped linked model, skipped host/linked element, or missing link mesh coverage) into temporary scratch folders. The contractor's open authoring `.rvt` is **never modified**, and temporary files (including read-only copies) are always deleted automatically.
5. **Host-Model 3D Budget & Top-10 Heaviest Host Families (`KZ-HO-003`)**: Measures every placed host `FamilyInstance` independently at **`ViewDetailLevel.Fine`** (matching the un-decimated 3D Tiles probe, tracking each family's **peak** single-instance triangle count so heavy types are never hidden by averaging, and flagging geometry failures rather than dropping them), and evaluates the **host model's** un-decimated 3D triangle total (walls, floors, stairs, imports, and host families; **excluding** linked models whose own contractors submit separate handover receipts) against the **500,000-triangle** host model budget and **600-triangle** peak per-instance budget, writing the deterministic Top-10 breakdown into the receipt.
6. **Tamper-Sealed, Privacy-Clean Receipts**: Writes per-model canonical `<model-stem>.handover-receipt.json` (with deterministic SHA-256 digest) and print-friendly bilingual `<model-stem>.handover-receipt.html`.

---

## 2. Running Contractor Handover Check / 引渡しチェックの実行手順

### 2.1 Interactive Execution in Revit / Revit UI からの実行

1. **Save the `.rvt` first / 先に `.rvt` を保存する**: The receipt binds cryptographically to `Document.GetDocumentVersion()` (`documentVersionGuid` and `numberOfSaves`). Unsaved in-memory edits (`IsModified == true`) strictly fail the check (`FAIL`) so unfixed files on disk can never receive a passing receipt.
2. On the **Kanizu Revit** ribbon tab, click **Handover Check**.
3. Kanizu Revit automatically checks for an optional maintainer waiver file at `<stationFolder>/handover/waivers.json` or `<projectFolder>/handover/waivers.json`.
4. When complete, Kanizu Revit writes per-model receipt files (so multiple `.rvt` models in the same folder never overwrite each other):
   - `handover/<model-stem>.handover-receipt.json`
   - `handover/<model-stem>.handover-receipt.html`
   and displays a bilingual summary dialog showing the verdict, score, rule counts, and local real names of the top heavy families.
5. Deliver the saved `.rvt` **together with** `<model-stem>.handover-receipt.json` (and optionally `.html`). **Do not re-save the `.rvt` after generating the receipt** — any subsequent save increments `numberOfSaves` and invalidates the receipt!

> **注意（再保存禁止）**: レシート生成後に `.rvt` を再度保存すると `numberOfSaves` が増加し、納品時のゼロオープン検証で `NumberOfSavesMismatch` として不合格になります。修正を行った場合は保存後に必ず Handover Check を再実行してください。

### 2.2 Headless / Batch Automation / ヘッドレス・バッチ実行

Set the environment variable `KANIZU_HANDOVER_CHECK_CONFIG` to a JSON configuration file before invoking `ContractorHandoverCheckCommand`:

```json
{
  "outputDirectory": "C:\\Deliverables\\StationA\\handover",
  "baseFileName": "",
  "waiversFilePath": "C:\\Deliverables\\StationA\\handover\\waivers.json",
  "modelRole": "host",
  "profile": "contractor",
  "requireExport2D": true,
  "requireExport3D": true,
  "modelTriangleBudget": 500000,
  "perInstanceTriangleBudget": 600,
  "failOnBudgetExceeded": false
}
```

> **Note**: Contractor configuration may **tighten** `modelTriangleBudget` or `perInstanceTriangleBudget` below Kanizu policy defaults (`500,000` / `600`), never raise them above policy ceilings. Leaving `baseFileName` empty derives `<model-stem>.handover-receipt` automatically.

---

## 3. Reading the Handover Receipt / 引渡しレシートの読み方

### 3.1 Verdicts / 判定区分

| Verdict | Japanese | Meaning / 意味 | Delivery Action / 納品可否 |
| --- | --- | --- | --- |
| **`PASS`** | 合格 | All mandatory checks ran, 0 failing/warning rules, 0 waivers needed. | Ready for delivery. / 納品可能 |
| **`PASS_WITH_WAIVERS`** | 条件付き合格 | All mandatory checks ran, 0 unwaived findings, ≥ 1 active valid maintainer waiver applied. | Ready for delivery **before waiver expiry**. / 免除期限内に限り納品可能 |
| **`FAIL`** | 不合格 | ≥ 1 unwaived finding, unsaved document, expired/rejected waiver, non-waivable failure, or a mandatory check failed to run. | **Blocked.** Fix findings and re-run. / **納品不可**（修正後に再実行） |

### 3.2 Privacy & Tamper Guarantees / プライバシー保護と改ざん検知

Shareable JSON and HTML receipts are designed to pass safely across contractor/client boundaries:

- **Strict allowlist vocabulary**: Local file paths, raw coordinates, client station names, emails, and usernames never appear in shareable JSON or HTML receipts. Rule summaries come strictly from `RuleCatalog`, waiver notes are sanitized to `"External waiver on file."` / `"Maintainer"`, model aliases use anonymous tokens (`host`, `link`, `model-N`), and all non-Starter-Kit family names — including custom `KNZ_*`-prefixed contractor families — are anonymized to opaque **`family-1`**, **`family-2`**, … tokens (ONLY exact allowlisted Starter Kit family IDs from `standards/starter-kit/families/` appear verbatim; Revit's local dialog shows real family names so the contractor knows what to fix).
- **SHA-256 tamper seal**: `handover-receipt.json` serializes sorted canonical keys with LF endings and stores the lowercase hex SHA-256 digest in the final `"sha256"` property. Editing even a single byte invalidates the receipt (`HashMismatch`).

---

## 4. Fixing Top-10 Heaviest Families (`KZ-HO-003`) / 3D ポリゴン上位 10 ファミリの改善

Web 3D Tiles performance depends directly on controlling both the host model's total geometry (walls, floors, stairs, imports, and host families at `Fine` detail with zero decimation) and per-instance host family triangle counts. Linked buildings are excluded from `KZ-HO-003` because each linked building is handed over with its own receipt (while `KZ-HO-001`, `KZ-HO-002`, and `KZ-FED-*` verify federated export and alignment). The receipt includes a **`heavyFamilies`** JSON section and a bilingual **Top-10 Heaviest Families (3D Budget) ／ 3D ポリゴン上位 10 ファミリ** table listing:

- **Rank / 順位** (1–10, sorted deterministically by total triangles descending)
- **Family & Category / ファミリ・カテゴリ** (exact allowlisted Starter Kit IDs verbatim, opaque `family-N` for all other families in shareable receipts; real name shown beside `[family-N]` in Revit's local summary dialog)
- **Instances / 個数**
- **Tris / Instance / 単体三角形数** (shows average and `max` peak instance count at `ViewDetailLevel.Fine`; policy ceiling: **600 triangles/instance**, matching `standards/starter-kit/kit.json`)
- **Total Tris / 合計三角形数** (host-model policy ceiling including walls/floors/stairs/imports from the un-decimated `Fine` 3D export probe: **500,000 triangles**)
- **% of 3D Budget / 3D 全体比**

### How to remediate heavy families / 改善チェックリスト

1. **Replace vendor/manufacturer families with Kanizu Starter Kit (`KNZ_*`) families**: Manufacturer BIM models of escalators, ticket gates, elevators, kiosks, and benches often contain 10,000–80,000 triangles per instance (bolts, fillets, curved handrails). Swap them for lightweight `KNZ_CIRC_*`, `KNZ_OPEN_*`, `KNZ_FIX_*`, and `KNZ_COL_*` families.
2. **Remove imported CAD / DWG / mesh geometry (`KZ-RFA-007`)**: Exploded or nested DWG/SAT/OBJ meshes blow up tessellation counts. Rebuild geometry using clean planar extrusions.
3. **Respect Detail Level visibility (`KZ-RFA-003`)**: Put the 2D footprint extrusion exclusively on `K_Footprint` (Coarse only) and keep Medium/Fine geometry planar and simplified.
4. **Target high-multiplier families first**: A 2,500-triangle family placed 80 times contributes 200,000 triangles (40% of a 500k model budget). Always start with Rank #1–#3 in the local Revit summary dialog.

---

## 5. Maintainer Waivers (`handover/waivers.json`) / 管理者免除の運用

Waivers are **maintainer-owned** and live outside the `.rvt` in `handover/waivers.json`. Contractors should request a waiver from the Kanizu maintainer only for documented, time-bounded exceptions.

### 5.1 Schema (`kanizu.handover-waivers` v1)

```json
{
  "schema": "kanizu.handover-waivers",
  "version": 1,
  "waivers": [
    {
      "ruleId": "KZ-HO-003",
      "scope": "11111111-aaaa-bbbb-cccc-222222222222",
      "reason": "Legacy concourse ticket gate bank scheduled for KNZ_FIX_TicketGateBank swap in Phase 2.",
      "approvedBy": "Kanizu Maintainer",
      "expiresUtc": "2026-12-31T23:59:59Z"
    }
  ]
}
```

- **`ruleId`** *(required)*: Canonical `KZ-*` rule ID from `RuleCatalog`.
- **`scope`** *(optional)*: Target model's stored **`HostModelId`** (from `GeoProjectInfo.ModelId`). Omit or set `"*"` only for station-wide waivers; setting `scope` to a specific `HostModelId` prevents a waiver from accidentally applying to other models in a shared station folder and cannot be spoofed via contractor aliases.
- **`reason`** *(required)*: Non-empty justification (sanitized to `"External waiver on file."` in shareable receipts).
- **`approvedBy`** *(required)*: Approving maintainer (sanitized to `"Maintainer"` in shareable receipts).
- **`expiresUtc`** *(required)*: Strict ISO-8601 UTC timestamp (`2026-12-31T23:59:59Z`) or UTC date (`2026-12-31`, valid through `23:59:59Z`). Unbounded waivers or timestamps without an explicit timezone are rejected as malformed.

### 5.2 Non-Waivable Rules / 免除不可ルール

The following rules are **hard safety guards** and can **never** be waived (attempting to waive them leaves the finding unwaived and records a `non_waivable_rule` entry under `waiverIssues` in the receipt):

- `KZ-PARAM-002` — Frozen shared-parameter GUID bindings
- `KZ-VIEW-004` — No parameter hide-filters on export views
- `KZ-ELEM-005` — No Forma Companion showcase elements in authoring models
- `KZ-FED-001` — CRS & 3-control-point shared-coordinate pose consistency
- `KZ-FED-002` — Unique stable `ModelId` (anti Save-As identity cloning)
- `KZ-FED-009` — No showcase companion model role conflict
- `KZ-HO-001` — Scratch-copy 2D GeoPackage export verification
- `KZ-HO-002` — Scratch-copy 3D Tiles export verification
- **Any mandatory check that failed to run** (`mandatory_check_not_run`), including unrun T10 federation checks (`KZ-FED-001`–`009`)

Expired waivers (`expiresUtc <= evaluatedUtc`), malformed entries, and scope mismatches are also ignored and surfaced cleanly in the receipt's **Rejected or Inactive Waivers** table.

---

## 6. Zero-Open `.rvt` Receipt Verifier / ゼロオープン `.rvt` レシート検証

Receiving QA engineers and CI pipelines can verify a delivered `.rvt` against its handover receipt **without opening Revit** (including on Linux CI with no Revit installed).

### 6.1 How It Works / 仕組み

- **On Windows with Revit**: `RevitHandoverReceiptVerifier.VerifyForAcceptance(receiptJson, rvtPath)` reads `BasicFileInfo.Extract(rvtPath).GetDocumentVersion()`.
- **Standalone / Cross-platform (Linux & Windows without Revit)**: `Ole2BasicFileInfoReader` reads the `.rvt` file's OLE2/CFBF (`BasicFileInfo` UTF-16LE) stream directly in pure C# to extract `Unique Document GUID` and `Unique Document Increments`.
- The verifier enforces:
  1. Receipt schema (`kanizu.handover-receipt` v1), canonical **SHA-256** integrity, and `mode == "project"`.
  2. Exact match of **`documentVersionGuid`** and **`numberOfSaves`** against the `.rvt` file on disk.
  3. **Handover completeness**: non-empty `rules`, passing `KZ-HO-001` and `KZ-HO-002`, mandatory `KZ-HO-003` + non-null `heavyFamilies` budget payload, and all mandatory Project readiness & federation rules evaluated (no 100%-on-empty, budget-stripped, or readiness-only receipts accepted).
  4. **Row-recomputed verdict & policy ceilings**: rejects unknown rule statuses, verdicts that disagree with rule rows, loosened triangle budgets above policy ceilings (`500,000` / `600`), and `FAIL` receipts (`VerdictFail`).
  5. **Verification-time waiver expiry re-check & `--strict-no-waivers`**: Every applied waiver's `expiresUtc` is re-checked against the verification timestamp (`WaiverExpiredAtVerification`), and `--strict-no-waivers` rejects any receipt containing row-level waivers regardless of its verdict field.

### 6.2 Running the CLI Verifier / CLI 検証ツールの実行

```bash
# Verify a delivered .rvt and its handover receipt (Linux or Windows — no extra flags required)
dotnet run --project tools/KanizuReceiptVerifier -- \
  --rvt /path/to/StationA.rvt \
  --receipt /path/to/handover/StationA.handover-receipt.json

# Machine-readable JSON output for CI pipelines (strict mode: reject any waived findings)
dotnet run --project tools/KanizuReceiptVerifier -- \
  --rvt /path/to/StationA.rvt \
  --receipt /path/to/handover/StationA.handover-receipt.json \
  --strict-no-waivers \
  --json
```

### 6.3 Exit Codes & Failure Diagnostics / 終了コードと診断コード

| Exit Code | Status | Meaning & Remediation / 意味と対処 |
| --- | --- | --- |
| `0` | `Valid` | Receipt hash, `.rvt` version/save count, mandatory checks, policy budgets, verdict, and active waivers all verified. |
| `1` | *(CLI error)* | Missing/invalid command-line arguments. |
| `2` | `HashMismatch` | Receipt JSON was edited or corrupted after generation. Regenerate receipt. |
| `2` | `DocumentVersionGuidMismatch` | Receipt belongs to a different `.rvt` file or Save-As copy. |
| `2` | `NumberOfSavesMismatch` | The `.rvt` was saved again after the receipt was generated. Re-run Handover Check. |
| `2` | `VerdictFail` | Receipt verdict is `FAIL`, mandatory rules are missing, budgets exceed policy, or `--strict-no-waivers` rejected waived rows. |
| `2` | `MalformedJson` | Receipt JSON is corrupt, contains unknown rule statuses, or its `verdict` disagrees with its rule rows. |
| `2` | `WaiverExpiredAtVerification` | One or more applied waivers expired before verification. Fix finding or renew waiver and re-run Handover Check. |
| `2` | `UnreadableDocument` / `InvalidDocumentVersion` | Missing, corrupt, or non-OLE2 `.rvt` file without readable `BasicFileInfo`. |
