# SPDX-License-Identifier: GPL-3.0-or-later
"""Deadlock Tools for Blender: imports hero packages written by the Deadlock Tools app.

Unofficial, not affiliated with Valve. File > Import works without the app; the listener lets the app send packages
to this Blender (see listener.py).
"""

import atexit

import bpy
from bpy.props import BoolProperty
from bpy.types import AddonPreferences

from . import branding, jobs, operators, properties, ui


class DEADLOCK_TOOLS_AP_preferences(AddonPreferences):
    bl_idname = __package__

    start_listener: BoolProperty(
        name="Listen for the app when Blender starts", default=True,
        description="Accept packages sent by the app on 127.0.0.1. The port and token go to the connection file")

    def draw(self, context):
        self.layout.prop(self, "start_listener")
        self.layout.label(text=f"Connection file: {branding.connection_path()}")
        self.layout.label(text=branding.DISCLAIMER)


def _stop_at_exit():
    running = jobs.listener()
    if running is not None:
        running.stop()  # removes the connection file, so the app does not try a closed Blender


def register():
    properties.register()
    operators.register()
    ui.register()
    bpy.utils.register_class(DEADLOCK_TOOLS_AP_preferences)
    atexit.register(_stop_at_exit)
    prefs = bpy.context.preferences.addons.get(__package__)
    wanted = prefs is None or prefs.preferences is None or prefs.preferences.start_listener
    # Never in background runs (tests, doctor): they must not take over the app's connection file.
    if wanted and not bpy.app.background:
        try:
            jobs.start_listener()
        except OSError as e:
            print(f"{branding.PRODUCT_NAME}: could not start the listener: {e}")


def unregister():
    jobs.stop_listener()
    atexit.unregister(_stop_at_exit)
    bpy.utils.unregister_class(DEADLOCK_TOOLS_AP_preferences)
    ui.unregister()
    operators.unregister()
    properties.unregister()
