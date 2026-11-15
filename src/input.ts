import { Euler, MathUtils, Quaternion, Vector3 } from 'three';
import type { Player } from './player';

const LOOK_MOUSE = 0.0032;   // rad per px (drag)
const LOOK_LOCK = 0.0022;    // rad per px (pointer lock)
const LOOK_TOUCH = 0.0055;   // rad per px (touch drag)
const JOY_RADIUS = 56;       // px

/**
 * Unified desktop + mobile input. Produces a movement intent (forward/strafe in -1..1)
 * and applies look deltas straight to the player.
 */
export class Input {
  forward = 0;
  strafe = 0;
  running = false;
  /** Fires on any deliberate movement/look so callers can cancel a room glide. */
  onActivity: () => void = () => {};

  private keys = new Set<string>();
  private joyId: number | null = null;
  private joyOrigin = { x: 0, y: 0 };
  private joyVec = { x: 0, y: 0 };
  private lookId: number | null = null;
  private lookLast = { x: 0, y: 0 };
  private mouseDown = false;

  constructor(
    private readonly canvas: HTMLCanvasElement,
    private readonly player: Player,
    private readonly joyEl: HTMLElement,
    private readonly knobEl: HTMLElement,
  ) {
    window.addEventListener('keydown', (e) => this.onKey(e, true));
    window.addEventListener('keyup', (e) => this.onKey(e, false));
    window.addEventListener('blur', () => { this.keys.clear(); this.mouseDown = false; });

    canvas.addEventListener('pointerdown', (e) => this.onDown(e));
    window.addEventListener('pointermove', (e) => this.onMove(e));
    window.addEventListener('pointerup', (e) => this.onUp(e));
    window.addEventListener('pointercancel', (e) => this.onUp(e));
    canvas.addEventListener('dblclick', () => {
      if (!this.isLocked()) canvas.requestPointerLock?.();
    });
    canvas.addEventListener('contextmenu', (e) => e.preventDefault());
  }

  isLocked(): boolean {
    return document.pointerLockElement === this.canvas;
  }

  togglePointerLock() {
    if (this.isLocked()) document.exitPointerLock();
    else this.canvas.requestPointerLock?.();
  }

  /** Recomputes the movement intent from keys + joystick; call once per frame. */
  poll() {
    const k = this.keys;
    let f = 0, s = 0;
    if (k.has('KeyW') || k.has('ArrowUp')) f += 1;
    if (k.has('KeyS') || k.has('ArrowDown')) f -= 1;
    if (k.has('KeyD') || k.has('ArrowRight')) s += 1;
    if (k.has('KeyA') || k.has('ArrowLeft')) s -= 1;
    if (f !== 0 && s !== 0) { f *= Math.SQRT1_2; s *= Math.SQRT1_2; }
    if (this.joyId !== null) {
      f += -this.joyVec.y;
      s += this.joyVec.x;
    }
    this.forward = MathUtils.clamp(f, -1, 1);
    this.strafe = MathUtils.clamp(s, -1, 1);
    this.running = k.has('ShiftLeft') || k.has('ShiftRight') || Math.hypot(this.joyVec.x, this.joyVec.y) > 0.95;
    if (this.forward !== 0 || this.strafe !== 0) this.onActivity();
  }

  private onKey(e: KeyboardEvent, down: boolean) {
    if (e.target instanceof HTMLInputElement) return;
    if (down) this.keys.add(e.code); else this.keys.delete(e.code);
    if (e.code.startsWith('Arrow') || e.code === 'Space') e.preventDefault();
  }

  private onDown(e: PointerEvent) {
    if (e.pointerType === 'touch' || e.pointerType === 'pen') {
      const leftSide = e.clientX < window.innerWidth * 0.45;
      if (leftSide && this.joyId === null) {
        this.joyId = e.pointerId;
        this.joyOrigin = { x: e.clientX, y: e.clientY };
        this.joyVec = { x: 0, y: 0 };
        this.joyEl.style.transform = `translate(${e.clientX - JOY_RADIUS}px, ${e.clientY - JOY_RADIUS}px)`;
        this.knobEl.style.transform = 'translate(0px, 0px)';
        this.joyEl.classList.add('active');
      } else if (this.lookId === null) {
        this.lookId = e.pointerId;
        this.lookLast = { x: e.clientX, y: e.clientY };
      }
      this.canvas.setPointerCapture?.(e.pointerId);
      e.preventDefault();
    } else if (e.button === 0 || e.button === 2) {
      this.mouseDown = true;
      this.lookLast = { x: e.clientX, y: e.clientY };
    }
  }

  private onMove(e: PointerEvent) {
    if (e.pointerType === 'mouse') {
      if (this.isLocked()) {
        this.look(e.movementX * LOOK_LOCK, e.movementY * LOOK_LOCK);
      } else if (this.mouseDown) {
        this.look((e.clientX - this.lookLast.x) * LOOK_MOUSE, (e.clientY - this.lookLast.y) * LOOK_MOUSE);
        this.lookLast = { x: e.clientX, y: e.clientY };
      }
      return;
    }
    if (e.pointerId === this.joyId) {
      let dx = e.clientX - this.joyOrigin.x, dy = e.clientY - this.joyOrigin.y;
      const len = Math.hypot(dx, dy);
      if (len > JOY_RADIUS) { dx *= JOY_RADIUS / len; dy *= JOY_RADIUS / len; }
      this.knobEl.style.transform = `translate(${dx}px, ${dy}px)`;
      // small dead zone, then remap to 0..1
      const m = Math.min(1, len / JOY_RADIUS);
      const scaled = m < 0.12 ? 0 : (m - 0.12) / 0.88;
      const n = Math.max(Math.hypot(dx, dy), 1e-6);
      this.joyVec = { x: (dx / n) * scaled, y: (dy / n) * scaled };
    } else if (e.pointerId === this.lookId) {
      this.look((e.clientX - this.lookLast.x) * LOOK_TOUCH, (e.clientY - this.lookLast.y) * LOOK_TOUCH);
      this.lookLast = { x: e.clientX, y: e.clientY };
    }
  }

  private onUp(e: PointerEvent) {
    if (e.pointerType === 'mouse') { this.mouseDown = false; return; }
    if (e.pointerId === this.joyId) {
      this.joyId = null;
      this.joyVec = { x: 0, y: 0 };
      this.joyEl.classList.remove('active');
    }
    if (e.pointerId === this.lookId) this.lookId = null;
  }

  private look(dx: number, dy: number) {
    if (dx === 0 && dy === 0) return;
    this.onActivity();
    this.player.look(-dx, -dy);
  }
}

// ---------------------------------------------------------------------------------- gyro

type OrientationPermission = { requestPermission?: () => Promise<'granted' | 'denied'> };

const _euler = new Euler();
const _q1 = new Quaternion(-Math.sqrt(0.5), 0, 0, Math.sqrt(0.5)); // -90° about X (camera looks out the back of the device)
const _zee = new Vector3(0, 0, 1);
const _q0 = new Quaternion();

/** "Magic Window" look: tilting/turning the phone looks around the office. */
export class Gyro {
  enabled = false;
  private last: DeviceOrientationEvent | null = null;
  private readonly handler = (e: DeviceOrientationEvent) => { this.last = e; };

  constructor(private readonly player: Player) {}

  static supported(): boolean {
    return typeof window !== 'undefined' && 'DeviceOrientationEvent' in window &&
      (navigator.maxTouchPoints > 0 || 'ontouchstart' in window);
  }

  async enable(): Promise<boolean> {
    const DOE = (window as unknown as { DeviceOrientationEvent: OrientationPermission }).DeviceOrientationEvent;
    if (typeof DOE.requestPermission === 'function') {
      try {
        if ((await DOE.requestPermission()) !== 'granted') return false;
      } catch {
        return false;
      }
    }
    window.addEventListener('deviceorientation', this.handler);
    this.enabled = true;
    // Wait briefly for a first reading; some desktop browsers expose the API but never fire.
    const ok = await new Promise<boolean>((resolve) => {
      const start = performance.now();
      const check = () => {
        if (this.last && this.last.alpha !== null) resolve(true);
        else if (performance.now() - start > 1200) resolve(false);
        else requestAnimationFrame(check);
      };
      check();
    });
    if (!ok) { this.disable(); return false; }
    // Keep the current heading when switching modes.
    const heading = this.player.headingYaw();
    this.player.gyroYawOffset = 0;
    this.player.deviceQuat = new Quaternion();
    this.update();
    this.player.setHeading(heading);
    return true;
  }

  disable() {
    window.removeEventListener('deviceorientation', this.handler);
    if (this.player.deviceQuat) {
      const heading = this.player.headingYaw();
      this.player.deviceQuat = null;
      this.player.pitch = 0;
      this.player.yaw = heading;
    }
    this.enabled = false;
    this.last = null;
  }

  update() {
    const e = this.last;
    const q = this.player.deviceQuat;
    if (!this.enabled || !e || !q || e.alpha === null) return;
    const alpha = MathUtils.degToRad(e.alpha ?? 0);
    const beta = MathUtils.degToRad(e.beta ?? 0);
    const gamma = MathUtils.degToRad(e.gamma ?? 0);
    const orient = MathUtils.degToRad(screen.orientation?.angle ?? (window as unknown as { orientation?: number }).orientation ?? 0);
    _euler.set(beta, alpha, -gamma, 'YXZ');
    q.setFromEuler(_euler);
    q.multiply(_q1);
    q.multiply(_q0.setFromAxisAngle(_zee, -orient));
  }
}
