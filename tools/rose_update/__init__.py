# -*- coding: utf-8 -*-
"""Rose 更新手册的只读工具（008）。

放进 `tools/`,而不是 `injection/`：后者是上游 vendored 的地盘，跟版时会被整体覆盖。

命令见 `contracts/cli.md`：`status` / `check` / `refresh` / `version-check` / `vendor-diff`。
"""

__all__ = ["paths", "logs", "wadread", "patch", "sources", "state", "slots", "report", "cli"]

SCHEMA = 1
