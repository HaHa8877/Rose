# Tasks: 皮肤音效按 Wwise 配对修复（004）

**输入**：`spec.md`、`plan.md`、`research.md`、`data-model.md`、`contracts/sound-pairing.md`
**前置**：003 已交付（001/002/003 的 10 个探针全绿）

任务按用户故事排序：US1（成对替换，P1）→ US2（可判定性，P1）→ US3（隐藏风险，P2）。

## Phase 1: 格式解析（US1 的基础）

- [x] T001 `cslol-bridge/injector/RoseCslolSound.cs` 新建 `WwiseBank`：`MediaIds` 只解析 `DIDX`（`id:u32, offset, size` ×12 B），链式 tag 扫描而非假设固定偏移
- [x] T002 `WwiseBank.CountHits`：按无对齐 4 字节窗口枚举 events bank 内所有 u32 与 audio media id 求交，命中满额提前返回（**不解析 HIRC**：payload 布局随 Wwise 版本变）
- [x] T003 `WwiseBank.Sha256/Sha256File/LooksLikeBank`
- [x] T004 `SoundPair`（State/Reason/Source/Events*/Audio*/AudioSrc*/RefsHit/MediaTotal）
- [x] T005 `SoundPairing.Classify/ClassifyFiles` 实现不变式 `mediaTotal>0 ∧ |u32(events) ∩ mediaIds(audio)| == mediaTotal`

## Phase 2: 删掉拆散配对的行为（US1 的核心）

- [x] T006 删除 `RoseCslolInjector.StripModEvents()`（它删掉皮肤自带的 `*_sfx_events.bnk`，使 base events 指向不存在的 media id，技能静音）
- [x] T007 删除 `RecoverEventsDir()`，改为 `ModWasStripped(skinId)`：发现旧的 `rose-events.txt` 就把 mod 目录整个重解，wad 原样复制、不再往返
- [x] T008 移除 `ResolveSoundPlan()` 与 `SoundBankPlan`（旧的"按目录合成事件路径"设计）
- [x] T009 `ApplySoundFix` 改为三态：`same | ok | untouched`，并对 `NoTargetAudio/NoEventsAnywhere/MediaMismatch/ToolFailed/VerifyFailed/IdenticalBytes` 分别打日志

## Phase 3: 产物布局与冲突安全（research R3）

- [x] T010 `sndfix_<skin>/WAD/<Champion>.wad.client` 恒写 base audio 槽
- [x] T011 `source=="game-skin"` 时同 wad 追加 base events 槽；`source=="mod"` **不写** events（events 由皮肤 mod 自己提供，每个 bank 文件只由一个 mod 提供）
- [x] T012 `same`（base audio 与皮肤 bank 字节相同，如 Aatrox 266033）→ 删掉 sndfix，不写 2 MB 空复制
- [x] T013 打包后**回读校验**：`wad-extract` 解出产物重新判配，失败即删产物 + `untouched/VerifyFailed`

## Phase 4: 缓存与可观测性（US2）

- [x] T014 `SoundMarker`（schema 3）替代纯文本 marker；旧 marker 一律视为过期
- [x] T015 marker 记录 `pairState/reason/eventsSha/audioSha/gameWad/builtAtUtc`；`gameWadKey = size:ticks`
- [x] T016 `CacheMatches` 校验 marker schema + gameWad 一致性，`ok` 还要求 sndfix 存在
- [x] T017 `sndfix-cache` 元数据 schema 3 + `modWadLength`，命中时不重算
- [x] T018 `--sound-report <champ> <skin>`：单行 JSON（state/reason/source/audioSrcRel/eventsSha/audioSha/refsHit/mediaTotal/marker*），退码 0=ok|same、4=untouched、2=答不了
- [x] T019 `--pair-check <events.bnk> <audio.bnk>`：对任意两个 bank 判配，退码 0/4
- [x] T020 `--test-sound` 用 marker 判断，`untouched` 输出 `audioSource:"none"` 退码 2
- [x] T021 `modscan` 缓存键加入 mtime（长度相同的重解 wad 会命中旧扫描，导致 `--sound-report` 与构建结论不一致）

## Phase 5: 隐藏风险（US3）

- [x] T022 `work\game\<champ>` 只保留 `.bnk` + `index.json`，其余（网格/贴图/皮肤数据）删除；marker 升到 `"2"` 触发旧缓存一次性清理
- [x] T023 `PopulateLive` 指纹改为**游戏自身** `DATA\FINAL\Champions\*.wad.client` 的 name+size+mtime（不是 overlay 内容，否则换英雄会误判补丁）
- [x] T024 指纹不符 → **递归**删除 `live` 下 `*.wad.client` 再重建（live 是 `DATA\FINAL\...` 树形镜像，只扫顶层一个都删不到）
- [x] T025 `mkoverlay` 失败自动重试一次（`mod-tools` 偶发把 `mkoverlay` 当 `wad-extract` 解析，日志里 `[INF] Process dictionary` + `src = mkoverlay` 是这个特征）
- [x] T026 澄清 `config.ini` 的 `leaguepath` 不是乱码：文件是 ANSI（`config.py` 用 mbcs 写），C# 侧 `ReadIni` 用 `Encoding.Default` 读，正确；PowerShell 默认按 UTF-8 读才显示成 `Ӣ������`

## Phase 6: 探针

- [x] T027 `tests/bugs/probe-sound-pairing.ps1`：777/777065 与 266/266033 两个真对，report → build → 解包 overlay → `--pair-check` 基对必须 ok → base audio 尺寸等于 index 记录 → marker schema 3 → 新增日志行不得出现 strip 文案
- [x] T028 `tests/bugs/probe-live-fingerprint.ps1`：写指纹 → 换英雄不 reset → 伪造指纹触发恰一次 reset → 指纹重写且与真实值一致 → live 重新填充
- [x] T029 `probe-sound-matrix.ps1` 重写为新语义：逐皮肤 report → build → 解包 sndfix 判 `audioSrcRel` 尺寸 → 按 `source` 判 events 归属（mod 侧 events 从皮肤 mod wad 里取 sha 比对）→ `untouched` 必须是 `NoTargetAudio` 且不得残留 sndfix → 断言 ≥10 对、≥5 英雄、至少一对带 events、每个 overlay 都有 schema 3 marker
- [x] T030 `probe-sound-paths.ps1` 的 case 2 改为"没有自己 bank 的皮肤什么都不写，并说明原因"
- [x] T031 `run-all.ps1` 扩到 12 个探针，并把每个探针的输出留在 `out\<probe>.txt`（红跑不用重跑就能定位）

## Phase 8: 探针挖出的真 bug（收敛阶段追加）

- [x] T032 `PopulateLive` 的 reset 改为递归删除：live 是 `DATA\FINAL\Champions\` 树形镜像，顶层扫描一个也删不到，2.3 GB 旧 wad 一直遮住新数据
- [x] T033 `ResolveAudioSource` 回落到 base 时判 `untouched/NoTargetAudio`，不再谎报 `same/IdenticalBytes`
- [x] T034 `EnsureModScan` 缓存键加 mtime：同尺寸重解的 wad 命中旧扫描会让报告与构建结论相反
- [x] T035 新增 `ModWadForReport()`：报告在 mod 未解出时从 fantome 解到 `work\modscan-mod\<skin>` 再判，保证报告与构建看同一份输入（contract C1 允许这两个纯扫描目录）
- [x] T036 `PruneCaches` 对 `work\mods` 改为按时间老化（两天），不再按数量裁剪：删掉刚热好的 mod 会让一局内第二次选皮肤多花 1 s 重建

## Phase 9: 文档与发布

- [x] T037 `spec.md` / `plan.md` / `research.md`（含 R11、R12）/ `data-model.md` / `contracts/sound-pairing.md` / `quickstart.md`
- [x] T038 `validation.md` 记录 Phase 13 验收（12 探针、30 对矩阵、缓存清理量、live 重置实测、五个真 bug）
- [x] T039 重新编译注入器并部署（`RoseCslol.exe` 63,488 B）
- [ ] T040 提交推 `cslol-bridge`、重打 `setup.exe`、替换 release 资产
- [ ] T041 真实对局确认技能音效（用户侧）
