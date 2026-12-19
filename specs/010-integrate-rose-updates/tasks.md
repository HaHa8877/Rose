# 010 工作清单
## Phase 1 · Setup
- [x] T001 核对 specs/010-integrate-rose-updates/spec.md 和现有测试基线。
## Phase 2 · Foundational
- [x] T002 在 tools/rose_data/local_names.py 定义 data-model.md 的 LocalNames.schema 与 LocalNames.entries。
## Phase 3 · 原生位置
- [ ] T003 [US1] 在 validation.md 对照四种真实原生加载卡片并核验 FR-001、002。
## Phase 4 · 托盘整合
- [x] T004 [US2] 在 utils/integration/tray_manager.py、tools/rose_data/assistant.py 加入单窗口入口，移除弹窗和独立后台需求。
- [x] T005 [US2] 在 launcher/core/launcher.py 明示程序升级影响，检查后独立确认。
## Phase 5 · 数据维护
- [x] T006 [US3] 在 tools/rose_data/local_names.py 实现预览、冲突处理、备份和回滚。
- [x] T007 [P] [US3] 修正 pengu/processing/skin_mapping.py 重名和旧值残留。
- [x] T008 [US3] 在 tests/test_local_names.py 验证离线与重启场景。
## Phase 6 · 交付
- [x] T009 验证目录式测试包并在 validation.md 记录结果。
- [ ] T010 完整实机启动、重复启动、退出与组队验收。
## Dependencies & Execution Order
T001 后先 T002。T003 独立进行。T004 与 T005 可独立检查，T006 与 T007 可分开验证，再进行 T008、T009、T010。
