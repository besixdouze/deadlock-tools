# SPDX-License-Identifier: MIT
"""Serves one import in an editor without a window, then stops: the other end of the app's end-to-end test
(UnrealPluginTests.TheAppSendsAPackageIntoUnreal).

  UnrealEditor-Cmd.exe <project.uproject> -run=pythonscript -script="<repo>/unreal/tests/serve_once.py" -unattended -nullrhi
  DEADLOCK_TOOLS_TEST_CONNECTION: where the listener writes its connection file
"""

import os
import time

from deadlock_tools_unreal import jobs

listener = jobs.start_listener(os.environ["DEADLOCK_TOOLS_TEST_CONNECTION"], tick=False)
try:
    deadline = time.monotonic() + 900
    served = None
    while served is None and time.monotonic() < deadline:
        served = jobs.process_one(listener)
        if served is None:
            time.sleep(0.05)  # lets the listener's thread run
    time.sleep(1.0)  # the answer leaves on the listener's thread
finally:
    jobs.stop_listener()
