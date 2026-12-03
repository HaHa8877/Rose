# Requirements Checklist — 002-fix-paths-and-loading-name

- [x] 每个用户故事都标注了优先级（P1/P2/P3），且 P1 单独实现即可交付价值
- [x] 每个用户故事都有 Independent Test，且不依赖其它故事先完成
- [x] Acceptance Scenarios 全部采用 Given/When/Then 结构
- [x] 功能需求以 MUST 表述，可判定（14 条 FR）
- [x] 需求无实现泄漏（未指定类名/函数名作为合同，只约束行为与产出）
- [x] 硬编码路径问题有源码证据（行号）与删除要求（FR-001/002/003）
- [x] 加载名问题覆盖时序竞争、换选、语言回落、缺资源、陈旧握手五类失败模式（FR-004~FR-011）
- [x] 可度量成功标准 6 条，含修复前/修复后的对照判据（SC-001/SC-005）
- [x] 边界条件覆盖 GBK/UTF-8 混写、路径两种写法、客户端未启动、多次改选、原皮、特殊字符、空格/中文路径
- [x] 明确列出假设（config 单一来源、复用 loading_name、不改注入方式、无 CI）
- [x] 明确列出范围外（下载器、打包路线、客户端 UI）
- [x] 无 `NEEDS CLARIFICATION` 残留
- [x] 测试先行要求被写成独立用户故事（US3）并落到可执行探针（FR-012）
- [x] 回归要求写清主链路不变（FR-013）与验证命令

## 结论

Spec 可进入 `/speckit-plan`。无阻塞项。
