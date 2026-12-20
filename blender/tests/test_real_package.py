# SPDX-License-Identifier: GPL-3.0-or-later
"""A real export package, when DEADLOCK_TOOLS_TEST_PACKAGE names one (a package folder or its manifest.json).
Game content is never committed, so this runs only on a machine with the game."""

import os
import tempfile
import time
import unittest

import bpy

from deadlock_tools_blender import importer, package
from deadlock_tools_blender.properties import is_hero

PACKAGE = os.environ.get("DEADLOCK_TOOLS_TEST_PACKAGE", "")


def manifest_path():
    return PACKAGE if PACKAGE.lower().endswith(".json") else os.path.join(PACKAGE, "manifest.json")


@unittest.skipUnless(PACKAGE, "set DEADLOCK_TOOLS_TEST_PACKAGE to an export package")
class RealPackageTests(unittest.TestCase):
    def test_import_save_and_reopen(self):
        bpy.ops.wm.read_homefile(use_empty=True, use_factory_startup=True)
        pkg = package.load(os.path.abspath(manifest_path()))
        result = importer.import_package(pkg, bpy.context)
        print(f"\nREAL {pkg.hero_name}: {result}")
        self.assertEqual(result["collection"], pkg.hero_name)
        self.assertEqual(result["actions"], len(pkg.clips))
        start = pkg.clip(pkg.start_clip)
        self.assertEqual(result["start_action"], start.action_name)
        expected = {c.action_name for c in pkg.clips}

        with tempfile.TemporaryDirectory(prefix="dt-real-") as temp:
            path = os.path.join(temp, "hero.blend")
            started = time.monotonic()
            bpy.ops.wm.save_as_mainfile(filepath=path)
            bpy.ops.wm.open_mainfile(filepath=path)
            print(f"REAL save and reopen: {time.monotonic() - started:.1f} s, {os.path.getsize(path) / 1e6:.1f} MB")

            rig = next(o for o in bpy.context.scene.objects if is_hero(o))
            hero = rig.deadlock_tools
            self.assertEqual(hero.collection.name, pkg.hero_name)
            self.assertEqual({a.name for a in bpy.data.actions}, expected, "every clip, under its readable name")
            self.assertTrue(all(a.use_fake_user for a in bpy.data.actions))
            self.assertEqual(rig.animation_data.action.name, start.action_name)
            self.assertIsNotNone(rig.animation_data.action_slot)
            self.assertTrue(all(c.action is not None for c in hero.clips))
            self.assertEqual(len(hero.weapon_parts) > 0, len(pkg.weapon.parts) > 0)
            bpy.ops.wm.read_homefile(use_empty=True, use_factory_startup=True)


if __name__ == "__main__":
    unittest.main()
