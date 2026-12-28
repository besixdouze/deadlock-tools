# SPDX-License-Identifier: GPL-3.0-or-later
"""The sidebar panel (View3D > Sidebar > Deadlock Tools)."""

import textwrap

import bpy
from bpy.types import Panel, UIList

from . import branding, importer, jobs
from .operators import IMPORT_SCENE_OT_deadlock_tools_package
from .properties import active_hero


def wrapped(layout, text, width=None, icon="NONE"):
    """Labels cannot wrap; split long text into lines that fit the sidebar."""
    if width is None:
        region = bpy.context.region
        scale = bpy.context.preferences.system.ui_scale
        width = max(24, int((region.width if region else 300) / (7 * scale)))
    for i, line in enumerate(textwrap.wrap(text, width) or [""]):
        layout.label(text=line, icon=icon if i == 0 else "BLANK1" if icon != "NONE" else "NONE")


def clip_matches(search, *texts):
    """The clip search: every word must appear in the clip's name, path or group, in any case."""
    haystack = " ".join(texts).lower()
    return all(word in haystack for word in search.lower().split())


class DEADLOCK_TOOLS_UL_clips(UIList):
    def draw_item(self, context, layout, data, item, icon, active_data, active_propname, index):
        rig = data.id_data
        playing = rig.animation_data is not None and item.action is not None and rig.animation_data.action == item.action
        name = item.action.name if item.action else f"{item.name} (missing)"
        row = layout.row(align=True)
        row.label(text=name, icon="PLAY" if playing else "ACTION")
        detail = f"{max(item.frames - 1, 0)} f"
        if item.additive:
            detail += " +"
        row.label(text=detail)

    def filter_items(self, context, data, propname):
        items = getattr(data, propname)
        flags = [self.bitflag_filter_item if clip_matches(data.clip_filter, item.action.name if item.action else item.name,
                                                          item.path, item.group) else 0
                 for item in items]
        order = []
        if self.use_filter_sort_alpha:
            ranked = sorted(range(len(items)), key=lambda i: (items[i].action.name if items[i].action else items[i].name).lower())
            order = [0] * len(items)
            for position, i in enumerate(ranked):
                order[i] = position
        return flags, order


class _HeroPanel:
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = branding.PRODUCT_NAME

    @classmethod
    def poll(cls, context):
        return active_hero(context) is not None


class DEADLOCK_TOOLS_PT_main(Panel):
    bl_space_type = "VIEW_3D"
    bl_region_type = "UI"
    bl_category = branding.PRODUCT_NAME
    bl_label = branding.PRODUCT_NAME

    def draw(self, context):
        layout = self.layout
        layout.label(text=branding.DISCLAIMER, icon="INFO")
        layout.operator(IMPORT_SCENE_OT_deadlock_tools_package.bl_idname, text="Import package", icon="IMPORT")

        scene_props = context.scene.deadlock_tools
        if scene_props.pending_manifest:
            box = layout.box()
            wrapped(box, scene_props.pending_message, icon="QUESTION")
            row = box.row(align=True)
            keep = row.operator("deadlock_tools.answer_frame_rate", text="Keep scene rate")
            keep.choice = "KEEP"
            switch = row.operator("deadlock_tools.answer_frame_rate", text="Use clips' rate")
            switch.choice = "SWITCH"
            box.operator("deadlock_tools.dismiss_question", icon="X")

        rig = active_hero(context)
        if rig is None:
            layout.label(text="Nothing imported in this scene yet.")
        else:
            hero = rig.deadlock_tools
            box = layout.box()
            box.label(text=hero.hero_name, icon="ARMATURE_DATA" if rig.type == "ARMATURE" else "OBJECT_DATA")
            build = f"Game build {hero.game_build}"
            if hero.tested_build and hero.tested_build != hero.game_build:
                build += f" (app tested on {hero.tested_build})"
            box.label(text=build)
            box.label(text=f"Exported by app {hero.app_version}")
            if hero.collection is not None:
                box.label(text=f"Collection: {hero.collection.name}", icon="OUTLINER_COLLECTION")
        layout.prop(scene_props, "rig")

        running = jobs.listener()
        row = layout.row(align=True)
        if running is not None and running.running:
            row.label(text=f"Listening on 127.0.0.1:{running.port}", icon="LINKED")
            row.operator("deadlock_tools.listener", text="", icon="PAUSE").action = "STOP"
        else:
            row.label(text="Not listening for the app", icon="UNLINKED")
            row.operator("deadlock_tools.listener", text="", icon="PLAY").action = "START"


class DEADLOCK_TOOLS_PT_clips(_HeroPanel, Panel):
    bl_label = "Clips"
    bl_parent_id = "DEADLOCK_TOOLS_PT_main"

    @classmethod
    def poll(cls, context):
        rig = active_hero(context)
        return rig is not None and len(rig.deadlock_tools.clips) > 0

    def draw(self, context):
        rig = active_hero(context)
        hero = rig.deadlock_tools
        layout = self.layout
        layout.prop(hero, "clip_filter", text="", icon="VIEWZOOM")
        layout.template_list("DEADLOCK_TOOLS_UL_clips", "", hero, "clips", hero, "clip_index", rows=8)
        row = layout.row(align=True)
        row.operator("deadlock_tools.play_clip", icon="PLAY")
        row.operator("deadlock_tools.stop_clip", icon="PAUSE")
        row.operator("deadlock_tools.rest_pose", icon="ARMATURE_DATA", depress=hero.in_rest_pose)
        layout.prop(hero, "fit_timeline")
        if 0 <= hero.clip_index < len(hero.clips):
            item = hero.clips[hero.clip_index]
            col = layout.column(align=True)
            wrapped(col, item.path)
            kind = "additive" if item.additive else "full pose"
            col.label(text=f"{item.frames} frames at {importer.nominal_fps(item.fps):g} fps, {item.group}, {kind}")
        layout.label(text=f"{len(hero.clips)} clips")


class DEADLOCK_TOOLS_PT_weapon(_HeroPanel, Panel):
    bl_label = "Weapon"
    bl_parent_id = "DEADLOCK_TOOLS_PT_main"

    @classmethod
    def poll(cls, context):
        """Props and maps have no weapon to talk about."""
        rig = active_hero(context)
        return rig is not None and rig.deadlock_tools.kind == "hero"

    def draw(self, context):
        hero = active_hero(context).deadlock_tools
        layout = self.layout
        if len(hero.weapon_parts):
            layout.prop(hero, "weapon_visible")
        else:
            layout.label(text="No weapon mesh in this package.")
        if len(hero.weapon_parts) or len(hero.held_parts):
            layout.prop(hero, "hide_weapon_in_rest_pose")
        if hero.weapon_confidence:
            layout.label(text=f"Found with {hero.weapon_confidence.replace('_', ' ')} confidence")
        if hero.weapon_explanation:
            wrapped(layout.column(align=True), hero.weapon_explanation)
        if hero.weapon_bones:
            wrapped(layout.column(align=True), f"Bones: {hero.weapon_bones}")
        self.list_parts(hero.weapon_parts)
        if len(hero.held_parts):
            layout.label(text="Other held items")
            self.list_parts(hero.held_parts)

    def list_parts(self, parts):
        for part in parts:
            if part.object is not None:
                text = part.object.name + (f", faces of {part.material}" if part.material else "")
                self.layout.label(text=text, icon="MESH_DATA")


class DEADLOCK_TOOLS_PT_meshes(_HeroPanel, Panel):
    bl_label = "Meshes"
    bl_parent_id = "DEADLOCK_TOOLS_PT_main"
    bl_options = {"DEFAULT_CLOSED"}

    def draw(self, context):
        hero = active_hero(context).deadlock_tools
        if hero.collection is None:
            return
        for obj in sorted((o for o in hero.collection.objects if o.type == "MESH"), key=lambda o: o.name):
            row = self.layout.row(align=True)
            row.label(text=obj.name, icon="MESH_DATA")
            row.prop(obj, "hide_viewport", text="", emboss=False)
            row.prop(obj, "hide_render", text="", emboss=False)


class DEADLOCK_TOOLS_PT_warnings(_HeroPanel, Panel):
    bl_label = "Export warnings"
    bl_parent_id = "DEADLOCK_TOOLS_PT_main"

    @classmethod
    def poll(cls, context):
        rig = active_hero(context)
        return rig is not None and len(rig.deadlock_tools.warnings) > 0

    def draw(self, context):
        for warning in active_hero(context).deadlock_tools.warnings:
            wrapped(self.layout.column(align=True), warning.text, icon="ERROR")


CLASSES = (
    DEADLOCK_TOOLS_UL_clips,
    DEADLOCK_TOOLS_PT_main,
    DEADLOCK_TOOLS_PT_clips,
    DEADLOCK_TOOLS_PT_weapon,
    DEADLOCK_TOOLS_PT_meshes,
    DEADLOCK_TOOLS_PT_warnings,
)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)


def unregister():
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
