# SPDX-License-Identifier: MIT
"""A real package, sent over the listener and imported by Unreal. Needs Unreal's Python and
DEADLOCK_TOOLS_TEST_PACKAGE (the manifest.json of a hero exported by the app); skipped otherwise.
DEADLOCK_TOOLS_TEST_PROP: the manifest.json of a prop without a skeleton."""

import http.client
import json
import os
import shutil
import tempfile
import threading
import time
import unittest

try:
    import unreal
except ImportError:
    unreal = None

MANIFEST = os.environ.get("DEADLOCK_TOOLS_TEST_PACKAGE")
PROP_MANIFEST = os.environ.get("DEADLOCK_TOOLS_TEST_PROP")
DESTINATION = "/Game/DeadlockToolsTest"


@unittest.skipIf(unreal is None, "needs Unreal's Python")
@unittest.skipIf(not MANIFEST, "set DEADLOCK_TOOLS_TEST_PACKAGE to an exported manifest.json")
class RealImportTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        from deadlock_tools_unreal import jobs, names, package
        cls.jobs = jobs
        cls.package = package.load(MANIFEST)
        cls.plan = names.plan(cls.package)
        cls.assets = unreal.get_editor_subsystem(unreal.EditorAssetSubsystem)
        cls.temp = tempfile.mkdtemp(prefix="dt-unreal-import-")
        cls.connection = os.path.join(cls.temp, "unreal.json")
        cls.listener = jobs.start_listener(cls.connection, tick=False)
        cls.first = cls.send()
        cls.second = cls.send()

    @classmethod
    def tearDownClass(cls):
        cls.jobs.stop_listener()
        shutil.rmtree(cls.temp, ignore_errors=True)

    @classmethod
    def send(cls):
        """The app's side on a thread, the game thread's side here: what the editor does once a frame."""
        answer = {}

        def post():
            conn = http.client.HTTPConnection("127.0.0.1", cls.listener.port, timeout=900)
            try:
                conn.request("POST", "/v1/import", body=json.dumps({"manifest": MANIFEST, "destination": DESTINATION, "wait": 600}),
                             headers={"Content-Type": "application/json", "Authorization": f"Bearer {cls.listener.token}"})
                response = conn.getresponse()
                answer["status"], answer["body"] = response.status, json.loads(response.read())
            except Exception as e:  # reported by the assertions below
                answer["status"], answer["body"] = 0, {"error": repr(e)}
            finally:
                conn.close()

        thread = threading.Thread(target=post)
        thread.start()
        deadline = time.monotonic() + 900
        while thread.is_alive() and time.monotonic() < deadline:
            if cls.jobs.process_one(cls.listener) is None:
                time.sleep(0.05)  # lets the listener's thread run
        thread.join(5)
        return answer

    def test_the_listener_answers_with_what_was_imported(self):
        self.assertEqual(self.first.get("status"), 200, self.first)
        body = self.first["body"]
        self.assertEqual(body["status"], "imported", body)
        self.assertEqual(body["hero"], self.package.hero_name)
        self.assertEqual(body["folder"], f"{DESTINATION}/{self.plan.hero}")
        self.assertEqual(body["warnings"], [])
        self.assertFalse(body["updated"])

    def test_one_skeletal_mesh_with_its_skeleton_and_materials(self):
        body = self.first["body"]
        self.assertEqual(body["skeletal_mesh"].rsplit(".", 1)[-1], self.plan.mesh)
        self.assertEqual(body["skeleton"].rsplit(".", 1)[-1], self.plan.skeleton)
        mesh = self.assets.load_asset(body["skeletal_mesh"])
        self.assertIsInstance(mesh, unreal.SkeletalMesh)
        self.assertEqual(mesh.skeleton.get_path_name(), body["skeleton"])
        slots = {str(m.material_slot_name) for m in mesh.materials}
        self.assertEqual(slots, {m["name"] for m in self.package.materials})
        self.assertTrue(all(m.material_interface is not None for m in mesh.materials))
        self.assertEqual(body["materials"], len(self.package.materials))
        self.assertGreater(body["textures"], 0)

    def test_the_hero_is_as_tall_in_centimetres_as_the_file_says_in_metres(self):
        with open(self.package.gltf_path, encoding="utf-8") as f:
            gltf = json.load(f)
        tops = [gltf["accessors"][p["attributes"]["POSITION"]]["max"][1] for m in gltf["meshes"] for p in m["primitives"]]
        bounds = self.assets.load_asset(self.first["body"]["skeletal_mesh"]).get_bounds()
        top = bounds.origin.z + bounds.box_extent.z
        self.assertAlmostEqual(top, max(tops) * 100, delta=max(tops) * 100 * 0.03)

    def test_every_clip_is_an_animation_sequence_with_its_frames(self):
        body = self.first["body"]
        self.assertEqual(body["animations"], len(self.package.clips))
        rate = body["fps"]
        for clip in self.package.clips:
            path = f"{body['folder']}/Animations/{self.plan.animations[clip.gltf_name]}"
            sequence = self.assets.load_asset(path)
            self.assertIsInstance(sequence, unreal.AnimSequence, f"{clip.gltf_name} -> {path}")
            self.assertEqual(sequence.get_skeleton().get_path_name(), body["skeleton"])
            if clip.frames > 1 and abs(clip.fps - rate) <= 0.05:
                self.assertEqual(sequence.get_editor_property("number_of_sampled_keys"), clip.frames, clip.gltf_name)
                self.assertAlmostEqual(unreal.AnimationLibrary.get_sequence_length(sequence), clip.duration, delta=0.02)

    def test_sending_the_hero_again_updates_the_same_assets(self):
        self.assertEqual(self.second.get("status"), 200, self.second)
        again = self.second["body"]
        self.assertEqual(again["status"], "imported", again)
        self.assertTrue(again["updated"])
        for key in ("skeletal_mesh", "skeleton", "animations", "materials", "textures"):
            self.assertEqual(again[key], self.first["body"][key], key)
        self.assertEqual(again["assets"], self.first["body"]["assets"], "a second set of assets appeared")
        listed = self.assets.list_assets(again["folder"], recursive=True, include_folder=False)
        self.assertEqual(len(listed), again["assets"])


@unittest.skipIf(unreal is None, "needs Unreal's Python")
@unittest.skipIf(not PROP_MANIFEST, "set DEADLOCK_TOOLS_TEST_PROP to the manifest.json of a prop without a skeleton")
class PropImportTests(unittest.TestCase):
    def test_a_prop_without_a_skeleton_arrives_as_one_static_mesh(self):
        from deadlock_tools_unreal import importer, names, package
        pkg = package.load(PROP_MANIFEST)
        result = importer.import_package(pkg, DESTINATION)
        assets = unreal.get_editor_subsystem(unreal.EditorAssetSubsystem)
        self.assertIsNone(result["skeletal_mesh"])
        self.assertIsNone(result["skeleton"])
        self.assertEqual((result["animations"], result["warnings"]), (0, []))
        mesh = assets.load_asset(result["static_mesh"])
        self.assertIsInstance(mesh, unreal.StaticMesh)
        self.assertEqual(mesh.get_name(), names.plan(pkg, skeleton=False).mesh)
        self.assertGreater(result["textures"], 0)
        with open(pkg.gltf_path, encoding="utf-8") as f:
            gltf = json.load(f)
        tops = [gltf["accessors"][p["attributes"]["POSITION"]]["max"][1] for m in gltf["meshes"] for p in m["primitives"]]
        bounds = mesh.get_bounds()
        self.assertAlmostEqual(bounds.origin.z + bounds.box_extent.z, max(tops) * 100, delta=2)
