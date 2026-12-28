# SPDX-License-Identifier: GPL-3.0-or-later
"""Imports a package into the scene: one collection per hero, prop or map, one readable action per clip, the start clip playing.

Heroes and props come in through Blender's glTF importer, maps through map_import.

Clips are matched to actions through the NLA tracks Blender's glTF importer makes: it names each track after its
glTF animation, on every object the animation moves. That holds even when Blender numbers a second copy's actions
(".001"), so importing the same hero twice never mixes the two up.
"""

import re
import time

import bpy
from mathutils import Matrix

from . import map_import
from . import package as package_module

WEAPON_GROUP = "DT weapon"
WEAPON_MODIFIER = "DT hide weapon"
HELD_GROUP = "DT held items"
HELD_MODIFIER = "DT hide held items"
FRAME_RATE_CHOICES = ("ask", "keep", "switch")
# The app's words for the glTF importer's bone directions. It turns the clips' keys with the bones, so the motion is
# the same in all three.
BONE_DIRECTIONS = {"game": "BLENDER", "balanced": "TEMPERANCE", "connected": "FORTUNE"}


class NeedsAnswer(Exception):
    """The scene already has animation at another frame rate: the user must choose. Nothing was imported."""

    def __init__(self, message, scene_fps, clip_fps):
        super().__init__(message)
        self.scene_fps = scene_fps
        self.clip_fps = clip_fps


class ImportFailed(Exception):
    """The import stopped; whatever it had created was removed."""


def effective_fps(scene):
    return scene.render.fps / scene.render.fps_base


def scene_has_animation(scene):
    for obj in scene.objects:
        for owner in (obj, obj.data, getattr(obj.data, "shape_keys", None)):
            anim = getattr(owner, "animation_data", None) if owner is not None else None
            if anim is not None and (anim.action is not None or len(anim.nla_tracks)):
                return True
    return False


# Clip rates in the game files are frames over a rounded duration: 55 / 1.8333 s is 30.0005. Rates this close to a
# whole number are that number.
NOMINAL_FPS_TOLERANCE = 0.05


def nominal_fps(fps):
    whole = round(fps)
    return float(whole) if whole >= 1 and abs(fps - whole) <= NOMINAL_FPS_TOLERANCE else fps


def _fps_pair(fps):
    """Blender stores a rate as fps / fps_base; 29.97 is 30 / 1.001. A whole rate keeps fps_base 1, which the glTF
    importer needs (it converts seconds with fps * fps_base)."""
    whole = max(1, round(fps))
    return whole, 1.0 if fps == whole else whole / fps


def choose_frame_rate(scene, pkg, frame_rate):
    """Set the scene's rate before import (the glTF importer turns seconds into frames at the scene's rate).
    Returns a warning, or None. Raises NeedsAnswer when the user must decide."""
    if pkg.fps is None:
        return None
    target = nominal_fps(pkg.fps)
    if abs(effective_fps(scene) - target) <= NOMINAL_FPS_TOLERANCE:
        return None
    current = effective_fps(scene)
    if scene_has_animation(scene):
        if frame_rate == "ask":
            raise NeedsAnswer(
                f"The scene runs at {current:g} fps and already has animation; {pkg.hero_name}'s clips are "
                f"{target:g} fps. Keep {current:g} fps (the clips are converted, their timing stays right) or "
                f"switch to {target:g} fps (animation already in the scene will play faster or slower).",
                current, target)
        if frame_rate == "keep":
            return f"The scene stays at {current:g} fps; the {target:g} fps clips were converted, so their timing is right."
    scene.render.fps, scene.render.fps_base = _fps_pair(target)
    if frame_rate == "switch" and scene_has_animation(scene):
        return f"The scene was switched from {current:g} to {target:g} fps; animation already in it now plays at the new rate."
    return None


def _named(name, base):
    """Blender numbers clashing names: base, base.001, base.002."""
    return name == base or re.fullmatch(re.escape(base) + r"\.\d{3,}", name) is not None


def _ensure_object_mode(context):
    if context.mode == "OBJECT":
        return
    try:
        bpy.ops.object.mode_set(mode="OBJECT")
    except RuntimeError as e:
        raise ImportFailed(f"Switch to Object Mode first ({e}).") from None


def import_package(pkg, context=None, frame_rate="ask", bones="game", at_cursor=False, fit_timeline=True):
    """Import a checked package (package.load). Returns a summary dict. Raises NeedsAnswer or ImportFailed.

    bones: the direction bones are drawn in, a key of BONE_DIRECTIONS. at_cursor: stand the hero on the 3D cursor
    instead of the origin. fit_timeline: playing a clip sets the scene's frame range to it."""
    if frame_rate not in FRAME_RATE_CHOICES:
        raise ValueError(f"frame_rate must be one of {FRAME_RATE_CHOICES}")
    if bones not in BONE_DIRECTIONS:
        raise ValueError(f"bones must be one of {tuple(BONE_DIRECTIONS)}")
    context = context or bpy.context
    started = time.monotonic()
    scene = context.scene
    _ensure_object_mode(context)
    warnings = []
    fps_warning = choose_frame_rate(scene, pkg, frame_rate)

    old_objects = set(bpy.data.objects)
    old_actions = set(bpy.data.actions)
    old_collections = set(bpy.data.collections)
    collection = bpy.data.collections.new(pkg.hero_name)
    scene.collection.children.link(collection)
    try:
        if pkg.kind == "map":
            rig, objects = _import_map(pkg, collection, context)
        else:
            rig, objects = _import_gltf(pkg, collection, old_objects, bones, warnings)
        actions = [a for a in bpy.data.actions if a not in old_actions]
        clips = _map_clips(pkg, objects, actions, warnings)
        if at_cursor:
            _move_to(scene.cursor.location, objects)
        _store(pkg, rig, collection, clips, objects, warnings + ([fps_warning] if fps_warning else []))
    except Exception as e:
        _undo(collection, old_objects, old_actions, old_collections)
        if isinstance(e, ImportFailed):
            raise
        raise ImportFailed(f"Importing {pkg.hero_name} failed: {e}") from e

    hero = rig.deadlock_tools
    hero.fit_timeline = fit_timeline
    hero.hide_weapon_in_rest_pose = pkg.rest_pose_weapon == "hidden"
    start = next((c for c in hero.clips if c.gltf_name == pkg.start_clip), None)
    if pkg.start_pose == "clip" and start is not None:
        play(scene, rig, start)
    else:
        # The A pose; the start clip is selected in the list, ready to play.
        if start is not None:
            hero.clip_index = list(hero.clips).index(start)
        show_rest_pose(rig)
    scene.deadlock_tools.rig = rig
    for obj in context.view_layer.objects:
        obj.select_set(False)
    if rig.name in context.view_layer.objects:
        rig.select_set(True)
        context.view_layer.objects.active = rig

    return {
        "status": "imported",
        "hero": pkg.hero_name,
        "collection": collection.name,
        "rig": rig.name,
        "objects": len(collection.all_objects),
        "actions": len(hero.clips),
        "start_action": start.action.name if start is not None else None,
        "pose": "rest" if hero.in_rest_pose else "clip",
        "weapon_visible": hero.weapon_visible,
        "frame_range": [scene.frame_start, scene.frame_end],
        "fps": round(effective_fps(scene), 3),
        "warnings": [w.text for w in hero.warnings],
        "seconds": round(time.monotonic() - started, 2),
    }


def _import_gltf(pkg, collection, old_objects, bones, warnings):
    """A hero or prop through Blender's glTF importer. Returns the object that stands for it, and all new objects."""
    result = bpy.ops.import_scene.gltf(
        filepath=pkg.gltf_path, disable_bone_shape=True, bone_heuristic=BONE_DIRECTIONS[bones],
        guess_original_bind_pose=True, import_pack_images=False, import_scene_as_collection=False,
        import_select_created_objects=False)
    if "FINISHED" not in result:
        raise ImportFailed(f"Blender's glTF importer returned {sorted(result)} for {pkg.gltf_path}.")
    objects = [o for o in bpy.data.objects if o not in old_objects]
    rig = _tidy(pkg, collection, objects, warnings)
    if rig not in objects:
        objects.append(rig)
    for material in {s.material for o in objects for s in getattr(o, "material_slots", ()) if s.material}:
        _show_surface_color(material)
    return rig, objects


def _show_surface_color(material):
    """Solid view with Texture colours draws the picture of a material's active node. Blender's importer leaves the last
    one it made there, often the glow or roughness, and such a hero is black. Make it the picture of the surface."""
    nodes = material.node_tree.nodes if material.node_tree else ()
    shader = next((n for n in nodes if n.type == "BSDF_PRINCIPLED"), None)
    if shader is None:
        return
    found = shader
    waiting = [link.from_node for link in shader.inputs["Base Color"].links]
    seen = set()
    while waiting:
        node = waiting.pop(0)
        if node.name in seen:
            continue
        seen.add(node.name)
        if node.type == "TEX_IMAGE":
            found = node
            break
        waiting += [link.from_node for socket in node.inputs for link in socket.links]
    for node in nodes:
        node.select = node == found
    nodes.active = found


def _import_map(pkg, collection, context):
    """A map through the add-on's own reader; the pointer shows how far it is."""
    wm = context.window_manager
    show = wm is not None and not bpy.app.background
    if show:
        wm.progress_begin(0, 100)
    try:
        return map_import.build(pkg, collection, (lambda done: wm.progress_update(round(done * 100))) if show else None)
    except map_import.MapError as e:
        raise ImportFailed(str(e)) from e
    finally:
        if show:
            wm.progress_end()


def _tidy(pkg, collection, objects, warnings):
    """All new objects into the package's collection. Returns the object that stands for it: the rig, or for a prop or
    map the game gives no skeleton, the one mesh, or an empty that holds them all."""
    for obj in objects:
        for c in list(obj.users_collection):
            c.objects.unlink(obj)
        collection.objects.link(obj)
    rigs = [o for o in objects if o.type == "ARMATURE"]
    if not rigs:
        if pkg.kind == "hero":
            raise ImportFailed("The package has no armature, so the hero would not be rigged.")
        top = [o for o in objects if o.parent is None]
        if len(top) == 1:
            return top[0]
        holder = bpy.data.objects.new(pkg.hero_name, None)
        collection.objects.link(holder)
        for obj in top:
            obj.parent = holder
        return holder
    rigs.sort(key=lambda o: len(o.data.bones), reverse=True)
    if len(rigs) > 1:
        warnings.append(f"{len(rigs)} armatures; {rigs[0].name} ({len(rigs[0].data.bones)} bones) is the hero's.")
    return rigs[0]


def _move_to(location, objects):
    """The hero's feet onto a point: its top objects move, everything else follows them."""
    offset = Matrix.Translation(location)
    for obj in objects:
        if obj.parent is None:
            obj.matrix_world = offset @ obj.matrix_world


def _map_clips(pkg, objects, actions, warnings):
    """gltf_name -> (action, slot identifier), read from the importer's NLA tracks, which are then removed."""
    found = {}
    new_actions = set(actions)
    for obj in objects:
        for owner in (obj, getattr(obj.data, "shape_keys", None)):
            anim = getattr(owner, "animation_data", None) if owner is not None else None
            if anim is None:
                continue
            for track in list(anim.nla_tracks):
                strip = track.strips[0] if len(track.strips) else None
                if strip is not None and strip.action in new_actions and owner is obj and obj.type == "ARMATURE":
                    found.setdefault(track.name, (strip.action, strip.action_slot.identifier if strip.action_slot else ""))
                anim.nla_tracks.remove(track)  # no stacked clips
            anim.action = None

    missing = [c.gltf_name for c in pkg.clips if c.gltf_name not in found]
    if missing:
        shown = ", ".join(missing[:5]) + (f" and {len(missing) - 5} more" if len(missing) > 5 else "")
        raise ImportFailed(f"{len(missing)} of {len(pkg.clips)} clips did not arrive as actions: {shown}.")
    expected = {c.gltf_name for c in pkg.clips}
    extra = sorted(set(found) - expected)
    if extra:
        warnings.append(f"{len(extra)} animations in the glTF are not in the manifest: {', '.join(extra[:5])}.")
    return found


def _store(pkg, rig, collection, clips, objects, warnings):
    hero = rig.deadlock_tools
    hero.hero_id = pkg.hero_id
    hero.kind = pkg.kind
    hero.hero_name = pkg.hero_name
    hero.game_build = pkg.game_build
    hero.tested_build = pkg.tested_build or 0
    hero.app_version = pkg.app_version
    hero.parser = pkg.parser or ""
    hero.manifest_path = pkg.manifest_path
    hero.collection = collection

    for clip in pkg.clips:
        action, slot = clips[clip.gltf_name]
        action.name = clip.action_name
        action.use_fake_user = True  # survives save, even while no object uses it
        action["deadlock_tools_clip"] = clip.path
        action["deadlock_tools_hero"] = pkg.hero_id
        item = hero.clips.add()
        item.name = clip.action_name
        item.action = action
        item.slot = slot
        item.gltf_name = clip.gltf_name
        item.path = clip.path
        item.group = clip.group
        item.fps = clip.fps
        item.frames = clip.frames
        item.additive = clip.additive

    meshes = [o for o in objects if o.type == "MESH" and o.data is not None]

    def by_mesh(name):
        return [o for o in meshes if _named(o.data.name, name)]

    hidden = set()
    for mesh in pkg.meshes:
        if not mesh.visible_by_default:
            for obj in by_mesh(mesh.gltf_name):
                obj.hide_viewport = obj.hide_render = True
                hidden.add(obj)

    weapon = pkg.weapon
    hero.weapon_confidence = weapon.confidence or ""
    hero.weapon_explanation = weapon.explanation or ""
    hero.weapon_bones = ", ".join(weapon.bones)
    missing_bones = [b for b in weapon.bones if b not in rig.data.bones] if weapon.bones else []
    if missing_bones:
        warnings.append(f"Weapon bones not in the rig: {', '.join(missing_bones)}.")
    for parts, stored, what, group, modifier in (
            (weapon.parts, hero.weapon_parts, "weapon", WEAPON_GROUP, WEAPON_MODIFIER),
            (pkg.held_items, hero.held_parts, "held item's", HELD_GROUP, HELD_MODIFIER)):
        for part in parts:
            targets = by_mesh(part.mesh)
            if not targets:
                warnings.append(f"The {what} mesh {part.mesh} was not imported.")
            for obj in targets:
                if part.material is not None and not _add_section(obj, part.material, group, modifier):
                    warnings.append(f"The {what} material {part.material} is not on {obj.name}.")
                    continue
                entry = stored.add()
                entry.object = obj
                entry.hidden_by_default = obj in hidden
                entry.material = part.material or ""

    for text in list(pkg.warnings) + warnings:
        hero.warnings.add().text = text


def _add_section(obj, material, group_name, modifier_name):
    """A section inside a bigger mesh: a vertex group of its faces, hidden by an inverted Mask modifier."""
    slots = [i for i, s in enumerate(obj.material_slots) if s.material and _named(s.material.name, material)]
    if not slots:
        return False
    indices = sorted({v for p in obj.data.polygons if p.material_index in slots for v in p.vertices})
    group = obj.vertex_groups.get(group_name) or obj.vertex_groups.new(name=group_name)
    group.add(indices, 1.0, "REPLACE")
    modifier = obj.modifiers.get(modifier_name)
    if modifier is None:
        modifier = obj.modifiers.new(modifier_name, "MASK")
        modifier.mode = "VERTEX_GROUP"
        modifier.vertex_group = group_name
        modifier.invert_vertex_group = True
    modifier.show_viewport = modifier.show_render = False
    return True


def set_weapon_visible(hero, visible):
    _set_visible(hero.weapon_parts, WEAPON_MODIFIER, visible)


def _set_visible(parts, modifier_name, visible):
    for part in parts:
        obj = part.object
        if obj is None:
            continue
        if part.material:
            modifier = obj.modifiers.get(modifier_name)
            if modifier is not None:
                modifier.show_viewport = modifier.show_render = not visible
        else:
            # Showing a part never reveals a mesh the game hides by default; the Meshes panel can.
            obj.hide_viewport = obj.hide_render = not visible or part.hidden_by_default


def show_rest_pose(rig):
    """The bind pose (an A pose for nearly every hero): no action and every pose bone reset. The weapon and the
    other held items hide if the package asked for it, since the game leaves many of them at the feet."""
    hero = rig.deadlock_tools
    if rig.animation_data is not None:
        rig.animation_data.action = None
    for bone in rig.pose.bones if rig.pose is not None else ():
        bone.matrix_basis.identity()
    hero.in_rest_pose = True
    apply_rest_pose_weapon(hero)


def apply_rest_pose_weapon(hero):
    """Hide the weapon and the other held items while the hero stands in the A pose and its setting says so, and show
    again what that hid. A weapon the user hid stays hidden."""
    hide = hero.in_rest_pose and hero.hide_weapon_in_rest_pose
    if hide and hero.weapon_visible and len(hero.weapon_parts):
        hero.weapon_visible = False
        hero.weapon_hidden_by_rest_pose = True
    elif not hide and hero.weapon_hidden_by_rest_pose:
        hero.weapon_hidden_by_rest_pose = False
        hero.weapon_visible = True
    if hide != hero.held_hidden_by_rest_pose:
        hero.held_hidden_by_rest_pose = hide
        _set_visible(hero.held_parts, HELD_MODIFIER, not hide)


def play(scene, rig, item):
    """Assign the clip's action and its slot (without the slot nothing moves), fit the scene's frame range unless the
    hero is set not to, and go to the clip's first frame."""
    action = item.action
    if action is None:
        return False
    hero = rig.deadlock_tools
    hero.in_rest_pose = False
    apply_rest_pose_weapon(hero)
    anim = rig.animation_data or rig.animation_data_create()
    anim.action = action
    slot = next((s for s in action.slots if s.identifier == item.slot), None)
    if slot is None and len(action.slots) == 1:
        slot = action.slots[0]
    if slot is not None and anim.action_slot != slot:
        anim.action_slot = slot
    start, end = action.frame_range
    if hero.fit_timeline:
        scene.frame_start, scene.frame_end = int(start), max(int(start), int(round(end)))
    scene.frame_set(int(start))
    rig.deadlock_tools.clip_index = list(rig.deadlock_tools.clips).index(item)
    return True


def _undo(collection, old_objects, old_actions, old_collections):
    """Remove what a failed import created, so nothing half-imported stays in the file."""
    for obj in [o for o in bpy.data.objects if o not in old_objects]:
        data = obj.data
        bpy.data.objects.remove(obj, do_unlink=True)
        if isinstance(data, bpy.types.Mesh) and data.users == 0:
            bpy.data.meshes.remove(data)
        elif isinstance(data, bpy.types.Armature) and data.users == 0:
            bpy.data.armatures.remove(data)
    for action in [a for a in bpy.data.actions if a not in old_actions]:
        bpy.data.actions.remove(action)
    for c in [c for c in bpy.data.collections if c not in old_collections]:
        bpy.data.collections.remove(c)


def load_and_import(manifest_path, context=None, frame_rate="ask", **options):
    return import_package(package_module.load(manifest_path), context, frame_rate, **options)
