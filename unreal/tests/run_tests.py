# SPDX-License-Identifier: MIT
"""The plugin's tests.

  python unreal/tests/run_tests.py
      the pure parts (manifest reader, names, listener over real HTTP); no Unreal needed
  UnrealEditor-Cmd.exe <project.uproject> -run=pythonscript -script="<repo>/unreal/tests/run_tests.py" -unattended -nullrhi
      the same inside Unreal, plus a real import when DEADLOCK_TOOLS_TEST_PACKAGE names an exported manifest.json

DEADLOCK_TOOLS_TEST_RESULT: a file to write the outcome to as JSON (Unreal's own exit code says little).
The tests are unittest cases. Exits 1 when a test failed and Python owns the process.
"""

import io
import json
import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)
# Inside Unreal the installed plugin is already on the path and comes first; plain Python uses the repository's copy.
sys.path.append(os.path.join(os.path.dirname(HERE), "DeadlockTools", "Content", "Python"))

try:
    import unreal
except ImportError:
    unreal = None


def main():
    # Unreal keeps modules between runs in one session: load the tests afresh.
    for name in [n for n in sys.modules if n.startswith("test_")]:
        del sys.modules[name]
    suite = unittest.TestLoader().discover(HERE, pattern="test_*.py", top_level_dir=HERE)
    stream = io.StringIO()
    result = unittest.TextTestRunner(stream=stream, verbosity=2).run(suite)
    report = stream.getvalue()
    summary = (f"PLUGIN TESTS: {result.testsRun} run, {len(result.failures)} failed, {len(result.errors)} errors, "
               f"{len(result.skipped)} skipped")
    ok = result.wasSuccessful() and result.testsRun > 0
    out = os.environ.get("DEADLOCK_TOOLS_TEST_RESULT")
    if out:
        with open(out, "w", encoding="utf-8") as f:
            json.dump({"ok": ok, "run": result.testsRun, "failed": len(result.failures), "errors": len(result.errors),
                       "skipped": [f"{test.id()}: {reason}" for test, reason in result.skipped],
                       "summary": summary, "report": report, "in_unreal": unreal is not None}, f, indent=1)
    if unreal is not None:
        (unreal.log if ok else unreal.log_error)(report + "\n" + summary)
    else:
        print(report)
        print(summary)
        sys.exit(0 if ok else 1)


main()
