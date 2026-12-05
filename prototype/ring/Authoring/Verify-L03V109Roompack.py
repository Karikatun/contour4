"""Round-trip the generated roompack against the approved Blender scene."""

import argparse
from collections import Counter
import hashlib
import json
import math
from pathlib import Path
import re
import runpy
import struct
import sys
import zipfile

import bpy
from mathutils import Matrix, Quaternion, Vector
from mathutils.bvhtree import BVHTree


def check(test, message):
    if not test:
        raise ValueError(message)


def unique_json(data):
    def make_mapping(entries):
        check(len(entries) == len({key.lower() for key, _ in entries}), "A JSON field appears twice")
        return dict(entries)

    return json.loads(data, object_pairs_hook=make_mapping)


def rotate(quaternion):
    return Quaternion((quaternion[3], *quaternion[:3]))


def swap(vertex):
    return Vector((vertex[0], vertex[2], vertex[1]))


def trim(point):
    return tuple(round(component, 5) for component in point)


def close(a, b, tolerance=1e-5):
    return (Vector(a) - Vector(b)).length <= tolerance


def vec(fields):
    return Vector([fields[axis] for axis in "xyz"])


def mesh_data(meshes, data):
    offsets = []
    payloads = []
    for mesh in meshes:
        vo, vc = mesh["vertexOffset"], mesh["vertexCount"]
        io, ic = mesh["indexOffset"], mesh["indexCount"]
        index_type = "H" if mesh["indexFormat"] == 0 else "I"
        vertices = struct.unpack_from(f"<{vc * 8}f", data, vo)
        check(all(math.isfinite(x) for x in vertices), f"Non-finite vertex in {mesh['name']}")
        vertices = [vertices[i:i + 8] for i in range(0, len(vertices), 8)]
        indices = struct.unpack_from(f"<{ic}{index_type}", data, io)
        offsets.extend(((vo, vo + 32 * vc), (io, io + struct.calcsize(index_type) * ic)))
        submeshes = []
        for sub in mesh["subMeshes"]:
            start, count = sub["indexStart"], sub["indexCount"]
            first, num = sub["firstVertex"], sub["vertexCount"]
            check(start + count <= ic and count % 3 == 0 and sub["topology"] == 0
                  and first + num <= vc and count > 0 and num > 0, f"Malformed submesh in {mesh['name']}")
            sequence = [sub["baseVertex"] + i for i in indices[start:start + count]]
            check(all(first <= idx < first + num for idx in sequence), f"Invalid submesh indices in {mesh['name']}")
            submeshes.append([tuple(sequence[i:i + 3]) for i in range(0, count, 3)])
        payloads.append((vertices, submeshes))
    spans = sorted(offsets)
    check(spans[0][0] == 0 and all(left[1] == right[0] for left, right in zip(spans, spans[1:]))
          and spans[-1][1] == len(data), "Mesh ranges do not tile the buffer")
    return payloads


def lookup_nodes(nodes):
    matrices = []
    paths = {}
    for i, node in enumerate(nodes):
        parent = node["parent"]
        check(-1 <= parent < i and (i == 0) == (parent == -1), f"Invalid parent at {node['name']}")
        pivot = rotate(node["rotation"])
        check(abs(pivot.magnitude - 1) < 1e-5 and all(node["scale"]), f"Invalid transform at {node['name']}")
        matrix = Matrix.LocRotScale(Vector(node["position"]), pivot, Vector(node["scale"]))
        if parent >= 0:
            matrix = matrices[parent] @ matrix
        matrices.append(matrix)
        if node["collider"] is not None:
            check(all(isinstance(node["collider"][name], bool) for name in
                      ("convex", "enabled", "isTrigger", "providesContacts")), f"Collider flag at {node['name']}")
        paths[(parent, node["name"])] = i
    return matrices, paths


def compare_mesh(obj, node, matrix, payload, materials, depsgraph):
    vertices, submeshes = payload
    evaluated = obj.evaluated_get(depsgraph)
    mesh = evaluated.to_mesh(preserve_all_data_layers=True, depsgraph=depsgraph)
    try:
        mesh.calc_loop_triangles()
        counts = Counter(tri.material_index for tri in mesh.loop_triangles)
        check(len(counts) == len(submeshes) == len(node["renderer"]["materials"]), f"Submesh count: {obj.name}")
        normals = mesh.corner_normals
        uv = mesh.uv_layers.active
        world_normal = obj.matrix_world.to_3x3().inverted().transposed()
        packed_normal = matrix.to_3x3().inverted().transposed()
        triangles = [[tri for tri in mesh.loop_triangles if tri.material_index == slot] for slot in sorted(counts)]
        for slot, source_triangles, packed_triangles, material_id in zip(
                sorted(counts), triangles, submeshes, node["renderer"]["materials"], strict=True):
            material_name = mesh.materials[slot].name
            check(materials[material_id]["name"] == material_name, f"Material mismatch: {obj.name}")
            double_sided = material_name.startswith("projector-")
            check(len(packed_triangles) == len(source_triangles) * (2 if double_sided else 1),
                  f"Triangle count: {obj.name}/{material_name}")
            visible = packed_triangles[::2] if double_sided else packed_triangles
            for idx, (source, decoded) in enumerate(zip(source_triangles, visible, strict=True)):
                if double_sided:
                    back = [vertices[index] for index in packed_triangles[idx * 2 + 1]][::-1]
                    for front_v, back_v in zip([vertices[index] for index in decoded], back, strict=True):
                        check(close(front_v[:3], back_v[:3]) and close(front_v[3:6], [-v for v in back_v[3:6]])
                              and close(front_v[6:], back_v[6:]), f"Projector backface mismatch: {obj.name}")
                for loop, index in zip((source.loops[0], source.loops[2], source.loops[1]), decoded, strict=True):
                    vertex = mesh.vertices[mesh.loops[loop].vertex_index]
                    pos = swap(obj.matrix_world @ vertex.co)
                    expected_normal = swap((world_normal @ normals[loop].vector).normalized())
                    uv_coord = tuple(uv.uv[loop].vector) if uv else (0, 0)
                    result = vertices[index]
                    check(close(matrix @ Vector(result[:3]), pos) and close(
                        (packed_normal @ Vector(result[3:6])).normalized(), expected_normal) and
                        close(result[6:], uv_coord), f"Triangle positions, normals or UV differ: {obj.name}")
        return sum(map(len, submeshes))
    finally:
        evaluated.to_mesh_clear()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    args = parser.parse_args(sys.argv[sys.argv.index("--") + 1:])
    output = args.directory
    blend = Path(bpy.data.filepath)
    pack = output / "contour4-l03.roompack"
    with zipfile.ZipFile(pack) as archive:
        check(archive.testzip() is None, "Archive CRC mismatch")
        check(len(archive.namelist()) == len(set(archive.namelist())), "Duplicate archive entry")
        manifest = unique_json(archive.read("room.json"))
        catalog = unique_json(archive.read("catalog.json"))
        loot = unique_json(archive.read("loot.json"))
        mesh_bytes = archive.read("meshes.bin")
        check(len(mesh_bytes) == manifest["meshDataSize"], "Mesh size mismatch")
        check(set(archive.namelist()) == {"room.json", "catalog.json", "loot.json", "meshes.bin"} |
              {f"textures/{texture['guid']}.png" for texture in manifest["textures"]}, "Unexpected archive contents")
        packed_images = {hashlib.sha256(image.packed_file.data).hexdigest()
                         for image in bpy.data.images if image.packed_file}
        for texture in manifest["textures"]:
            png = archive.read(f"textures/{texture['guid']}.png")
            sha = hashlib.sha256(png).hexdigest()
            check(sha in packed_images and sha.startswith(texture["guid"]), f"PNG changed: {texture['name']}")
            check(struct.unpack_from(">II", png, 16) == (texture["width"], texture["height"]),
                  f"PNG dimensions changed: {texture['name']}")
    scene = bpy.context.scene
    scene.frame_set(1)
    source = unique_json((blend.parent / "loot-hide-sites.json").read_bytes())
    check(source == loot["source"], "Approved loot manifest did not round-trip")
    check(manifest["schemaVersion"] == catalog["schemaVersion"] == 1 and
          manifest["moduleId"] == catalog["id"] == loot["moduleId"] == "portal-prototype-lab", "Wrong scene identity")
    nodes = manifest["nodes"]
    matrices, paths = lookup_nodes(nodes)
    meshes = mesh_data(manifest["meshes"], mesh_bytes)
    source_objects = {obj.name: obj for obj in scene.objects}
    depsgraph = bpy.context.evaluated_depsgraph_get()
    export_type = runpy.run_path(str(Path(__file__).with_name("Build-L03V109Roompack.py")))["Export"]
    export_receipt = unique_json((output / "export-receipt.json").read_bytes())
    furniture = set(export_receipt["functionalFurnitureColliders"])

    collisions = {node["name"]: (i, node) for i, node in enumerate(nodes) if node["collider"]}
    cs = (output / "L03Geometry.g.cs").read_text()
    expected_ids = set(re.findall(r'Block\.(?:Box|FromMesh)\("([^"]+)"', cs))
    check(len(collisions) == export_receipt["counts"]["colliders"] and expected_ids == set(collisions),
          "Generated catalog collision IDs differ")
    source_collisions = 0
    world_hulls = {}
    for name, (i, node) in collisions.items():
        vertices, sections = meshes[node["collider"]["mesh"]]
        points = [matrices[i] @ Vector(vertex[:3]) for vertex in vertices]
        world_hulls[name] = BVHTree.FromPolygons(points, [tri for tris in sections for tri in tris], all_triangles=True)
        if name in source_objects and name != "L03_ButtonCap" and name not in furniture:
            origin = source_objects[name]
            drop = export_type.rack_drop(name, origin.matrix_world.translation.z)
            approved = [swap(origin.matrix_world @ v.co) for v in origin.data.vertices]
            for point in approved:
                point.y -= drop
            decoded = {trim(v): v for v in points}
            check(len(approved) == len(decoded) == 8 and
                  all(any(close(point, old) for old in approved) for point in decoded.values()),
                  f"Approved collider was altered: {name}")
            source_collisions += 1
    expected_unchanged = {name for name in source_objects if name.startswith("L03_Collider_")
                          and not export_type.replaced_furniture(name)}
    check(source_collisions == len(expected_unchanged), "Source collider inventory was not fully verified")

    visible_names = set()
    triangle_count = 0
    for i, node in enumerate(nodes):
        if node["renderer"] and node["name"] in source_objects and node["name"] not in furniture:
            obj = source_objects[node["name"]]
            original_frame = matrices[i].copy()
            original_frame.translation.y += export_type.rack_drop(obj.name, obj.matrix_world.translation.z)
            if obj.name != "Locker maintenance sticker":
                triangle_count += compare_mesh(obj, node, original_frame, meshes[node["mesh"]], manifest["materials"], depsgraph)
            visible_names.add(obj.name)
    expected_visible = {obj.name for obj in scene.objects if obj.type in {"MESH", "CURVE"}
                        and not obj.name.startswith("L03_Collider_") and not export_type.replaced_furniture(obj.name)}
    expected_visible.add("Locker maintenance sticker")
    check(visible_names == expected_visible, "Source visual surface set differs")
    hinge = paths[(paths[(0, "Mechanisms")], "L03_Collider_Door pivot")]
    leaf = paths[(hinge, "L03_DoorLeafTip")]
    hinge_position, closed_tip = matrices[hinge].translation, matrices[leaf].translation
    opened_tip = hinge_position + Quaternion((0, 1, 0), math.radians(-107)) @ (closed_tip - hinge_position)
    check(close(opened_tip, matrices[paths[(0, "L03_DoorOpenedTip")]].translation, .001),
          "Packaged door cannot reach the approved open tip")
    convex = {"L03_Collider_Door", "L03_ButtonCap"}
    for locker in ("South", "North", "Supply"):
        prefix = "L03_Collider_Locker" + locker
        pivot = paths[(paths[(0, "Mechanisms")], prefix + "_Door pivot")]
        for part in (prefix + "_Door", prefix + "_Pull"):
            check(collisions[part][1]["parent"] == pivot and collisions[part][1]["renderer"] is not None,
                  f"Missing visible grab part under {locker} hinge: {part}")
            convex.add(part)
    check(collisions["L03_Collider_Door"][1]["parent"] == hinge and
          {name for name, (_, node) in collisions.items() if node["collider"]["convex"]} == convex,
          "Moving collider is missing its pivot or button")

    for table, first, last, clearance in (
        ("ProjectorBench", (-3.42, 0, .38), (-2.26, 0, .38), .87),
        ("StationTable", (3.08, 0, .48), (3.08, 0, 1.51), .93),
    ):
        prefix = "L03_Collider_" + table
        check(all(f"{prefix}_Leg{i}{j}" in collisions for i in range(2) for j in range(2)),
              f"Missing four separated supports at {table}")
        for z_offset in (-.28, 0, .28):
            for i in range(1, 21):
                probe = Vector(first).lerp(Vector(last), i / 20) + Vector((z_offset, .02, z_offset))
                for name, surface in world_hulls.items():
                    if not name.startswith(prefix):
                        continue
                    contact, _, _, _ = surface.ray_cast(probe, Vector((0, 1, 0)), clearance - .024)
                    check(contact is None, f"Occupied under-table clearance at {table}: {name}, {probe}")

        # level0 PlayerCollision.SetCrouchCollision selects a .25 Y scale
        # for the 1.70 m by .20 m radius stock capsule. Sweep its larger
        # circumscribing box with a small horizontal margin.
        faces = ((0, 1, 2, 3), (4, 7, 6, 5), (0, 4, 5, 1),
                 (1, 5, 6, 2), (2, 6, 7, 3), (3, 7, 4, 0))
        corners = [Vector((x, y, z)) for y in (.01, .435)
                   for x, z in ((-.21, -.21), (.21, -.21), (.21, .21), (-.21, .21))]
        for i in range(21):
            feet = Vector(first).lerp(Vector(last), i / 20)
            body = BVHTree.FromPolygons([feet + corner for corner in corners], faces)
            blockers = [name for name, surface in world_hulls.items() if body.overlap(surface)]
            check(not blockers, f"Stock crouch path blocked at {table}: {blockers}")
    violet = nodes[paths[(0, "chamber-violet-light")]]
    check(violet["light"]["enabled"] and violet["active"], "Chamber light requires an enabled root light")
    check(nodes[paths[(paths[(0, "L03_WeaponDisplay")], "L03_Collider_WeaponDisplay")]]["collider"] is not None,
          "The stationary display lost its mounted collider")

    loot_group = paths[(0, "Loot candidates")]
    site_ids = set()
    for site in loot["sites"]:
        site_ids.add(site["id"])
        i = paths[(loot_group, site["marker"])]
        forward = matrices[i].to_3x3() @ Vector((0, 0, 1))
        pivot = vec(site["pivot"])
        check(close(pivot, matrices[i].translation) and close(vec(site["forward"]), forward)
              and close(matrices[i].to_3x3() @ Vector((0, 1, 0)), vec(site["up"])),
              f"Loot marker transforms differ from metadata: {site['id']}")
        support_point = pivot + forward * site["envelope"]["z"] / 2
        contact, _, _, _ = world_hulls[site["support"]].ray_cast(
            support_point + Vector((0, .04, 0)), Vector((0, -1, 0)), .085)
        check(contact is not None and close(support_point, contact, .01), f"Unsupported loot volume: {site['id']}")
    new_slots = {f"Locker{locker}Shelf{i}_Tiny" for locker, count in (("South", 1), ("North", 1), ("Supply", 3))
                 for i in range(1, count + 1)}
    check(site_ids == new_slots | {site["id"] + "_" + size["size"] for site in source["lootSites"]
                                  for size in site["alternatives"]}, "Loot alternative inventory differs")
    for hide, approved in zip(loot["hideSites"], source["hideSites"], strict=True):
        observer, target = vec(hide["losObserver"]), vec(hide["losTarget"])
        check(close(vec(hide["feet"]), swap(approved["feet"])), f"Hide location changed: {hide['id']}")
        cover, _, _, _ = world_hulls[hide["coverProxy"]].ray_cast(observer, target - observer, (target - observer).length)
        check(cover is not None, f"Hide lost its authored line-of-sight cover: {hide['id']}")
    for dock in catalog["docks"]:
        name, frame = dock["id"], dock["frame"]
        forward = vec(frame["forward"])
        outer = vec(frame["position"])
        inner = vec(dock["sourceShellPlane"])
        check(close(outer, inner + 2.2 * forward) and (dock["width"], dock["height"]) == (4.5, 4),
              f"Native connector dimensions differ: {name}")
        for i in range(1, 100):
            probe = inner.lerp(outer, i / 100)
            surface, _, _, _ = world_hulls[name + "-collar-floor"].ray_cast(
                probe + Vector((0, .04, 0)), Vector((0, -1, 0)), .085)
            check(surface is not None and close(probe, surface), f"Collar floor discontinuity: {name}")

    proof = unique_json((blend.parent / "shelf-loot-inspection.json").read_bytes())
    check(all(proof[key] == catalog["sourceSha256"][name] for key, name in
              (("finalBlendSha256", "L03.blend"), ("finalFbxSha256", "L03.fbx"),
               ("siteManifestSha256", "loot-hide-sites.json"))), "Approved proof refers to earlier inputs")
    receipt = dict(roompackSha256=hashlib.sha256(pack.read_bytes()).hexdigest(), crc="pass",
                   meshes=len(meshes), approvedVisualMeshes=len(visible_names), verifiedTriangles=triangle_count,
                   physicalColliders=len(collisions), matchedSourceProxies=source_collisions,
                   lootSupportContacts=len(site_ids), hideSightlines=len(loot["hideSites"]),
                   stockCrouchEnvelopes=42, stockCrouchHeightM=.425, stockCrouchRadiusM=.2,
                   connectorFloorSamples=198, hingeOpenAngleDegrees=-107,
                   approvedRouteClearanceM={"main": 2.30, "service": 1.56, "height": 3.08},
                   validation="offline byte decode; no Unity Editor or REPO session")
    (output / "roundtrip-receipt.json").write_text(json.dumps(receipt, indent=2) + "\n", encoding="utf-8")
    print(json.dumps(receipt))


if __name__ == "__main__":
    main()
