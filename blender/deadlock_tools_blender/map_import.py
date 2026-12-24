# SPDX-License-Identifier: GPL-3.0-or-later
"""Reads a map package's glTF straight into Blender's arrays.

A map has tens of millions of triangles. Blender's own glTF importer takes minutes for that; the app writes maps in
one plain layout (tightly packed arrays, no skins, no transforms), so numpy can hand them over whole. Anything in
another layout is refused with a message, never half read.
"""

import json
import os
from urllib.parse import unquote

import bpy
import numpy as np

# glTF component types the app writes, and how many numbers each kind of element has.
COMPONENTS = {5123: np.dtype("<u2"), 5125: np.dtype("<u4"), 5126: np.dtype("<f4")}
WIDTHS = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4}
UV_NAME = "UVMap"
COLOR_NAME = "Color"
# The colour picture's alpha says where the game lets the vertex tint through; the app toned the tint down by the
# picture's average. With both, the material tints each pixel as the game does.
TINT_MASK_AVERAGE = "tint_mask_average"
# Kinds of object that start hidden: from above, the clouds and the skyline cover the map.
HIDDEN_KINDS = ("backdrop",)


class MapError(Exception):
    """The map's files cannot be read. The message says why."""


def build(pkg, collection, progress=None):
    """Make the map's objects under one empty, in one collection per kind (scenery, decals, ...). Returns the empty and
    the list of all new objects. Whatever it made is removed again if it fails."""
    made = []
    try:
        return _build(pkg, collection, progress or (lambda done: None), made)
    except Exception:
        for block in reversed(made):
            _remove(block)
        raise


def _build(pkg, collection, progress, made):
    try:
        with open(pkg.gltf_path, encoding="utf-8") as f:
            gltf = json.load(f)
        source = _Buffers(gltf, os.path.dirname(pkg.gltf_path))
        kinds = {m.gltf_name: m.source_name for m in pkg.meshes}

        holder = bpy.data.objects.new(pkg.hero_name, None)
        made.append(holder)
        collection.objects.link(holder)

        tinted = {p["material"] for mesh in gltf["meshes"] for p in mesh["primitives"] if "COLOR_0" in p["attributes"]}
        pictures = _Pictures(gltf, os.path.dirname(pkg.gltf_path), made)
        materials = []
        for i, description in enumerate(gltf["materials"]):
            materials.append(_material(description, pictures, i in tinted, made))

        objects = [holder]
        groups = {}
        total = max(1, len(gltf["nodes"]))
        for i, node in enumerate(gltf["nodes"]):
            mesh_description = gltf["meshes"][node["mesh"]]
            mesh = _mesh(mesh_description, source, materials, made)
            obj = bpy.data.objects.new(node["name"], mesh)
            made.append(obj)
            obj.parent = holder
            kind = kinds.get(mesh_description["name"]) or "scenery"
            if kind not in groups:
                groups[kind] = group = bpy.data.collections.new(f"{pkg.hero_name} {kind}")
                made.append(group)
                collection.children.link(group)
                group.hide_viewport = group.hide_render = kind in HIDDEN_KINDS
            groups[kind].objects.link(obj)
            objects.append(obj)
            progress((i + 1) / total)
        return holder, objects
    except (OSError, KeyError, IndexError, TypeError, ValueError) as e:
        raise MapError(f"The map's glTF could not be read ({type(e).__name__}: {e}). Export the map again.") from e


def _remove(block):
    blocks = {bpy.types.Object: bpy.data.objects, bpy.types.Mesh: bpy.data.meshes, bpy.types.Material: bpy.data.materials,
              bpy.types.Image: bpy.data.images, bpy.types.Collection: bpy.data.collections}[type(block)]
    blocks.remove(block)


class _Buffers:
    """The .bin files, mapped into memory: only the arrays in use are read from disk."""

    def __init__(self, gltf, folder):
        self.gltf = gltf
        self.files = [np.memmap(_inside(folder, b["uri"]), dtype=np.uint8, mode="r") for b in gltf["buffers"]]

    def array(self, index):
        accessor = self.gltf["accessors"][index]
        view = self.gltf["bufferViews"][accessor["bufferView"]]
        if "byteStride" in view or accessor.get("byteOffset", 0):
            raise MapError("The map's glTF has another layout than the app writes. Import it with Blender's glTF importer.")
        dtype, width = COMPONENTS[accessor["componentType"]], WIDTHS[accessor["type"]]
        start = view.get("byteOffset", 0)
        data = self.files[view["buffer"]][start:start + accessor["count"] * width * dtype.itemsize].view(dtype)
        if data.size != accessor["count"] * width:
            raise MapError("The map's .bin files are shorter than its glTF says. Export the map again.")
        return data.reshape(-1, width) if width > 1 else data


def _inside(folder, uri):
    path = os.path.realpath(os.path.join(folder, unquote(uri)))
    root = os.path.realpath(folder)
    if os.path.commonpath([root, path]) != root:
        raise MapError(f"{uri!r} is outside the package folder.")
    if not os.path.isfile(path):
        raise MapError(f"{uri!r} is missing from the package.")
    return path


def _mesh(description, source, materials, made):
    """One object's mesh: its parts joined, one material slot per part's material."""
    parts = [(p, source.array(p["attributes"]["POSITION"]), source.array(p["indices"])) for p in description["primitives"]]
    vertices = sum(len(positions) for _, positions, _ in parts)
    positions = np.empty((vertices, 3), np.float32)
    normals = np.empty((vertices, 3), np.float32)
    uvs = np.empty((vertices, 2), np.float32)
    has_color = any("COLOR_0" in p["attributes"] for p, _, _ in parts)
    colors = np.ones((vertices, 4), np.float32) if has_color else None

    corners, slots, slot_of = [], [], {}
    first = 0
    for part, part_positions, indices in parts:
        end = first + len(part_positions)
        attributes = part["attributes"]
        _turn(part_positions, positions[first:end])
        _turn(source.array(attributes["NORMAL"]), normals[first:end])
        uvs[first:end] = source.array(attributes["TEXCOORD_0"])
        if "COLOR_0" in attributes:
            colors[first:end] = source.array(attributes["COLOR_0"]) * np.float32(1 / 65535)

        triangles = np.array(indices, dtype=np.int64).reshape(-1, 3)
        if len(triangles) and triangles.max() >= len(part_positions):
            raise MapError("The map's glTF points at vertices it does not have. Export the map again.")
        a, b, c = triangles.T
        triangles = triangles[(a != b) & (b != c) & (a != c)]  # Blender cannot hold a triangle with one corner twice
        corners.append((triangles + first).astype(np.int32).ravel())
        slot = slot_of.setdefault(part["material"], len(slot_of))
        slots.append(np.full(len(triangles), slot, np.int32))
        first = end

    corners = np.concatenate(corners)
    slots = np.concatenate(slots)
    uvs[:, 1] = 1.0 - uvs[:, 1]

    mesh = bpy.data.meshes.new(description["name"])
    made.append(mesh)
    mesh.vertices.add(vertices)
    mesh.vertices.foreach_set("co", positions.ravel())
    mesh.loops.add(len(corners))
    mesh.loops.foreach_set("vertex_index", corners)
    mesh.polygons.add(len(slots))
    mesh.polygons.foreach_set("loop_start", np.arange(0, len(corners), 3, dtype=np.int32))
    for index in slot_of:
        mesh.materials.append(materials[index])
    mesh.polygons.foreach_set("material_index", slots)
    mesh.uv_layers.new(name=UV_NAME, do_init=False).uv.foreach_set("vector", uvs[corners].ravel())
    if colors is not None:
        mesh.color_attributes.new(COLOR_NAME, "BYTE_COLOR", "POINT").data.foreach_set("color", colors.ravel())
    mesh.update(calc_edges=True)
    # The normals as they are in the file, one per vertex (what the custom_normal attribute holds).
    mesh.attributes.new("custom_normal", "FLOAT_VECTOR", "POINT").data.foreach_set("vector", normals.ravel())
    return mesh


def _turn(source, target):
    """glTF's Y is up; Blender's Z is."""
    target[:, 0] = source[:, 0]
    target[:, 1] = -source[:, 2]
    target[:, 2] = source[:, 1]


class _Pictures:
    def __init__(self, gltf, folder, made):
        self.gltf = gltf
        self.folder = folder
        self.made = made
        self.loaded = {}

    def get(self, use, is_color):
        index = self.gltf["textures"][use["index"]]["source"]
        if (index, is_color) not in self.loaded:
            image = bpy.data.images.load(_inside(self.folder, self.gltf["images"][index]["uri"]))
            self.made.append(image)
            image.colorspace_settings.name = "sRGB" if is_color else "Non-Color"
            image.alpha_mode = "CHANNEL_PACKED"  # alpha is a mask of its own, not what the colour is cut by
            self.loaded[index, is_color] = image
        return self.loaded[index, is_color]


def _material(description, pictures, is_tinted, made):
    material = bpy.data.materials.new(description["name"])
    made.append(material)
    material.use_nodes = True
    tree = material.node_tree
    tree.nodes.clear()
    nodes, link = tree.nodes, tree.links.new
    pbr = description.get("pbrMetallicRoughness", {})
    extensions = description.get("extensions", {})
    alpha_mode = description.get("alphaMode", "OPAQUE")

    def node(kind, x, y, **settings):
        made_node = nodes.new(kind)
        made_node.location = (x, y)
        for name, value in settings.items():
            setattr(made_node, name, value)
        return made_node

    def picture(use, x, y, is_color):
        return node("ShaderNodeTexImage", x, y, image=pictures.get(use, is_color))

    def math(operation, x, y, a, b):
        made_node = node("ShaderNodeMath", x, y, operation=operation)
        for socket, value in zip(made_node.inputs, (a, b)):
            if isinstance(value, bpy.types.NodeSocket):
                link(value, socket)
            else:
                socket.default_value = value
        return made_node.outputs[0]

    output = node("ShaderNodeOutputMaterial", 400, 0)
    factor = pbr.get("baseColorFactor", (1.0, 1.0, 1.0, 1.0))
    color = alpha = None
    if "baseColorTexture" in pbr:
        image = picture(pbr["baseColorTexture"], -900, 200, True)
        color, alpha = image.outputs["Color"], image.outputs["Alpha"]
    else:
        plain = node("ShaderNodeRGB", -900, 200)
        plain.outputs[0].default_value = (*factor[:3], 1.0)
        color = plain.outputs[0]

    if is_tinted:
        tint = node("ShaderNodeVertexColor", -900, -100, layer_name=COLOR_NAME).outputs["Color"]
        average = description.get("extras", {}).get(TINT_MASK_AVERAGE)
        if average and alpha is not None:
            # 1 + (mask / average) x (tint - 1): a mix that may go past the tint where the mask is above its average.
            mix = node("ShaderNodeMix", -650, -100, data_type="RGBA", clamp_factor=False, clamp_result=False)
            link(math("DIVIDE", -800, -250, alpha, average), mix.inputs["Factor"])
            mix.inputs[6].default_value = (1.0, 1.0, 1.0, 1.0)
            link(tint, mix.inputs[7])
            tint = mix.outputs[2]
        multiply = node("ShaderNodeMix", -400, 200, data_type="RGBA", blend_type="MULTIPLY")
        multiply.inputs["Factor"].default_value = 1.0
        link(color, multiply.inputs[6])
        link(tint, multiply.inputs[7])
        color = multiply.outputs[2]

    see_through = None
    if alpha_mode != "OPAQUE":
        see_through = alpha if alpha is not None else float(factor[3])
        if alpha_mode == "MASK" and alpha is not None:
            see_through = math("GREATER_THAN", -400, -50, alpha, description.get("alphaCutoff", 0.5))
        elif alpha is not None and factor[3] < 1.0:
            see_through = math("MULTIPLY", -400, -50, alpha, factor[3])
        material.surface_render_method = "BLENDED" if alpha_mode == "BLEND" else "DITHERED"
    material.use_backface_culling = not description.get("doubleSided", False)

    if "KHR_materials_unlit" in extensions:
        shader = node("ShaderNodeEmission", 0, 0)
        link(color, shader.inputs["Color"])
        surface = shader.outputs[0]
        if see_through is not None:
            blend = node("ShaderNodeMixShader", 200, 0)
            _put(see_through, blend.inputs[0], link)
            link(node("ShaderNodeBsdfTransparent", 0, 120).outputs[0], blend.inputs[1])
            link(surface, blend.inputs[2])
            surface = blend.outputs[0]
        link(surface, output.inputs["Surface"])
        return material

    shader = node("ShaderNodeBsdfPrincipled", 100, 0)
    link(shader.outputs[0], output.inputs["Surface"])
    link(color, shader.inputs["Base Color"])
    if see_through is not None:
        _put(see_through, shader.inputs["Alpha"], link)
    shader.inputs["Metallic"].default_value = pbr.get("metallicFactor", 1.0)
    shader.inputs["Roughness"].default_value = pbr.get("roughnessFactor", 1.0)
    if "metallicRoughnessTexture" in pbr:
        split = node("ShaderNodeSeparateColor", -400, -300)
        link(picture(pbr["metallicRoughnessTexture"], -900, -400, False).outputs["Color"], split.inputs[0])
        link(split.outputs["Green"], shader.inputs["Roughness"])
        link(split.outputs["Blue"], shader.inputs["Metallic"])
    if "normalTexture" in description:
        normal = node("ShaderNodeNormalMap", -400, -600)
        link(picture(description["normalTexture"], -900, -700, False).outputs["Color"], normal.inputs["Color"])
        link(normal.outputs[0], shader.inputs["Normal"])
    glow = description.get("emissiveFactor", (0.0, 0.0, 0.0))
    if any(glow):
        shader.inputs["Emission Strength"].default_value = extensions.get("KHR_materials_emissive_strength", {}).get("emissiveStrength", 1.0)
        shader.inputs["Emission Color"].default_value = (*glow, 1.0)
        if "emissiveTexture" in description:
            light = picture(description["emissiveTexture"], -900, -1000, True).outputs["Color"]
            if any(abs(value - 1.0) > 1e-3 for value in glow):
                multiply = node("ShaderNodeMix", -400, -900, data_type="RGBA", blend_type="MULTIPLY")
                multiply.inputs["Factor"].default_value = 1.0
                link(light, multiply.inputs[6])
                multiply.inputs[7].default_value = (*glow, 1.0)
                light = multiply.outputs[2]
            link(light, shader.inputs["Emission Color"])
    return material


def _put(value, socket, link):
    if isinstance(value, bpy.types.NodeSocket):
        link(value, socket)
    else:
        socket.default_value = value
