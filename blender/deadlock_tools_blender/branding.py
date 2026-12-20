# SPDX-License-Identifier: GPL-3.0-or-later
"""Names shared with the app. They must match Directory.Build.props (BrandingTests in the app's tests checks this),
so a rename stays a small edit."""

import os
import tomllib

PRODUCT_NAME = "Deadlock Tools"
DISCLAIMER = "Unofficial, not affiliated with Valve."
DATA_FOLDER_NAME = "DeadlockTools"
ADDON_ID = "deadlock_tools"

# The file the listener writes so the app can find it: port and token.
CONNECTION_FILE_NAME = "blender.json"


def addon_version():
    """The version in blender_manifest.toml, the single place it is written."""
    path = os.path.join(os.path.dirname(__file__), "blender_manifest.toml")
    with open(path, "rb") as f:
        return tomllib.load(f)["version"]


def data_folder():
    """The app's data folder: %LOCALAPPDATA%\\DeadlockTools on Windows, as Branding.DataFolder in the app."""
    base = os.environ.get("LOCALAPPDATA")
    if not base:
        base = os.environ.get("XDG_DATA_HOME") or os.path.join(os.path.expanduser("~"), ".local", "share")
    return os.path.join(base, DATA_FOLDER_NAME)


def connection_path():
    return os.path.join(data_folder(), CONNECTION_FILE_NAME)
