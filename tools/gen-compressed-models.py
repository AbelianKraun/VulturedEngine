"""Generate the small compressed glTF files that tests/Vultured.Tests/CompressedModelTests.cs imports.

Every file holds the same ring, and plain.gltf holds it without compression to compare with. Needs numpy, Pillow with WebP and an
installation of Blender, whose glTF add-on has the encoders of Draco and meshoptimizer:

    python tools/gen-compressed-models.py "C:/Program Files/Blender Foundation/Blender 5.2"
"""
import base64
import compression.zstd
import ctypes
import io
import json
import os
import random
import struct
import sys
from pathlib import Path

import numpy as np
from PIL import Image

import ktx2_writer

blender = Path(sys.argv[1])
for folder in ("blender.shared", "blender.crt"):
    if (blender / folder).is_dir():
        os.add_dll_directory(str(blender / folder))
target = Path(__file__).resolve().parent.parent / "tests/Vultured.Tests/CompressedModels"
meshopt = ctypes.CDLL(str(blender / "blender.shared/meshoptimizer.dll"))
COMPONENTS = {np.dtype(np.int8): 5120, np.dtype(np.uint8): 5121, np.dtype(np.int16): 5122, np.dtype(np.uint16): 5123, np.dtype(np.uint32): 5125, np.dtype(np.float32): 5126}
KINDS = {1: "SCALAR", 2: "VEC2", 3: "VEC3", 4: "VEC4", 16: "MAT4"}


def ring(around=16, across=10):
    """A ring whose first and last columns are in the same place with other texture coordinates, and with a few holes."""
    u, v = [grid.ravel() for grid in np.meshgrid(np.arange(around + 1) / around, np.arange(across + 1) / across)]
    a, b = u % 1 * 2 * np.pi, v % 1 * 2 * np.pi
    normal = np.stack([np.cos(b) * np.cos(a), np.sin(b), np.cos(b) * np.sin(a)], 1)
    position = normal * 0.35 + np.stack([np.cos(a), np.zeros_like(a), np.sin(a)], 1)
    corners = [[i, i + around + 1, i + 1, i + 1, i + around + 1, i + around + 2]
               for i in (y * (around + 1) + x for y in range(across) for x in range(around)) if i % 23]
    weight = np.clip(u * 1.2, 0, 1)
    return dict(
        POSITION=position.astype(np.float32), NORMAL=normal.astype(np.float32), TEXCOORD_0=np.stack([u, v], 1).astype(np.float32),
        COLOR_0=np.stack([u * 255, v * 255, 255 - u * 255, np.full_like(u, 255)], 1).astype(np.uint8),
        JOINTS_0=np.tile(np.array([0, 1, 0, 0], np.uint8), (len(u), 1)),
        WEIGHTS_0=np.stack([1 - weight, weight, 0 * u, 0 * u], 1).astype(np.float32)), np.array(corners, np.uint16).ravel()


class File:
    def __init__(self):
        self.data = bytearray()
        self.json = dict(asset=dict(version="2.0", generator="tools/gen-compressed-models.py"), scene=0, scenes=[dict(nodes=[0, 1])], bufferViews=[], accessors=[])

    def view(self, content, **more):
        self.data.extend(b"\0" * (-len(self.data) % 4))
        self.json["bufferViews"].append(dict(buffer=0, byteOffset=len(self.data), byteLength=len(content), **more))
        self.data.extend(content)
        return len(self.json["bufferViews"]) - 1

    def accessor(self, values, view=None, normalized=False, limits=False):
        values = values.reshape(len(values), -1)
        entry = dict(componentType=COMPONENTS[values.dtype], type=KINDS[values.shape[1]], count=len(values))
        if view is not None:
            entry["bufferView"] = view
        if normalized:
            entry["normalized"] = True
        if limits:
            entry.update(min=values.min(0).tolist(), max=values.max(0).tolist())
        self.json["accessors"].append(entry)
        return len(self.json["accessors"]) - 1

    def model(self, attributes, indices, extension=None, bind=np.eye(4)):
        joints = np.tile(bind.T.astype(np.float32).ravel(), (2, 1))
        inverse = self.accessor(joints, self.view(joints.tobytes()))
        primitive = dict(attributes=attributes, indices=indices, material=0)
        if extension:
            primitive["extensions"] = extension
        self.json.update(meshes=[dict(name="Ring", primitives=[primitive])], materials=[dict(name="Paint")],
                         skins=[dict(joints=[1, 2], inverseBindMatrices=inverse)],
                         nodes=[dict(name="Ring", mesh=0, skin=0), dict(name="Bone", children=[2]), dict(name="Tip")])

    def require(self, *names):
        self.json["extensionsUsed"] = self.json["extensionsRequired"] = list(names)

    def save(self, name):
        path = target / name
        buffer = dict(byteLength=len(self.data))
        self.json["buffers"] = [buffer] + self.json.get("buffers", [])
        if path.suffix == ".gltf":
            buffer["uri"] = "data:application/octet-stream;base64," + base64.b64encode(self.data).decode()
            path.write_text(json.dumps(self.json, separators=(",", ":")) + "\n", newline="\n")
            return
        text = json.dumps(self.json, separators=(",", ":")).encode()
        text += b" " * (-len(text) % 4)
        binary = bytes(self.data) + b"\0" * (-len(self.data) % 4)
        chunks = struct.pack("<II", len(text), 0x4E4F534A) + text + struct.pack("<II", len(binary), 0x004E4942) + binary
        path.write_bytes(struct.pack("<III", 0x46546C67, 2, 12 + len(chunks)) + chunks)


NORMALIZED = {"COLOR_0"}


def write_plain(attributes, indices):
    file = File()
    file.model({name: file.accessor(values, file.view(values.tobytes()), name in NORMALIZED, name == "POSITION") for name, values in attributes.items()},
               file.accessor(indices, file.view(indices.tobytes())))
    file.save("plain.gltf")


def write_draco(name, attributes, indices, level):
    library = ctypes.CDLL(str(next(blender.glob("*/scripts/addons_core/io_scene_gltf2/bf_intern_draco_bridge.dll"))))
    pointer, number = ctypes.c_void_p, ctypes.c_uint32
    library.encoderCreate.restype = pointer
    library.encoderGetByteLength.restype = ctypes.c_uint64
    encoder = pointer(library.encoderCreate(number(len(attributes["POSITION"]))))
    ids = {}
    for semantic, values in attributes.items():
        ids[semantic] = library.encoderSetAttribute(encoder, semantic.encode(), ctypes.c_size_t(COMPONENTS[values.dtype]), KINDS[values.shape[1]].encode(),
                                                    values.tobytes(), ctypes.c_bool(semantic in NORMALIZED))
    library.encoderSetIndices(encoder, ctypes.c_size_t(5123), number(len(indices)), indices.tobytes())
    library.encoderSetCompressionLevel(encoder, number(level))
    library.encoderSetQuantizationBits(encoder, *map(number, (14, 10, 12, 10, 12)))
    library.encoderEncode.restype = ctypes.c_bool
    assert library.encoderEncode(encoder, ctypes.c_uint8(0))
    data = ctypes.create_string_buffer(library.encoderGetByteLength(encoder))
    library.encoderCopy(encoder, data)
    file = File()
    accessors = {semantic: file.accessor(values, None, semantic in NORMALIZED, semantic == "POSITION") for semantic, values in attributes.items()}
    for accessor in accessors.values():
        file.json["accessors"][accessor]["count"] = library.encoderGetEncodedVertexCount(encoder)
    triangles = file.accessor(indices)
    file.model(accessors, triangles, dict(KHR_draco_mesh_compression=dict(bufferView=file.view(data.raw), attributes=ids)))
    file.require("KHR_draco_mesh_compression")
    file.save(name)
    library.encoderRelease(encoder)


def pointer_to(array):
    return array.ctypes.data_as(ctypes.c_void_p)


def encode(function, items, *more):
    """Runs an encoder of meshoptimizer, which writes less than twice its input and a header."""
    result = np.zeros(items.nbytes * 2 + 1024, np.uint8)
    function = getattr(meshopt, function)
    function.restype = ctypes.c_size_t
    size = function(pointer_to(result), ctypes.c_size_t(len(result)), pointer_to(items), *more)
    assert size
    return result[:size].tobytes()


def filtered(name, values, stride, bits, *more):
    result = np.zeros((len(values), stride), np.uint8)
    values = np.ascontiguousarray(values, np.float32)
    getattr(meshopt, "meshopt_encodeFilter" + name)(pointer_to(result), ctypes.c_size_t(len(values)), ctypes.c_size_t(stride), bits, pointer_to(values), *more)
    return result


def write_meshopt(name, extension, attributes, indices, version, compressed=True):
    """Version 0 with quantized positions as gltfpack writes them, or version 1 with floats of fewer bits."""
    file, size = File(), ctypes.c_size_t
    fallback = 0

    def view(data, count, stride, mode, filter_name=None, vertices=True):
        nonlocal fallback
        if not compressed:
            return file.view(data, **(dict(byteStride=stride) if vertices else {}))
        packed = dict(buffer=0, byteStride=stride, count=count, mode=mode)
        if filter_name:
            packed["filter"] = filter_name
        items = np.frombuffer(data, np.uint8).copy()
        if vertices:
            content = encode("meshopt_encodeVertexBufferLevel", items, size(count), size(stride), 2, version)
        else:
            meshopt.meshopt_encodeIndexVersion(1)
            content = encode("meshopt_encodeIndexBuffer" if mode == "TRIANGLES" else "meshopt_encodeIndexSequence", np.frombuffer(data, np.uint16).astype(np.uint32), size(count))
        file.data.extend(b"\0" * (-len(file.data) % 4))
        packed.update(byteOffset=len(file.data), byteLength=len(content))
        file.data.extend(content)
        entry = dict(buffer=1, byteOffset=fallback, byteLength=len(data), extensions={extension: packed})
        if vertices:
            entry["byteStride"] = stride
        fallback += len(data) + -len(data) % 4
        file.json["bufferViews"].append(entry)
        return len(file.json["bufferViews"]) - 1

    count = len(attributes["POSITION"])
    bind, accessors = np.eye(4), {}
    if version == 0:
        low, extent = attributes["POSITION"].min(0), float(np.ptp(attributes["POSITION"], 0).max())
        steps = np.round((attributes["POSITION"] - low) / extent * 16383).astype(np.uint16)
        accessors["POSITION"] = file.accessor(steps, view(np.pad(steps, ((0, 0), (0, 1))).tobytes(), count, 8, "ATTRIBUTES"), limits=True)
        # A skinned mesh ignores its node, so the size goes to the bind matrices.
        bind = np.diag([extent / 16383] * 3 + [1])
        bind[:3, 3] = low
    else:
        positions = filtered("Exp", attributes["POSITION"], 12, 16, 1)
        accessors["POSITION"] = file.accessor(attributes["POSITION"], view(positions.tobytes(), count, 12, "ATTRIBUTES", "EXPONENTIAL"), limits=True)
    if compressed:
        normals = filtered("Oct", np.pad(attributes["NORMAL"], ((0, 0), (0, 1))), 4, 8)
    else:
        normals = np.pad(np.round(attributes["NORMAL"] * 127).astype(np.int8), ((0, 0), (0, 1)))
    accessors["NORMAL"] = file.accessor(np.zeros((count, 3), np.int8), view(normals.tobytes(), count, 4, "ATTRIBUTES", "OCTAHEDRAL"), True)
    uv = np.round(attributes["TEXCOORD_0"] * 65535).astype(np.uint16)
    accessors["TEXCOORD_0"] = file.accessor(uv, view(uv.tobytes(), count, 4, "ATTRIBUTES"), True)
    colors, color_filter = attributes["COLOR_0"], None
    if version == 1:
        colors, color_filter = filtered("Color", colors / 255, 4, 8), "COLOR"
    accessors["COLOR_0"] = file.accessor(attributes["COLOR_0"], view(colors.tobytes(), count, 4, "ATTRIBUTES", color_filter), True)
    accessors["JOINTS_0"] = file.accessor(attributes["JOINTS_0"], view(attributes["JOINTS_0"].tobytes(), count, 4, "ATTRIBUTES"))
    weights = attributes["WEIGHTS_0"]
    accessors["WEIGHTS_0"] = file.accessor(weights, view(weights.tobytes(), count, 16, "ATTRIBUTES"))
    mode = "TRIANGLES" if version == 0 else "INDICES"
    file.model(accessors, file.accessor(indices, view(indices.tobytes(), len(indices), 2, mode, vertices=False)), bind=bind)

    if compressed:
        file.json["buffers"] = [dict(byteLength=fallback, extensions={extension: dict(fallback=True)})]
        file.require(extension, "KHR_mesh_quantization")
    else:
        file.require("KHR_mesh_quantization")
    file.save(name)


def picture(rows=4, columns=4):
    """Flat squares of 2x2 blocks in colors of five bits per channel, which every format can hold."""
    rng = random.Random(4)
    colors = [tuple(rng.randrange(32) for _ in range(3)) for _ in range(9)]
    squares = [[rng.choice(colors) for _ in range(columns)] for _ in range(rows)]
    return [[squares[y // 2][x // 2] for x in range(columns * 2)] for y in range(rows * 2)]


def full(color):
    return tuple(channel << 3 | channel >> 2 for channel in color)


def write_textures(name, extension, images, mime):
    file = File()
    corners = np.array([[0, 0, 0], [1, 0, 0], [1, 1, 0], [0, 1, 0]], np.float32)
    indices = np.array([0, 1, 2, 0, 2, 3], np.uint16)
    uv = np.array([[0, 1], [1, 1], [1, 0], [0, 0]], np.float32)
    attributes = dict(POSITION=file.accessor(corners, file.view(corners.tobytes()), limits=True), TEXCOORD_0=file.accessor(uv, file.view(uv.tobytes())))
    primitive = dict(attributes=attributes, indices=file.accessor(indices, file.view(indices.tobytes())))
    file.json.update(
        scenes=[dict(nodes=list(range(len(images))))], nodes=[dict(name=key, mesh=i, translation=[i * 1.2, 0, 0]) for i, key in enumerate(images)],
        meshes=[dict(name=key, primitives=[dict(primitive, material=i)]) for i, key in enumerate(images)],
        materials=[dict(name=key, pbrMetallicRoughness=dict(baseColorTexture=dict(index=i), metallicFactor=0)) for i, key in enumerate(images)],
        textures=[dict(extensions={extension: dict(source=i)}) for i in range(len(images))],
        images=[dict(name=key, mimeType=mime, bufferView=file.view(content)) for key, content in images.items()])
    file.require(extension)
    file.save(name)


def saved(image, format_name, **options):
    stream = io.BytesIO()
    image.save(stream, format_name, **options)
    return stream.getvalue()


target.mkdir(exist_ok=True)
attributes, indices = ring()
write_plain(attributes, indices)
write_draco("draco.glb", attributes, indices, 7)
write_draco("draco-sequential.glb", attributes, indices, 0)
write_meshopt("quantized.glb", "", attributes, indices, 0, compressed=False)
write_meshopt("meshopt.glb", "EXT_meshopt_compression", attributes, indices, 0)
write_meshopt("meshopt-khr.glb", "KHR_meshopt_compression", attributes, indices, 1)

blocks = picture()
flat = Image.new("RGB", (32, 32))
flat.putdata([full(blocks[y // 4][x // 4]) for y in range(32) for x in range(32)])
(target / "picture.png").write_bytes(saved(flat, "PNG", optimize=True))
write_textures("webp.glb", "EXT_texture_webp", dict(Lossy=saved(flat, "WEBP", quality=90), Lossless=saved(flat, "WEBP", lossless=True)), "image/webp")
rng = random.Random(7)
write_textures("ktx2.glb", "KHR_texture_basisu", {
    "ETC1S": ktx2_writer.etc1s(rng, picture=blocks),
    "UASTC": ktx2_writer.uastc(rng, [[(*full(color), 255) for color in row] for row in blocks], compression.zstd.compress)}, "image/ktx2")

# Files that use all of a format. The tests know the pixels that the reference decoders make of them: libwebp's and Basis Universal's.
(target / "uastc-modes.ktx2").write_bytes(ktx2_writer.uastc(rng))
(target / "etc1s-alpha.ktx2").write_bytes(ktx2_writer.etc1s(rng, 90, 61))
y, x = np.mgrid[0:47, 0:61]
noise = np.random.default_rng(2)
smooth = np.stack([x * 4, y * 5, (x + y) * 2, np.clip((x - 10) * 12, 0, 255)], 2) + np.where(x[..., None] > 40, noise.integers(-30, 30, (47, 61, 4)), 0)
smooth = Image.fromarray(np.clip(smooth, 0, 255).astype(np.uint8), "RGBA")
(target / "lossy-alpha.webp").write_bytes(saved(smooth, "WEBP", quality=60))
(target / "lossless-alpha.webp").write_bytes(saved(smooth, "WEBP", lossless=True, exact=True))
