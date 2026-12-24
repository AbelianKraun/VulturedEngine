"""Generate the glTF that shows vertex colors and the material extensions in the Sandbox's materials scene.

Writes samples/Sandbox/Assets/AssetFormats/materials.gltf: one file with its buffer and texture embedded.
"""
import base64
import json
import math
import struct
import zlib
from pathlib import Path

data = bytearray()
views, accessors = [], []


def view(content, target=None):
    while len(data) % 4:
        data.append(0)
    entry = dict(buffer=0, byteOffset=len(data), byteLength=len(content))
    if target:
        entry["target"] = target
    data.extend(content)
    views.append(entry)
    return len(views) - 1


def accessor(values, kind, component=5126, code="f", limits=False, normalized=False, target=34962):
    content = b"".join(struct.pack("<" + code * len(value), *value) for value in values)
    entry = dict(bufferView=view(content, target), componentType=component, type=kind, count=len(values))
    if normalized:
        entry["normalized"] = True
    if limits:
        entry.update(min=list(map(min, zip(*values))), max=list(map(max, zip(*values))))
    accessors.append(entry)
    return len(accessors) - 1


def unit(vector):
    length = math.sqrt(sum(part * part for part in vector)) or 1
    return tuple(part / length for part in vector)


def grid(columns, rows, point):
    """A (columns x rows) sheet. point(u, v) returns a position and a normal."""
    positions, normals, uvs, indices = [], [], [], []
    for row in range(rows + 1):
        for column in range(columns + 1):
            u, v = column / columns, row / rows
            position, normal = point(u, v)
            positions.append(position)
            normals.append(unit(normal))
            uvs.append((u, v))
    for row in range(rows):
        for column in range(columns):
            a = row * (columns + 1) + column
            b = a + columns + 1
            indices += [a, b, a + 1, a + 1, b, b + 1]
    return positions, normals, uvs, indices


def ball(u, v):
    around, down = u * math.tau, v * math.pi
    normal = (math.sin(down) * math.cos(around), math.cos(down), -math.sin(down) * math.sin(around))
    return tuple(part * 0.5 for part in normal), normal


def ring(u, v):
    around, across = u * math.tau, v * math.tau
    normal = (math.cos(across) * math.cos(around), math.cos(across) * math.sin(around), math.sin(across))
    radius = 0.36 + 0.14 * math.cos(across)
    return (radius * math.cos(around), radius * math.sin(around), 0.14 * math.sin(across)), normal


def leaf(u, v):
    x, y = u - 0.5, 0.5 - v
    return (x * 0.9, y, 0.12 * math.sin(u * math.tau)), (-0.12 * math.tau * math.cos(u * math.tau) / 0.9, 0, 1)


def card(u, v):
    return ((u - 0.5) * 0.95, (0.5 - v) * 0.95, 0), (0, 0, 1)


def attributes(shape, columns, rows):
    positions, normals, uvs, indices = grid(columns, rows, shape)
    return (dict(POSITION=accessor(positions, "VEC3", limits=True), NORMAL=accessor(normals, "VEC3"), TEXCOORD_0=accessor(uvs, "VEC2")),
            accessor([(index,) for index in indices], "SCALAR", 5123, "H", target=34963), positions, uvs)


def hue(value):
    return tuple(int(255 * min(1, max(0, abs((value * 6 + offset) % 6 - 3) - 1))) for offset in (0, 4, 2)) + (255,)


def png(width, height, pixel):
    rows = b"".join(b"\0" + b"".join(bytes(pixel(x, y)) for x in range(width)) for y in range(height))

    def chunk(name, content):
        return struct.pack(">I", len(content)) + name + content + struct.pack(">I", zlib.crc32(name + content))
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(rows, 9)) + chunk(b"IEND", b""))


materials, meshes, nodes = [], [], []


def material(name, color, roughness=0.5, metallic=0, extensions=None, **rest):
    entry = dict(name=name, pbrMetallicRoughness=dict(baseColorFactor=[*color, 1], roughnessFactor=roughness, metallicFactor=metallic), **rest)
    if extensions:
        entry["extensions"] = extensions
    materials.append(entry)
    return len(materials) - 1


def part(name, geometry, index, extensions=None):
    primitive = dict(attributes=geometry[0], indices=geometry[1], material=index)
    if extensions:
        primitive["extensions"] = extensions
    meshes.append(dict(name=name, primitives=[primitive]))
    nodes.append(dict(name=name, mesh=len(meshes) - 1, translation=[(len(nodes) - 3) * 1.4, 0.6, 0]))


sphere = attributes(ball, 32, 20)
torus = attributes(ring, 40, 16)
torus[0]["COLOR_0"] = accessor([hue(u) for u, _ in torus[3]], "VEC4", 5121, "B", normalized=True)
sheet = attributes(leaf, 16, 12)
sheet[0]["COLOR_0"] = accessor([(0.12 + 0.75 * v, 0.55 - 0.3 * v, 0.08) for _, v in sheet[3]], "VEC3")
label = attributes(card, 1, 1)
# The card's texture is on the second set, which covers a quarter of the image and is turned and scaled by the material.
label[0]["TEXCOORD_1"] = accessor([(u / 2, v / 2) for u, v in label[3]], "VEC2")

image = png(64, 64, lambda x, y: (235, 160, 40) if x < 32 and y < 32 else (30, 90, 160) if (x // 8 + y // 8) % 2 else (225, 230, 235))
images = [dict(name="Label", mimeType="image/png", bufferView=view(image))]

painted = material("Painted", (1, 1, 1), 0.45)
painted_leaf = material("Painted leaf", (1, 1, 1), 0.7, doubleSided=True)
coat = material("Car paint", (0.55, 0.02, 0.03), 0.55, 0.4, dict(KHR_materials_clearcoat=dict(clearcoatFactor=1, clearcoatRoughnessFactor=0.04)))
midnight = material("Midnight paint", (0.02, 0.05, 0.35), 0.55, 0.4, dict(KHR_materials_clearcoat=dict(clearcoatFactor=1, clearcoatRoughnessFactor=0.04)))
brass = material("Brass", (0.9, 0.62, 0.22), 0.25, 1)
velvet = material("Velvet", (0.12, 0.01, 0.06), 0.95, 0, dict(KHR_materials_sheen=dict(sheenColorFactor=[0.95, 0.35, 0.6], sheenRoughnessFactor=0.35)))
glass = material("Green glass", (1, 1, 1), 0.02, 0, dict(
    KHR_materials_transmission=dict(transmissionFactor=1), KHR_materials_ior=dict(ior=1.45),
    KHR_materials_volume=dict(thicknessFactor=0.8, attenuationColor=[0.25, 0.85, 0.45], attenuationDistance=0.6)))
lamp = material("Lamp", (0.05, 0.05, 0.05), 0.6, 0, dict(KHR_materials_emissive_strength=dict(emissiveStrength=6)), emissiveFactor=[1, 0.45, 0.12])
card_material = material("Label", (1, 1, 1), 0.8, doubleSided=True)
materials[card_material]["pbrMetallicRoughness"]["baseColorTexture"] = dict(index=0, texCoord=1, extensions=dict(
    KHR_texture_transform=dict(scale=[2, 2], rotation=math.radians(-45))))

part("Vertex colors", torus, painted)
part("Double sided", sheet, painted_leaf)
part("Clear coat", sphere, coat, dict(KHR_materials_variants=dict(mappings=[dict(material=midnight, variants=[0]), dict(material=brass, variants=[1])])))
part("Sheen", sphere, velvet)
part("Transmission", sphere, glass)
part("Emissive strength", sphere, lamp)
part("Second UV", label, card_material)
nodes.append(dict(name="Shot", camera=0, translation=[0, 1.6, 6]))
nodes.append(dict(name="Key light", translation=[0, 4, 3], rotation=[-0.38268343, 0, 0, 0.92387953], extensions=dict(KHR_lights_punctual=dict(light=0))))

seconds = accessor([(0,), (1,), (2,), (3,), (4,)], "SCALAR", limits=True, target=None)
turns = accessor([(0, 0, math.sin(angle / 2), math.cos(angle / 2)) for angle in (math.tau * i / 4 for i in range(5))], "VEC4", target=None)

document = dict(
    asset=dict(version="2.0", generator="Vultured tools/gen-material-model.py"),
    extensionsUsed=["KHR_lights_punctual", "KHR_materials_clearcoat", "KHR_materials_emissive_strength", "KHR_materials_ior", "KHR_materials_sheen",
                    "KHR_materials_transmission", "KHR_materials_variants", "KHR_materials_volume", "KHR_texture_transform"],
    extensions=dict(KHR_materials_variants=dict(variants=[dict(name="Midnight"), dict(name="Brass")]),
                    KHR_lights_punctual=dict(lights=[dict(name="Key", type="spot", color=[1, 0.95, 0.85], intensity=120, range=12,
                                                          spot=dict(innerConeAngle=0.4, outerConeAngle=0.8))])),
    scene=0, scenes=[dict(name="Materials", nodes=list(range(len(nodes))))], nodes=nodes, meshes=meshes, materials=materials,
    cameras=[dict(name="Shot", type="perspective", perspective=dict(yfov=0.7, znear=0.1, zfar=100))],
    animations=[dict(name="Turn", channels=[dict(sampler=0, target=dict(node=0, path="rotation"))],
                     samplers=[dict(input=seconds, output=turns, interpolation="LINEAR")])],
    textures=[dict(source=0)], images=images, bufferViews=views, accessors=accessors,
    buffers=[dict(byteLength=len(data), uri="data:application/octet-stream;base64," + base64.b64encode(data).decode())])

target = Path(__file__).parent.parent / "samples/Sandbox/Assets/AssetFormats/materials.gltf"
target.write_text(json.dumps(document, separators=(",", ":")) + "\n", encoding="utf-8", newline="\n")
print(f"{target}: {target.stat().st_size} bytes")
