# Motion Script

A typed mini-language for authoring object motion as reusable subroutines.
A script embeds in the scene file (`.lscene` v17+) as its motion source of
truth; loading and the script editor expand it into `MotionTrack` keys at
the movie frame rate. Frontend tools generate this text instead of raw keys.

Open the editor in **Render → Motion script…**. **Apply** parses and expands
the text, replacing every track; **Clear** drops the script and keeps the
current tracks. Scenes without a script keep whatever tracks they have.
Legacy hand-keyed scenes convert headless with
`LightingShowcase.Composer convert-motion <scene.lscene>`, which embeds the
generated script plus a `.motion` sidecar in place.

The sample film is authored this way: see
`models/FootBall/FootBall.motion` next to its scene.

## Rules in brief

- Only three primitives exist: `move`, `rotate`, `scale`.
- `to` goes there and stays: absolute one-way anchors that chain and hold.
- `by` adds a relative delta: ramps over the window and holds after, so
  legs chain. Appending `back` makes it an excursion that peaks mid-window
  and returns to zero (swings, hops, pumps). Repetition comes only from
  calling moves again.
- Timing is in seconds. The engine samples the script at the movie FPS, and
  **Apply FPS** in Animation Studio also updates shot boundaries to the new
  frame grid.
- The scene file carries the rest pose (time 0). `to`-chains build on it;
  `by`-layers sum on top. Expansion is deterministic.
- The only computation is an optional minus sign on a parameter (`-swing`).
  Every other number is precomputed by the author.

## Types

Annotations appear only in sub signatures (the cast block already has them);
there are no variables, so nothing else needs annotating.

| Type | Meaning |
|---|---|
| `time` | Timestamps: `3.917s`. Bare numbers mean seconds. |
| `angle` | Rotations: `28deg`. Bare numbers mean degrees. |
| `dist` | Scene-unit distances: `0.05`. Bare; no suffix exists. |
| `num` | Unitless scalars: scale amounts. |
| `pos` | `(dist,dist,dist)`: move targets and offsets. |
| `rot` | `(angle,angle,angle)`: rotate targets and offsets. |
| `scl` | `(num,num,num)`: scale targets and offsets. |
| `rig` | A cast rig; the only type with members. |
| `prop` | A cast prop; used whole, never has members. |
| `joint` | A rig member (`rig.root`, `rig.near.thigh`, …). |

There is no `int`: nothing counts. Subs are procedures: no return value,
defaults are literals only, and subs may be called in any order (recursion
is an error). Bare numbers coerce to whatever the position expects, so
`spin=(152,0,1318)` is degrees because `spin` is `rot`.

`move` takes `pos`, `rotate` takes `rot`, `scale` takes `scl`, for `to` and
`by` alike. Tuple components are literals, parameters, or negated
parameters. Whole-tuple parameters pass through only: never split, never
negated as a whole. Member access is only allowed on rigs; primitives take
a joint or a prop (`passer` alone is an error hinting `passer.root`).

Rig members resolve by naming convention against the rig's groups: `root`,
or `near|far` with `thigh|shin|boot|upperarm|forearm|hand` (matching group
names such as `Near thigh`). `rotate` on a limb pivots about its joint and
the engine chains limbs forward-kinematically so segments stay connected.

## Windows and composition

`from A to B` spreads a move over time (smooth by default, `linear` opts
out); `at T` snaps. Every window requires A < B, checked per call, so
a dive peak outside its window fails. Two `to`-windows overlapping on one
target and channel is an error — `to` chains must abut, never overlap —
while `by`-layers may overlap freely and sum. A `to` snap strictly inside
a `to`-window is rejected as dead; at shared endpoints snaps seed starting
windows and override after ending ones. A `back` snap is rejected: an
excursion needs a range, while a plain `by` snap is a step change.

Overlapping moves on one target sum per frame (anchors plus layers), so a
kick can land mid-step and a celebration can start while still running.
Use `back` for symmetric swings; when the peak is not centered, write the
out and return legs as two plain `by` statements instead (the dive does).

Euler angles interpolate component-wise, so keep consecutive `to` targets
on one channel within 180 degrees per component; beyond that the motion
takes the long way around. When a pose needs a far equivalent (a T-pose
arm reads the same at several euler triples), pick the spelling nearest
the previous anchor — ideally changing only the components that move —
or bridge the gap with a mid-pose. The exercise sample follows this rule.

## Example

```
motion "Demo" duration 4s

cast
  rig  hero "Hero"
  prop ball "Ball"
end

sub hop(rig: rig, start: time, end: time, height: dist = 0.3)
  move rig.root by (0,height,0) from start to end back
end

move hero.root to (2,0,0) from 0s to 4s linear
call hop(hero, 1s, 2s)
call hop(hero, 2s, 3s)
call hop(hero, 3s, 4s)
```

## Limits

- Expansion samples `duration × fps` frames, capped at 3600 with an error.
- Shots are frame counts: fps changes need shot re-timing (future work).
- A broken embedded script never breaks loading: the stored tracks are
  kept and the editor surfaces the error on Apply.
