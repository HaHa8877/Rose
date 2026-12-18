# Rose 更新助手

双击 `D:\cslol\_pack\RoseUpdate.exe`，无需管理员权限或单独安装 Python。适配本机官方 Rose 1.6.3。助手不替换 Rose.exe、不写游戏目录。

## 日常使用

1. 点击「检查版本」，对照本机 Rose、官方发布版本和游戏补丁。右上角可打开作者的发布页。助手不会自动下载安装程序。
2. 游戏打完补丁后，退出 Rose、游戏及客户端，点「预览变化」。新增和改名均为 0 时无需更新。
3. 有差异时点「更新中文表」。助手保留中文表中数据源没有的条目。网络失败先查看记录，稍后重试。
4. 「更新记录」列出最近十批备份。「回滚上次更新」恢复最后一批涉及的所有名称表。该功能拒绝恢复安装目录内的文件。如果与命令行共用备份，注意核对确认框里的批次。

## 皮肤名提示

请在选人前勾选「加载时在桌面提示皮肤名」，保持助手运行，可以最小化。每次启动默认关闭。提示位于桌面左上角，45 秒后消失，点击可提前关闭。

助手只读 Rose 新增的选择日志，从中文表查名，缺失时尝试默认表和英文表，仍缺失则显示 ID。它显示的是选择记录，无法确认实际应用。未记录标准 ID 的自定义模组可能无法提示。独占全屏可能遮挡小窗，可在助手内查看最近选择。官方提交 `5dd38e0` 删除了原位名称显示功能。

## 数据与构建

- 只向 GitHub 查询版本、向 CommunityDragon 查询补丁和皮肤表，不上传本地日志。日志目录为 `%LOCALAPPDATA%\Rose\logs`。
- 名称表在 `%LOCALAPPDATA%\Rose\resources\zh\skin_ids.json`，缓存位于 `state`，备份位于 `data-backup`。未提交的备份暂存在隐藏命名的 `.pending-*` 目录，回滚只处理已提交的批次。
- 本机用 Python 3.12、Tk 和 PyInstaller 6.3.0 构建。运行仓库中的 `scripts\build_data_assistant.ps1` 生成单文件并做隐藏窗口启动自检。使用 `-Python`、`-OutDir` 可更换路径。生成的文件未签名。
- 离线测试命令为 `python -m unittest discover -s tests -p test_rose_assistant.py -v`。
- [Spec Kit 排查记录](../.specify/bugs/loading-skin-name/assessment.md)
