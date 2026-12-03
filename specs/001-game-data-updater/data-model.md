# Phase 1 Data Model: 游戏数据自更新与独立品牌化

**Input**: [spec.md](./spec.md) | **Research**: [research.md](./research.md)

四个实体。前两个是「数据更新」的核心，第三个是埋点，第四个是品牌配置。所有落盘格式均为 UTF-8 JSON（无 BOM），时间统一 ISO-8601 带时区。

---

## E1. DataManifest（发布端数据清单，只读）

托管于发布通道，随每次索引更新一起上传。客户端只读不写。

| 字段 | 类型 | 约束 | 说明 |
|---|---|---|---|
| `schemaVersion` | int | 必填，当前 `1` | 不认识的版本直接拒绝更新（前向兼容护栏） |
| `clientBuild` | string | 必填，`^\d+\.\d+\.\d+\.\d+$` | 该索引适配的游戏客户端构建号（R2） |
| `index.asset` | string | 必填，ASCII 文件名 | 如 `hashes.game-16.23.840.6595.zip` |
| `index.url` | string | 必填，`https://` | 资产绝对地址 |
| `index.size` | int | 必填，`> 0` | **解压后**字节数（现役索引为 233,920,134） |
| `index.sha256` | string | 必填，64 位小写 hex | **解压后内容**摘要 |
| `index.generatedAt` | string | 必填，ISO-8601 | 索引生成时间，用于界面展示 |
| `minAppVersion` | string | 可选，语义化 | 低于此版本的客户端必须升级软件本身，不能只换数据 |

**校验顺序（任一失败即整体拒绝）**：`schemaVersion` 已知 → `clientBuild` 与本地读到的构建号相等 → `minAppVersion` ≤ 当前 `APP_VERSION` → `size`/`sha256` 与下载结果一致。

---

## E2. LocalIndexState（本地索引状态，落在 `<tools_dir>\data-manifest.local.json`）

记录「本机现在这份索引是哪来的」，用于跳过重复下载与界面展示。

| 字段 | 类型 | 约束 | 说明 |
|---|---|---|---|
| `clientBuild` | string | 与 E1 同格式 | 当前索引适配的构建号 |
| `sha256` | string | 64 hex | 与磁盘上 `hashes.game.txt` 实际内容一致 |
| `installedAt` | string | ISO-8601 | 替换成功的时刻 |
| `sourceUrl` | string | `https://` | 来源资产地址，便于排障 |
| `lastCheckAt` | string | ISO-8601 | 上次检查时间（无论成功失败都写），用于节流 |
| `lastCheckResult` | enum | `current` / `updated` / `stale` / `failed` | 上次检查结果 |
| `lastError` | string | 可选 | 失败原因摘要（≤ 200 字符） |

**状态机**：

```text
absent ──check─→ checking ──┬─→ current        （构建号与 sha256 都匹配，不下载）
                            ├─→ updated        （下载并原子替换成功）
                            ├─→ stale          （清单存在但构建号不匹配 / minAppVersion 过高）
                            └─→ failed         （网络/校验/写盘失败，保留旧文件）
current/updated ──新检查─→ checking（保留上一次 sha256 作为回滚点）
failed  ──重试成功─→ updated
```

规则：
- `checking` 不落盘（瞬时态）；`lastCheckResult` 只记录终态。
- 进入 `failed` 时**不得**修改 `sha256`/`clientBuild`，保证「失败后旧的仍能跑」。
- 检查节流：`lastCheckAt` 距今 < 6 小时且 `lastCheckResult ∈ {current, updated}` 时跳过网络请求（可在设置里手动强制检查）。

---

## E3. TelemetryEvent（上报事件，落 `%LOCALAPPDATA%\<dataDir>\telemetry\events-YYYYMMDD.jsonl`）

单行一条 JSON，追加写。

| 字段 | 类型 | 约束 | 说明 |
|---|---|---|---|
| `name` | enum | `install` / `skin_applied` / `skin_failed` / `data_updated` | 仅四类（spec FR-008） |
| `ts` | string | ISO-8601 带时区 | 发生时刻，客户端本地时钟 |
| `appVersion` | string | 来自 `APP_VERSION` | 便于按版本分桶 |
| `clientBuild` | string | 可空（未装游戏时为空串） | 游戏客户端构建号 |
| `os` | string | 如 `Windows 11 26100` | 粗粒度系统标识 |
| `champion` | string | 可空 | 仅 `skin_applied` / `skin_failed` |
| `skinId` | int | 可空 | 仅 `skin_applied` / `skin_failed` |
| `failureStage` | enum | `injector_launch` / `overlay_build` / `wad_redirect` / `version_mismatch`，可空 | 仅 `skin_failed` |
| `durationMs` | int | ≥ 0，可空 | 仅 `skin_applied`，从注入开始到改道确认 |
| `detail` | string | ≤ 500 字符 | 自由文本，**禁止**写入用户名、路径含用户名部分、IP |

**隐私约束（FR-009 硬约束）**：
- 不采集任何可识别个人身份的信息；`detail` 写入前过一遍脱敏（替换 `C:\Users\<name>` 为 `C:\Users\*`）。
- 一条 `install` 事件在首次启动（无状态文件）时产生一次，之后不再产生。
- 关闭开关（`config.ini [General] telemetry=0`）后 `TelemetryClient.record()` 立即返回，不写文件。

**容量**：单日文件 ≤ 500 KB，保留 30 天，超限删最旧文件；单条事件 > 4 KB 时截断 `detail`。

---

## E4. BrandProfile（品牌配置，`%LOCALAPPDATA%\<dataDir>\brand.json`）

| 字段 | 类型 | 缺省值 | 说明 |
|---|---|---|---|
| `name` | string | `Rose 换肤版` | 窗口标题、托盘提示、安装包显示名 |
| `shortName` | string | `Rose` | 开始菜单/快捷方式名 |
| `dataDir` | string | `Rose` | `%LOCALAPPDATA%\` 下的子目录名 |
| `repo` | string | `HaHa8877/Rose` | 更新通道仓库（R1） |
| `channel` | enum | `stable` | 预留 `stable`/`beta`，本期只用 `stable` |
| `iconPath` | string | `_internal\assets\icon.ico` | 相对安装根目录 |

规则：
- 文件缺失 → 全部用缺省；字段缺失 → 该字段用缺省；类型错误 → 该字段用缺省并记一条 `failed` 检查结果。
- `dataDir` **不接受**绝对路径或 `..`，防止路径穿越。
- 本特性只让**新增代码**读 `BrandProfile`；既有硬编码路径（`%LOCALAPPDATA%\Rose`、`ROSE-*` 插件名）保持不动（见 plan 的 Complexity Tracking）。

---

## 实体关系

```text
BrandProfile ──决定──→ 数据目录（E2/E3 的落盘位置）
      │
      └──repo──→ DataManifest（E1，远端只读）
                        │
                        ├─验证─→ hashes.game.txt（磁盘）
                        │            │
                        │            └─记录─→ LocalIndexState（E2）
                        │
                        └─版本锚点─→ clientBuild ──写入──→ TelemetryEvent（E3）
```
