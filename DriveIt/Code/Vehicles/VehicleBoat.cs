using DriveIt.Settings;
using DriveIt.Utils;
using UnityEngine;

namespace DriveIt.Vehicles
{
    public class VehicleBoat : VehicleGeneric
    {
        private static readonly float[] ENGINE_GEAR_RATIOS = { -5.0f, -10.0f, 0.0f, 10.0f, 5.0f, 3.0f };
        private static readonly string[] ENGINE_GEAR_NAMES = { "R2", "R1", "N", "D1", "D2", "D3" };
        private const int ENGINE_GEAR_NEUTRAL = 2;
        private const float DRAG_FACTOR = 0.5f;
        private const float STAB_BOOST = 1.25f;
        private const float RIDE_HEIGHT = 1.0f;
        private const float WATER_DAMP = 0.2f;

        public override float springDamp { get => WATER_DAMP; }
        public override float springOffset { get => ModSettings.BoatSpringOffset; }

        protected override float enginePower { get => ModSettings.BoatEnginePower; }
        protected override float brakingForce { get => ModSettings.BoatBrakingForce; }
        protected override float downForce { get => ModSettings.BoatDownForce; }
        protected override float driveBias { get => ModSettings.BoatDriveBias; }
        protected override float brakeBias { get => ModSettings.BoatBrakeBias; }
        protected override float springSwayBar { get => DriveCommon.FLOAT_ZERO; }
        protected override float massCenterHeight { get => ModSettings.BoatMassCenterHeight; }
        protected override float massCenterBias { get => ModSettings.BoatMassCenterBias; }
        protected override float linearDrag { get => DRAG_FACTOR; }
        protected override float angularDrag { get => DRAG_FACTOR; }
        protected override float rideHeight { get=> RIDE_HEIGHT; }

        protected override void InitializeInternal(ref Vector3 adjustedBounds, ref float adjustedY, ref float adjustedZ, ref float groundY, ref RigidbodyConstraints constraints)
        {
            /* bound assumptions:
             * - water line at local 0
             * - ride height based off springOffset and fixed rideHeight
             * - water at springOffset from local 0
             */
            float height = springOffset + rideHeight;
            if (adjustedY < height)
            {
                adjustedBounds.y += adjustedY - height;
                adjustedY = height;
            }
            groundY = springOffset;

            base.InitializeInternal(ref adjustedBounds, ref adjustedY, ref adjustedZ, ref groundY, ref constraints);

            m_gearRatios = ENGINE_GEAR_RATIOS;
            m_gearNames = ENGINE_GEAR_NAMES;
            m_gearNeutral = ENGINE_GEAR_NEUTRAL;
        }

        protected override void InitializeAdjust(ref float frontTorque, ref float rearTorque, ref float frontBraking, ref float rearBraking, ref float frontEBraking, ref float rearEBraking)
        {
            frontEBraking = 0.0f;
            rearEBraking = 0.0f;
        }

        protected override void PhysicsFrictionCalculation(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {
            foreach (Wheel w in m_wheelObjects)
            {
                if (w.wheelGroundType == MapUtils.COLLISION_TYPE.WATER)
                {
                    w.SetFriction(ModSettings.GripCoeffK * STAB_BOOST, ModSettings.GripCoeffK * STAB_BOOST, ModSettings.GripCoeffK, ModSettings.GripCoeffK);
                }
                else
                {
                    // Wheel is on land (beached): no power
                    w.SetFriction(ModSettings.GripCoeffK, ModSettings.GripCoeffK, ModSettings.GripCoeffK, ModSettings.GripCoeffK);
                }
            }
        }

        // Boats only interact with water: drive torque is cut for any wheel that is not on water.
        // TCS itself is disabled for boats, so this override only performs the land power cut.
        protected override float ComputeTcsTorque(Wheel w, float driveTorque)
        {
            return w.wheelGroundType == MapUtils.COLLISION_TYPE.WATER ? driveTorque : DriveCommon.FLOAT_ZERO;
        }

        // ABS is disabled for boats: no brake pressure modulation.
        protected override float ComputeAbsBrake(int index)
        {
            Wheel w = m_wheelObjects[index];

            if (w.wheelGroundType == MapUtils.COLLISION_TYPE.WATER)
            {
                return m_brake;
            }
            return 1.0f;
        }

        protected override void PhysicsAdjustSuspension(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {

        }
    }
}
