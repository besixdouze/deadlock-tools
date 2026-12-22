# SPDX-License-Identifier: MIT
"""A manifest the pure tests can load: the fields the app writes, and an empty file where the glTF would be."""

import json
import os

CLIPS = ("models/testy/clips/weapon_stand_idle", "models/testy/clips/run", "models/testy/clips/Run")


def manifest():
    return {
        "schema": 1, "app_version": "0.1.0", "game_build": 1, "tested_build": 1, "parser": "test",
        "hero": {"id": "hero_testy", "name": "Mo & Krill", "model": "models/testy/testy.vmdl"},
        "gltf": "testy.gltf", "start_clip": CLIPS[0],
        "clips": [{"gltf_name": name, "action_name": "Mo & Krill | " + name.rsplit("/", 1)[-1],
                   "path": name + ".vnmclip", "fps": 30.000002, "frames": 31, "duration": 1.0, "additive": False,
                   "group": "Idle"} for name in CLIPS],
        "weapon": {"meshes": [], "parts": [], "bones": [], "confidence": "not_found", "explanation": "", "related_models": []},
        "meshes": [{"gltf_name": "testy.body", "source_name": "body", "visible_by_default": True, "is_weapon": False}],
        "materials": [], "warnings": [],
    }


def write(folder, data=None):
    os.makedirs(folder, exist_ok=True)
    with open(os.path.join(folder, "testy.gltf"), "w", encoding="utf-8") as f:
        f.write("{}")
    path = os.path.join(folder, "manifest.json")
    with open(path, "w", encoding="utf-8") as f:
        json.dump(data or manifest(), f)
    return path
