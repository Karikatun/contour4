"""Export the approved L03 v109 scene to the Contour-4 schema 1 roompack.

Run Blender 4.5.14 with --background --factory-startup --disable-autoexec,
the approved L03.blend, --python-exit-code 1 --python this_file -- --output DIR.
The scene is read-only. Output includes the companion catalog source and receipt.
"""

import argparse
from collections import defaultdict
import csv
import hashlib
import json
import math
from pathlib import Path
import struct
import sys
import zipfile

import bpy
from mathutils import Matrix, Vector


MODULE = "portal-prototype-lab"
CHANGE_BASIS = Matrix(((1, 0, 0, 0), (0, 0, 1, 0), (0, 1, 0, 0), (0, 0, 0, 1)))
HINGE = "L03_DoorHinge"
PIVOT = "L03_Collider_Door pivot"
INPUT_SHA256 = {
    "L03.blend": "330c7e05e635282ac4e1468dff4664b4efbe8e1a12c348110eeb1ea4429a3e48",
    "L03.fbx": "f94d6a51abaa7f164bd64a0ac878c7528bb8844ba0da61ca4c0ca4e0010a76c4",
    "loot-hide-sites.json": "fcd92ab8e1efe701b79529705cee93aa4643649a065ac11fcc341178b04b5e1a",
}
DOCKS = (
    ("south", (0, 0, -5.02), (0, 0, -1)),
    ("east", (5.72, 0, -2.7), (1, 0, 0)),
)
COLLAR_LENGTH = 2.2
SOURCE_OPENING = (2.30, 3.08)
RAID_OPENING = (4.50, 4.00)
COLLAR_WALL = .22
FLOOR_FINISH = "L03_Floor_PlatedConcrete"
SHELL_FINISH = "L03_Wall_Cladding"
LOCKER_ENAMEL = "L03_Locker_Enamel"
LOCKER_DOOR = "L03_Paint_Graphite"
LOCKER_SHELF = "L03_Frame_Steel"
RACK_SHELF_DROP = {1.03: .12, 1.3575: .21, 1.78: .21, 2.52: .30}
# The finishing floor bridges the 4 cm to each shell plane. The single
# roof collision box closes the gaps between the source's visible trays.
SEAM_BOXES = (
    ("L03_Collider_Floor_SouthDock", "Floor", (0, -.07, -5), (2.30, .14, .04), None),
    ("L03_Collider_Floor_EastDock", "Floor", (5.70, -.07, -2.70), (.04, .14, 2.30), None),
    ("L03_Collider_RoofClosure", "Shell", (0, 3.70, -.0875), (11, .17, 9.585), None),
)
RENDERER = dict(enabled=True, receiveShadows=True, allowOcclusionWhenDynamic=True,
                staticShadowCaster=False, shadowCastingMode=1, motionVectorGenerationMode=1,
                lightProbeUsage=1, reflectionProbeUsage=1, renderingLayerMask=1,
                rendererPriority=0, sortingLayerID=0, sortingOrder=0)
QUAD_BOX = ((0, 3, 2, 1), (4, 5, 6, 7), (0, 1, 5, 4),
            (1, 2, 6, 5), (2, 3, 7, 6), (3, 0, 4, 7))


def require(condition, message):
    if not condition:
        raise ValueError(message)


def digest(data):
    return hashlib.sha256(data).hexdigest()


def xyz(point):
    return round_tuple((point[0], point[2], point[1]))


def round_tuple(values):
    return tuple(0.0 if abs(value) < 5e-8 else round(float(value), 8) for value in values)


def xyz_fields(values):
    return dict(zip("xyz", values))


def outer_dock(position, forward):
    return round_tuple(a + COLLAR_LENGTH * b for a, b in zip(position, forward))


def bounds(points):
    axes = list(zip(*points))
    low = [min(axis) for axis in axes]
    high = [max(axis) for axis in axes]
    return dict(center=round_tuple((b + a) / 2 for a, b in zip(low, high)),
                extents=round_tuple((b - a) / 2 for a, b in zip(low, high)))


def unity_rotation(quaternion):
    return round_tuple((quaternion.x, quaternion.y, quaternion.z, quaternion.w))


def placement(matrix):
    position, rotation, scale = matrix.decompose()
    reconstructed = Matrix.LocRotScale(position, rotation, scale)
    require(max(abs(a - b) for ra, rb in zip(matrix, reconstructed) for a, b in zip(ra, rb)) < 1e-5,
            "Sheared source transform cannot be represented by the roompack")
    return dict(position=round_tuple(position), rotation=unity_rotation(rotation), scale=round_tuple(scale))


def orientation(forward):
    up = Vector((0, 1, 0))
    direction = Vector(forward).normalized()
    return unity_rotation(Matrix((up.cross(direction), up, direction)).transposed().to_quaternion())


def light(violet):
    return dict(enabled=True, useColorTemperature=False, type=2, shadows=2, shadowResolution=-1,
                shadowCustomResolution=-1, renderMode=0, cullingMask=4294967295, renderingLayerMask=1,
                color=(.73, .39, 1, 1) if violet else (1, .8, .6, 1),
                intensity=1.15 if violet else 1.7, range=2.5 if violet else 6.5,
                spotAngle=30, innerSpotAngle=21.8, shadowStrength=1, shadowBias=.05, shadowNormalBias=.4,
                shadowNearPlane=.2, bounceIntensity=1, colorTemperature=6570)


def collision(mesh, convex=False):
    return dict(mesh=mesh, enabled=True, convex=convex, isTrigger=False, providesContacts=False,
                cookingOptions=30, includeLayers=0, excludeLayers=0, layerOverridePriority=0)


def display_color(color):
    def srgb(component):
        return 12.92 * component if component <= .0031308 else 1.055 * component ** (1 / 2.4) - .055

    return round_tuple((*map(srgb, color[:3]), color[3]))


class Export:
    def __init__(self, source):
        self.source = source
        self.scene = bpy.context.scene
        self.nodes = []
        self.meshes = []
        self.materials = []
        self.textures = []
        self.pngs = {}
        self.material_ids = {}
        self.texture_ids = {}
        self.mesh_data = bytearray()
        self.boxes = []
        self.catalog_meshes = []
        self.source_mesh_names = []
        self.source_colliders = {}
        self.source_histogram = {}
        self.source_hinge = {}
        self.added_furniture = []
        self.cabinet_slots = []
        self.surface_map = {}
        with (source / "UnityMaterials.csv").open(encoding="utf-8", newline="") as stream:
            self.surface_map = {entry["material"]: entry for entry in csv.DictReader(stream)}
        self.packed_images = {
            Path(bpy.path.abspath(image.filepath)).name: image.packed_file.data
            for image in bpy.data.images if image.packed_file
        }

    def node(self, name, parent, frame=None, mesh=-1, material_ids=None, collider=None, lamp=None):
        data = dict(name=name, parent=parent, active=True, layer=0, tag="Untagged", mesh=mesh,
                    renderer=None if material_ids is None else dict(RENDERER, materials=material_ids),
                    collider=collider, light=lamp)
        data.update(frame or placement(Matrix.Identity(4)))
        self.nodes.append(data)
        return len(self.nodes) - 1

    def texture(self, relative_name, srgb):
        path = self.source / relative_name
        name = path.name
        payload = path.read_bytes()
        require(self.packed_images.get(name) == payload, f"PNG differs from the packed approved material: {name}")
        require(payload[:16] == b"\x89PNG\r\n\x1a\n\x00\x00\x00\rIHDR", f"Invalid PNG: {name}")
        guid = digest(payload)[:32]
        key = (guid, srgb)
        if key not in self.texture_ids:
            require(guid not in self.pngs, f"Data and color roles cannot share the same PNG descriptor: {name}")
            width, height = struct.unpack_from(">II", payload, 16)
            self.texture_ids[key] = len(self.textures)
            self.pngs[guid] = payload
            self.textures.append(dict(guid=guid, name=path.stem, width=width, height=height,
                                      filterMode=1, anisoLevel=1, wrapU=0, wrapV=0, wrapW=0,
                                      srgb=srgb, mipmaps=True, mipMapBias=0.0))
        return self.texture_ids[key]

    def material(self, material):
        if material.name in self.material_ids:
            return self.material_ids[material.name]
        inputs = next(node.inputs for node in material.node_tree.nodes if node.type == "BSDF_PRINCIPLED")
        mapping = self.surface_map.get(material.name)
        color = display_color(inputs["Base Color"].default_value)
        emission = tuple(inputs["Emission Color"].default_value)
        emission_strength = inputs["Emission Strength"].default_value
        metallic = float(inputs["Metallic"].default_value)
        smoothness = 1.0 - float(inputs["Roughness"].default_value)
        transparent = False
        keywords = []
        slots = {}
        bump_scale = 1
        if mapping:
            for prop, field, srgb in [("_MainTex", "albedo", True),
                                      ("_BumpMap", "normal", False),
                                      ("_EmissionMap", "emission", True)]:
                if mapping[field]:
                    slots[prop] = dict(index=self.texture(mapping[field], srgb), scale=(1, 1), offset=(0, 0))
            if "_BumpMap" in slots:
                keywords.append("_NORMALMAP")
                bump_scale = next(node.inputs["Strength"].default_value for node in material.node_tree.nodes
                                  if node.type == "NORMAL_MAP")
            tint = mapping["tint"]
            color = tuple(int(tint[index:index+2], 16) / 255 for index in (1, 3, 5, 7)) if tint else (1, 1, 1, 1)
            transparent = mapping["mode"] == "fade"
            metallic = .55 if mapping["mode"] == "metal" else .05
            smoothness = .62 if transparent else .24
            emission = (1, 1, 1, 1)
            emission_strength = .8 if "_EmissionMap" in slots else 0
        if material.name.startswith("projector-"):
            metallic, smoothness = 0, .4
            if material.name == "projector-Violet_Core":
                emission, emission_strength = (.68, .22, 1, 1), 1
        if emission_strength:
            keywords.append("_EMISSION")
        if transparent:
            keywords.append("_ALPHABLEND_ON")
        self.material_ids[material.name] = len(self.materials)
        self.materials.append(dict(
            name=material.name, shader="Standard", keywords=keywords, renderQueue=3000 if transparent else -1,
            globalIlluminationFlags=1 if emission_strength else 4, enableInstancing=False, doubleSidedGI=False,
            tags={"RenderType": "Transparent"} if transparent else {},
            floats={"_Mode": 2 if transparent else 0, "_SrcBlend": 5 if transparent else 1,
                    "_DstBlend": 10 if transparent else 0, "_ZWrite": 0 if transparent else 1,
                    "_Metallic": metallic, "_Glossiness": smoothness, "_BumpScale": bump_scale},
            ints={}, colors={"_Color": color, "_EmissionColor": (*[c * emission_strength for c in emission[:3]], 1)},
            textures=slots))
        return self.material_ids[material.name]

    def mesh(self, name, triangle_groups):
        vertices, points, indices, descriptors = [], [], [], []
        for triangles in triangle_groups:
            local_indexes = {}
            first_vertex, first_index = len(vertices), len(indices)
            for tri in triangles:
                for vertex in tri:
                    location = vertex[:3]
                    if vertex not in local_indexes:
                        local_indexes[vertex] = len(vertices)
                        vertices.append(vertex)
                        points.append(location)
                    indices.append(local_indexes[vertex])
            descriptors.append(dict(indexStart=first_index, indexCount=len(indices) - first_index, topology=0,
                                    baseVertex=0, firstVertex=first_vertex, vertexCount=len(vertices) - first_vertex,
                                    **bounds(points[first_vertex:])))
        require(vertices and len(vertices) <= 1000000, f"Missing or oversized mesh: {name}")
        index_format = 0 if len(vertices) <= 65536 else 1
        vertex_offset = len(self.mesh_data)
        for vertex in vertices:
            self.mesh_data.extend(struct.pack("<8f", *vertex))
        index_offset = len(self.mesh_data)
        self.mesh_data.extend(struct.pack(f"<{len(indices)}{'I' if index_format else 'H'}", *indices))
        self.meshes.append(dict(name=name, vertexOffset=vertex_offset, indexOffset=index_offset,
                                vertexCount=len(vertices), indexCount=len(indices), indexFormat=index_format,
                                subMeshes=descriptors, **bounds(points)))
        return len(self.meshes) - 1

    def export_source_mesh(self, obj, dg, parent, matrix):
        evaluated = obj.evaluated_get(dg)
        mesh = evaluated.to_mesh(preserve_all_data_layers=True, depsgraph=dg)
        try:
            mesh.calc_loop_triangles()
            uv_layer = mesh.uv_layers.active
            parts = defaultdict(list)
            for tri in mesh.loop_triangles:
                # The basis swap reverses orientation. Match the index winding and
                # outward normals in the existing Unity export, moving UV corners together.
                corners = tuple(self.corner(mesh, uv_layer, i) for i in (tri.loops[0], tri.loops[2], tri.loops[1]))
                parts[tri.material_index].append(corners)
                material = mesh.materials[tri.material_index]
                # RetainedProjector.shader is two-sided. Opposite faces reproduce
                # its culling and normal direction using the roompack Standard shader.
                if material.name.startswith("projector-"):
                    parts[tri.material_index].append(tuple(
                        (*c[:3], *[-value for value in c[3:6]], *c[6:]) for c in corners[::-1]))
            mesh_id = self.mesh(obj.name, [parts[index] for index in sorted(parts)])
            ids = [self.material(mesh.materials[index]) for index in sorted(parts)]
            collider = None
            if obj.name == "L03_ButtonCap":
                collider = collision(mesh_id, convex=True)
                vertices, faces = self.mesh_contract(mesh, CHANGE_BASIS @ obj.matrix_world @ CHANGE_BASIS)
                self.catalog_meshes.append((obj.name, "Fixture", vertices, faces))
            self.node(obj.name, parent, placement(matrix), mesh=mesh_id, material_ids=ids, collider=collider)
            self.source_mesh_names.append(obj.name)
        finally:
            evaluated.to_mesh_clear()

    @staticmethod
    def corner(mesh, uv_layer, corner):
        vertex = mesh.vertices[mesh.loops[corner].vertex_index]
        normal = mesh.corner_normals[corner].vector
        uv = round_tuple(uv_layer.uv[corner].vector) if uv_layer else (0, 0)
        return (*xyz(vertex.co), *xyz(normal), *uv)

    @staticmethod
    def mesh_contract(mesh, world_matrix):
        vertices = [round_tuple(world_matrix @ Vector(xyz(v.co))) for v in mesh.vertices]
        triangles = [index for tri in mesh.loop_triangles for index in (tri.vertices[0], tri.vertices[2], tri.vertices[1])]
        return vertices, triangles

    def box(self, name, role, center, size, parent=0, local_rotation=None, world_frame=None, material=None, convex=False):
        half = tuple(value / 2 for value in size)
        x, y, z = half
        corners = [Vector(vertex) for vertex in
                   [(-x, -y, -z), (x, -y, -z), (x, y, -z), (-x, y, -z),
                    (-x, -y, z), (x, -y, z), (x, y, z), (-x, y, z)]]
        mesh_id = self.closed_span_mesh(name, corners)
        ids = [self.material(bpy.data.materials[material])] if material else None
        rotation = local_rotation or (0, 0, 0, 1)
        self.node(name, parent, dict(position=center, rotation=rotation, scale=(1, 1, 1)),
                  mesh=mesh_id if ids else -1, material_ids=ids, collider=collision(mesh_id, convex))
        if world_frame is None:
            world_frame = (center, (1, 0, 0), (0, 1, 0))
        self.boxes.append(dict(name=name, role=role, center=world_frame[0], forward=world_frame[1],
                               up=world_frame[2], half=round_tuple(half)))

    def closed_span_mesh(self, name, corners):
        triangles = []
        for face in QUAD_BOX:
            a, b, c, _ = (corners[index] for index in face)
            normal = (b - a).cross(c - a).normalized()
            projected_axis = max(range(3), key=lambda axis: abs(normal[axis]))
            uv_axes = [axis for axis in range(3) if axis != projected_axis]
            tri = [(*round_tuple(corners[index]), *round_tuple(normal),
                    *round_tuple(corners[index][axis] * .71 for axis in uv_axes)) for index in face]
            triangles.extend(((tri[0], tri[1], tri[2]), (tri[0], tri[2], tri[3])))
        return self.mesh(name, [triangles])

    def export_collar(self, dock, inner, outward):
        forward = Vector(outward)
        right = Vector((0, 1, 0)).cross(forward)
        up = Vector((0, 1, 0))
        inner = Vector(inner)
        indices = [index for a, b, c, d in QUAD_BOX for index in (a, b, c, a, c, d)]

        def span(name, role, profile, material, start=0, end=COLLAR_LENGTH):
            corners = []
            for depth, (width, height) in zip((start, end), (SOURCE_OPENING, RAID_OPENING)):
                left, low, right_edge, high = profile(width / 2, height)
                corners.extend(inner + right * x + up * y + forward * depth
                               for x, y in ((left, low), (right_edge, low), (right_edge, high), (left, high)))
            mesh_id = self.closed_span_mesh(name, corners)
            ids = [self.material(bpy.data.materials[material])]
            self.node(name, 0, mesh=mesh_id, material_ids=ids, collider=collision(mesh_id))
            self.catalog_meshes.append((name, role, [round_tuple(vertex) for vertex in corners], indices))

        span(f"{dock}-collar-floor", "Floor", lambda w, h: (-w - COLLAR_WALL, -.14, w + COLLAR_WALL, 0), FLOOR_FINISH)
        # The sidewall tops share the roof's slope and cover both exposed floor edges.
        span(f"{dock}-collar-left", "Shell", lambda w, h: (-w - COLLAR_WALL, 0, -w, h), SHELL_FINISH)
        span(f"{dock}-collar-right", "Shell", lambda w, h: (w, 0, w + COLLAR_WALL, h), SHELL_FINISH)
        span(f"{dock}-collar-roof", "Shell", lambda w, h: (-w - COLLAR_WALL, h, w + COLLAR_WALL, h + COLLAR_WALL), SHELL_FINISH)
        width, height = RAID_OPENING
        span(f"{dock}-plug", "Plug", lambda w, h: (-width / 2, 0, width / 2, height), SHELL_FINISH,
             COLLAR_LENGTH - COLLAR_WALL, COLLAR_LENGTH)

    def export_proxy(self, obj, dg, parent, basis_parent):
        mesh = obj.evaluated_get(dg).data
        local_bounds = bounds([xyz(vertex.co) for vertex in mesh.vertices])
        center = Vector(local_bounds["center"])
        extents = Vector(local_bounds["extents"])
        require(len(mesh.vertices) == 8 and all(
            all(abs(abs(coordinate - origin) - extent) < 1e-5 for coordinate, origin, extent
                in zip(xyz(vertex.co), center, extents)) for vertex in mesh.vertices), f"Expected an oriented box: {obj.name}")
        world = CHANGE_BASIS @ obj.matrix_world @ CHANGE_BASIS
        local = basis_parent.inverted() @ world
        local_frame = placement(local)
        scaled_size = round_tuple(2 * extent * abs(scale) for extent, scale in zip(extents, local_frame["scale"]))
        rotation = world.to_quaternion()
        world_center = round_tuple(world @ center)
        world_frame = (world_center, round_tuple(rotation @ Vector((1, 0, 0))), round_tuple(rotation @ Vector((0, 1, 0))))
        short_name = obj.name.removeprefix("L03_Collider_")
        role = "Fixture"
        if short_name == "Floor":
            role = "Floor"
        elif short_name.startswith(("CeilingBeam", "North", "South", "East", "West")):
            role = "Shell"
        self.box(obj.name, role, round_tuple(local @ center), scaled_size, parent, local_frame["rotation"],
                 world_frame, convex=bool(obj.parent and obj.parent.name == HINGE))
        self.source_colliders[obj.name] = dict(center=world_center, size=scaled_size, rotation=unity_rotation(rotation))

    @staticmethod
    def replaced_furniture(name):
        return (name in {"L03_Collider_ProjectorBench", "L03_Collider_StationTable",
                         "L03_Collider_LockerClosed", "L03_Collider_LockerNorth_OpenDoor",
                         "L03_Collider_LockerSouth_OpenDoor", "Bench top apron", "Bench top apron.001",
                         "Bench apron front", "Bench apron back"} or
                name.startswith(("Locker ", "LockerNorthOpenDoor", "LockerSouthOpenDoor",
                                 "LockerNorthDoorPull", "LockerSouthDoorPull", "Bench rear crossbar",
                                 "Bench rear tie", "Bench side stiffener", "Bench side stretcher")))

    @staticmethod
    def rack_drop(name, height):
        # Three compact, open tiers use the approx. .62 m rhythm observed in
        # Arctic, with a lower gap where this room has an existing hide pocket.
        shelf = name.startswith("L03_Collider_Rack_") and ("_Deck_" in name or "_Lip_" in name)
        trim = name.startswith("Rack ") and ("shelf" in name or "rolled front edge" in name)
        return RACK_SHELF_DROP.get(round(height, 4), 0) if shelf or trim else 0

    def add_furniture(self, mechanisms, dg):
        def static_box(name, center, size, material=None):
            self.box(name, "Fixture", center, size, material=material)
            self.source_colliders[name] = dict(center=center, size=size, rotation=(0, 0, 0, 1))
            self.added_furniture.append(name)

        # Keep the surveyed worktop heights and support IDs. The old baked
        # furniture proxies filled the complete leg space down to the floor.
        for name, center, size, legs, leg_width in (
            ("ProjectorBench", (-2.26, .925, .38), (1.53, .11, 3.45),
             ((-2.88, -1.64), (-1.16, 1.92), .915), .13),
            ("StationTable", (3.08, .99, 1.51), (3.25, .12, 1.20),
             ((1.59, 4.57), (1.065, 1.955), .93), .105),
        ):
            prefix = "L03_Collider_" + name
            static_box(prefix, center, size)
            xs, zs, top = legs
            for i, x in enumerate(xs):
                for j, z in enumerate(zs):
                    static_box(f"{prefix}_Leg{i}{j}", (x, top / 2, z), (leg_width, top, leg_width))

        # Reuse the two authored shells. The supply locker previously had one
        # solid box; split it into a shell while retaining its top loot support.
        z = 2.83
        static_box("L03_Collider_LockerClosed", (-4.97, 2.084, z), (.80, .042, .665), LOCKER_ENAMEL)
        static_box("L03_Collider_LockerSupply_Back", (-5.348, 1.0315, z), (.044, 2.063, .665), LOCKER_ENAMEL)
        for label, side in (("Left", -1), ("Right", 1)):
            static_box("L03_Collider_LockerSupply_" + label, (-4.97, 1.0315, z + side * .313),
                       (.80, 2.063, .039), LOCKER_ENAMEL)

        for label, center, front, width, height, shelves in (
            ("South", 1.00, -4.52, .775, 2.018, (1.02,)),
            ("North", 1.96, -4.52, .775, 2.018, (1.02,)),
            ("Supply", 2.83, -4.549, .566, 1.94, (.57, 1.16, 1.72)),
        ):
            prefix = "L03_Collider_Locker" + label
            depth = .70 if label == "Supply" else .83
            for index, y in enumerate(shelves, 1):
                support = f"{prefix}_Shelf{index}"
                x = front - depth / 2 - .04
                static_box(support, (x, y, center), (depth, .047, width - .018), LOCKER_SHELF)
                self.cabinet_slots.append((f"Locker{label}Shelf{index}", support, (x + .125, y + .0235, center)))
            hinge = (front, .06, center - width / 2)
            pivot = self.node(prefix + "_Door pivot", mechanisms,
                              dict(position=hinge, rotation=(0, 0, 0, 1), scale=(1, 1, 1)))
            for suffix, local, size, material in (
                ("Door", (0, height / 2, width / 2), (.04, height, width), LOCKER_DOOR),
                ("Pull", (.052, height * .51, width - .095), (.064, .17, .038), LOCKER_SHELF),
            ):
                name = f"{prefix}_{suffix}"
                world = tuple(a + b for a, b in zip(hinge, local))
                self.box(name, "Fixture", local, size, pivot,
                         world_frame=(world, (1, 0, 0), (0, 1, 0)), material=material, convex=True)
                self.source_colliders[name] = dict(center=world, size=size, rotation=(0, 0, 0, 1))
                self.added_furniture.append(name)
            if label == "Supply":
                sticker = self.scene.objects["Locker maintenance sticker"]
                matrix = CHANGE_BASIS @ sticker.matrix_world @ CHANGE_BASIS
                matrix.translation.x = front + .022
                self.export_source_mesh(sticker, dg, pivot, Matrix.Translation(-Vector(hinge)) @ matrix)

    def export_scene(self):
        self.scene.frame_set(1)
        dg = bpy.context.evaluated_depsgraph_get()
        root = self.node(MODULE, -1)
        mechanisms = self.node("Mechanisms", root)
        visual = self.node("Geometry", root)
        button = self.scene.objects["L03_Button"]
        button_world = CHANGE_BASIS @ button.matrix_world @ CHANGE_BASIS
        button_node = self.node(button.name, root, placement(button_world))
        display = self.scene.objects["L03_WeaponDisplay"]
        display_world = CHANGE_BASIS @ display.matrix_world @ CHANGE_BASIS
        display_node = self.node(display.name, root, placement(display_world))
        hinge = self.scene.objects[HINGE]
        hinge_world = CHANGE_BASIS @ hinge.matrix_world @ CHANGE_BASIS
        hinge_node = self.node(PIVOT, mechanisms, placement(hinge_world))
        self.source_hinge = self.verify_hinge(hinge)
        for obj in sorted(self.scene.objects, key=lambda item: item.name):
            if obj.type not in {"MESH", "CURVE", "EMPTY"} or obj.name in (HINGE, button.name, display.name):
                continue
            if self.replaced_furniture(obj.name):
                continue
            parent, basis_parent = visual, Matrix.Identity(4)
            if obj.parent == hinge:
                parent, basis_parent = hinge_node, hinge_world
            elif obj.parent == button:
                parent, basis_parent = button_node, button_world
            elif obj.parent == display:
                parent, basis_parent = display_node, display_world
            if obj.name.startswith("L03_Collider_"):
                self.export_proxy(obj, dg, root if parent == visual else parent, basis_parent)
                drop = self.rack_drop(obj.name, self.boxes[-1]["center"][1])
                if drop:
                    box = self.boxes[-1]
                    x, y, z = box["center"]
                    center = (x, y - drop, z)
                    box["center"] = center
                    self.nodes[-1]["position"] = center
                    self.source_colliders[obj.name]["center"] = center
            elif obj.type == "EMPTY":
                matrix = basis_parent.inverted() @ CHANGE_BASIS @ obj.matrix_world @ CHANGE_BASIS
                chamber = obj.name.startswith("L03_Light_Violet_")
                lamp = light(chamber) if obj.name.startswith("L03_Light_") else None
                name = "chamber-violet-light" if chamber else obj.name
                self.node(name, root if parent == visual else parent, placement(matrix), lamp=lamp)
            else:
                matrix = basis_parent.inverted() @ CHANGE_BASIS @ obj.matrix_world @ CHANGE_BASIS
                matrix.translation.y -= self.rack_drop(obj.name, matrix.translation.y)
                self.export_source_mesh(obj, dg, parent, matrix)
        self.add_furniture(mechanisms, dg)
        for name, role, center, size, material in SEAM_BOXES:
            self.box(name, role, center, size, material=material)
        for name, position, outward in DOCKS:
            self.export_collar(name, position, outward)
        self.source_histogram = {
            "colliderProxies": len(self.source_colliders), "visibleMeshesAndCurves": len(self.source_mesh_names),
            "buttonSurfaceMesh": self.catalog_meshes[0][0] == "L03_ButtonCap",
        }
        require(self.source_histogram["buttonSurfaceMesh"], "Missing approved v109 button surface")
        missing = set(self.surface_map) - set(self.material_ids)
        require(not missing, f"An approved Unity material binding was lost: {sorted(missing)}")

    def verify_hinge(self, hinge):
        pivot = Vector(xyz(hinge.matrix_world.translation))
        closed = Vector(xyz(self.scene.objects["L03_DoorLeafTip"].matrix_world.translation))
        target = Vector(xyz(self.scene.objects["L03_DoorOpenedTip"].matrix_world.translation))
        self.scene.frame_set(45)
        opened = Vector(xyz(self.scene.objects["L03_DoorLeafTip"].matrix_world.translation))
        self.scene.frame_set(1)
        require((opened - target).length < .002, "Hinge action no longer reaches the surveyed open tip")
        u, v = closed - pivot, opened - pivot
        angle = math.degrees(math.atan2(u.cross(v).y, u.dot(v)))
        require(abs(angle + 107) < .05, f"Unexpected Unity chamber leaf sweep: {angle}")
        return dict(pivot=round_tuple(pivot), closedTip=round_tuple(closed), openTip=round_tuple(opened),
                    openAngleDegrees=round(angle, 4))

    def metadata(self, approved):
        floors = self.node("Floor frames", 0)
        docks = self.node("Docks", 0)
        routes = self.node("Haul routes", 0)
        self.node("Monster paths", 0)
        loot = self.node("Loot candidates", 0)
        hides = self.node("Hide sites", 0)
        ground = dict(id="ground", frame=frame((0, 0, 0), (1, 0, 0)),
                      mapContour=[dict(x=x, y=z) for x, z in
                                  [(-5.5, -4.8), (-1.15, -4.8), (-1.15, -5.02), (-2.25, -7.22),
                                   (2.25, -7.22), (1.15, -5.02), (1.15, -4.8), (5.5, -4.8),
                                   (5.5, -3.85), (5.72, -3.85), (7.92, -4.95), (7.92, -.45),
                                   (5.72, -1.55), (5.5, -1.55), (5.5, 4.6), (-5.5, 4.6)]])
        self.node("ground", floors, dict(position=(0, 0, 0), rotation=orientation((1, 0, 0)), scale=(1, 1, 1)))
        dock_data = []
        for name, inner, outward in DOCKS:
            position = outer_dock(inner, outward)
            self.node(name, docks, dict(position=position, rotation=orientation(outward), scale=(1, 1, 1)))
            dock_data.append(dict(id=name, floor="ground", use="Physical", cargo="Cart", plug=f"{name}-plug",
                                  external=True, width=RAID_OPENING[0], height=RAID_OPENING[1],
                                  frame=frame(position, outward), sourceShellPlane=xyz_fields(inner)))
        route = self.node("cart-through", routes)
        main = [xyz(obj.matrix_world.translation) for obj in sorted(self.scene.objects, key=lambda o: o.name)
                if obj.name.startswith("L03_Route_")]
        main.insert(0, outer_dock(*DOCKS[0][1:]))
        main.append(outer_dock(*DOCKS[1][1:]))
        # Keep the approved headings on the straight lanes and use the measured
        # turn bisector at the only intervening diagonal sample.
        heading_on_turn = round_tuple(Vector(main[4][:]) - Vector(main[2][:]))
        directions = [(0, 0, 1)] * 3 + [round_tuple(Vector(heading_on_turn).normalized())] + [(1, 0, 0)] * 4
        knots = []
        for index, (point, direction) in enumerate(zip(main, directions, strict=True)):
            self.node(f"{index:02}", route, dict(position=point, rotation=orientation(direction), scale=(1, 1, 1)))
            knots.append(frame(point, direction))
        sidecar = dict(schemaVersion=1, id=MODULE, units="Unity room-local metres", floors=[ground], docks=dock_data,
                       haulRoutes=[dict(id="cart-through", start="south", end="east", cargo="Cart", knots=knots)],
                       sourceSha256=INPUT_SHA256, door=self.source_hinge)
        descriptions = dict(moduleId=MODULE, sites=[], hideSites=[], source=approved)
        for site in approved["lootSites"]:
            support = site["supportProxy"]
            require(support in self.source_colliders, f"Loot support missing: {support}")
            group = site["id"]
            surface = loot_surface(group)
            forward = xyz(site["forward"])
            for entry in site["alternatives"]:
                require(entry["yawDegrees"] == 0, f"Add authored yaw handling for {group}")
                name = group + "_" + entry["size"]
                marker = "loot__" + name
                authored_y = self.scene.objects[support].matrix_world.translation.z
                delta = self.rack_drop(support, authored_y)
                point = xyz(entry["stockFrontPivot"])
                point = (point[0], point[1] - delta, point[2])
                retrieval = [xyz(step) for step in entry["retrievalPath"]]
                self.node(marker, loot, dict(position=point, rotation=orientation(forward), scale=(1, 1, 1)))
                descriptions["sites"].append(dict(
                    id=name, marker=marker, siteGroup=group, floor="ground", support=support, surface=surface,
                    capacity=entry["size"], envelope=xyz_fields((entry["widthM"], entry["heightM"], entry["depthM"])),
                    pivot=xyz_fields(point), forward=xyz_fields(forward), up=xyz_fields((0, 1, 0)),
                    retrievalFeet=xyz_fields(xyz(site["approachFeet"])),
                    requiresDoorOpen=site["requiresDoorOpen"] or support.endswith("_LootDeck"),
                    retrievalPath=[xyz_fields((x, y - delta, z)) for x, y, z in retrieval]))
        for group, support, point in self.cabinet_slots:
            name = group + "_Tiny"
            marker = "loot__" + name
            forward = (-1, 0, 0)
            self.node(marker, loot, dict(position=point, rotation=orientation(forward), scale=(1, 1, 1)))
            approach = (-3.61, 0, point[2])
            descriptions["sites"].append(dict(
                id=name, marker=marker, siteGroup=group, floor="ground", support=support, surface="Cabinet",
                capacity="Tiny", envelope=xyz_fields((.25, .25, .25)), pivot=xyz_fields(point),
                forward=xyz_fields(forward), up=xyz_fields((0, 1, 0)), retrievalFeet=xyz_fields(approach),
                requiresDoorOpen=True, retrievalPath=[xyz_fields(point), xyz_fields((approach[0], point[1], point[2]))]))
        for hide in approved["hideSites"]:
            transformed = dict(hide)
            transformed["coverProxy"] = hide["coverProxy"].replace("_OpenDoor", "_Door")
            require(all(transformed[key] in self.source_colliders for key in ("supportProxy", "coverProxy")),
                    f"Hide collision inventory is incomplete: {hide['id']}")
            for key in ("feet", "losObserver", "losTarget"):
                transformed[key] = xyz_fields(xyz(hide[key]))
            transformed["accessPoints"] = [xyz_fields(xyz(point)) for point in hide["accessPoints"]]
            self.node(hide["id"], hides, dict(position=xyz(hide["feet"]), rotation=(0, 0, 0, 1), scale=(1, 1, 1)))
            descriptions["hideSites"].append(transformed)
        return sidecar, descriptions

    def geometry_source(self):
        def f(value):
            return f"{value:.8f}".rstrip("0").rstrip(".") + "f"

        def vector(values):
            return "new Vector3(" + ", ".join(map(f, values)) + ")"

        lines = [
            "// Generated from the approved L03 v109 scene by Build-L03V109Roompack.py.",
            "using System.Numerics;", "", "namespace Contour4.Procedural.Catalog", "{",
            "    internal static class L03Geometry", "    {", "        internal static void AddColliders(GrayModule module)",
            "        {",
        ]
        for data in self.boxes:
            x, y, z = data["half"]
            lines.append(f'            module.Geometry.Add(Block.Box("{data["name"]}", BlockRole.{data["role"]},')
            lines.append(f'                new ModulePose({vector(data["center"])}, {vector(data["forward"])},')
            lines.append(f'                    {vector(data["up"])}), {f(-x)}, {f(x)}, {f(-y)}, {f(y)}, {f(-z)}, {f(z)}));')
        for name, role, vertices, triangles in self.catalog_meshes:
            lines.extend([f'            module.Geometry.Add(Block.FromMesh("{name}", BlockRole.{role},',
                          '                new Vector3[]', '                {'])
            lines.extend(f"                    {vector(value)}," for value in vertices)
            lines.extend(["                },", "                new int[]", "                {"])
            for start in range(0, len(triangles), 18):
                lines.append("                    " + ", ".join(map(str, triangles[start:start + 18])) + ",")
            lines.append("                }));")
        lines.extend(["        }", "    }", "}", ""])
        return "\n".join(lines)

    def write(self, output, catalog, loot):
        manifest = dict(schemaVersion=1, moduleId=MODULE, meshDataSize=len(self.mesh_data),
                        nodes=self.nodes, meshes=self.meshes, materials=self.materials, textures=self.textures)
        entries = dict(**{"room.json": encoded(manifest), "catalog.json": encoded(catalog),
                          "loot.json": encoded(loot), "meshes.bin": self.mesh_data},
                       **{f"textures/{key}.png": value for key, value in self.pngs.items()})
        package = output / "contour4-l03.roompack"
        with zipfile.ZipFile(package, "w") as archive:
            for name, data in sorted(entries.items()):
                entry = zipfile.ZipInfo(name, date_time=(1980, 1, 1, 0, 0, 0))
                archive.writestr(entry, data, compress_type=zipfile.ZIP_DEFLATED, compresslevel=6)
        geometry = output / "L03Geometry.g.cs"
        geometry.write_text(self.geometry_source(), encoding="utf-8", newline="\n")
        receipt = dict(sourceSha256=INPUT_SHA256, roompackSha256=digest(package.read_bytes()),
                       catalogSourceSha256=digest(geometry.read_bytes()), blender=bpy.app.version_string,
                       counts={**self.source_histogram, "nodes": len(self.nodes), "meshes": len(self.meshes),
                               "materials": len(self.materials), "textures": len(self.textures),
                               "colliders": sum(node["collider"] is not None for node in self.nodes),
                               "siteGroups": len({site["siteGroup"] for site in loot["sites"]}),
                               "lootAlternatives": len(loot["sites"]),
                               "hides": len(loot["hideSites"])},
                       door=self.source_hinge, approvedColliders=self.source_colliders,
                       functionalFurnitureColliders=self.added_furniture,
                       runtimeAdditionalColliders=[box[0] for box in SEAM_BOXES] +
                       [mesh[0] for mesh in self.catalog_meshes if mesh[0] != "L03_ButtonCap"],
                       packedTextureSha256={key: digest(value) for key, value in self.pngs.items()})
        (output / "export-receipt.json").write_bytes(encoded(receipt))
        print(json.dumps({key: receipt[key] for key in ("roompackSha256", "catalogSourceSha256", "counts", "door")}))


def loot_surface(group):
    if group.startswith("Locker"):
        return "Cabinet"
    if group == "RightBench":
        return "Table"
    if group == "FloorStaging":
        return "Floor"
    return "Raised"


def frame(position, forward):
    return dict(position=xyz_fields(position), forward=xyz_fields(forward), up=xyz_fields((0, 1, 0)))


def encoded(value):
    return (json.dumps(value, ensure_ascii=False, allow_nan=False, separators=(",", ":")) + "\n").encode("utf-8")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:])
    scene = Path(bpy.data.filepath)
    require(scene.name == "L03.blend", "Open the approved L03.blend before running the exporter")
    for name, expected in INPUT_SHA256.items():
        require(digest((scene.parent / name).read_bytes()) == expected, f"Approved input changed: {name}")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    exporter = Export(scene.parent)
    exporter.export_scene()
    catalog, loot = exporter.metadata(json.loads((scene.parent / "loot-hide-sites.json").read_bytes()))
    exporter.write(output, catalog, loot)


if __name__ == "__main__":
    main()
