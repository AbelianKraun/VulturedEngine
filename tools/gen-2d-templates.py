"""Draw the art and write the assets, prefab and scene of the 2D templates (templates/2d-platformer and templates/2d-empty).

    python tools/gen-2d-templates.py

It needs Pillow. The same script always writes the same files: every GUID and node ID comes from a name. The scripts,
template.json, the project files and preview.png of the templates are written by hand and stay as they are.
"""
import base64
import json
import math
import random
import uuid
from pathlib import Path

from PIL import Image, ImageDraw

TEMPLATES = Path(__file__).resolve().parent.parent / "templates"
CELL = 16  # pixels of art that make one world unit, and one tile


def guid(name):
    return str(uuid.uuid5(uuid.UUID("5f0c7d5e-2d2d-4d2d-8d2d-2d2d2d2d2d2d"), name))


def rgb(text, alpha=255):
    return (int(text[0:2], 16), int(text[2:4], 16), int(text[4:6], 16), alpha)


# ---------------------------------------------------------------- the palette

INK = rgb("171022")
STONE = [rgb("2a2038"), rgb("3b2d4b"), rgb("4d3c5e"), rgb("665277")]
MOSS = [rgb("1d4a48"), rgb("2f7a5c"), rgb("55a86a"), rgb("9ad67d")]
BRICK = [rgb("1d1629"), rgb("2a2139"), rgb("342a46"), rgb("403554")]
WOOD = [rgb("3a2230"), rgb("6b3f3a"), rgb("96603f"), rgb("c08a52")]
BRASS = [rgb("4b2f3a"), rgb("8a5a3c"), rgb("c78e48"), rgb("f0c877")]
FLAME = {"r": rgb("d8482f"), "o": rgb("ff8a30"), "y": rgb("ffd257"), "w": rgb("fff6cf")}
THORN = [rgb("3b1636"), rgb("7a2450"), rgb("c43a5e"), rgb("ff8f86")]
LEAF = [rgb("16343f"), rgb("1f4f50"), rgb("2f7361"), rgb("4d9b6d")]
CLEAR = (0, 0, 0, 0)


def blank(width, height, color=CLEAR):
    return Image.new("RGBA", (width, height), color)


def outlined(image, color=INK):
    """The image with every transparent pixel beside an opaque one filled in."""
    result = image.copy()
    for y in range(image.height):
        for x in range(image.width):
            if image.getpixel((x, y))[3]:
                continue
            near = ((x - 1, y), (x + 1, y), (x, y - 1), (x, y + 1))
            if any(0 <= a < image.width and 0 <= b < image.height and image.getpixel((a, b))[3] for a, b in near):
                result.putpixel((x, y), color)
    return result


def ascii_art(rows, colors):
    image = blank(max(map(len, rows)), len(rows))
    for y, row in enumerate(rows):
        for x, letter in enumerate(row):
            if letter in colors:
                image.putpixel((x, y), colors[letter])
    return image


# ---------------------------------------------------------------- tiles

N, NE, E, SE, S, SW, W, NW = (1 << bit for bit in range(8))


def blob_masks():
    """The 47 neighbourhoods of a Blob47 rule in the order of its slots: a corner counts only between two connected sides."""
    corners = ((NE, N, E), (SE, S, E), (SW, S, W), (NW, N, W))
    return sorted({mask for mask in range(256) if all(not mask & corner or mask & a and mask & b for corner, a, b in corners)})


def cobbles(seed=11, count=6):
    """A 16 x 16 square of rounded stones that repeats without a seam."""
    pick = random.Random(seed)
    centres = []
    while len(centres) < count:
        point = (pick.uniform(0, CELL), pick.uniform(0, CELL))
        if all(math.dist(point, wrapped(point, other)) > 5.2 for other in centres):
            centres.append(point)
    image = blank(CELL, CELL)
    for y in range(CELL):
        for x in range(CELL):
            near = sorted((math.dist((x, y), wrapped((x, y), centre)), wrapped((x, y), centre)) for centre in centres)
            gap = near[1][0] - near[0][0]
            up = (x - near[0][1][0]) + (y - near[0][1][1])
            shade = 0 if gap < 1.1 else 2 if up < -2.2 else 1
            image.putpixel((x, y), STONE[shade])
    return image


def wrapped(point, other):
    """The copy of `other` nearest to `point` when the square repeats."""
    return tuple(o + round((p - o) / CELL) * CELL for p, o in zip(point, other))


def bricks():
    image = blank(CELL, CELL)
    for y in range(CELL):
        for x in range(CELL):
            row = y // 4
            along = (x + 4 * (row % 2)) % 8
            shade = 0 if y % 4 == 3 or along == 7 else 2 if y % 4 == 0 else 1
            image.putpixel((x, y), BRICK[shade])
    return image


GRASS = [4, 5, 4, 3, 4, 4, 5, 6, 5, 4, 3, 3, 4, 5, 5, 4]


def ground_tile(mask, fill, grass):
    image = fill.copy()
    last = CELL - 1
    for i in range(CELL):
        if not mask & S:
            image.putpixel((i, last), INK)
            image.putpixel((i, last - 1), STONE[0] if grass else BRICK[0])
        for side, edge, rim in ((W, 0, 1), (E, last, last - 1)):
            if not mask & side:
                image.putpixel((edge, i), INK)
                image.putpixel((rim, i), STONE[3 if side == W else 0] if grass else BRICK[2])
    if grass:
        if not mask & N:
            for x in range(CELL):
                for y in range(GRASS[x]):
                    image.putpixel((x, y), MOSS[3 if y == 0 else 2 if y == 1 or x % 5 == 0 and y < 4 else 1 if y < GRASS[x] - 1 else 0])
        for side, corner, x0 in ((W, NW, 0), (E, NE, last)):
            # Moss hangs round the corner where the ground steps down.
            if mask & N and mask & side and not mask & corner:
                for x, y in ((0, 0), (1, 0), (2, 0), (0, 1), (1, 1), (0, 2)):
                    image.putpixel((abs(x0 - x), y), MOSS[2 if y == 0 else 1])
    elif not mask & N:
        for x in range(CELL):
            image.putpixel((x, 0), INK)
            image.putpixel((x, 1), BRICK[2])
    for up, side, x0, y0 in ((N, W, 0, 0), (N, E, last, 0), (S, W, 0, last), (S, E, last, last)):
        if not mask & up and not mask & side:
            for x, y in ((0, 0), (1, 0), (0, 1)):
                image.putpixel((abs(x0 - x), abs(y0 - y)), CLEAR)
    return image


def slope_tile(fill, rises):
    image = blank(CELL, CELL)
    for y in range(CELL):
        for x in range(CELL):
            depth = (x if rises else CELL - 1 - x) - (CELL - 1 - y)
            if depth < 0:
                continue
            thick = GRASS[x] + 1
            image.putpixel((x, y), fill.getpixel((x, y)) if depth >= thick else MOSS[3 if depth == 0 else 2 if depth < 3 else 1 if depth < thick - 1 else 0])
    return image


def plank_tile(mask):
    """mask as in an Edge16 rule: 2 is a plank on the right and 8 one on the left."""
    image = blank(CELL, CELL)
    for x in range(CELL):
        for y, shade in enumerate((3, 2, 2, 1, 0)):
            image.putpixel((x, y), WOOD[shade])
        if x % 8 == 7:
            for y in (1, 2, 3):
                image.putpixel((x, y), WOOD[1])
    draw = ImageDraw.Draw(image)
    for open_end, x, brace in ((not mask & 8, 0, (3, 5, 3, 9, 7, 5)), (not mask & 2, 15, (12, 5, 12, 9, 8, 5))):
        if open_end:
            draw.line((x, 0, x, 4), fill=WOOD[0])
            draw.line(brace[:4], fill=WOOD[1])
            draw.line((*brace[2:4], *brace[4:]), fill=WOOD[0])
    return image


def small_plants():
    greens = {"a": MOSS[1], "b": MOSS[2], "c": MOSS[3], "s": MOSS[0], "p": rgb("d98bd0"), "q": rgb("ffd9f2"), "u": rgb("7fc7ff"), "v": rgb("e4f6ff"),
              "k": rgb("6b4a78"), "l": rgb("9a78a4"), "m": rgb("57b7c9"), "n": rgb("b8f2ee")}
    plants = {
        "tuft0": ["....c.......c...", ".c..b..c...cb.c.", ".bc.ab.b.c.ba.b.", "..ababab.babab.."],
        "tuft1": ["......c.........", "..c..cb..c......", "..bc.ba.cb..c...", "...abababab.b..."],
        "flower0": ["...p............", "..pqp.......p...", "...p.......pqp..", "...a..c.....p...", "...ab.b.c...a...", "..cab.abb..ba...", "...babab.b.ab..."],
        "flower1": [".........u......", "........uvu.....", "..u......u......", ".uvu..c..a......", "..u...b..ab.c...", "..ab.cab.a.cb...", "..abab.ababab..."],
        "mushroom": ["......mmm.......", ".....mnnmm......", "....mmmmnmm.....", ".......ll...mm..", ".......lk..mnmm.", ".......lk...lk..", ".......lk...lk.."],
        "pebbles": ["....ll..........", "...lkkk....ll...", "..lkkkks..lkks.."],
    }
    for name, rows in plants.items():
        image = blank(CELL, CELL)
        image.alpha_composite(ascii_art(rows, greens), (0, CELL - len(rows)))
        yield name, image


def tiles():
    stone, brick = cobbles(), bricks()
    regions = {}
    for slot, mask in enumerate(blob_masks()):
        regions[f"ground/{slot}"] = ground_tile(mask, stone, grass=True)
        regions[f"wall/{slot}"] = ground_tile(mask, brick, grass=False)
    gem = ascii_art(["..n..", ".nmn.", "nmmsm", ".mms.", "..s.."], {"n": rgb("b8f2ee"), "m": rgb("57b7c9"), "s": rgb("2b6b88")})
    bone = ascii_art(["l....l", "llllll", "l....k"], {"l": rgb("b9a7b5"), "k": rgb("8d7b93")})
    for name, extra, at in (("gem", gem, (5, 6)), ("bone", bone, (5, 7))):
        regions[f"ground/{name}"] = stone.copy()
        regions[f"ground/{name}"].alpha_composite(extra, at)
    worn = brick.copy()
    for x, y in ((3, 4), (4, 4), (5, 4), (4, 5), (5, 5), (11, 8), (12, 8), (13, 8), (12, 9), (13, 9)):
        worn.putpixel((x, y), BRICK[0])
    regions["wall/worn"] = worn
    regions["slope/up"] = slope_tile(stone, rises=True)
    regions["slope/down"] = slope_tile(stone, rises=False)
    for mask in range(16):
        regions[f"plank/{mask}"] = plank_tile(mask)
    regions.update((f"plant/{name}", image) for name, image in small_plants())
    return regions


# ---------------------------------------------------------------- the lantern and the things it meets

def lantern(bob=0, legs=((8, 0), (14, 0)), look=0, blink=False, cap=0):
    """The hero, 24 x 28 with its feet on the last row. `legs` are the left edge and the lift of each foot."""
    image = blank(24, 28)
    draw = ImageDraw.Draw(image)
    floor = 26

    def box(x0, y0, x1, y1, color):
        draw.rectangle((x0, floor - y1, x1, floor - y0), fill=color)

    body = 5 + bob
    for x, lift in legs:
        box(x, lift, x + 1, body, BRASS[0])
        box(x, lift, x + 2, lift + 1, BRASS[1])
    box(6, body, 17, body + 1, BRASS[1])
    box(6, body + 1, 17, body + 1, BRASS[2])
    for y in range(9):
        for x in range(7, 17):
            away = math.dist((x, y * 1.1), (11.5 + look, 3))
            draw.point((x, floor - (body + 2 + y)), FLAME["w" if away < 2.4 else "y" if away < 4.8 else "o"])
    box(6, body + 2, 6, body + 10, BRASS[1])
    box(17, body + 2, 17, body + 10, BRASS[1])
    for x in (10 + look, 14 + look):
        box(x, body + 5, x, body + 5 if blink else body + 7, INK)
    box(11 + look, body + 3, 13 + look, body + 3, FLAME["r"])
    top = body + 11 + cap
    box(5, top, 18, top, BRASS[3])
    box(6, top + 1, 17, top + 1, BRASS[2])
    box(8, top + 2, 15, top + 2, BRASS[1])
    box(10, top + 3, 10, top + 4, BRASS[2])
    box(13, top + 3, 13, top + 4, BRASS[2])
    box(11, top + 5, 12, top + 5, BRASS[3])
    return outlined(image)


def hero():
    frames = {"idle/0": lantern(look=1), "idle/1": lantern(look=1, cap=0, bob=-1), "idle/blink": lantern(look=1, blink=True)}
    # One stride: a foot swings forward through the air while the other goes back on the ground.
    stride = (((5, 1), (16, 0)), ((8, 2), (14, 0)), ((12, 2), (11, 0)), ((16, 0), (6, 0)), ((14, 0), (8, 2)), ((11, 0), (12, 2)))
    for index, legs in enumerate(stride):
        frames[f"run/{index}"] = lantern(bob=(0, 1, 1, 0, 1, 1)[index], legs=legs, look=2)
    frames["jump"] = lantern(bob=0, legs=((7, 0), (14, 2)), look=2)
    frames["fall"] = lantern(bob=0, legs=((6, 2), (16, 2)), look=2, cap=1)
    return frames


FLAMES = [
    ["....o....", "....oo...", "...ooo...", "..ooyoo..", "..oyyoo..", ".ooyyyoo.", ".oyywyyo.", ".oywwwyo.", ".oywwwyo.", "..oyyyo..", "...ooo..."],
    [".........", "...o.....", "...oo....", "...oyo...", "..oyyoo..", ".ooyyyoo.", ".oyywyyo.", ".oywwwyo.", ".oywwwyo.", "..oyyyo..", "...ooo..."],
    [".........", ".....o...", "....oo...", "..ooyo...", ".ooyyoo..", ".oyyyyoo.", ".oyywyyo.", ".oywwwyo.", ".oywwwyo.", "..oyyyo..", "...ooo..."],
]


def ember():
    frames = {}
    for index, rows in enumerate(FLAMES):
        image = blank(16, 16)
        image.alpha_composite(ascii_art(rows, FLAME), (3, 3))
        frames[f"glow/{index}"] = image
    for index, reach in enumerate((3, 5, 7)):
        image = blank(16, 16)
        for step in range(8):
            angle = step * math.pi / 4
            x, y = 7.5 + math.cos(angle) * reach, 7.5 + math.sin(angle) * reach
            image.putpixel((round(x), round(y)), FLAME["wyo"[index]])
            if index < 2:
                image.putpixel((round(7.5 + math.cos(angle) * (reach - 1)), round(7.5 + math.sin(angle) * (reach - 1))), FLAME["yo"[index]])
        frames[f"spark/{index}"] = image
    return frames


def lamp_head(draw, x, y, flame):
    """A lamp whose glass is 6 x 7 with its top left corner at (x, y)."""
    draw.rectangle((x - 1, y - 2, x + 6, y - 1), fill=BRASS[2])
    draw.rectangle((x + 1, y - 3, x + 4, y - 3), fill=BRASS[1])
    draw.rectangle((x - 1, y, x + 6, y + 6), fill=BRASS[1])
    draw.rectangle((x, y, x + 5, y + 6), fill=rgb("2b3350") if flame is None else FLAME["o"])
    draw.rectangle((x - 1, y + 7, x + 6, y + 7), fill=BRASS[1])
    if flame is None:
        draw.point((x + 1, y + 1), rgb("7f8fb8"))
    else:
        draw.rectangle((x + 1, y + 2 - flame, x + 4, y + 6), fill=FLAME["y"])
        draw.rectangle((x + 2, y + 3, x + 3, y + 5), fill=FLAME["w"])


def lamps():
    frames = {}
    for name, flame in (("post/off", None), ("post/0", 0), ("post/1", 1)):
        image = blank(16, 44)
        draw = ImageDraw.Draw(image)
        draw.rectangle((7, 13, 8, 42), fill=BRASS[1])
        draw.line((7, 13, 7, 42), fill=BRASS[2])
        draw.rectangle((5, 38, 10, 40), fill=BRASS[1])
        draw.rectangle((4, 41, 11, 43), fill=BRASS[0])
        draw.rectangle((6, 24, 9, 24), fill=BRASS[3])
        lamp_head(draw, 5, 4, flame)
        frames[name] = outlined(image)
    for name, flame in (("hang/0", 0), ("hang/1", 1)):
        image = blank(16, 28)
        draw = ImageDraw.Draw(image)
        for y in range(0, 14, 3):
            draw.line((7 + y % 2, y, 7 + y % 2, y + 1), fill=BRASS[1])
        lamp_head(draw, 5, 17, flame)
        frames[name] = outlined(image)
    return frames


def beacon():
    """The goal: a stone bowl on a pillar, dark and then burning."""
    frames = {}
    for name, flame in (("dark", None), ("lit/0", 0), ("lit/1", 1), ("lit/2", 2)):
        image = blank(48, 72)
        draw = ImageDraw.Draw(image)
        for x0, y0, x1, y1, shade in ((8, 66, 39, 71, 1), (12, 61, 35, 65, 2), (17, 40, 30, 60, 1), (17, 40, 20, 60, 2), (14, 37, 33, 39, 3),
                                      (10, 31, 37, 36, 2), (7, 28, 40, 30, 3)):
            draw.rectangle((x0, y0, x1, y1), fill=STONE[shade])
        for y in (46, 53):
            draw.line((17, y, 30, y), fill=STONE[0])
        draw.rectangle((22, 47, 25, 52), fill=rgb("57b7c9") if flame is not None else STONE[0])
        if flame is None:
            draw.rectangle((13, 26, 34, 27), fill=STONE[0])
            for x in (15, 20, 26, 31):
                draw.rectangle((x, 25, x + 2, 26), fill=WOOD[0])
        else:
            fire = ascii_art(FLAMES[flame], FLAME).resize((27, 33), Image.NEAREST).crop((0, 0, 27, 29))
            image.alpha_composite(fire, (11, 0))
            draw.rectangle((7, 28, 40, 30), fill=STONE[3])
        frames[name] = outlined(image)
    return frames


def crate():
    image = blank(CELL, CELL, WOOD[2])
    draw = ImageDraw.Draw(image)
    for y in (5, 10):
        draw.line((2, y, 13, y), fill=WOOD[1])
    draw.line((3, 12, 12, 3), fill=WOOD[1], width=3)
    draw.line((3, 12, 12, 3), fill=WOOD[3])
    draw.rectangle((1, 1, 14, 14), outline=WOOD[3])
    draw.rectangle((2, 2, 13, 13), outline=WOOD[1])
    draw.rectangle((0, 0, 15, 15), outline=WOOD[0])
    for corner in ((2, 2), (13, 2), (2, 13), (13, 13)):
        draw.point(corner, BRASS[3])
    return image


def thorns():
    """Thorns that repeat from left to right."""
    image = blank(CELL, CELL)
    for base, width, height in ((1.5, 2.6, 9), (6.5, 3.4, 14), (11, 2.8, 10), (14.8, 2.2, 7)):
        for y in range(height):
            half = width * (1 - y / height)
            for x in range(-4, 24):
                offset = x + 0.5 - base - y * 0.06
                if abs(offset) <= half:
                    shade = 3 if y > height - 3 else 2 if offset < -half * 0.2 else 1
                    image.putpixel((x % CELL, CELL - 1 - y), THORN[shade])
    for x in range(CELL):
        for y in range(2 + (x * 5 % 3 == 0)):
            image.putpixel((x, CELL - 1 - y), THORN[0])
    return image


def foliage(size, blobs, seed):
    """Round clumps of leaves lit from the upper left."""
    image = blank(*size)
    pick = random.Random(seed)
    for tone, (dx, dy, shrink) in enumerate(((0, 0, 0), (-0.5, -1, 1.6), (-1.6, -2.6, 4.4), (-2.8, -4.6, 7.6))):
        for x, y, radius in blobs:
            for py in range(size[1]):
                for px in range(size[0]):
                    ragged = pick.uniform(-0.9, 0.9)
                    if math.dist((px, py), (x + dx, y + dy)) < radius - shrink + ragged:
                        image.putpixel((px, py), LEAF[tone])
    return image


def scenery():
    pictures = {}
    for name, size, trunk, blobs in (
            ("tree/tall", (64, 88), (31, 40, 5), ((32, 20, 17), (18, 32, 13), (46, 33, 14), (32, 38, 15))),
            ("tree/small", (44, 56), (21, 26, 3), ((22, 15, 13), (13, 23, 10), (31, 24, 10)))):
        image = blank(*size)
        draw = ImageDraw.Draw(image)
        x, top, width = trunk
        for y in range(top, size[1]):
            spread = max(0, y - size[1] + 5) // 2
            draw.line((x - width // 2 - spread, y, x + width // 2 + spread, y), fill=WOOD[0])
            draw.point((x - width // 2 - spread, y), WOOD[1])
        draw.line((x, top + 12, x - size[0] // 5, top), fill=WOOD[0], width=2)
        draw.line((x, top + 16, x + size[0] // 5, top + 2), fill=WOOD[0], width=2)
        image.alpha_composite(foliage(size, blobs, seed=len(name)))
        pictures[name] = image
    pictures["bush"] = foliage((36, 20), ((10, 14, 8), (20, 11, 10), (28, 15, 7)), seed=3)
    # Posts and an arrow that points to the right.
    image = blank(20, 22)
    draw = ImageDraw.Draw(image)
    draw.rectangle((8, 10, 10, 21), fill=WOOD[1])
    draw.polygon(((2, 2), (14, 2), (18, 6), (14, 10), (2, 10)), fill=WOOD[2])
    draw.line((2, 2, 14, 2), fill=WOOD[3])
    draw.line((5, 6, 12, 6), fill=WOOD[0])
    draw.line((10, 4, 12, 6, 10, 8), fill=WOOD[0])
    pictures["sign"] = outlined(image)
    return pictures


# ---------------------------------------------------------------- backdrops

BAYER = (0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5)


def sky():
    """A dithered dusk, 25 units high. Its middle is in the middle of the screen."""
    stops = [(0, "141233"), (110, "1f1c4a"), (170, "3d2c66"), (215, "7a3f7a"), (250, "c75f7c"), (280, "f39a72"), (310, "ffd08a"), (400, "ffd08a")]
    image = blank(160, 400)
    for y in range(400):
        below = next(index for index, stop in enumerate(stops) if stop[0] >= y and index)
        (y0, dark), (y1, light) = stops[below - 1], stops[below]
        share = (y - y0) / (y1 - y0) * 5
        for x in range(160):
            step = min(5, int(share) + (share % 1 > (BAYER[y % 4 * 4 + x % 4] + 0.5) / 16)) / 5
            image.putpixel((x, y), tuple(round(a + (b - a) * step) for a, b in zip(rgb(dark), rgb(light))))
    pick = random.Random(5)
    for _ in range(46):
        image.putpixel((pick.randrange(160), int(pick.random() ** 1.6 * 205)), rgb(pick.choice(("fff3d6", "b9b4f0", "8a84c9"))))
    return image


def moon():
    image = blank(40, 40)
    draw = ImageDraw.Draw(image)
    draw.ellipse((4, 4, 35, 35), fill=rgb("ffe9c4"))
    draw.ellipse((5, 4, 35, 33), fill=rgb("fff6e0"))
    for x, y, r in ((13, 13, 4), (24, 20, 5), (15, 26, 3), (27, 11, 2)):
        draw.ellipse((x - r, y - r, x + r, y + r), fill=rgb("f3d9b8"))
    return image


def ridge(width, height, waves, colors, rough=0, seed=0):
    """A mountain line that repeats: `waves` are (turns across the image, height, phase)."""
    image = blank(width, height)
    pick = random.Random(seed)
    middle = max(sum(wave[1] for wave in waves) + rough, 1)
    for x in range(width):
        top = middle + sum(size * math.sin(2 * math.pi * turns * x / width + phase) for turns, size, phase in waves) + pick.uniform(-rough, rough)
        for y in range(max(0, round(top)), height):
            depth = y - top
            image.putpixel((x, y), colors[0 if depth < 2 else 1 if depth < 26 or depth < 40 and (x + y) % 2 else 2])
    return image


def clouds():
    image = blank(320, 48)
    pick = random.Random(8)
    for x, y, length in ((30, 14, 58), (128, 30, 80), (236, 10, 46), (262, 36, 70)):
        for _ in range(length):
            at, lift = pick.uniform(-1, 1), pick.uniform(0, 1)
            radius = (1 - abs(at)) * 7 + 1
            for py in range(48):
                for px in range(round(x + at * length / 2 - radius), round(x + at * length / 2 + radius) + 1):
                    if math.dist((px, py * 1.6), (x + at * length / 2, (y - lift * radius) * 1.6)) < radius and py <= y:
                        image.putpixel((px % 320, py), rgb("e58a86" if py > y - 2 else "b7608a"))
    return image


def woods():
    """Two rows of dark trees that repeat."""
    image = blank(320, 200)
    pick = random.Random(21)
    for color, base, count, tall in ((rgb("2b2350"), 74, 22, 46), (rgb("1d1a3c"), 92, 17, 52)):
        for index in range(count):
            x, height = index * 320 / count + pick.uniform(-6, 6), tall * pick.uniform(0.7, 1.1)
            for y in range(200):
                up = base - y
                # Fir trees: branches in steps of nine pixels, on solid ground below.
                half = 400 if up < 0 else (1 - up / height) * 11 * (0.62 + 0.38 * (1 - (up % 9) / 9))
                if up >= height:
                    continue
                for px in range(round(x - min(half, 12)), round(x + min(half, 12)) + 1):
                    image.putpixel((px % 320, y), color)
        ImageDraw.Draw(image).rectangle((0, base + 6, 320, 200), fill=color)
    return image


# ---------------------------------------------------------------- files

class Project:
    """One template folder and the assets this script writes into it."""

    def __init__(self, name):
        self.name, self.assets = name, TEMPLATES / name / "Assets"

    def key(self, asset):
        return "guid:" + guid(f"{self.name}/{asset}")

    def meta(self, asset, **settings):
        self.write(asset + ".meta", {"guid": guid(f"{self.name}/{asset}"), "settings": settings})

    def write(self, asset, data):
        path = self.assets / asset
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8", newline="\n")

    def picture(self, asset, image, repeat=False, **more):
        path = self.assets / asset
        path.parent.mkdir(parents=True, exist_ok=True)
        image.save(path, optimize=True)
        # Pixel art: no filter, no mipmaps and no block compression.
        self.meta(asset, lossless=True, filter="Point", wrap="Repeat" if repeat else "Clamp", mipmaps=False, **more)

    def sheet(self, asset, pictures, pivot=(0.5, 0), clips=None, width=256):
        """Packs named pictures in rows. The importer adds the margin that keeps neighbours from bleeding in."""
        x = y = row = 0
        places = {}
        for name, picture in pictures.items():
            if x + picture.width > width:
                x, y, row = 0, y + row, 0
            places[name] = (x, y)
            x, row = x + picture.width, max(row, picture.height)
        image = blank(width if y else x, y + row)
        for name, place in places.items():
            image.paste(pictures[name], place)
        sprites = {"regions": [{"name": name, "x": places[name][0], "y": places[name][1], "width": picture.width, "height": picture.height, "pivot": xy(*pivot)}
                               for name, picture in pictures.items()], "extrude": 1, "padding": 1}
        if clips:
            sprites["clips"] = clips
        self.picture(asset, image, sprites=sprites)

    def scene(self, nodes, **more):
        path = TEMPLATES / self.name / "Scenes" / "Main.scene.json"
        path.parent.mkdir(parents=True, exist_ok=True)
        document = {"version": 4, "root": {"name": "Root", "id": guid(f"{self.name}/Root"), "children": nodes}, **more}
        path.write_text(json.dumps(document, indent=2) + "\n", encoding="utf-8", newline="\n")


def xy(x, y):
    return {"x": x, "y": y}


def xyz(x, y, z):
    return {"x": x, "y": y, "z": z}


def clip(name, frames, seconds, loop="Loop"):
    return {"name": name, "loop": loop, "frames": [{"region": frame, "duration": seconds} for frame in frames]}


# How the numbers of the scene format read.
STATIC, DYNAMIC = 0, 1
BOX, CIRCLE = 0, 1
POINT_LIGHT, GLOBAL_LIGHT = 0, 2
SPRITE_SHAPE, TILEMAP_SHAPE = 0, 1
TILED = 2
LABEL, CENTRE = 4, 2
FLAT_COLOURS = {"toneMapping": 1, "fxaa": False, "vignette": 0, "filmGrain": 0}


def rendering(sprite_lighting, bloom=0.0):
    """Shows the colours of the art as drawn: exposure 1 and no curve."""
    return {"exposure": 1, "bloomStrength": bloom, "godRayStrength": 0, "lensFlareStrength": 0, "spriteLighting": sprite_lighting, "postProcessing": FLAT_COLOURS}


# ---------------------------------------------------------------- the platformer

GROUND, SLOPE_UP, SLOPE_DOWN, PLANK, WALL, GRASS_TILE, FLOWERS, MUSHROOM, PEBBLES = range(1, 10)
WIDTH, HEIGHT = 92, 18
SCREEN_MIDDLE = 180 / CELL / 2   # the height of the camera on low ground

THORN_PITS = ((24, 26, 1), (48, 51, 1), (72, 77, 1))   # first and last column, height of the bottom
LAMP_HOUSE = (42, 61)
EMBERS = [(6, 5.6), (7, 5.6), (13, 5.7), (14.5, 6.4), (16, 5.7), (24, 6.0), (25.5, 6.6), (27, 6.0), (31.7, 6.7), (33, 6.7), (34.3, 6.7),
          (46, 3.7), (50, 6.0), (56, 5.8), (60, 3.7), (69.5, 6.8), (74, 8.0), (76.5, 9.0)]


def level():
    """The tile of each cell of a layer as {(x, y): tile}."""
    ground, wall, plants = {}, {}, {}

    def fill(layer, x0, x1, y0, y1, tile):
        for x in range(x0, x1 + 1):
            for y in range(y0, y1 + 1):
                layer[x, y] = tile

    # Columns from left to right: first, last, height of the ground. It goes far down for tall windows.
    for x0, x1, top in ((0, 10, 3), (11, 11, 4), (12, 17, 5), (18, 18, 4), (19, 23, 3), (24, 26, 1), (27, 39, 3), (40, 40, 4), (41, 47, 3), (48, 51, 1), (52, 65, 3), (66, 66, 4), (67, 67, 5),
                        (68, 71, 6), (72, 77, 1), (78, 91, 6)):
        fill(ground, x0, x1, -10, top - 1, GROUND)
    ground.update({(10, 3): SLOPE_UP, (11, 4): SLOPE_UP, (18, 4): SLOPE_DOWN, (19, 3): SLOPE_DOWN, (65, 3): SLOPE_UP, (66, 4): SLOPE_UP, (67, 5): SLOPE_UP})
    # Cliffs just outside the bounds of the camera close the level.
    fill(ground, -12, -1, -10, 24, GROUND)
    fill(ground, WIDTH, WIDTH + 12, -10, 24, GROUND)
    fill(ground, 31, 34, 5, 5, GROUND)      # the ledge that needs a crate, which the bump at 40 stops
    fill(ground, *LAMP_HOUSE, 9, 10, GROUND)
    fill(ground, 55, 57, 3, 4, GROUND)      # the step inside the lamp house
    for x0, x1, y in ((5, 8, 4), (49, 50, 4), (73, 74, 6), (76, 77, 7)):
        fill(ground, x0, x1, y, y, PLANK)
    fill(wall, LAMP_HOUSE[0] + 1, LAMP_HOUSE[1] - 1, 1, 9, WALL)

    pick = random.Random(9)
    for x in range(WIDTH):
        for y in range(2, HEIGHT):
            if ground.get((x, y - 1)) == GROUND and (x, y) not in ground and not (LAMP_HOUSE[0] < x < LAMP_HOUSE[1] and y < 9):
                plant = pick.choices((0, GRASS_TILE, FLOWERS, MUSHROOM, PEBBLES), (34, 40, 12, 5, 5))[0]
                if plant:
                    plants[x, y] = plant
    return ground, wall, plants


def chunks(cells):
    """A layer as the scene format keeps it: runs of equal tiles in squares of 32 x 32 cells."""
    size, found = 32, {}
    for (x, y), tile in cells.items():
        found.setdefault((x // size, y // size), [0] * size * size)[y % size * size + x % size] = tile

    def number(value):
        while value > 127:
            yield value & 127 | 128
            value >>= 7
        yield value

    result = []
    for x, y in sorted(found, key=lambda at: (at[1], at[0])):
        data, tiles_, start = bytearray(), found[x, y], 0
        for index in range(1, len(tiles_) + 1):
            if index == len(tiles_) or tiles_[index] != tiles_[start]:
                data.extend(number(index - start))
                data.extend(number(tiles_[start]))
                start = index
        result.append({"x": x, "y": y, "tiles": base64.b64encode(data).decode()})
    return result


def platformer():
    project = Project("2d-platformer")
    idle = clip("Idle", ["idle/0", "idle/1"] * 4 + ["idle/0"], 0.32)
    idle["frames"].append({"region": "idle/blink", "duration": 0.12})
    project.sheet("Art/tiles.png", tiles(), pivot=(0.5, 0.5))
    project.sheet("Art/lantern.png", hero(), clips=[
        idle, clip("Run", [f"run/{i}" for i in range(6)], 0.07), clip("Jump", ["jump"], 0.1, "Once"), clip("Fall", ["fall"], 0.1, "Once")])
    project.sheet("Art/ember.png", ember(), pivot=(0.5, 0.5), clips=[
        clip("Glow", ["glow/0", "glow/1", "glow/0", "glow/2"], 0.12), clip("Collect", [f"spark/{i}" for i in range(3)], 0.06, "Once")])
    project.sheet("Art/lamps.png", lamps(), clips=[
        clip("Off", ["post/off"], 1), clip("Lit", ["post/0", "post/1"], 0.18), clip("Hanging", ["hang/0", "hang/1"], 0.21)])
    project.sheet("Art/beacon.png", beacon(), clips=[clip("Dark", ["dark"], 1), clip("Lit", ["lit/0", "lit/1", "lit/2"], 0.12)])
    project.sheet("Art/scenery.png", scenery())
    project.picture("Art/crate.png", crate())
    project.picture("Art/thorns.png", thorns(), repeat=True)
    project.picture("Art/sky.png", sky(), repeat=True)
    project.picture("Art/moon.png", moon())
    project.picture("Art/clouds.png", clouds(), repeat=True)
    project.picture("Art/mountains.png", ridge(320, 200, ((2, 14, 0.4), (5, 9, 2), (11, 3, 1)), (rgb("b45f86"), rgb("7d4480"), rgb("5d3671")), 0.6, 4), repeat=True)
    project.picture("Art/hills.png", ridge(320, 200, ((3, 8, 1.4), (4, 6, 0.2), (13, 1.5, 0)), (rgb("6a417f"), rgb("49326b"), rgb("392a5c")), 0.4, 6), repeat=True)
    project.picture("Art/woods.png", woods(), repeat=True)

    def tile(number, name, region, **more):
        return {"id": number, "name": name, "region": region, **more}

    project.write("Art/World.tileset", {"texture": "Art/tiles.png", "tiles": [
        # Moss, sides and corners follow the neighbours: draw with this one tile.
        tile(GROUND, "Ground", "ground/46", collision="Full", rule={"kind": "Blob47", "regions": [f"ground/{i}" for i in range(47)], "connectsTo": [SLOPE_UP, SLOPE_DOWN],
             "variants": [{"slot": 46, "region": "ground/gem", "weight": 0.05}, {"slot": 46, "region": "ground/bone", "weight": 0.04}]}),
        tile(SLOPE_UP, "Slope up", "slope/up", collision="Polygon", polygon=[xy(0, 0), xy(1, 0), xy(1, 1)]),
        tile(SLOPE_DOWN, "Slope down", "slope/down", collision="Polygon", polygon=[xy(0, 0), xy(1, 0), xy(0, 1)]),
        tile(PLANK, "Plank", "plank/0", collision="Polygon", polygon=[xy(0, 0.7), xy(1, 0.7), xy(1, 1), xy(0, 1)], oneWay=True,
             rule={"kind": "Edge16", "regions": [f"plank/{i}" for i in range(16)], "variants": [], "connectsTo": []}),
        tile(WALL, "Wall", "wall/46", rule={"kind": "Blob47", "regions": [f"wall/{i}" for i in range(47)], "connectsTo": [], "variants": [{"slot": 46, "region": "wall/worn", "weight": 0.2}]}),
        tile(GRASS_TILE, "Grass", "plant/tuft0", variants=[{"region": "plant/tuft1", "weight": 1}]),
        tile(FLOWERS, "Flowers", "plant/flower0", variants=[{"region": "plant/flower1", "weight": 1}]),
        tile(MUSHROOM, "Mushroom", "plant/mushroom"),
        tile(PEBBLES, "Pebbles", "plant/pebbles"),
    ]})
    project.meta("Art/World.tileset")

    def keys(*paths):
        return [{"path": path} for path in paths]

    project.write("Game.input.json", {"sets": [{"name": "Gameplay", "enabled": True, "actions": [
        {"name": "Move", "type": "Vector", "bindings": [{"up": "Key/W", "down": "Key/S", "left": "Key/A", "right": "Key/D"},
                                                         {"up": "Key/Up", "down": "Key/Down", "left": "Key/Left", "right": "Key/Right"}, *keys("Pad/LeftStick", "Pad/DPad")]},
        {"name": "Jump", "type": "Button", "bindings": keys("Key/Space", "Pad/A")},
    ]}]})
    project.meta("Game.input.json")

    def node(name, x=0, y=0, z=0, children=(), identity=None, behaviours=None, fields=None, **components):
        nonlocal count
        count += 1
        made = {"name": name, "id": guid(f"{project.name}/{identity or f'{name} {count}'}")}
        if behaviours:
            made["behaviours"] = [f"Scripts.{behaviour}" for behaviour in behaviours]
        if fields:
            made["behaviourFields"] = {f"Scripts.{behaviour}": values for behaviour, values in fields.items()}
        return {**made, "components": components, "position": xyz(x, y, z), "children": list(children)}

    count = 0

    def sprite(picture, region=None, layer="Default", order=0, **more):
        return {"texture": project.key(f"Art/{picture}.png"), "region": region, "pixelsPerUnit": CELL, "sortingLayer": layer, "orderInLayer": order, **more}

    def light(radius, intensity=1.0, color=(1, 0.72, 0.4), **more):
        return {"type": POINT_LIGHT, "color": xyz(*color), "intensity": intensity, "radius": radius, "innerRadius": 0.4, "falloff": 1.6, "shadowSoftness": 0.25, **more}

    def body(motion, *colliders, **more):
        return {"motion": motion, "colliders": list(colliders), **more}

    def backdrop(name, picture, order, parallax, x, y, size=None):
        """x and y are where the picture stands while the camera is at the start of the level."""
        px, py = parallax
        start = 10
        more = {"mode": TILED, "size": xy(*size)} if size else {}
        return node(name, x - start * (1 - px), y - SCREEN_MIDDLE * (1 - py), -2, sprite=sprite(picture, None, "Background", order, parallax=xy(px, py), **more))

    backdrops = node("Backdrops", children=[
        backdrop("Sky", "sky", 0, (0, 0), 10, SCREEN_MIDDLE, (200, 25)),
        backdrop("Moon", "moon", 1, (0.02, 0.05), 15.5, 8.8),
        backdrop("Clouds", "clouds", 2, (0.08, 0.1), 10, 8.2, (260, 3)),
        backdrop("Mountains", "mountains", 3, (0.16, 0.2), 10, 1.4, (260, 12.5)),
        backdrop("Hills", "hills", 4, (0.32, 0.4), 10, -0.4, (260, 12.5)),
        backdrop("Woods", "woods", 5, (0.55, 0.65), 10, 0.2, (260, 12.5)),
    ])

    ground, wall, plants = level()
    tilemap = node("Level tiles", shadowCaster2D={"shape": TILEMAP_SHAPE}, tilemap={"tileset": project.key("Art/World.tileset"), "cellSize": xy(1, 1), "layers": [
        {"name": "Wall", "sortingLayer": "Scenery", "orderInLayer": 0, "lit": True, "collision": False, "tiles": chunks(wall)},
        {"name": "Ground", "sortingLayer": "Default", "orderInLayer": 0, "lit": True, "collision": True, "tiles": chunks(ground)},
        {"name": "Plants", "sortingLayer": "Default", "orderInLayer": 8, "lit": True, "collision": False, "tiles": chunks(plants)},
    ]})

    props = node("Scenery", children=[
        node(name, x, y - 0.06, sprite=sprite("scenery", region, order=order - 10, lit=True, flipX=flip))
        for name, region, x, y, order, flip in (
            ("Tall tree", "tree/tall", 1.5, 3, 2, False), ("Sign", "sign", 4.4, 3, 4, False), ("Bush", "bush", 8.8, 3, 3, False), ("Small tree", "tree/small", 13.5, 5, 2, True),
            ("Bush", "bush", 16.4, 5, 3, True), ("Tall tree", "tree/tall", 21.5, 3, 1, True), ("Sign", "sign", 28, 3, 4, False), ("Small tree", "tree/small", 36.8, 3, 2, False),
            ("Bush", "bush", 39, 3, 3, True), ("Bush", "bush", 45, 11, 3, False), ("Small tree", "tree/small", 57, 11, 2, False), ("Bush", "bush", 63.6, 3, 3, True),
            ("Tall tree", "tree/tall", 70, 6, 1, False), ("Sign", "sign", 79, 6, 4, False), ("Bush", "bush", 81, 6, 3, False), ("Tall tree", "tree/tall", 90, 6, 1, True))])

    def hanging(x, top):
        # The lamp hangs from the tile above; its light is where the flame is.
        return node("Hanging lamp", x, top - 1.75, sprite=sprite("lamps", "hang/0", "Scenery", 6), spriteAnimator={"clip": "Hanging"}, children=[
            node("Light", 0, 0.45, light2D=light(6.5, 1.3), behaviours=["Flicker"])])

    dusk = (0.62, 0.62, 1.0)
    lights = node("Lights", children=[
        # What a lamp does not reach has these colours. The wall behind is darker than what stands in front of it.
        node("Dusk", light2D={"type": GLOBAL_LIGHT, "color": xyz(*dusk), "intensity": 0.7, "sortingLayers": ["Default", "Foreground"]}),
        node("Dusk behind", light2D={"type": GLOBAL_LIGHT, "color": xyz(*dusk), "intensity": 0.34, "sortingLayers": ["Scenery"]}),
        hanging(47, 9), hanging(53, 9), hanging(59, 9),
    ])

    def collider(shape, **more):
        return {"shape": shape, **more}

    def ember_node(index, x, y, identity):
        return node("Ember", x, y, identity=identity, behaviours=["Ember"], sprite=sprite("ember", "glow/0", order=6), spriteAnimator={"clip": "Glow"},
                    rigidBody2D=body(STATIC, collider(CIRCLE, radius=0.45, isTrigger=True)))

    prefab = ember_node(0, 0, 0, "Ember")
    # A scene names an asset by its GUID and a prefab by its path.
    project.write("Ember.prefab.json", json.loads(json.dumps(prefab).replace(project.key("Art/ember.png"), "Art/ember.png")))
    project.meta("Ember.prefab.json")
    placed = []
    for index, (x, y) in enumerate(EMBERS):
        ember_ = ember_node(index, x, y, f"Ember {index}")
        placed.append({**ember_, "prefab": {"asset": project.key("Ember.prefab.json"), "baseline": prefab, "ids": {prefab["id"]: ember_["id"]}}})

    def box(name, x, y, order=3):
        return node(name, x, y + 0.5, sprite=sprite("crate", order=order, lit=True), shadowCaster2D={"shape": SPRITE_SHAPE},
                    rigidBody2D=body(DYNAMIC, collider(BOX, size=xy(0.98, 0.98), friction=0.4), mass=6, startAsleep=True))

    crates = node("Crates", children=[box("Crate", 28.9, 3), box("Crate", 53.6, 3)])

    hazards = node("Thorns", children=[
        node("Thorns", (x0 + x1 + 1) / 2, y + 0.45, behaviours=["Hazard"],
             sprite=sprite("thorns", order=4, lit=True, mode=TILED, size=xy(x1 - x0 + 1, 1)),
             rigidBody2D=body(STATIC, collider(BOX, size=xy(x1 - x0 + 1, 0.6), offset=xy(0, -0.15), isTrigger=True)))
        for x0, x1, y in THORN_PITS])

    counter = node("Ember counter", identity="Ember counter", widget={"kind": LABEL, "text": "", "labelStyle": 2, "margin": {"x": 24, "y": 18, "z": 0, "w": 0}})
    message = node("Message", identity="Message", widget={"kind": LABEL, "text": "", "labelStyle": 2, "horizontal": CENTRE, "margin": {"x": 0, "y": 84, "z": 0, "w": 0}})
    embers = node("Level", identity="Level", children=placed, behaviours=["Level"], fields={"Level": {"Counter": {"node": counter["id"]}, "Message": {"node": message["id"]}}})

    def checkpoint(x, y):
        return node("Checkpoint", x, y - 0.06, behaviours=["Checkpoint"], sprite=sprite("lamps", "post/off", order=2), spriteAnimator={"clip": "Off"},
                    rigidBody2D=body(STATIC, collider(BOX, size=xy(1, 3), offset=xy(0, 1.5), isTrigger=True)),
                    children=[node("Light", 0, 2.25, light2D=light(6, 1.1, enabled=False), behaviours=["Flicker"])])

    goal = node("Beacon", 86, 5.94, behaviours=["Goal"], fields={"Goal": {"Level": {"node": embers["id"]}}}, sprite=sprite("beacon", "dark", order=2), spriteAnimator={"clip": "Dark"},
                rigidBody2D=body(STATIC, collider(BOX, size=xy(1.6, 4), offset=xy(0, 2), isTrigger=True)),
                children=[node("Light", 0, 3.6, light2D=light(11, 1.5, enabled=False), behaviours=["Flicker"])])

    player = node("Lantern", 3, 3, identity="Lantern", behaviours=["Player"], sprite=sprite("lantern", "idle/0", order=5), spriteAnimator={"clip": "Idle"},
                  character2D={"radius": 0.36, "height": 1.3, "moveSpeed": 6, "keyboard": False, "jumpSpeed": 12.6, "gravityScale": 3, "maxFallSpeed": 16, "pushForce": 150, "mass": 30},
                  children=[node("Light", 0, 0.75, light2D=light(4.5, 0.75))])

    camera = node("Main Camera", 10, SCREEN_MIDDLE, 10,
                  camera={"main": True, "projection": 1, "orthographicSize": SCREEN_MIDDLE, "near": 0.1, "far": 100},
                  camera2D={"pixelPerfect": True, "referenceWidth": 320, "referenceHeight": 180, "pixelsPerUnit": CELL, "upscale": True, "targetNode": player["id"],
                            "offset": xy(0, 2), "deadZone": xy(1, 1.5), "lookAhead": xy(0.4, 0), "smoothing": 0.15, "confine": True,
                            "boundsMin": xy(0, 0), "boundsMax": xy(WIDTH, HEIGHT)})

    project.scene([camera, backdrops, tilemap, props, lights, hazards, crates, checkpoint(44, 3), checkpoint(69, 6), goal, embers, player, counter, message],
                  rendering=rendering(1, 0.04))


# ---------------------------------------------------------------- the empty project

def empty():
    project = Project("2d-empty")
    project.picture("Art/crate.png", crate())
    sprite = {"texture": project.key("Art/crate.png"), "pixelsPerUnit": CELL}
    project.scene([
        {"name": "Main Camera", "id": guid("2d-empty/Main Camera"), "position": xyz(0, 0, 10), "components": {
            "camera": {"main": True, "projection": 1, "orthographicSize": SCREEN_MIDDLE, "near": 0.1, "far": 100},
            "camera2D": {"pixelPerfect": True, "referenceWidth": 320, "referenceHeight": 180, "pixelsPerUnit": CELL}}},
        {"name": "Crate", "id": guid("2d-empty/Crate"), "scale": xyz(3, 3, 1), "components": {"sprite": {**sprite, "sortingLayer": "Default"}},
         "behaviours": ["Scripts.Sway"], "behaviourFields": {"Scripts.Sway": {"Angle": 12}}},
        {"name": "Backdrop", "id": guid("2d-empty/Backdrop"), "position": xyz(0, 0, -1), "components": {
            "sprite": {"pixelsPerUnit": 1, "tint": {"x": 0.022, "y": 0.025, "z": 0.06, "w": 1}, "mode": TILED, "size": xy(100, 100), "sortingLayer": "Background"}}},
    ], rendering=rendering(0))


if __name__ == "__main__":
    platformer()
    empty()
