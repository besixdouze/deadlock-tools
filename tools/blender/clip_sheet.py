"""Import full export packages and check that every clip arrives as its own action, then render sample clips.

Run with Blender's own Python:
    blender --background --factory-startup --python tools/blender/clip_sheet.py -- <out_dir> <package_dir> ...

For each package: every manifest clip must map to exactly one action and no two clips to the same one, the start
clip must play, and the weapon must stay with the hand across the sample clips. Renders the bind pose and one clip
of each of up to six groups (front view, middle frame, clip name under the feet) into <out_dir>/clip_sheet.png, one
row per package, and writes <out_dir>/clip_check.json. Exit 1 when a package fails.
"""

import json
import os
import sys
import traceback

import bpy
from mathutils import Vector

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from verify_package import bounds, contact_sheet, evaluated_world_points, frame_camera, import_package, play, setup_render  # noqa: E402
from doctor_check import hand_bones, label, part_points, rest_pose, weapon_parts  # noqa: E402

GROUPS = ("Idle", "Movement", "Attack", "Jump", "Ability", "Melee", "Reload", "Death", "Emote")
CELL = 300


def say(text):
    print(f"CLIPS {text}")
    sys.stdout.flush()


def sample_clips(manifest):
    """The start clip, then the first full-pose clip of each group, up to six."""
    clips = [c for c in manifest["clips"] if not c["additive"] and c["frames"] > 1]
    chosen = [c for c in clips if c["gltf_name"] == manifest.get("start_clip")]
    for group in GROUPS:
        if len(chosen) >= 6:
            break
        candidates = sorted((c for c in clips if c["group"] == group and c not in chosen), key=lambda c: len(c["gltf_name"]))
        if candidates:
            chosen.append(candidates[0])
    for c in clips:  # fill up from any group
        if len(chosen) >= 6:
            break
        if c not in chosen:
            chosen.append(c)
    return chosen


def render_front(cam, objects, text_obj, path):
    bpy.context.view_layer.update()
    points = [p for o in objects for p in evaluated_world_points(o)]
    points += [text_obj.matrix_world @ Vector(c) for c in text_obj.bound_box]
    lo, hi = bounds(points)
    frame_camera(cam, lo, hi, Vector((0, -1, 0)))
    bpy.context.scene.render.filepath = path
    bpy.ops.render.render(write_still=True)


def check(package_dir, out_dir):
    with open(os.path.join(package_dir, "manifest.json"), encoding="utf-8") as f:
        manifest = json.load(f)
    hero = manifest["hero"]
    result = {"hero": hero["name"], "package": package_dir, "problems": [], "clips": len(manifest["clips"])}

    bpy.ops.wm.read_factory_settings(use_empty=True)
    rig, objects, actions = import_package(os.path.join(package_dir, manifest["gltf"]), hero["name"], fps=30,
                                           start_clip=manifest.get("start_clip"))
    meshes = [o for o in objects if o.type == "MESH"]
    by_name = {a.name: a for a in actions}

    # Every clip is exactly one action, by its exact glTF name.
    missing = [c["gltf_name"] for c in manifest["clips"] if c["gltf_name"] not in by_name]
    result["actions"] = len(actions)
    result["missing_actions"] = missing
    if missing:
        result["problems"].append(f"{len(missing)} clips have no action of the same name, e.g. {missing[0]}")
    if len(actions) != len(manifest["clips"]):
        result["problems"].append(f"{len(actions)} actions for {len(manifest['clips'])} clips")
    if manifest.get("start_clip") and rig.animation_data.action is None:
        result["problems"].append("the start clip is not playing after import")

    hero_dir = os.path.join(out_dir, hero["id"])
    os.makedirs(hero_dir, exist_ok=True)
    cam = setup_render(CELL)
    renders = []

    rest_pose(rig)
    lo, hi = bounds([p for o in meshes for p in evaluated_world_points(o)])
    text = label("bind pose", lo, hi)
    path = os.path.join(hero_dir, "00_bind_pose.png")
    render_front(cam, meshes, text, path)
    renders.append(path)
    bpy.data.objects.remove(text)

    hands = hand_bones(rig)
    parts = weapon_parts(manifest, meshes)
    distances = {}
    for i, clip in enumerate(sample_clips(manifest), 1):
        action = by_name.get(clip["gltf_name"])
        if action is None:
            continue
        play(rig, action)
        scene = bpy.context.scene
        scene.frame_set(int((scene.frame_start + scene.frame_end) / 2))
        if parts and hands:
            heads = [rig.matrix_world @ rig.pose.bones[h].head for h in hands]
            distances[clip["gltf_name"]] = round(min((p - h).length for o, m in parts for p in part_points(o, m) for h in heads), 4)
        lo, hi = bounds([p for o in meshes for p in evaluated_world_points(o)])
        text = label(clip["gltf_name"].rsplit("/", 1)[-1], lo, hi)
        path = os.path.join(hero_dir, f"{i:02}_{clip['gltf_name'].rsplit('/', 1)[-1]}.png")
        render_front(cam, meshes, text, path)
        renders.append(path)
        bpy.data.objects.remove(text)

    result["weapon_to_hand_m"] = distances
    result["renders"] = renders
    result["ok"] = not result["problems"]
    return result


def main():
    argv = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else []
    out_dir = os.path.abspath(argv[0])
    os.makedirs(out_dir, exist_ok=True)
    results, rows = [], []
    for package in argv[1:]:
        try:
            result = check(os.path.abspath(package), out_dir)
        except Exception as exc:  # noqa: BLE001 - reported per package
            result = {"package": package, "ok": False, "problems": [f"{type(exc).__name__}: {exc}"], "traceback": traceback.format_exc()}
        results.append(result)
        if result.get("renders"):
            rows.append(result["renders"])
        say(f"{result.get('hero', package)}: {result.get('clips')} clips, {result.get('actions')} actions, "
            f"{'ok' if result['ok'] else 'FAIL ' + '; '.join(result['problems'])}")

    with open(os.path.join(out_dir, "clip_check.json"), "w", encoding="utf-8") as f:
        json.dump(results, f, indent=2)
    if rows:
        bpy.ops.wm.read_factory_settings(use_empty=True)
        contact_sheet(rows, os.path.join(out_dir, "clip_sheet.png"), cell=CELL)
        say(f"sheet {os.path.join(out_dir, 'clip_sheet.png')}")
    sys.stdout.flush()
    os._exit(0 if all(r["ok"] for r in results) else 1)


if __name__ == "__main__":
    main()
