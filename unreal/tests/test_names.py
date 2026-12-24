# SPDX-License-Identifier: MIT
"""The names a package's assets get in Unreal, and the manifest reader they come from."""

import os
import shutil
import tempfile
import unittest

import fixture
from deadlock_tools_unreal import names, package


class _Clip:
    def __init__(self, fps, frames):
        self.fps = fps
        self.frames = frames


class _Package:
    def __init__(self, clips):
        self.clips = clips


class NameTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.mkdtemp(prefix="dt-unreal-names-")
        cls.package = package.load(fixture.write(os.path.join(cls.temp, "Testy_1")))

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.temp, ignore_errors=True)

    def test_asset_names_use_only_letters_digits_and_underscores(self):
        self.assertEqual(names.asset_name("Mo & Krill"), "Mo_Krill")
        self.assertEqual(names.asset_name("Haze | weapon_stand_idle"), "Haze_weapon_stand_idle")
        self.assertEqual(names.asset_name("  ...  ", fallback="Hero"), "Hero")

    def test_the_plan_names_the_mesh_the_skeleton_and_every_clip(self):
        plan = names.plan(self.package)
        self.assertEqual((plan.hero, plan.mesh, plan.skeleton), ("Mo_Krill", "SK_Mo_Krill", "SKEL_Mo_Krill"))
        self.assertEqual(plan.animations[fixture.CLIPS[0]], "A_Mo_Krill_weapon_stand_idle")
        self.assertEqual(len(plan.animations), len(fixture.CLIPS))

    def test_names_that_differ_only_in_case_are_told_apart(self):
        plan = names.plan(self.package)
        self.assertEqual(plan.animations["models/testy/clips/run"], "A_Mo_Krill_run")
        self.assertEqual(plan.animations["models/testy/clips/Run"], "A_Mo_Krill_Run_2")

    def test_a_clip_is_found_by_the_name_unreal_hands_back(self):
        plan = names.plan(self.package)
        self.assertEqual(plan.animation("models_testy_clips_weapon_stand_idle"), "A_Mo_Krill_weapon_stand_idle")
        self.assertIsNone(plan.animation("something else"))

    def test_the_same_package_always_gets_the_same_names(self):
        self.assertEqual(names.plan(self.package), names.plan(self.package))

    def test_the_sample_rate_is_the_whole_rate_most_clips_share(self):
        self.assertEqual(names.sample_rate(self.package), 30)

    def test_the_sample_rate_prefers_slowing_no_clip_down_over_keeping_the_most_keys(self):
        def rate(*groups):
            clips = [_Clip(fps, 40) for fps, count in groups for _ in range(count)]
            return names.sample_rate(_Package(clips))

        # Mo & Krill in build 6916: sampling at 24 would cut keys from 54 clips, sampling at 30 from 4.
        self.assertEqual(rate((18, 1), (20, 1), (21, 2), (23, 1), (24, 51), (30, 50), (38, 2), (60, 2)), 30)
        # Ivy: one odd clip does not pull every other clip off its keys.
        self.assertEqual(rate((24, 18), (30, 111), (35, 1)), 30)
        # A hero that is nearly all at 24 stays at 24.
        self.assertEqual(rate((24, 100), (30, 5)), 24)
        self.assertEqual(rate((30.0005, 3)), 30)

    def test_the_sample_rate_ignores_poses_and_rates_that_are_not_whole(self):
        self.assertIsNone(names.sample_rate(_Package([_Clip(30, 1), _Clip(29.5, 40)])))
        self.assertEqual(names.sample_rate(_Package([_Clip(60, 1), _Clip(24, 12)])), 24)

    def test_the_destination_must_be_a_folder_under_game(self):
        self.assertEqual(names.clean_destination(None), "/Game/DeadlockTools")
        self.assertEqual(names.clean_destination("/Game/Heroes/Deadlock/"), "/Game/Heroes/Deadlock")
        for bad in ("/Engine/Heroes", "/Game/my heroes", "/Game/../Engine", 7):
            with self.assertRaises(ValueError):
                names.clean_destination(bad)

    def test_a_prop_without_a_skeleton_becomes_a_static_mesh(self):
        data = fixture.manifest()
        data.update({"kind": "prop", "hero": {"id": "items/item_crate", "name": "Item Crate", "model": "m"}, "clips": [], "start_clip": None})
        pkg = package.load(fixture.write(os.path.join(self.temp, "Crate_1"), data))
        self.assertFalse(names.has_skeleton(pkg))
        self.assertEqual(names.plan(pkg, names.has_skeleton(pkg)).mesh, "SM_Item_Crate")
        with open(pkg.gltf_path, "w", encoding="utf-8") as f:
            f.write('{"skins": [{"joints": [0]}]}')
        self.assertTrue(names.has_skeleton(pkg))
        self.assertEqual(names.plan(pkg, names.has_skeleton(pkg)).mesh, "SK_Item_Crate")
        # A hero always has one: what the file says about skins is for Unreal's importer to complain about.
        self.assertTrue(names.has_skeleton(package.load(fixture.write(os.path.join(self.temp, "Hero_1")))))

    def test_a_newer_schema_says_to_update_the_plugin(self):
        data = fixture.manifest()
        data["schema"] = 2
        with self.assertRaises(package.ManifestError) as caught:
            package.load(fixture.write(os.path.join(self.temp, "Newer_1"), data))
        self.assertIn("update the plugin", str(caught.exception))
