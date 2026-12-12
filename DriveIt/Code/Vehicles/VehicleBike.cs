using DriveIt.Settings;
using DriveIt.Utils;
using UnityEngine;

namespace DriveIt.Vehicles
{
    // Single-track (two-wheel) vehicle.
    //
    // Model
    //  - The chassis is an ordinary free rigidbody. There are NO rotation constraints and the transform is never
    //    written to; everything goes through forces and torques so PhysX stays consistent with the wheel solver.
    //  - Two in-line wheels (front steerable, rear driven/braked) use the same suspension and tire solver as the
    //    other wheeled vehicles (VehicleGeneric.ApplyTireForces).
    //  - Roll is the only unstable degree of freedom of a single-track vehicle. A "rider" PD controller applies a
    //    roll torque that drives the lean angle toward the angle at which gravity plus the measured lateral
    //    acceleration point straight down the frame:  tan(lean) = a_lat / g.  At rest the target is zero, so the
    //    bike stands upright (as if on a kickstand); in the air it relaxes toward upright with reduced authority.
    //  - Steering angle is speed-limited to what the tires can hold (a_lat = v^2 * tan(delta) / L), which is what a
    //    rider effectively does. The same value drives the visual handlebar/tyre angle.
    //  - If the lean exceeds LEAN_CRASH_DEG the rider lets go and the bike falls over under normal physics until
    //    the reset key puts it upright again.
    public class VehicleBike : VehicleGeneric
    {
        private static readonly float[] ENGINE_GEAR_RATIOS = { -30.0f, 0.0f, 15.0f, 8.5f, 5.67f, 4.25f, 3.4f, 2.83f, 2.43f, 2.13f };
        private static readonly string[] ENGINE_GEAR_NAMES = { "R", "N", "1", "2", "3", "4", "5", "6", "7", "8" };
        private const int ENGINE_GEAR_NEUTRAL = 1;

        // Steering (front wheel angle, degrees)
        private const float STEER_MAX_DEG = 32.0f;             // at standstill / walking pace
        private const float STEER_MIN_DEG = 0.75f;             // floor at very high speed
        private const float STEER_LATERAL_FRACTION = 0.7f;     // fraction of tire grip the steering may demand
        private const float DEFAULT_WHEELBASE = 1.4f;

        // Lean controller
        private const float LEAN_MAX_DEG = 42.0f;              // commanded lean limit (wheel ground contact is lost near 60)
        private const float LEAN_CRASH_DEG = 50.0f;            // beyond this the controller gives up
        private const float LEAN_ACCEL_FILTER = 8.0f;          // 1/s, low-pass on the lateral acceleration estimate
        private const float LEAN_NATURAL_FREQ = 10.0f;         // rad/s, closed-loop roll bandwidth
        private const float LEAN_DAMPING_RATIO = 1.8f;         // >1 on purpose: tick delay and contact geometry eat damping
        private const float LEAN_AIR_GAIN = 0.0f;             // fraction of stiffness when no wheel touches the ground

        // Hitbox width cap so a leaned bike does not dig the box corners into the ground or into scenery.
        private const float COLLIDER_WIDTH_MAX = 0.35f;

        // Wheelie control (part of TCS): drive torque is cut as the front wheel unloads. Load ratio is the current
        // normal load over the wheel's static share. Max cut per TCS level mirrors the slip-based TCS.
        private const float WHEELIE_LOAD_START = 0.35f;        // cut begins below this front load ratio
        private const float WHEELIE_LOAD_END = 0.05f;          // full cut at or below this
        private const float WHEELIE_CUT_FULL = 1.0f;
        private const float WHEELIE_CUT_SPORT = 0.65f;
        private const float WHEELIE_CUT_TRACK = 0.35f;

        // Brake stability (part of ABS): service brake is scaled by that wheel's load so an unloaded wheel cannot
        // lock, and the front brake is further reduced with lean so it does not wash the front out mid-corner.
        private const float BRAKE_GRIP_USE = 0.85f;            // brake/engine-brake torque cap as a fraction of the wheel's peak grip
        private const float BRAKE_FRONT_LEAN_CUT = 0.6f;       // front brake reduction at full lean
        private const float BRAKE_MIN_SPEED = DriveCommon.LOW_SPEED_HOLD;   // below this the brake hold takes over; no scaling

        // Pitch damper (always on): rate damping at all times, plus a restoring torque beyond the free pitch range.
        // Pitch is measured relative to the ground plane under the wheels, so slopes are not fought.
        private const float PITCH_FREE_DEG = 10.0f;            // no restoring torque inside +/- this
        private const float PITCH_NATURAL_FREQ = 8.0f;         // rad/s, restoring stiffness beyond the free range
        private const float PITCH_RATE_DAMP = 4.0f;            // 1/s, always-on pitch rate damping
        private const float PITCH_AIR_GAIN = 0.0f;            // restoring authority with no wheel on the ground

        // Yaw assist and drivetrain reaction (arcade isolation of roll / pitch / yaw from world feedback)
        private const float YAW_ASSIST_GAIN = 8.0f;            // 1/s, yaw rate error correction
        private const float YAW_ASSIST_MAX_ACCEL = 20.0f;      // rad/s^2 authority cap

        private float m_wheelbase = DEFAULT_WHEELBASE;
        private float m_leanAccel = 0.0f;   // filtered lateral acceleration toward the rider's right (m/s^2)
        private float m_lean = 0.0f;        // measured lean angle, positive = leaning right (rad)

        // Lean angle in degrees, positive = leaning right. For HUD/camera use.
        public float leanAngle { get => m_lean * Mathf.Rad2Deg; }

        public override float springDamp { get => ModSettings.BikeSpringDamp; }
        public override float springOffset { get => ModSettings.BikeSpringOffset; }

        protected override float enginePower { get => ModSettings.BikeEnginePower; }
        protected override float brakingForce { get => ModSettings.BikeBrakingForce; }
        protected override float downForce { get => ModSettings.BikeDownForce; }
        protected override float driveBias { get => ModSettings.BikeDriveBias; }
        protected override float brakeBias { get => ModSettings.BikeBrakeBias; }
        protected override float springSwayBar { get => DriveCommon.FLOAT_ZERO; }
        protected override float massCenterHeight { get => ModSettings.BikeMassCenterHeight; }
        protected override float massCenterBias { get => ModSettings.BikeMassCenterBias; }

        // Speed-sensitive steering lock: the largest front wheel angle whose steady-state turn stays inside
        // STEER_LATERAL_FRACTION of the tire grip. Full lock when crawling, a degree or less at speed.
        protected override float steerMax
        {
            get
            {
                float speed = m_vehicleRigidBody != null ? m_vehicleRigidBody.velocity.magnitude : 0.0f;
                float lateralAccel = STEER_LATERAL_FRACTION * ModSettings.GripCoeffS * ModSettings.Gravity;
                float limitDeg = Mathf.Atan(lateralAccel * m_wheelbase / Mathf.Max(speed * speed, 1.0f)) * Mathf.Rad2Deg;
                return Mathf.Clamp(limitDeg, STEER_MIN_DEG, STEER_MAX_DEG);
            }
        }

        protected override void InitializeInternal(ref Vector3 adjustedBounds, ref float adjustedY, ref float adjustedZ, ref float groundY, ref RigidbodyConstraints constraints)
        {
            SelectWheels(out Vector4 front, out Vector4 rear);

            /* bound assumptions (same as cars):
             * - contact points of both wheels at local 0
             * - ride height based off the axle height
             * - ground at springOffset from local 0
             */
            float height = Mathf.Max(Mathf.Max(front.y, rear.y), 0.0f);
            if (adjustedY < height)
            {
                adjustedBounds.y = Mathf.Max(adjustedBounds.y + adjustedY - height, 0.1f);
                adjustedY = height;
            }
            groundY = springOffset;

            adjustedBounds.x = Mathf.Min(adjustedBounds.x, COLLIDER_WIDTH_MAX);

            m_wheelbase = Mathf.Max(front.z - rear.z, 0.5f);
            AddWheel(front);
            AddWheel(rear);

            m_gearRatios = ENGINE_GEAR_RATIOS;
            m_gearNames = ENGINE_GEAR_NAMES;
            m_gearNeutral = ENGINE_GEAR_NEUTRAL;

            // Roll is handled by the lean controller, not by a constraint.
            constraints = RigidbodyConstraints.None;
        }

        protected override void InitializeEnd()
        {
            m_leanAccel = 0.0f;
            m_lean = 0.0f;
        }

        private void AddWheel(Vector4 tyre)
        {
            // x = 0: the wheels are in line on the centre plane, whatever tiny offset the mesh data has.
            m_wheelObjects.Add(Wheel.InstanceWheel(this, new Vector3(0.0f, tyre.y + springOffset, tyre.z), momentWheel, tyre.w, true, tyre.z > 0.0f));
        }

        // Picks the front-most and rear-most tyres. Falls back to two wheels derived from the mesh bounds when the
        // prefab carries fewer than two usable tyres (e.g. bicycles), so spawning never throws.
        private void SelectWheels(out Vector4 front, out Vector4 rear)
        {
            Vector4[] tyres = m_vehicleInfo.m_generatedInfo.m_tyres;
            if (tyres != null && tyres.Length >= 2)
            {
                front = tyres[0];
                rear = tyres[0];
                foreach (Vector4 t in tyres)
                {
                    if (t.z > front.z) front = t;
                    if (t.z < rear.z) rear = t;
                }
                if (front.z - rear.z > 0.3f && front.z > 0.0f && rear.z < 0.0f)
                {
                    return;
                }
            }

            Bounds bounds = m_vehicleInfo.m_lodMesh.bounds;
            float radius = Mathf.Clamp(bounds.size.y * 0.3f, 0.2f, 0.4f);
            float axleY = Mathf.Min(bounds.min.y, 0.0f) + radius;
            front = new Vector4(0.0f, axleY, Mathf.Max(bounds.max.z - radius, 0.2f), radius);
            rear = new Vector4(0.0f, axleY, Mathf.Min(bounds.min.z + radius, -0.2f), radius);
        }

        // Current normal load of the wheel relative to its static share (0 when airborne).
        private static float LoadRatio(Wheel w)
        {
            if (!w.isOnGround)
            {
                return 0.0f;
            }
            float load = w.wheelNormalImpulse / Mathf.Max(Time.fixedDeltaTime, DriveCommon.FLOAT_ERROR);
            return load / Mathf.Max(w.wheelStaticLoad, DriveCommon.FLOAT_ERROR);
        }

        private Wheel FindWheel(bool front)
        {
            foreach (Wheel w in m_wheelObjects)
            {
                if (w.isFront == front)
                {
                    return w;
                }
            }
            return null;
        }

        // Longitudinal grip torque the wheel can still deliver: peak grip at its current load, reduced by the
        // lateral grip the turn is already using (friction circle), so braking in a corner leaves cornering grip.
        private float GripTorqueLimit(Wheel w)
        {
            float mu = Mathf.Max(ModSettings.GripCoeffS, DriveCommon.FLOAT_ERROR);
            float load = w.wheelNormalImpulse / Mathf.Max(Time.fixedDeltaTime, DriveCommon.FLOAT_ERROR);
            float lateralFraction = Mathf.Clamp01(Mathf.Abs(m_leanAccel) / (mu * Mathf.Max(ModSettings.Gravity, DriveCommon.FLOAT_ERROR)));
            float circle = Mathf.Max(Mathf.Sqrt(1.0f - lateralFraction * lateralFraction), 0.25f);
            return BRAKE_GRIP_USE * mu * load * circle * w.wheelRadius;
        }

        // Traction control extras: engine braking is capped to the wheel's grip (a slipper-clutch equivalent), and
        // wheelie control cuts drive torque as the front unloads. Both are off when TCS is OFF.
        protected override float ComputeTcsTorque(Wheel w, float driveTorque)
        {
            float scale = base.ComputeTcsTorque(w, driveTorque);
            
            if (ModSettings.TCSLevel == (int)DriveCommon.TRACTIONCTL_LEVEL.OFF || !w.isOnGround)
            {
                return driveTorque * scale;
            }

            if (driveTorque * w.wheelRadps < 0.0f && m_vehicleRigidBody.velocity.magnitude >= BRAKE_MIN_SPEED)
            {
                scale *= Mathf.Clamp01(GripTorqueLimit(w) / Mathf.Max(Mathf.Abs(driveTorque), DriveCommon.FLOAT_ERROR));
            }
            return driveTorque * scale * ComputeWheelieScale(w);
        }

        // Wheelie control. The level sets how hard it cuts.
        private float ComputeWheelieScale(Wheel w)
        {
            int level = ModSettings.TCSLevel;
            if (level == (int)DriveCommon.TRACTIONCTL_LEVEL.OFF || !w.isOnGround)
            {
                return 1.0f;
            }

            Wheel frontWheel = FindWheel(true);
            if (frontWheel == null)
            {
                return 1.0f;
            }

            float maxCut = level == (int)DriveCommon.TRACTIONCTL_LEVEL.FULL ? WHEELIE_CUT_FULL
                : level == (int)DriveCommon.TRACTIONCTL_LEVEL.SPORT ? WHEELIE_CUT_SPORT
                : WHEELIE_CUT_TRACK;

            float unload = 1.0f - Mathf.Clamp01((LoadRatio(frontWheel) - WHEELIE_LOAD_END) / (WHEELIE_LOAD_START - WHEELIE_LOAD_END));
            return Mathf.Clamp01(1.0f - maxCut * unload);
        }

        // Additional brake stability. Active whenever ABS is enabled; does not touch the total brake force, only how much of
        // it a given wheel may apply right now.
        protected override float ComputeAbsBrake(int index)
        {
            float pressure = base.ComputeAbsBrake(index);
            
            Wheel w = wheels[index];

            if (!ModSettings.BrakingABS || !w.isOnGround
                || m_vehicleRigidBody.velocity.magnitude < BRAKE_MIN_SPEED)
            {
                return pressure;
            }

            // Feed-forward limit: never request more brake torque than the tyre can hold at its current load.
            // Weight transfer unloads the rear under braking, so its share shrinks before it can lock.
            float requested = m_brake * w.wheelBrakeForce * w.wheelRadius;
            float scale = requested > DriveCommon.FLOAT_ERROR ? Mathf.Clamp01(GripTorqueLimit(w) / requested) : 1.0f;
            if (w.isFront)
            {
                float leanFraction = Mathf.Clamp01(Mathf.Abs(m_lean) / (LEAN_MAX_DEG * Mathf.Deg2Rad));
                scale *= 1.0f - BRAKE_FRONT_LEAN_CUT * leanFraction;
            }
            return pressure * scale;
        }

        // Always-on pitch damper. Positive pitch = nose up. Rotation about +right pitches the nose DOWN (Unity is
        // left-handed), so the corrective torque is applied about +right for a nose-up error.
        private void ApplyPitchDamper(Vector3 upVec, Vector3 forwardVec, Vector3 angularVel, bool grounded)
        {
            Vector3 groundNormal = Vector3.zero;
            foreach (Wheel w in m_wheelObjects)
            {
                if (w.isOnGround)
                {
                    groundNormal += w.wheelGroundNormal;
                }
            }
            groundNormal = groundNormal.sqrMagnitude > 1e-4f ? groundNormal.normalized : Vector3.up;

            float pitch = Mathf.Asin(Mathf.Clamp(Vector3.Dot(forwardVec, groundNormal), -1.0f, 1.0f));
            Vector3 right = Vector3.Cross(upVec, forwardVec);
            float pitchRate = -Vector3.Dot(angularVel, right);

            float freeRange = PITCH_FREE_DEG * Mathf.Deg2Rad;
            float excess = pitch - Mathf.Clamp(pitch, -freeRange, freeRange);

            float stiffness = PITCH_NATURAL_FREQ * PITCH_NATURAL_FREQ * (grounded ? 1.0f : PITCH_AIR_GAIN);
            // Extra critical damping fades in as the pitch approaches and passes the free range.
            float engage = Mathf.Clamp01((Mathf.Abs(pitch) - 0.5f * freeRange) / Mathf.Max(0.5f * freeRange, DriveCommon.FLOAT_ERROR));
            float damping = PITCH_RATE_DAMP + 2.0f * Mathf.Sqrt(stiffness) * engage;

            m_vehicleRigidBody.AddTorque(right * (stiffness * excess + damping * pitchRate), ForceMode.Acceleration);
        }

        protected override void PhysicsPostProcess(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {
            float dt = Time.fixedDeltaTime;
            float gravity = Mathf.Max(ModSettings.Gravity, DriveCommon.FLOAT_ERROR);

            // Gravity-referenced frame: heading on the horizontal plane and the rider's right-hand side.
            Vector3 levelForward = Vector3.ProjectOnPlane(forwardVec, Vector3.up);
            if (levelForward.sqrMagnitude < 1e-4f)
            {
                return; // nose straight up or down: lean is undefined
            }
            levelForward.Normalize();
            Vector3 levelRight = Vector3.Cross(Vector3.up, levelForward);

            // Measured lean angle (positive = top of the bike toward the right).
            Vector3 bodyUp = Vector3.ProjectOnPlane(upVec, levelForward);
            if (bodyUp.sqrMagnitude < 1e-4f)
            {
                return;
            }
            m_lean = Mathf.Atan2(Vector3.Dot(bodyUp, levelRight), Vector3.Dot(bodyUp, Vector3.up));

            // Arcade lean/yaw command: derived from the rider's steering input and forward speed only (bicycle
            // geometry), never from measured tire forces or body motion. Throttle, braking and tire slip therefore
            // cannot change how much the bike leans or turns.
            //   yaw rate = v tan(delta) / L        lateral accel (toward the right) = v^2 tan(delta) / L
            float maxAccel = Mathf.Max(ModSettings.GripCoeffS, 1.0f) * gravity;
            float forwardSpeed = Vector3.Dot(vehicleVel, levelForward);
            float tanSteer = Mathf.Tan(steer * Mathf.Deg2Rad);
            float commandedYawRate = forwardSpeed * tanSteer / m_wheelbase;
            float sideAccel = Mathf.Clamp(forwardSpeed * forwardSpeed * tanSteer / m_wheelbase, -maxAccel, maxAccel);
            m_leanAccel += (sideAccel - m_leanAccel) * Mathf.Clamp01(LEAN_ACCEL_FILTER * dt);

            if (Mathf.Abs(m_lean) > LEAN_CRASH_DEG * Mathf.Deg2Rad)
            {
                return; // fallen over: no rider input
            }

            bool grounded = false;
            foreach (Wheel w in m_wheelObjects)
            {
                grounded |= w.isOnGround;
            }

            ApplyPitchDamper(upVec, forwardVec, vehicleAngularVel, grounded);

            // Yaw assist: pulls the yaw rate to the commanded value so turning is consistent whatever the tires
            // and drivetrain are doing. Torque is capped so a collision or slide can still push the bike around.
            if (grounded)
            {
                float yawRate = Vector3.Dot(vehicleAngularVel, Vector3.up);
                float yawAccel = Mathf.Clamp(YAW_ASSIST_GAIN * (commandedYawRate - yawRate), -YAW_ASSIST_MAX_ACCEL, YAW_ASSIST_MAX_ACCEL);
                m_vehicleRigidBody.AddTorque(Vector3.up * yawAccel, ForceMode.Acceleration);
            }

            float leanLimit = LEAN_MAX_DEG * Mathf.Deg2Rad;
            float targetLean = grounded ? Mathf.Clamp(Mathf.Atan(m_leanAccel / gravity), -leanLimit, leanLimit) : 0.0f;

            // PD roll controller. Positive rotation about +forward rolls the top of the bike to the LEFT (Unity is
            // left-handed), so rolling to the right is a rotation about -forward.
            float stiffness = LEAN_NATURAL_FREQ * LEAN_NATURAL_FREQ * (grounded ? 1.0f : LEAN_AIR_GAIN);
            float damping = 2.0f * LEAN_DAMPING_RATIO * Mathf.Sqrt(stiffness);
            float leanRate = -Vector3.Dot(vehicleAngularVel, forwardVec);
            float rollAccel = stiffness * (targetLean - m_lean) - damping * leanRate;

            // Acceleration mode: independent of the inertia tensor, so mass and hitbox changes do not retune it.
            m_vehicleRigidBody.AddTorque(-forwardVec * rollAccel, ForceMode.Acceleration);
        }
    }
}
