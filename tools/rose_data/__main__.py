# -*- coding: utf-8 -*-
"""让 `python -m tools.rose_data` 可用。"""

from __future__ import annotations

import sys

from .cli import main

if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
