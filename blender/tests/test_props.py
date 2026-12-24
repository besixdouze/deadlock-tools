# SPDX-License-Identifier: GPL-3.0-or-later
"""Props without a skeleton: crates, chairs. The object that stands for the prop is its mesh, or an empty over several."""

import os
import shutil
import tempfile
import unittest

import bpy
from mathutils import Vector

import synthetic
from deadlock_tools_blender import importer, package
from deadlock_tools_blender.properties import active_hero, is_hero


class PropTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.mkdtemp(prefix="dt-prop-")
        self.addCleanup(shutil.rmtree, self.temp, ignore_errors=True)

    def load(self, meshes, **options):
        manifest = synthetic.write_prop_package(os.path.join(self.temp, "Crate_1"), meshes)
        return importer.import_package(package.load(manifest), bpy.context, "ask", **options)

    def test_one_mesh_stands_for_itself(self):
        result = self.load(1)
        prop = bpy.data.objects[result["rig"]]
        self.assertEqual(prop.type, "MESH")
        self.assertTrue(is_hero(prop))
        self.assertEqual(active_hero(bpy.context), prop)
        self.assertEqual(prop.deadlock_tools.kind, "prop")
        self.assertEqual((result["objects"], result["actions"], result["pose"]), (1, 0, "rest"))

    def test_several_meshes_hang_from_one_empty(self):
        result = self.load(3)
        holder = bpy.data.objects[result["rig"]]
        self.assertEqual(holder.type, "EMPTY")
        self.assertEqual(sorted(o.name for o in holder.children), ["crate_0", "crate_1", "crate_2"])
        self.assertEqual({o.name for o in bpy.data.collections["Crate"].objects}, {holder.name, "crate_0", "crate_1", "crate_2"})
        holder.location = Vector((5, 0, 0))
        bpy.context.view_layer.update()
        self.assertAlmostEqual(bpy.data.objects["crate_2"].matrix_world.translation.x, 5, places=4)

    def test_the_cursor_places_it(self):
        bpy.context.scene.cursor.location = (0, 0, 0)
        manifest = synthetic.write_prop_package(os.path.join(self.temp, "Crate_1"), 2)
        bpy.context.scene.cursor.location = (3, 4, 0)
        result = importer.import_package(package.load(manifest), bpy.context, "ask", at_cursor=True)
        self.assertLess((bpy.data.objects[result["rig"]].matrix_world.translation - Vector((3, 4, 0))).length, 1e-4)

    def test_a_hero_without_a_skeleton_is_still_refused(self):
        manifest = synthetic.write_prop_package(os.path.join(self.temp, "Crate_1"), 1)
        with open(manifest, encoding="utf-8") as f:
            text = f.read()
        with open(manifest, "w", encoding="utf-8") as f:
            f.write(text.replace('"kind": "prop"', '"kind": "hero"'))
        with self.assertRaises(importer.ImportFailed):
            importer.import_package(package.load(manifest), bpy.context, "ask")
        self.assertEqual(len(bpy.data.objects), 0)


if __name__ == "__main__":
    unittest.main()
