"""Generate the low-poly skinned robot used by samples/Web."""
import base64
import json
import math
import struct
from pathlib import Path

data = bytearray()
views = []
accessors = []


def accessor(values, kind, component, code, limits=False):
    while len(data) % 4:
        data.append(0)
    offset = len(data)
    for value in values:
        data.extend(struct.pack("<" + code * len(value), *value))
    view = len(views)
    views.append(dict(buffer=0, byteOffset=offset, byteLength=len(data) - offset))
    entry = dict(bufferView=view, componentType=component, type=kind, count=len(values))
    if limits:
        entry.update(min=list(map(min, zip(*values))), max=list(map(max, zip(*values))))
    accessors.append(entry)
    return len(accessors) - 1


def boxes(parts, material):
    positions, normals, joints, weights, indices = [], [], [], [], []
    faces = [
        ((0, 0, 1), [(0, 0, 1), (1, 0, 1), (1, 1, 1), (0, 1, 1)]),
        ((0, 0, -1), [(1, 0, 0), (0, 0, 0), (0, 1, 0), (1, 1, 0)]),
        ((1, 0, 0), [(1, 0, 1), (1, 0, 0), (1, 1, 0), (1, 1, 1)]),
        ((-1, 0, 0), [(0, 0, 0), (0, 0, 1), (0, 1, 1), (0, 1, 0)]),
        ((0, 1, 0), [(0, 1, 1), (1, 1, 1), (1, 1, 0), (0, 1, 0)]),
        ((0, -1, 0), [(0, 0, 0), (1, 0, 0), (1, 0, 1), (0, 0, 1)]),
    ]
    for low, high, joint in parts:
        for normal, corners in faces:
            i = len(positions)
            indices.extend((i + offset,) for offset in (0, 1, 2, 0, 2, 3))
            for corner in corners:
                positions.append(tuple(high[axis] if value else low[axis] for axis, value in enumerate(corner)))
                normals.append(normal)
                joints.append((joint, 0, 0, 0))
                weights.append((1, 0, 0, 0))
    return dict(attributes={
        "POSITION": accessor(positions, "VEC3", 5126, "f", True),
        "NORMAL": accessor(normals, "VEC3", 5126, "f"),
        "JOINTS_0": accessor(joints, "VEC4", 5123, "H"),
        "WEIGHTS_0": accessor(weights, "VEC4", 5126, "f"),
    }, indices=accessor(indices, "SCALAR", 5123, "H"), material=material)


shell = boxes([
    ((-.31, .46, -.2), (.31, 1.18, .2), 0),
    ((-.24, 1.23, -.19), (.24, 1.67, .2), 0),
    ((-.29, 0, -.16), (-.05, .49, .24), 0),
    ((.05, 0, -.16), (.29, .49, .24), 0),
    ((-.48, .47, -.11), (-.34, 1.12, .12), 0),
    ((.32, 1.02, -.1), (.48, 1.58, .12), 1),
], 0)
trim = boxes([
    ((-.19, 1.35, .199), (.19, 1.52, .23), 0),
    ((-.16, .83, .198), (.16, .94, .23), 0),
    ((.32, 1.48, -.12), (.5, 1.69, .14), 1),
], 1)


def translation(x, y, z):
    return (1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, x, y, z, 1)


bind = accessor([translation(0, 0, 0), translation(-.4, -1.08, 0)], "MAT4", 5126, "f")
times = accessor([(0,), (.55,), (1.1,), (1.65,), (2.2,)], "SCALAR", 5126, "f", True)
rotations = accessor([(0, 0, math.sin(a / 2), math.cos(a / 2)) for a in (-.6, .35, -.6, .35, -.6)],
                     "VEC4", 5126, "f")
model = dict(
    asset=dict(version="2.0", generator="Vultured web sample"),
    scene=0,
    scenes=[dict(nodes=[0, 2])],
    nodes=[dict(name="Base", children=[1]), dict(name="Arm", translation=[.4, 1.08, 0]),
           dict(name="Robot", mesh=0, skin=0)],
    meshes=[dict(primitives=[shell, trim])],
    skins=[dict(joints=[0, 1], inverseBindMatrices=bind)],
    materials=[
        dict(pbrMetallicRoughness=dict(baseColorFactor=[.06, .48, .43, 1], metallicFactor=.25, roughnessFactor=.48)),
        dict(pbrMetallicRoughness=dict(baseColorFactor=[.06, .12, .08, 1], metallicFactor=.2, roughnessFactor=.34),
             emissiveFactor=[.1, .6, .23]),
    ],
    animations=[dict(name="Wave", samplers=[dict(input=times, output=rotations)],
                     channels=[dict(sampler=0, target=dict(node=1, path="rotation"))])],
    accessors=accessors,
    bufferViews=views,
    buffers=[dict(byteLength=len(data), uri="data:application/octet-stream;base64," + base64.b64encode(data).decode())],
)
target = Path(__file__).resolve().parents[1] / "samples/Web/Assets/robot.gltf"
target.write_text(json.dumps(model, separators=(",", ":")) + "\n", encoding="utf-8")
