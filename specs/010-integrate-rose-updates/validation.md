# 010 验证记录 · 2026-12-19

## 结论

本机测试包为 `D:\cslol\_pack\Rose-010\Rose\Rose.exe`，与同级 `_internal` 配套。托盘整合和名称维护已实现。N1 未通过验收，现有官方版本不提供原生加载名称替换功能。

| 范围 | 证据 | 状态 |
|---|---|---|
| N1 | 用户确认原画正确但仍显示默认名称。原生位置未修改。没有当前版本四组加载对照图 | 未修复 |
| U1 | 托盘重复点击复用窗口。窗口开关三次、进程内线程收尾测试重复 10 轮。交付目录无 RoseUpdate.exe | 组件通过，完整启动未验 |
| U2 | 临时数据完成新增、改名、保留、重载两次、回滚、上游冲突和并发检查。全量逐条读回本机 21 个语言表，中文 9,427 项，预览增改均为零 | 数据和组件通过 |
| 程序升级 | 模拟用户拒绝升级，验证明确告知会覆盖本地集成 | 通过 |
| 组队 | 本地没有正式中继配置，未嵌入私有地址，保留上游环境配置入口 | 未验，缺配置无法使用 |

## 可复现测试

在仓库根目录使用 `build\venv010\Scripts\python.exe`，Python 3.12.12，按 requirements.txt 建立隔离环境。

- `python -B -X utf8 -m unittest discover -s tests -p "test_*.py"` 20 项通过。
- `python -B -X utf8 -m unittest pengu.tests.test_skin_mapping utils.tests.test_tray_diagnostics utils.tests.test_tray_quit launcher.tests.test_update_sequence` 14 项通过。
- `scripts/build_local_rose.ps1` 创建不启动客户端的诊断版，运行 `--maintenance-self-test` 后构建常规 Windows 目录版。构建输出使用新目录。生产脚本的中继检查未更改。
- 诊断版自检退出 0。两版的内嵌归档逐项一致，含 826 个 Python 模块，1,181 个配套文件内容一致。交付版本保留原版管理员清单，无控制台，未签名。主程序 SHA256 为 `D977C8C019C897BD597CE6C2DBBA268A02E32492EEFA73BFE66E09A3515E9558`。

## 测试发现

- 首次多线程窗口退出测试出现 Tcl_AsyncDelete。将窗口对象清理移回创建线程后重复验证通过。
- 首次打包缺少 numpy._core._exceptions，已在 Rose.spec 显式包含并复验。
- 预览将三个名称末尾空格误判为改名，统一比较前去除首尾空白，增加回归测试。
- 未关闭用户正在运行的 Rose、旧助手或游戏客户端。未在真实对局运行测试包，没有修改用户的名称表或游戏数据。
