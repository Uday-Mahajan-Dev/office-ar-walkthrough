import {
  BufferGeometry, DoubleSide, Float32BufferAttribute, Group, Line, LineBasicMaterial, Matrix4, Mesh,
  MeshBasicMaterial, Quaternion, Ray, RingGeometry, Vector3, type WebGLRenderer, type Scene,
} from 'three';
import type { MeshBVH } from 'three-mesh-bvh';
import { type Player, EYE_HEIGHT } from './player';

export type XRMode = 'immersive-vr' | 'immersive-ar';

const DEAD_ZONE = 0.18;
const SNAP_ANGLE = Math.PI / 6; // 30°
const XR_SPEED = 1.5;            // m/s

const _head = new Vector3();
const _offset = new Vector3();
const _mat = new Matrix4();
const _ray = new Ray();
const _q = new Quaternion();
const _up = new Vector3(0, 1, 0);

interface Hand {
  controller: Group;
  pointer: Line;
  handedness: XRHandedness | 'unknown';
  aiming: boolean;
}

/**
 * WebXR immersive-vr / immersive-ar support:
 *  - left thumbstick: smooth locomotion (head-relative, collides like the desktop player)
 *  - right thumbstick: 30° snap turn
 *  - trigger / screen tap: point at the floor and release to teleport
 * Physical walking (6DoF) moves the head inside the rig, so users can also just walk.
 */
export class XRSystem {
  session: XRSession | null = null;
  mode: XRMode | null = null;
  onStart: (mode: XRMode) => void = () => {};
  onEnd: () => void = () => {};

  private hands: Hand[] = [];
  private reticle: Mesh;
  private snapArmed = true;

  constructor(
    private readonly renderer: WebGLRenderer,
    scene: Scene,
    private readonly player: Player,
    private readonly collider: MeshBVH,
    private readonly overlay: HTMLElement,
  ) {
    renderer.xr.enabled = true;
    renderer.xr.setReferenceSpaceType('local-floor');

    this.reticle = new Mesh(
      new RingGeometry(0.16, 0.22, 32).rotateX(-Math.PI / 2),
      new MeshBasicMaterial({ color: 0x7fe3ff, transparent: true, opacity: 0.9, side: DoubleSide, depthWrite: false }),
    );
    this.reticle.visible = false;
    this.reticle.renderOrder = 10;
    scene.add(this.reticle);

    const lineGeo = new BufferGeometry();
    lineGeo.setAttribute('position', new Float32BufferAttribute([0, 0, 0, 0, 0, -1], 3));
    for (let i = 0; i < 2; i++) {
      const controller = renderer.xr.getController(i);
      const pointer = new Line(lineGeo, new LineBasicMaterial({ color: 0x7fe3ff, transparent: true, opacity: 0.7 }));
      pointer.scale.z = 4;
      pointer.visible = false;
      controller.add(pointer);
      const hand: Hand = { controller, pointer, handedness: 'unknown', aiming: false };
      controller.addEventListener('connected', (e) => {
        const src = (e as unknown as { data: XRInputSource }).data;
        hand.handedness = src.handedness;
        pointer.visible = src.targetRayMode === 'tracked-pointer';
      });
      controller.addEventListener('disconnected', () => { hand.aiming = false; pointer.visible = false; });
      controller.addEventListener('selectstart', () => { hand.aiming = true; });
      controller.addEventListener('selectend', () => {
        hand.aiming = false;
        const target = this.floorHit(hand.controller);
        if (target) this.teleportHeadTo(target);
        this.reticle.visible = false;
      });
      player.rig.add(controller);
      this.hands.push(hand);
    }

    // Taps on the DOM overlay (AR) must not also fire XR select events.
    overlay.addEventListener('beforexrselect', (e) => e.preventDefault());
  }

  static async supported(): Promise<{ vr: boolean; ar: boolean }> {
    const xr = navigator.xr;
    if (!xr || !window.isSecureContext) return { vr: false, ar: false };
    const [vr, ar] = await Promise.all([
      xr.isSessionSupported('immersive-vr').catch(() => false),
      xr.isSessionSupported('immersive-ar').catch(() => false),
    ]);
    return { vr, ar };
  }

  get presenting(): boolean {
    return this.renderer.xr.isPresenting;
  }

  async start(mode: XRMode) {
    if (!navigator.xr || this.session) return;
    const init: XRSessionInit = {
      optionalFeatures: ['local-floor', 'bounded-floor', 'hand-tracking', ...(mode === 'immersive-ar' ? ['dom-overlay'] : [])],
    };
    if (mode === 'immersive-ar') init.domOverlay = { root: this.overlay };
    const session = await navigator.xr.requestSession(mode, init);
    this.session = session;
    this.mode = mode;

    // Keep the player's current spot + heading: the headset's forward maps to the current view.
    const heading = this.player.headingYaw();
    this.player.cancelGlide();
    this.player.xr = true;
    this.player.rig.rotation.set(0, heading, 0);

    session.addEventListener('end', () => this.handleEnd());
    await this.renderer.xr.setSession(session);
    this.onStart(mode);
  }

  async stop() {
    await this.session?.end();
  }

  private handleEnd() {
    const heading = this.player.headingYaw();
    this.session = null;
    this.mode = null;
    this.player.xr = false;
    this.player.rig.rotation.set(0, 0, 0);
    this.player.camera.position.set(0, EYE_HEIGHT, 0);
    this.player.pitch = 0;
    this.player.setHeading(heading);
    this.reticle.visible = false;
    for (const h of this.hands) h.aiming = false;
    this.onEnd();
  }

  /** World-space head position (feet height) offset from the rig origin. */
  headOffset(target: Vector3): Vector3 {
    this.player.camera.getWorldPosition(_head);
    return target.set(_head.x - this.player.rig.position.x, 0, _head.z - this.player.rig.position.z);
  }

  /** Glide so that the user's head (not the rig origin) lands on the waypoint. */
  glideTo(eye: Vector3, yaw: number) {
    this.headOffset(_offset);
    this.player.glideTo(new Vector3(eye.x - _offset.x, eye.y, eye.z - _offset.z), yaw);
  }

  update(dt: number) {
    const session = this.session;
    if (!session || !this.presenting) return;

    for (const src of session.inputSources) {
      const gp = src.gamepad;
      if (!gp || gp.axes.length < 2) continue;
      const x = gp.axes.length >= 4 ? gp.axes[2] : gp.axes[0];
      const y = gp.axes.length >= 4 ? gp.axes[3] : gp.axes[1];
      const ax = Math.abs(x) > DEAD_ZONE ? x : 0;
      const ay = Math.abs(y) > DEAD_ZONE ? y : 0;
      if (src.handedness === 'right') {
        if (this.snapArmed && Math.abs(ax) > 0.6) {
          this.snapTurn(-Math.sign(ax) * SNAP_ANGLE);
          this.snapArmed = false;
        } else if (Math.abs(ax) < 0.3) {
          this.snapArmed = true;
        }
      } else if (ax !== 0 || ay !== 0) {
        this.player.cancelGlide();
        this.headOffset(_offset);
        this.player.walk(-ay, ax, XR_SPEED, dt, _offset);
      }
    }

    // Teleport preview for whichever controller is aiming.
    let shown = false;
    for (const h of this.hands) {
      if (!h.aiming || !h.pointer.visible) continue;
      const hit = this.floorHit(h.controller);
      if (hit) {
        this.reticle.position.copy(hit).setY(hit.y + 0.01);
        shown = true;
      }
    }
    this.reticle.visible = shown;
  }

  private snapTurn(angle: number) {
    const rig = this.player.rig;
    this.player.camera.getWorldPosition(_head);
    _q.setFromAxisAngle(_up, angle);
    rig.position.sub(_head).applyQuaternion(_q).add(_head);
    rig.position.y = 0;
    rig.rotation.y += angle;
  }

  private floorHit(controller: Group): Vector3 | null {
    controller.updateMatrixWorld();
    _mat.identity().extractRotation(controller.matrixWorld);
    _ray.origin.setFromMatrixPosition(controller.matrixWorld);
    _ray.direction.set(0, 0, -1).applyMatrix4(_mat).normalize();
    const hit = this.collider.raycastFirst(_ray, DoubleSide, 0, 30);
    if (!hit || !hit.face) return null;
    // Only floors / rugs are valid teleport targets.
    if (hit.face.normal.y < 0.7 || hit.point.y > 0.15) return null;
    return hit.point.clone();
  }

  private teleportHeadTo(target: Vector3) {
    this.player.cancelGlide();
    this.headOffset(_offset);
    const feet = new Vector3(target.x, 0, target.z);
    this.player.resolve(feet);
    this.player.rig.position.set(feet.x - _offset.x, 0, feet.z - _offset.z);
  }
}
