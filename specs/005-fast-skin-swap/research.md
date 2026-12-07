# Research — 005 快速换肤

本文件记录实现前的实测证据。所有数字都在这台机器上跑出来，命令与样本路径一并留档，便于复核。

---

## R1. WAD v3.4 容器格式（决定"不整包解压"是否可行）

样本：`D:\wegameapps\英雄联盟\Game\DATA\FINAL\Champions\Aatrox.wad.client`（115,026,307 B）

### 结构

```
0 .. TOC_START      头部（magic "RW" + major=3 + minor=4 + 12 字节不透明字段）
TOC_START .. TOC_END  条目表，每条 32 字节
TOC_END .. EOF        条目数据，zstd 帧或裸字节
```

头部之后到条目表之间的那 12 字节不是 TOC 偏移（按旧社区布局 `off 16` 读出 3,456,175,716 > 文件长度，直接排除）。

### 条目布局（32 字节，小端）

| 偏移 | 类型 | 含义 |
|---|---|---|
| +0 | u64 | 路径哈希（与 `hashes.game.txt` 的第一列完全一致） |
| +8 | u32 | 数据偏移（相对文件开头） |
| +12 | u32 | 压缩后大小 |
| +16 | u32 | 解压后大小 |
| +20 | u32 | 条目类型（`3` = zstd 压缩，`0` = 裸字节） |
| +24 | u64 | 校验/保留 |

`TOC_START` 因文件而异，**必须动态定位**：

- `Aatrox.wad.client` → **304**，3,086 条，`TOC_END` = 99,056
- `Aatrox.zh_CN.wad.client` → **272**，21 条

定位办法：在 `0..1024` 上按 16 步长试起点，对每个起点连续解析，取"连续合法条目数最多"的那个。判据 `csz > 0 && usz > 0 && off + csz <= filesize && off >= 头部`。Aatrox 上 3,086 条在第一轮就压倒其它候选。

### 数据编码

- `typ = 3`：条目数据是 **zstd 帧**，魔数 `28 b5 2f fd`
- `typ = 0`：`csz == usz`，**裸字节**，直接切片即可（`.wpk` 这类已压缩的大文件走这条）

### 验证

| 条目 | TOC 声明 usz | 实测解压 |
|---|---|---|
| `aatrox_base_sfx_events.bnk` | 30,821 | 30,821 ✓ |
| `aatroxloadscreen_33.tex` | 86,252 | 86,252 ✓（头部 `TEX\0`） |
| `aatrox_skin33_vo_events.bnk`（zh_CN） | 21,943 | 21,943 ✓ |
| `aatrox_skin33_vo_audio.wpk`（zh_CN） | 15,917,649 | 15,917,649，typ=0 裸存 ✓ |

哈希可解析率：3,086 条里 **3,077 条**能在 `hashes.game.txt` 里查到路径（99.7%）。剩下 9 条是打包器写入的伪条目（与 004 里 `e1cdb84dcb89036d.bnk`、`42919b6e246c38b7.bnk` 同类），保留但不解析名字。

---

## R2. 性能基准（"2 秒冷构建"是否站得住）

| 动作 | 实测 |
|---|---|
| 解析整个 TOC（Aatrox，3,086 条） | **4.1 ms** |
| 取单个压缩条目 `_base_sfx_events.bnk`（8,254 B → 30,821 B） | **1.0 ms** |
| 取单个贴图 `loadscreen_33.tex`（70,130 B → 86,252 B） | **2.1 ms** |
| `mkoverlay` 合并 `rose_266033/sndfix_266033` | **1,555 ms** |
| 现在"解整包"路径（`wad-extract` 3,087 个文件落盘） | **11,000–13,000 ms** |

结论：按条目取数把"找 base/skin 音效、取加载图、抽台词"的代价从**十几秒**降到**十毫秒级**；剩余成本就是 `mkoverlay` 的 1.5 秒。冷构建目标 2 s 成立。

现状慢的根因也由此定死：`work\game\<champ>` 为了省盘只留 `.bnk` + `index.json`，于是每个新英雄都要重新全量解包（11–13 s）才能知道有哪些 bank。

---

## R3. zstd 在注入器（C# / .NET 4.x）怎么落地

注入器是 `csc` 直编的 .NET Framework 4.x，没有 NuGet，内置库没有 zstd。

三个候选：

1. **P/Invoke 官方 `libzstd.dll`**（约 730 KB，BSD）——`DllImport("libzstd.dll") ZSTD_decompress(dst, dstCap, src, srcSize)`。一行调用，风险最低。安装包新增一个文件，`RoseCslolPaths` 加一条存在性校验。
2. 纯 C# 移植（ZstdSharp 之类）——无外部文件，但等于把 ~5,000 行第三方代码塞进 `csc` 单文件编译，维护成本高。
3. 交给 `wad-extract.exe` 子进程——它只支持整包解，等于放弃本方案的收益。

**选 1**：`libzstd.dll` 随包分发，加载失败时降级回老的整包解包路径（功能不丢，只是慢），并在日志里明说。

`typ = 0`（裸存）不需要 zstd，直接 `seek` + `read`。

---

> **实现阶段修正（2026-12-06）**：实际选了 PyTorch 环境里那份 `libzstd.dll`（635,904 B / **1.5.5**），
> 并发现它导入 `VCRUNTIME140.dll`（176,488 B）+ UCRT 的 api-ms-win-crt-*。也就是说注入器不再
> 是"零外部依赖"——随包要带两个 DLL。UCRT 在 Win10+ 由系统提供，`VCRUNTIME140.dll` 可再分发。
> 绑定方式改为 `LoadLibraryW` + `GetProcAddress` 显式加载绝对路径，原因见 R11。

## R4. 路径哈希表 —— **已被推翻，改为自算**

`hashes.game.txt`：233,920,134 B，**2,343,515 行**，格式 `<16 位小写 hex> <小写正斜杠路径>`。
纯文本加载实测 **3,400 ms**。

**但实现阶段发现这张表根本不需要**：路径哈希就是 **XXH64(seed 0)**，大小写敏感、正斜杠分隔。
实测 `XXH64("assets/characters/aatrox/skins/base/aatroxloadscreen.tex") == b7a434886d1ce5e6`，
与表里那一行完全一致。于是 `RoseCslolWad.PathHash.Of(rel)` 自算即可：

- 对已知路径**零依赖**、零 I/O、纳秒级；
- 能拿到表里**没有**的条目——所有加载画面 `_le` 边框贴图就不在表里；
- 表里还有**错的**条目（`aatrox_base_sfx_events.bnk` 表里写 `635854d74ad024f7`，自算
  `6c68146a41f0cfe3` 才命中 TOC），说明表混了别的游戏版本的哈希。

保留 `HashIndex`（`work\hashes.idx`）只作两种用途：①探索未知路径的反向查询
（`u64 → path`）②`--wad-read` 里自算 miss 时的兜底。索引只收录有用模式
（`_sfx_*.bnk`、`_vo_*`、`loadscreen*.tex`、`.skl/.skn`、`skin0.bin` 等），实测 212 KB。

## R5. `mkoverlay` 仍然不可省

`cslol-dll` 是**整 wad 替换**：overlay 里出现的 `Aatrox.wad.client` 会整体顶替游戏原文件，条目级合并由 `mkoverlay` 预先完成。所以"只放改动的几个文件"会让游戏读不到其余条目。

因此每个皮肤的 overlay 必然是一份完整的 champion wad（Aatrox 106.7 MB / Orianna 73 MB）。这是"每皮肤 100+ MB"的物理来源，也是为什么缓存预算只能是 3–4 个（见 SC-002 的 500 MB）。

`mkoverlay` 1.5 s 的代价可接受；它附带打包地图的问题已由 004 的 `TrimUnneededMapWads` 处理。

---

## R6. 游戏更新会替换哈希表与 wad

`utils\download\hash_updater.py` 会从 CommunityDragon 拉 9 个分片重写 `hashes.game.txt`（原地覆写，保留安装器建的硬链接）。所以：

- 任何"按旧路径哈希缓存"的产物都要带指纹（`size:mtime`），游戏一更新即失效。
- 004 已有的 `overlay cache stale: the game wad changed` 机制可复用。

---

## R7. 台词（VO）的真实结构

- VO **不在** champion wad，在语言 wad：`Aatrox.en_US.wad.client`（101,813,121 B）、`Aatrox.zh_CN.wad.client`（125,508,577 B）。
- 每组三个文件：`..._vo_audio.bnk`（**48 B，空索引**）、`..._vo_audio.wpk`（**15.9–17.9 MB，音频主体**）、`..._vo_events.bnk`（21–28 KB，事件表）。
- `.wpk` 是 `typ = 0` 裸存，可以零拷贝切片；`.bnk` 才需要 zstd。
- mod 自己的 `rose_sounds.json` **已经写明**要复制哪几个（`localized: true` + `wad: "Aatrox"`），我们此前完全没读。
- 因此"三件套"必须一起写：只换 `_vo_audio.bnk` 而漏 `.wpk` = 静音；只换 `.wpk` 而漏 `_vo_events.bnk` = 事件对不上。

## R8. 加载画面

- 每个皮肤两张：`skins\<skinNN>\<champ>loadscreen_NN.tex`（86,252 B）与 `..._le.tex`（边框变体，同样 86,252 B）。
- 都在 champion wad，`typ = 3`，2.1 ms 可取。
- 皮肤**显示名**不在这里：它在 `Global.zh_CN.wad.client` 的 `data/menu/en_us/lol.stringtable`（全局字符串表，改它会影响所有英雄），且客户端只认自己拥有的 skinId。所以 FR-014 只要求"对不上要明示"，不承诺改名字。

## R9. 缓存预算的算术

| 项 | 单份 | 说明 |
|---|---|---|
| overlay（champion wad 全量） | 73–150 MB | `mkoverlay` 产物，必须完整 |
| 条目索引（TOC 解析结果） | ~50 KB | 3,086 条 × 16 B |
| 语言 wad 的 VO 切片 | 0 | 直接从游戏文件读，不落盘 |

500 MB 预算 → **LRU 保留 3–4 个 overlay**，其余按需重建（重建 ≈ 1.6 s）。这正好满足"像 Aatrox 一样快"（命中 0 ms）与"不留大缓存"（上限 500 MB）两个互相拉扯的诉求。

## R10. 待验证（实现阶段补）

- V1 `libzstd.dll` 在 32/64 位与 `csc /platform:anycpu` 的加载行为（预期 x64 进程内正常）。
- V2 索引二进制在 2.34M 行下的 mmap 读时延。
- V3 `typ` 字段出现其它值时（本次见到 0 和 3）的兜底：不认识的类型整条跳过并记日志。
- V4 语言 wad 的 TOC 起点是否只有 272 一种（抽样 3 个英雄复核）。

## R11. zstd 的落地方案（V1 结论，已实测）

选的 DLL：`anaconda3\envs\pytorch\Library\bin\libzstd.dll`（**635,904 B / 1.5.5**）。
PE 导入表（自行解析，未用 dumpbin）：`KERNEL32.dll`、`VCRUNTIME140.dll`、
`api-ms-win-crt-{heap,runtime,stdio,utility,time}-l1-1-0.dll`。

- 随包多带 `VCRUNTIME140.dll`（176,488 B，微软可再分发）；UCRT 由 Win10+ 自带。
- **用 `LoadLibraryW` + `GetProcAddress` 显式绑定，不用 `[DllImport("libzstd.dll")]`**：
  后者走标准搜索顺序，系统 PATH 上任何一份别的 libzstd（比如某些 Anaconda 环境）都可能
  被抢先解析，加载到 1.4.x 后行为差异难以排查。显式加载绝对路径能把这件事锁死，
  加载失败也能量出原因（`Zstd.UnavailableReason`）。
- 落地位置 `cslol-bridge\injector\runtime\{libzstd.dll,vcruntime140.dll}`，
  注入器按 `BaseDirectory\runtime\libzstd.dll` → `BaseDirectory\libzstd.dll` 顺序找。
- 零依赖的老说法作废：这套工具链里原本只有 Rust 静态 CRT 的几个 exe（`mod-tools` /
  `wad-extract` / `wad-make` / `cslol-dll` 只链 KERNEL32[+USER32]），现在注入器自己
  多了两个 DLL。安装包体积 +812 KB。

## R12. TOC 定位算法与 `typ` 字段不可靠（V3 结论）

TOC 起点**因文件而异**（主 wad 272 或 304，语言 wad 272），不能写死。定位算法：

```
for start in 0 .. 1024 step 16:
    TryParseToc(start)   # 第一条不合法就停
取"连续合法条目最多"的那个 start
```

合法判据只用自洽性，**不看 `typ`**：
`hash != 0 && stored != 0 && raw != 0 && off + stored <= fileSize && off >= start + count*32 + 32`，
外加 `stored/raw <= 512 MB` 挡垃圾值。错位起点会立刻得到 0 条，所以误判几乎不可能。

**教训**：`typ`（+20）实测出现 `130940964`、`298713140`、`145489972` 这类垃圾值，
早期版本用 `typ > 4 → break` 把 TOC 提前截断，只解出 4 条。改成"裸存用
`stored == raw` 判断、压缩用帧头 magic `28 b5 2f fd` 判断"之后才正常。
`typ` 只保留 `3`（zstd）与 `0`（裸存）两个观察值，不作为判据。

另一条硬规则：`stored == raw` 时**直接切片**，不要喂给 zstd——裸存数据送进
`ZSTD_decompress` 会返回 bad-frame，而这条路径覆盖了所有 `.wpk`（15–18 MB 的 VO 主体）。

## R13 — zstd 帧的 content size 不可信，TOC 才是权威

**症状**：T010 换掉 `wad-extract` 后，冷构建从 30,938 ms 只降到 2,664 ms，其中 `pair` 段仍占 2,377 ms，
而真正做匹配的第一次迭代只花 13 ms（`classify 13 ms state ok (99/99)`）。

**定位过程**（三次二分）：

1. 加 `pair trace: audio {0} ms, base {1} ms, first-match {2} ms` → `audio 1, base 23, first-match 2373`，
   说明 2,350 ms 在「拿到 base bank」与「第一次 ClassifyFiles」之间。
2. 该区间只剩 `events` 列表构造：`FindModEvents`（有一行日志，5 ms）+ `MaterialiseModEntry`（**无日志**）。
3. 把 `MaterialiseModEntry` 的 `catch { return null; }` 改成打印原因，一次命中：
   `mod entry: read …aatrox_base_sfx_events.bnk failed: zstd: unknown-content-size`。

**根因**：`Zstd.TryDecompress` 把 `ZSTD_getFrameContentSize` 返回 `ulong.MaxValue`（帧头未写 content size）
当作解码失败。游戏 bank 里的 zstd 帧普遍不写 content size，于是每个 mod events 都解不出来 →
`events.Count == 0` → 静默降级到 `EnsureModScan`（`wad-extract` 全量枚举 mod wad）→ 2.3 秒。
**这是一条"失败即降级"掩盖了真实错误的典型路径，日志里完全看不出来。**

**修法**：TOC 里的 `rawSize` 本来就是权威，优先用它分配缓冲；只有 `rawSize == 0` 时才回落到帧头，
帧头也没有才报 `unknown-content-size`。`ZSTD_decompress` 自己会返回实际解压字节数，不需要预先确知大小。

**效果**（同一台机器，删干净缓存后）：

| 皮肤 | 修前 | 修后 |
|---|---|---|
| Aatrox 266033 | 2,714 ms | **332 ms** |
| Yone 777065 | — | 354 ms |
| Akali 84107 | — | 355 ms |
| Orianna 61040 | — | 350 ms |
| Diana 103012 | — | 401 ms |

`soundfix: built skin … (banks 202, pair 52, pack 67, verify 7)` —— 四个阶段合计 328 ms，
已经远低于 US1 的 2,000 ms 目标；剩余时间在 `mkoverlay` 与 overlay 镜像上。

**教训（写进代码注释）**：任何"解不出来就退回慢路径"的分支都必须记录原因，
否则性能回归会伪装成"慢"，而不是"错"。

## R19 自研 overlay 合并：绕开 mod-tools 的地图重写

**症状**：某些英雄的皮肤首次构建要 8–21 s，其中 8 s 花在把两张地图（3.4 GB）打包再删。
`mod-tools mkoverlay` 对 Diana、LeeSin 会重写 `Map11`、`Map12`，对 Aatrox、Akali、Orianna、Yone 不会。

**排除过程**（每条都是实测，`--game:D:\wegameapps\英雄联盟\Game`）：

| 变量 | 实验 | 结果 |
|---|---|---|
| mod 内容 | `zz_c` = LeeSin skl+skn → 3 wad；`zz_ct` = Aatrox 路径 + LeeSin 字节 → 1 wad | 内容无关 |
| 加载体积 | `zz_tiny` = LeeSin 路径 + 100 字节 → 3 wad | 体积无关 |
| wad-make 格式 | `zz_aa` = Aatrox skl+skn（wad-make 造）→ 1 wad | 格式无关 |
| 哈希正确性 | `--wad-read` 对四个 wad 全部 `via:"computed"`，hash 与 `PathHash.Of` 一致 | 哈希正确 |
| 路径存在性 | 四个英雄的 `<champ>.skl/.skn` 在各自游戏 wad 里都存在（Diana 4,694 条、Akali 6,418、Aatrox 3,087、LeeSin 5,066） | 不是缺条目 |
| 地图共享条目 | `--wad-read Map11/Map12 <champion 条目>` 全部 not found | 不是多重归属 |
| 文件名 | `zz_ren` = Aatrox 内容 + `LeeSin.wad.client` 名 → 2 wad 且无地图 | 文件名只影响目标 wad |
| 哈希表覆盖 | 精确路径查表：`leesin_base.skl`=`3988d3963b208c84`、`aatrox.skl`=`9273b34eebf87719`、`oriannaball.skl` 缺失 | 表不是判据（Aatrox 在表却正常，LeeSin 在表却重写） |

⇒ **触发条件不可从外部观测**。Diana 与 LeeSin 触发、Akali 与 Aatrox 不触发，且同样 100 字节的
payload、同样的 wad 结构、同样的 hash 正确性。

**决定**：不再与这个黑盒博弈，改为自己产出 overlay。

**实现**（`RoseCslolWad.cs` 的 `WadBuilder` + `RoseCslolInjector.cs` 的 `BuildChampionOverlay`）：

1. 以游戏 `<Champ>.wad.client` 为底：`WadBuilder.FromTemplate(src)`（固定 272 字节 header），
   遍历 `src.Entries` 全部 `AddFrom`；
2. 每个 mod wad（皮肤包 + `sndfix_<skin>`）遍历 `Entries` 调 `SetFrom`，**按 hash 覆盖**同名条目；
3. `Write` 到 `overlay-cache\<champ>\<skin>\DATA\FINAL\Champions\<Champ>.wad.client`。

关键点：

- **不重编码**：所有条目原样搬 `stored` 字节、`RawSize`、`Type`、`Check`，只改 TOC 偏移；
- **无路径也能搬**：合并按 hash，所以 mod 里那条无名条目（`e1cdb84dcb89036d.bnk`）不再需要
  `wad-extract`/`wad-make` 往返，`NormaliseModWad` 的重打包（2.3–2.6 s，读 233 MB 表）整个删掉；
- **永不写地图**：overlay 只含 champion wad，游戏原版地图照常用；
- **降级**：合并失败（game wad 缺失/格式异常）才回落 `mkoverlay`，保留原重试与去重日志。

**实测**：

| 皮肤 | 改前 | 改后 |
|---|---|---|
| Aatrox 266033 | 2,714 ms | **402 ms** |
| LeeSin 64072 | 15,327 ms（超时窗） | **772 ms** |
| Diana 131001 | 11,271 ms | **2,953 ms**（首次解 fantome）/ 1,000 ms 级（热） |
| 合并自身 | — | **62–63 ms** 写 4,694 / 5,067 / 3,088 条 |

产物校验：`--wad-info` 条目数与游戏原版一致（Diana 4,694、LeeSin 5,067 = 5,066 + 1 sndfix、
Aatrox 3,088 = 3,087 + 1），`wad-extract` 能完整解出 **5,067 个文件 / 464.7 MB**（游戏原版
5,066 / 464.9 MB），`--wad-read` 读回的 mod 条目 sha 与源一致。

**教训**：当一个外部工具的成本由一个无法从输入推断的条件决定时，最便宜的路是**不再调用它**，
而不是继续猜它的内部判据。

## R20 写回去的 wad 让游戏报 "Installation is corrupt"

**症状**：自研合并上线后，第一次真实对局游戏直接退出，r3dlog 末尾：

```
000003.131| ERROR| ALE-18967994 FATAL ERROR - Installation is corrupt. WadFile mount failed.
 - WadFile: DATA/FINAL/Champions/LeeSin.wad.client
 - Problem: Inconsistent
```

同时游戏写了一个 `SOFT_REPAIR` 文件，下次启动会尝试修复安装。

**两处偏离**（都是"读得下去、写不回去"的字段）：

| 字段 | 游戏原版 | 我的第一版 | 说明 |
|---|---|---|---|
| TOC +20（type） | `455278644`、`375849012`、`429981732` 等垃圾值 | 一律写成 `3` | 解析时为了判断压缩与否把非 0–3 的值规范化成了 3；写回时照抄了这个规范化结果 |
| 共享 payload | 973 个 offset 被多条 hash 共用（2,356 处部分重叠） | 0 个，每条各存一份 | `Entries` 去重只按 hash，同一个数据块被搬了 N 次 |

证据：同一份 `sndfix_64072` 用 `mod-tools` 合并出来是 **122.5 MB / 5,066 条 / 973 个共享 offset**，
我的第一版是 **190.6 MB / 5,067 条 / 0 个共享 offset**。差的 58 MB 全是重复存储。
`mod-tools` 的产物游戏能加载，我的不能——差别正是这两处。

**修法**：

1. `WadEntry` 加 `RawType`，`TryParseToc` 里 `e.RawType = ReadU32(_head, p + 20)`，
   写 TOC 时用 `RawType`；`Type` 只留给解码判断，不再落盘；
2. `WadBuilder.Item` 加 `SrcKey`（`源 wad 路径 | offset | stored size`），
   `Write` 先给每个 `SrcKey` 分配一次偏移，后续同 key 的条目复用该偏移，数据只写一遍。

**结果**：`live\...\leesin.wad.client` 变成 **130,046,790 B / 5,067 条 / 970 个共享 offset**，
比游戏原版（132,908,021 B）还小 2.8 MB；逐条比对 TOC：除 mod 覆盖的 5 条与新增的 1 条，
`type`/`stored`/`raw`/`check` 与游戏完全一致。

**教训**：解析器的宽容度不等于写入器的宽容度。为了"看得懂"而对字段做的任何规范化，
都不能回流到输出；而容器里任何"看起来是冗余"的结构（共享 payload、重复条目）
都可能是校验的一部分，写回时必须原样保留。

## R21 自研合并关闭：header 里有一道我们重建不了的签名

R20 把两处已知偏离（type 字、共享 payload）修掉之后，产出的 wad 在静态层面已经和游戏原件一致：
5,067 条、970 个共享 offset、130,046,790 B（比游戏原版还小 2.8 MB）、
TOC 逐条比对除 mod 覆盖的 6 条外 `type`/`stored`/`raw`/`check` 完全相同。
游戏仍然在 mount 时报同一句：

```
ALE-18967994 FATAL ERROR - Installation is corrupt. WadFile mount failed.
 - WadFile: DATA/FINAL/Champions/LeeSin.wad.client
 - Problem: Inconsistent
```

⇒ 判定依据不在 TOC 里。剩下的候选只有一个：header 里那 256 个不透明字节
（`52 57 03 04` 之后的 12 字节常量 + 一段看起来像摘要的数据）覆盖了它自己写出的表，
而我们改表之后没有重算它。这一段没有任何文档、`mod-tools` 里也没有暴露，
逆向它需要动 DoS 反调试的游戏本体——不值得为此继续让用户进不去游戏。

**决定**：`RoseCslolInjector.cs` 加 `static readonly bool SelfMergeEnabled = false;`，
`BuildChampionOverlay` 立刻返回 null 并写清原因，构建回落到 `mod-tools mkoverlay`：

```
overlay merge failed: self-merge disabled: the game validates a header we cannot rebuild yet;
falling back to mod-tools
```

**保留的东西**：`RoseCslolWad.cs` 的读取器（wad-info / wad-read / soundfix 的素材取用都靠它，
单条读取 1–2 ms，这是 T010 全部提速的来源）、`WadBuilder`（等哪天拿到签名算法就能直接启用）、
`NormaliseModWad` 保持禁用（合并按 hash 写才需要它）。

**代价**：LeeSin、Diana 这类 mod 回到 8–15 s 构建（`mkoverlay` 会重写 3.4 GB 地图再被
`TrimUnneededMapWads` 删掉），超出一局的准备窗口。缓解手段是 `StartPrefetcher` 的预建
（`historic.json` 里每个记住的皮肤在空闲时提前建好，命中 0 ms），以及 `WarmOverlay`
在 hero hover 时提前构建；新皮肤第一次仍需等一次。

**教训**：把"我读得懂"当成"我写得对"是这次的全部代价。一个二进制格式里凡是校验者自己
生成、文档又没有的字段，都属于**只能读、不能写**的部分；动它的前提是能精确复现，
否则宁可绕开（换一个已知能通过的写入器）。

## R22 磁盘空间不足会伪装成"格式错误"，也会造出半截 wad

**现场**：`C:` 只剩 **2.5 GB**（`D:\` 7.0 GB、`E:\` 68.1 GB）。`mkoverlay` 对 LeeSin 要写
3.4 GB 地图，写到一半报：

```
backtrace: lol::io::Buffer::reserve: size_ = 0x0  count = 0x9c37c1b3
  lol::wad::Archive::write_to_file: path = .../Maps/Shipping/Map11.wad.client
error: impl_reserve(endpos) -> There is not enough space on the disk.
exit=1
```

产物是 `LeeSin.wad.client` **130,613,773 B（完整）** + `Map11.wad.client` **0 B**。

**这污染了一整轮二分**：先前多组 `mkoverlay` 实验返回"0 wad / 700 ms"，我读成"该 mod
不触发地图重写"，实际是**磁盘满直接失败**（同一组在空间恢复后稳定返回 2–3 wad）。
凡是外部工具的实验，必须同时核对**退出码 + 产物是否存在 + 产物大小是否合理**，
只看"没产出"会把失败当结论。

**也解释了 `Inconsistent`**：自研合并那版写 190 MB 时若中途空间不足，`live` 里留下的是
**截断的 wad**，游戏挂载失败报 `WadFile mount failed … Problem: Inconsistent` 并触发
`SOFT_REPAIR`。写盘失败必须让产物**整体不出现**，而不是留下半截文件（当前 `WadBuilder.Write`
先写目标再返回，需要外层用 `.tmp` + 原子改名才能彻底避免，已记入待办）。

**修法（已落盘）**：
- `PickCacheDrive()` 选"比当前盘多 8 GB 且 ≥10 GB 空闲"的最大固定盘；
- `EnsureCacheOnRoomiestDrive()` 在非只读启动时把 `overlay-cache` 与 `live` **搬到该盘**
  （`E:\RoseCache\...`），原路径改成 **junction**，因此 Python 侧与所有既有路径字符串不变；
  两者同卷，`live` 的硬链接依旧成立；旧内容先按文件 `File.Move` 搬，失败则整体放弃；
- `HasRoomFor(path, 6 GB)` 在回落到 mod-tools 之前预检，不足时记
  `overlay build skipped … the cache drive has N MB free and a build can need 6 GB; nothing was written`
  并**不产出任何文件**；
- 只读 CLI（`--wad-info` / `--wad-read` / `--pair-check` / `--sound-report` / `--probe`）不触发搬迁。

**实测**：搬迁后 `C:` 2.5 → **16.25 GB**、`E:` 68 GB 可用，`overlay-cache`/`live` 均为
`ReparsePoint`（junction）；重建 64072 仍 **11,416 ms** —— 说明**地图重写是 mod-tools 的真实
成本，与磁盘余量无关**，本轮只解决了"失败被误读"和"截断产物"两个更危险的问题。

