# cslol-bridge —— 让 Rose 在国服（腾讯 ACE）真正换肤

Rose 原版的对局注入走：

```
Rose.exe → injection/tools/ltk_launcher.exe → LTK Manager → ltk_patcher_dll.dll
```

`ltk_patcher_dll` 注入游戏后要在 PE 的 `.rdata` 段里扫描 openssl 的 `CRYPTO_free` 特征，用来装"完整性 hook"。国服 ACE 把游戏 exe 的 9 个段全部改名成 `.ace`，于是必然失败：

```
ltk_patcher_dll::hooks::trust::imp: ossl: .rdata section not found
ltk_patcher_dll::entry: failed to install integrity hook
```

结果：游戏认为 wad 被篡改，全部回退原文件 —— 换肤静默失效，而且 Rose 界面上不会报错。

## 这个 bridge 怎么绕

不改游戏代码、不写游戏内存、不碰 `.rdata`：

1. Rose 的 `CslolOverlayManager`（`injection/overlay/cslol_manager.py`）直接拉起 `_internal\rose-cslol\RoseCslol.exe`（`ShellExecuteW runas` 自提权，拒绝就退回普通进程）；`injection/tools/ltk_launcher.exe` 只留作兼容壳，本版不再经过它；
2. 注入器读 Rose 的皮肤库（`%LOCALAPPDATA%\Rose\skins\<英雄>\<皮肤>\<皮肤>.fantome`，兼容 `skins\<英雄>\<合集>\<皮肤>\<皮肤>.fantome` 的合集布局）和 Rose 自己写的选择（`historic.json` / `pending.json`）；
3. 用 cslol 的 `mod-tools mkoverlay` 生成 overlay，再 `runoverlay` 注入 —— `cslol-dll.dll` 只是 hook `CreateFileA` 把 wad 读取重定向到 overlay，**不修改任何代码段**；
4. 顺手补一层音效修复：皮肤包通常只带 events bank，audio bank 仍是 base 的，会导致"有模型没声音"；注入器按 mod 内 events 包的真实目录，从游戏原包取该皮肤的 audio bank 放进独立 mod（`work\mods\sndfix_<皮肤>\WAD\<英雄>.wad.client`，cslol 只接受与游戏已有 wad 同名的 wad）。

和 Aatrox 那类换肤器是同一套思路，区别是皮肤库、皮肤选择、UI 全部沿用 Rose 自己的。

## 目录

| 文件 | 说明 |
|---|---|
| `injector/RoseCslolInjector.cs` | 注入器源码：overlay 构建、runoverlay、音效修复、`http://127.0.0.1:47312` 推送服务、`--probe/--prune/--test/--test-sound/--warm` |
| `injector/RoseCslolPaths.cs` | 路径探测：`config.ini` → `leaguepath`/`clientpath`/`lockfile`，全仓零硬编码 |
| `injector/RoseCslolBanks.cs` | 游戏 wad 解包后的音效索引（保留真实相对路径） |
| `injector/rose_shim.cs` | 历史遗留：替换 `ltk_launcher.exe` 的 shim（本版由 `cslol_manager` 直接起注入器，不再经过它） |
| `tools/build-injector.ps1` | 编译注入器（先编到 `%TEMP%` 再覆盖，绕开 exe 占用） |
| `tools/build-msi.ps1` | 用 WiX 打 MSI 安装包（微软 Windows Installer） |
| `setup/build-inno.ps1` + `setup/rose-inno.iss` | **推荐**：用 Inno Setup 7 打单文件 setup.exe（53 MB，安装/卸载最快） |
| `setup/build-setup.ps1` | 备选：用 WiX Burn 打单文件 setup.exe（内嵌 MSI，66 MB） |
| `setup/Bundle.wxs` | Burn 工程文件（许可协议、`InstallDir=` 参数） |
| `msi/Product.wxs` | WiX 工程文件 |
| `docs/使用与更新手册.md` | 安装、日常使用、五种更新场景、排障 |

## 快速开始

```powershell
# 1. 编译注入器 + shim（需要 .NET Framework 4 自带的 csc.exe，无需 VS）
.\tools\build-injector.ps1 -RoseRoot "D:\cslol\Rose"

# 2A. 推荐：Inno Setup 7 出单文件 setup.exe（安装/卸载最干净，53 MB）
.\setup\build-inno.ps1 -SrcRoot "D:\cslol\Rose" -Version 1.5.10 -OutDir "D:\cslol\_pack"

# 2B. 只要 MSI（需要 WiX 3.11 工具集）
.\tools\build-msi.ps1 -RoseRoot "D:\cslol\Rose" -WixBin "D:\cslol\_wix\bin"

# 2C. 只要 WiX Burn 版 setup.exe（内嵌上面的 MSI，66 MB）
.\setup\build-setup.ps1 -RoseRoot "D:\cslol\Rose" -WixBin "D:\cslol\_wix\bin" `
    -Version 1.5.10.0 -OutFile "D:\cslol\_pack\Rose换肤版-1.5.10-setup.exe"
```

产物：`Rose换肤版-<版本>-setup.exe`（双击即可安装，含许可协议与安装目录选择）或 `Rose换肤版-<版本>-x64.msi`。

Inno Setup 版行为（`setup/rose-inno.iss`）：

- 需要管理员权限（`PrivilegesRequired=admin`），但允许在命令行或安装向导里选"仅为我安装"（`/CURRENTUSER`）；
- 安装向导默认目录 `{autopf}\Rose`，可自选；默认创建桌面与开始菜单快捷方式；
- 支持中文/英文安装界面（`ChineseSimplified.isl` + `Default.isl`）；
- 卸载只删安装目录内的 `_internal\{logs,overlay,ltf_staging}` 与硬链接，**保留 `%LOCALAPPDATA%\Rose`**（皮肤库、历史记录、注入器日志）。

### setup.exe 会做什么

- 暂存阶段就剔除 `*.py` / `*.cs` / `*.log` / `*test*` / `selftest.ps1` / `*.bak*` 等开发与测试文件，暂存后还有一道自检，发现残留就直接中止打包；
- `hashes.game.txt`（233 MB）在安装包里只存一份，安装时用硬链接补出 `_internal\injection\tools\` 那份，并给 `Users` 授予修改权限（Rose 自己会在启动时更新它）；
- 安装完成后快捷方式指向 `Rose.exe`，首次运行会在选人阶段弹一次 UAC ——那是注入器 `RoseCslol.exe` 在提权（游戏是提权启动的，不提权注入不进去）。

### 不再依赖 LTK Manager

Rose 原本的注入腿（`ltk_launcher.exe → LTK Manager → ltk_patcher_dll`）在本分支里整条删掉了：

- 启动时不再检测 `ltk_launcher.exe` / `LeagueToolFlop.dll` / `ltk-manager.exe`，也不再弹"LTK Manager Missing"；
- 不再读取 LTK Manager 的安装目录、兼容性设置、管理员状态，不再在日志里报 `[ACCOUNT] LTK Manager can't apply skins`；
- `LtfHost.start()` / `check_ltk_settings()` / `check_launcher_settings()` / `check_league_client()` / `sync_saved_mods()` 全部改成空实现；
- 注入改由 `injection/overlay/cslol_manager.py` 的 `CslolOverlayManager` 负责：`mk_run_overlay()` 拉起 `RoseCslol.exe`（`ShellExecuteW runas` 自提权，失败再退回普通进程）并等到对局结束。

## 运行链路

```
Rose UI 选皮肤 → historic.json / pending.json
        ↓
CslolOverlayManager（injection/overlay/cslol_manager.py）
        ↓
分离启动 rose-cslol\RoseCslol.exe（单实例，必要时 runas 提权）
        ↓
读 historic/pending → 解 fantome → mkoverlay → runoverlay
        ↓
cslol-dll hook CreateFileA → 游戏读 overlay 的 wad → 换肤生效
```

排障只看一个文件：`%LOCALAPPDATA%\Rose\cslol-bridge\injector.log`，
出现 `redirected wad: DATA/FINAL/Champions/<英雄>.wad.client` 就说明真的生效了。

## 注意

- 只在本机可见：服务器只下发 `skinId`，别人看到的是你账号真实拥有的皮肤。
- 不修改游戏文件、不写游戏内存，但仍是第三方注入，风险自负。
- `%LOCALAPPDATA%\Rose\config.ini` 是 **GBK(936)** 编码，用 UTF-8 编辑器改会把中文路径写坏。
