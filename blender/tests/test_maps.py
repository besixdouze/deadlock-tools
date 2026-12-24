# SPDX-License-Identifier: GPL-3.0-or-later
"""Maps: the add-on's own reader, one collection per kind of object, and nothing left behind by a bad file."""

import os
import shutil
import tempfile
import unittest

import bpy
from mathutils import Vector

import synthetic
from deadlock_tools_blender import importer, package


class MapTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.mkdtemp(prefix="dt-map-")
        self.addCleanup(shutil.rmtree, self.temp, ignore_errors=True)
        synthetic.reset()
        self.addCleanup(synthetic.reset)
        self.folder = os.path.join(self.temp, "Testville_1")

    def load(self, change=None, **options):
        manifest = synthetic.write_map_package(self.folder, change)
        return importer.import_package(package.load(manifest), bpy.context, "ask", **options)

    def test_every_kind_has_its_collection_and_the_skyline_starts_hidden(self):
        result = self.load()
        self.assertEqual((result["objects"], result["actions"]), (4, 0))
        groups = {c.name: c for c in bpy.data.collections[result["collection"]].children}
        self.assertEqual(set(groups), {"Testville scenery", "Testville decals", "Testville backdrop"})
        self.assertEqual([n for n, c in groups.items() if c.hide_viewport and c.hide_render], ["Testville backdrop"])
        holder = bpy.data.objects[result["rig"]]
        self.assertEqual((holder.type, holder.name, len(holder.children)), ("EMPTY", "Testville", 3))
        self.assertEqual(holder.deadlock_tools.kind, "map")

    def test_the_mesh_arrives_whole_and_upright(self):
        self.load()
        mesh = bpy.data.objects["scenery_0"].data
        self.assertEqual((len(mesh.vertices), len(mesh.polygons)), (4, 2), "the triangle without an area is left out")
        self.assertFalse(mesh.validate(), "nothing for Blender to repair")
        size = bpy.data.objects["decals_0"].dimensions
        self.assertLess((size - Vector((2, 1, 0))).length, 1e-5)
        self.assertAlmostEqual(bpy.data.objects["decals_0"].data.vertices[0].co.z, 1, places=5)
        for corner in mesh.corner_normals:
            self.assertGreater(corner.vector.z, 0.999)
        self.assertGreater(mesh.polygons[0].normal.z, 0.999, "faces look the way their normals do")
        self.assertAlmostEqual(mesh.uv_layers[0].uv[0].vector.y, 1, places=5)

    def test_a_tint_goes_through_the_pictures_mask(self):
        self.load()
        mesh = bpy.data.objects["scenery_0"].data
        self.assertEqual([round(v, 3) for v in mesh.color_attributes["Color"].data[0].color], [1, 0, 0, 1])
        nodes = bpy.data.materials["floor"].node_tree.nodes
        self.assertTrue(any(n.type == "VERTEX_COLOR" and n.layer_name == "Color" for n in nodes))
        self.assertTrue(any(n.type == "MATH" and abs(n.inputs[1].default_value - 0.5) < 1e-6 for n in nodes))
        self.assertFalse(any(n.type == "VERTEX_COLOR" for n in bpy.data.materials["decal"].node_tree.nodes))
        decal = bpy.data.materials["decal"]
        self.assertEqual(decal.surface_render_method, "BLENDED")
        self.assertTrue(any(n.type == "MATH" and n.operation == "MULTIPLY" and n.inputs[1].default_value == 0.25 for n in decal.node_tree.nodes), "its own opacity")

    def test_the_cursor_places_it(self):
        manifest = synthetic.write_map_package(self.folder)
        bpy.context.scene.cursor.location = (3, 4, 0)
        self.addCleanup(setattr, bpy.context.scene.cursor, "location", (0, 0, 0))
        importer.import_package(package.load(manifest), bpy.context, "ask", at_cursor=True)
        bpy.context.view_layer.update()
        self.assertLess((bpy.data.objects["scenery_0"].matrix_world.translation - Vector((3, 4, 0))).length, 1e-4)

    def test_the_files_are_free_after_the_import(self):
        self.load()
        os.rename(self.folder, self.folder + "_moved")  # Windows refuses this while a .bin is still open

    def refused(self, change, words):
        with self.assertRaises(importer.ImportFailed) as caught:
            self.load(change)
        self.assertIn(words, str(caught.exception))
        for name in ("objects", "meshes", "materials", "images", "collections"):
            self.assertEqual(len(getattr(bpy.data, name)), 0, name)

    def test_a_file_outside_the_package_is_refused(self):
        self.refused(lambda g: g["images"][0].update(uri="../other.png"), "outside")

    def test_a_missing_file_is_refused(self):
        self.refused(lambda g: g["buffers"][0].update(uri="gone.bin"), "missing")

    def test_another_layout_is_refused(self):
        self.refused(lambda g: g["bufferViews"][0].update(byteStride=16), "layout")

    def test_a_vertex_that_is_not_there_is_refused(self):
        # The last object's indices read as the first object's: more corners than a smaller mesh has.
        def change(gltf):
            part = gltf["meshes"][2]["primitives"][0]["attributes"]
            for name in part:
                gltf["accessors"][part[name]]["count"] = 2

        self.refused(change, "vertices it does not have")

    def test_a_broken_gltf_is_refused(self):
        self.refused(lambda g: g.pop("accessors"), "could not be read")


if __name__ == "__main__":
    unittest.main()
