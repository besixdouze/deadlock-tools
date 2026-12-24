# SPDX-License-Identifier: MIT
"""Imports a package's glTF with Unreal's own importer (Interchange) and reports what arrived. Game thread only.

One skeletal mesh (every mesh of the hero shares the skeleton), its skeleton, the materials and textures, and one
animation sequence per clip. A prop without a skeleton becomes one static mesh. Units and axes are Interchange's: metres become centimetres, Y up becomes Z up.
"""

import os
import time

import unreal

from . import names

DEFAULT_DESTINATION = "/Game/DeadlockTools"
MAX_NAMED_IN_WARNING = 5


class ImportFailed(Exception):
    """The package did not become assets. The message says why, in plain words."""


# The naming plan for each glTF file being imported right now. Interchange runs copies of the pipeline objects it is
# given, so the plan cannot travel on the pipeline itself.
_plans = {}


def _key(path):
    return os.path.normcase(os.path.abspath(path))


@unreal.uclass()
class DeadlockToolsNamingPipeline(unreal.InterchangePythonPipelineBase):
    """Renames what the generic pipeline planned, before any asset exists: see names.py."""

    @unreal.ufunction(override=True)
    def scripted_execute_pipeline(self, base_node_container, source_datas, content_base_path):
        plan = next((p for p in (_plans.get(_key(s.get_filename())) for s in source_datas) if p is not None), None)
        if plan is None:
            return
        for uid in base_node_container.get_nodes(unreal.InterchangeSkeletalMeshFactoryNode):
            base_node_container.get_factory_node(uid).set_asset_name(plan.mesh)
        for uid in base_node_container.get_nodes(unreal.InterchangeStaticMeshFactoryNode):
            base_node_container.get_factory_node(uid).set_asset_name(plan.mesh)
        for uid in base_node_container.get_nodes(unreal.InterchangeSkeletonFactoryNode):
            base_node_container.get_factory_node(uid).set_asset_name(plan.skeleton)
        for uid in base_node_container.get_nodes(unreal.InterchangeAnimSequenceFactoryNode):
            node = base_node_container.get_factory_node(uid)
            name = plan.animation(str(node.get_display_label()))
            if name is not None:
                node.set_asset_name(name)
            node.set_custom_sub_path(names.ANIMATION_FOLDER)


def _pipelines(pkg, skeleton):
    generic = unreal.InterchangeGenericAssetsPipeline()
    # Names come from the glTF and the plan, not from the file's name.
    generic.use_source_name_for_asset = False

    meshes = generic.common_meshes_properties
    kinds = unreal.InterchangeForceMeshType
    meshes.force_all_mesh_as_type = kinds.IFMT_SKELETAL_MESH if skeleton else kinds.IFMT_STATIC_MESH
    # Keep the game's own normals and tangents.
    meshes.recompute_normals = False
    meshes.recompute_tangents = False

    # Body and weapon meshes hang on one skeleton: one skeletal mesh, a material slot per part.
    generic.mesh_pipeline.import_skeletal_meshes = skeleton
    generic.mesh_pipeline.import_static_meshes = not skeleton
    generic.mesh_pipeline.combine_static_meshes_behavior = unreal.InterchangeCombineStaticMeshesBehavior.ALL
    generic.mesh_pipeline.combine_skeletal_meshes_behavior = unreal.InterchangeCombineSkeletalMeshesBehavior.BY_SKELETON
    generic.mesh_pipeline.create_physics_asset = False

    animations = generic.animation_pipeline
    animations.import_animations = skeleton
    animations.import_bone_tracks = skeleton
    rate = names.sample_rate(pkg)
    if rate is not None:
        # A fixed rate, and clip ends snapped to a frame: Interchange leaves out a clip that ends between frames.
        animations.custom_bone_animation_sample_rate = rate
        animations.frame_alignment = unreal.InterchangeFrameAlignment.SNAP_TO_CLOSEST

    stack = unreal.InterchangePipelineStackOverride()
    stack.add_pipeline(generic)
    stack.add_pipeline(unreal.InterchangeGLTFPipeline())
    stack.add_pipeline(DeadlockToolsNamingPipeline())
    return stack, rate


def import_package(pkg, destination=DEFAULT_DESTINATION):
    """Import a checked package (package.Package). Returns the result the app shows; raises ImportFailed."""
    started = time.monotonic()
    if _playing():
        raise ImportFailed("Unreal is playing the level. Stop Play In Editor, then send the hero again.")
    if pkg.kind == "map":
        raise ImportFailed(f"{pkg.hero_name} is a whole map. Maps go to Blender; this plugin takes heroes and props.")
    skeleton = names.has_skeleton(pkg)
    plan = names.plan(pkg, skeleton)
    folder = f"{names.clean_destination(destination, DEFAULT_DESTINATION)}/{plan.hero}"
    assets = unreal.get_editor_subsystem(unreal.EditorAssetSubsystem)
    updated = assets.does_asset_exist(f"{folder}/{plan.mesh}")

    stack, rate = _pipelines(pkg, skeleton)
    task = unreal.AssetImportTask()
    task.filename = pkg.gltf_path
    task.destination_path = folder
    task.automated = True
    task.replace_existing = True
    task.save = True
    task.options = stack

    key = _key(pkg.gltf_path)
    _plans[key] = plan
    try:
        unreal.AssetToolsHelpers.get_asset_tools().import_asset_tasks([task])
    finally:
        _plans.pop(key, None)

    paths = [str(p) for p in task.imported_object_paths]
    if not paths:
        raise ImportFailed(f"Unreal imported nothing from {pkg.gltf_path}. Its Output Log says why.")

    found = {"mesh": None, "skeleton": None, "animations": []}
    for path in paths:
        asset = assets.load_asset(path)
        if isinstance(asset, unreal.SkeletalMesh if skeleton else unreal.StaticMesh):
            found["mesh"] = found["mesh"] or path
        elif isinstance(asset, unreal.Skeleton):
            found["skeleton"] = found["skeleton"] or path
        elif isinstance(asset, unreal.AnimSequence):
            found["animations"].append(path)
    if found["mesh"] is None:
        raise ImportFailed(f"Unreal made no {'skeletal' if skeleton else 'static'} mesh from {pkg.gltf_path}. Its Output Log says why.")

    # Materials and textures are counted in the folder: sending a hero again keeps the materials that are there
    # (they may have been edited), so Unreal does not hand them back a second time.
    in_folder = [str(assets.find_asset_data(path).asset_class_path.asset_name)
                 for path in assets.list_assets(folder, recursive=True, include_folder=False)]
    materials = sum(1 for name in in_folder if name.startswith("Material"))
    textures = sum(1 for name in in_folder if name.startswith("Texture"))

    warnings = []
    arrived = {path.rsplit(".", 1)[-1].lower() for path in found["animations"]}
    missing = [clip.gltf_name for clip in pkg.clips if plan.animations[clip.gltf_name].lower() not in arrived]
    if missing:
        named = ", ".join(missing[:MAX_NAMED_IN_WARNING]) + (" and others" if len(missing) > MAX_NAMED_IN_WARNING else "")
        warnings.append(f"{len(missing)} of {len(pkg.clips)} clips did not become animation sequences: {named}.")
    if rate is not None:
        faster = sum(1 for clip in pkg.clips if clip.frames > 1 and clip.fps > rate + 0.05)
        if faster:
            what = "1 clip has" if faster == 1 else f"{faster} clips have"
            warnings.append(f"{what} more than {rate} frames a second and {'was' if faster == 1 else 'were'} sampled at {rate}.")

    return {
        "status": "imported",
        "hero": pkg.hero_name,
        "folder": folder,
        "skeletal_mesh": found["mesh"] if skeleton else None,
        "static_mesh": None if skeleton else found["mesh"],
        "skeleton": found["skeleton"],
        "animations": len(found["animations"]),
        "materials": materials,
        "textures": textures,
        "assets": len(in_folder),
        "updated": bool(updated),
        "fps": rate,
        "seconds": round(time.monotonic() - started, 2),
        "warnings": warnings,
    }


def show_in_content_browser(result):
    """Point the Content Browser at the mesh that arrived. Never fails the import."""
    try:
        unreal.EditorAssetLibrary.sync_browser_to_objects([result["skeletal_mesh"] or result["static_mesh"]])
    except Exception as e:  # there may be no Content Browser open
        unreal.log_warning(f"Deadlock Tools: could not show {result.get('folder')} in the Content Browser: {e}")


def _playing():
    """True while Play In Editor runs. Asked of the editor itself: LevelEditorSubsystem.is_in_play_in_editor crashes
    the engine where there is no level editor (a commandlet), and Python cannot catch that."""
    try:
        return unreal.get_editor_subsystem(unreal.UnrealEditorSubsystem).get_game_world() is not None
    except Exception:
        return False
