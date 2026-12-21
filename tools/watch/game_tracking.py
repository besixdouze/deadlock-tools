#!/usr/bin/env python3
"""Watches the public game-tracking repository for a new Deadlock build and opens an issue with what changed.

The tracking repository publishes the game's text files (steam.inf, heroes.vdata, the VPK file list) after every
update. This script reads them over https at run time and copies nothing into this repository. The issue lists
record names, paths, CRCs and counts only, like baselines/last-good.json.

Standard library only. Run by .github/workflows/watch-game.yml; locally:
    python tools/watch/game_tracking.py --dry-run
"""

from __future__ import annotations

import argparse
import difflib
import json
import os
import re
import sys
import urllib.error
import urllib.request
from dataclasses import dataclass, field
from pathlib import Path

TRACKING = "SteamTracking/GameTracking-Deadlock"
STEAM_INF = "game/citadel/steam.inf"
HEROES = "game/citadel/pak01_dir/scripts/heroes.vdata"
FILE_LIST = "game/citadel/pak01_dir.txt"

# The hero record keys the app reads (Source2/Heroes/HeroRecordReader.cs); their old and new values are listed.
HERO_KEYS = (
    "m_strModelName",
    "m_bDisabled",
    "m_bInDevelopment",
    "m_eHeroDevelopmentState",
    "m_strLogoImageEnglish",
    "m_strIconHeroCard",
)

TITLE_PREFIX = "Deadlock build "
LIST_LIMIT = 60
REPO_ROOT = Path(__file__).resolve().parents[2]


# ---- pure parts (tested in test_game_tracking.py) ----

def client_version(steam_inf: str) -> int:
    """The build number: ClientVersion in steam.inf."""
    match = re.search(r"^ClientVersion=(\d+)\s*$", steam_inf, re.MULTILINE)
    if not match:
        raise ValueError("steam.inf has no ClientVersion")
    return int(match.group(1))


def hero_records(vdata: str) -> dict[str, list[str]]:
    """Top-level hero_* records of heroes.vdata (KV3 text), each as its lines."""
    records: dict[str, list[str]] = {}
    name: str | None = None
    lines: list[str] = []
    for line in vdata.splitlines():
        if name is None:
            match = re.match(r"^\t(\w+)\s*=\s*$", line)
            if match:
                name, lines = match.group(1), []
            continue
        if line == "\t}":
            if name.startswith("hero_"):
                records[name] = lines
            name = None
            continue
        lines.append(line)
    return records


def record_fields(lines: list[str]) -> dict[str, str]:
    """The record's own one-line keys (two tabs in), e.g. m_strModelName."""
    fields = {}
    for line in lines:
        match = re.match(r"^\t\t(m_\w+) = (.*)$", line)
        if match:
            fields[match.group(1)] = match.group(2).strip()
    return fields


def file_entries(file_list: str) -> dict[str, str]:
    """pak01_dir.txt lines ("path CRC:00xxxxxxxx size:N") as path -> CRC."""
    entries = {}
    for line in file_list.splitlines():
        parts = line.rsplit(" ", 2)
        if len(parts) == 3 and parts[1].startswith("CRC:"):
            entries[parts[0]] = parts[1][4:]
    return entries


def is_hero_model(path: str) -> bool:
    return path.startswith("models/heroes") and path.endswith(".vmdl_c")


def is_skeleton(path: str) -> bool:
    return path.endswith(".vnmskel_c")


def is_clip(path: str) -> bool:
    return path.endswith(".vnmclip_c")


@dataclass
class FileChanges:
    added: list[str] = field(default_factory=list)
    removed: list[str] = field(default_factory=list)
    changed: list[str] = field(default_factory=list)

    def empty(self) -> bool:
        return not (self.added or self.removed or self.changed)


def compare_files(old: dict[str, str], new: dict[str, str], keep) -> FileChanges:
    old_paths = {p for p in old if keep(p)}
    new_paths = {p for p in new if keep(p)}
    return FileChanges(
        added=sorted(new_paths - old_paths),
        removed=sorted(old_paths - new_paths),
        changed=sorted(p for p in old_paths & new_paths if old[p] != new[p]))


@dataclass
class HeroChanges:
    added: list[str] = field(default_factory=list)
    removed: list[str] = field(default_factory=list)
    # hero -> (lines like "m_strModelName: a -> b", count of other changed lines)
    changed: dict[str, tuple[list[str], int]] = field(default_factory=dict)


def compare_heroes(old_vdata: str, new_vdata: str) -> HeroChanges:
    old, new = hero_records(old_vdata), hero_records(new_vdata)
    changes = HeroChanges(added=sorted(new.keys() - old.keys()), removed=sorted(old.keys() - new.keys()))
    for hero in sorted(old.keys() & new.keys()):
        if old[hero] == new[hero]:
            continue
        old_fields, new_fields = record_fields(old[hero]), record_fields(new[hero])
        keys = [f"{key}: {old_fields.get(key, '(none)')} -> {new_fields.get(key, '(none)')}"
                for key in HERO_KEYS if old_fields.get(key) != new_fields.get(key)]
        diff = sum(1 for line in difflib.ndiff(old[hero], new[hero]) if line[:2] in ("+ ", "- "))
        changes.changed[hero] = (keys, max(0, diff - 2 * len(keys)))
    return changes


def _bullets(items: list[str], limit: int = LIST_LIMIT) -> list[str]:
    lines = [f"- `{item}`" for item in items[:limit]]
    if len(items) > limit:
        lines.append(f"- and {len(items) - limit} more")
    return lines


def report(old_build: int, new_build: int, tested_build: int, compare_url: str,
           heroes: HeroChanges, models: FileChanges, skeletons: FileChanges, clips: FileChanges) -> str:
    out = [
        f"Deadlock build {new_build} is out (the tracking repository had {old_build} before; "
        f"the app was last tested against {tested_build}).",
        "",
        "Update the game, then run `/patch-day` (see `MAINTENANCE.md`). This list comes from the file names and "
        "checksums the game publishes; the doctor says what actually broke.",
        "",
        f"Source: [{TRACKING}]({compare_url})",
        "",
        "## Heroes (`heroes.vdata`)",
        "",
    ]
    if not (heroes.added or heroes.removed or heroes.changed):
        out.append("No hero records changed.")
    if heroes.added:
        out += ["**Added**", *_bullets(heroes.added), ""]
    if heroes.removed:
        out += ["**Removed**", *_bullets(heroes.removed), ""]
    if heroes.changed:
        out.append("**Changed**")
        for hero, (keys, other) in list(heroes.changed.items())[:LIST_LIMIT]:
            detail = "; ".join(f"`{k}`" for k in keys)
            rest = f"{other} other line{'s' if other != 1 else ''}" if other else ""
            out.append(f"- `{hero}`: {', '.join(part for part in (detail, rest) if part)}")
        if len(heroes.changed) > LIST_LIMIT:
            out.append(f"- and {len(heroes.changed) - LIST_LIMIT} more")
    out.append("")

    for title, changes in (("Hero models (`models/heroes*/*.vmdl_c`)", models), ("Skeletons (`*.vnmskel_c`)", skeletons)):
        out += [f"## {title}", ""]
        if changes.empty():
            out += ["No changes.", ""]
            continue
        for label, items in (("Added", changes.added), ("Removed", changes.removed), ("Changed", changes.changed)):
            if items:
                out += [f"**{label}**", *_bullets(items), ""]

    out += [
        "## Animation clips (`*.vnmclip_c`)",
        "",
        f"{len(clips.added)} added, {len(clips.removed)} removed, {len(clips.changed)} changed.",
        "",
    ]
    return "\n".join(out)


# ---- network ----

def _request(url: str, token: str | None = None, data: dict | None = None) -> bytes:
    headers = {"User-Agent": "deadlock-tools-watch", "Accept": "application/vnd.github+json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    body = json.dumps(data).encode() if data is not None else None
    if body is not None:
        headers["Content-Type"] = "application/json"
    request = urllib.request.Request(url, data=body, headers=headers, method="POST" if body is not None else "GET")
    with urllib.request.urlopen(request, timeout=120) as response:
        return response.read()


def _api(path: str, token: str | None, data: dict | None = None):
    return json.loads(_request(f"https://api.github.com/{path}", token, data))


def _raw(sha: str, path: str) -> str:
    return _request(f"https://raw.githubusercontent.com/{TRACKING}/{sha}/{path}").decode("utf-8", "replace")


def tested_build() -> int:
    overrides = json.loads((REPO_ROOT / "data" / "overrides.json").read_text(encoding="utf-8"))
    return int(overrides["last_tested_build"])


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    parser.add_argument("--dry-run", action="store_true", help="print the issue instead of opening it")
    args = parser.parse_args()

    token = os.environ.get("GITHUB_TOKEN")
    repository = os.environ.get("GITHUB_REPOSITORY")

    new_sha = _api(f"repos/{TRACKING}/commits/master", token)["sha"]
    build_commit = _api(f"repos/{TRACKING}/commits?path={STEAM_INF}&sha={new_sha}&per_page=1", token)[0]["sha"]
    old_sha = _api(f"repos/{TRACKING}/commits/{build_commit}", token)["parents"][0]["sha"]

    new_build = client_version(_raw(new_sha, STEAM_INF))
    old_build = client_version(_raw(old_sha, STEAM_INF))
    tested = tested_build()
    title = f"{TITLE_PREFIX}{new_build}: what changed"
    print(f"Tracking repository: build {new_build} (before it {old_build}); last tested build {tested}.")

    due = new_build > tested
    if not due and not args.dry_run:
        print("Nothing to do: the app was already tested against this build.")
        return 0

    if not args.dry_run:
        if not (token and repository):
            print("GITHUB_TOKEN and GITHUB_REPOSITORY are needed to open an issue.", file=sys.stderr)
            return 1
        issues = _api(f"repos/{repository}/issues?state=all&per_page=100", token)
        if any(issue["title"].startswith(f"{TITLE_PREFIX}{new_build}:") for issue in issues):
            print(f"An issue for build {new_build} already exists.")
            return 0

    old_files, new_files = file_entries(_raw(old_sha, FILE_LIST)), file_entries(_raw(new_sha, FILE_LIST))
    body = report(
        old_build, new_build, tested,
        f"https://github.com/{TRACKING}/compare/{old_sha[:12]}...{new_sha[:12]}",
        compare_heroes(_raw(old_sha, HEROES), _raw(new_sha, HEROES)),
        compare_files(old_files, new_files, is_hero_model),
        compare_files(old_files, new_files, is_skeleton),
        compare_files(old_files, new_files, is_clip))

    if args.dry_run:
        print(f"Would {'open' if due else 'not open (already tested)'}: {title}\n")
        print(body)
        return 0

    issue = _api(f"repos/{repository}/issues", token, {"title": title, "body": body})
    print(f"Opened {issue['html_url']}")
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except urllib.error.HTTPError as error:
        print(f"GitHub answered {error.code} for {error.url}: {error.read()[:500]!r}", file=sys.stderr)
        sys.exit(1)
