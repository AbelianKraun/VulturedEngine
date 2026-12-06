"""Generate the raw I420 + PCM AVI used by the video demo and tests (standard library only)."""
from math import hypot, pi, sin
from pathlib import Path
from struct import pack

WIDTH, HEIGHT, FPS, SECONDS, SAMPLE_RATE = 128, 72, 12, 4, 24000

GLYPHS = {
    "S": ("111", "100", "111", "001", "111"),
    "I": ("111", "010", "010", "010", "111"),
    "G": ("111", "100", "101", "101", "111"),
    "N": ("101", "111", "111", "111", "101"),
    "A": ("010", "101", "111", "101", "101"),
    "L": ("100", "100", "100", "100", "111"),
}


def picture(frame):
    """Draw directly in limited-range BT.601 YCbCr."""
    t = frame / FPS
    glyphs = "SIGNAL"

    def pixel(x, y):
        if y >= 63:
            bars = ((180, 118, 120), (155, 94, 135), (145, 153, 175), (110, 179, 105),
                    (83, 123, 158), (52, 151, 110), (33, 128, 128), (16, 128, 128))
            return bars[x // 16]
        if y in (4, 60) or x in (4, 123):
            return 65, 141, 103
        gx, gy = (x - 11) // 2, (y - 11) // 2
        if 0 <= gx < 23 and 0 <= gy < 5 and gx % 4 < 3 and GLYPHS[glyphs[gx // 4]][gy][gx % 4] == "1":
            return 214, 96, 95
        cx = 83 + 13 * sin(t * pi / 2)
        r = hypot(x - cx, y - 30)
        if r < 15:
            return (int(197 - 4.1 * (y - 15)), 79, 181)
        if 16 < r < 18:
            return 149, 101, 175
        if 11 <= x < 117 and abs(y - (49 + 3 * sin(x * 0.22 - t * pi))) < 0.9:
            return 147, 147, 75
        if (x + 3 * y) % 31 == 0 and (5 * x + y) % 11 < 2:
            return 93, 140, 123
        return 27 + y // 6, 148, 117

    rows = [[pixel(x, y) for x in range(WIDTH)] for y in range(HEIGHT)]
    luma = bytes(p[0] for row in rows for p in row)
    chroma = [
        bytes(round(sum(rows[y + dy][x + dx][c] for dx in (0, 1) for dy in (0, 1)) / 4)
              for y in range(0, HEIGHT, 2) for x in range(0, WIDTH, 2))
        for c in (1, 2)
    ]
    return luma + b"".join(chroma)


def tone(frame):
    block = SAMPLE_RATE // FPS
    def sample(index):
        phase = index % SAMPLE_RATE
        envelope = min(phase / 240, 1) * max(0, 1 - phase / 3600)
        return round(4500 * envelope * sin(2 * pi * 440 * index / SAMPLE_RATE))
    return pack(f"<{block}h", *(sample(frame * block + i) for i in range(block)))


def chunk(tag, data):
    return tag + pack("<I", len(data)) + data + bytes(len(data) % 2)


def list_chunk(tag, data):
    return chunk(b"LIST", tag + data)


def stream_header(kind, codec, scale, rate, length, buffer, sample_size, width=0, height=0):
    return pack("<4s4sIHH8I4h", kind, codec, 0, 0, 0, 0, scale, rate, 0, length,
                buffer, 0xFFFFFFFF, sample_size, 0, 0, width, height)


def make_avi():
    frames = FPS * SECONDS
    image_size = WIDTH * HEIGHT * 3 // 2
    audio_size = SAMPLE_RATE // FPS * 2
    main = pack("<14I", round(1_000_000 / FPS), (image_size + audio_size) * FPS, 0, 0x110,
                frames, 0, 2, image_size, WIDTH, HEIGHT, 0, 0, 0, 0)
    video = stream_header(b"vids", b"I420", 1, FPS, frames, image_size, 0, WIDTH, HEIGHT)
    bitmap = pack("<IiiHH4sIiiII", 40, WIDTH, HEIGHT, 1, 12, b"I420", image_size, 0, 0, 0, 0)
    audio = stream_header(b"auds", bytes(4), 2, SAMPLE_RATE * 2, SAMPLE_RATE * SECONDS, audio_size, 2)
    wave = pack("<HHIIHH", 1, 1, SAMPLE_RATE, SAMPLE_RATE * 2, 2, 16)
    header = list_chunk(b"hdrl", chunk(b"avih", main)
                        + list_chunk(b"strl", chunk(b"strh", video) + chunk(b"strf", bitmap))
                        + list_chunk(b"strl", chunk(b"strh", audio) + chunk(b"strf", wave)))
    media = bytearray()
    index = bytearray()
    for frame in range(frames):
        for tag, payload in ((b"00db", picture(frame)), (b"01wb", tone(frame))):
            index.extend(pack("<4sIII", tag, 0x10, len(media) + 4, len(payload)))
            media.extend(chunk(tag, payload))
    return chunk(b"RIFF", b"AVI " + header + list_chunk(b"movi", media) + chunk(b"idx1", index))


if __name__ == "__main__":
    root = Path(__file__).resolve().parent.parent
    (root / "samples" / "Sandbox" / "Assets" / "video-signal.avi").write_bytes(make_avi())
