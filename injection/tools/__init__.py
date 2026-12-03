#!/usr/bin/env python3
# -*- coding: utf-8 -*-
"""
Tools management package
Locates the cslol injector (RoseCslol.exe) that does the actual skin injection.
"""

from .tools_manager import INJECTOR_EXE, ToolsManager

__all__ = [
    'INJECTOR_EXE',
    'ToolsManager',
]
