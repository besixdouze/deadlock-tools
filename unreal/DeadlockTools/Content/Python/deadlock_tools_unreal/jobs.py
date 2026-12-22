# SPDX-License-Identifier: MIT
"""Game-thread side of the listener: once a frame the editor takes one queued request and imports it."""

import os
import traceback

import unreal

from . import branding, importer
from .listener import Listener

_listener = None
_tick = None
_shutdown = None


def listener():
    return _listener


def is_commandlet():
    """True in a commandlet (cook, build, tests): the editor has no window and nobody is sending packages."""
    return "-run=" in unreal.SystemLibrary.get_command_line().lower()


def editor_info():
    """Plain values for the listener's thread, read here on the game thread."""
    project_file = unreal.Paths.convert_relative_path_to_full(unreal.Paths.get_project_file_path())
    return {
        "plugin_version": branding.plugin_version(),
        "engine_version": unreal.SystemLibrary.get_engine_version().split("-", 1)[0],
        "project": os.path.splitext(os.path.basename(project_file))[0],
        "project_file": os.path.normpath(project_file),
    }


def start_listener(connection_path=None, tick=True):
    """Start listening. tick=False leaves the queue to the caller (tests call process_one themselves)."""
    global _listener, _tick, _shutdown
    if _listener is not None and _listener.running:
        return _listener
    _listener = Listener(connection_path or branding.connection_path(), editor_info())
    _listener.start()
    if tick and _tick is None:
        _tick = unreal.register_slate_post_tick_callback(_drain)
    if _shutdown is None:
        _shutdown = unreal.register_python_shutdown_callback(stop_listener)
    return _listener


def stop_listener():
    global _listener, _tick
    if _tick is not None:
        unreal.unregister_slate_post_tick_callback(_tick)
        _tick = None
    if _listener is not None:
        _listener.stop()
    _listener = None


def _drain(_seconds):
    if _listener is not None:
        process_one(_listener, show=True)


def process_one(source, show=False):
    """Run the next queued job, if any. Returns the job or None. show: point the Content Browser at the result."""
    if source.busy:
        return None  # an import shows a progress window, and that window ticks the editor again
    job = source.take()
    if job is None:
        return None
    source.busy = True
    try:
        result = importer.import_package(job.package, **job.options)
        job.finish(result)
        if show:
            importer.show_in_content_browser(result)
    except importer.ImportFailed as e:
        job.finish({"status": "failed", "error": str(e)})
    except Exception as e:  # one bad package must never stop the listener
        unreal.log_error("Deadlock Tools: the import failed.\n" + traceback.format_exc())
        job.finish({"status": "failed", "error": f"{type(e).__name__}: {e}"})
    finally:
        source.busy = False
    return job
