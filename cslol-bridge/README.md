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

1. 把 `injection/tools/ltk_launcher.exe` 换成一个 C# shim（约 5.5 KB），Rose 一只调用它就静默拉起注入器；
2. 注入器读 Rose 的皮肤库（`%LOCALAPPDATA%\Rose\skins\<英雄>\<皮肤>\<皮肤>.fantome`）和 Rose 自己写的选择（`historic.json`）；
3. 用 cslol 的 `mod-tools mkoverlay` 生成 overlay，再 `runoverlay` 注入 —— `cslol-dll.dll` 只是 hook `CreateFileA` 把 wad 读取重定向到 overlay，**不修改任何代码段**；
4. 顺手补一层音效修复：皮肤包通常只带 events bank，audio bank 仍是 base 的，会导致"有模型没声音"；注入器从游戏原包取该皮肤的 audio bank，改名成 base 名一起打进 overlay。

和 Aatrox 那类换肤器是同一套思路，区别是皮肤库、皮肤选择、UI 全部沿用 Rose 自己的。

## 目录

| 文件 | 说明 |
|---|---|
| `injector/RoseCslolInjector.cs` | 注入器源码：overlay 构建、runoverlay、音效修复、`http://127.0.0.1:47312` 推送服务 |
| `injector/rose_shim.cs` | 替换 `ltk_launcher.exe` 的 shim：静默拉起注入器后立刻返回 |
| `build/build-injector.ps1` | 编译 shim + 注入器 |
| `build/build-msi.ps1` | 用 WiX 打 MSI 安装包（微软 Windows Installer） |
| `installer/Product.wxs` | WiX 工程文件 |
| `docs/使用与更新手册.md` | 安装、日常使用、五种更新场景、排障 |

## 快速开始

```powershell
# 1. 编译（需要 .NET Framework 4 自带的 csc.exe，无需 VS）
.\build\build-injector.ps1 -RoseRoot "D:\cslol\Rose"

# 2. 打 MSI（需要 WiX 3.11 工具集）
.\build\build-msi.ps1 -RoseRoot "D:\cslol\Rose" -WixBin "D:\cslol\_wix\bin"
```

产物：`Rose换肤版-<版本>-x64.msi`。

## 运行链路

```
Rose UI 选皮肤 → historic.json
        ↓
Rose 调用 ltk_launcher.exe（= shim）
        ↓
shim 分离启动 rose-cslol\RoseCslol.exe（单实例）
        ↓
读 historic.json → 解 fantome → mkoverlay → runoverlay
        ↓
cslol-dll hook CreateFileA → 游戏读 overlay 的 wad → 换肤生效
```

排障只看一个文件：`%LOCALAPPDATA%\Rose\cslol-bridge\injector.log`，
出现 `redirected wad: DATA/FINAL/Champions/<英雄>.wad.client` 就说明真的生效了。

## 注意

- 只在本机可见：服务器只下发 `skinId`，别人看到的是你账号真实拥有的皮肤。
- 不修改游戏文件、不写游戏内存，但仍是第三方注入，风险自负。
- `%LOCALAPPDATA%\Rose\config.ini` 是 **GBK(936)** 编码，用 UTF-8 编辑器改会把中文路径写坏。
