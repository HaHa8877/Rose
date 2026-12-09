# Contract: cache（缓存）

## C1 — 布局

沿用注入器已经在读的浅层规范路径，C# 侧零改动：

```
%LOCALAPPDATA%\Rose\skins\<champId>\<skinId>\<skinId>.fantome          # 父皮肤
%LOCALAPPDATA%\Rose\skins\<champId>\<skinId>\<skinId>-chroma-<id>.fantome
%LOCALAPPDATA%\Rose\skins\<champId>\<skinId>\<skinId>-form-<id>.fantome
%LOCALAPPDATA%\Rose\skins\<champId>\<skinId>\<skinId>.source.json       # PackageRecord
```

历史深层布局 `skins\<champId>\<bundle>\<skinId>\<skinId>.fantome` 继续可读（`ResolveFantome` 已支持），但新下载只写浅层。

## C2 — 记录文件

`<skinId>.source.json`（与包同目录）字段见 `data-model.md` 的 `PackageRecord`。写入必须原子（`.tmp` → `os.replace`）。

`kind` 取值：
- `remote` — 来自 007 的源；
- `imported` — 用户显式导入（拖入/菜单），`url` 记 `import:<原文件名>`。

## C3 — 预算与淘汰

- 默认 `cacheBudgetBytes = 1,500 MB`，按 `lastUsedAt` 升序淘汰。
- **永不淘汰**：当前注入中的包、`historical` 中记着的皮肤、种类为 `imported` 的包（用户资产，不替他决定）。
- 淘汰单位是"一个皮肤目录"（含其变体与记录），不是单文件——避免留下孤儿记录。
- 每次淘汰必须记日志：`skinlib: evicted {champ}/{skin} ({bytes} B, last used {when})`。

## C4 — 一致性

- 目录里出现记录缺失的 `.fantome` → 视为 `imported`（`url` 记 `rediscovered:<path>`），不删除。
- 记录存在但文件缺失 → 标记 `state=partial` 并允许重下。
- 记录里 `sha256` 与文件不一致 → `corrupt`，注入前拒绝使用并提示重下。

## C5 — 与注入链路的关系

- 缓存只提供"包在哪"，不参与 overlay 构建；构建产物仍在 `cslol-bridge\{overlay-cache,work,live}`。
- 清空缓存（`--prune` 之外的用户动作）必须不影响已构建的 overlay，只是需要重新下载。

## C6 — 首启不扫盘

- 启动路径不得遍历 `skins\` 整棵树；只为**当前选中/预取**的皮肤做 `os.stat`。
- 需要"已下载"标记时，用按需 `os.path.exists`（O(1)），禁止 `os.walk`。

## C7 — 迁移

- 旧版本留下的 `classic\`（1,807 个包 / 640.4 MB）不再作为来源；首次运行给出一次性提示与"删除并释放 640 MB"入口，删除动作必须由用户点击触发。
- 旧 `skins\` 里的重包不被自动删除，但不再被枚举；UI 提供"清理未使用包"的手动入口（按 `lastUsedAt` 与是否在 catalog 里）。
