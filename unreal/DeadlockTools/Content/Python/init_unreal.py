# SPDX-License-Identifier: MIT
"""Unreal runs this file when the editor starts, for every enabled plugin that has one.

It starts the listener the Deadlock Tools app sends packages to. Commandlets (cooking, tests, builds) also run this
file: there it does nothing, so they never take the app's connection away from an open editor.
"""

import traceback

import unreal

try:
    from deadlock_tools_unreal import jobs

    if jobs.is_commandlet():
        unreal.log("Deadlock Tools: a commandlet is running, so the listener stays off.")
    else:
        listener = jobs.start_listener()
        unreal.log(f"Deadlock Tools: listening on 127.0.0.1:{listener.port} for packages from the app.")
except Exception:  # the editor must start whatever happens here
    unreal.log_error("Deadlock Tools: the listener did not start.\n" + traceback.format_exc())
