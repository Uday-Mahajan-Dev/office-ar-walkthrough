import './style.css';
import {
  Color, DirectionalLight, HemisphereLight, NeutralToneMapping, PerspectiveCamera, PMREMGenerator,
  Scene, Timer, Vector3, WebGLRenderer,
} from 'three';
import { RoomEnvironment } from 'three/examples/jsm/environments/RoomEnvironment.js';
import { loadOffice, makeOutdoor, ROOMS, type RoomName, type Spawn } from './world';
import { Player } from './player';
import { Gyro, Input } from './input';
import { XRSystem, type XRMode } from './xr';

const $ = <T extends HTMLElement = HTMLElement>(sel: string) => document.querySelector(sel) as T;

const WALK_SPEED = 1.6; // m/s
const RUN_SPEED = 3.0;

// ------------------------------------------------------------------ renderer / scene
const canvas = $<HTMLCanvasElement>('#scene');
const isTouch = navigator.maxTouchPoints > 0 || 'ontouchstart' in window;
const renderer = new WebGLRenderer({
  canvas,
  antialias: window.devicePixelRatio < 2, // high-DPR phones get AA "for free" from density
  alpha: true,
  powerPreference: 'high-performance',
});
renderer.setPixelRatio(Math.min(window.devicePixelRatio, 1.5));
renderer.setSize(window.innerWidth, window.innerHeight);
renderer.toneMapping = NeutralToneMapping;
renderer.toneMappingExposure = 0.95;
renderer.shadowMap.enabled = false; // zero real-time shadow maps

const SKY = new Color('#dde6ee');
const scene = new Scene();
scene.background = SKY;

const camera = new PerspectiveCamera(isTouch ? 75 : 70, window.innerWidth / window.innerHeight, 0.05, 250);

// Lightweight lighting: hemisphere + directional (no shadows) + emissive strips, plus a tiny
// prefiltered RoomEnvironment (generated once) so metals/glass have something to reflect.
const pmrem = new PMREMGenerator(renderer);
scene.environment = pmrem.fromScene(new RoomEnvironment(), 0.04).texture;
scene.environmentIntensity = 0.45;
pmrem.dispose();
scene.add(new HemisphereLight('#f5f8ff', '#b3aca1', 1.5));
const sun = new DirectionalLight('#fff3e2', 1.5);
sun.position.set(-6, 10, -5);
scene.add(sun);
const fill = new DirectionalLight('#dfe9ff', 0.45);
fill.position.set(5, 6, 8);
scene.add(fill);
const outdoor = makeOutdoor();
scene.add(outdoor);

// ------------------------------------------------------------------ HUD elements
const loader = $('#loader');
const barFill = $('#bar-fill');
const loaderText = $('#loader-text');
const pills = $('#rooms');
const helpPanel = $('#help');
const btnHelp = $<HTMLButtonElement>('#btn-help');
const btnGyro = $<HTMLButtonElement>('#btn-gyro');
const btnLock = $<HTMLButtonElement>('#btn-lock');
const btnVR = $<HTMLButtonElement>('#btn-vr');
const btnAR = $<HTMLButtonElement>('#btn-ar');
const btnExitXR = $<HTMLButtonElement>('#btn-exit-xr');
const toast = $('#toast');
const hud = $('#hud');

document.body.classList.toggle('touch', isTouch);

let shownProgress = 0;
let targetProgress = 0;
function setProgress(f: number) {
  targetProgress = Math.max(targetProgress, f);
}
// Smoothly animate the bar (and creep forward if the server sends no Content-Length).
const progressTimer = window.setInterval(() => {
  if (targetProgress < 0.9) targetProgress = Math.max(targetProgress, shownProgress + 0.004);
  shownProgress += (targetProgress - shownProgress) * 0.25;
  barFill.style.transform = `scaleX(${shownProgress.toFixed(3)})`;
  loaderText.textContent = `Loading office… ${Math.round(shownProgress * 100)}%`;
}, 50);

let toastTimer = 0;
function showToast(msg: string, ms = 2600) {
  toast.textContent = msg;
  toast.classList.add('show');
  window.clearTimeout(toastTimer);
  toastTimer = window.setTimeout(() => toast.classList.remove('show'), ms);
}

// ------------------------------------------------------------------ boot
async function boot() {
  const office = await loadOffice('/office.glb', setProgress);
  scene.add(office.root);

  const player = new Player(camera, office.collider, office.bounds);
  scene.add(player.rig);
  const start = office.spawns.get('Reception')!;
  player.teleport(start.position, start.yaw);

  const input = new Input(canvas, player, $('#joystick'), $('#joystick .knob'));
  const gyro = new Gyro(player);
  const xr = new XRSystem(renderer, scene, player, office.collider, hud);

  input.onActivity = () => player.cancelGlide();

  // Room quick-jump pills
  const buttons = new Map<RoomName, HTMLButtonElement>();
  for (const room of ROOMS) {
    const spawn = office.spawns.get(room);
    if (!spawn) continue;
    const b = document.createElement('button');
    b.className = 'pill';
    b.textContent = room;
    b.addEventListener('click', () => goTo(spawn));
    pills.appendChild(b);
    buttons.set(room, b);
  }
  function goTo(spawn: Spawn) {
    if (xr.presenting) xr.glideTo(spawn.position, spawn.yaw);
    else player.glideTo(spawn.position, spawn.yaw);
    setActive(spawn.name);
  }
  let active: RoomName | null = null;
  function setActive(room: RoomName) {
    if (room === active) return;
    active = room;
    for (const [r, b] of buttons) b.classList.toggle('active', r === room);
    // Narrow phones scroll the pill bar horizontally: keep the active room visible.
    const btn = buttons.get(room);
    if (btn && pills.scrollWidth > pills.clientWidth) {
      pills.scrollTo({ left: btn.offsetLeft - (pills.clientWidth - btn.offsetWidth) / 2, behavior: 'smooth' });
    }
  }
  // Highlight the room whose waypoint is closest (cheap, runs a few times per second).
  const head = new Vector3();
  function trackRoom() {
    camera.getWorldPosition(head);
    let best: Spawn | null = null, bestD = Infinity;
    for (const s of office.spawns.values()) {
      const d = (s.position.x - head.x) ** 2 + (s.position.z - head.z) ** 2;
      if (d < bestD) { bestD = d; best = s; }
    }
    if (best && !player.gliding) setActive(best.name);
  }
  setActive('Reception');
  window.setInterval(trackRoom, 300);

  // Controls panel
  btnHelp.addEventListener('click', () => {
    const open = helpPanel.hasAttribute('hidden');
    helpPanel.toggleAttribute('hidden', !open);
    btnHelp.classList.toggle('active', open);
  });

  // Gyro "Magic Window"
  if (Gyro.supported()) {
    btnGyro.hidden = false;
    btnGyro.addEventListener('click', async () => {
      if (gyro.enabled) {
        gyro.disable();
        btnGyro.classList.remove('active');
        showToast('Gyro look off');
      } else if (await gyro.enable()) {
        btnGyro.classList.add('active');
        showToast('Gyro look on — turn your phone to look around');
      } else {
        showToast('Motion sensors unavailable on this device');
      }
    });
  }

  // Desktop pointer lock
  if (!isTouch) {
    btnLock.hidden = false;
    btnLock.addEventListener('click', () => input.togglePointerLock());
    document.addEventListener('pointerlockchange', () => {
      btnLock.classList.toggle('active', input.isLocked());
      if (input.isLocked()) showToast('Mouse look locked — press Esc to release');
    });
  }

  // WebXR
  const support = await XRSystem.supported();
  const startXR = async (mode: XRMode) => {
    try {
      await xr.start(mode);
    } catch (err) {
      console.warn(err);
      showToast(`Couldn't start ${mode === 'immersive-ar' ? 'AR' : 'VR'}: ${(err as Error).message}`);
    }
  };
  if (support.vr) { btnVR.hidden = false; btnVR.addEventListener('click', () => startXR('immersive-vr')); }
  if (support.ar) { btnAR.hidden = false; btnAR.addEventListener('click', () => startXR('immersive-ar')); }
  btnExitXR.addEventListener('click', () => xr.stop());
  xr.onStart = (mode) => {
    if (gyro.enabled) { gyro.disable(); btnGyro.classList.remove('active'); }
    document.body.classList.add('in-xr');
    if (mode === 'immersive-ar') {
      document.body.classList.add('in-ar');
      scene.background = null;
      outdoor.visible = false;
      renderer.setClearAlpha(0);
    }
  };
  xr.onEnd = () => {
    document.body.classList.remove('in-xr', 'in-ar');
    scene.background = SKY;
    outdoor.visible = true;
    renderer.setClearAlpha(1);
    onResize();
  };

  // ------------------------------------------------------------------ loop
  if (import.meta.env.DEV) {
    Object.assign(window, {
      __office: { player, office, input, renderFrame: () => { player.update(0); renderer.render(scene, camera); } },
    });
  }

  const timer = new Timer();
  timer.connect(document);
  renderer.setAnimationLoop((time) => {
    timer.update(time);
    const dt = Math.min(timer.getDelta(), 0.05);
    if (xr.presenting) {
      xr.update(dt);
    } else {
      input.poll();
      gyro.update();
      player.walk(input.forward, input.strafe, input.running ? RUN_SPEED : WALK_SPEED, dt);
    }
    player.update(dt);
    renderer.render(scene, camera);
  });

  // Reveal
  setProgress(1);
  window.setTimeout(() => {
    window.clearInterval(progressTimer);
    barFill.style.transform = 'scaleX(1)';
    loaderText.textContent = 'Loading office… 100%';
    loader.classList.add('done');
    document.body.classList.add('ready');
    showToast(isTouch ? 'Left thumb: walk · Right side: drag to look' : 'WASD / arrows to walk · drag to look', 4200);
  }, 250);
}

function onResize() {
  camera.aspect = window.innerWidth / window.innerHeight;
  camera.updateProjectionMatrix();
  renderer.setSize(window.innerWidth, window.innerHeight);
}
window.addEventListener('resize', onResize);

boot().catch((err: unknown) => {
  console.error(err);
  window.clearInterval(progressTimer);
  loaderText.textContent = 'Failed to load the office model. Please refresh.';
  loader.classList.add('error');
});
