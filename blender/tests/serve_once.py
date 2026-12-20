# SPDX-License-Identifier: GPL-3.0-or-later
"""End-to-end helper for the app's tests (BlenderAddonTests): a background Blender that serves one import.

  blender --background --factory-startup --python blender/tests/serve_once.py -- <folder>

Writes the synthetic package to <folder>/Testy_1, starts the listener with its connection file at
<folder>/blender.json, imports requests on this (main) thread until one is imported, saves <folder>/sent.blend and
exits 0. Background Blender runs no timers, so this loop stands in for them. Exits 1 after 120 s without an import.
"""

import os
import sys
import time

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [os.path.dirname(HERE), HERE]

import bpy  # noqa: E402

import deadlock_tools_blender as addon  # noqa: E402
import synthetic  # noqa: E402
from deadlock_tools_blender import jobs  # noqa: E402


def main():
    folder = sys.argv[sys.argv.index("--") + 1]
    addon.register()
    synthetic.write_package(os.path.join(folder, "Testy_1"))
    running = jobs.start_listener(os.path.join(folder, "blender.json"))
    print(f"SERVE listening on 127.0.0.1:{running.port}", flush=True)
    code = 1
    deadline = time.monotonic() + 120
    while time.monotonic() < deadline:
        job = jobs.process_one(running)
        if job is not None:
            print(f"SERVE job {job.id}: {job.state.get('status')}", flush=True)
            if job.state.get("status") == "imported":
                bpy.ops.wm.save_as_mainfile(filepath=os.path.join(folder, "sent.blend"))
                code = 0
                break
        time.sleep(0.05)
    time.sleep(0.5)  # the listener thread has already answered; give the reply time to leave
    jobs.stop_listener()
    addon.unregister()
    sys.exit(code)


main()
