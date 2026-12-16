# LightingShowcase Avalonia Composer

Scene composer and renderer (Avalonia 12.1, .NET 10) for glTF/GLB, FBX, OBJ, 3DS, PLY, STL, and PropXML: procedural primitives, material and light editing, four render backends, UI or headless.

## Render gallery

Official [KhronosGroup glTF sample models](https://github.com/KhronosGroup/glTF-Sample-Models) samples in `models/`, headless at 480×360 with 4 samples and 2 bounces (zoom 1.6 lamp, 2.6 car). ▶ 36-frame GIFs at 12 fps, one per backend, playing automatically.

### StainedGlassLamp — 35,132 triangles

| ▶ raster | ▶ Vulkan raster |
|---|---|
| ![▶ StainedGlassLamp turntable, raster backend](screenshots/StainedGlassLamp-raster.gif) | ![▶ StainedGlassLamp turntable, Vulkan raster backend](screenshots/StainedGlassLamp-raster-vulkan.gif) |
| ▶ Vulkan compute | ▶ CPU |
| ![▶ StainedGlassLamp turntable, Vulkan compute backend](screenshots/StainedGlassLamp-vulkan.gif) | ![▶ StainedGlassLamp turntable, CPU backend](screenshots/StainedGlassLamp-cpu.gif) |

### ToyCar — 108,936 triangles

| ▶ raster | ▶ Vulkan raster |
|---|---|
| ![▶ ToyCar turntable, raster backend](screenshots/ToyCar-raster.gif) | ![▶ ToyCar turntable, Vulkan raster backend](screenshots/ToyCar-raster-vulkan.gif) |
| ▶ Vulkan compute | ▶ CPU |
| ![▶ ToyCar turntable, Vulkan compute backend](screenshots/ToyCar-vulkan.gif) | ![▶ ToyCar turntable, CPU backend](screenshots/ToyCar-cpu.gif) |

Model licenses: StainedGlassLamp under CC-BY 4.0 (Wayfair); ToyCar public domain (CC0).

Texture licenses: the `textures/` material library ships CC0 1K maps from Poly Haven (brick, concrete, wood, marble, denim, metal); see `textures/TEXTURES_LICENSES.md` for per-file credits.

### Animation Studio sample — HouseDrive

![Toy car approaching a blue clapboard house with a covered porch, garden trees, and a rail fence](models/HouseDrive/housedrive.gif)

A 60-frame movie at 640×480 and 12 fps, rendered from `models/HouseDrive/HouseDrive.lscene`. A toy car follows the road to a blue clapboard house with a shingled gable roof, brick chimney, divided-light windows, and a covered porch. Three garden trees and a rail fence frame the yard, with an opening for the front walk. The three shots are an establishing orbit, a fixed roadside view as the car passes, and a push-in on the arrival. The car run is a [motion script](models/HouseDrive/HouseDrive.motion) with a turn hidden at the cut.

Define cameras in **Render → Cameras…**, author motion as a reusable [motion script](docs/MOTION_SCRIPT.md) in **Render → Motion script…**, and assemble shots in **Render → Animation Studio…**. Export the current frame as a PNG, the full timeline as a PNG sequence or animated GIF, or both. Studio exports use the resolution in **Render → Settings**. Re-render headless with:

```bash
./run.sh render ./models/HouseDrive/HouseDrive.lscene --timeline
```

See [Animation Studio](docs/ANIMATION_STUDIO.md) for the full workflow.

### Foot Ball

![Foot Ball animation. Two stick figures pass and shoot past the goalkeeper, then celebrate as the scoreboard changes to 1–0.](models/FootBall/foot-ball.gif)

An original 30-second stick-figure football film at 640×360 and 12 fps. Five shots follow the kickoff, a pass, the run toward goal, the shot past the diving goalkeeper, and the celebration. Its motion is a typed [motion script](models/FootBall/FootBall.motion) of reusable walk, kick, dive, and celebration moves, embedded in the scene — open the [editable Animation Studio scene](models/FootBall/FootBall.lscene) to inspect the cameras and tracks, or edit the script in **Render → Motion script…**.

```bash
./run.sh render ./models/FootBall/FootBall.lscene --timeline
```

### Exercise circuit

![Stick-figure calisthenics: arms up, T-pose, squat, lunge, jumping jacks.](models/Exercise/exercise.gif)

A 20-second single-shot exercise circuit at 640×360 and 12 fps. One figure works through arms up, T-pose, squat, lunge, and two jumping jacks from a typed [motion script](models/Exercise/Exercise.motion): held poses as absolute joint targets plus self-contained jumping-jack excursions, with joint FK keeping every limb connected. Open the [scene](models/Exercise/Exercise.lscene) to inspect it.

```bash
./run.sh render ./models/Exercise/Exercise.lscene --timeline
```

### Cleanup

![Cleanup animation. A man tidies a room: carries a toy cube to a crate and a book to a side table, rests on the sofa, then stretches and waves.](models/Cleanup/cleanup.gif)

A 34-second single-shot tidy-up at 640×360 and 12 fps. One rigged figure walks the room, bends to grab a toy cube and a book, carries them to a crate and a side table, sits on the sofa for a breather, then stands, stretches, and waves — all joint animation from a typed [motion script](models/Cleanup/Cleanup.motion) of reusable stand, step, bend, carry, sit, and wave moves. Open the [scene](models/Cleanup/Cleanup.lscene) to inspect it, or pose the figure yourself with right-click → **Animate…**.

```bash
./run.sh render ./models/Cleanup/Cleanup.lscene --timeline
```

### Render times

AMD Ryzen 3 7320U (8 threads), AMD Radeon integrated graphics, 8 GB RAM, Windows 11, .NET 10. Steady-state time per frame (median; first frame excluded as one-time scene upload).

| Model | raster | raster-vulkan | vulkan | cpu |
|---|---|---|---|---|
| StainedGlassLamp | 217 ms | 7.9 ms | 665 ms | 1.3 s |
| ToyCar | 851 ms | 9.3 ms | 1.3 s | 4.3 s |

```bash
./run.sh render ./models/StainedGlassLamp/StainedGlassLamp.gltf --renderer raster-vulkan \
  --output ./screenshots/StainedGlassLamp-raster-vulkan.gif \
  --width 480 --height 360 --samples 4 --bounces 2 --zoom 1.6 --frames 36 --fps 12
```

Headless default lights are seated relative to the camera so they always cover the visible area. Override them with repeatable `--light "kind=point;position=3,4,-2;color=1,1,1;intensity=5"` (kind, direction, range, cones, shadows, id, enabled also supported).

### glTF feature support

The importer reads glTF 2.0 `.gltf`/`.glb`: triangle primitives (`POSITION`, `NORMAL`, `TEXCOORD_n`, `COLOR_0`), node hierarchy with matrix or TRS transforms, core PBR materials, `KHR_materials_transmission`, `_ior`, `_volume`, `_clearcoat`, `KHR_texture_transform`, and `KHR_lights_punctual`. Not supported: skins, animations, morph targets, cameras, Draco/meshopt, sheen/specular/anisotropy/iridescence.

| Feature | raster | raster-vulkan | vulkan | cpu |
|---|---|---|---|---|
| Base color, metallic/roughness, emissive + textures | Yes | Yes | Yes | Yes |
| Normal maps, occlusion | No | Yes | Yes | Yes |
| Alpha blend / mask, double-sided | Discard only | Yes | Mask only | Blend approx |
| Transmission | No | Refraction | Pass-through | Blend approx |
| Clearcoat, IOR, volume | No | Yes | No | No |
| Texture transform + wrap, vertex colors, lights | Yes | Yes | Partial | Yes |

## Build and run

Requires the .NET 10 SDK and, for Vulkan modes, a Vulkan-capable driver. When a Vulkan loader is present, the viewport defaults to Vulkan raster. Open `LightingShowcase.Composer.sln` in VS 2022 17.8+/Rider, or `dotnet build`. Run `./run.sh`; headless verbs: `render`, `export`, `formats`, `--help`.

## Controls

Scene objects are listed alphabetically. Select an object and press **F2** or choose **Object → Rename…**. You can also right-click any object in the scene tree and choose **Rename…**. Right-click a rigged figure and choose **Animate…** to drag its joints on a timeline and set script-generating pose keys.

`1/2/3/4` selection modes; `G/R/S` gizmos; drag axes or handles (Shift precise, Ctrl snap); right-drag orbit, middle-drag pan, wheel zoom; `F` frame, `Ctrl+D` duplicate, `Ctrl+G` group, `Delete`, `Ctrl+Z/Y` undo/redo; right-click a face for Extrude/Inset; Ctrl-click multi-selects.

## Docs

[Primitives](docs/PARAMETERIZED_PRIMITIVES.md) · [Materials](docs/MATERIAL_EDITING.md) · [Lighting](docs/LIGHTING_EDITOR.md) · [Mesh editing](docs/MESH_EDITING.md) · [Transform preview](docs/GIZMO_TRANSFORM_PREVIEW.md) · [Animation Studio](docs/ANIMATION_STUDIO.md)
