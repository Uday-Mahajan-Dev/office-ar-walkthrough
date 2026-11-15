// Optimizes public/office.glb (exported from Unity by Tools/Build & Export Office Interior):
//   1. records the empty Spawn_* waypoint nodes (a normal prune would delete them),
//   2. runs `gltf-transform optimize` (dedup, flatten, join, weld, prune) and then Draco with
//      16-bit positions (the 14-bit default shifts thin parts like monitor screens by ~1 cm),
//   3. re-attaches the Spawn_* nodes and tags the file as optimized.
//
// Usage: npm run model            (in place)
//        node scripts/optimize-glb.mjs [input] [output]
import { NodeIO } from '@gltf-transform/core';
import { ALL_EXTENSIONS } from '@gltf-transform/extensions';
import { draco } from '@gltf-transform/functions';
import draco3d from 'draco3dgltf';
import { execFileSync } from 'node:child_process';
import { statSync, rmSync, mkdtempSync } from 'node:fs';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const input = process.argv[2] ?? 'public/office.glb';
const output = process.argv[3] ?? input;
const MAX_BYTES = 3 * 1024 * 1024;
const MARK = 'officeWalkthroughOptimized';

const io = new NodeIO()
  .registerExtensions(ALL_EXTENSIONS)
  .registerDependencies({
    'draco3d.decoder': await draco3d.createDecoderModule(),
    'draco3d.encoder': await draco3d.createEncoderModule(),
  });

const raw = await io.read(input);
if (raw.getRoot().getAsset().extras?.[MARK]) {
  console.log(`${input} is already optimized; re-export from Unity to start over.`);
  process.exit(0);
}

const spawns = raw.getRoot().listNodes()
  .filter((n) => n.getName().startsWith('Spawn_'))
  .map((n) => ({ name: n.getName(), t: n.getWorldTranslation(), r: n.getWorldRotation() }));
if (spawns.length === 0) throw new Error(`No Spawn_* nodes found in ${input}`);

const tmp = join(mkdtempSync(join(tmpdir(), 'office-glb-')), 'optimized.glb');
const cli = join(process.cwd(), 'node_modules', '@gltf-transform', 'cli', 'bin', 'cli.js');
execFileSync(process.execPath, [
  cli, 'optimize', input, tmp,
  '--compress', 'false',         // Draco is applied below with higher position precision
  '--instance', 'false',        // keep plain meshes: simpler BVH collider + fewer GPU paths
  '--palette', 'false',         // keep per-material PBR factors (glass, emissive)
  '--simplify', 'false',        // geometry is already low-poly; don't distort thin panels
  '--texture-compress', 'false',
], { stdio: 'inherit' });

const doc = await io.read(tmp);
const root = doc.getRoot();
const scene = root.getDefaultScene() ?? root.listScenes()[0];
const waypoints = doc.createNode('Waypoints');
scene.addChild(waypoints);
for (const s of spawns) {
  waypoints.addChild(doc.createNode(s.name).setTranslation(s.t).setRotation(s.r));
}
await doc.transform(draco({ method: 'edgebreaker', quantizePosition: 16, quantizeNormal: 10 }));
root.getAsset().extras = { ...(root.getAsset().extras ?? {}), [MARK]: true };
await io.write(output, doc);
rmSync(tmp, { force: true });

const bytes = statSync(output).size;
const tris = root.listMeshes().reduce((sum, m) => sum + m.listPrimitives()
  .reduce((s, p) => s + (p.getIndices()?.getCount() ?? 0) / 3, 0), 0);
console.log(`${output}: ${(bytes / 1024).toFixed(1)} KB, ${root.listMeshes().length} meshes, ` +
  `${Math.round(tris)} triangles, spawns: ${spawns.map((s) => s.name).join(', ')}`);
if (bytes > MAX_BYTES) {
  console.error(`Optimized model exceeds ${MAX_BYTES / 1024 / 1024} MB budget.`);
  process.exit(1);
}
