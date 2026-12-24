# SPDX-License-Identifier: MIT
"""The names a package's assets get in Unreal. Pure Python.

Unreal names an imported animation after its glTF name, which is the clip's whole path in the game
(models_heroes_staging_haze_clips_weapon_stand_idle). The plan here gives each asset a short name that says what it
is: SK_Haze, SKEL_Haze, A_Haze_weapon_stand_idle. The same package always gets the same names, so sending a hero
again updates the assets that are there instead of adding a second set. A crate or a chair has no skeleton in the game
and becomes a static mesh, SM_Item_Crate.
"""

import json
import re
from dataclasses import dataclass, field

# Room for the folders in front of it: Unreal stops at about 260 characters for the whole file path.
MAX_NAME_LENGTH = 96
ANIMATION_FOLDER = "Animations"


@dataclass(frozen=True)
class Plan:
    hero: str                    # the folder under the destination
    mesh: str
    skeleton: str
    animations: dict = field(default_factory=dict)   # the clip's gltf_name -> asset name

    def animation(self, gltf_name):
        """The asset name for a glTF animation. Unreal may hand the name back with its separators replaced."""
        name = self.animations.get(gltf_name)
        if name is None:
            wanted = asset_name(gltf_name)
            name = next((v for k, v in self.animations.items() if asset_name(k) == wanted), None)
        return name


def asset_name(text, fallback="Asset"):
    """Letters, digits and underscores only: everything Unreal accepts in an asset name on every platform."""
    name = re.sub(r"[^A-Za-z0-9]+", "_", text or "").strip("_")
    return name or fallback


def has_skeleton(pkg):
    """Whether the package's glTF binds its meshes to a skeleton. Only a prop may come without one."""
    if pkg.kind == "hero":
        return True
    with open(pkg.gltf_path, encoding="utf-8") as f:
        return bool(json.load(f).get("skins"))


def plan(pkg, skeleton=True):
    hero = asset_name(pkg.hero_name, fallback=asset_name(pkg.hero_id, fallback="Hero"))[:48]
    taken = set()

    def unique(name):
        # Unreal compares names without regard to case.
        name = name[:MAX_NAME_LENGTH]
        candidate, n = name, 2
        while candidate.lower() in taken:
            suffix = f"_{n}"
            candidate = name[:MAX_NAME_LENGTH - len(suffix)] + suffix
            n += 1
        taken.add(candidate.lower())
        return candidate

    mesh = unique(f"SK_{hero}" if skeleton else f"SM_{hero}")
    skeleton_name = unique(f"SKEL_{hero}")
    animations = {}
    for clip in pkg.clips:
        # action_name is "<Hero> | <clip>", the readable name the app already made unique for Blender.
        readable = clip.action_name.split(" | ", 1)[-1]
        animations[clip.gltf_name] = unique(f"A_{hero}_{asset_name(readable, fallback='clip')}")
    return Plan(hero=hero, mesh=mesh, skeleton=skeleton_name, animations=animations)


def sample_rate(pkg):
    """The one whole frame rate a hero's clips are sampled at, or None without animated clips.

    Unreal imports every clip of a file at one rate, and heroes mix rates (Mo & Krill: 51 clips at 24, 50 at 30).
    A clip at exactly the rate keeps its keys; a slower clip keeps its motion, with keys between its own; a faster
    clip loses keys. So each candidate rate scores one for every clip at it and half for every slower clip, and the
    best score wins, the higher rate on a tie. Clip rates are frames over a rounded duration (30.0005), so rates
    within 0.05 of a whole number count as that number."""
    counts = {}
    for clip in pkg.clips:
        whole = round(clip.fps)
        if clip.frames > 1 and whole >= 1 and abs(clip.fps - whole) <= 0.05:
            counts[whole] = counts.get(whole, 0) + 1
    if not counts:
        return None

    def kept(rate):
        return counts[rate] + 0.5 * sum(count for other, count in counts.items() if other < rate)

    return max(counts, key=lambda rate: (kept(rate), rate))


def clean_destination(path, default="/Game/DeadlockTools"):
    """A content folder under /Game. Raises ValueError with a plain reason."""
    if path is None or path == "":
        return default
    if not isinstance(path, str):
        raise ValueError("destination must be text, such as /Game/DeadlockTools.")
    parts = [p for p in path.replace("\\", "/").split("/") if p]
    if not parts or parts[0] != "Game":
        raise ValueError(f"destination must be a folder under /Game, not {path!r}.")
    if any(part != asset_name(part, fallback="") for part in parts):
        raise ValueError(f"destination {path!r} may only use letters, digits and underscores in its folder names.")
    if len("/".join(parts)) > 120:
        raise ValueError("destination is too long; 120 characters at most.")
    return "/" + "/".join(parts)
