# Compressed models

Models for `ScanTests`, exported from Blender 5.3 (`export_scene.gltf`). `*-plain.glb` is not compressed, `*-dracoN.glb` is the
same model with Draco at level N. The levels are chosen so that the ways of coding that Blender's exporter uses are here:

| File | Triangles | Positions |
|---|---|---|
| `small-draco0` | Listed one after another | Difference from the one before |
| `small-draco1` | EdgeBreaker | Difference from the one before |
| `small-draco6` | EdgeBreaker | Parallelogram |
| `small-draco10` | EdgeBreaker | Several parallelograms; normals and texture coordinates are guessed from the positions |
| `dense-draco6`, `dense-draco10` | EdgeBreaker by valence (Draco uses it from about 1000 triangles) | As above |

`small` is Blender's Suzanne with seams in its texture coordinates, a flat-shaded torus, and a grid with holes, bumps and vertex
colors. `dense` is Suzanne subdivided once. The data for the meshopt tests is made in the tests themselves.
