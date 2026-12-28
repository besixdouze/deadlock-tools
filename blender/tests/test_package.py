# SPDX-License-Identifier: GPL-3.0-or-later
"""manifest.json checks: pure Python, the same code the listener thread runs before anything reaches Blender."""

import copy
import json
import os
import shutil
import tempfile
import unittest

import synthetic
from deadlock_tools_blender import package

FIXTURES = os.path.join(os.path.dirname(os.path.abspath(__file__)), "fixtures")


class PackageTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.mkdtemp(prefix="dt-package-")
        self.data = synthetic.manifest()

    def tearDown(self):
        shutil.rmtree(self.temp, ignore_errors=True)

    def write(self, data=None, gltf="testy.gltf", folder=None):
        folder = folder or os.path.join(self.temp, "pkg")
        os.makedirs(folder, exist_ok=True)
        if gltf:
            with open(os.path.join(folder, gltf), "w", encoding="utf-8") as f:
                f.write('{"asset": {"version": "2.0"}}')
        return synthetic.write_manifest(folder, self.data if data is None else data)

    def problem(self, data, gltf="testy.gltf"):
        with self.assertRaises(package.ManifestError) as caught:
            package.load(self.write(data, gltf))
        return str(caught.exception)

    def test_a_valid_manifest_loads(self):
        pkg = package.load(self.write())
        self.assertEqual(pkg.hero_name, "Testy")
        self.assertEqual(len(pkg.clips), 4)
        self.assertEqual(pkg.fps, 30)
        self.assertEqual(pkg.clip(synthetic.START_CLIP).frames, 31)
        self.assertEqual(pkg.weapon.parts[1], package.WeaponPart("body", "holster"))
        self.assertTrue(pkg.gltf_path.endswith(os.path.join("pkg", "testy.gltf")))

    def test_the_manifest_the_app_writes_loads(self):
        """fixtures/app_manifest.json is the app's own sample; the app's tests keep it equal to what it writes."""
        with open(os.path.join(FIXTURES, "app_manifest.json"), encoding="utf-8") as f:
            data = json.load(f)
        pkg = package.load(self.write(data, gltf=data["gltf"]))
        self.assertEqual(pkg.hero_id, data["hero"]["id"])
        self.assertEqual([c.gltf_name for c in pkg.clips], [c["gltf_name"] for c in data["clips"]])
        self.assertEqual(pkg.start_clip, data["start_clip"])

    def test_a_newer_schema_asks_for_a_newer_addon(self):
        data = dict(self.data, schema=2)
        self.assertIn("update the add-on", self.problem(data))
        data["schema"] = 0
        self.assertIn("export the hero again", self.problem(data))

    def test_every_problem_is_named_at_once(self):
        data = copy.deepcopy(self.data)
        del data["hero"]["name"]
        data["clips"][0]["fps"] = "fast"
        data["weapon"]["confidence"] = "maybe"
        message = self.problem(data)
        for expected in ("hero.name is missing", "clips[0].fps must be a number", "weapon.confidence 'maybe'"):
            self.assertIn(expected, message)

    def test_the_gltf_must_stay_inside_the_package(self):
        for gltf in ("../testy.gltf", "sub/../../testy.gltf", "C:/testy.gltf", "/testy.gltf", "\\\\server\\x.gltf"):
            with self.subTest(gltf=gltf):
                self.assertIn("must", self.problem(dict(self.data, gltf=gltf)))
        self.assertIn("not a .gltf", self.problem(dict(self.data, gltf="testy.txt"), gltf="testy.txt"))

    def test_a_missing_gltf_file_is_named(self):
        self.assertIn("missing from the package", self.problem(self.data, gltf=None))

    def test_animation_names_must_fit_the_importer(self):
        data = copy.deepcopy(self.data)
        data["clips"][0]["gltf_name"] = "a" * 64
        self.assertIn("longer than 63 bytes", self.problem(data))
        data["clips"][0]["gltf_name"] = "a" * 63
        data["start_clip"] = "a" * 63
        package.load(self.write(data))

    def test_clip_names_are_unique_and_the_start_clip_is_one_of_them(self):
        data = copy.deepcopy(self.data)
        data["clips"][1]["gltf_name"] = data["clips"][0]["gltf_name"]
        self.assertIn("appears twice", self.problem(data))
        self.assertIn("is not one of the clips", self.problem(dict(self.data, start_clip="models/other/idle")))

    def test_the_pose_after_import_defaults_to_the_start_clip_and_must_be_known(self):
        pkg = package.load(self.write())
        self.assertEqual((pkg.start_pose, pkg.rest_pose_weapon), ("clip", "shown"), "older packages play the start clip")
        pkg = package.load(self.write(dict(self.data, start_pose="rest", rest_pose_weapon="hidden")))
        self.assertEqual((pkg.start_pose, pkg.rest_pose_weapon), ("rest", "hidden"))
        self.assertIn("start_pose 'lobby' is not one of rest, clip", self.problem(dict(self.data, start_pose="lobby")))
        self.assertIn("rest_pose_weapon 'gone'", self.problem(dict(self.data, rest_pose_weapon="gone")))

    def test_held_items_are_optional_and_checked(self):
        self.assertEqual(package.load(self.write()).held_items, [], "older packages list none")
        parts = [{"mesh": "cape", "material": None}, {"mesh": "body", "material": "holster"}]
        pkg = package.load(self.write(dict(self.data, held_items=parts)))
        self.assertEqual([(p.mesh, p.material) for p in pkg.held_items], [("cape", None), ("body", "holster")])
        self.assertIn("held_items[0] must be an object", self.problem(dict(self.data, held_items=["cape"])))
        self.assertIn("held_items must be a list", self.problem(dict(self.data, held_items="cape")))

    def test_only_an_absolute_path_to_a_manifest_json(self):
        path = self.write()
        other = os.path.join(os.path.dirname(path), "notes.json")
        shutil.copy(path, other)
        cases = {
            other: "Only a manifest.json",
            "pkg/manifest.json": "must be absolute",
            os.path.join(self.temp, "nothing", "manifest.json"): "No such file",
            "": "No manifest path",
            None: "No manifest path",
        }
        for value, expected in cases.items():
            with self.subTest(value=value):
                with self.assertRaises(package.ManifestError) as caught:
                    package.load(value)
                self.assertIn(expected, str(caught.exception))

    def test_broken_json_and_oversized_files_are_refused(self):
        path = self.write()
        with open(path, "w", encoding="utf-8") as f:
            f.write("{not json")
        with self.assertRaises(package.ManifestError) as caught:
            package.load(path)
        self.assertIn("not readable JSON", str(caught.exception))

        self.write()
        limit = package.MAX_MANIFEST_BYTES
        package.MAX_MANIFEST_BYTES = 100
        try:
            with self.assertRaises(package.ManifestError) as caught:
                package.load(path)
            self.assertIn("a manifest is at most 100", str(caught.exception))
        finally:
            package.MAX_MANIFEST_BYTES = limit

    def test_unknown_keys_are_ignored(self):
        data = copy.deepcopy(self.data)
        data["something_new"] = {"from": "a newer app"}
        data["clips"][0]["new_field"] = 1
        self.assertEqual(len(package.load(self.write(data)).clips), 4)


if __name__ == "__main__":
    unittest.main()
