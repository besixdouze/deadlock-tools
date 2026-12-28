# SPDX-License-Identifier: GPL-3.0-or-later
"""Import of the synthetic rig: collection, actions and slots, weapon alignment and toggle, frame rate, a second
copy, and save and reopen."""

import os
import shutil
import tempfile
import unittest

import bpy
from mathutils import Vector

import synthetic
from deadlock_tools_blender import importer, package
from deadlock_tools_blender.properties import is_hero


def evaluated_points(obj):
    depsgraph = bpy.context.evaluated_depsgraph_get()
    evaluated = obj.evaluated_get(depsgraph)
    mesh = evaluated.to_mesh()
    try:
        return [evaluated.matrix_world @ v.co for v in mesh.vertices]
    finally:
        evaluated.to_mesh_clear()


def centroid(points):
    return sum(points, Vector()) / len(points)


def bone_head(rig, name):
    return rig.matrix_world @ rig.pose.bones[name].head


def section_vertices(obj, material):
    """Vertices of the faces that use one material (the exporter gives every face its own vertices)."""
    slots = {i for i, s in enumerate(obj.material_slots) if s.material and s.material.name.split(".")[0] == material}
    return len({v for p in obj.data.polygons if p.material_index in slots for v in p.vertices})


def heroes():
    return [o for o in bpy.context.scene.objects if is_hero(o)]


class ImportTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.mkdtemp(prefix="dt-import-")
        cls.manifest = synthetic.write_package(os.path.join(cls.temp, "Testy_1"))

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.temp, ignore_errors=True)

    def setUp(self):
        synthetic.reset()
        self.scene = bpy.context.scene

    def load(self, frame_rate="ask", **options):
        return importer.import_package(package.load(self.manifest), bpy.context, frame_rate, **options)

    def objects(self, rig, name):
        return next(o for o in rig.deadlock_tools.collection.objects if o.data is not None and o.data.name.split(".")[0] == name)

    def test_the_hero_arrives_in_its_own_collection(self):
        result = self.load()
        collection = bpy.data.collections["Testy"]
        self.assertEqual(result["collection"], "Testy")
        self.assertIn(collection.name, self.scene.collection.children)
        self.assertEqual(sorted(o.type for o in collection.objects), ["ARMATURE", "MESH", "MESH", "MESH"])
        self.assertEqual(len(self.scene.collection.objects), 0, "nothing left in the scene's root collection")
        self.assertEqual(len(bpy.data.collections), 1, "no extra collection from the glTF importer")
        self.assertEqual(result["objects"], 4)

    def test_every_clip_is_one_readable_action_that_survives_without_users(self):
        self.load()
        names = sorted(a.name for a in bpy.data.actions)
        self.assertEqual(names, sorted(f"Testy | {n.rsplit('/', 1)[-1]}" for n in synthetic.CLIPS))
        for action in bpy.data.actions:
            self.assertTrue(action.use_fake_user, action.name)
            self.assertTrue(action["deadlock_tools_clip"].endswith(".vnmclip"))
        rig = heroes()[0]
        self.assertEqual(len(rig.deadlock_tools.clips), 4)
        self.assertEqual(len(rig.animation_data.nla_tracks), 0, "the importer's stashed tracks are removed")
        for item in rig.deadlock_tools.clips:
            self.assertIsNotNone(item.action)
            self.assertEqual(item.action.name, item.name)
            self.assertTrue(item.slot.startswith("OB"))

    def test_the_start_clip_plays_with_its_slot(self):
        result = self.load()
        rig = heroes()[0]
        anim = rig.animation_data
        self.assertEqual(anim.action.name, "Testy | weapon_stand_idle")
        self.assertIsNotNone(anim.action_slot, "without a slot nothing moves")
        self.assertEqual(result["start_action"], "Testy | weapon_stand_idle")
        self.assertEqual((self.scene.frame_start, self.scene.frame_end), (1, 31))
        self.assertEqual(self.scene.render.fps, 30)
        self.scene.frame_set(1)
        rest = bone_head(rig, "hand_R")
        self.scene.frame_set(16)
        self.assertGreater((bone_head(rig, "hand_R") - rest).length, 0.01, "the idle clip moves the spine")

    def load_with(self, name, **fields):
        """The synthetic package with manifest fields changed, in its own folder."""
        data = synthetic.manifest()
        data.update(fields)
        folder = os.path.join(self.temp, name)
        os.makedirs(folder, exist_ok=True)
        for file in ("testy.gltf", "testy.bin"):
            shutil.copy(os.path.join(os.path.dirname(self.manifest), file), folder)
        return importer.import_package(package.load(synthetic.write_manifest(folder, data)), bpy.context)

    def test_the_a_pose_hides_the_weapon_until_a_clip_plays(self):
        result = self.load_with("rest_hidden", start_pose="rest", rest_pose_weapon="hidden")
        rig = heroes()[0]
        hero = rig.deadlock_tools
        gun, body = self.objects(rig, "gun"), self.objects(rig, "body")
        total, holster = len(body.data.vertices), section_vertices(body, "holster")
        self.assertEqual((result["pose"], result["weapon_visible"]), ("rest", False))
        self.assertIsNone(rig.animation_data.action if rig.animation_data else None, "no clip in the A pose")
        self.assertTrue(all(b.matrix_basis.is_identity for b in rig.pose.bones), "every bone at rest")
        self.assertEqual(hero.clips[hero.clip_index].gltf_name, synthetic.START_CLIP, "the start clip waits in the list")
        self.assertTrue(gun.hide_viewport and gun.hide_render)
        self.assertEqual(len(evaluated_points(body)), total - holster, "the holster section hides too")

        fire = next(c for c in hero.clips if c.name.endswith("weapon_fire"))
        importer.play(self.scene, rig, fire)
        self.assertFalse(hero.in_rest_pose)
        self.assertFalse(gun.hide_viewport or gun.hide_render, "playing a clip brings the weapon back")
        self.assertEqual(len(evaluated_points(body)), total)

        self.assertEqual(bpy.ops.deadlock_tools.rest_pose(), {"FINISHED"})
        self.assertTrue(hero.in_rest_pose and gun.hide_viewport, "back in the A pose, hidden again")
        hero.hide_weapon_in_rest_pose = False
        self.assertFalse(gun.hide_viewport, "turning the setting off shows it at once")

    def test_a_weapon_the_user_hid_stays_hidden_when_a_clip_plays(self):
        self.load_with("rest_user_hidden", start_pose="rest", rest_pose_weapon="hidden")
        rig = heroes()[0]
        hero = rig.deadlock_tools
        importer.play(self.scene, rig, hero.clips[0])
        hero.weapon_visible = False
        importer.show_rest_pose(rig)
        importer.play(self.scene, rig, hero.clips[0])
        self.assertFalse(hero.weapon_visible)

    def test_the_a_pose_can_keep_the_weapon(self):
        result = self.load_with("rest_shown", start_pose="rest", rest_pose_weapon="shown")
        rig = heroes()[0]
        self.assertEqual((result["pose"], result["weapon_visible"]), ("rest", True))
        self.assertFalse(self.objects(rig, "gun").hide_viewport)

    def test_held_items_hide_in_the_a_pose_and_come_back_with_a_clip(self):
        """A whole mesh and a section of the body, on a hero without a weapon."""
        data = synthetic.manifest()
        for mesh in data["meshes"]:
            mesh.update(visible_by_default=True, is_weapon=False)
        self.load_with("held", start_pose="rest", rest_pose_weapon="hidden", meshes=data["meshes"],
                       weapon=dict(data["weapon"], meshes=[], parts=[], bones=[], confidence="not_found"),
                       held_items=[{"mesh": "cape", "material": None}, {"mesh": "body", "material": "holster"}])
        rig = heroes()[0]
        hero = rig.deadlock_tools
        cape, body = self.objects(rig, "cape"), self.objects(rig, "body")
        total, holster = len(body.data.vertices), section_vertices(body, "holster")
        self.assertEqual(sorted((p.object.name, p.material) for p in hero.held_parts), [("body", "holster"), ("cape", "")])
        self.assertTrue(cape.hide_viewport and cape.hide_render)
        self.assertEqual(len(evaluated_points(body)), total - holster)

        hero.hide_weapon_in_rest_pose = False
        self.assertFalse(cape.hide_viewport, "turning the setting off shows them at once")
        self.assertEqual(len(evaluated_points(body)), total)
        hero.hide_weapon_in_rest_pose = True
        self.assertTrue(cape.hide_viewport, "and turning it on hides them again")

        importer.play(self.scene, rig, hero.clips[0])
        self.assertFalse(cape.hide_viewport or cape.hide_render, "playing a clip brings them back")
        self.assertEqual(len(evaluated_points(body)), total)
        cape.hide_viewport = True
        importer.play(self.scene, rig, hero.clips[1])
        self.assertTrue(cape.hide_viewport, "another clip leaves alone what the user hid")
        importer.show_rest_pose(rig)
        self.assertEqual(len(evaluated_points(body)), total - holster)

    def test_the_weapon_and_the_held_items_do_not_mix(self):
        self.load_with("held_and_weapon", start_pose="rest", rest_pose_weapon="hidden",
                       held_items=[{"mesh": "body", "material": "skin"}])
        rig = heroes()[0]
        body = self.objects(rig, "body")
        self.assertEqual(len(evaluated_points(body)), 0, "the holster hides as weapon, the rest as held item")
        importer.play(self.scene, rig, rig.deadlock_tools.clips[0])
        rig.deadlock_tools.weapon_visible = False
        self.assertEqual(len(evaluated_points(body)), len(body.data.vertices) - section_vertices(body, "holster"),
                         "Show weapon hides the weapon alone")

    def test_the_weapon_follows_the_weapon_bone(self):
        self.load()
        rig = heroes()[0]
        gun = self.objects(rig, "gun")
        fire = next(c for c in rig.deadlock_tools.clips if c.name.endswith("weapon_fire"))
        importer.play(self.scene, rig, fire)
        self.scene.frame_set(1)
        head_rest = bone_head(rig, "weapon")
        offset_rest = centroid(evaluated_points(gun)) - head_rest
        self.assertLess((head_rest - Vector(synthetic.WEAPON_HEAD)).length, 1e-4, "the weapon bone is where it was built")
        self.assertLess((centroid(evaluated_points(gun)) - bone_head(rig, "hand_R")).length, 0.3, "the gun is in the hand")
        self.scene.frame_set(6)
        head_fire = bone_head(rig, "weapon")
        self.assertGreater((head_fire - head_rest).length, 0.1, "the fire clip moves the weapon bone")
        offset_fire = centroid(evaluated_points(gun)) - head_fire
        self.assertLess((offset_fire - offset_rest).length, 1e-4, "the gun moves rigidly with its bone")

    def test_show_weapon_hides_the_gun_and_the_holster_section(self):
        self.load()
        rig = heroes()[0]
        hero = rig.deadlock_tools
        gun, body = self.objects(rig, "gun"), self.objects(rig, "body")
        self.assertEqual(sorted((p.object.name, p.material) for p in hero.weapon_parts), [("body", "holster"), ("gun", "")])
        total, holster = len(body.data.vertices), section_vertices(body, "holster")
        self.assertGreater(holster, 0)
        self.assertEqual(len(evaluated_points(body)), total)
        hero.weapon_visible = False
        self.assertTrue(gun.hide_viewport and gun.hide_render)
        self.assertEqual(len(evaluated_points(body)), total - holster, "the holster is masked, the body stays")
        hero.weapon_visible = True
        self.assertFalse(gun.hide_viewport or gun.hide_render)
        self.assertEqual(len(evaluated_points(body)), total)

    def test_meshes_hidden_by_default_stay_hidden(self):
        self.load()
        cape = self.objects(heroes()[0], "cape")
        self.assertTrue(cape.hide_viewport and cape.hide_render)

    def test_package_warnings_are_kept(self):
        self.load()
        texts = [w.text for w in heroes()[0].deadlock_tools.warnings]
        self.assertIn("Cloth bones are pinned stiffly to their anchors.", texts)

    def test_a_second_import_keeps_the_first(self):
        self.load()
        first = heroes()[0]
        first_actions = {c.name: c.action for c in first.deadlock_tools.clips}
        second_result = self.load()
        self.assertEqual(second_result["collection"], "Testy.001")
        second = next(o for o in heroes() if o is not first)
        self.assertEqual(second.deadlock_tools.collection.name, "Testy.001")
        self.assertEqual(len(bpy.data.actions), 8)
        for item in first.deadlock_tools.clips:
            self.assertIs(item.action, first_actions[item.name])
            self.assertEqual(item.action.name, item.name, "the first copy's names are unchanged")
        for item in second.deadlock_tools.clips:
            self.assertNotIn(item.action, first_actions.values())
            self.assertTrue(item.action.name.startswith(item.name + "."), item.action.name)
        self.assertEqual(first.animation_data.action.name, "Testy | weapon_stand_idle")
        self.assertTrue(all(p.object.users_collection[0].name == "Testy.001" for p in second.deadlock_tools.weapon_parts))

    def test_save_and_reopen(self):
        self.load()
        rig = heroes()[0]
        rig.deadlock_tools.weapon_visible = False
        rig.deadlock_tools.clip_filter = "fire"
        path = os.path.join(self.temp, "saved.blend")
        bpy.ops.wm.save_as_mainfile(filepath=path)
        bpy.ops.wm.open_mainfile(filepath=path)

        rig = heroes()[0]
        hero = rig.deadlock_tools
        self.assertEqual(hero.collection.name, "Testy")
        self.assertEqual(sorted(c.action.name for c in hero.clips), sorted(f"Testy | {n.rsplit('/', 1)[-1]}" for n in synthetic.CLIPS))
        self.assertTrue(all(a.use_fake_user for a in bpy.data.actions))
        anim = rig.animation_data
        self.assertEqual(anim.action.name, "Testy | weapon_stand_idle")
        self.assertIsNotNone(anim.action_slot)
        self.assertEqual(anim.action_slot.identifier, hero.clips[hero.clip_index].slot)
        self.assertFalse(hero.weapon_visible)
        self.assertTrue(self.objects(rig, "gun").hide_viewport)
        body = self.objects(rig, "body")
        self.assertEqual(len(evaluated_points(body)), len(body.data.vertices) - section_vertices(body, "holster"))
        self.assertEqual(hero.clip_filter, "fire")
        self.assertEqual(bpy.context.scene.render.fps, 30)
        bpy.context.scene.frame_set(16)
        self.assertGreater((bone_head(rig, "hand_R") - Vector((-0.4, 0, 1.4))).length, 0.01, "still animated")

    def test_clip_actions_survive_save_even_when_nothing_uses_them(self):
        self.load()
        rig = heroes()[0]
        rig.animation_data.action = None
        rig.deadlock_tools.clips.clear()
        path = os.path.join(self.temp, "unused.blend")
        bpy.ops.wm.save_as_mainfile(filepath=path)
        bpy.ops.wm.open_mainfile(filepath=path)
        self.assertEqual(len(bpy.data.actions), 4)

    def test_frame_rate_question_when_the_scene_already_has_animation(self):
        empty = bpy.data.objects.new("animated", None)
        self.scene.collection.objects.link(empty)
        empty.keyframe_insert("location", frame=1)
        empty.location.x = 1
        empty.keyframe_insert("location", frame=10)
        self.scene.render.fps = 24
        before = (len(bpy.data.objects), len(bpy.data.actions), len(bpy.data.collections))

        with self.assertRaises(importer.NeedsAnswer) as caught:
            self.load("ask")
        self.assertIn("24 fps", str(caught.exception))
        self.assertEqual((caught.exception.scene_fps, caught.exception.clip_fps), (24, 30))
        self.assertEqual((len(bpy.data.objects), len(bpy.data.actions), len(bpy.data.collections)), before,
                         "nothing is imported before the answer")

        kept = self.load("keep")
        self.assertEqual(self.scene.render.fps, 24)
        self.assertIn("stays at 24 fps", " ".join(kept["warnings"]))
        idle = bpy.data.actions["Testy | weapon_stand_idle"]
        self.assertAlmostEqual(idle.frame_range[1] - idle.frame_range[0], 24, places=2, msg="one second at 24 fps")

        switched = self.load("switch")
        self.assertEqual(self.scene.render.fps, 30)
        self.assertIn("switched from 24 to 30 fps", " ".join(switched["warnings"]))

    def test_a_rate_a_hair_off_30_counts_as_30(self):
        """Game clips store frames over a rounded duration (Haze's idle: 55 / 1.8333 s = 30.0005 fps)."""
        data = synthetic.manifest()
        for clip in data["clips"]:
            clip["fps"] = 30.000546
        folder = os.path.join(self.temp, "rounded")
        os.makedirs(folder, exist_ok=True)
        for name in ("testy.gltf", "testy.bin"):
            shutil.copy(os.path.join(os.path.dirname(self.manifest), name), folder)
        self.scene.render.fps = 24
        result = importer.import_package(package.load(synthetic.write_manifest(folder, data)), bpy.context)
        self.assertEqual((self.scene.render.fps, self.scene.render.fps_base), (30, 1.0))
        self.assertEqual(result["fps"], 30)

    def test_an_empty_scene_takes_the_clips_rate_without_asking(self):
        self.scene.render.fps = 24
        result = self.load("ask")
        self.assertEqual(result["fps"], 30)
        self.assertFalse(any("fps" in w for w in result["warnings"]))

    def test_bone_directions_change_the_bones_and_not_the_motion(self):
        """Every mesh vertex must be where the game's own directions put it, in the rest pose and in each clip."""
        def poses(bones):
            synthetic.reset()
            self.load(bones=bones)
            scene, rig = bpy.context.scene, heroes()[0]
            hero = rig.deadlock_tools
            found = {}
            importer.show_rest_pose(rig)
            hero.weapon_visible = True
            for clip in [None, *hero.clips]:
                if clip is not None:
                    importer.play(scene, rig, clip)
                    scene.frame_set((scene.frame_start + scene.frame_end) // 2)
                bpy.context.view_layer.update()
                for name in ("body", "gun"):
                    found[clip.gltf_name if clip else "rest", name] = evaluated_points(self.objects(rig, name))
            return found, {b.name: (b.tail_local - b.head_local).normalized() for b in rig.data.bones}

        game, game_bones = poses("game")
        for bones in ("balanced", "connected"):
            moved, directions = poses(bones)
            self.assertEqual(moved.keys(), game.keys())
            for key, points in moved.items():
                worst = max((a - b).length for a, b in zip(points, game[key], strict=True))
                self.assertLess(worst, 1e-3, f"{bones}: {key} moved")
            self.assertTrue(any((directions[n] - d).length > 0.1 for n, d in game_bones.items()), f"{bones} turned no bone")

    def test_the_hero_stands_on_the_3d_cursor_and_clips_move_it_from_there(self):
        self.load()
        rig = heroes()[0]
        origin = {n: centroid(evaluated_points(self.objects(rig, n))) for n in ("body", "gun")}
        synthetic.reset()
        scene = bpy.context.scene
        scene.cursor.location = (3, -2, 1)
        self.load(at_cursor=True)
        rig = heroes()[0]
        for name, at in origin.items():
            moved = centroid(evaluated_points(self.objects(rig, name))) - at
            self.assertLess((moved - Vector((3, -2, 1))).length, 1e-4, name)

    def test_the_timeline_can_stay_as_it_is(self):
        self.scene.frame_start, self.scene.frame_end = 5, 400
        self.load(fit_timeline=False)
        rig = heroes()[0]
        self.assertEqual((self.scene.frame_start, self.scene.frame_end), (5, 400))
        self.assertEqual(bpy.ops.deadlock_tools.play_clip(), {"FINISHED"})
        self.assertEqual((self.scene.frame_start, self.scene.frame_end), (5, 400), "playing from the panel keeps it too")
        rig.deadlock_tools.fit_timeline = True
        self.assertEqual(bpy.ops.deadlock_tools.play_clip(), {"FINISHED"})
        self.assertEqual((self.scene.frame_start, self.scene.frame_end), (1, 31))

    def test_the_other_choices_wait_with_the_frame_rate_question(self):
        empty = bpy.data.objects.new("animated", None)
        self.scene.collection.objects.link(empty)
        empty.keyframe_insert("location", frame=1)
        self.scene.render.fps = 24
        self.scene.cursor.location = (2, 0, 0)
        self.assertEqual(bpy.ops.import_scene.deadlock_tools_package(filepath=self.manifest, at_cursor=True, fit_timeline=False),
                         {"CANCELLED"})
        self.assertEqual(bpy.ops.deadlock_tools.answer_frame_rate(choice="KEEP"), {"FINISHED"})
        rig = heroes()[0]
        self.assertAlmostEqual(rig.matrix_world.translation.x, 2, places=4)
        self.assertFalse(rig.deadlock_tools.fit_timeline)

    def test_a_failed_import_leaves_nothing_behind(self):
        data = synthetic.manifest()
        data["clips"][0]["gltf_name"] = "models/testy/clips/not_in_the_gltf"
        data["start_clip"] = data["clips"][0]["gltf_name"]
        folder = os.path.join(self.temp, "broken")
        os.makedirs(folder, exist_ok=True)
        shutil.copy(os.path.join(os.path.dirname(self.manifest), "testy.gltf"), folder)
        shutil.copy(os.path.join(os.path.dirname(self.manifest), "testy.bin"), folder)
        broken = synthetic.write_manifest(folder, data)
        with self.assertRaises(importer.ImportFailed) as caught:
            importer.import_package(package.load(broken), bpy.context)
        self.assertIn("did not arrive as actions: models/testy/clips/not_in_the_gltf", str(caught.exception))
        self.assertEqual((len(bpy.data.objects), len(bpy.data.actions), len(bpy.data.collections)), (0, 0, 0))

    def test_file_import_operator_and_play_operator(self):
        self.assertEqual(bpy.ops.import_scene.deadlock_tools_package(filepath=self.manifest), {"FINISHED"})
        rig = heroes()[0]
        rig.deadlock_tools.clip_index = next(i for i, c in enumerate(rig.deadlock_tools.clips) if c.name.endswith("run"))
        self.assertEqual(bpy.ops.deadlock_tools.play_clip(), {"FINISHED"})
        self.assertEqual(rig.animation_data.action.name, "Testy | run")
        self.assertEqual((self.scene.frame_start, self.scene.frame_end), (1, 21))

        data = dict(synthetic.manifest(), schema=2)
        folder = os.path.join(self.temp, "newer")
        os.makedirs(folder, exist_ok=True)
        with self.assertRaises(RuntimeError) as caught:
            bpy.ops.import_scene.deadlock_tools_package(filepath=synthetic.write_manifest(folder, data))
        self.assertIn("update the add-on", str(caught.exception))


class SurfaceColorTests(unittest.TestCase):
    """Solid view shows the picture of the active node: it must be the surface's, not the glow's."""

    def setUp(self):
        synthetic.reset()
        self.material = bpy.data.materials.new("body")
        self.material.use_nodes = True
        self.nodes, self.links = self.material.node_tree.nodes, self.material.node_tree.links
        self.shader = next(n for n in self.nodes if n.type == "BSDF_PRINCIPLED")

    def picture(self, socket, through_mix=False):
        node = self.nodes.new("ShaderNodeTexImage")
        source = node.outputs["Color"]
        if through_mix:  # how the importer brings in a colour factor
            mix = self.nodes.new("ShaderNodeMix")
            mix.data_type = "RGBA"
            self.links.new(source, mix.inputs[6])
            source = mix.outputs[2]
        self.links.new(source, self.shader.inputs[socket])
        return node

    def test_the_surface_picture_is_the_active_one(self):
        for through_mix in (False, True):
            with self.subTest(through_mix=through_mix):
                color = self.picture("Base Color", through_mix)
                self.nodes.active = self.picture("Emission Color")
                importer._show_surface_color(self.material)
                self.assertEqual(self.nodes.active, color)

    def test_a_plain_colour_shows_no_other_picture(self):
        self.nodes.active = self.picture("Emission Color")
        importer._show_surface_color(self.material)
        self.assertEqual(self.nodes.active, self.shader)


class ClipSearchTests(unittest.TestCase):
    def test_every_word_must_match_in_any_case(self):
        from deadlock_tools_blender.ui import clip_matches
        args = ("Haze | weapon_reload", "models/heroes_staging/haze/clips/weapon_reload.vnmclip", "Weapon")
        self.assertTrue(clip_matches("", *args))
        self.assertTrue(clip_matches("RELOAD", *args))
        self.assertTrue(clip_matches("haze reload", *args))
        self.assertTrue(clip_matches("staging/haze", *args))
        self.assertFalse(clip_matches("reload idle", *args))


if __name__ == "__main__":
    unittest.main()
