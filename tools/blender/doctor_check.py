"""doctor --blender: import every test package headless, check that it arrives rigged and animated, render it.

Run with Blender's own Python (the doctor command does this):
    blender --background --factory-startup --python tools/blender/doctor_check.py -- <out_dir> <hero_id>=<package_dir> ...

Packages are imported with the Blender add-on (blender/deadlock_tools_blender), the same code File > Import and
the app's send use, so doctor checks the add-on on every released hero.

For each package it writes <out_dir>/<hero_id>/verify_result.json and front.png, and at the end
<out_dir>/contact_sheet.png with every hero. A package fails when it does not import, has no single armature, has
meshes that are not bound to the armature, lacks a clip action, does not move at all in its clip, has an
implausible height, or has colour textures that do not load. The weapon's distance to the nearest hand is
measured; doctor compares it with the baseline.
Progress lines start with "DOCTOR ".
"""

import json
import math
import os
import re
import sys
import time
import traceback

import bpy
from mathutils import Vector

HERE = os.path.dirname(os.path.abspath(__file__))
# The add-on sits at blender/ two levels up, in the repository and beside the built executable alike.
sys.path[:0] = [HERE, os.path.normpath(os.path.join(HERE, "..", "..", "blender"))]
import deadlock_tools_blender as addon  # noqa: E402 - Blender's Python needs the path first
from deadlock_tools_blender import importer as addon_importer, package as addon_package  # noqa: E402
from verify_package import (  # noqa: E402
    bounds, contact_sheet, evaluated_world_points, frame_camera, material_report, setup_render,
)

# A vertex that moves less than this between the bind pose and the clip counts as frozen.
FROZEN_M = 0.0005
# The nearest weapon vertex must be this close to a hand in the clip.
WEAPON_TO_HAND_M = 0.30
HEIGHT_RANGE_M = (0.5, 5.0)
HAND_RE = re.compile(r"^(.*_)?hand_[lr]$", re.IGNORECASE)
CELL = 300


def say(text):
    print(f"DOCTOR {text}")
    sys.stdout.flush()


def hand_bones(rig):
    """Hand bones, a second character's too (rider_hand_R), but not helpers that carry a weapon (weapon_hand_R,
    rider_object_hand_R, prop_hand_R). Some hands have no fingers (Bebop's left arm), so fingers are not required."""
    return [b.name for b in rig.pose.bones
            if HAND_RE.match(b.name) and not {"weapon", "object", "prop"} & set(b.name.lower().split("_"))]


def bound_to(obj, rig):
    return any(m.type == "ARMATURE" and m.object == rig for m in obj.modifiers) or (obj.parent == rig and obj.parent_type == "ARMATURE")


def unweighted_vertices(obj):
    return sum(1 for v in obj.data.vertices if not any(g.weight > 0 for g in v.groups))


def rest_pose(rig):
    anim = rig.animation_data
    anim.action = None
    for pb in rig.pose.bones:
        pb.matrix_basis.identity()
    bpy.context.view_layer.update()


def part_points(obj, material):
    """World positions of a weapon part: the whole mesh, or only the faces using one material."""
    depsgraph = bpy.context.evaluated_depsgraph_get()
    evaluated = obj.evaluated_get(depsgraph)
    mesh = evaluated.to_mesh()
    try:
        matrix = evaluated.matrix_world
        if material is None:
            return [matrix @ v.co for v in mesh.vertices]
        slots = {i for i, s in enumerate(obj.material_slots)
                 if s.material and (s.material.name == material or s.material.name.startswith(material + "."))}
        indices = {i for p in mesh.polygons if p.material_index in slots for i in p.vertices}
        return [matrix @ mesh.vertices[i].co for i in indices]
    finally:
        evaluated.to_mesh_clear()


def weapon_parts(manifest, meshes):
    parts = []
    for part in manifest["weapon"].get("parts", []):
        obj = next((o for o in meshes if o.name == part["mesh"] or (o.data and o.data.name == part["mesh"])), None)
        if obj is not None:
            parts.append((obj, part.get("material")))
    return parts


def label(text, lo, hi):
    """Hero name under the feet, facing the front camera."""
    curve = bpy.data.curves.new("label", "FONT")
    curve.body = text
    curve.align_x = "CENTER"
    size = max(hi.z - lo.z, 0.5) * 0.09
    curve.size = size
    obj = bpy.data.objects.new("label", curve)
    obj.location = Vector(((lo.x + hi.x) / 2, lo.y - 0.05, lo.z - size * 1.4))
    obj.rotation_euler = (math.pi / 2, 0, 0)
    bpy.context.scene.collection.objects.link(obj)
    return obj


def check(hero_id, package_dir, out_dir):
    started = time.time()
    problems = []
    checks = {}
    warnings = []
    result = {"hero_id": hero_id, "package": package_dir, "blender": bpy.app.version_string, "checks": checks,
              "problems": problems, "warnings": warnings}

    with open(os.path.join(package_dir, "manifest.json"), encoding="utf-8") as f:
        manifest = json.load(f)
    name = manifest["hero"]["name"]

    bpy.ops.wm.read_homefile(use_empty=True, use_factory_startup=True)
    summary = addon_importer.import_package(addon_package.load(os.path.join(package_dir, "manifest.json")), bpy.context)
    rig = bpy.context.scene.deadlock_tools.rig
    hero = rig.deadlock_tools
    # The import shows the A pose, which may hide the weapon; the checks measure the whole hero.
    checks["addon_pose"] = summary.get("pose")
    hero.weapon_hidden_by_rest_pose = False
    hero.weapon_visible = True
    objects = list(hero.collection.objects)
    clip_items = {c.gltf_name: c for c in hero.clips}
    # Warnings the add-on adds itself (not the package's own) mean the package and the import disagree.
    for text in [w.text for w in hero.warnings if w.text not in manifest["warnings"]]:
        problems.append(f"add-on: {text}")
    checks["addon_collection"] = summary["collection"]
    checks["addon_weapon_parts"] = len(hero.weapon_parts)
    checks["import_seconds"] = round(time.time() - started, 2)

    armatures = [o for o in objects if o.type == "ARMATURE"]
    meshes = [o for o in objects if o.type == "MESH"]
    checks["armatures"] = len(armatures)
    checks["bones"] = len(rig.data.bones)
    checks["meshes"] = len(meshes)
    if len(armatures) != 1:
        problems.append(f"{len(armatures)} armatures, one expected")

    unbound = [o.name for o in meshes if not bound_to(o, rig)]
    unweighted = {o.name: n for o in meshes if (n := unweighted_vertices(o)) > 0}
    checks["unbound_meshes"] = unbound
    checks["unweighted_vertices"] = unweighted
    if unbound:
        problems.append(f"meshes not bound to the armature: {', '.join(unbound)}")
    if unweighted:
        problems.append("vertices without weights: " + ", ".join(f"{k} {v}" for k, v in unweighted.items()))

    clip_actions = {}
    for clip in manifest["clips"]:
        item = clip_items.get(clip["gltf_name"])
        action = item.action if item is not None else None
        clip_actions[clip["gltf_name"]] = action.name if action else None
    checks["actions"] = [a for a in clip_actions.values() if a]
    missing = [k for k, v in clip_actions.items() if v is None]
    if missing:
        problems.append(f"no action for {', '.join(missing)}")

    # Bind pose, then the start clip at its middle frame: what does not move is frozen.
    rest_pose(rig)
    rest = {o.name: evaluated_world_points(o) for o in meshes}
    start_item = clip_items.get(manifest["start_clip"]) if manifest.get("start_clip") else None
    start_action = start_item.action if start_item is not None else None
    if start_action is None:
        problems.append("the start clip did not import")
        result["ok"] = False
        return result, name, None
    addon_importer.play(bpy.context.scene, rig, start_item)
    scene = bpy.context.scene
    frame = int((scene.frame_start + scene.frame_end) / 2)
    scene.frame_set(frame)
    posed = {o.name: evaluated_world_points(o) for o in meshes}

    total = frozen = 0
    frozen_meshes = []
    for o in meshes:
        moved = [(a - b).length for a, b in zip(rest[o.name], posed[o.name])]
        still = sum(1 for d in moved if d < FROZEN_M)
        total += len(moved)
        frozen += still
        if moved and still == len(moved):
            frozen_meshes.append(o.name)
    checks["clip"] = start_action.name
    checks["frame"] = frame
    checks["frozen_share"] = round(frozen / total, 4) if total else None
    checks["frozen_meshes"] = frozen_meshes
    if total and frozen == total:
        problems.append("nothing moves in the start clip")

    lo, hi = bounds([p for pts in posed.values() for p in pts])
    checks["height_m"] = round(hi.z - lo.z, 3)
    if not HEIGHT_RANGE_M[0] <= hi.z - lo.z <= HEIGHT_RANGE_M[1]:
        problems.append(f"height {hi.z - lo.z:.2f} m")

    # The nearest weapon part must be in or near a hand in the clip.
    hands = hand_bones(rig)
    checks["hand_bones"] = hands
    parts = weapon_parts(manifest, meshes)
    checks["weapon_parts_found"] = [f"{o.name}{':' + m if m else ''}" for o, m in parts]
    if parts and hands:
        heads = {h: rig.matrix_world @ rig.pose.bones[h].head for h in hands}
        best = None
        for obj, material in parts:
            for point in part_points(obj, material):
                for hand, head in heads.items():
                    d = (point - head).length
                    if best is None or d < best[0]:
                        best = (d, hand, f"{obj.name}{':' + material if material else ''}")
        if best is not None:
            checks["weapon_to_hand_m"] = round(best[0], 4)
            checks["weapon_nearest"] = {"hand": best[1], "part": best[2]}
            # Not a failure: some weapons float by design (Solomon's chessboard). doctor compares the distance with
            # the baseline and reports it when it is new or grew.
            if best[0] > WEAPON_TO_HAND_M:
                checks["weapon_far_from_hand"] = True
        else:
            warnings.append("the weapon parts have no vertices")
    elif manifest["weapon"].get("parts"):
        warnings.append("weapon parts or hand bones not found in Blender, so the weapon position was not measured")
    checks.setdefault("weapon_to_hand_m", None)

    materials = material_report(meshes)
    broken = [k for k, m in materials.items() if m["has_color_texture"] and not m["loads"]]
    checks["materials"] = len(materials)
    checks["materials_without_color"] = [k for k, m in materials.items() if not m["has_color_texture"]]
    if broken:
        problems.append(f"colour textures that do not load: {', '.join(broken)}")

    # Front render at the checked frame, with the hero's name under the feet.
    hero_dir = os.path.join(out_dir, hero_id)
    os.makedirs(hero_dir, exist_ok=True)
    cam = setup_render(CELL)
    text = label(name, lo, hi)
    bpy.context.view_layer.update()
    full_lo, full_hi = bounds([p for pts in posed.values() for p in pts] + [text.matrix_world @ Vector(c) for c in text.bound_box])
    frame_camera(cam, full_lo, full_hi, Vector((0, -1, 0)))
    render = os.path.join(hero_dir, "front.png")
    scene.render.filepath = render
    bpy.ops.render.render(write_still=True)
    result["render"] = render

    checks["seconds"] = round(time.time() - started, 2)
    result["ok"] = not problems
    return result, name, render


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    if len(argv) < 2:
        print("usage: blender -b -P doctor_check.py -- <out_dir> <hero_id>=<package_dir> ...")
        sys.exit(2)
    out_dir = os.path.abspath(argv[0])
    os.makedirs(out_dir, exist_ok=True)
    jobs = [a.split("=", 1) for a in argv[1:]]
    addon.register()

    renders = []
    failed = 0
    for i, (hero_id, package_dir) in enumerate(jobs, 1):
        hero_dir = os.path.join(out_dir, hero_id)
        os.makedirs(hero_dir, exist_ok=True)
        try:
            result, name, render = check(hero_id, os.path.abspath(package_dir), out_dir)
        except Exception as exc:  # noqa: BLE001 - one package never stops the rest; the reason goes in the result
            result = {"hero_id": hero_id, "ok": False, "checks": {}, "problems": [f"{type(exc).__name__}: {exc}"],
                      "traceback": traceback.format_exc()}
            name, render = hero_id, None
        with open(os.path.join(hero_dir, "verify_result.json"), "w", encoding="utf-8") as f:
            json.dump(result, f, indent=2)
        if render:
            renders.append(render)
        failed += 0 if result["ok"] else 1
        status = "ok" if result["ok"] else "FAIL " + "; ".join(result["problems"])
        if result.get("warnings"):
            status += " (warning: " + "; ".join(result["warnings"]) + ")"
        say(f"{i:2}/{len(jobs)} {name}: {status}")

    if renders:
        columns = 7
        rows = [renders[i:i + columns] for i in range(0, len(renders), columns)]
        bpy.ops.wm.read_homefile(use_empty=True, use_factory_startup=True)
        sheet = os.path.join(out_dir, "contact_sheet.png")
        contact_sheet(rows, sheet, cell=CELL)
        say(f"contact sheet {sheet}")

    sys.stdout.flush()
    os._exit(1 if failed else 0)


if __name__ == "__main__":
    main()
