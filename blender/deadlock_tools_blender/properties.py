# SPDX-License-Identifier: GPL-3.0-or-later
"""Data the add-on keeps in the .blend file, so a saved scene still knows its heroes and clips after reopening."""

import bpy
from bpy.props import (BoolProperty, CollectionProperty, FloatProperty, IntProperty, PointerProperty,
                       StringProperty)
from bpy.types import PropertyGroup

from . import importer


class DEADLOCK_TOOLS_PG_clip(PropertyGroup):
    # name: the action name given at import (the list shows the action's current name)
    action: PointerProperty(type=bpy.types.Action)
    slot: StringProperty(description="Identifier of the action slot that animates the rig")
    gltf_name: StringProperty()
    path: StringProperty(description="Clip path in the game files")
    group: StringProperty()
    fps: FloatProperty()
    frames: IntProperty()
    additive: BoolProperty()


class DEADLOCK_TOOLS_PG_weapon_part(PropertyGroup):
    object: PointerProperty(type=bpy.types.Object)
    material: StringProperty(description="Material of the part's faces inside the mesh; empty for the whole mesh")
    hidden_by_default: BoolProperty()


class DEADLOCK_TOOLS_PG_text(PropertyGroup):
    text: StringProperty()


def _weapon_visible_changed(self, context):
    importer.set_weapon_visible(self, self.weapon_visible)


def _rest_pose_weapon_changed(self, context):
    importer.apply_rest_pose_weapon(self)


class DEADLOCK_TOOLS_PG_hero(PropertyGroup):
    """On the hero's armature object, or on the mesh or empty of a prop without a skeleton."""
    hero_id: StringProperty()
    kind: StringProperty(default="hero")  # package.KINDS
    hero_name: StringProperty()
    game_build: IntProperty()
    tested_build: IntProperty()
    app_version: StringProperty()
    parser: StringProperty()
    manifest_path: StringProperty(subtype="FILE_PATH")
    collection: PointerProperty(type=bpy.types.Collection)
    clips: CollectionProperty(type=DEADLOCK_TOOLS_PG_clip)
    clip_index: IntProperty(name="Clip", default=0, min=0)
    fit_timeline: BoolProperty(name="Fit the timeline", default=True,
                               description="Playing a clip sets the scene's start and end frame to it")
    clip_filter: StringProperty(name="Search", description="Show clips whose name or path contains these words",
                                options={"TEXTEDIT_UPDATE"})
    weapon_parts: CollectionProperty(type=DEADLOCK_TOOLS_PG_weapon_part)
    # What the hero carries besides the weapon (a book, a bag) and the game leaves at the feet in the A pose.
    held_parts: CollectionProperty(type=DEADLOCK_TOOLS_PG_weapon_part)
    weapon_visible: BoolProperty(name="Show weapon", default=True, update=_weapon_visible_changed)
    # The package's choice: hide the weapon and held items while the hero stands in the rest (A) pose, where the game
    # often leaves them at the feet. Playing a clip shows them again.
    hide_weapon_in_rest_pose: BoolProperty(name="Hide in the A pose", default=False, update=_rest_pose_weapon_changed,
                                           description="Hide the weapon and other held items while the hero stands in "
                                                       "the A pose, where the game leaves many of them at the feet")
    in_rest_pose: BoolProperty(description="No clip assigned: the hero stands in its bind pose")
    weapon_hidden_by_rest_pose: BoolProperty(description="The A pose hid the weapon; the next clip shows it again")
    held_hidden_by_rest_pose: BoolProperty(description="The A pose hid the held items; the next clip shows them again")
    weapon_confidence: StringProperty()
    weapon_explanation: StringProperty()
    weapon_bones: StringProperty()
    warnings: CollectionProperty(type=DEADLOCK_TOOLS_PG_text)


def is_hero(obj):
    """An imported hero, prop or map: its rig, or the mesh or empty that stands for one without a skeleton."""
    return obj is not None and bool(obj.deadlock_tools.hero_id)


def _poll_hero(self, obj):
    return is_hero(obj)


def active_hero(context):
    """The hero of the active object (its rig or a mesh under it), else the scene's last imported hero."""
    obj = context.active_object
    while obj is not None:
        if is_hero(obj):
            return obj
        obj = obj.parent
    rig = context.scene.deadlock_tools.rig
    if is_hero(rig) and context.scene.objects.get(rig.name) is rig:
        return rig
    return None


class DEADLOCK_TOOLS_PG_scene(PropertyGroup):
    rig: PointerProperty(type=bpy.types.Object, name="Imported", poll=_poll_hero,
                         description="The hero or prop the panel shows when the selection is not part of one")
    # A package waiting for the frame-rate answer.
    pending_manifest: StringProperty()
    pending_message: StringProperty()
    pending_bones: StringProperty(default="game")
    pending_at_cursor: BoolProperty()
    pending_fit_timeline: BoolProperty(default=True)


CLASSES = (
    DEADLOCK_TOOLS_PG_clip,
    DEADLOCK_TOOLS_PG_weapon_part,
    DEADLOCK_TOOLS_PG_text,
    DEADLOCK_TOOLS_PG_hero,
    DEADLOCK_TOOLS_PG_scene,
)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.Object.deadlock_tools = PointerProperty(type=DEADLOCK_TOOLS_PG_hero)
    bpy.types.Scene.deadlock_tools = PointerProperty(type=DEADLOCK_TOOLS_PG_scene)


def unregister():
    del bpy.types.Scene.deadlock_tools
    del bpy.types.Object.deadlock_tools
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
