# SPDX-License-Identifier: GPL-3.0-or-later
"""Main-thread side of the listener: a bpy.app.timers callback takes queued requests and imports them."""

import contextlib
import traceback

import bpy

from . import branding, importer
from .listener import Listener

POLL_SECONDS = 0.2

_listener = None


def listener():
    return _listener


def start_listener(connection_path=None):
    global _listener
    if _listener is not None and _listener.running:
        return _listener
    _listener = Listener(connection_path or branding.connection_path(), {
        "addon_version": branding.addon_version(),
        "blender_version": bpy.app.version_string,
    })
    _listener.start()
    if not bpy.app.timers.is_registered(_drain):
        bpy.app.timers.register(_drain, first_interval=POLL_SECONDS, persistent=True)
    return _listener


def stop_listener():
    global _listener
    if _listener is not None:
        _listener.stop()
    _listener = None
    if bpy.app.timers.is_registered(_drain):
        bpy.app.timers.unregister(_drain)


def _drain():
    if _listener is not None:
        process_one(_listener)
    return POLL_SECONDS


def _window_override():
    """Timers run without a window in the context; operators such as the glTF importer want one."""
    wm = bpy.context.window_manager
    if bpy.context.window is not None or wm is None or not wm.windows:
        return contextlib.nullcontext()
    window = wm.windows[0]
    return bpy.context.temp_override(window=window, screen=window.screen)


def process_one(source):
    """Run the next queued job, if any. Returns the job or None."""
    job = source.take()
    if job is None:
        return None
    try:
        with _window_override():
            result = importer.import_package(job.package, bpy.context, job.frame_rate, **job.options)
        job.finish(result)
    except importer.NeedsAnswer as e:
        ask_frame_rate(job.package.manifest_path, str(e), **job.options)
        job.finish({"status": "needs_answer", "error": str(e), "scene_fps": e.scene_fps, "clip_fps": e.clip_fps})
    except importer.ImportFailed as e:
        job.finish({"status": "failed", "error": str(e)})
    except Exception as e:  # one bad package must never stop the listener
        traceback.print_exc()
        job.finish({"status": "failed", "error": f"{type(e).__name__}: {e}"})
    return job


def ask_frame_rate(manifest_path, message, bones="game", at_cursor=False, fit_timeline=True):
    """Keep the question in the panel and, with a window open, ask in a dialog straight away. The other choices wait
    with it, so the answer imports the package as it was asked for."""
    pending = bpy.context.scene.deadlock_tools
    pending.pending_manifest = manifest_path
    pending.pending_message = message
    pending.pending_bones = bones
    pending.pending_at_cursor = at_cursor
    pending.pending_fit_timeline = fit_timeline
    if bpy.app.background:
        return
    try:
        with _window_override():
            bpy.ops.deadlock_tools.answer_frame_rate("INVOKE_DEFAULT")
    except RuntimeError:
        traceback.print_exc()  # the panel still shows the question
