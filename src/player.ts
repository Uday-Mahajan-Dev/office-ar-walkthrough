import { Box3, Group, Line3, MathUtils, Quaternion, Vector3, type PerspectiveCamera } from 'three';
import type { MeshBVH } from 'three-mesh-bvh';
import { angleDelta } from './world';

export const EYE_HEIGHT = 1.65;
export const CAPSULE_RADIUS = 0.3;
/** Capsule core segment heights above the floor (bottom sphere clears rugs/thresholds). */
const SEG_LOW = 0.38;
const SEG_HIGH = 1.35;
const MAX_STEP = 0.12; // metres per collision sub-step (prevents tunnelling through thin glass)

const _seg = new Line3();
const _box = new Box3();
const _triPoint = new Vector3();
const _capPoint = new Vector3();
const _dir = new Vector3();
const _normal = new Vector3();
const _v = new Vector3();
const _q = new Quaternion();
const _yawQ = new Quaternion();
const _up = new Vector3(0, 1, 0);

interface Glide {
  from: Vector3;
  to: Vector3;
  fromYaw: number;
  dYaw: number;
  t: number;
  duration: number;
}

/**
 * First-person player. `rig` sits at the feet (y = 0); the camera is its child at eye height,
 * which also makes the rig the "dolly" for WebXR sessions.
 */
export class Player {
  readonly rig = new Group();
  yaw = 0;
  pitch = 0;
  /** Device orientation (Magic Window) — when set, it drives the view instead of yaw/pitch. */
  deviceQuat: Quaternion | null = null;
  /** Extra yaw applied on top of the device orientation (touch-drag + room jumps). */
  gyroYawOffset = 0;
  /** True while a WebXR session drives the camera pose. */
  xr = false;
  private glide: Glide | null = null;

  constructor(readonly camera: PerspectiveCamera, private readonly collider: MeshBVH, private readonly limits: Box3) {
    this.rig.name = 'PlayerRig';
    this.rig.add(camera);
    camera.position.set(0, EYE_HEIGHT, 0);
    camera.rotation.order = 'YXZ';
  }

  get gliding(): boolean {
    return this.glide !== null;
  }

  /** Yaw of the current horizontal view direction (works for mouse, touch, gyro and XR). */
  headingYaw(): number {
    if (!this.deviceQuat && !this.xr) return this.yaw;
    this.camera.getWorldQuaternion(_q);
    _v.set(0, 0, -1).applyQuaternion(_q);
    if (_v.x * _v.x + _v.z * _v.z < 1e-4) _v.set(0, 1, 0).applyQuaternion(_q).negate();
    return Math.atan2(-_v.x, -_v.z);
  }

  teleport(eye: Vector3, yaw: number) {
    this.glide = null;
    this.rig.position.set(eye.x, 0, eye.z);
    this.setHeading(yaw);
  }

  /** Smoothly glides (ignoring collision) to a waypoint. */
  glideTo(eye: Vector3, yaw: number) {
    const from = this.rig.position.clone();
    const to = new Vector3(eye.x, 0, eye.z);
    const fromYaw = this.headingYaw();
    const dist = from.distanceTo(to);
    this.glide = {
      from, to, fromYaw,
      dYaw: angleDelta(fromYaw, yaw),
      t: 0,
      duration: MathUtils.clamp(0.6 + dist * 0.09, 0.8, 2.0),
    };
  }

  cancelGlide() {
    this.glide = null;
  }

  look(dYaw: number, dPitch: number) {
    if (this.deviceQuat) {
      this.gyroYawOffset += dYaw;
      return;
    }
    this.yaw += dYaw;
    this.pitch = MathUtils.clamp(this.pitch + dPitch, -1.35, 1.35);
  }

  /**
   * Walk relative to the view heading. forward/strafe in -1..1; speed in m/s.
   * Collision is resolved against the static BVH with a vertical capsule.
   */
  walk(forward: number, strafe: number, speed: number, dt: number, headOffset?: Vector3) {
    if (this.glide || (forward === 0 && strafe === 0)) return;
    const yaw = this.headingYaw();
    const sin = Math.sin(yaw), cos = Math.cos(yaw);
    // three camera forward at yaw θ is (-sinθ, 0, -cosθ); right is (cosθ, 0, -sinθ)
    const dx = (-sin * forward + cos * strafe) * speed * dt;
    const dz = (-cos * forward - sin * strafe) * speed * dt;
    this.moveBy(dx, dz, headOffset);
  }

  /** Moves the rig horizontally with sub-stepped capsule collision. */
  moveBy(dx: number, dz: number, headOffset?: Vector3) {
    const len = Math.hypot(dx, dz);
    const steps = Math.max(1, Math.ceil(len / MAX_STEP));
    const ox = headOffset?.x ?? 0, oz = headOffset?.z ?? 0;
    for (let i = 0; i < steps; i++) {
      _v.set(this.rig.position.x + ox + dx / steps, 0, this.rig.position.z + oz + dz / steps);
      this.resolve(_v);
      this.rig.position.x = _v.x - ox;
      this.rig.position.z = _v.z - oz;
    }
  }

  /** Pushes a feet position (x/z) out of any geometry the capsule overlaps. */
  resolve(pos: Vector3) {
    const r = CAPSULE_RADIUS;
    for (let iter = 0; iter < 4; iter++) {
      _seg.start.set(pos.x, SEG_LOW, pos.z);
      _seg.end.set(pos.x, SEG_HIGH, pos.z);
      _box.makeEmpty();
      _box.expandByPoint(_seg.start).expandByPoint(_seg.end);
      _box.min.addScalar(-r);
      _box.max.addScalar(r);
      let hit = false;
      this.collider.shapecast({
        intersectsBounds: (box) => box.intersectsBox(_box),
        intersectsTriangle: (tri) => {
          const dist = tri.closestPointToSegment(_seg, _triPoint, _capPoint);
          if (dist >= r) return false;
          _dir.subVectors(_capPoint, _triPoint);
          _dir.y = 0;
          if (_dir.lengthSq() < 1e-10) {
            tri.getNormal(_normal);
            _dir.set(_normal.x, 0, _normal.z);
            if (_dir.lengthSq() < 1e-10) return false;
          }
          _dir.normalize();
          const depth = r - dist;
          _seg.start.addScaledVector(_dir, depth);
          _seg.end.addScaledVector(_dir, depth);
          hit = true;
          return false;
        },
      });
      pos.x = _seg.start.x;
      pos.z = _seg.start.z;
      if (!hit) break;
    }
    // Belt and braces: never leave the building footprint.
    pos.x = MathUtils.clamp(pos.x, this.limits.min.x + r, this.limits.max.x - r);
    pos.z = MathUtils.clamp(pos.z, this.limits.min.z + r, this.limits.max.z - r);
  }

  update(dt: number) {
    if (this.glide) {
      const g = this.glide;
      g.t = Math.min(1, g.t + dt / g.duration);
      const e = g.t < 0.5 ? 4 * g.t ** 3 : 1 - (-2 * g.t + 2) ** 3 / 2; // easeInOutCubic
      this.rig.position.lerpVectors(g.from, g.to, e);
      this.setHeading(g.fromYaw + g.dYaw * e);
      if (g.t >= 1) this.glide = null;
    }
    if (this.xr) return;
    if (this.deviceQuat) {
      _yawQ.setFromAxisAngle(_up, this.gyroYawOffset);
      this.camera.quaternion.multiplyQuaternions(_yawQ, this.deviceQuat);
    } else {
      this.camera.rotation.set(this.pitch, this.yaw, 0, 'YXZ');
    }
  }

  /** Points the view at `yaw` in whichever look mode is active. */
  setHeading(yaw: number) {
    if (this.xr) return;
    if (this.deviceQuat) {
      _yawQ.setFromAxisAngle(_up, this.gyroYawOffset);
      this.camera.quaternion.multiplyQuaternions(_yawQ, this.deviceQuat);
      this.gyroYawOffset += angleDelta(this.headingYaw(), yaw);
    } else {
      this.yaw = yaw;
    }
  }
}
