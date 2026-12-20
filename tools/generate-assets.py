#!/usr/bin/env python3
"""Generates the Windows app icon, MSIX logos and the ringtone. Requires Pillow.

Run from the repo root: python3 tools/generate-assets.py
"""
import math
import struct
import wave
from pathlib import Path

from PIL import Image, ImageDraw

ROOT = Path(__file__).resolve().parent.parent
APP_ASSETS = ROOT / "windows" / "src" / "PhoneBridge.App" / "Assets"
PKG_IMAGES = ROOT / "windows" / "packaging" / "Images"
BLUE = (26, 115, 232, 255)
BLUE_DARK = (21, 87, 176, 255)
WHITE = (255, 255, 255, 255)


def glyph(size: int, background: bool = True) -> Image.Image:
    """Phone + monitor glyph, drawn at 4x and downsampled for smooth edges."""
    s = size * 4
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    if background:
        # vertical gradient in a rounded square
        grad = Image.new("RGBA", (s, s))
        gd = ImageDraw.Draw(grad)
        for y in range(s):
            t = y / s
            c = tuple(int(BLUE[i] * (1 - t) + BLUE_DARK[i] * t) for i in range(3)) + (255,)
            gd.line([(0, y), (s, y)], fill=c)
        mask = Image.new("L", (s, s), 0)
        ImageDraw.Draw(mask).rounded_rectangle([0, 0, s - 1, s - 1], radius=int(s * 0.22), fill=255)
        img.paste(grad, (0, 0), mask)
    u = s / 100.0
    # monitor (right)
    d.rounded_rectangle([46 * u, 30 * u, 86 * u, 62 * u], radius=4 * u, fill=WHITE)
    d.rectangle([62 * u, 62 * u, 70 * u, 70 * u], fill=WHITE)
    d.rounded_rectangle([54 * u, 69 * u, 78 * u, 74 * u], radius=2 * u, fill=WHITE)
    screen = BLUE if background else (0, 0, 0, 0)
    d.rectangle([50 * u, 34 * u, 82 * u, 58 * u], fill=screen)
    # phone (left, in front)
    d.rounded_rectangle([16 * u, 20 * u, 46 * u, 80 * u], radius=6 * u, fill=WHITE)
    d.rectangle([20 * u, 28 * u, 42 * u, 70 * u], fill=screen)
    d.ellipse([28.5 * u, 72.5 * u, 33.5 * u, 77.5 * u], fill=screen)
    return img.resize((size, size), Image.LANCZOS)


def main() -> None:
    APP_ASSETS.mkdir(parents=True, exist_ok=True)
    PKG_IMAGES.mkdir(parents=True, exist_ok=True)

    sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
    big = glyph(256)
    big.save(APP_ASSETS / "PhoneBridge.ico", sizes=[(n, n) for n in sizes])
    glyph(256).save(APP_ASSETS / "PhoneBridge.png")

    # MSIX logos (scale-100 names; Windows scales them as needed)
    glyph(44).save(PKG_IMAGES / "Square44x44Logo.png")
    glyph(150).save(PKG_IMAGES / "Square150x150Logo.png")
    glyph(50).save(PKG_IMAGES / "StoreLogo.png")
    for n in (16, 24, 32, 48, 256):
        glyph(n, background=True).save(PKG_IMAGES / f"Square44x44Logo.targetsize-{n}.png")
        glyph(n, background=True).save(PKG_IMAGES / f"Square44x44Logo.targetsize-{n}_altform-unplated.png")
    wide = Image.new("RGBA", (310, 150), BLUE)
    wide.paste(glyph(120, background=False), (95, 15), glyph(120, background=False))
    wide.save(PKG_IMAGES / "Wide310x150Logo.png")

    # Ringtone: two short bursts of a 440+480 Hz dual tone, then silence (loops nicely).
    rate = 22050
    frames = bytearray()
    def tone(seconds: float) -> None:
        n = int(rate * seconds)
        for i in range(n):
            env = min(1.0, i / (rate * 0.02), (n - i) / (rate * 0.02))
            v = 0.32 * env * (math.sin(2 * math.pi * 440 * i / rate) + math.sin(2 * math.pi * 480 * i / rate))
            frames.extend(struct.pack("<h", int(v * 32767 / 2)))
    def silence(seconds: float) -> None:
        frames.extend(b"\x00\x00" * int(rate * seconds))
    tone(0.4); silence(0.2); tone(0.4); silence(1.6)
    with wave.open(str(APP_ASSETS / "ring.wav"), "wb") as w:
        w.setnchannels(1)
        w.setsampwidth(2)
        w.setframerate(rate)
        w.writeframes(bytes(frames))
    print("assets written")


if __name__ == "__main__":
    main()
