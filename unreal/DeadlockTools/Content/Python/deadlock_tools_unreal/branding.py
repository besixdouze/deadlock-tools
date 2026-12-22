# SPDX-License-Identifier: MIT
"""Names shared with the app. They must match Directory.Build.props (UnrealContractTests in the app's tests checks this),
so a rename stays a small edit."""

import json
import os

PRODUCT_NAME = "Deadlock Tools"
DISCLAIMER = "Unofficial, not affiliated with Valve."
DATA_FOLDER_NAME = "DeadlockTools"
PLUGIN_NAME = "DeadlockTools"

# The file the listener writes so the app can find it: port and token.
CONNECTION_FILE_NAME = "unreal.json"


def plugin_folder():
    """The plugin's own folder: this file sits in <plugin>/Content/Python/deadlock_tools_unreal."""
    return os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "..", ".."))


def plugin_version():
    """VersionName in DeadlockTools.uplugin, the single place it is written."""
    with open(os.path.join(plugin_folder(), PLUGIN_NAME + ".uplugin"), encoding="utf-8-sig") as f:
        return json.load(f)["VersionName"]


def data_folder():
    """The app's data folder: %LOCALAPPDATA%\\DeadlockTools on Windows, as Branding.DataFolder in the app."""
    base = os.environ.get("LOCALAPPDATA")
    if not base:
        base = os.environ.get("XDG_DATA_HOME") or os.path.join(os.path.expanduser("~"), ".local", "share")
    return os.path.join(base, DATA_FOLDER_NAME)


def connection_path():
    return os.path.join(data_folder(), CONNECTION_FILE_NAME)
