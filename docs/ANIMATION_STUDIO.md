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
- **Shots** each use one camera for N frames with a move: **Static** holds the
  framing, **Orbit** sweeps a yaw arc in degrees around the shot target, and
  **Push** dollies toward the target (amount is the end radius as a fraction
  of the start radius, so 0.6 pushes to 60%). Moves ease in and out. Shots
  play back to back; a cut hides any change between them.
- **Motion tracks** keyframe one object's transform on **global** movie
  frames, so motion continues correctly through cuts. The first key stores an
  absolute pose; later keys store position/rotation/scale **deltas from the
  previous key**, so shifting an early key ripples the motion after it.
  Outside the key range the nearest key holds. Rotation interpolates in the
  same XYZ euler values the Inspector shows; keep arcs under 180 degrees.
- **Export settings** (fps, backend, samples, bounces, exposure, and output
  name) travel with the scene. Studio exports use the width and height from
  **Render → Settings** for the active viewport renderer. The Studio shows
  that resolution and saves it with the scene for headless timeline renders.
  Background, ambient, and shadows also follow the current viewport options.

## Workflow

1. Define each camera manually or from the viewport in **Render → Cameras…**, then open the Studio.
2. Keyframe motion in **Render → Motion…**: pick an object, pose it in the main window, enter a frame, and Capture. Capturing preserves the trajectory elsewhere; select any key to edit its stored deltas directly (labeled absolute on the first key) with the resulting absolute pose shown. The car in the sample drives this way. For reusable, frontend-generated motion, author a [motion script](MOTION_SCRIPT.md) in **Render → Motion script…** instead: Apply expands it into these same tracks. The football film is scripted that way.
2. Build shots: name, camera, frames, move, amount.
3. Scrub to a frame, select an object in the main window, and **Capture
   keyframe**; repeat along the timeline. Click a key to jump the scrubber.
4. Scrub or **Play** to preview motion in the viewport. Scrubbing poses the
   live scene and restores it when the Studio closes (**Reset pose** restores
   immediately). Saving while scrubbed keeps the current poses as authored.
5. Choose a format and output folder, then click **Export**. **Current frame
   (PNG)** exports the scrubber frame, or the viewport view if there are no
   shots. **PNG sequence** writes `name.frame-NNNN.png` for each timeline
   frame. **Animated GIF** writes `name.gif`, and the combined option writes
   both. Cancel keeps any completed PNGs.

Studio edits mark the scene modified. Camera and shot edits participate in
undo. Deleting an object prunes its track on the
next studio refresh, save, or load.

## Headless

`render <scene.lscene> --timeline [--output <movie.gif>]` renders the saved
timeline exactly as stored; per-movie flags (`--fps`, `--width`, `--renderer`,
`--frames`, `--camera-*`, `--view`, `--zoom`, `--variant`, …) are rejected so
the file stays the single source of truth. Ambient, background, shadow, and
light flags still apply. Movies are capped at 360 frames.

## Sample

`models/HouseDrive/HouseDrive.lscene` stages a toy car driving up to the
house: three cameras, three shots (orbit, locked-off tracking, push-in), and
one four-keyframe track whose mid-timeline yaw snap hides inside a cut.
The rendered `models/HouseDrive/housedrive.gif` next to it shows the expected
result; re-render it with `render models/HouseDrive/HouseDrive.lscene --timeline`.
