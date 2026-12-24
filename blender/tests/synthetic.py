# SPDX-License-Identifier: GPL-3.0-or-later
"""A small synthetic hero package for the add-on tests: no game content.

The rig has a body (two materials, one of them a holster section that counts as a weapon part), a gun skinned to a
`weapon` bone under the right hand, a cape hidden by default and four actions. Blender's own glTF exporter writes it,
and a manifest is written beside it in the format the app writes.
"""

import json
import os

import bpy
import numpy as np

HERO_NAME = "Testy"
HERO_ID = "hero_testy"
FPS = 30

# gltf_name -> (frames, what moves)
CLIPS = {
    "models/testy/clips/weapon_stand_idle": 31,
    "models/testy/clips/weapon_fire": 11,
    "models/testy/clips/run": 21,
    # 63 bytes, the longest name the glTF importer keeps whole.
    "models/testy/dmx/animation/ag2/testy_weapon_crouch_idle_variant": 16,
}
START_CLIP = "models/testy/clips/weapon_stand_idle"

# Where the weapon bone's head sits in the rest pose (metres, Blender Z-up).
WEAPON_HEAD = (-0.5, -0.1, 1.4)


def _box(name, size, centre):
    sx, sy, sz = (s / 2 for s in size)
    cx, cy, cz = centre
    verts = [(cx + x, cy + y, cz + z) for x in (-sx, sx) for y in (-sy, sy) for z in (-sz, sz)]
    faces = [(0, 1, 3, 2), (4, 6, 7, 5), (0, 4, 5, 1), (2, 3, 7, 6), (0, 2, 6, 4), (1, 5, 7, 3)]
    return verts, faces


def _mesh(name, parts, rig, weights):
    """parts: list of (verts, faces, material); weights: vertex index range -> {bone: weight} per part."""
    verts, faces, mats = [], [], []
    for part_verts, part_faces, material in parts:
        offset = len(verts)
        verts += part_verts
        faces += [tuple(i + offset for i in f) for f in part_faces]
        mats += [material] * len(part_faces)
    mesh = bpy.data.meshes.new(name)
    mesh.from_pydata(verts, [], faces)
    names = []
    for m in mats:
        if m not in names:
            names.append(m)
    for m in names:
        mat = bpy.data.materials.get(m) or bpy.data.materials.new(m)
        mesh.materials.append(mat)
    for poly, m in zip(mesh.polygons, mats):
        poly.material_index = names.index(m)
    obj = bpy.data.objects.new(name, mesh)
    bpy.context.scene.collection.objects.link(obj)
    obj.parent = rig
    obj.modifiers.new("Armature", "ARMATURE").object = rig
    offset = 0
    for (part_verts, _, _), bone_weights in zip(parts, weights):
        for bone, weight in bone_weights.items():
            group = obj.vertex_groups.get(bone) or obj.vertex_groups.new(name=bone)
            group.add(list(range(offset, offset + len(part_verts))), weight, "REPLACE")
        offset += len(part_verts)
    return obj


def reset():
    """An empty scene. read_homefile, not read_factory_settings: that would also reset the preferences."""
    bpy.ops.wm.read_homefile(use_empty=True, use_factory_startup=True)


def build_scene():
    reset()
    scene = bpy.context.scene
    scene.render.fps, scene.render.fps_base = FPS, 1.0

    arm = bpy.data.armatures.new("testy_skeleton")
    rig = bpy.data.objects.new("testy", arm)
    scene.collection.objects.link(rig)
    bpy.context.view_layer.objects.active = rig
    bpy.ops.object.mode_set(mode="EDIT")
    bones = {}
    for name, head, tail, parent in [
        ("pelvis", (0, 0, 0.9), (0, 0, 1.0), None),
        ("spine", (0, 0, 1.0), (0, 0, 1.5), "pelvis"),
        ("hand_R", (-0.4, 0, 1.4), (-0.5, 0, 1.4), "spine"),
        ("weapon", WEAPON_HEAD, (-0.5, -0.3, 1.4), "hand_R"),
        ("cape", (0, 0.15, 1.4), (0, 0.15, 1.0), "spine"),
    ]:
        b = arm.edit_bones.new(name)
        b.head, b.tail = head, tail
        if parent:
            b.parent = bones[parent]
        bones[name] = b
    bpy.ops.object.mode_set(mode="OBJECT")

    body = _box("body", (0.4, 0.2, 1.4), (0, 0, 0.7))
    holster = _box("holster", (0.1, 0.1, 0.2), (0.25, 0, 0.9))
    _mesh("body", [(*body, "skin"), (*holster, "holster")], rig, [{"pelvis": 0.5, "spine": 0.5}, {"pelvis": 1.0}])
    gun = _box("gun", (0.04, 0.3, 0.08), (WEAPON_HEAD[0], WEAPON_HEAD[1] - 0.15, WEAPON_HEAD[2]))
    _mesh("gun", [(*gun, "gun_metal")], rig, [{"weapon": 1.0}])
    cape = _box("cape", (0.3, 0.02, 0.5), (0, 0.15, 1.15))
    _mesh("cape", [(*cape, "cape_cloth")], rig, [{"cape": 1.0}])

    # One action per clip, each moving something different so they cannot be mixed up.
    rig.animation_data_create()
    for name, frames in CLIPS.items():
        action = bpy.data.actions.new(name)
        action.use_fake_user = True
        rig.animation_data.action = action
        leaf = name.rsplit("/", 1)[-1]
        bone = {"weapon_fire": "weapon", "run": "pelvis"}.get(leaf, "spine")
        pb = rig.pose.bones[bone]
        for frame, amount in ((1, 0.0), ((frames + 1) // 2, 0.2), (frames, 0.0)):
            pb.location = (0, amount, 0) if bone != "spine" else (0, 0, 0)
            pb.rotation_quaternion = (1, amount, 0, 0) if bone == "spine" else (1, 0, 0, 0)
            pb.keyframe_insert("location", frame=frame)
            pb.keyframe_insert("rotation_quaternion", frame=frame)
        pb.location = (0, 0, 0)
        pb.rotation_quaternion = (1, 0, 0, 0)
    rig.animation_data.action = None
    return rig


def write_package(folder):
    """Build the rig, export it with Blender's glTF exporter and write the manifest. Returns the manifest path."""
    os.makedirs(folder, exist_ok=True)
    build_scene()
    bpy.ops.export_scene.gltf(filepath=os.path.join(folder, "testy.gltf"), export_format="GLTF_SEPARATE",
                              export_animations=True, export_animation_mode="ACTIONS", export_skins=True,
                              export_materials="EXPORT", export_image_format="NONE", export_force_sampling=True)
    path = write_manifest(folder, manifest())
    reset()
    return path


def write_manifest(folder, data):
    path = os.path.join(folder, "manifest.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data, f, indent=2)
    return path


def manifest():
    """The manifest the app would write for the synthetic rig."""
    clips = []
    for name, frames in CLIPS.items():
        leaf = name.rsplit("/", 1)[-1]
        clips.append({
            "gltf_name": name,
            "action_name": f"{HERO_NAME} | {leaf}",
            "path": name + ".vnmclip",
            "fps": FPS,
            "frames": frames,
            "duration": (frames - 1) / FPS,
            "additive": False,
            "group": "Idle" if "idle" in leaf else "Other",
        })
    return {
        "schema": 1,
        "app_version": "0.1.0",
        "game_build": 1,
        "tested_build": 1,
        "parser": "synthetic test rig",
        "hero": {"id": HERO_ID, "name": HERO_NAME, "model": "models/testy/testy.vmdl"},
        "gltf": "testy.gltf",
        "start_clip": START_CLIP,
        "clips": clips,
        "weapon": {
            "meshes": ["gun", "body"],
            "parts": [{"mesh": "gun", "material": None}, {"mesh": "body", "material": "holster"}],
            "bones": ["weapon"],
            "confidence": "high",
            "explanation": "The gun is skinned to the weapon bone; the holster is a section of the body.",
            "related_models": [],
        },
        "meshes": [
            {"gltf_name": "body", "source_name": "body", "visible_by_default": True, "is_weapon": False},
            {"gltf_name": "gun", "source_name": "gun", "visible_by_default": True, "is_weapon": True},
            {"gltf_name": "cape", "source_name": "cape", "visible_by_default": False, "is_weapon": False},
        ],
        "materials": [{"name": m, "path": f"materials/testy/{m}.vmat", "shader": "pbr.vfx", "extra_textures": {}}
                      for m in ("skin", "holster", "gun_metal", "cape_cloth")],
        "warnings": ["Cloth bones are pinned stiffly to their anchors."],
    }


def write_prop_package(folder, meshes=1):
    """A crate the game gives no skeleton and no clips, in one mesh or more. Returns the manifest path."""
    os.makedirs(folder, exist_ok=True)
    reset()
    names = [f"crate_{i}" for i in range(meshes)]
    for i, name in enumerate(names):
        verts, faces = _box(name, (0.5, 0.5, 0.5), (i, 0, 0.25))
        mesh = bpy.data.meshes.new(name)
        mesh.from_pydata(verts, [], faces)
        mesh.materials.append(bpy.data.materials.get("wood") or bpy.data.materials.new("wood"))
        bpy.context.scene.collection.objects.link(bpy.data.objects.new(name, mesh))
    bpy.ops.export_scene.gltf(filepath=os.path.join(folder, "crate.gltf"), export_format="GLTF_SEPARATE",
                              export_animations=False, export_materials="EXPORT", export_image_format="NONE")
    data = manifest()
    data.update({
        "kind": "prop",
        "hero": {"id": "items/crate", "name": "Crate", "model": "models/items/crate.vmdl"},
        "gltf": "crate.gltf",
        "start_clip": None,
        "clips": [],
        "weapon": {"meshes": [], "parts": [], "bones": [], "confidence": "not_found",
                   "explanation": "Props have no weapon.", "related_models": []},
        "meshes": [{"gltf_name": n, "source_name": n, "visible_by_default": True, "is_weapon": False} for n in names],
        "materials": [],
        "warnings": [],
    })
    path = write_manifest(folder, data)
    reset()
    return path


def write_map_package(folder, change=None):
    """A map as the app writes it: one tinted floor, a decal and a cloud, each a square of two triangles, in plain
    arrays. `change(gltf)` may spoil the glTF before it is written. Returns the manifest path."""
    os.makedirs(folder, exist_ok=True)
    kinds = ["scenery", "decals", "backdrop"]
    data = bytearray()
    views, accessors, meshes = [], [], []

    def add(array, component, kind):
        views.append({"buffer": 0, "byteOffset": len(data), "byteLength": array.nbytes})
        accessors.append({"bufferView": len(views) - 1, "componentType": component, "count": len(array), "type": kind})
        data.extend(array.tobytes())
        return len(accessors) - 1

    for i, kind in enumerate(kinds):
        corners = np.array([(0, i, 0), (0, i, 1), (2, i, 1), (2, i, 0)], np.float32)  # 2 m along x, 1 m along z, y up
        attributes = {
            "POSITION": add(corners, 5126, "VEC3"),
            "NORMAL": add(np.tile(np.array([0, 1, 0], np.float32), (4, 1)), 5126, "VEC3"),
            "TEXCOORD_0": add(np.array([(0, 0), (0, 1), (1, 1), (1, 0)], np.float32), 5126, "VEC2"),
        }
        if kind == "scenery":
            attributes["COLOR_0"] = add(np.tile(np.array([65535, 0, 0, 65535], np.uint16), (4, 1)), 5123, "VEC4")
            accessors[-1]["normalized"] = True
        # The last triangle has one corner twice, which the game's files do too and Blender cannot hold.
        indices = add(np.array([0, 1, 2, 0, 2, 3, 1, 1, 2], np.uint32), 5125, "SCALAR")
        meshes.append({"name": f"{kind}_0", "primitives": [{"attributes": attributes, "indices": indices, "material": i}]})

    picture = bpy.data.images.new("floor", 2, 2, alpha=True)
    picture.filepath_raw = os.path.join(folder, "floor.png")
    picture.file_format = "PNG"
    picture.save()
    bpy.data.images.remove(picture)

    gltf = {
        "asset": {"version": "2.0"},
        "scene": 0,
        "scenes": [{"nodes": [0, 1, 2]}],
        "nodes": [{"name": m["name"], "mesh": i} for i, m in enumerate(meshes)],
        "meshes": meshes,
        "materials": [
            {"name": "floor", "pbrMetallicRoughness": {"baseColorTexture": {"index": 0}, "metallicFactor": 0.0},
             "extras": {"tint_mask_average": 0.5}},
            {"name": "decal", "pbrMetallicRoughness": {"baseColorTexture": {"index": 0}, "baseColorFactor": [1.0, 1.0, 1.0, 0.25]}, "alphaMode": "BLEND"},
            {"name": "cloud", "pbrMetallicRoughness": {"baseColorFactor": [0.5, 0.5, 0.5, 1.0]}, "extensions": {"KHR_materials_unlit": {}}},
        ],
        "textures": [{"source": 0}],
        "images": [{"uri": "floor.png"}],
        "accessors": accessors,
        "bufferViews": views,
        "buffers": [{"uri": "map.bin", "byteLength": len(data)}],
    }
    if change is not None:
        change(gltf)
    with open(os.path.join(folder, "map.bin"), "wb") as f:
        f.write(data)
    with open(os.path.join(folder, "map.gltf"), "w", encoding="utf-8") as f:
        json.dump(gltf, f)
    about = manifest()
    about.update({
        "kind": "map",
        "hero": {"id": "dl_testville", "name": "Testville", "model": "maps/dl_testville/world.vwrld"},
        "gltf": "map.gltf",
        "start_clip": None,
        "clips": [],
        "weapon": {"meshes": [], "parts": [], "bones": [], "confidence": "not_found",
                   "explanation": "Maps have no weapon.", "related_models": []},
        "meshes": [{"gltf_name": f"{k}_0", "source_name": k, "visible_by_default": True, "is_weapon": False} for k in kinds],
        "materials": [],
        "warnings": [],
    })
    return write_manifest(folder, about)
