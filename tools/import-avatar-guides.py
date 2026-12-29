#!/usr/bin/env python3
"""Refresh bundled neural guides from a local open-companion-avatar checkout.

Use gltf-transform CLI 4.2.1, Pillow and NumPy. Existing Unity GUIDs are preserved. Afterward run
Companion > Avatar > Rebuild neural guides to refresh the costume materials.
"""
import argparse
import io
import json
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile

from PIL import Image
import numpy as np

OUTPUT = Path(__file__).resolve().parents[1] / "Assets/Apps/Avatar/Neural"
BODIES = dict(jane="Female_Adult_07", john="Male_Adult_07", sasha="Female_Adult_04", jack="Male_Adult_13")


def convert(op, source, dest, *options):
    subprocess.run(["gltf-transform", op, source, dest, *options], check=True)


def read(path):
    data = path.read_bytes()
    size = struct.unpack_from("<I", data, 12)[0]
    return json.loads(data[20:20+size]), data[20+size:]


def repose(model, motion, data):
    idle = next(a for a in motion["animations"] if a["name"] == "idle_breathe")
    bones = {n.get("name"): n for n in model["nodes"]}
    for channel in idle["channels"]:
        target = channel["target"]
        name = motion["nodes"][target["node"]]["name"]
        if target["path"] != "rotation" or name not in bones:
            continue
        if not any(x in name for x in ("UpperArm", "Forearm", "Clavicle", "Hand", "Finger")):
            continue
        accessor = motion["accessors"][idle["samplers"][channel["sampler"]]["output"]]
        view = motion["bufferViews"][accessor["bufferView"]]
        offset = 8 + view.get("byteOffset", 0) + accessor.get("byteOffset", 0)
        if accessor["type"] != "VEC4":
            raise ValueError("Expected a quaternion")
        if accessor["componentType"] == 5126:
            value = struct.unpack_from("<4f", data, offset)
        elif accessor["componentType"] == 5122 and accessor.get("normalized"):
            value = [max(-1, v / 32767) for v in struct.unpack_from("<4h", data, offset)]
        else:
            raise ValueError("Unexpected idle animation format")
        bones[name]["rotation"] = value
    for name, node in bones.items():
        if name and name.startswith("Bip01 "):
            node["name"] = name[6:].replace("L ", "Left").replace("R ", "Right").replace("UpperArm", "Arm")


def unity_textures(model, binary):
    """Repack any EXT_texture_webp views the CLI did not convert to PNG."""
    images = {image["bufferView"]: image for image in model["images"]}
    packed = bytearray()
    for i, view in enumerate(model["bufferViews"]):
        if view["buffer"] != 0:
            raise ValueError("Expected a self-contained body")
        start = 8 + view.get("byteOffset", 0)
        chunk = binary[start:start + view["byteLength"]]
        if i in images and images[i]["mimeType"] == "image/webp":
            with Image.open(io.BytesIO(chunk)) as image:
                converted = io.BytesIO()
                image.save(converted, "PNG")
                chunk = converted.getvalue()
            images[i]["mimeType"] = "image/png"
        view.update(byteOffset=len(packed), byteLength=len(chunk))
        packed.extend(chunk)
        packed.extend(bytes(-len(packed) % 4))
    model["buffers"] = [{"byteLength": len(packed)}]
    for texture in model["textures"]:
        if "EXT_texture_webp" in texture.get("extensions", {}):
            texture["source"] = texture["extensions"].pop("EXT_texture_webp")["source"]
            if not texture["extensions"]:
                del texture["extensions"]
    for key in ("extensionsUsed", "extensionsRequired"):
        if "EXT_texture_webp" in model.get(key, []):
            model[key].remove("EXT_texture_webp")
        if key in model and not model[key]:
            del model[key]
    return struct.pack("<I4s", len(packed), b"BIN" + bytes(1)) + packed


def trim_head(model, binary, female):
    """Cut the original face above the skinned collar using the web renderer's bind frame."""
    data = bytearray(binary)

    def field(index, size, dtype):
        accessor = model["accessors"][index]
        view = model["bufferViews"][accessor["bufferView"]]
        offset = 8 + view.get("byteOffset", 0) + accessor.get("byteOffset", 0)
        step = np.dtype(dtype).itemsize
        return np.ndarray((accessor["count"], size), dtype=dtype, buffer=data,
                          offset=offset, strides=(view.get("byteStride", size * step), step))

    head = next(i for i, n in enumerate(model["nodes"]) if n.get("name") == "Head")
    mesh, = [m for m in model["meshes"] if any(
        model["materials"][p["material"]]["name"].endswith("_head") for p in m["primitives"])]
    node = next(n for n in model["nodes"] if n.get("mesh") == model["meshes"].index(mesh))
    skin = model["skins"][node["skin"]]
    matrix = field(skin["inverseBindMatrices"], 16, "<f4")[skin["joints"].index(head)].reshape(4, 4).T
    x, y, z, w = (.538039, .458818, .538039, .458818) if female else (.536467, .460654, .536467, .460654)
    rotation = np.array([[1-2*y*y-2*z*z, 2*x*y-2*w*z, 2*x*z+2*y*w],
                         [2*x*y+2*z*w, 1-2*x*x-2*z*z, 2*y*z-2*x*w],
                         [2*x*z-2*y*w, 2*y*z+2*x*w, 1-2*x*x-2*y*y]])
    part, = [p for p in mesh["primitives"] if model["materials"][p["material"]]["name"].endswith("_head")]
    vertices = field(part["attributes"]["POSITION"], 3, "<f4")
    local = (vertices @ matrix[:3, :3].T + matrix[:3, 3]) @ rotation.T
    y, z = local[:, 1], local[:, 2]
    keep = ((y < .035) & (z < np.where(y < -.012, .082, .043)) & (z > -.067)) | ((y < -.05) & (z > -.105))
    accessor = model["accessors"][part["indices"]]
    if accessor["componentType"] != 5123:
        raise ValueError("Expected 16-bit triangles")
    triangles = field(part["indices"], 1, "<u2").reshape(-1, 3)
    collar = triangles[keep[triangles].all(axis=1)]
    if len(collar) < 30:
        raise ValueError("Missing neck backing")
    triangles[:len(collar)] = collar
    triangles[len(collar):] = 0
    accessor["count"] = len(collar) * 3
    for body in model["meshes"]:
        if body is not mesh:
            body["primitives"] = [p for p in body["primitives"] if model["materials"][p["material"]]["name"].endswith("_body")]
    mesh["primitives"] = [part]
    mesh.pop("weights", None)
    mesh.pop("extras", None)
    part.pop("targets", None)
    model["materials"][part["material"]] = {"name": "Neck"}
    model["asset"]["copyright"] = "Microsoft Rocketbox (c) 2020 Microsoft. MIT. glTF conversion by ch-bas. See accompanying notice."
    return data


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("checkout", type=Path)
    parser.add_argument("--output", type=Path, default=OUTPUT)
    args = parser.parse_args()
    assets = args.checkout / "assets"
    with tempfile.TemporaryDirectory() as work:
        stage = Path(work)
        for gender in ("male", "female"):
            convert("dequantize", assets / f"animations/rocketbox/rocketbox-anims-{gender}.glb", stage / f"{gender}.glb")
        for name, rig in BODIES.items():
            for index, ext in enumerate(("splat", "face"), 1):
                source = assets / f"avatars/drawn/gaussian-0{index}/{name}.{ext}"
                shutil.copyfile(source, stage / f"{name}.{ext}.bytes")
            convert("png", assets / f"avatars/rocketbox/{rig}.hd.glb", stage / "plain.glb")
            convert("dequantize", stage / "plain.glb", stage / "rig.glb")
            model, binary = read(stage / "rig.glb")
            gender = rig.split("_")[0].lower()
            repose(model, *read(stage / f"{gender}.glb"))
            binary = unity_textures(model, binary)
            binary = trim_head(model, binary, gender == "female")
            text = json.dumps(model, separators=(",", ":")).encode()
            text += b" " * (-len(text) % 4)
            header = struct.pack("<4sIII4s", b"glTF", 2, 20 + len(text) + len(binary), len(text), b"JSON")
            (stage / "posed.glb").write_bytes(header + text + binary)
            convert("prune", stage / "posed.glb", stage / f"{name}.glb", "--keep-attributes", "true")
        args.output.mkdir(parents=True, exist_ok=True)
        for name in BODIES:
            for suffix in (".glb", ".splat.bytes", ".face.bytes"):
                shutil.copyfile(stage / (name + suffix), args.output / (name + suffix))


if __name__ == "__main__":
    main()
