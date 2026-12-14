# -*- coding: utf-8 -*-
"""
BEATCRAFT CYCLON asset extractor for DJMax Editor.

Reads the game's Unity 4 container exe/cyclon_Data/sharedassets5.assets (read-only) with
UnityPy, slices the official note / stage / HUD / hit-flash sprites and writes crisp PNGs to
  <out>/Notes, <out>/Stage, <out>/Hud, <out>/Effects

Usage:
  python extract_cyclon_assets.py "<BEATCRAFT CYCLON game dir>" "<DJMaxEditor\\LocalAssets\\Cyclon>"
"""
import os
import sys

import UnityPy
from PIL import Image

if len(sys.argv) < 2:
    print("Usage: python extract_cyclon_assets.py \"<BEATCRAFT CYCLON game dir>\" [\"<output dir>\"]")
    sys.exit(2)

GAME = sys.argv[1]
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.getcwd(), "Cyclon")

# Unity Sprite rects inside "Note" (2048x2048), bottom-up y as stored by Unity.
NOTE_SPRITES = {
    "NormalNote": (29, 1745, 284, 283),
    "LongNote": (356, 1744, 287, 287),
    "LongNoteGroove": (725, 1784, 208, 206),
    "RerEnd": (60, 1434, 224, 224),
    "RedGroove": (725, 1450, 208, 206),
    "DirNote": (27, 1081, 284, 284),
    "NormalGroove": (724, 1124, 208, 206),
    "DirGuide": (67, 859, 204, 165),
    "DirGuide2": (323, 899, 80, 82),
    "NoteFail": (1240, 1500, 239, 239),
    "RedNote": (641, 762, 278, 278),
    "RedNoteDir": (984, 907, 65, 70),
    "MovePoint": (172, 642, 21, 21),
}

# Extra unnamed sprites in "Note", given as top-down search boxes; trimmed by alpha.
NOTE_EXTRA = {
    "RedNoteArrow": (360, 350, 290, 290),   # red move node with chevron (no gap)
    "DirGroove": (380, 700, 240, 240),      # yellow dotted groove ring
}

# Top-down search boxes inside "BackTex" (2048x2048); trimmed by alpha.
BACK_BOXES = {
    "RingRed": (0, 440, 800, 820),
    "BackHole": (792, 662, 600, 600),
    "RingDark": (792, 110, 560, 552),
    "RingGrey": (1340, 200, 450, 450),
    "RingBlue": (30, 1280, 735, 735),
    "RingGold": (850, 1305, 685, 685),
}

# Top-down search boxes inside "StageInfoTex" (2048x2048); trimmed by alpha.
INFO_BOXES = {
    "GaugeArcGreenOutline": (460, 56, 128, 396),
    "GaugeArcRedGloss": (604, 56, 128, 396),
    "LifeBack": (1272, 44, 100, 368),
    "LifeFill": (1376, 72, 88, 352),
    "FeverBack": (1272, 412, 104, 368),
    "FeverFill": (1372, 424, 88, 352),
    "BtnExtremeBlue": (820, 48, 160, 164),
    "BtnExtremeGold": (804, 248, 192, 192),
    "BtnFeverBlue": (1032, 264, 164, 160),
    "BtnFeverRed": (804, 460, 196, 196),
    "BtnExtremeGold2": (1020, 464, 188, 188),
    "BtnFeverRedBig": (1708, 1048, 200, 200),
    "ComboArcGreen": (128, 660, 540, 468),
    "ComboArcRed": (128, 1456, 540, 468),
    "RingPink": (796, 780, 472, 472),
    "RingGoldGlow": (912, 1372, 560, 556),
    "RingRedThin": (1585, 1640, 412, 408),
    "FeverX1": (1916, 1044, 112, 88),
    "FeverX2": (1616, 608, 144, 88),
    "FeverX3": (1764, 608, 144, 88),
    "FeverX4": (1464, 524, 140, 88),
    "FeverX5": (1464, 608, 148, 88),
    "Acc100": (1804, 712, 196, 68),
    "Acc95": (1456, 256, 180, 76),
    "Acc90": (1460, 328, 176, 68),
    "Acc70": (1460, 392, 176, 68),
    "Acc40": (1460, 456, 180, 72),
    "TextHausMix": (1696, 776, 152, 28),
    "TextRaveUp": (1696, 800, 208, 32),
    "LabelScore": (0, 0, 58, 17),
    "LabelComboCyan": (58, 0, 59, 17),
    "LabelComboGreen": (117, 0, 60, 17),
    "LabelMyBest": (205, 0, 76, 18),
    "Acc100Big": (0, 18, 212, 60),
    "JudgeBreak": (450, 0, 92, 16),
    "JudgeSuperb": (476, 18, 84, 15),
    "JudgePerfect": (448, 32, 108, 17),
    "JudgePoor": (792, 6, 68, 20),
    "JudgeGood": (1957, 784, 66, 18),
    "JudgeGreat": (1957, 802, 85, 18),
    "LabelScoreBlue": (1957, 820, 82, 20),
}

PLAIN = ["LongLine", "EndTail", "MoveFrontLine", "TailLine", "NumCombo", "NumScore", "NumBestScore"]

# atlas3 (512x512) hit flashes, top-down search boxes.
FLASH_BOXES = {
    "FlashCyan1": (20, 28, 126, 128),
    "FlashCyan2": (184, 28, 132, 128),
    "FlashGreen1": (8, 182, 154, 154),
    "FlashGreen2": (8, 350, 154, 154),
}


WANTED = set(["Note", "BackTex", "StageInfoTex", "atlas3"] + PLAIN)


def trim(img, box):
    x, y, w, h = box
    crop = img.crop((x, y, min(img.width, x + w), min(img.height, y + h)))
    bbox = crop.getchannel("A").point(lambda a: 255 if a > 6 else 0).getbbox()
    return crop.crop(bbox) if bbox else crop


def save(img, sub, name):
    d = os.path.join(OUT, sub)
    os.makedirs(d, exist_ok=True)
    img.save(os.path.join(d, name + ".png"), optimize=True)


def main():
    path = os.path.join(GAME, "exe", "cyclon_Data", "sharedassets5.assets")
    if not os.path.isfile(path):
        print(f"ERROR: sharedassets5.assets not found at: {path}", file=sys.stderr)
        sys.exit(2)

    env = UnityPy.load(path)
    tex = {}
    for obj in env.objects:
        if obj.type.name == "Texture2D":
            data = obj.read()
            name = getattr(data, "m_Name", None) or getattr(data, "name", "")
            if name not in tex and name in WANTED:
                try:
                    tex[name] = data.image.convert("RGBA")
                except Exception as exc:  # textures without embedded data
                    print("skip", name, exc)
    print("textures:", len(tex))

    required = ("Note", "BackTex", "StageInfoTex", "atlas3")
    missing = [k for k in required if k not in tex]
    if missing:
        print(f"ERROR: missing expected Texture2D entries in sharedassets5.assets: {', '.join(missing)}", file=sys.stderr)
        sys.exit(1)

    note = tex["Note"]
    for name, (x, y, w, h) in NOTE_SPRITES.items():
        top = note.height - (y + h)
        save(note.crop((x, top, x + w, top + h)), "Notes", name)
    for name, box in NOTE_EXTRA.items():
        save(trim(note, box), "Notes", name)

    for name, box in BACK_BOXES.items():
        save(trim(tex["BackTex"], box), "Stage", name)
    for name, box in INFO_BOXES.items():
        save(trim(tex["StageInfoTex"], box), "Hud", name)
    for name in PLAIN:
        if name in tex:
            save(tex[name], "Hud" if name.startswith("Num") else "Notes", name)
    for name, box in FLASH_BOXES.items():
        save(trim(tex["atlas3"], box), "Effects", name)
    print("done ->", OUT)


if __name__ == "__main__":
    main()

