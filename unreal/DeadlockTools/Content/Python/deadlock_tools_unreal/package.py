# SPDX-License-Identifier: MIT
"""Reads and checks manifest.json, the contract between the app and this plugin (schemas/manifest.schema.json).

Pure Python, no unreal module: the listener thread uses it to check a request before anything reaches the engine.
Unknown keys are ignored so a newer app can add optional fields within schema 1; a missing or wrong field is an
error that names it.

Below this header the file is the same as the Blender add-on's package.py, by the same authors, who publish it here
under the MIT licence. A test in the app's repository keeps the two in step.
"""

import json
import os
from dataclasses import dataclass, field

# The word for this program in messages; the only line that differs from the other reader (see the header).
PROGRAM = "plugin"

SUPPORTED_SCHEMA = 1
MANIFEST_NAME = "manifest.json"
MAX_MANIFEST_BYTES = 8 * 1024 * 1024
# The glTF importer cuts animation names at 63 bytes (io_scene_gltf2 find_unused_name); the app never writes longer.
MAX_GLTF_NAME_BYTES = 63
# Blender keeps 255 bytes of an ID name.
MAX_ID_NAME_BYTES = 255
MAX_ITEMS = 20000
CONFIDENCES = ("not_found", "medium", "high", "override")
START_POSES = ("rest", "clip")
# A prop is one model, with or without a skeleton; a map is many meshes without one.
KINDS = ("hero", "prop", "map")
REST_POSE_WEAPON = ("hidden", "shown")


class ManifestError(ValueError):
    """The manifest cannot be imported. The message says what is wrong, in plain words."""


@dataclass(frozen=True)
class Clip:
    gltf_name: str
    action_name: str
    path: str
    fps: float
    frames: int
    duration: float
    additive: bool
    group: str


@dataclass(frozen=True)
class WeaponPart:
    mesh: str
    material: str | None  # None: the whole mesh


@dataclass(frozen=True)
class Weapon:
    meshes: list
    parts: list
    bones: list
    confidence: str
    explanation: str
    related_models: list


@dataclass(frozen=True)
class Mesh:
    gltf_name: str
    source_name: str
    visible_by_default: bool
    is_weapon: bool


@dataclass(frozen=True)
class Package:
    manifest_path: str
    folder: str
    schema: int
    app_version: str
    game_build: int
    tested_build: int | None
    parser: str | None
    hero_id: str
    hero_name: str
    hero_model: str
    gltf_path: str
    start_clip: str | None
    clips: list = field(default_factory=list)
    # What to show after import: "rest" (the A pose) or "clip" (the start clip); and the weapon and held items in the rest pose.
    start_pose: str = "clip"
    rest_pose_weapon: str = "shown"
    weapon: Weapon | None = None
    # WeaponParts the hero carries besides the weapon and the game leaves at the feet in the rest pose.
    held_items: list = field(default_factory=list)
    meshes: list = field(default_factory=list)
    materials: list = field(default_factory=list)
    warnings: list = field(default_factory=list)
    # What the package holds; the hero_ fields describe it whichever it is.
    kind: str = "hero"

    def clip(self, gltf_name):
        return next((c for c in self.clips if c.gltf_name == gltf_name), None)

    @property
    def fps(self):
        """The clips' frame rate: the start clip's, or the first clip's. None without clips."""
        start = self.clip(self.start_clip) if self.start_clip else None
        if start is not None:
            return start.fps
        return self.clips[0].fps if self.clips else None


def load(manifest_path):
    """Read and check a manifest. Raises ManifestError with every problem found."""
    if not isinstance(manifest_path, str) or not manifest_path:
        raise ManifestError("No manifest path given.")
    if not os.path.isabs(manifest_path):
        raise ManifestError(f"The manifest path must be absolute: {manifest_path}")
    if os.path.basename(manifest_path).lower() != MANIFEST_NAME:
        raise ManifestError(f"Only a {MANIFEST_NAME} can be imported, not {os.path.basename(manifest_path)}.")
    if not os.path.isfile(manifest_path):
        raise ManifestError(f"No such file: {manifest_path}")
    size = os.path.getsize(manifest_path)
    if size > MAX_MANIFEST_BYTES:
        raise ManifestError(f"{manifest_path} is {size} bytes; a manifest is at most {MAX_MANIFEST_BYTES}.")
    try:
        with open(manifest_path, encoding="utf-8") as f:
            data = json.load(f)
    except (OSError, UnicodeDecodeError, json.JSONDecodeError) as e:
        raise ManifestError(f"{manifest_path} is not readable JSON: {e}") from None
    return parse(data, manifest_path)


def parse(data, manifest_path):
    problems = []
    check = _Checker(problems)

    if not isinstance(data, dict):
        raise ManifestError("manifest.json must hold a JSON object.")
    schema = data.get("schema")
    if schema != SUPPORTED_SCHEMA:
        hint = f"update the {PROGRAM}" if isinstance(schema, int) and schema > SUPPORTED_SCHEMA else "export the hero again"
        raise ManifestError(f"manifest.json has schema {schema!r}; this {PROGRAM} reads schema {SUPPORTED_SCHEMA}, so {hint}.")

    folder = os.path.dirname(os.path.abspath(manifest_path))
    app_version = check.string(data, "app_version")
    game_build = check.integer(data, "game_build")
    tested_build = check.integer(data, "tested_build", optional=True)
    parser = check.string(data, "parser", optional=True, allow_empty=True)

    # Optional: packages from before this field hold a hero.
    kind = check.string(data, "kind", optional=True) or "hero"
    if kind not in KINDS:
        problems.append(f"kind {kind!r} is not one of {', '.join(KINDS)}; a newer {PROGRAM} may read it.")

    hero = check.obj(data, "hero")
    hero_id = check.string(hero, "id", where="hero")
    hero_name = check.string(hero, "name", where="hero", max_bytes=MAX_ID_NAME_BYTES)
    hero_model = check.string(hero, "model", where="hero", allow_empty=True)

    gltf = check.string(data, "gltf")
    gltf_path = None
    if gltf:
        gltf_path = _inside(folder, gltf, problems)

    clips = []
    names = set()
    for i, item in enumerate(check.array(data, "clips")):
        where = f"clips[{i}]"
        if not isinstance(item, dict):
            problems.append(f"{where} must be an object.")
            continue
        clip = Clip(
            gltf_name=check.string(item, "gltf_name", where=where, max_bytes=MAX_GLTF_NAME_BYTES),
            action_name=check.string(item, "action_name", where=where, max_bytes=MAX_ID_NAME_BYTES),
            path=check.string(item, "path", where=where),
            fps=check.number(item, "fps", where=where, positive=True),
            frames=check.integer(item, "frames", where=where, minimum=1),
            duration=check.number(item, "duration", where=where),
            additive=check.boolean(item, "additive", where=where),
            group=check.string(item, "group", where=where, allow_empty=True),
        )
        if clip.gltf_name in names:
            problems.append(f"{where}: gltf_name {clip.gltf_name!r} appears twice.")
        names.add(clip.gltf_name)
        clips.append(clip)

    start_clip = check.string(data, "start_clip", optional=True)
    if start_clip is not None and start_clip not in names:
        problems.append(f"start_clip {start_clip!r} is not one of the clips.")
    # Optional: packages from before these fields played the start clip with the weapon shown.
    start_pose = check.string(data, "start_pose", optional=True) or "clip"
    if start_pose not in START_POSES:
        problems.append(f"start_pose {start_pose!r} is not one of {', '.join(START_POSES)}.")
    rest_pose_weapon = check.string(data, "rest_pose_weapon", optional=True) or "shown"
    if rest_pose_weapon not in REST_POSE_WEAPON:
        problems.append(f"rest_pose_weapon {rest_pose_weapon!r} is not one of {', '.join(REST_POSE_WEAPON)}.")

    w = check.obj(data, "weapon")
    confidence = check.string(w, "confidence", where="weapon")
    if confidence is not None and confidence not in CONFIDENCES:
        problems.append(f"weapon.confidence {confidence!r} is not one of {', '.join(CONFIDENCES)}.")
    weapon = Weapon(
        meshes=check.strings(w, "meshes", where="weapon"),
        parts=_parts(check, check.array(w, "parts", where="weapon"), "weapon.parts"),
        bones=check.strings(w, "bones", where="weapon"),
        confidence=confidence,
        explanation=check.string(w, "explanation", where="weapon", allow_empty=True),
        related_models=check.strings(w, "related_models", where="weapon"),
    )
    # Optional: packages from before this field list none.
    held_items = _parts(check, check.array(data, "held_items") if "held_items" in data else [], "held_items")

    meshes = []
    for i, item in enumerate(check.array(data, "meshes")):
        where = f"meshes[{i}]"
        if not isinstance(item, dict):
            problems.append(f"{where} must be an object.")
            continue
        meshes.append(Mesh(check.string(item, "gltf_name", where=where),
                           check.string(item, "source_name", where=where, allow_empty=True),
                           check.boolean(item, "visible_by_default", where=where),
                           check.boolean(item, "is_weapon", where=where)))

    materials = [m for m in check.array(data, "materials") if isinstance(m, dict)]
    warnings = check.strings(data, "warnings")

    if problems:
        raise ManifestError("manifest.json is not valid: " + " ".join(problems))
    return Package(manifest_path=os.path.abspath(manifest_path), folder=folder, schema=schema,
                   app_version=app_version, game_build=game_build, tested_build=tested_build, parser=parser,
                   hero_id=hero_id, hero_name=hero_name, hero_model=hero_model, gltf_path=gltf_path,
                   start_clip=start_clip, clips=clips, weapon=weapon, held_items=held_items, meshes=meshes,
                   materials=materials, warnings=warnings, start_pose=start_pose, rest_pose_weapon=rest_pose_weapon, kind=kind)


def _parts(check, items, name):
    """Pieces of the weapon or other held items: a whole mesh, or the faces of one material inside it."""
    parts = []
    for i, item in enumerate(items):
        where = f"{name}[{i}]"
        if not isinstance(item, dict):
            check.problems.append(f"{where} must be an object.")
            continue
        parts.append(WeaponPart(check.string(item, "mesh", where=where),
                                check.string(item, "material", where=where, optional=True)))
    return parts


def _inside(folder, relative, problems):
    """The glTF must be a file inside the package folder: no absolute path, no "..", no other drive."""
    if os.path.isabs(relative) or os.path.splitdrive(relative)[0] or relative.startswith(("/", "\\")):
        problems.append(f"gltf {relative!r} must be relative to the manifest.")
        return None
    parts = relative.replace("\\", "/").split("/")
    if ".." in parts:
        problems.append(f"gltf {relative!r} must not leave the package folder.")
        return None
    if not relative.lower().endswith((".gltf", ".glb")):
        problems.append(f"gltf {relative!r} is not a .gltf or .glb file.")
        return None
    path = os.path.normpath(os.path.join(folder, relative))
    real_folder, real_path = os.path.realpath(folder), os.path.realpath(path)
    if os.path.commonpath([real_folder, real_path]) != real_folder:
        problems.append(f"gltf {relative!r} must not leave the package folder.")
        return None
    if not os.path.isfile(path):
        problems.append(f"gltf file {relative!r} is missing from the package.")
        return None
    return path


class _Checker:
    """Reads one field and records a problem instead of raising, so one error message lists them all."""

    def __init__(self, problems):
        self.problems = problems

    def _get(self, obj, key, where, optional):
        name = f"{where}.{key}" if where else key
        if not isinstance(obj, dict):
            return name, None, False
        if key not in obj or obj[key] is None:
            if not optional:
                self.problems.append(f"{name} is missing.")
            return name, None, False
        return name, obj[key], True

    def string(self, obj, key, where="", optional=False, allow_empty=False, max_bytes=None):
        name, value, present = self._get(obj, key, where, optional)
        if not present:
            return None
        if not isinstance(value, str):
            self.problems.append(f"{name} must be text.")
            return None
        if not value and not allow_empty:
            self.problems.append(f"{name} is empty.")
            return None
        if max_bytes is not None and len(value.encode("utf-8")) > max_bytes:
            self.problems.append(f"{name} is longer than {max_bytes} bytes: {value!r}.")
            return None
        if any(ord(ch) < 32 for ch in value):
            self.problems.append(f"{name} contains control characters.")
            return None
        return value

    def integer(self, obj, key, where="", optional=False, minimum=None):
        name, value, present = self._get(obj, key, where, optional)
        if not present:
            return None
        if not isinstance(value, int) or isinstance(value, bool):
            self.problems.append(f"{name} must be a whole number.")
            return None
        if minimum is not None and value < minimum:
            self.problems.append(f"{name} must be at least {minimum}.")
            return None
        return value

    def number(self, obj, key, where="", positive=False):
        name, value, present = self._get(obj, key, where, False)
        if not present:
            return None
        if not isinstance(value, (int, float)) or isinstance(value, bool) or value != value:
            self.problems.append(f"{name} must be a number.")
            return None
        if positive and value <= 0:
            self.problems.append(f"{name} must be above zero.")
            return None
        return float(value)

    def boolean(self, obj, key, where=""):
        name, value, present = self._get(obj, key, where, False)
        if not present:
            return None
        if not isinstance(value, bool):
            self.problems.append(f"{name} must be true or false.")
            return None
        return value

    def obj(self, obj, key, where=""):
        name, value, present = self._get(obj, key, where, False)
        if not present:
            return {}
        if not isinstance(value, dict):
            self.problems.append(f"{name} must be an object.")
            return {}
        return value

    def array(self, obj, key, where=""):
        name, value, present = self._get(obj, key, where, False)
        if not present:
            return []
        if not isinstance(value, list):
            self.problems.append(f"{name} must be a list.")
            return []
        if len(value) > MAX_ITEMS:
            self.problems.append(f"{name} has {len(value)} items; at most {MAX_ITEMS} are read.")
            return []
        return value

    def strings(self, obj, key, where=""):
        name = f"{where}.{key}" if where else key
        values = self.array(obj, key, where)
        if any(not isinstance(v, str) for v in values):
            self.problems.append(f"{name} must be a list of text.")
            return []
        return list(values)
