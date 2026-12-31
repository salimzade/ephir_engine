# Tiny Swords demo

A 2D castle defense: hold off six waves of goblins with a sword, and with towers paid for with their gold.

The art is [Tiny Swords by Pixel Frog](https://pixelfrog-assets.itch.io/tiny-swords) (the free pack, "Update 010"). Its
license allows using it in games but not passing the files on, so they are not in the repository. Unpack it into
`samples/Tiny Swords/` and import what the demo uses (needs Python with Pillow):

```bash
python samples/Ephir.TinySwords/import_assets.py
dotnet run --project samples/Ephir.TinySwords                  # in the editor
dotnet run --project samples/Ephir.TinySwords -- --no-editor   # just the game
```

| Keyboard / mouse | Gamepad | Action |
|---|---|---|
| WASD or arrows | Left stick or d-pad | Walk |
| Left click (toward the mouse) or Space | X | Attack |
| Shift or right click | B | Dash: nothing hurts meanwhile |
| E | A | Build or upgrade the tower in front of you |
| N | Y | Start the next wave now |
| Mouse wheel | | Zoom |
| Esc | Start | Pause |

Sheep drop meat, which heals. Explosions hurt goblins too.

Things to change in the editor: the map is the rows of letters of **Island › Tile Map**, the waves are the lines of
**Wave Director** (T torch, D dynamite, B barrel), and the goblins are in `Assets/Prefabs`.
