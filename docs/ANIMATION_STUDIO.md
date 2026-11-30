# Animation Studio

Open it from **Render → Animation Studio…**. The Studio stores named cameras,
a shot timeline, and object motion tracks in the scene file, and renders them
as a single PNG, a PNG sequence, an animated GIF, or a PNG sequence with a GIF.

## Concepts

- **Cameras** are named viewpoints (position, target, field of view) managed
  in **Render → Cameras…** and picked up by shots. Choose **New camera** to
  enter a name, XYZ position, XYZ target, and field of view, then click
  **Create camera**. **Add from view** captures the viewport instead. You can
  preview, rename, or delete a camera, apply numeric edits, or update it from
  the viewport. CPU and Vulkan compute previews use the saved field of view.
  The raster previews use a fixed 72° field of view. Deleting
  a camera deletes its shots. Cameras also live in the viewport like lights:
  magenta markers with a view-direction tick, click to select, drag the axis
  gizmo to move (position and target travel together), double-click a marker
  to switch to its view. Camera edits participate in undo. Selection stays in
  sync three ways: markers, manager list, and object tree clear or follow each
  other, and studio windows survive selection changes and undo (scrub poses
  reset on undo; everything closes only when the scene itself is replaced).
- **Shots** each use one camera for a duration in seconds. **Static** holds the
  framing, **Orbit** sweeps a yaw arc in degrees around the shot target, and
  **Push** dollies toward the target (amount is the end radius as a fraction
  of the start radius, so 0.6 pushes to 60%). Moves ease in and out. Shots
  play back to back; a cut hides any change between them.
- **Motion tracks** keyframe one object's transform on **global** movie
  frames, so motion continues correctly through cuts. Tracks are derived:
  author a [motion script](MOTION_SCRIPT.md) in **Render → Motion script…**
  and Apply expands it into tracks at the movie frame rate, replacing them.
  Outside the scripted range the nearest pose holds. Rotation interpolates
  in XYZ euler; keep arcs under 180 degrees.
- **Timeline FPS** controls preview playback and export sampling. Enter a value
  from 1 to 50 and click **Apply FPS** to update the timeline. Shot boundaries
  and playhead time are mapped to the new frame grid. Motion scripts are sampled
  again at the new rate. For older tracks, the last key wins if two keys map to
  the same frame. FPS changes can be undone.
- **Export settings** (backend, samples, bounces, exposure, and output
  name) travel with the scene. Studio exports use the width and height from
  **Render → Settings** for the active viewport renderer. The Studio shows
  that resolution and saves it with the scene for headless timeline renders.
  Background, ambient, and shadows also follow the current viewport options.

## Workflow

1. Define each camera manually or from the viewport in **Render → Cameras…**, then open the Studio.
2. Author motion in **Render → Motion script…**: bind scene objects in the
   cast block, compose reusable moves from move/rotate/scale primitives,
   and Apply. Both samples drive this way.
3. Build shots with a name, camera, duration in seconds, move, and amount.
4. Scrub or **Play** to preview motion in the viewport. Scrubbing poses the
   live scene and restores it when the Studio closes (**Reset pose** restores
   immediately). Saving while scrubbed keeps the current poses as authored.
5. Choose a format and output folder, then click **Export**. **Current frame
   (PNG)** exports the scrubber frame, or the viewport view if there are no
   shots. **PNG sequence** writes `name.frame-NNNN.png` for each timeline
   frame. **Animated GIF** writes `name.gif`, and the combined option writes
   both. Cancel keeps any completed PNGs.

Studio edits mark the scene modified. Camera and shot edits participate in
undo. Deleting an object prunes its track on the next studio refresh, save,
or load; if the script still names the object, the next Apply or reload
reports the missing target until the script is fixed. Hand-keyed scenes
from before scripts convert headless with
`LightingShowcase.Composer convert-motion <scene.lscene>`, which embeds the
generated script plus a `.motion` sidecar in place.

## Headless

`render <scene.lscene> --timeline [--output <movie.gif>]` renders the saved
timeline exactly as stored; per-movie flags (`--fps`, `--width`, `--renderer`,
`--frames`, `--camera-*`, `--view`, `--zoom`, `--variant`, …) are rejected so
the file stays the single source of truth. Ambient, background, shadow, and
light flags still apply. Movies are capped at 3,600 frames.

## Samples

`models/HouseDrive/HouseDrive.lscene` stages a toy car driving up to the
house: three cameras, three shots (orbit, locked-off tracking, push-in), and
a scripted car run whose mid-timeline yaw snap hides inside a cut.
The rendered `models/HouseDrive/housedrive.gif` next to it shows the expected
result; re-render it with `render models/HouseDrive/HouseDrive.lscene --timeline`.

`models/FootBall/FootBall.lscene` stages the 30-second stick-figure football
film from `models/FootBall/FootBall.motion`: reusable walk, kick, dive, and
celebration moves across five shots.

`models/Exercise/Exercise.lscene` stages a 20-second single-shot exercise
circuit from `models/Exercise/Exercise.motion`: arms up, T-pose, squat, and
lunge as absolute pose targets in reusable pose subs, plus jumping jacks as
self-contained excursions.
