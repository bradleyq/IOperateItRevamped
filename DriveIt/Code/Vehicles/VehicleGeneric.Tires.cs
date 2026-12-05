using DriveIt.Settings;
using DriveIt.Utils;
using UnityEngine;

namespace DriveIt.Vehicles
{
    // Tire and steering model. VehicleGeneric must be declared "partial" for this file to compile.
    public partial class VehicleGeneric
    {
        // Rolling resistance coefficient (force / normal load). ~0.01-0.02 for road tires.
        private const float TIRE_ROLLING_RESISTANCE = 0.015f;
        // Below this wheelbase (m) Ackermann geometry is considered undefined and a flat angle is used.
        private const float ACKERMANN_MIN_WHEELBASE = 0.1f;
        // The brake static-hold constraint only engages below this contact speed (m/s). At higher speed a
        // locked wheel is handled by the sliding branch of the curve instead of being held at peak grip.
        private const float TIRE_BRAKE_HOLD_SPEED = LowSpeed.HOLD;
        // Planar contact speed (m/s): lateral grip is fully static below LOW and blends out by HIGH.
        private const float TIRE_STATIC_SPEED_LOW = LowSpeed.PARK;
        private const float TIRE_STATIC_SPEED_HIGH = LowSpeed.STOP;

        // How physical the combined-slip model is per TCS level. More assist keeps lateral grip during wheelspin
        // and lock (stable), less assist lets the wheel's longitudinal slip eat into cornering grip (can rotate).
        private const float TIRE_DIRECTIONAL_FULL = 0.0f;
        private const float TIRE_DIRECTIONAL_SPORT = 0.33f;
        private const float TIRE_DIRECTIONAL_TRACK = 0.66f;
        private const float TIRE_DIRECTIONAL_OFF = 1.0f;

        private static float TireDirectionalBlend()
        {
            switch (ModSettings.TCSLevel)
            {
                case (int)DriveCommon.TRACTIONCTL_LEVEL.FULL: return TIRE_DIRECTIONAL_FULL;
                case (int)DriveCommon.TRACTIONCTL_LEVEL.SPORT: return TIRE_DIRECTIONAL_SPORT;
                case (int)DriveCommon.TRACTIONCTL_LEVEL.TRACK: return TIRE_DIRECTIONAL_TRACK;
                default: return TIRE_DIRECTIONAL_OFF;
            }
        }

        /// <summary>
        /// Sets each steerable wheel's yaw using Ackermann geometry. The steering input defines the angle of an
        /// imaginary centerline wheel; the inner wheel turns more than the outer so all axles share one turn centre.
        ///   tan(d_wheel) = L * tan(d) / (L - x * tan(d))     (x = lateral wheel offset, L = wheelbase)
        /// Non-steerable wheels are reset to zero yaw.
        /// Must run BEFORE Wheel.CalcRoadState so tangent/binormal use this tick's steering.
        /// </summary>
        private void ApplyAckermannSteering()
        {
            float steeredZ = 0.0f;
            float fixedZ = 0.0f;
            int steeredCount = 0;
            int fixedCount = 0;
            foreach (Wheel w in m_wheelObjects)
            {
                if (w.isSteerable)
                {
                    steeredZ += w.wheelOrigin.z;
                    steeredCount++;
                }
                else
                {
                    fixedZ += w.wheelOrigin.z;
                    fixedCount++;
                }
            }

            float wheelbase = (steeredCount > 0 && fixedCount > 0)
                ? Mathf.Abs(steeredZ / steeredCount - fixedZ / fixedCount) : 0.0f;
            float delta = steerMax * m_steer * Mathf.Deg2Rad;
            float tanDelta = Mathf.Tan(delta);

            foreach (Wheel w in m_wheelObjects)
            {
                if (!w.isSteerable)
                {
                    w.gameObject.transform.localRotation = Quaternion.identity;
                    continue;
                }

                float angle = delta;
                if (wheelbase > ACKERMANN_MIN_WHEELBASE)
                {
                    float denom = Mathf.Max(wheelbase - w.wheelOrigin.x * tanDelta, wheelbase * 0.1f);
                    angle = Mathf.Atan(wheelbase * tanDelta / denom);
                }

                float sign = w.isInvertedSteer ? -1.0f : 1.0f;
                w.gameObject.transform.localRotation = Quaternion.Euler(0.0f, sign * angle * Mathf.Rad2Deg, 0.0f);
            }
        }

        /// <summary>Sum of normal impulses over wheels in contact; used to share chassis mass between contacts.</summary>
        private float TotalGroundNormalImpulse()
        {
            float total = 0.0f;
            foreach (Wheel w in m_wheelObjects)
            {
                if (w.isOnGround)
                {
                    total += w.wheelNormalImpulse;
                }
            }
            return total;
        }

        /// <summary>
        /// Per-wheel contact force solve.
        ///
        /// 1. Peak grip = normal load * mu * load-sensitivity (load comes from the spring model, so weight
        ///    transfer under braking/acceleration/cornering falls out of suspension compression).
        /// 2. Slip ratio and (relaxation-filtered) slip angle each run through their own curve and are limited
        ///    by a friction circle (TireModel.CombinedSlip).
        /// 3. Each axis is clamped by the impulse that would exactly cancel the contact slip velocity
        ///    (implicit friction, shared by load), so tires can never overshoot and chatter at low speed.
        /// 4. Brake/handbrake static hold (low speed only), rolling resistance, and a lateral-priority
        ///    friction limit on the longitudinal/hold impulses.
        /// </summary>
        private void ApplyTireForces(Wheel w, int brakeHoldWheelCount, bool brakeHoldRequested, float totalGroundNormal)
        {
            Vector3 netImpulse = Vector3.zero;

            if (w.wheelOptimSlip > 0.0f)
            {
                DebugHelper.DrawDebugMarker(2.0f, w.wheelContactPoint, Quaternion.LookRotation(w.wheelGroundTangent, w.wheelGroundNormal), Color.yellow);
            }
            else
            {
                DebugHelper.DrawDebugMarker(2.0f, w.wheelContactPoint, Quaternion.LookRotation(w.wheelGroundTangent, w.wheelGroundNormal), Color.green);
            }

            // ---- Peak grip with load sensitivity ----
            float currentNormalLoad = w.wheelNormalImpulse / Mathf.Max(Time.fixedDeltaTime, DriveCommon.FLOAT_ERROR);
            float staticNormalLoad = Mathf.Max(w.wheelStaticLoad, DriveCommon.FLOAT_ERROR);
            float loadRatio = Mathf.Max(currentNormalLoad / staticNormalLoad, DriveCommon.FLOAT_ERROR);
            float loadScale = Mathf.Clamp(
                Mathf.Pow(loadRatio, -TIRE_LOAD_SENSITIVITY),
                TIRE_MIN_LOAD_SCALE,
                TIRE_MAX_LOAD_SCALE);
            float peakLongImpulse = w.wheelNormalImpulse * w.wheelFrictionCoeffZ * loadScale;
            float peakLatImpulse = w.wheelNormalImpulse * w.wheelFrictionCoeffX * loadScale;
            float slideRatio = Mathf.Clamp01(ModSettings.GripCoeffK / Mathf.Max(ModSettings.GripCoeffS, DriveCommon.FLOAT_ERROR));

            // ---- Contact kinematics ----
            float wheelSurfaceSpeed = w.wheelRadps * w.wheelRadius;
            // Fresh contact velocity (the Wheel cache predates the standstill assist and any earlier velocity edits).
            Vector3 contactVelocity = m_vehicleRigidBody.GetPointVelocity(w.wheelContactPoint);
            float longSpeed = Vector3.Dot(contactVelocity, w.wheelGroundTangent);
            float latSpeed = Vector3.Dot(contactVelocity, w.wheelGroundBinormal);
            Vector3 gravityForce = Vector3.down * (ModSettings.Gravity * m_vehicleRigidBody.mass);
            float relativeSpeed = wheelSurfaceSpeed - longSpeed;
            float contactMass = CalculateContactEffectiveMass(w.wheelContactPoint, w.wheelGroundTangent);
            float latContactMass = CalculateContactEffectiveMass(w.wheelContactPoint, w.wheelGroundBinormal);
            float loadShare = totalGroundNormal > DriveCommon.FLOAT_ERROR
                ? Mathf.Clamp01(w.wheelNormalImpulse / totalGroundNormal) : 1.0f;

            float inverseRelativeMass = 1.0f / Mathf.Max(contactMass, DriveCommon.FLOAT_ERROR)
                + w.wheelRadius * w.wheelRadius / Mathf.Max(w.wheelMoment, DriveCommon.FLOAT_ERROR);
            float rollingImpulse = relativeSpeed / Mathf.Max(inverseRelativeMass, DriveCommon.FLOAT_ERROR);

            // Fresh slip ratio from the post-engine wheel speed (the public slip value is one tick stale).
            float solverSpeedReference = Mathf.Max(Mathf.Abs(longSpeed), LowSpeed.SLIP_FLOOR);
            float solverSlip = relativeSpeed / solverSpeedReference;

            // ---- Combined-slip tire curve ----
            TireModel.CombinedSlip(
                solverSlip,
                w.wheelLateralSlipAngleFiltered,
                w.wheelOptimalLongitudinalSlip,
                TIRE_LAT_PEAK_ANGLE,
                slideRatio,
                TireDirectionalBlend(),
                out float longNorm,
                out float latNorm);

            // Implicit clamp: never apply more than the impulse that would zero the slip velocity.
            // That limit includes the wheel's own inertia (a free wheel only needs to spin up to ground speed).
            // While the brake is holding the wheel locked, the brake supplies the reaction, so the ground can
            // deliver up to the rigid stop impulse instead. Without this a locked wheel's force falls in
            // proportion to speed (Moment/r^2 * v), which leaves heavy vehicles crawling the last mph.
            float wheelCoupledLimit = Mathf.Abs(rollingImpulse);
            float longLimit = wheelCoupledLimit;
            if (w.wheelBrakeStopPending)
            {
                longLimit = Mathf.Max(longLimit, Mathf.Abs(relativeSpeed) * contactMass * loadShare);
            }
            float longImpulse = Mathf.Clamp(longNorm * peakLongImpulse, -longLimit, longLimit);

            float latStopImpulse = -latSpeed * latContactMass * loadShare;
            float latLimit = Mathf.Abs(latStopImpulse);
            float curveLateral = Mathf.Clamp(-latNorm * peakLatImpulse, -latLimit, latLimit);
            // The relaxation-filtered slip angle lags; never let it push in the direction of the slide.
            if (curveLateral * latStopImpulse < 0.0f)
            {
                curveLateral = 0.0f;
            }

            // Static lateral grip at crawl speed: cancel the slide completely and also hold the sideways
            // component of gravity on a cross slope (otherwise the car creeps at g*sin(slope)*dt and yaws).
            float planarSpeed = Mathf.Sqrt(longSpeed * longSpeed + latSpeed * latSpeed);
            float staticBlend = 1.0f - Mathf.Clamp01((planarSpeed - TIRE_STATIC_SPEED_LOW) / (TIRE_STATIC_SPEED_HIGH - TIRE_STATIC_SPEED_LOW));
            float gravityLateralHold = -Vector3.Dot(gravityForce, w.wheelGroundBinormal) * Time.fixedDeltaTime * loadShare;
            float staticLateral = Mathf.Clamp(latStopImpulse + gravityLateralHold, -peakLatImpulse, peakLatImpulse);
            float lateralImpulse = Mathf.Lerp(curveLateral, staticLateral, staticBlend);

            // ---- Brake / handbrake static hold (low speed only) ----
            float staticHoldImpulse = 0.0f;
            float staticGravityImpulse = 0.0f;

            bool wheelBrakeHold = m_brake > DriveCommon.FLOAT_ERROR
                || (m_handbrake > DriveCommon.FLOAT_ERROR && !w.isFront);
            float gravityHoldImpulse = -Vector3.Dot(gravityForce, w.wheelGroundTangent)
                * Time.fixedDeltaTime / Mathf.Max(brakeHoldWheelCount, 1);
            // Shared by load like the lateral stop impulse; the unshared version overshot ~4x on a 4-wheel car.
            float stopImpulse = -longSpeed * contactMass * loadShare;
            float requiredStaticImpulse = gravityHoldImpulse + stopImpulse;
            float predictedWheelRadps = w.wheelRadps
                - longImpulse * w.wheelRadius / Mathf.Max(w.wheelMoment, DriveCommon.FLOAT_ERROR);
            bool holdRange = Mathf.Abs(longSpeed) < TIRE_BRAKE_HOLD_SPEED;
            bool wheelDirectionFlip = holdRange
                && (w.wheelBrakeStopPending
                    || (Mathf.Abs(w.wheelRadps) > BRAKE_WHEEL_SPEED_MIN
                        && Mathf.Sign(w.wheelRadps) != Mathf.Sign(predictedWheelRadps)));
            bool staticImpulseAvailable = Mathf.Abs(requiredStaticImpulse)
                <= Mathf.Max(peakLongImpulse, DriveCommon.FLOAT_ERROR);
            bool staticStopConstraint = brakeHoldRequested
                && wheelBrakeHold
                && (wheelDirectionFlip || staticImpulseAvailable);

            if (staticStopConstraint)
            {
                staticHoldImpulse = requiredStaticImpulse;
                staticGravityImpulse = gravityHoldImpulse;
                longImpulse += staticHoldImpulse;
            }

            // ---- Friction limit with lateral priority ----
            // Cornering grip is kept; only the longitudinal/hold impulses are trimmed to what is left.
            float latFrac = Mathf.Clamp01(Mathf.Abs(lateralImpulse) / Mathf.Max(peakLatImpulse, DriveCommon.FLOAT_ERROR));
            float longAllowed = peakLongImpulse * Mathf.Sqrt(Mathf.Max(0.0f, 1.0f - latFrac * latFrac));
            float longAbs = Mathf.Abs(longImpulse);
            if (longAbs > longAllowed && longAbs > DriveCommon.FLOAT_ERROR)
            {
                float s = longAllowed / longAbs;
                longImpulse *= s;
                staticHoldImpulse *= s;
                staticGravityImpulse *= s;
            }

            // Only the part a free wheel could transmit spins the wheel up. Anything beyond that is reacted by
            // the brake (locked wheel) or by the hold constraint, so it must not feed back into wheel speed.
            float tireImpulse = longImpulse - staticHoldImpulse;
            float wheelCoupled = Mathf.Clamp(tireImpulse, -wheelCoupledLimit, wheelCoupledLimit);
            w.AddImpulses(impulseX: lateralImpulse, impulseZ: wheelCoupled);
            w.AddImpulses(impulseZ: tireImpulse - wheelCoupled + staticHoldImpulse, applyWheelReaction: false);

            // ---- Rolling resistance (chassis only, never reverses motion in one tick) ----
            if (!staticStopConstraint && Mathf.Abs(longSpeed) > DriveCommon.FLOAT_ERROR)
            {
                float rollingResistance = TIRE_ROLLING_RESISTANCE * w.wheelNormalImpulse;
                float maxStop = Mathf.Abs(longSpeed) * contactMass * loadShare;
                w.AddImpulses(
                    impulseZ: -Mathf.Sign(longSpeed) * Mathf.Min(rollingResistance, maxStop),
                    applyWheelReaction: false);
            }

            if (staticStopConstraint)
            {
                float wheelStateImpulse = longImpulse - staticGravityImpulse;
                float constrainedContactSpeed = longSpeed
                    + wheelStateImpulse / Mathf.Max(contactMass, DriveCommon.FLOAT_ERROR);
                w.SetVelocity(Mathf.Abs(constrainedContactSpeed) <= BRAKE_STATIC_SPEED_DEADBAND
                    ? 0.0f
                    : constrainedContactSpeed / Mathf.Max(w.wheelRadius, DriveCommon.FLOAT_ERROR));
            }

            netImpulse += w.wheelNormalImpulse * w.wheelGroundNormal;
            netImpulse += w.wheelBinormalImpulse * w.wheelGroundBinormal;
            netImpulse += w.wheelTangentImpulse * w.wheelGroundTangent;

            m_vehicleRigidBody.AddForceAtPosition(netImpulse, w.wheelContactPoint, ForceMode.Impulse);
        }
    }
}
