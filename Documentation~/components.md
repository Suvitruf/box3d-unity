# Component layer (experimental)

> **Young but feature-complete (0.3.x).** A MonoBehaviour layer that lets you author physics in the
> Inspector instead of writing C#, mirroring Unity's Rigidbody/Collider model: bodies, all six
> shape types (sphere, box, capsule, hull, mesh, terrain), compound (child) shapes, auto-static
> colliders, seven joint components, and full inspector/gizmo/handle editing (multi-object editing
> included). The API is still settling, so expect some churn. The pointer-level API in the rest of
> these docs remains the full-featured path. Lives in a separate `Box3D.Hybrid` assembly.

If you know Unity's physics components, you already know these:

| Component | Unity analog | Role |
|---|---|---|
| `Box3DWorld` | the physics scene | Owns the simulation, steps it, syncs Transforms. Auto-created. |
| `Box3DBody` | `Rigidbody` | A physics body: static / kinematic / dynamic. |
| `Box3DSphereShape` | `SphereCollider` | A sphere shape on a body. |
| `Box3DBoxShape` | `BoxCollider` | A box shape on a body. |
| `Box3DCapsuleShape` | `CapsuleCollider` | A capsule shape (radius, height, axis). |
| `Box3DHullShape` | convex `MeshCollider` | Convex hull from a mesh's vertices; works on dynamic bodies. |
| `Box3DMeshShape` | non-convex `MeshCollider` | Triangle mesh from a mesh asset; **static bodies only**. |
| `Box3DTerrainShape` | `TerrainCollider` | Height field straight from a Unity Terrain (painted holes included); **static bodies only**. |
| `Box3DWind` | `WindZone` (visual-only in Unity) | Pushes dynamic bodies inside a box volume; optional gusts. Can also grip a `Box3DWater` surface. |
| `Box3DExplosion` | — | Radial impulse burst with radius + falloff. |
| `Box3DWaterVolume` | — | Buoyancy volume: bodies float/sink by density, with drag and current. |
| `Box3DWater` | — | GPU particle water: real fluid that pools, flows and carries bodies ([guide](water.md)). |
| `Box3DWaterfall` | — | Emits a particle stream into a `Box3DWater` — waterfalls, taps, fountains. |
| `Box3DDeformable` | — | Dents the rendered mesh where impacts land; optional healing and collision update. |
| `Box3DRope` | — | Source 2-style cable: live editor preview, bake static or simulate in game. |

## Quick start

1. **GameObject → Box3D → Sphere** (the menu is also in the Hierarchy **+** button and right-click
   menu). You get a visible sphere with a dynamic **Box3DBody** and **Box3DSphereShape** already
   attached. Move it a few metres up.
2. **GameObject → Box3D → Ground Plane** — a wide static slab whose top face sits at y = 0.
3. Press play. The sphere falls and lands. No `Box3DWorld` needed — one is created automatically.

Building by hand instead: components live under **Add Component → Box3D** (`Shapes/`, `Joints/`,
`Replay/`, `Diagnostics/`). Adding a shape to a GameObject with no `Box3DBody` above it auto-adds
one — set it to **Static** for non-moving geometry. The components drive the Transform, so any
visual on the same GameObject follows.

## Live tuning

During play, Inspector edits apply to the running simulation immediately: world gravity, body
type/damping, shape friction/restitution/density, sphere and capsule size (mass is re-derived),
wind and explosion parameters, and every joint's limits, motor and spring settings. What stays
fixed on a live object: box/hull/mesh geometry and the world's worker count. Joint axes, anchors
and connected bodies are baked into the joint frames at creation, so the Inspector can't change
them during play — but the component setters can (`Connected`, `LocalAnchor`, `SetAxis`, …): they
rebuild the live joint, see [Joints](#joints).

## Box3DWorld

Optional — placed automatically the first time a body needs it. Add one explicitly to tune:

- **Gravity** — the world gravity vector.
- **Sub Step Count** — solver sub-steps per step (higher = stiffer joints/stacks, slower).
- **Worker Count** — physics threads; 0 = auto (about half the logical cores).
- **Sync Collision Layers** — off by default. Enable to synchronize GameObject layers and Unity's
  Layer Collision Matrix before each Box3D step (see [Collision layers](#collision-layers)).

Only the first world is used. A second `Box3DWorld` logs a warning and disables itself without
allocating a native world; bodies loaded later continue to use the first world. Selecting the world draws a purple
gravity arrow in the Scene view — direction is the gravity vector, length its strength (1 g ≈ 1.5 m).

## Box3DBody

The body type mirrors Unity exactly:

- **Static** — never moves. Floors, walls, level geometry. Cheapest.
- **Kinematic** — moved by *its Transform*, ignores gravity and forces, but still pushes dynamic
  bodies out of the way. Moving platforms, doors, player-driven objects.
- **Dynamic** — moved by the solver: gravity, collisions, forces.

Behaves like a Unity component:

- **Enabling/disabling** the component (or its GameObject) removes it from / returns it to the
  simulation without recreating it. A disabled body is frozen *and non-solid* — other objects pass
  through it.
- **Moving from code**: set `Box3DBody.Position` / `Box3DBody.Rotation` (like `Rigidbody.position`),
  which teleports the body and wakes it. Don't set `transform.position` directly on a dynamic body
  — same advice as Unity. (In the editor, dragging the Transform in the Scene view during play does
  work, as a convenience.)
- **Changing the type at runtime** (`Box3DBody.BodyType = …`, or the Inspector during play) re-types
  the live body.

## Shapes

A shape contributes collision only while its component is enabled and its GameObject is active.
Disabling a shape, including a compound child, removes its native collision and updates body mass.
Re-enabling builds it from the current Transform and component settings; its native shape ID changes.
Shapes without a `Box3DBody` release and recreate their private static body as well. Initially
inactive children do not allocate collision until activated. Disabling only `Box3DBody` preserves
the native body and shapes, while disabling the GameObject also disables its shape components.

Add a shape component to the *same GameObject* as the body. Material fields live on the shape:

- **Density** (kg/m³) — determines mass; baked at creation.
- **Friction**, **Restitution** (bounciness) — 0–1; changeable at runtime via
  `SetFriction` / `SetRestitution` or the Inspector during play.
- **Center** — local offset from the body origin (like `Collider.center`).

Every shape exposes its native `Shape` and the `Box3DBody` it is attached to as `AttachedBody`
(null for a shape that owns a private static body). To go the other way — from a query result or
an event back to the components — use `Box3DWorld.TryGetShape(id, out Box3DShape shape)` and
`Box3DWorld.TryGetBody(id, out Box3DBody body)`, the twins of `RaycastHit.collider` and
`RaycastHit.rigidbody`:

```csharp
Box3DWorld.Instance.World.CastRayClosest(origin, direction * range, QueryFilter.Default, out RayResult hit);
if (hit.Hit && Box3DWorld.TryGetBody(hit.ShapeId, out Box3DBody body))
    Debug.Log($"hit {body.name} at {(Vector3)hit.Point}");
```

Restitution notes that match the engine, not the component:

- Two surfaces combine as **max** — a bouncy ball bounces off a non-bouncy floor.
- Bounces only apply above the world's **restitution speed threshold** (~1 m/s), so gently settling
  objects stop bouncing. That's deliberate — it prevents endless micro-jitter.

`transform.lossyScale` is baked into shape dimensions at creation (spheres use the largest axis, as
Unity does).

`Box3DTerrainShape` builds a height field from the Terrain on its GameObject (or an assigned one):
**Sample Stride** downsamples the heightmap for cheaper collision, **Apply Holes** carves painted
terrain holes out of it. Static bodies only, and the shape must sit at the terrain's position —
automatic when the component lives on the Terrain GameObject.

### Collision layers

Shapes honor the GameObject's **Layer** and Unity's **Layer Collision Matrix**
(Project Settings → Physics): a shape's collision category is its layer, and it collides with the
layers that layer is allowed to in the matrix. Set the layer as you would for a normal Unity
collider.

The layer and matrix are read when each shape is created. **Runtime synchronization is disabled
by default.** To enable it in the Inspector, select the GameObject with the `Box3DWorld` component
and check **Sync Collision Layers**. If the world is created automatically, add a `Box3DWorld`
component to a scene GameObject to configure it before Play mode, or enable it from a script:

```csharp
Box3D.Hybrid.Box3DWorld.Instance.SyncCollisionLayers = true;
```

Synchronization starts before the next automatic Box3D physics step. To stop it, uncheck the
Inspector flag or set it to `false`:

```csharp
Box3D.Hybrid.Box3DWorld.Instance.SyncCollisionLayers = false;
```

While enabled, the world checks layers and the matrix before each automatic physics step and
updates changed filters in place, preserving bodies, shapes, and collision group indices. This
covers shape components (including compound children and shapes without a body component) and
both dynamic and baked rope collision shapes. Shapes created directly through the code API keep
their own filters. Enabling synchronization applies the current Unity settings to existing
component shapes; subsequent updates follow changes to their Unity layer or matrix mask.

For a query or manual simulation step that needs the new filters immediately, call
`Box3DWorld.Instance.SyncCollisionFilters()` first. This method also works while the world is
paused, but only when **Sync Collision Layers** is enabled. Synchronization checks the 528 unique
layer pairs once per pass and each registered shape/rope's layer, with no scene searches. Turning
the flag off stops polling and automatic filter updates; existing filters retain their last values.
Leave it off when managing custom category/mask filters yourself.

With synchronization disabled, apply runtime changes explicitly. You can either:

- Disable and re-enable each affected `Box3DShape` component to recreate its native shape using
  the current layer and matrix settings.
- Update a live shape's filter through `box3DShape.Shape.GetFilter()` and
  `box3DShape.Shape.SetFilter(filter)`, setting `CategoryBits` and `MaskBits` for the desired
  layer and allowed collisions. This updates filtering without recreating the shape or body.

When updating filters manually, matrix changes require refreshing all affected shapes on both
sides of the changed layer pair. Toggling only `Box3DBody.enabled` does not refresh shape filters.

## Compound shapes & static colliders

Like Unity: a body gathers shape components from its own GameObject **and its children** (stopping
at any nested `Box3DBody`), so several shapes under one body form a single compound body — each
child shape is placed at its Transform relative to the body. And a shape with **no** `Box3DBody` on
itself or an ancestor gets its own static body automatically (a collider without a rigidbody is
static geometry).

## Joints

Add a joint component to a GameObject that has a `Box3DBody`; it constrains that body to a
**Connected Body** (or to the world, if left null — like Unity's null connectedBody). The **Anchor**
is the local pivot point.

Axes, anchors and the connected body are baked into the joint frames when the joint is created
(Start), so the Inspector can't change them during play. From code they can: `Connected`,
`LocalAnchor` and the per-joint axis setters (`SetAxis`, `SetConnectedAnchor`, `Configure`) rebuild
the native joint at the bodies' *current* poses, so nothing snaps. `Rebuild()` does the same after
several changes, and brings back a joint box3d removed when its connected body was destroyed. The
native joint is `Joint` — re-read it after a rebuild rather than caching it. `CollidesWithConnected`
applies to the live joint immediately.

| Component | Unity analog | Notes |
|---|---|---|
| `Box3DHingeJoint` | `HingeJoint` | Rotates around **Axis**; optional angle limits + motor. |
| `Box3DBallJoint` | `CharacterJoint` | Ball-and-socket; optional cone (swing) + twist limits. |
| `Box3DSliderJoint` | `ConfigurableJoint` (1 axis) | Slides along **Axis**; optional limits + motor. |
| `Box3DDistanceJoint` | `SpringJoint` | Holds a fixed distance between two anchors; optional spring. |
| `Box3DFixedJoint` | `FixedJoint` | Rigidly welds the bodies at their current pose; optional spring. |
| `Box3DParallelJoint` | — | Spring keeps an axis aligned (stay upright). |
| `Box3DFilterJoint` | — | No constraint; disables collision between the two bodies. |
| `Box3DMotorJoint` | — | Soft, driveable spring toward the rest pose (soft attachment / drag). |
| `Box3DWheelJoint` | `WheelCollider`-ish | Vehicle suspension: spring travel, free spin, optional steering. |

Frames are computed so the joint is satisfied at the pose you built it in — creating it never snaps
the bodies. For the wheel joint, put it on the wheel and set Connected Body to the chassis; the
suspension axis and spin (axle) axis are configurable.

## Forces

Scene-authorable force fields — select one to see its gizmos:

- **`Box3DWind`** — a box volume that pushes every dynamic body inside along the object's forward
  (+Z) axis each step; rotate the object to aim it. **Strength** is newtons (negative blows
  backward); **Ignore Mass** applies it as acceleration so light and heavy bodies drift equally;
  **Gust Amplitude** / **Gust Frequency** add Perlin-noise gusting. With gusts off, a body at rest in
  the wind may sleep; any change of the wind wakes it, while gusts keep bodies awake. Gizmos show the zone and a grid
  of arrows whose length follows the live gust strength in play mode.
- **`Box3DExplosion`** — a radial impulse burst (native `World.Explode`) at the object's position:
  full **Impulse Per Area** inside **Radius**, fading to zero over **Falloff** beyond it. Trigger
  with `Explode()` from code, the Inspector's **Explode** button, or **Explode On Enable** for
  spawned prefabs. Gizmos show both radii and the blast rays.
- **`Box3DWaterVolume`** — a buoyancy volume (game water). Dynamic bodies inside get Archimedes buoyancy
  at the center of their submerged region (tilted floaters right themselves), depth-scaled
  linear/angular drag, and an optional **Current** flow. Bodies float or sink by their own shape
  density vs the water's **Density** (1000 = water). **Fill** sets how much of the zone holds water
  — raise `FillLevel` at runtime to fill a pool; settled floaters sleep, a moving surface wakes
  them. The zone is world-axis-aligned (water is horizontal). Submersion is estimated per shape
  AABB — exact for boxes, gameplay-close elsewhere. Optional, all Inspector-configurable:
  deterministic sine **waves** (`SampleSurfaceY(x, z)` exposes the same surface to your visuals, so
  a wave mesh can match what bodies feel; waves keep floaters awake), an **Entry Slap** that sheds a
  fraction of vertical speed on first contact (belly-flop physics), and **`BodyEntered` /
  `BodyExited` events** for splashes and SFX. This is rigid-body water: no free-surface fluid —
  splashes are a render-side effect you hook to the events (see the Water sample scene). At
  Fill = 1 wave crests clamp to the zone top — water never exceeds the volume.
- **`Box3DWater`** / **`Box3DWaterfall`** — the real fluid: GPU particle water that fills a volume,
  pours from waterfalls, flows around Box3D shapes and carries floating bodies, rendered as a
  screen-space liquid surface (URP). `Box3DWind` grips its surface via **Water Influence**. Full
  guide: [water](water.md); see the **Physics Water** sample.

All live under **Add Component → Box3D → Forces**; Wind and Explosion also in **GameObject → Box3D**.

## Deformable

`Box3DDeformable` dents this GameObject's rendered mesh where physics impacts land — deepest at the
impact point, fading over **Radius**, scaled by impact speed and capped by **Max Depth**.
**Recovery Speed** heals dents back over time; **Update Collision** rebuilds the hull/mesh shape
from the dented vertices (off by default — deformation is visual-only and leaves determinism
untouched). Works on static bodies too, so walls and floors can dent.

## Rope

`Box3DRope` is a Source 2-style cable (**GameObject → Box3D → Rope**). Put it on the start object,
point **End Point** at the far end (or drag the Scene-view handle when it's empty), set
**Segments** / **Slack** / **Radius** — the Scene view always shows the true drape while you edit:
the preview runs a real Box3D simulation in a throwaway world with the scene's shapes frozen as
static collision, so the rope hangs over geometry exactly as it will in play mode.
**▶ Simulate in Editor** animates the same simulation live. Then choose:

- **Dynamic** (default): at runtime the rope becomes capsule segment bodies linked by ball joints.
  It spawns **taut** between the ends and sags into place under gravity, draping onto whatever it
  meets. Ends attach to any `Box3DBody` found at the endpoints — the rope swings with them and
  tugs on them — otherwise they pin to the world. The rope collides with the scene, but not with
  the bodies it's attached to (the anchors sit at their surface, and contacts there would fight
  the joints); enable **Collide With Attached** if you want it to drape over them.
- **Baked** — press **Bake Current Shape**: the curve freezes (no simulation in game) with
  optional static capsule collision, cheap enough to scatter everywhere like Source 2's static
  cables. A rope set to Baked without ever baking settles once at startup. **Make Dynamic** reverts.

Rendering goes through the rope's LineRenderer (style its material/width freely); the simulation
drives its points every frame.

Disabling the rope or its GameObject removes its collision. A dynamic rope resumes with the drape it
had; if either end moved in the meantime, it is rebuilt taut between the new ends. A baked rope is
rebuilt from the current Transform.

## Tooling components

Drop-in components for diagnostics — all optional, none needed to simulate:

| Component | Does |
|---|---|
| `Box3DStatsHud` | On-screen HUD: FPS, step time + per-phase breakdown, live body/contact/island counts, memory. |
| `Box3DRecorder` | Records the world and checks **determinism** (with a cross-thread option); saves a `.rec`. |
| `Box3DReplayer` | Plays back a `.rec` (or live capture) as **wireframes** with a scrub **timeline** and divergence read-out. |
| `Box3DVisualReplayer` | Plays a `.rec` back on the scene's **real GameObjects** (same scene), mapped by body name. |
| `Box3DDeterminismHarness` | Runs a fixed scenario and shows its state-hash on screen — build to Editor/Android/WebGL and compare. |

See [debug draw](debug-draw.md) for the overlay and HUD, and
[determinism & replay](determinism-and-replay.md) for the recorder/replayer.

There is also a Scene-view **Box3D Physics Simulation** tool (in the editor toolbar): select bodies
and run live physics on just them while the rest of the scene stays put — drag props around with
the mouse, let them settle, then keep or cancel the resulting poses. Handy for dressing levels
with naturally resting objects.

## Current limits

- Mesh shapes are static-only (use a hull shape for dynamic concave-ish objects). Hull and mesh
  shapes read mesh vertices at runtime, so the mesh asset must have **Read/Write enabled**.
- Mesh shapes with the same mesh content, scale, Center and placement on their body share one copy of the
  collision geometry. A disabled mesh shape keeps it, so pooled objects re-enable quickly; destroying
  the shape releases it.

For anything beyond this, drop to the code API ([getting started](getting-started.md)) — the
components and the API share the same world and interoperate (`Box3DBody.Body`, `Box3DShape.Shape`,
`Box3DJoint.Joint`, `Box3DWorld.World`).
