# Contract — `--sound-report` 与 `sndfix_<skin>` 产物

**Feature**: `004-sound-pairing` | 消费方：`tests/bugs/probe-sound-pairing.ps1`、`probe-sound-matrix.ps1`、Inno 安装后的 `--probe`。

## C1 · 命令行

```
RoseCslol.exe --sound-report <championId> <skinId>
```

- 纯只读：不建 overlay、不改 `work\mods`、不碰 `live`、不写 marker、不写 `sndfix_<skin>`。
  唯一允许的写入是 `work\modscan\<skin>` 与 `work\modscan-mod\<skin>` 两个纯扫描目录：报告必须看到与构建完全相同的输入，否则同一个皮肤会出现"报告说 pair 用游戏 events、构建实际用 mod events"两套答案（实测 11/11002、235/235001、777/777001 等 5 个皮肤就是这样）。
- 允许在游戏运行中调用（不依赖 `runoverlay`）。
- stdout 恰好一行 JSON（见 data-model §8），stderr 只放诊断。
- 退出码：`0` 配对成立或字节相同；`4` 判为 `untouched`；`2` 输入不可用。

## C2 · 产物布局（只在 `ClonePair` 时出现）

```
work\mods\<skin 相关 mod>...   ← 用户皮肤 mod，只读，不得改写
work\mods\sndfix_<skin>\WAD\<Champion>.wad.client
    ├─ .../skins/base/<champ>_base_sfx_audio.bnk     ← 恒写（除非 Same）
    └─ .../skins/base/<champ>_base_sfx_events.bnk    ← 仅当 mod 不自带 events 时写
work\sndfix-cache\<champ>\<skin>.json                ← marker v3
```

硬性规则：

- **C2.1** 每个 bank 文件只能由一个 mod 提供（`rose_<skin>` 或 `sndfix_<skin>` 二者之一），因此 `mkoverlay` 的冲突优先级不影响结果。
- **C2.2** 不得对任何 `<skin>.wad.client` 做 extract→make 往返（有损，见 research R6）。只允许 `wad-extract` 到 `work\modscan\<skin>` 做只读列举。
- **C2.3** `Same` 时不生成 `sndfix_<skin>`；若历史缓存里有，必须删除。
- **C2.4** `Untouched` 时不生成、不覆盖任何 bank，只有一个 marker。
- **C2.5** 写入后必须回读校验 §4 不变式，失败即删产物降级 `Untouched`。

## C3 · mkoverlay 调用形态（不改协议，只保证无冲突）

```
mod-tools.exe mkoverlay "<work>\mods" "<overlay>" --game:"<league Game>" \
    --mods:<skinMod>[,sndfix_<skin>] --noTFT --ignoreConflict
```

- `sndfix_<skin>` 仅在 `ClonePair` 出现时才进入 `--mods:` 列表。
- 失败重试一次（间隔 500 ms），第二次仍失败 → `LogBuildFailureOnce`。

## C4 · 日志契约（`injector.log`，无 BOM）

| 事件 | 必出现的一行 |
|---|---|
| 判定成立 | `soundfix: paired <champ> skin <n> base events with the skin audio (67/67 media ids, source=mod)` |
| 字节相同 | `soundfix: base audio is already the skin bank for skin <n>` |
| 无修复 | `soundfix: left skin <n> untouched: <reason>` |
| 复核失败 | `soundfix: pair verification failed for skin <n>, dropping the fix` |
| live 重置 | `live reset: game data changed (fingerprint mismatch)` |
| 注入结论 | `inject-evaluated overlay=<dir> files=<n> rc=<n>` |

禁止出现（探针断言）：`dropped the mod's own sfx events bank`（旧行为，已删除）。

## C5 · 验收断言（探针读取以上输出）

1. `probe-sound-pairing.ps1`：Yone 777065 → `pairState=ok, refsHit==mediaTotal`；人为构造"只留 audio"→ `pairState=untouched, reason=MediaMismatch`；Aatrox 266033 → `pairState=same`；三者共 3 条断言 + 1 条"日志无 dropped the mod's own"。
2. `probe-sound-matrix.ps1`：10 对全部 `exit 0`，且 `pairState ∈ {ok, same}`。
3. `probe-live-fingerprint.ps1`：写入伪造 `.fingerprint` → 下次 `PopulateLive` 清空 `live` 并重建，`live` 内条目数回到当前需要数。
