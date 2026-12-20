"""Milestone 0 check: import an export package headless and verify it.

Run with Blender's own Python:
    blender --background --factory-startup --python tools/blender/verify_package.py -- <package_dir> <out_dir>

Prints one JSON object and writes it to <out_dir>/verify_result.json, plus front and side renders of every
clip. Exit code 0 when every check passes, 1 otherwise.
"""

import json
import math
import os
import re
import sys
import time

import bpy
from mathutils import Vector


# ---------------------------------------------------------------------------- import (recipe from the spec)

def import_package(gltf_path, name, fps=30, start_clip=None):
    scene = bpy.context.scene
    scene.render.fps, scene.render.fps_base = fps, 1.0  # before import
    col = bpy.data.collections.new(name)
    scene.collection.children.link(col)
    old_objects, old_actions = set(bpy.data.objects), set(bpy.data.actions)
    bpy.ops.import_scene.gltf(filepath=gltf_path, disable_bone_shape=True,
                              bone_heuristic="BLENDER", guess_original_bind_pose=True,
                              import_pack_images=False)
    objects = [o for o in bpy.data.objects if o not in old_objects]
    actions = [a for a in bpy.data.actions if a not in old_actions]
    for obj in objects:  # one tidy collection
        for c in list(obj.users_collection):
            c.objects.unlink(obj)
        col.objects.link(obj)
    for action in actions:
        action.use_fake_user = True  # survive save
    rig = next(o for o in objects if o.type == "ARMATURE")
    anim = rig.animation_data or rig.animation_data_create()
    for track in list(anim.nla_tracks):  # no stacked clips
        anim.nla_tracks.remove(track)
    if start_clip and start_clip in {a.name for a in actions}:
        play(rig, bpy.data.actions[start_clip])
    return rig, objects, actions


def play(rig, action):
    anim = rig.animation_data
    anim.action = action
    if anim.action_slot is None and action.slots:  # or nothing moves
        anim.action_slot = action.slots[0]
    start, end = action.frame_range
    bpy.context.scene.frame_start, bpy.context.scene.frame_end = int(start), int(round(end))


# ---------------------------------------------------------------------------- helpers

def evaluated_world_points(obj):
    depsgraph = bpy.context.evaluated_depsgraph_get()
    evaluated = obj.evaluated_get(depsgraph)
    mesh = evaluated.to_mesh()
    try:
        matrix = evaluated.matrix_world
        return [matrix @ v.co for v in mesh.vertices]
    finally:
        evaluated.to_mesh_clear()


def bounds(points):
    xs, ys, zs = zip(*((p.x, p.y, p.z) for p in points))
    return Vector((min(xs), min(ys), min(zs))), Vector((max(xs), max(ys), max(zs)))


def find_action(actions, gltf_name):
    """The glTF importer may keep the animation name or add a suffix; match the name exactly first."""
    for action in actions:
        if action.name == gltf_name:
            return action
    for action in actions:
        if action.name.startswith(gltf_name):
            return action
    return None


HAND_RE = re.compile(r"^hand_[lr]$", re.IGNORECASE)


def hand_bones(rig):
    names = [b.name for b in rig.pose.bones if HAND_RE.match(b.name)]
    if not names:
        names = [b.name for b in rig.pose.bones if "hand" in b.name.lower().split("_")]
    return names


def bone_world_head(rig, name):
    return rig.matrix_world @ rig.pose.bones[name].head


def weapon_alignment(rig, weapon_objects, hands):
    result = {}
    for obj in weapon_objects:
        points = evaluated_world_points(obj)
        centroid = sum(points, Vector()) / len(points)
        per_hand = {}
        for hand in hands:
            head = bone_world_head(rig, hand)
            per_hand[hand] = {
                "centroid_to_hand_m": round((centroid - head).length, 4),
                "nearest_vertex_to_hand_m": round(min((p - head).length for p in points), 4),
            }
        nearest = min(per_hand, key=lambda h: per_hand[h]["nearest_vertex_to_hand_m"])
        result[obj.name] = {"nearest_hand": nearest, **per_hand[nearest],
                            "centroid_height_m": round(centroid.z, 4)}
    return result


def material_report(mesh_objects):
    report = {}
    for obj in mesh_objects:
        for slot in obj.material_slots:
            mat = slot.material
            if mat is None or mat.name in report:
                continue
            entry = {"has_color_texture": False, "image": None, "image_size": None, "loads": False}
            if mat.use_nodes:
                bsdf = next((n for n in mat.node_tree.nodes if n.type == "BSDF_PRINCIPLED"), None)
                if bsdf is not None:
                    link = next((l for l in bsdf.inputs["Base Color"].links), None)
                    node = link.from_node if link else None
                    # Walk back through mix or colour nodes to the image.
                    seen = 0
                    while node is not None and node.type != "TEX_IMAGE" and seen < 8:
                        seen += 1
                        nxt = None
                        for inp in node.inputs:
                            if inp.links:
                                nxt = inp.links[0].from_node
                                break
                        node = nxt
                    if node is not None and node.type == "TEX_IMAGE" and node.image is not None:
                        img = node.image
                        entry["has_color_texture"] = True
                        entry["image"] = img.filepath
                        try:
                            img.reload()
                            _ = img.pixels[0]
                            entry["image_size"] = list(img.size)
                            entry["loads"] = img.size[0] > 0 and img.size[1] > 0
                        except Exception as exc:  # noqa: BLE001 - reported, not hidden
                            entry["error"] = str(exc)
            report[mat.name] = entry
    return report


# ---------------------------------------------------------------------------- rendering

def setup_render(out_size=720):
    scene = bpy.context.scene
    scene.render.engine = "BLENDER_WORKBENCH"
    scene.render.resolution_x = out_size
    scene.render.resolution_y = out_size
    scene.render.film_transparent = False
    shading = scene.display.shading
    shading.light = "STUDIO"
    shading.color_type = "TEXTURE"
    shading.show_shadows = False
    shading.show_cavity = False
    scene.display.render_aa = "8"
    world = scene.world or bpy.data.worlds.new("World")
    scene.world = world
    world.color = (0.07, 0.068, 0.064)
    cam_data = bpy.data.cameras.new("VerifyCam")
    cam_data.type = "ORTHO"
    cam = bpy.data.objects.new("VerifyCam", cam_data)
    scene.collection.objects.link(cam)
    scene.camera = cam
    return cam


def frame_camera(cam, lo, hi, direction):
    """Orthographic camera looking along -direction at the box, with a small margin."""
    center = (lo + hi) / 2
    size = hi - lo
    extent = max(size.x, size.y, size.z) * 1.15
    cam.data.ortho_scale = extent
    distance = extent * 3
    cam.location = center + direction.normalized() * distance
    look = (center - cam.location).normalized()
    cam.rotation_euler = look.to_track_quat("-Z", "Y").to_euler()
    cam.data.clip_end = distance * 4


# glTF puts an asset's front at +Z, which Blender's importer turns into -Y: the camera stands at -Y for the front.
VIEWS = (("front", Vector((0, -1, 0))), ("side", Vector((1, 0, 0))))


def contact_sheet(rows, path, cell=360):
    """Tiles renders into one PNG. rows: list of lists of image paths, all the same size."""
    import numpy as np
    cols = max(len(r) for r in rows)
    sheet = np.zeros((cell * len(rows), cell * cols, 4), dtype=np.float32)
    first = bpy.data.images.load(rows[0][0])
    sheet[:, :] = first.pixels[:4]  # empty cells take the background colour of the renders
    bpy.data.images.remove(first)
    for r, row in enumerate(rows):
        for c, image_path in enumerate(row):
            img = bpy.data.images.load(image_path)
            img.scale(cell, cell)
            px = np.array(img.pixels[:], dtype=np.float32).reshape(cell, cell, 4)
            # Blender rows start at the bottom; the first row of the sheet goes on top.
            y0 = (len(rows) - 1 - r) * cell
            sheet[y0:y0 + cell, c * cell:(c + 1) * cell] = px
            bpy.data.images.remove(img)
    out = bpy.data.images.new("contact_sheet", cols * cell, len(rows) * cell, alpha=True)
    out.pixels[:] = sheet.ravel()
    out.filepath_raw = path
    out.file_format = "PNG"
    out.save()


# ---------------------------------------------------------------------------- main

def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if len(argv) < 2:
        print("usage: blender -b -P verify_package.py -- <package_dir> <out_dir>")
        sys.exit(2)
    package_dir, out_dir = os.path.abspath(argv[0]), os.path.abspath(argv[1])
    os.makedirs(out_dir, exist_ok=True)

    with open(os.path.join(package_dir, "manifest.json"), encoding="utf-8") as f:
        manifest = json.load(f)

    bpy.ops.wm.read_factory_settings(use_empty=True)
    started = time.time()
    rig, objects, actions = import_package(
        os.path.join(package_dir, manifest["gltf"]), manifest["hero"]["name"],
        fps=30, start_clip=manifest.get("start_clip"))
    import_seconds = time.time() - started

    checks = {}
    result = {"blender": bpy.app.version_string, "import_seconds": round(import_seconds, 2),
              "objects": sorted(o.name for o in objects), "actions": sorted(a.name for a in actions),
              "checks": checks}

    armatures = [o for o in objects if o.type == "ARMATURE"]
    meshes = [o for o in objects if o.type == "MESH"]
    checks["one_armature"] = {"ok": len(armatures) == 1, "value": len(armatures)}
    checks["has_mesh"] = {"ok": len(meshes) >= 1, "value": len(meshes)}
    result["bone_count"] = len(rig.data.bones)

    # Actions: three, with the expected lengths at 30 fps.
    clip_results = {}
    for clip in manifest["clips"]:
        action = find_action(actions, clip["gltf_name"])
        expected = clip["frames"] - 1
        if action is None:
            clip_results[clip["gltf_name"]] = {"ok": False, "error": "no action"}
            continue
        start, end = action.frame_range
        length = end - start
        clip_results[clip["gltf_name"]] = {
            "ok": abs(length - expected) <= 1.0,
            "action": action.name, "frame_range": [round(start, 3), round(end, 3)],
            "length_frames": round(length, 3), "expected_frames": expected,
            "slots": len(action.slots),
        }
    checks["actions"] = {"ok": len(clip_results) == len(manifest["clips"]) and all(c["ok"] for c in clip_results.values()),
                         "count": sum(1 for c in clip_results.values() if c.get("action")), "clips": clip_results}

    # Height in the start clip (idle), first frame.
    start_action = find_action(actions, manifest["start_clip"]) if manifest.get("start_clip") else None
    if start_action is not None:
        play(rig, start_action)
    bpy.context.scene.frame_set(bpy.context.scene.frame_start)
    lo, hi = bounds([p for m in meshes for p in evaluated_world_points(m)])
    height = hi.z - lo.z
    checks["height"] = {"ok": 1.2 <= height <= 2.5, "value_m": round(height, 4),
                        "bounds_min": [round(v, 3) for v in lo], "bounds_max": [round(v, 3) for v in hi]}

    # Every material has a colour texture that loads.
    materials = material_report(meshes)
    checks["materials"] = {"ok": bool(materials) and all(m["has_color_texture"] and m["loads"] for m in materials.values()),
                           "materials": materials}

    # Weapon alignment in the start clip, and in the bind pose for comparison.
    weapon_names = set(manifest["weapon"]["meshes"])
    weapon_objects = [o for o in meshes if o.name in weapon_names or (o.data and o.data.name in weapon_names)]
    hands = hand_bones(rig)
    alignment = {"weapon_objects": [o.name for o in weapon_objects], "hand_bones": hands}
    if weapon_objects and hands:
        mid = int((bpy.context.scene.frame_start + bpy.context.scene.frame_end) / 2)
        bpy.context.scene.frame_set(mid)
        alignment["clip"] = start_action.name if start_action else None
        alignment["frame"] = mid
        alignment["in_clip"] = weapon_alignment(rig, weapon_objects, hands)
        anim = rig.animation_data
        saved = anim.action
        anim.action = None
        for pb in rig.pose.bones:
            pb.matrix_basis.identity()
        bpy.context.view_layer.update()
        alignment["bind_pose"] = weapon_alignment(rig, weapon_objects, hands)
        anim.action = saved
        if saved and anim.action_slot is None and saved.slots:
            anim.action_slot = saved.slots[0]
        worst = max(v["nearest_vertex_to_hand_m"] for v in alignment["in_clip"].values())
        alignment["ok"] = worst <= 0.10
    else:
        alignment["ok"] = False
    checks["weapon_alignment"] = alignment

    # Renders: front and side of each clip at its middle frame.
    cam = setup_render()
    renders = []

    # Bind pose first, as a reference for the clip renders.
    anim = rig.animation_data
    saved_action, anim.action = anim.action, None
    for pb in rig.pose.bones:
        pb.matrix_basis.identity()
    bpy.context.view_layer.update()
    lo, hi = bounds([p for m in meshes for p in evaluated_world_points(m)])
    result["bind_pose_bounds"] = {"min": [round(v, 3) for v in lo], "max": [round(v, 3) for v in hi]}
    for view, direction in VIEWS:
        frame_camera(cam, lo, hi, direction)
        path = os.path.join(out_dir, f"bind_pose_{view}.png")
        bpy.context.scene.render.filepath = path
        bpy.ops.render.render(write_still=True)
        renders.append(path)
    anim.action = saved_action
    for clip in manifest["clips"]:
        action = find_action(actions, clip["gltf_name"])
        if action is None:
            continue
        play(rig, action)
        frame = int((bpy.context.scene.frame_start + bpy.context.scene.frame_end) / 2)
        bpy.context.scene.frame_set(frame)
        lo, hi = bounds([p for m in meshes for p in evaluated_world_points(m)])
        result.setdefault("clip_bounds", {})[clip["gltf_name"]] = {"frame": frame, "min": [round(v, 3) for v in lo], "max": [round(v, 3) for v in hi]}
        leaf = clip["gltf_name"].rsplit("/", 1)[-1]
        for view, direction in VIEWS:
            frame_camera(cam, lo, hi, direction)
            path = os.path.join(out_dir, f"{leaf}_{view}.png")
            bpy.context.scene.render.filepath = path
            bpy.ops.render.render(write_still=True)
            renders.append(path)
    result["renders"] = renders
    fronts = [p for p in renders if p.endswith("_front.png")]
    sides = [p for p in renders if p.endswith("_side.png")]
    sheet_path = os.path.join(out_dir, "contact_sheet.png")
    contact_sheet([fronts, sides], sheet_path)
    result["contact_sheet"] = sheet_path

    # Save and reopen: actions survive.
    blend_path = os.path.join(out_dir, "verify.blend")
    bpy.ops.wm.save_as_mainfile(filepath=blend_path)
    names_before = {a.name for a in bpy.data.actions}
    bpy.ops.wm.open_mainfile(filepath=blend_path)
    names_after = {a.name for a in bpy.data.actions}
    checks["save_reopen"] = {"ok": names_before <= names_after, "actions_after": len(names_after)}

    result["ok"] = all(c.get("ok") for c in checks.values())
    text = json.dumps(result, indent=2)
    with open(os.path.join(out_dir, "verify_result.json"), "w", encoding="utf-8") as f:
        f.write(text)
    print("VERIFY_RESULT_BEGIN")
    print(text)
    print("VERIFY_RESULT_END")
    sys.stdout.flush()
    os._exit(0 if result["ok"] else 1)


if __name__ == "__main__":
    main()
