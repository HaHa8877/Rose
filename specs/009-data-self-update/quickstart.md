# Quickstart: 官方 Rose 1.6.3 的数据自更新

工作目录一律 `D:\cslol\_repo\Rose`；Python 用 `D:\cslol\_build\venv312\Scripts\python.exe`。

---

## 0. 先看清现状（只读，随时可跑）

```powershell
cd D:\cslol\_repo\Rose
& 'D:\cslol\_build\venv312\Scripts\python.exe' -m tools.rose_data status
```

要看的六行：

| 行 | 什么意思 |
|---|---|
| `data: patch=16.24 content=16.24 built=16.24 verdict=same` | 客户端、数据源、内置数据三者补丁号一致 |
| `data: client=… locale=zh_CN locale_wads=2` | 读到的客户端版本与你实际的语言 |
| `data: tables=21 fresh=21 stale=0 missing=0` | 21 张皮肤表全都新鲜 |
| `data: pool=fine count=3185 valid=1.000 generated=2026-12-09` | 槽位池 3,185 条对得上游戏当前 wad |
| `data: disk free_gb=…` | 低于 0.30 GB 会拒绝建槽位池 |
| `data: dirty=clean` | 没有上一次没写完的批次 |

**判据**：`verdict=same` 且 `stale=0` 且 `pool=fine` 且 `dirty=clean` → 这一局可以直接换肤，不需要刷新。

---

## 1. 场景 A：游戏更新之后（最常见）

```powershell
# ① 看是否要动
& $py -m tools.rose_data status          # 期望 verdict=client_ahead 或 stale

# ② 先预演，看会改哪几张表、加多少条目
& $py -m tools.rose_data refresh --dry-run

# ③ 真写（只写客户端语言，快）
& $py -m tools.rose_data refresh

# ④ 复核
& $py -m tools.rose_data status          # 期望 verdict=same、stale=0、dirty=clean
```

`refresh` 之后进一局自定义，确认换肤生效。

**如果 `status` 报 `verdict=client_ahead`**：客户端比数据源新，说明镜像还没跟上。此时工具什么都不写，等 1–2 天再跑一次即可。**不要**用旧数据硬刷——那会把新皮肤从列表里抹掉。

---

## 2. 场景 B：新皮肤没出现在列表里

```powershell
& $py -m tools.rose_data status
& $py -m tools.rose_data refresh          # 若上面显示 tables 有 stale
```

如果 `refresh` 说 `added=0 changed=0` 而列表里确实没有该皮肤，说明数据源也没有它（镜像滞后），工具已经尽力——等镜像更新。

---

## 3. 场景 C：换肤突然大面积失效，怀疑槽位池过期

```powershell
# ① 自检（只读）
& $py -m tools.rose_data slots

# ② 只有 verdict 是 rebuild 时才重建，且必须显式允许写安装目录
& $py -m tools.rose_data slots --rebuild --allow-install-dir

# ③ 复核
& $py -m tools.rose_data slots
```

重建会下载 9 个哈希分片（223.6 MB）到临时目录，用完即删；耗时约 1.5–2 分钟。**中途不要关终端**——它先写备份再写目标，被打断可以回滚。

---

## 4. 场景 D：改坏了，回到上一次

```powershell
& $py -m tools.rose_data rollback
```

输出 `restored 3 file(s), 3 match, 0 differ` 才算成功。若出现 `differs`，退出码是 10，报告里逐文件列了期望与实际的 sha8。

---

## 5. 什么时候要人动手

| 情况 | 工具能做什么 | 你要做什么 |
|---|---|---|
| 客户端刚更新 | 刷新皮肤表 | 重开 Rose |
| 数据源滞后 | 什么都不写（正确行为） | 等 1–2 天 |
| 槽位池 `thin` | 报告 | 暂不用；等 `rebuild` |
| 槽位池 `rebuild` | 重建 + 自检 | 给 `--allow-install-dir`，别在游戏里跑 |
| Rose 正在运行 | 拒绝写入（退出码 8） | 关掉 Rose 再跑 |
| 磁盘 < 0.30 GB | 拒绝（退出码 9） | 清点空间 |
| 缺管理员权限写安装目录 | 明确失败（退出码 7） | 用管理员终端，或只刷新皮肤表 |

---

## 6. 已知坑

1. **`zh` 与 `zh_CN`**：数据目录是 `zh`，客户端 locale 是 `zh_CN`，必须走显式映射；不要靠"目录里有什么"推断。
2. **`chromas.json` 404**：chroma 信息只能从 `skins.json` 的 `chromaPath` 取。
3. **GitHub 速率限制**：未认证 API 只有 60 次/小时；工具走 `raw.communitydragon.org`，不走 API。
4. **`resources\` 有 21 个子目录**：列文件要 `-Recurse`，顶层是空的。
5. **`default` 与 `en` 只差 9 字节**：两份都要写，不要"去重"。
