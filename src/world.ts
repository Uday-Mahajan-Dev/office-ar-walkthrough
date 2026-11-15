import {
  Box3, Color, DoubleSide, Group, Mesh, MeshLambertMaterial, MeshStandardMaterial, PlaneGeometry,
  Quaternion, Vector3,
  type Material, type Object3D,
} from 'three';
import { GLTFLoader } from 'three/examples/jsm/loaders/GLTFLoader.js';
import { DRACOLoader } from 'three/examples/jsm/loaders/DRACOLoader.js';
import { MeshBVH, StaticGeometryGenerator } from 'three-mesh-bvh';

export const ROOMS = ['Reception', 'Workstations', 'Conference', 'Cabin', 'Pantry'] as const;
export type RoomName = (typeof ROOMS)[number];

export interface Spawn {
  name: RoomName;
  /** Eye position (Y = 1.65 m). */
  position: Vector3;
  /** Camera yaw (radians) that looks along the waypoint's forward axis. */
  yaw: number;
}

export interface Office {
  root: Group;
  spawns: Map<RoomName, Spawn>;
  /** Static BVH over every office triangle, in world space. */
  collider: MeshBVH;
  bounds: Box3;
}

/** Emissive boost per material name (glTF clamps emissive to 0..1). */
const EMISSIVE_BOOST: Record<string, number> = {
  LightStrip: 2.2,
  SignGlow: 2.0,
  AccentGlow: 1.8,
  LampWarm: 1.8,
  ScreenBlue: 1.1,
  ScreenPresentation: 1.2,
};

export async function loadOffice(url: string, onProgress: (fraction: number) => void): Promise<Office> {
  // three bundles the decoder (content-hashed under /assets, cached immutably).
  const draco = new DRACOLoader();
  draco.preload();
  const loader = new GLTFLoader().setDRACOLoader(draco);

  const gltf = await loader.loadAsync(url, (e) => {
    if (e.lengthComputable && e.total > 0) onProgress(Math.min(0.95, e.loaded / e.total));
  });
  draco.dispose();

  const root = new Group();
  root.name = 'Office';
  root.add(gltf.scene);
  root.updateMatrixWorld(true);

  const spawns = new Map<RoomName, Spawn>();
  const meshes: Mesh[] = [];
  const q = new Quaternion();
  const fwd = new Vector3();

  root.traverse((o: Object3D) => {
    if (o.name.startsWith('Spawn_')) {
      const room = o.name.slice('Spawn_'.length) as RoomName;
      if ((ROOMS as readonly string[]).includes(room)) {
        const position = o.getWorldPosition(new Vector3());
        o.getWorldQuaternion(q);
        // Unity's forward (+Z) survives the glTF export as +Z; a three camera looks down -Z.
        fwd.set(0, 0, 1).applyQuaternion(q);
        spawns.set(room, { name: room, position, yaw: Math.atan2(-fwd.x, -fwd.z) });
      }
    }
    if ((o as Mesh).isMesh) {
      const mesh = o as Mesh;
      meshes.push(mesh);
      tuneMaterials(mesh.material);
      mesh.matrixAutoUpdate = false;
      mesh.castShadow = false;
      mesh.receiveShadow = false;
    }
  });
  if (!spawns.has('Reception')) throw new Error('office.glb has no Spawn_Reception waypoint');

  // One merged, world-space geometry -> one static BVH for capsule collision + teleport rays.
  const generator = new StaticGeometryGenerator(meshes);
  generator.attributes = ['position'];
  const geometry = generator.generate();
  const collider = new MeshBVH(geometry);

  const bounds = new Box3().setFromObject(gltf.scene);
  onProgress(1);
  return { root, spawns, collider, bounds };
}

function tuneMaterials(material: Material | Material[]) {
  for (const m of Array.isArray(material) ? material : [material]) {
    const std = m as MeshStandardMaterial;
    if (!std.isMeshStandardMaterial) continue;
    if (std.name === 'CeilingPanel') {
      // Ceiling faces down and only sees the hemisphere's ground tint: add a soft self-glow
      // so the acoustic panels read as bright white instead of muddy brown.
      std.emissive.set('#d9d7d0');
      std.emissiveIntensity = 0.55;
    }
    const boost = EMISSIVE_BOOST[std.name];
    if (boost) {
      std.emissiveIntensity = boost;
      std.toneMapped = std.name !== 'LightStrip';
    }
    if (std.transparent) {
      // Glass: render both faces, never write depth so furniture behind stays visible.
      std.side = DoubleSide;
      std.depthWrite = false;
      std.envMapIntensity = 1;
    }
  }
}

/** Shortest signed angle from a to b. */
export function angleDelta(a: number, b: number): number {
  let d = (b - a) % (Math.PI * 2);
  if (d > Math.PI) d -= Math.PI * 2;
  if (d < -Math.PI) d += Math.PI * 2;
  return d;
}

/** Large neutral ground plane so the windows don't look onto a void. */
export function makeOutdoor(): Mesh {
  const ground = new Mesh(
    new PlaneGeometry(240, 240),
    new MeshLambertMaterial({ color: new Color('#b8bfb4') }),
  );
  ground.rotation.x = -Math.PI / 2;
  ground.position.y = -0.12;
  ground.name = 'OutdoorGround';
  ground.updateMatrix();
  ground.matrixAutoUpdate = false;
  return ground;
}
