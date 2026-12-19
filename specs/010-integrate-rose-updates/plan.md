# Implementation Plan · Rose 托盘内维护中文名
## Summary
保持原版目录布局，复用 Rose 托盘，取消桌面提示。维护窗口独立核对名称补充和回滚。原生加载文字单列实机验收，缺少支持路径时明确阻塞。
## Technical Context
Windows、Python 3.12、Tk、pystray、psutil 与现有 PyInstaller。主程序版本 1.6.3，测试产物隔离，保留原安装。
## Constitution Check
I 失败显示原因和重试办法。II 验证备份与最终文件并复读。III 补充表版本化。IV 只写 Rose 的名称补充目录，无游戏修改。V 可回滚到缺失状态。设计前后检查一致。
## Project Structure
### Documentation
见同目录研究、数据模型、托盘契约和验证指南。
### Source Code
tools/rose_data 管理本地中文名，pengu/processing/skin_mapping.py 读取，utils/integration/tray_manager.py 提供入口。tests 单独测试。
