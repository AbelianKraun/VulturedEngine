"""Writes KTX2 files with the two codecs of Basis Universal, to test the decoders in src/Vultured/Models/Compression.

It is no texture compressor. A picture is a grid of flat 4x4 blocks, or None for random blocks that use every part of the format.
gen-compressed-models.py uses it.
"""
import heapq
import random
import struct


class Bits:
    """Bits from the lowest up."""

    def __init__(self):
        self.value = self.count = 0

    def put(self, value, bits):
        assert 0 <= value < 1 << bits, (value, bits)
        self.value |= value << self.count
        self.count += bits

    def bytes(self):
        return self.value.to_bytes((self.count + 7) // 8, "little")


def descriptor(model, srgb, samples, block_bytes):
    block = struct.pack("<IHH", 0, 2, 24 + 16 * len(samples)) + bytes([model, 1, 2 if srgb else 1, 0, 3, 3, 0, 0, *block_bytes] + [0] * 6)
    for offset, bits, channel in samples:
        block += struct.pack("<HBBIII", offset, bits - 1, channel, 0, 0, 0xFFFFFFFF)
    return struct.pack("<I", len(block) + 4) + block


def container(width, height, levels, scheme, description, shared=b"", raw=None):
    head = 80 + 24 * len(levels)
    end = head + len(description)
    shared_at = (end + 7) // 8 * 8 if shared else 0
    start = shared_at + len(shared) if shared else end
    data, index = b"", [None] * len(levels)
    for i in reversed(range(len(levels))):
        data += b"\0" * (-(start + len(data)) % 16)
        index[i] = (start + len(data), len(levels[i]), raw[i] if raw else 0)
        data += levels[i]
    file = b"\xabKTX 20\xbb\r\n\x1a\n" + struct.pack("<9I", 0, 1, width, height, 0, 0, 1, len(levels), scheme)
    file += struct.pack("<4I2Q", head, len(description), 0, 0, shared_at, len(shared))
    for entry in index:
        file += struct.pack("<3Q", *entry)
    file += description
    return file + (b"\0" * (shared_at - len(file)) + shared if shared else b"") + data


def mip_sizes(width, height):
    sizes = [(width, height)]
    while sizes[-1] != (1, 1):
        sizes.append(tuple(max(1, side // 2) for side in sizes[-1]))
    return sizes


# Of each UASTC mode: code, its bits, bits for hints that decoding skips, values per color, subsets, planes, bits of a weight,
# and the plain bits and the base (1, 3 or 5) of a color value.
UASTC_MODES = [
    (0x01, 4, 15, 3, 1, 1, 4, 6, 3), (0x35, 6, 15, 3, 1, 1, 2, 8, 1), (0x1D, 5, 15, 3, 2, 1, 3, 4, 1), (0x03, 5, 15, 3, 3, 1, 2, 2, 3),
    (0x13, 5, 15, 3, 2, 1, 2, 3, 5), (0x0B, 5, 15, 3, 1, 1, 3, 8, 1), (0x1B, 5, 15, 3, 1, 2, 2, 5, 5), (0x07, 5, 15, 3, 2, 1, 2, 3, 5),
    (0x17, 5, 0, 4, 1, 1, 0, 8, 1), (0x0F, 5, 23, 4, 2, 1, 2, 4, 1), (0x02, 3, 17, 4, 1, 1, 4, 4, 3), (0x00, 2, 17, 4, 1, 2, 2, 4, 3),
    (0x06, 3, 17, 4, 1, 1, 3, 6, 3), (0x1F, 5, 23, 4, 1, 2, 1, 8, 1), (0x0D, 5, 23, 4, 1, 1, 2, 8, 1), (0x05, 7, 23, 2, 1, 1, 4, 8, 1),
    (0x15, 6, 23, 2, 2, 1, 2, 8, 1), (0x25, 6, 23, 2, 1, 2, 2, 8, 1), (0x09, 4, 15, 3, 1, 1, 5, 5, 1)]
FLAT = 8


def uastc_block(rng, mode, color=None):
    code, code_bits, hints, values, subsets, planes, weight_bits, bits, base = UASTC_MODES[mode]
    block = Bits()
    block.put(code, code_bits)
    if mode == FLAT:
        for channel in color or [rng.randrange(256) for _ in range(4)]:
            block.put(channel, 8)
        return block.value.to_bytes(16, "little")
    block.put(0, hints)
    if subsets > 1:
        block.put(rng.randrange(11 if subsets == 3 else 19 if mode == 7 else 30), 4 if subsets == 3 else 5)
    if planes == 2 and values != 2:
        block.put(rng.randrange(values), 2)
    count = values * 2 * subsets
    if base > 1:
        group = 5 if base == 3 else 3
        sizes = {1: 2, 2: 4, 3: 5, 4: 7, 5: 8} if base == 3 else {1: 3, 2: 5, 3: 7}
        for start in range(0, count, group):
            size = min(group, count - start)
            block.put(rng.randrange(base ** size), sizes[size])
    block.put(rng.getrandbits(count * bits), count * bits)
    left = weight_bits * 16 * planes - subsets * planes
    block.put(rng.getrandbits(left), left)
    return block.value.to_bytes(16, "little")


def uastc(rng, picture=None, zstd=None):
    """Without a picture: 32 blocks of each mode."""
    if picture:
        width, height = len(picture[0]) * 4, len(picture) * 4
        level = b"".join(uastc_block(rng, FLAT, color) for row in picture for color in row)
    else:
        width, height = 32 * 4, len(UASTC_MODES) * 4
        level = b"".join(uastc_block(rng, mode) for mode in range(len(UASTC_MODES)) for _ in range(32))
    return container(width, height, [zstd(level) if zstd else level], 2 if zstd else 0, descriptor(166, True, [(0, 128, 3)], (16, 0)), raw=[len(level)])


def code_lengths(counts, limit):
    heap = [(count, i, (symbol,)) for i, (symbol, count) in enumerate((s, c) for s, c in enumerate(counts) if c)]
    lengths = [0] * len(counts)
    if len(heap) == 1:
        lengths[heap[0][2][0]] = 1
        return lengths
    heapq.heapify(heap)
    order = len(counts)
    while len(heap) > 1:
        a, b = heapq.heappop(heap), heapq.heappop(heap)
        for symbol in a[2] + b[2]:
            lengths[symbol] += 1
        order += 1
        heapq.heappush(heap, (a[0] + b[0], order, a[2] + b[2]))
    return lengths if max(lengths) <= limit else code_lengths([(count + 1) // 2 for count in counts], limit)


def codes(lengths):
    code, result = 0, {}
    for bits in range(1, 17):
        for symbol, length in enumerate(lengths):
            if length == bits:
                result[symbol] = (int(format(code, f"0{bits}b")[::-1], 2), bits)
                code += 1
        code <<= 1
    return result


LENGTH_ORDER = [17, 18, 19, 20, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15, 16]


def write_code(target, counts):
    """Writes a prefix code for the symbols and returns the code of each."""
    if not any(counts):
        target.put(0, 14)
        return {}
    while not counts[-1]:
        counts = counts[:-1]
    lengths, tokens, i = code_lengths(counts, 16), [], 0
    while i < len(lengths):
        end = i
        while end < len(lengths) and lengths[end] == lengths[i]:
            end += 1
        run, repeats = end - i, i and lengths[i - 1] == lengths[i]
        if not lengths[i] and run >= 3:
            run = min(run, 138)
            tokens.append((18, run - 11, 7) if run >= 11 else (17, run - 3, 3))
        elif repeats and run >= 3:
            run = min(run, 134)
            tokens.append((20, run - 7, 7) if run >= 7 else (19, run - 3, 2))
        else:
            run = 1
            tokens.append((lengths[i], 0, 0))
        i += run
    token_lengths = code_lengths(tally((token[0] for token in tokens), 21), 7)
    token_codes = codes(token_lengths)
    target.put(len(lengths), 14)
    used = 21
    while not token_lengths[LENGTH_ORDER[used - 1]]:
        used -= 1
    target.put(used, 5)
    for symbol in LENGTH_ORDER[:used]:
        target.put(token_lengths[symbol], 3)
    for symbol, extra, bits in tokens:
        target.put(*token_codes[symbol])
        target.put(extra, bits)
    return codes(lengths)


def tally(symbols, size):
    counts = [0] * size
    for symbol in symbols:
        counts[symbol] += 1
    return counts


def write_variable(target, value, bits):
    while True:
        part, value = value & (1 << bits) - 1, value >> bits
        target.put(part | (1 << bits if value else 0), bits + 1)
        if not value:
            return


def etc1s(rng, width=0, height=0, picture=None, alpha=True, endpoints=60, selectors=40, history=16):
    """A picture has five bits per channel and no alpha. Without one, the blocks are random."""
    if picture:
        width, height, alpha, history = len(picture[0]) * 4, len(picture) * 4, False, 0
        colors = sorted({color for row in picture for color in row})
        palette = [[*color, 0] for color in colors]
        patterns = [[0x55] * 4, [0x55] * 4]
        endpoints, selectors = len(palette), len(patterns)
    else:
        palette = [[rng.randrange(32) for _ in range(3)] + [rng.randrange(8)] for _ in range(endpoints)]
        patterns = [[rng.randrange(256) for _ in range(4)] for _ in range(selectors)]

    # The palette of endpoints: each differs from the one before.
    endpoint_data, before, intensity, symbols = Bits(), [16] * 3, 0, []
    for color in palette:
        symbols.append((3, color[3] - intensity & 7))
        intensity = color[3]
        for channel in range(3):
            table = 0 if before[channel] <= 9 else 1 if before[channel] <= 21 else 2
            symbols.append((table, color[channel] - before[channel] & 31))
            before[channel] = color[channel]
    tables = [write_code(endpoint_data, tally((s for t, s in symbols if t == table), 8 if table == 3 else 32)) for table in range(4)]
    endpoint_data.put(0, 1)
    for table, symbol in symbols:
        endpoint_data.put(*tables[table][symbol])

    selector_data = Bits()
    selector_data.put(0, 3)
    changes = [patterns[i][j] ^ patterns[i - 1][j] for i in range(1, selectors) for j in range(4)]
    table = write_code(selector_data, tally(changes, 256))
    for value in patterns[0]:
        selector_data.put(value, 8)
    for value in changes:
        selector_data.put(*table[value])

    def image(width, height):
        """The symbols of one image: (table, symbol, length of a run or None)."""
        columns, rows = (width + 3) // 4, (height + 3) // 4
        # A block takes its endpoint from the left (0), above (1) or above left (2), or has a difference to the last (3).
        kind, index, difference, last = {}, {}, {}, 0
        for y in range(rows):
            for x in range(columns):
                known = {0: index[y, x - 1] if x else None, 1: index.get((y - 1, x)), 2: index.get((y - 1, x - 1))}
                wanted = colors.index(picture[y][x]) if picture else None
                choices = [k for k, value in known.items() if value is not None and wanted in (None, value)]
                kind[y, x] = rng.choice(choices + [] if picture and choices else choices + [3])
                if kind[y, x] == 3:
                    index[y, x] = wanted if picture else rng.randrange(endpoints)
                    difference[y, x] = (index[y, x] - last) % endpoints
                else:
                    index[y, x] = known[kind[y, x]]
                last = index[y, x]
        # Four blocks share a symbol, and symbols that repeat make runs.
        quads = [(y, x) for y in range(0, rows, 2) for x in range(0, columns, 2)]
        value = [sum(kind.get((y + i // 2, x + i % 2), 0) << i * 2 for i in range(4)) for y, x in quads]
        predictions, before, i = {}, 0, 0
        while i < len(quads):
            end = i
            while end < len(quads) and value[end] == before:
                end += 1
            if end - i >= 3:
                predictions[quads[i]] = ("p", 256, end - i - 3)
                i = end
            else:
                before = value[i]
                predictions[quads[i]] = ("p", before, None)
                i += 1
        chosen, cells, i = {}, [(y, x) for y in range(rows) for x in range(columns)], 0
        while i < len(cells):
            chance = rng.random()
            run = min(rng.choice([3, 5, 40, 66, 67, 300]), len(cells) - i)
            if history and chance < 0.15 and run >= 3:
                chosen[cells[i]] = ("s", selectors + history, run - 3)
                i += run
                continue
            chosen[cells[i]] = ("s", selectors + rng.randrange(history) if history and chance < 0.6 else rng.randrange(selectors), None)
            i += 1
        result = []
        for cell in cells:
            result += [predictions[cell]] if cell in predictions else []
            result += [("d", difference[cell], None)] if cell in difference else []
            result += [chosen[cell]] if cell in chosen else []
        return result

    levels = [[image(*size) for _ in range(2 if alpha else 1)] for size in ([(width, height)] if picture else mip_sizes(width, height))]
    used = [symbol for level in levels for part in level for symbol in part]
    table_data = Bits()
    tables = {name: write_code(table_data, tally((s[1] for s in used if s[0] == name), size))
              for name, size in dict(p=257, d=endpoints, s=selectors + history + 1).items()}
    run_code = write_code(table_data, tally([min(s[2], 63) for s in used if s[0] == "s" and s[2] is not None] or [0], 64))
    table_data.put(history, 13)

    contents, described = [], b""
    for level in levels:
        parts = []
        for part in level:
            data = Bits()
            for name, symbol, run in part:
                data.put(*tables[name][symbol])
                if run is None:
                    continue
                if name == "p":
                    write_variable(data, run, 4)
                    continue
                data.put(*run_code[min(run, 63)])
                if run >= 63:
                    write_variable(data, run, 7)
            parts.append(data.bytes())
        described += struct.pack("<5I", 0, 0, len(parts[0]), len(parts[0]) if alpha else 0, len(parts[1]) if alpha else 0)
        contents.append(b"".join(parts))
    palettes = [endpoint_data.bytes(), selector_data.bytes(), table_data.bytes()]
    shared = struct.pack("<HHIIII", endpoints, selectors, *map(len, palettes), 0) + described + b"".join(palettes)
    samples = [(0, 64, 0)] + ([(64, 64, 15)] if alpha else [])
    return container(width, height, contents, 1, descriptor(163, True, samples, (8, 8 if alpha else 0)), shared)
