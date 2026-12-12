using DriveIt.Settings;
using DriveIt.Utils;
using UnityEngine;

namespace DriveIt.Vehicles
{
    // Power delivery, differential (LSD), traction control, ABS and brake application.
    // VehicleGeneric must be declared "partial". The old PhysicsFeedForwardWheelAndEngine,
    // CalculateTcsFactor, CalculateAbsFactor and CalculateBrakeDirection in VehicleGeneric.cs
    // must be deleted; this file replaces them.
    //
    // Per-tick pipeline for every wheel:
    //   crank torque (curve, rev limiter, engine braking) -> gearbox -> axle differential (LSD)
    //   -> traction control -> chassis reaction -> brakes (ABS-modulated, handbrake)
    //   -> wheel angular velocity update.
    public partial class VehicleGeneric
    {
        // Engine
        private const float DT_ENGINE_BRAKE = 0.25f;       // engine-braking torque as a fraction of reference torque
        private const float DT_REV_LIMIT_BAND = 0.05f;     // fraction of over-rev speed over which torque fades out

        // Differential: fraction of the left/right speed difference removed per tick (0..1, keep <= 0.5)
        private const float DT_LSD_LOW = 0.05f;
        private const float DT_LSD_HIGH = 0.25f;
        private const float DT_LSD_THROTTLE_BONUS = 0.10f; // extra lock under power (power-sensitive LSD)

        // Traction control: slip target (multiple of the optimal slip) and maximum torque cut per level
        private const float DT_TCS_TARGET_FULL = 0.8f;
        private const float DT_TCS_TARGET_SPORT = 1.0f;
        private const float DT_TCS_TARGET_TRACK = 1.25f;
        private const float DT_TCS_CUT_FULL = 1.0f;
        private const float DT_TCS_CUT_SPORT = 0.65f;
        private const float DT_TCS_CUT_TRACK = 0.35f;

        // ABS: per-wheel brake pressure state released when a wheel locks and re-applied as it recovers
        private const float DT_ABS_TARGET = 0.75f;         // fraction of the optimal slip
        private const float DT_ABS_MIN_SPEED = DriveCommon.LOW_SPEED_HOLD; // below this ABS is off; the brake hold takes over
        private const float DT_ABS_RELEASE_RATE = 15.0f;   // pressure units per second
        private const float DT_ABS_APPLY_RATE = 5.0f;
        private const float DT_ABS_MIN_PRESSURE = 0.05f;

        // Standstill assist
        private const float DT_STOP_ASSIST_SPEED = DriveCommon.LOW_SPEED_STOP;
        private const float DT_STOP_YAW_DAMP = 12.0f;      // 1/s
        private const float DT_STOP_YAW_SNAP = 0.01f;      // rad/s
        private const float DT_STOP_STEER_DEADBAND = 0.05f;
        // Coupled (jointed to a trailer) vehicles: gentler, force-based damping so the joint solver is not fought
        private const float DT_STOP_COUPLED_YAW_DAMP = 3.0f; // 1/s

        private float[] m_absPressure;

        // True when this body is a trailer, or is the lead of a vehicle that is jointed to a trailer.
        // Hard rigidbody velocity/angularVelocity overrides and rotation constraints must not be used on these.
        protected bool IsCoupled
        {
            get
            {
                if (IsTrailer())
                {
                    return true;
                }
                if (m_vehicleRigidBody == null)
                {
                    return false;
                }
                ConfigurableJoint joint = m_vehicleRigidBody.GetComponent<ConfigurableJoint>();
                return joint != null && joint.connectedBody != null;
            }
        }

        // Function runs immediately after PhysicsSelectGear. Feeds updated engine state back to the wheels.
        protected virtual void PhysicsFeedForwardWheelAndEngine(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {
            float dt = Time.fixedDeltaTime;
            EnsureAbsState();

            // ---- Engine + gearbox ----
            float axleTorque = ComputeCrankTorque() * m_gearRatios[m_gear];

            // ---- Differential: per-axle mean speed of powered wheels (snapshot before any wheel changes) ----
            float frontSum = 0.0f;
            float rearSum = 0.0f;
            int frontPowered = 0;
            int rearPowered = 0;
            foreach (Wheel w in m_wheelObjects)
            {
                if (!w.isPowered)
                {
                    continue;
                }
                if (w.isFront)
                {
                    frontSum += w.wheelRadps;
                    frontPowered++;
                }
                else
                {
                    rearSum += w.wheelRadps;
                    rearPowered++;
                }
            }
            float frontMean = frontPowered > 0 ? frontSum / frontPowered : 0.0f;
            float rearMean = rearPowered > 0 ? rearSum / rearPowered : 0.0f;

            float lsdLock = ((ModSettings.TCSLevel >= (int)DriveCommon.TRACTIONCTL_LEVEL.SPORT) ? DT_LSD_HIGH : DT_LSD_LOW)
                + DT_LSD_THROTTLE_BONUS * m_throttle;
            lsdLock = Mathf.Clamp(lsdLock, 0.0f, 0.5f);

            for (int i = 0; i < m_wheelObjects.Count; i++)
            {
                Wheel w = m_wheelObjects[i];
                float moment = Mathf.Max(w.wheelMoment, DriveCommon.FLOAT_ERROR);

                // ---- Drive torque: gearbox share plus LSD transfer toward the axle mean (zero-sum per axle) ----
                float driveTorque = w.wheelTorqueFract * axleTorque;
                if (w.isPowered)
                {
                    float axleMean = w.isFront ? frontMean : rearMean;
                    int axleCount = w.isFront ? frontPowered : rearPowered;
                    if (axleCount > 1)
                    {
                        driveTorque += lsdLock * moment / dt * (axleMean - w.wheelRadps);
                    }
                }

                // ---- Traction control cuts the drive torque of a wheel that is spinning up ----
                driveTorque = ComputeTcsTorque(w, driveTorque);

                // ---- Chassis reaction: only drive torque reacts through the axle; brakes act on the ground contact ----
                Vector3 wheelAxleAxis = w.transform.TransformDirection(Vector3.right).normalized;
                m_vehicleRigidBody.AddTorque(
                    -wheelAxleAxis * driveTorque * dt * DRIVETRAIN_REACTION_FACTOR,
                    ForceMode.Impulse);

                // ---- Brakes. Service brake is ABS-modulated, handbrake is not. ----
                float serviceTorque = ComputeAbsBrake(i) * w.wheelBrakeForce * w.wheelRadius;
                float handTorque = m_handbrake * w.wheelHandbrakeForce * w.wheelRadius;
                float requestedBrake = serviceTorque + handTorque;

                // The brake can at most stop the wheel this tick; it never reverses it. This replaces the old
                // park-speed special case that caused wheel speed oscillation near standstill.
                float predictedRadps = w.wheelRadps + driveTorque * dt / moment;
                float maxStopTorque = Mathf.Abs(predictedRadps) * moment / dt;
                float appliedBrake = Mathf.Min(requestedBrake, maxStopTorque);
                float wheelTorque = driveTorque - Mathf.Sign(predictedRadps) * appliedBrake;

                // Brake is saturating: the wheel is held locked. The tire solver uses this near standstill.
                w.SetBrakeStopPending(requestedBrake > maxStopTorque + DriveCommon.FLOAT_ERROR);
                w.AddVelocity(wheelTorque * dt / moment);
            }

            ApplyStandstillAssist(upVec);
        }

        // Settles a vehicle that is effectively stopped. Runs before the tire solve, which reads fresh velocities.
        //  - Brake held, no throttle, below DT_STOP_ASSIST_SPEED: remove ground-plane speed at no more than the
        //    sliding friction limit. Independent of mass, so heavy trucks finish the last mph.
        //  - No throttle and no steering input: damp yaw rate so the car does not slowly rotate at rest.
        private void ApplyStandstillAssist(Vector3 upVec)
        {
            if (m_wheelObjects.Count == 0
                || this is VehicleBoat)
            {
                return;
            }

            VehicleGeneric driver = (IsTrailer() && s_primaryVehicle != null) ? s_primaryVehicle : this;
            if (driver.m_throttle > DriveCommon.FLOAT_ERROR)
            {
                return;
            }

            int grounded = 0;
            foreach (Wheel w in m_wheelObjects)
            {
                if (w.isOnGround)
                {
                    grounded++;
                }
            }
            if (grounded < Mathf.Min(2, m_wheelObjects.Count))
            {
                return;
            }

            bool coupled = IsCoupled;
            float dt = Time.fixedDeltaTime;

            Vector3 vel = m_vehicleRigidBody.velocity;
            Vector3 horizontal = vel - Vector3.Dot(vel, Vector3.up) * Vector3.up;
            float speed = horizontal.magnitude;
            if (speed > DT_STOP_ASSIST_SPEED)
            {
                return;
            }

            if (m_brake > DriveCommon.FLOAT_ERROR || m_handbrake > DriveCommon.FLOAT_ERROR)
            {
                float maxDecel = ModSettings.Gravity * ModSettings.GripCoeffK;
                if (coupled)
                {
                    if (speed > DriveCommon.FLOAT_ERROR)
                    {
                        // Never decelerate by more than the speed that is left this tick.
                        float decel = Mathf.Min(maxDecel, speed / dt);
                        m_vehicleRigidBody.AddForce(-horizontal / speed * decel, ForceMode.Acceleration);
                    }
                }
                else
                {
                    float newSpeed = Mathf.Max(speed - maxDecel * dt, 0.0f);
                    Vector3 newHorizontal = speed > DriveCommon.FLOAT_ERROR ? horizontal * (newSpeed / speed) : Vector3.zero;
                    m_vehicleRigidBody.velocity = vel - horizontal + newHorizontal;
                }
            }

            if (Mathf.Abs(driver.m_steer) < DT_STOP_STEER_DEADBAND)
            {
                Vector3 angular = m_vehicleRigidBody.angularVelocity;
                float yaw = Vector3.Dot(angular, upVec);
                if (coupled)
                {
                    // Gentle torque-based damping, no snap-to-zero (the joint feeds yaw back every tick).
                    float damp = Mathf.Clamp01(DT_STOP_COUPLED_YAW_DAMP * dt) / dt;
                    m_vehicleRigidBody.AddTorque(-yaw * damp * upVec, ForceMode.Acceleration);
                }
                else
                {
                    float newYaw = Mathf.Abs(yaw) < DT_STOP_YAW_SNAP
                        ? 0.0f
                        : yaw * (1.0f - Mathf.Clamp01(DT_STOP_YAW_DAMP * dt));
                    m_vehicleRigidBody.angularVelocity = angular + (newYaw - yaw) * upVec;
                }
            }
        }

        // Torque at the crankshaft (before gear ratio). Includes rev limiter and engine braking.
        private float ComputeCrankTorque()
        {
            if (IsNeutral())
            {
                return 0.0f;
            }

            float raw = GetTorque(m_radps);
            float torque = raw > 0.0f ? raw * m_throttle : raw;

            // Rev limiter: fade positive torque out approaching over-rev.
            if (torque > 0.0f)
            {
                float band = Mathf.Max(engineOverRPS * DT_REV_LIMIT_BAND, DriveCommon.FLOAT_ERROR);
                torque *= Mathf.Clamp01((engineOverRPS - m_radps) / band);
            }

            // Engine braking when off throttle, growing with engine speed.
            float refTorque = Mathf.Abs(GetTorque(enginePeakRPS * 0.5f));
            float range = Mathf.Max(enginePeakRPS - engineIdleRPS, DriveCommon.FLOAT_ERROR);
            torque -= (1.0f - m_throttle) * DT_ENGINE_BRAKE * refTorque
                * Mathf.Clamp01((m_radps - engineIdleRPS) / range);

            return torque;
        }

        // Slip ratio from the current (post-engine) wheel speed. Wheel.wheelLongitudinalSlip is one tick stale.
        private static float FreshLongitudinalSlip(Wheel w, out float longSpeed)
        {
            longSpeed = Vector3.Dot(w.wheelContactVelocity, w.wheelGroundTangent);
            float reference = Mathf.Max(Mathf.Abs(longSpeed), DriveCommon.LOW_SPEED_SLIP_FLOOR);
            return (w.wheelRadps * w.wheelRadius - longSpeed) / reference;
        }

        protected virtual float ComputeTcsTorque(Wheel w, float driveTorque)
        {
            int level = ModSettings.TCSLevel;
            if (level == (int)DriveCommon.TRACTIONCTL_LEVEL.OFF
                || !w.isOnGround
                || Mathf.Abs(driveTorque) <= DriveCommon.FLOAT_ERROR)
            {
                return driveTorque;
            }

            float targetMul;
            float maxCut;
            if (level == (int)DriveCommon.TRACTIONCTL_LEVEL.FULL)
            {
                targetMul = DT_TCS_TARGET_FULL;
                maxCut = DT_TCS_CUT_FULL;
            }
            else if (level == (int)DriveCommon.TRACTIONCTL_LEVEL.SPORT)
            {
                targetMul = DT_TCS_TARGET_SPORT;
                maxCut = DT_TCS_CUT_SPORT;
            }
            else
            {
                targetMul = DT_TCS_TARGET_TRACK;
                maxCut = DT_TCS_CUT_TRACK;
            }

            // Positive = wheel trying to drive faster than the ground, in either travel direction.
            float drivenSlip = FreshLongitudinalSlip(w, out _) * Mathf.Sign(driveTorque);
            float target = w.wheelOptimalLongitudinalSlip * targetMul;
            if (drivenSlip <= target)
            {
                return driveTorque;
            }

            float range = Mathf.Max(w.wheelHighLongitudinalSlip - target, DriveCommon.FLOAT_ERROR);
            float excess = Mathf.Clamp01((drivenSlip - target) / range);
            return driveTorque * Mathf.Clamp01(1.0f - maxCut * excess);
        }

        private void EnsureAbsState()
        {
            if (m_absPressure == null || m_absPressure.Length != m_wheelObjects.Count)
            {
                m_absPressure = new float[m_wheelObjects.Count];
                for (int i = 0; i < m_absPressure.Length; i++)
                {
                    m_absPressure[i] = 1.0f;
                }
            }
        }

        // Returns the brake pressure multiplier for the wheel (1 = full). Releases when the wheel is locking
        // beyond the target slip, re-applies gradually when it recovers.
        protected virtual float ComputeAbsBrake(int index)
        {
            Wheel w = m_wheelObjects[index];

            if (!ModSettings.BrakingABS || m_brake <= DriveCommon.FLOAT_ERROR || !w.isOnGround)
            {
                m_absPressure[index] = 1.0f;
                return m_brake;
            }

            float slip = FreshLongitudinalSlip(w, out float longSpeed);
            if (Mathf.Abs(longSpeed) < DT_ABS_MIN_SPEED)
            {
                m_absPressure[index] = 1.0f;
                return m_brake;
            }

            // Positive when the wheel is turning slower than the ground (braking slip).
            float lockSlip = -slip * Mathf.Sign(longSpeed);
            float target = w.wheelOptimalLongitudinalSlip * DT_ABS_TARGET;
            float pressure = m_absPressure[index];

            if (lockSlip > target)
            {
                float range = Mathf.Max(w.wheelHighLongitudinalSlip - target, DriveCommon.FLOAT_ERROR);
                float severity = Mathf.Clamp01((lockSlip - target) / range);
                pressure -= DT_ABS_RELEASE_RATE * (0.5f + 0.5f * severity) * Time.fixedDeltaTime;
            }
            else
            {
                pressure += DT_ABS_APPLY_RATE * Time.fixedDeltaTime;
            }

            pressure = Mathf.Clamp(pressure, DT_ABS_MIN_PRESSURE, 1.0f);
            m_absPressure[index] = pressure;
            return m_brake * pressure;
        }
    }
}
