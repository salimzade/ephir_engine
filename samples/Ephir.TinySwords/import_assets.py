"""Copies what the demo uses from Pixel Frog's "Tiny Swords (Update 010)" pack into Assets.

    python import_assets.py ["path/to/Tiny Swords (Update 010)"]

Needs Pillow. The pack: https://pixelfrog-assets.itch.io/tiny-swords (its license allows using the art in games, but
not passing the files on).
"""
import shutil
import sys
from pathlib import Path

from PIL import Image

here = Path(__file__).resolve().parent
pack = Path(sys.argv[1]) if len(sys.argv) > 1 else here.parent / "Tiny Swords" / "Tiny Swords (Update 010)"
sprites, ui = here / "Assets" / "Sprites", here / "Assets" / "Ui"
if not pack.is_dir():
    sys.exit(f"Not found: {pack}")
for folder in (sprites, ui):
    folder.mkdir(parents=True, exist_ok=True)

knights, goblins = "Factions/Knights", "Factions/Goblins"
copies = {
    "flat": "Terrain/Ground/Tilemap_Flat", "elevation": "Terrain/Ground/Tilemap_Elevation",
    "ground_shadow": "Terrain/Ground/Shadows", "foam": "Terrain/Water/Foam/Foam", "bridge": "Terrain/Bridge/Bridge_All",
    "rocks_1": "Terrain/Water/Rocks/Rocks_01", "rocks_2": "Terrain/Water/Rocks/Rocks_02",
    "rocks_3": "Terrain/Water/Rocks/Rocks_03", "rocks_4": "Terrain/Water/Rocks/Rocks_04",
    "tree": "Resources/Trees/Tree", "sheep": "Resources/Sheep/HappySheep_All",
    "gold": "Resources/Resources/G_Spawn", "meat": "Resources/Resources/M_Spawn",
    "gold_mine": "Resources/Gold Mine/GoldMine_Active",
    "warrior": f"{knights}/Troops/Warrior/Blue/Warrior_Blue", "archer": f"{knights}/Troops/Archer/Blue/Archer_Blue",
    "pawn": f"{knights}/Troops/Pawn/Blue/Pawn_Blue", "arrow": f"{knights}/Troops/Archer/Arrow/Arrow",
    "dead": f"{knights}/Troops/Dead/Dead",
    "castle": f"{knights}/Buildings/Castle/Castle_Blue", "castle_destroyed": f"{knights}/Buildings/Castle/Castle_Destroyed",
    "house": f"{knights}/Buildings/House/House_Blue",
    "tower_1": f"{knights}/Buildings/Tower/Tower_Blue", "tower_2": f"{knights}/Buildings/Tower/Tower_Purple",
    "tower_3": f"{knights}/Buildings/Tower/Tower_Yellow", "tower_site": f"{knights}/Buildings/Tower/Tower_Construction",
    "torch": f"{goblins}/Troops/Torch/Red/Torch_Red", "tnt": f"{goblins}/Troops/TNT/Red/TNT_Red",
    "barrel": f"{goblins}/Troops/Barrel/Red/Barrel_Red", "dynamite": f"{goblins}/Troops/TNT/Dynamite/Dynamite",
    "goblin_house": f"{goblins}/Buildings/Wood_House/Goblin_House", "goblin_tower": f"{goblins}/Buildings/Wood_Tower/Wood_Tower_Red",
    "fire": "Effects/Fire/Fire", "explosion": "Effects/Explosion/Explosions",
}
copies |= {f"deco_{n:02}": f"Deco/{n:02}" for n in range(1, 19)}
for name, source in copies.items():
    shutil.copyfile(pack / f"{source}.png", sprites / f"{name}.png")


def load(path):
    return Image.open(pack / "UI" / f"{path}.png").convert("RGBA")


def trim(image):
    return image.crop(image.getbbox())


# Interface art. UI panels stretch a whole image, so margins go and ribbons are put together at their final length.
for color in ("Blue", "Red"):
    trim(load(f"Buttons/Button_{color}_9Slides")).save(ui / f"button_{color.lower()}.png")
trim(load("Banners/Banner_Horizontal")).save(ui / "banner.png")
trim(load("Banners/Carved_9Slides")).save(ui / "carved.png")
for color in ("Blue", "Red", "Yellow"):
    ribbon, middles = load(f"Ribbons/Ribbon_{color}_3Slides"), 5
    wide = Image.new("RGBA", (64 * (middles + 2), 64))
    for i in range(middles + 2):
        part = 0 if i == 0 else 2 if i == middles + 1 else 1
        wide.paste(ribbon.crop((part * 64, 0, part * 64 + 64, 64)), (i * 64, 0))
    trim(wide).save(ui / f"ribbon_{color.lower()}.png")
trim(Image.open(pack / "Resources/Resources/G_Idle_(NoShadow).png").convert("RGBA")).save(ui / "gold.png")

# The window's icon: the knight on the blue button.
icon = load("Buttons/Button_Blue_9Slides").resize((256, 256), Image.NEAREST)
knight = trim(Image.open(sprites / "warrior.png").convert("RGBA").crop((0, 0, 192, 192)))
knight = knight.resize((knight.width * 2, knight.height * 2), Image.NEAREST)
icon.alpha_composite(knight, ((256 - knight.width) // 2, (240 - knight.height) // 2))
icon.save(here / "Assets" / "Icon.png")
print(f"{len(copies)} sprites and the interface art are in {here / 'Assets'}")
