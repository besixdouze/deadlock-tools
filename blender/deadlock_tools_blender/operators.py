# SPDX-License-Identifier: GPL-3.0-or-later
import bpy
from bpy.props import BoolProperty, EnumProperty, IntProperty, StringProperty
from bpy.types import Operator
from bpy_extras.io_utils import ImportHelper

from . import branding, importer, jobs, package
from .properties import active_hero

FRAME_RATE_ITEMS = (
    ("ASK", "Ask", "Ask when the scene already has animation at another frame rate"),
    ("KEEP", "Keep the scene's rate", "Convert the clips to the scene's frame rate; their timing stays right"),
    ("SWITCH", "Use the clips' rate", "Switch the scene to the clips' frame rate"),
)

BONE_ITEMS = (
    ("GAME", "Game", "The game's own bone axes, unchanged"),
    ("BALANCED", "Balanced", "Each bone along whichever of its own axes is closest to its child"),
    ("CONNECTED", "Connected", "Each bone points exactly at its child"),
)


def _report_result(op, result):
    op.report({"INFO"}, f"{result['hero']}: {result['actions']} clips in collection {result['collection']}, "
                        f"playing {result['start_action'] or 'nothing'} ({result['seconds']:g} s).")
    for warning in result["warnings"]:
        op.report({"WARNING"}, warning)


def _import(op, context, manifest_path, frame_rate, **options):
    try:
        pkg = package.load(manifest_path)
        result = importer.import_package(pkg, context, frame_rate, **options)
    except package.ManifestError as e:
        op.report({"ERROR"}, str(e))
        return {"CANCELLED"}
    except importer.NeedsAnswer as e:
        jobs.ask_frame_rate(manifest_path, str(e), **options)
        return {"CANCELLED"}
    except importer.ImportFailed as e:
        op.report({"ERROR"}, str(e))
        return {"CANCELLED"}
    _report_result(op, result)
    return {"FINISHED"}


class IMPORT_SCENE_OT_deadlock_tools_package(Operator, ImportHelper):
    """Import a hero package written by the Deadlock Tools app (its manifest.json)"""
    bl_idname = "import_scene.deadlock_tools_package"
    bl_label = f"Import {branding.PRODUCT_NAME} package"
    bl_options = {"REGISTER", "UNDO"}

    filename_ext = ".json"
    filter_glob: StringProperty(default="manifest.json", options={"HIDDEN"})
    frame_rate: EnumProperty(name="Frame rate", items=FRAME_RATE_ITEMS, default="ASK")
    bones: EnumProperty(name="Bone direction", items=BONE_ITEMS, default="GAME")
    at_cursor: BoolProperty(name="At the 3D cursor", description="Stand the hero on the 3D cursor instead of the origin")
    fit_timeline: BoolProperty(name="Fit the timeline", default=True,
                               description="Playing a clip sets the scene's start and end frame to it")

    def execute(self, context):
        return _import(self, context, self.filepath, self.frame_rate.lower(), bones=self.bones.lower(),
                       at_cursor=self.at_cursor, fit_timeline=self.fit_timeline)

    def draw(self, context):
        self.layout.prop(self, "frame_rate")
        self.layout.prop(self, "bones")
        self.layout.prop(self, "at_cursor")
        self.layout.prop(self, "fit_timeline")
        self.layout.label(text=branding.DISCLAIMER)


class DEADLOCK_TOOLS_OT_answer_frame_rate(Operator):
    """Import the waiting package at the frame rate you choose"""
    bl_idname = "deadlock_tools.answer_frame_rate"
    bl_label = "Frame rate"
    bl_options = {"REGISTER", "UNDO"}

    choice: EnumProperty(name="Frame rate", items=FRAME_RATE_ITEMS[1:], default="KEEP")

    @classmethod
    def poll(cls, context):
        return bool(context.scene.deadlock_tools.pending_manifest)

    def invoke(self, context, event):
        return context.window_manager.invoke_props_dialog(self, width=440, title="Different frame rate",
                                                          confirm_text="Import")

    def draw(self, context):
        from .ui import wrapped
        wrapped(self.layout.column(), context.scene.deadlock_tools.pending_message, width=70)
        self.layout.prop(self, "choice", expand=True)

    def execute(self, context):
        pending = context.scene.deadlock_tools
        path = pending.pending_manifest
        pending.pending_manifest = pending.pending_message = ""
        return _import(self, context, path, self.choice.lower(), bones=pending.pending_bones or "game",
                       at_cursor=pending.pending_at_cursor, fit_timeline=pending.pending_fit_timeline)


class DEADLOCK_TOOLS_OT_dismiss_question(Operator):
    """Do not import the waiting package"""
    bl_idname = "deadlock_tools.dismiss_question"
    bl_label = "Do not import"
    bl_options = {"INTERNAL"}

    def execute(self, context):
        pending = context.scene.deadlock_tools
        pending.pending_manifest = pending.pending_message = ""
        return {"FINISHED"}


class DEADLOCK_TOOLS_OT_play_clip(Operator):
    """Play the selected clip on the hero"""
    bl_idname = "deadlock_tools.play_clip"
    bl_label = "Play"
    bl_options = {"REGISTER", "UNDO"}

    index: IntProperty(default=-1, options={"SKIP_SAVE"})

    @classmethod
    def poll(cls, context):
        rig = active_hero(context)
        return rig is not None and len(rig.deadlock_tools.clips) > 0

    def execute(self, context):
        rig = active_hero(context)
        hero = rig.deadlock_tools
        index = self.index if self.index >= 0 else hero.clip_index
        if index >= len(hero.clips):
            return {"CANCELLED"}
        item = hero.clips[index]
        if not importer.play(context.scene, rig, item):
            self.report({"ERROR"}, f"The action for {item.name} is gone from the file.")
            return {"CANCELLED"}
        screen = context.screen
        if screen is not None and not screen.is_animation_playing:
            bpy.ops.screen.animation_play()
        return {"FINISHED"}


class DEADLOCK_TOOLS_OT_stop_clip(Operator):
    """Stop playback and stay on the current frame"""
    bl_idname = "deadlock_tools.stop_clip"
    bl_label = "Stop"

    @classmethod
    def poll(cls, context):
        return context.screen is not None and context.screen.is_animation_playing

    def execute(self, context):
        bpy.ops.screen.animation_cancel(restore_frame=False)
        return {"FINISHED"}


class DEADLOCK_TOOLS_OT_rest_pose(Operator):
    """Stop playback and show the hero in its bind pose, the A pose (hides the weapon and held items if the export asked for it)"""
    bl_idname = "deadlock_tools.rest_pose"
    bl_label = "A pose"
    bl_options = {"REGISTER", "UNDO"}

    @classmethod
    def poll(cls, context):
        return active_hero(context) is not None

    def execute(self, context):
        screen = context.screen
        if screen is not None and screen.is_animation_playing:
            bpy.ops.screen.animation_cancel(restore_frame=False)
        importer.show_rest_pose(active_hero(context))
        return {"FINISHED"}


class DEADLOCK_TOOLS_OT_listener(Operator):
    """Start or stop listening for packages sent by the app"""
    bl_idname = "deadlock_tools.listener"
    bl_label = "Listener"

    action: EnumProperty(items=(("START", "Start", ""), ("STOP", "Stop", "")))

    def execute(self, context):
        if self.action == "START":
            try:
                running = jobs.start_listener()
            except OSError as e:
                self.report({"ERROR"}, f"Could not start listening: {e}")
                return {"CANCELLED"}
            self.report({"INFO"}, f"Listening on 127.0.0.1:{running.port}")
        else:
            jobs.stop_listener()
            self.report({"INFO"}, "Stopped listening.")
        return {"FINISHED"}


def menu_import(self, context):
    self.layout.operator(IMPORT_SCENE_OT_deadlock_tools_package.bl_idname,
                         text=f"{branding.PRODUCT_NAME} package (manifest.json)")


CLASSES = (
    IMPORT_SCENE_OT_deadlock_tools_package,
    DEADLOCK_TOOLS_OT_answer_frame_rate,
    DEADLOCK_TOOLS_OT_dismiss_question,
    DEADLOCK_TOOLS_OT_play_clip,
    DEADLOCK_TOOLS_OT_stop_clip,
    DEADLOCK_TOOLS_OT_rest_pose,
    DEADLOCK_TOOLS_OT_listener,
)


def register():
    for cls in CLASSES:
        bpy.utils.register_class(cls)
    bpy.types.TOPBAR_MT_file_import.append(menu_import)


def unregister():
    bpy.types.TOPBAR_MT_file_import.remove(menu_import)
    for cls in reversed(CLASSES):
        bpy.utils.unregister_class(cls)
