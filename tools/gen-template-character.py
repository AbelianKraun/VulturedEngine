"""Generate the animated mannequin of the third-person template (templates/third-person-character)."""
import base64
import json
import math
import struct
from pathlib import Path

# name: (parent, position in the parent, [(material, radius, from, to), ...]); metres, facing +Z.
BONES = {
    "Hips": (None, (0, 0.96, 0), [("Suit", 0.125, (-0.07, 0.02, 0), (0.07, 0.02, 0)), ("Dark", 0.105, (0, 0.10, 0), (0, 0.20, 0))]),
    "Chest": ("Hips", (0, 0.24, 0), [("Suit", 0.15, (-0.07, 0.12, 0), (0.07, 0.12, 0)), ("Light", 0.035, (-0.05, 0.15, 0.135), (0.05, 0.15, 0.135))]),
    "Head": ("Chest", (0, 0.34, 0), [("Dark", 0.05, (0, -0.06, 0), (0, 0.02, 0)), ("Suit", 0.115, (0, 0.12, 0), (0, 0.16, 0)),
                                     ("Light", 0.03, (-0.05, 0.15, 0.10), (0.05, 0.15, 0.10))]),
}
for side, x in (("L", 1), ("R", -1)):
    BONES[f"UpperArm.{side}"] = ("Chest", (0.235 * x, 0.17, 0), [("Dark", 0.07, (0, 0, 0), (0, 0, 0)), ("Suit", 0.055, (0.01 * x, -0.07, 0), (0.02 * x, -0.23, 0))])
    BONES[f"Forearm.{side}"] = (f"UpperArm.{side}", (0.02 * x, -0.29, 0), [("Dark", 0.05, (0, 0, 0), (0, 0, 0)), ("Suit", 0.047, (0, -0.07, 0), (0, -0.20, 0)),
                                                                        ("Dark", 0.05, (0, -0.28, 0.01), (0, -0.31, 0.015))])
    BONES[f"Thigh.{side}"] = ("Hips", (0.095 * x, -0.06, 0), [("Dark", 0.085, (0, 0, 0), (0, 0, 0)), ("Suit", 0.075, (0, -0.09, 0), (0, -0.32, 0))])
    BONES[f"Shin.{side}"] = (f"Thigh.{side}", (0, -0.42, 0), [("Dark", 0.065, (0, 0, 0), (0, 0, 0)), ("Suit", 0.058, (0, -0.08, 0), (0, -0.32, 0)),
                                                            ("Dark", 0.055, (0, -0.42, -0.02), (0, -0.42, 0.13))])
MATERIALS = {"Suit": ((0.90, 0.40, 0.10), 0.45, 0.1), "Dark": ((0.05, 0.06, 0.08), 0.6, 0.2), "Light": ((0.55, 0.95, 1.0), 0.3, 0.0)}

data = bytearray()
views = []
accessors = []


def accessor(values, kind, component, code, limits=False):
    while len(data) % 4:
        data.append(0)
    offset = len(data)
    for value in values:
        data.extend(struct.pack("<" + code * len(value), *value))
    views.append(dict(buffer=0, byteOffset=offset, byteLength=len(data) - offset))
    entry = dict(bufferView=len(views) - 1, componentType=component, type=kind, count=len(values))
    if limits:
        entry.update(min=list(map(min, zip(*values))), max=list(map(max, zip(*values))))
    accessors.append(entry)
    return len(accessors) - 1


def capsule(radius, start, end, segments=14, rings=5):
    """Positions, normals and indices of a capsule between two points; a sphere when they are one."""
    axis = [b - a for a, b in zip(start, end)]
    length = math.sqrt(sum(c * c for c in axis))
    up = [c / length for c in axis] if length else [0, 1, 0]
    helper = [1, 0, 0] if abs(up[0]) < 0.9 else [0, 0, 1]
    side = [up[1] * helper[2] - up[2] * helper[1], up[2] * helper[0] - up[0] * helper[2], up[0] * helper[1] - up[1] * helper[0]]
    size = math.sqrt(sum(c * c for c in side))
    side = [c / size for c in side]
    front = [side[1] * up[2] - side[2] * up[1], side[2] * up[0] - side[0] * up[2], side[0] * up[1] - side[1] * up[0]]
    rows = [(-math.pi / 2 + math.pi / 2 * i / rings, start) for i in range(rings + 1)] + [(math.pi / 2 * i / rings, end) for i in range(rings + 1)]
    positions, normals, indices = [], [], []
    for latitude, center in rows:
        for column in range(segments + 1):
            turn = math.tau * column / segments
            normal = [math.cos(latitude) * (math.cos(turn) * s + math.sin(turn) * f) + math.sin(latitude) * u for s, f, u in zip(side, front, up)]
            normals.append(tuple(normal))
            positions.append(tuple(c + n * radius for c, n in zip(center, normal)))
    for row in range(len(rows) - 1):
        for column in range(segments):
            a = row * (segments + 1) + column
            b = a + segments + 1
            indices.extend((a, b, a + 1, a + 1, b, b + 1))
    return positions, normals, indices


names = list(BONES)
nodes, meshes = [], []
for name, (parent, position, parts) in BONES.items():
    primitives = []
    for material in MATERIALS:
        positions, normals, indices = [], [], []
        for _, radius, start, end in (part for part in parts if part[0] == material):
            p, n, i = capsule(radius, start, end)
            indices += [(index + len(positions),) for index in i]
            positions += p
            normals += n
        if positions:
            primitives.append(dict(attributes=dict(POSITION=accessor(positions, "VEC3", 5126, "f", True), NORMAL=accessor(normals, "VEC3", 5126, "f")),
                                   indices=accessor(indices, "SCALAR", 5123, "H"), material=list(MATERIALS).index(material)))
    meshes.append(dict(name=name, primitives=primitives))
    node = dict(name=name, translation=position, mesh=len(meshes) - 1)
    children = [names.index(child) for child in names if BONES[child][0] == name]
    if children:
        node["children"] = children
    nodes.append(node)


def turn(x=0.0, y=0.0, z=0.0):
    """A quaternion from degrees about X, then Y, then Z. Positive X swings a hanging limb back."""
    (sx, cx), (sy, cy), (sz, cz) = ((math.sin(math.radians(a) / 2), math.cos(math.radians(a) / 2)) for a in (x, y, z))
    return (sx * cy * cz - cx * sy * sz, cx * sy * cz + sx * cy * sz, cx * cy * sz - sx * sy * cz, cx * cy * cz + sx * sy * sz)


def clip(name, seconds, pose, steps=24):
    """pose(phase) gives the height of the hips and the rotations of the bones that move."""
    times = accessor([(seconds * i / steps,) for i in range(steps + 1)], "SCALAR", 5126, "f", True)
    poses = [pose(math.tau * i / steps) for i in range(steps + 1)]
    channels, samplers = [], []

    def add(bone, path, values):
        samplers.append(dict(input=times, output=accessor(values, "VEC4" if path == "rotation" else "VEC3", 5126, "f"), interpolation="LINEAR"))
        channels.append(dict(sampler=len(samplers) - 1, target=dict(node=names.index(bone), path=path)))

    add("Hips", "translation", [(0, BONES["Hips"][1][1] + height, 0) for height, _ in poses])
    # Every clip drives every bone, so a blend never mixes in a bone's rest pose.
    for bone in names:
        add(bone, "rotation", [rotations.get(bone, turn()) for _, rotations in poses])
    return dict(name=name, channels=channels, samplers=samplers)


def idle(p):
    breath = math.sin(p)
    rotations = {"Chest": turn(x=1.2 * breath), "Head": turn(x=-1.2 * breath, y=4 * math.sin(p)), "Hips": turn()}
    for side, x in (("L", 1), ("R", -1)):
        rotations |= {f"UpperArm.{side}": turn(x=1.5 * breath, z=6 * x), f"Forearm.{side}": turn(x=-12), f"Thigh.{side}": turn(x=-2, z=2 * x), f"Shin.{side}": turn(x=4)}
    return 0.004 * breath, rotations


def gait(stride, lift, arm, elbow, lean, bounce, drop):
    def pose(p):
        rotations = {"Hips": turn(x=lean, y=5 * math.sin(p)), "Chest": turn(x=lean * 0.5, y=-10 * math.sin(p)), "Head": turn(x=-lean * 1.4, y=5 * math.sin(p))}
        for side, x, phase in (("L", 1, p), ("R", -1, p + math.pi)):
            swing = math.sin(phase)
            # The knee folds while the thigh comes forward, so the foot clears the ground.
            rotations |= {f"Thigh.{side}": turn(x=-stride * swing - lean - 4), f"Shin.{side}": turn(x=6 + lift * max(0, math.cos(phase)) ** 1.3),
                          f"UpperArm.{side}": turn(x=arm * swing, z=5 * x), f"Forearm.{side}": turn(x=-elbow - 8 * max(0, -swing))}
        return bounce * math.cos(2 * p) - drop, rotations
    return pose


def jump(p):
    sway = 2 * math.sin(p)
    rotations = {"Hips": turn(x=6), "Chest": turn(x=4), "Head": turn(x=-8)}
    for side, x, thigh, shin in (("L", 1, -48, 62), ("R", -1, -8, 38)):
        rotations |= {f"UpperArm.{side}": turn(x=-18 + sway, z=42 * x), f"Forearm.{side}": turn(x=-38), f"Thigh.{side}": turn(x=thigh + sway), f"Shin.{side}": turn(x=shin)}
    return 0, rotations


animations = [
    clip("Idle", 2.6, idle), clip("Walk", 1.05, gait(27, 48, 24, 14, 2, 0.012, 0.02)),
    clip("Run", 0.68, gait(46, 88, 44, 74, 9, 0.03, 0.05)), clip("Jump", 0.9, jump),
]
model = dict(
    asset=dict(version="2.0", generator="Vultured gen-template-character.py"), scene=0,
    scenes=[dict(nodes=[names.index("Hips")])], nodes=nodes, meshes=meshes, animations=animations,
    materials=[dict(name=name, pbrMetallicRoughness=dict(baseColorFactor=[*color, 1], roughnessFactor=roughness, metallicFactor=metallic),
                    **(dict(emissiveFactor=color) if name == "Light" else {})) for name, (color, roughness, metallic) in MATERIALS.items()],
    accessors=accessors, bufferViews=views, buffers=[dict(byteLength=len(data), uri="data:application/octet-stream;base64," + base64.b64encode(data).decode())])
output = Path(__file__).parents[1] / "templates/third-person-character/Assets/Mannequin.gltf"
output.write_text(json.dumps(model, separators=(",", ":")) + "\n", encoding="utf-8", newline="\n")
print(f"{output}: {output.stat().st_size // 1024} KB")
