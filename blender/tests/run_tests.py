# SPDX-License-Identifier: GPL-3.0-or-later
"""Run the add-on tests inside Blender (its bundled Python has bpy):

  blender --background --factory-startup --python-exit-code 1 --python blender/tests/run_tests.py
  ... --python blender/tests/run_tests.py -- -k frame_rate          only tests whose name contains frame_rate
  DEADLOCK_TOOLS_TEST_PACKAGE=<export folder> ...                    also check a real package (test_real_package)

Exits 0 when every test passed, 1 otherwise. The tests are unittest cases, so pytest can collect them too where
the bpy module is installed.
"""

import os
import sys
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path[:0] = [os.path.dirname(HERE), HERE]

import deadlock_tools_blender as addon  # noqa: E402  (needs the path above)


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    loader = unittest.TestLoader()
    if "-k" in argv:
        loader.testNamePatterns = [f"*{argv[argv.index('-k') + 1]}*"]
    addon.register()
    try:
        suite = loader.discover(HERE, pattern="test_*.py", top_level_dir=HERE)
        result = unittest.TextTestRunner(stream=sys.stdout, verbosity=2).run(suite)
    finally:
        addon.unregister()
    print(f"ADDON TESTS: {result.testsRun} run, {len(result.failures)} failed, {len(result.errors)} errors, "
          f"{len(result.skipped)} skipped")
    sys.stdout.flush()
    sys.exit(0 if result.wasSuccessful() and result.testsRun > 0 else 1)


main()
