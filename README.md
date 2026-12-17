# NOVA Office: AR and VR Walkthrough

A low latency, first person walkthrough of a procedurally built modern office (18 m × 14 m, 3.2 m ceiling),
built in Unity and rendered on the web with Three.js. Works on phones, desktops and WebXR headsets.

**Live demo:** [office-ar-walkthrough.vercel.app](https://office-ar-walkthrough.vercel.app)

**Technology:** Unity (C#), glTFast, Three.js, three mesh bvh, WebXR, TypeScript, Vite, Draco, Vercel

- **5 zones**: Reception & lobby, open workstation hub (6 desks in two pods), glass conference room,
  executive cabin, corner pantry.
- **~17.7k triangles, 51 draw calls, ~95 KB** Draco-compressed `.glb`. No textures, no shadow maps.
- **Capsule collision** (r = 0.30 m) against a static [`three-mesh-bvh`](https://github.com/gkjohnson/three-mesh-bvh)
  collider: you slide along walls, glass and furniture; all doorways are 1.4 m wide.

## Controls

| Platform | Move | Look |
| --- | --- | --- |
| Desktop | `W A S D` / arrows, `Shift` to run | Drag, or double-click / **Mouse lock** for pointer lock |
| Mobile | Left-thumb virtual joystick (push fully to jog) | Drag on the right side, or **Gyro** "magic window" |
| VR / AR | Left thumbstick (smooth), trigger / tap floor to teleport, right stick snap-turn | Your head |

The room pills (Reception, Workstations, Conference, Cabin, Pantry) glide you to each zone's `Spawn_*` waypoint.

## Development

```bash
npm install
npm run dev        # http://localhost:5173 (use --host + HTTPS tunnel for phone/XR testing)
npm run build      # tsc + vite build -> dist/
```

### Regenerating the model

1. In Unity (project with `com.unity.cloud.gltfast`), run **Tools → Build & Export Office Interior**
   (`Assets/Editor/BuildOfficeInterior.cs` — a copy lives in [`unity/Editor/`](unity/Editor/BuildOfficeInterior.cs); its asmdef must reference `glTFast` and `glTFast.Export`). It rebuilds the `OfficeInterior` hierarchy and exports
   `public/office.glb` here.
2. `npm run model` — runs `gltf-transform optimize` (dedup/flatten/join/weld/prune), applies Draco with
   16-bit positions and re-attaches the `Spawn_*` waypoint nodes that pruning would otherwise drop.

## Deploy

`vercel.json` serves `.glb` as `model/gltf-binary` and `.glb`/`.wasm`/`/assets/*` with
`Cache-Control: public, max-age=31536000, immutable`. Import the repo in Vercel (framework: Vite) and deploy.
WebXR and the gyroscope require HTTPS, which Vercel provides.
