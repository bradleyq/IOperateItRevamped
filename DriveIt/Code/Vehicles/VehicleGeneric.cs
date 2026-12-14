using AlgernonCommons;
using ColossalFramework;
using DriveIt.Settings;
using DriveIt.Utils;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace DriveIt.Vehicles
{
    public partial class VehicleGeneric : MonoBehaviour
    {
        private static readonly float[] ENGINE_GEAR_RATIOS_T = { 0.0f };
        private static readonly string[] ENGINE_GEAR_NAMES_T = { "" };
        private const int ENGINE_GEAR_NEUTRAL_T = 0;
        private static readonly float[] ENGINE_GEAR_RATIOS = { -5.0f, -10.0f, 0.0f, 10.0f, 5.0f };
        private static readonly string[] ENGINE_GEAR_NAMES = { "R2", "R1", "N", "D1", "D2" };
        private const int ENGINE_GEAR_NEUTRAL = 2;
        private const float RESET_SCAN_HEIGHT = 2.0f;
        private const float RESET_HEIGHT = 0.25f;
        private const float RESET_FREQ = 2.0f;
        private const float MASS_FACTOR = 85.0f;
        private const float MASS_FACTOR_TRAILER = 40.0f;
        private const float MASS_BIAS = 0.0f;
        private const float RIDE_HEIGHT = 0.2f;
        private const float THROTTLE_RESP = 2.0f;
        private const float THROTTLE_REST = 2.0f;
        private const float STEER_RESP = 1.5f;
        private const float STEER_REST = 1.5f;
        private const float STEER_MAX = 15.0f;
        private const float STEER_DECAY = 0.0075f;
        private const float DEPEN_VELOCITY = 2.0f;
        private const float GEAR_RESP = 0.2f;
        private const float GEAR_RESP_AUTO = 0.35f;
        private const float GEAR_CONFIRM = 0.3f;
        private const float PARK_SPEED = DriveCommon.LOW_SPEED_PARK;
        private const float DRAG_FACTOR = 0.25f;
        private const float DRAG_DRIVETRAIN = 0.15f;
        private const float RADIUS_WHEEL = 0.2f;
        private const float DRAG_WHEEL_POWERED = 0.25f;
        private const float DRAG_WHEEL = 0.15f;
        private const float MOMENT_WHEEL = 1.5f;
        private const float DRIVETRAIN_REACTION_FACTOR = 1.0f;
        private const float DIFF_LSD_FACTOR_LOW = 0.05f;
        private const float DIFF_LSD_FACTOR_HIGH = 0.25f;
        private const float ENGINE_PEAK_RPS = 900.0f;
        private const float ENGINE_OVER_RPS = 1100.0f;
        private const float ENGINE_IDLE_RPS = 90.0f;
        private const float ENGINE_INERTIA = 0.01f;
        private const float ENGINE_AUTO_SHIFT_THRESH = 0.05f;

        // Arcade street-tire curve tuning. Slip angle values are radians.
        // These are intentionally grouped here so the tire behavior can be tuned
        // without hunting through the force calculation.
        private const float TIRE_LONG_SLIDE_FALLOFF = 0.25f;
        private const float TIRE_LAT_PEAK_ANGLE = 0.12f;
        private const float TIRE_LAT_SLIDE_FALLOFF = 0.30f;
        private const float TIRE_LOAD_SENSITIVITY = 0.10f;
        private const float TIRE_MIN_LOAD_SCALE = 0.75f;
        private const float TIRE_MAX_LOAD_SCALE = 1.25f;
        private const float TIRE_FORCE_CURVE_QUADRATIC = 2.0f;
        private const float TIRE_FORCE_CURVE_ONE = 1.0f;
        private const float TIRE_FORCE_ELLIPSE_LIMIT = 1.0f;
        private const float BRAKE_WHEEL_SPEED_MIN = 0.1f;
        private const float BRAKE_STATIC_SPEED_DEADBAND = 0.02f;
        private const float TCS_SPORT_INTERVENTION = 0.65f;
        private const float TCS_TRACK_INTERVENTION = 0.35f;
        private const float ABS_TARGET_SLIP_FACTOR = 0.75f;
        // Rolling resistance coefficient (force / normal load). ~0.01-0.02 for road tires.
        private const float TIRE_ROLLING_RESISTANCE = 0.015f;
        // Below this wheelbase (m) Ackermann geometry is considered undefined and a flat angle is used.
        private const float ACKERMANN_MIN_WHEELBASE = 0.1f;
        // The brake static-hold constraint only engages below this contact speed (m/s). At higher speed a
        // locked wheel is handled by the sliding branch of the curve instead of being held at peak grip.
        private const float TIRE_BRAKE_HOLD_SPEED = DriveCommon.LOW_SPEED_HOLD;
        // Planar contact speed (m/s): lateral grip is fully static below LOW and blends out by HIGH.
        private const float TIRE_STATIC_SPEED_LOW = DriveCommon.LOW_SPEED_PARK;
        private const float TIRE_STATIC_SPEED_HIGH = DriveCommon.LOW_SPEED_STOP;
        // How physical the combined-slip model is per TCS level. More assist keeps lateral grip during wheelspin
        // and lock (stable), less assist lets the wheel's longitudinal slip eat into cornering grip (can rotate).
        private const float TIRE_DIRECTIONAL_FULL = 0.0f;
        private const float TIRE_DIRECTIONAL_SPORT = 0.33f;
        private const float TIRE_DIRECTIONAL_TRACK = 0.66f;
        private const float TIRE_DIRECTIONAL_OFF = 1.0f;

        private static bool s_first_create = true;
        private static float s_engine_inertia;
        private static float s_drag_wheel_powered;
        private static float s_drag_wheel;
        private static VehicleGeneric s_primaryVehicle = null;
        private static ConfigurableJoint s_joint = null;

        protected const int ENGINE_MODE_REVERSE = -1;
        protected const int ENGINE_MODE_NEUTRAL = 0;
        protected const int ENGINE_MODE_FORWARD = 1;

        protected DriveEffects m_effects;
        protected Rigidbody m_vehicleRigidBody;
        protected BoxCollider m_vehicleCollider;
        protected VehicleInfo m_vehicleInfo;
        protected Vehicle.Flags m_vehicleFlags;
        protected Color m_vehicleColor;
        protected uint m_variationMaskInv;
        protected Vector3 m_prevPosition;
        protected Vector3 m_prevVelocity;
        protected Vector3 m_prevPrevVelocity;
        protected bool m_isTurning = false;
        protected bool m_isTrailer = false;
        protected int m_gear = 0;
        protected int m_gearNeutral = ENGINE_GEAR_NEUTRAL;
        protected float[] m_gearRatios = ENGINE_GEAR_RATIOS;
        protected string[] m_gearNames = ENGINE_GEAR_NAMES;
        protected int m_driveMode = ENGINE_MODE_NEUTRAL;
        protected int m_wheelCount = 0;
        protected int m_frontWheels = 0;
        protected int m_rightWheels = 0;
        protected float m_lastReset = 0.0f;
        protected float m_distanceTravelled = 0.0f;
        protected float m_steer = 0.0f;
        protected float m_brake = 0.0f;
        protected float m_handbrake = 0.0f;
        protected float m_throttle = 0.0f;
        protected float m_nextGearChange = 0.0f;
        protected float m_lastThisGear = 0.0f;
        protected float m_radps = 0.0f;
        protected float m_prevRadps = 0.0f;
        protected float m_radpsTrans = 0.0f;
        protected float m_groundY = 0.0f;
        protected List<Wheel> m_wheelObjects = new List<Wheel>();
        
        public enum VehicleType
        {
            Generic = 0,
            Bike = 1,
            Boat = 2,
            Car = 3,
            Heli = 4,
            Plane = 5,
            Trailer = 6,
            Train = 7,
        }

        public bool IsPrimary() { return this == s_primaryVehicle; }

        public bool IsTrailer() { return m_isTrailer; }

        public bool IsNeutral() { return m_gear == m_gearNeutral; }

        public static VehicleGeneric InstanceVehicle(VehicleInfo info, bool primary)
        {
            GameObject vgo = new GameObject("VehicleObject");
            VehicleGeneric vehicle;

            int fronts = 0;
            int rears = 0;
            if (info.m_generatedInfo.m_tyres?.Length > 0)
            {
                foreach (Vector4 tirepos in info.m_generatedInfo.m_tyres)
                {
                    if (tirepos.z > 0.0f)
                    {
                        fronts += 1;
                    }
                    else
                    {
                        rears += 1;
                    }
                }
            }
            
            if (
                info.m_vehicleType == VehicleInfo.VehicleType.Plane)
            {
                vehicle = vgo.AddComponent<VehiclePlane>();
            }
            else if (
                info.m_vehicleType == VehicleInfo.VehicleType.Ferry ||
                info.m_vehicleType == VehicleInfo.VehicleType.Ship)
            {
                vehicle = vgo.AddComponent<VehicleBoat>();
            }
            else if (
                info.m_vehicleType == VehicleInfo.VehicleType.Balloon ||
                info.m_vehicleType == VehicleInfo.VehicleType.Helicopter ||
                info.m_vehicleType == VehicleInfo.VehicleType.Blimp ||
                info.m_vehicleType == VehicleInfo.VehicleType.Rocket)
            {
                vehicle = vgo.AddComponent<VehicleHeli>();
            }
            else if (
                info.m_vehicleType == VehicleInfo.VehicleType.Train ||
                info.m_vehicleType == VehicleInfo.VehicleType.Monorail ||
                info.m_vehicleType == VehicleInfo.VehicleType.Metro ||
                info.m_vehicleType == VehicleInfo.VehicleType.Tram)
            {
                vehicle = vgo.AddComponent<VehicleTrain>();
            }
            else if (
                info.m_vehicleType == VehicleInfo.VehicleType.Bicycle ||
                (info.m_vehicleType == VehicleInfo.VehicleType.Car && fronts == 1 && rears == 1))
            {
                vehicle = vgo.AddComponent<VehicleBike>();
            }
            else if ((fronts + rears > 2 || (!primary && fronts + rears > 0)) &&
                (info.m_vehicleType == VehicleInfo.VehicleType.Car ||
                info.m_vehicleType == VehicleInfo.VehicleType.Trolleybus))
            {
                vehicle = vgo.AddComponent<VehicleCar>();
            }
            else
            {
                vehicle = vgo.AddComponent<VehicleGeneric>();
            }

            vehicle.m_vehicleInfo = info;
            vehicle.m_isTrailer = !primary;
            if (primary) s_primaryVehicle = vehicle;

            return vehicle;
        }

        public Rigidbody GetRigidbody()
        {
            return m_vehicleRigidBody;
        }

        public BoxCollider GetBoxCollider()
        {
            return m_vehicleCollider;
        }

        public ConfigurableJoint ConfigureJoint()
        {
            s_joint = ConfigureJointInternal();
            return s_joint;
        }

        public void Initialize(Vector3 position, Quaternion rotation, VehicleInfo vehicleInfo, Vehicle.Flags vehicleFlags, int variation, Color vehicleColor, bool setColor)
        {
            m_vehicleColor = vehicleColor;
            m_vehicleColor.a = 0; // Make sure blinking is not set.
            m_variationMaskInv = ~(1u << variation);
            m_prevPosition = position;
            m_prevVelocity = Vector3.zero;
            m_prevPrevVelocity = Vector3.zero;
            m_vehicleInfo = vehicleInfo;
            m_vehicleFlags = vehicleFlags | Vehicle.Flags.Created;
            m_driveMode = ENGINE_MODE_NEUTRAL;
            m_distanceTravelled = 0.0f;
            m_steer = 0.0f;
            m_brake = 0.0f;
            m_handbrake = 0.0f;
            m_throttle = 0.0f;
            m_nextGearChange = 0.0f;
            m_lastThisGear = 0.0f;

            Mesh vehicleMesh = m_vehicleInfo.m_mesh;
            RigidbodyConstraints constraints = RigidbodyConstraints.None;
            Vector3 adjustedBounds = m_vehicleInfo.m_lodMesh.bounds.size;
            float adjustedY = Mathf.Min(m_vehicleInfo.m_mesh.bounds.min.y, m_vehicleInfo.m_lodMesh.bounds.min.y);
            float adjustedZ = m_vehicleInfo.m_lodMesh.bounds.min.z;
            float groundY = adjustedY + springOffset;
            float frontTorque = 0.0f;
            float rearTorque = 0.0f;
            float frontBraking = 0.0f;
            float rearBraking = 0.0f;
            float frontEBraking = 0.0f;
            float rearEBraking = 0.0f;

            adjustedBounds.y = m_vehicleInfo.m_lodMesh.bounds.max.y - adjustedY;

            InitializeInternal(ref adjustedBounds, ref adjustedY, ref adjustedZ, ref groundY, ref constraints);
            
            if (rearCount == 0 && frontCount > 0)
            {
                frontTorque = 1.0f / frontCount;
                frontBraking = brakingForce * DriveCommon.KN_TO_N / frontCount;
                frontEBraking = frontBraking;
            }
            else if (frontCount == 0 && rearCount > 0)
            {
                rearTorque = 1.0f / rearCount;
                rearBraking = brakingForce * DriveCommon.KN_TO_N / rearCount;
                rearEBraking = rearBraking;
            }
            else if (frontCount > 0 && rearCount > 0)
            {
                frontTorque = driveBias / frontCount;
                rearTorque = (1.0f - driveBias) / rearCount;
                frontBraking = brakeBias * brakingForce * DriveCommon.KN_TO_N / frontCount;
                rearBraking = (1.0f - brakeBias) * brakingForce * DriveCommon.KN_TO_N / rearCount;
                frontEBraking = 0.0f;
                rearEBraking = brakingForce * DriveCommon.KN_TO_N / rearCount;
            }

            if (IsTrailer())
            {
                m_gearRatios = ENGINE_GEAR_RATIOS_T;
                m_gearNames = ENGINE_GEAR_NAMES_T;
                m_gearNeutral = ENGINE_GEAR_NEUTRAL_T;
                frontTorque = 0.0f;
                rearTorque = 0.0f;

                if (rearCount > 0)
                {
                    frontBraking = 0.0f;
                    frontEBraking = 0.0f;
                    rearBraking = brakingForce * DriveCommon.KN_TO_N / rearCount;
                    rearEBraking = brakingForce * DriveCommon.KN_TO_N / rearCount;
                }
                else if (frontCount > 0)
                {
                    frontBraking = brakingForce * DriveCommon.KN_TO_N / frontCount;
                    frontEBraking = brakingForce * DriveCommon.KN_TO_N / frontCount;
                    rearBraking = 0.0f;
                    rearEBraking = 0.0f;
                }
            }

            InitializeAdjust(ref frontTorque, ref rearTorque, ref frontBraking, ref rearBraking, ref frontEBraking, ref rearEBraking);

            m_groundY = Mathf.Min(groundY, adjustedY);
            m_gear = m_gearNeutral;

            foreach (Wheel w in m_wheelObjects)
            {
                if (w.isFront)
                {
                    w.AdjustWheel(frontTorque, frontBraking, frontEBraking, frontTorque > 0.0f ? s_drag_wheel_powered : s_drag_wheel);
                }
                else
                {
                    w.AdjustWheel(rearTorque, rearBraking, rearEBraking, rearTorque > 0.0f ? s_drag_wheel_powered : s_drag_wheel);
                }
            }

            float halfSA = (adjustedBounds.x * adjustedBounds.y + adjustedBounds.x * adjustedBounds.z + adjustedBounds.y * adjustedBounds.z);
            float massFactorLocal = massFactor;
            float massBiasLocal = massBias;
            float massCenterHeightLocal = massCenterHeight;
            float massCenterBiasLocal = massCenterBias;
            if (IsTrailer())
            {
                massFactorLocal = massFactorTrailer;
                massBiasLocal = massBiasTrailer;
                massCenterHeightLocal = massCenterHeightTrailer;
                massCenterBiasLocal = massCenterBiasTrailer;
            }

            m_vehicleRigidBody.drag = linearDrag * adjustedBounds.x * adjustedBounds.y / halfSA;
            m_vehicleRigidBody.angularDrag = angularDrag * adjustedBounds.y * adjustedBounds.z / halfSA;
            m_vehicleRigidBody.mass = halfSA * massFactorLocal + massBiasLocal;
            m_vehicleRigidBody.transform.position = position + Vector3.down * m_groundY;
            m_vehicleRigidBody.transform.rotation = rotation;
            m_vehicleRigidBody.centerOfMass = new Vector3(0.0f, adjustedY + adjustedBounds.y * massCenterHeightLocal, adjustedZ + massCenterBiasLocal * adjustedBounds.z);
            ConfigureSuspension();
            m_vehicleRigidBody.velocity = Vector3.zero;
            m_vehicleRigidBody.maxDepenetrationVelocity = DEPEN_VELOCITY;
            m_vehicleRigidBody.constraints = constraints;

            m_vehicleCollider.size = adjustedBounds;
            m_vehicleCollider.center = new Vector3(0.0f, adjustedY + 0.5f * adjustedBounds.y, adjustedZ + adjustedBounds.z * 0.5f);

            m_vehicleRigidBody.ResetInertiaTensor();

            InitializeEnd();

            if (IsPrimary()) DriveEffects.SetPrimary(m_effects);
            m_effects.UpdateVehicleInfo(vehicleInfo, vehicleColor, setColor);
            m_effects.StartEffects();

            gameObject.SetActive(true);
        }

        public void Deinitialize()
        {
            m_effects.StopEffects();

            foreach (Wheel w in m_wheelObjects)
            {
                Object.DestroyImmediate(w.gameObject);
            }
            m_wheelObjects.Clear();
            gameObject.SetActive(false);
            m_vehicleRigidBody.velocity = Vector3.zero;
            m_vehicleRigidBody.angularVelocity = Vector3.zero;

            m_vehicleColor = default;
            m_variationMaskInv = ~0u;
            m_vehicleInfo = null;
            m_prevPosition = Vector3.zero;
            m_prevVelocity = Vector3.zero;
            m_prevPrevVelocity = Vector3.zero;
            m_isTurning = false;
            m_isTrailer = false;
            m_gear = m_gearNeutral;
            m_driveMode = ENGINE_MODE_NEUTRAL;
            m_lastReset = 0.0f;
            m_distanceTravelled = 0.0f;
            m_steer = 0.0f;
            m_brake = 0.0f;
            m_handbrake = 0.0f;
            m_throttle = 0.0f;
            m_nextGearChange = 0.0f;
            m_lastThisGear = 0.0f;
            m_radps = 0.0f;
            m_prevRadps = 0.0f;
            m_radpsTrans = 0.0f;
            m_groundY = 0.0f;
        }

        public void RegisterWheel(Wheel w)
        {
            m_wheelCount++;

            if (w.isFront)
            {
                m_frontWheels++;
            }
            if (w.isRight)
            {
                m_rightWheels++;
            }
        }

        public void DeRegisterWheel(Wheel w)
        {
            m_wheelCount--;

            if (w.isFront)
            {
                m_frontWheels--;
            }
            if (w.isRight)
            {
                m_rightWheels--;
            }
        }

        public virtual void ConfigureExtras(bool bExtras) { }

        public virtual float odometer { get => m_distanceTravelled; }
        public virtual float speedometer { get => m_vehicleRigidBody.velocity.magnitude * DriveCommon.MS_TO_KMPH / ModSettings.MaxVelocity; }
        public virtual float tachometer { get => m_radps / enginePeakRPS; }
        public virtual float steer { get => m_steer * steerMax; }
        public virtual float brake { get => m_brake; }
        public virtual float handbrake { get => m_handbrake; }
        public virtual float throttle { get => m_throttle; }
        public virtual string gear { get => m_gearNames[m_gear]; }
        public virtual float speed { get => m_vehicleRigidBody.velocity.magnitude; }
        public virtual Vector3 velocity { get => m_vehicleRigidBody.velocity; }
        public virtual Vector3 acceleration { get => (m_prevVelocity - m_prevPrevVelocity) / Time.fixedDeltaTime; }
        public virtual float rpm { get => m_radps * DriveCommon.RPS_TO_RPM; }
        public virtual float radps { get => m_radps; }
        public virtual float angularAcceleration { get => (m_radps - m_prevRadps) / Time.fixedDeltaTime; }
        public virtual List<Wheel> wheels { get => m_wheelObjects; }
        public virtual Vehicle.Flags vehicleFlags { get => m_vehicleFlags; }
        public virtual uint variationMaskInv { get => m_variationMaskInv; }
        public virtual int wheelCount { get => m_wheelCount; }
        public virtual int frontCount { get => m_frontWheels; }
        public virtual int rearCount { get => m_wheelCount - m_frontWheels; }
        public virtual int rightCount { get => m_rightWheels; }
        public virtual int leftCount { get => m_wheelCount - m_rightWheels; }
        public virtual bool inlineWheels { get => rightCount == 0 || leftCount == 0; }
        public virtual bool parallelWheels { get => rearCount == 0 || frontCount == 0; }
        public virtual float springOffset { get => ModSettings.SpringOffset; }
        public virtual float springDamp { get => ModSettings.SpringDamp; }
        public virtual Vector3 frontLink { get => Vector3.forward * (0.5f * m_vehicleInfo.m_generatedInfo.m_size.z - m_vehicleInfo.m_attachOffsetFront) + Vector3.up * s_primaryVehicle.m_vehicleInfo.m_generatedInfo.m_tyres[0].w; }
        public virtual Vector3 backLink { get => Vector3.back * (0.5f * m_vehicleInfo.m_generatedInfo.m_size.z - m_vehicleInfo.m_attachOffsetBack) + Vector3.up * s_primaryVehicle.m_vehicleInfo.m_generatedInfo.m_tyres[0].w; }

        protected virtual float enginePower { get => ModSettings.EnginePower; }
        protected virtual float brakingForce { get => ModSettings.BrakingForce; }
        protected virtual float downForce { get => ModSettings.DownForce; }
        protected virtual float driveBias { get => ModSettings.DriveBias; }
        protected virtual float brakeBias { get => ModSettings.BrakeBias; }
        protected virtual float springSwayBar { get=> ModSettings.SpringSwayBar; }
        protected virtual float massCenterHeight {  get => ModSettings.MassCenterHeight; }
        protected virtual float massCenterBias {  get => ModSettings.MassCenterBias; }
        protected virtual float linearDrag { get => DRAG_FACTOR; }
        protected virtual float angularDrag { get => DRAG_FACTOR; }
        protected virtual float steerMax { get => STEER_MAX; }
        protected virtual float momentWheel { get => MOMENT_WHEEL; }
        protected virtual float parkSpeed { get => PARK_SPEED; }
        protected virtual float enginePeakRPS { get => ENGINE_PEAK_RPS; }
        protected virtual float engineOverRPS { get => ENGINE_OVER_RPS; }
        protected virtual float engineIdleRPS { get => ENGINE_IDLE_RPS; }
        protected virtual float massFactor { get => MASS_FACTOR; }
        protected virtual float massBias { get => MASS_BIAS; }
        protected virtual float rideHeight { get => RIDE_HEIGHT; }
        protected virtual float massCenterHeightTrailer { get => ModSettings.TrailerMassCenterHeight; }
        protected virtual float massCenterBiasTrailer { get => ModSettings.TrailerMassCenterBias; }
        protected virtual float massFactorTrailer { get => MASS_FACTOR_TRAILER; }
        protected virtual float massBiasTrailer { get => MASS_BIAS; }

        protected virtual ConfigurableJoint ConfigureJointInternal()
        {
            SoftJointLimitSpring limit = new SoftJointLimitSpring();
            limit.spring = DriveCommon.LINKAGE_K;
            limit.damper = DriveCommon.LINKAGE_D;

            SoftJointLimit low = new SoftJointLimit();
            low.limit = -DriveCommon.LINKAGE_A;

            SoftJointLimit high = new SoftJointLimit();
            high.limit = DriveCommon.LINKAGE_A;

            ConfigurableJoint joint = gameObject.AddComponent<ConfigurableJoint>();
            joint.anchor = backLink;
            joint.autoConfigureConnectedAnchor = true;
            joint.breakForce = Mathf.Infinity;
            joint.breakTorque = Mathf.Infinity;
            joint.xMotion = ConfigurableJointMotion.Locked;
            joint.yMotion = ConfigurableJointMotion.Locked;
            joint.zMotion = ConfigurableJointMotion.Locked;
            joint.angularXMotion = ConfigurableJointMotion.Limited;
            joint.angularYMotion = ConfigurableJointMotion.Free;
            joint.angularZMotion = ConfigurableJointMotion.Locked;
            joint.lowAngularXLimit = low;
            joint.highAngularXLimit = high;
            joint.angularXLimitSpring = limit;
            joint.enableCollision = false;
            return joint;
        }

        // Initialize the vehicle wheel configuration, calculate hitbox parameters, and configure constriants
        protected virtual void InitializeInternal(ref Vector3 adjustedBounds, ref float adjustedY, ref float adjustedZ, ref float groundY, ref RigidbodyConstraints constraints)
        {
            float width = adjustedBounds.x;
            float length = adjustedBounds.z;
            m_wheelObjects.Add(Wheel.InstanceWheel(this, new Vector3(width * 0.5f, groundY + RADIUS_WHEEL, adjustedZ + length), momentWheel, RADIUS_WHEEL, true, true));
            m_wheelObjects.Add(Wheel.InstanceWheel(this, new Vector3(-width * 0.5f, groundY + RADIUS_WHEEL, adjustedZ + length), momentWheel, RADIUS_WHEEL, true, true));
            m_wheelObjects.Add(Wheel.InstanceWheel(this, new Vector3(0.0f, groundY + RADIUS_WHEEL, adjustedZ + length * 0.5f), momentWheel, RADIUS_WHEEL, true, false));
            m_wheelObjects.Add(Wheel.InstanceWheel(this, new Vector3(width * 0.5f, groundY + RADIUS_WHEEL, adjustedZ), momentWheel, RADIUS_WHEEL, true, true, true));
            m_wheelObjects.Add(Wheel.InstanceWheel(this, new Vector3(-width * 0.5f, groundY + RADIUS_WHEEL, adjustedZ), momentWheel, RADIUS_WHEEL, true, true, true));
        }
        
        protected virtual void InitializeAdjust(ref float frontTorque, ref float rearTorque, ref float frontBraking, ref float rearBraking, ref float frontEBraking, ref float rearEBraking)
        {

        }

        protected virtual void InitializeEnd()
        {

        }

        // PreProcess function that runs before any physics calculation.
        protected virtual void PhysicsPreProcess(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {

        }

        private void ConfigureSuspension()
        {
            if (wheelCount == 0)
            {
                return;
            }

            float minX = float.MaxValue;
            float maxX = float.MinValue;
            float minZ = float.MaxValue;
            float maxZ = float.MinValue;
            foreach (Wheel w in m_wheelObjects)
            {
                Vector3 p = w.wheelOrigin;
                minX = Mathf.Min(minX, p.x);
                maxX = Mathf.Max(maxX, p.x);
                minZ = Mathf.Min(minZ, p.z);
                maxZ = Mathf.Max(maxZ, p.z);
            }
            if (IsTrailer())
            {
                maxZ = Mathf.Max(maxZ, frontLink.z);
            }

            Vector3 com = m_vehicleRigidBody.centerOfMass;
            float frontFraction = (maxZ - minZ > DriveCommon.FLOAT_ERROR)
                ? Mathf.Clamp01((com.z - minZ) / (maxZ - minZ)) : 0.5f;
            float rightFraction = (maxX - minX > DriveCommon.FLOAT_ERROR)
                ? Mathf.Clamp01((com.x - minX) / (maxX - minX)) : 0.5f;

            float[] loadFractions = new float[wheelCount];
            float loadSum = 0.0f;
            for (int i = 0; i < wheelCount; i++)
            {
                Vector3 p = m_wheelObjects[i].wheelOrigin;
                float zFraction = (maxZ - minZ > DriveCommon.FLOAT_ERROR)
                    ? Mathf.Clamp01((p.z - minZ) / (maxZ - minZ)) : 0.5f;
                float xFraction = (maxX - minX > DriveCommon.FLOAT_ERROR)
                    ? Mathf.Clamp01((p.x - minX) / (maxX - minX)) : 0.5f;

                // Bilinear weighting approximates static load distribution for
                // two-wheel, four-wheel, tandem, and multi-axle layouts.
                float longitudinalWeight = Mathf.Lerp(1.0f - frontFraction, frontFraction, zFraction);
                float lateralWeight = Mathf.Lerp(1.0f - rightFraction, rightFraction, xFraction);
                loadFractions[i] = Mathf.Max(longitudinalWeight * lateralWeight, DriveCommon.FLOAT_ERROR);
                loadSum += loadFractions[i];
            }

            // springOffset defines the configured zero-compression ride height.
            // Use it as the characteristic suspension travel so the existing
            // normalized stiffness setting remains the single tuning parameter.
            float referenceTravel = Mathf.Max(Mathf.Abs(springOffset), 0.05f);
            float totalStiffness = m_vehicleRigidBody.mass * ModSettings.Gravity / referenceTravel;
            float stiffnessScale = Mathf.Max(springDamp, DriveCommon.FLOAT_ERROR);

            for (int i = 0; i < wheelCount; i++)
            {
                float loadFraction = loadFractions[i] / loadSum;
                float wheelMass = m_vehicleRigidBody.mass * loadFraction;
                float wheelStiffness = totalStiffness * loadFraction * stiffnessScale;
                float wheelDamping = 2.0f * Mathf.Sqrt(wheelStiffness * wheelMass);
                m_wheelObjects[i].ConfigureSuspension(wheelMass, wheelStiffness, wheelDamping);
            }
        }

        // Function that runs immediately after gravity is applied and TBN calculations are complete.
        protected virtual void PhysicsAfterTBN(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {

        }

        // Adjust suspension calculations after wheel suspension and velocity updates. Finalize normal impulses.
        protected virtual void PhysicsAdjustSuspension(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {
            float frontCompression = 0.0f;
            float rearCompression = 0.0f;
            foreach (Wheel w in m_wheelObjects)
            {
                if (w.isFront)
                {
                    frontCompression += w.wheelCompression;
                }
                else
                {
                    rearCompression += w.wheelCompression;
                }
            }

            if (frontCount > 0)
            {
                frontCompression /= frontCount;
            }
            if (rearCount > 0)
            {
                rearCompression /= rearCount;
            }

            foreach (Wheel w in m_wheelObjects)
            {
                w.AddImpulses(impulseY: (w.wheelCompression - (w.isFront ? frontCompression : rearCompression)) * springSwayBar * DriveCommon.KN_TO_N * Time.fixedDeltaTime);
            }
        }

        // Function that runs immediately after PhysicsAdjustSuspension. Assigns the per-wheel grip
        // coefficients after the wheel normal state is complete. This is the single place where grip
        // policy lives; the tire-force solver only reads the stored coefficients.
        protected virtual void PhysicsFrictionCalculation(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {
            foreach (Wheel wheel in m_wheelObjects)
            {
                if (wheel.isOnGround && wheel.wheelGroundType == MapUtils.COLLISION_TYPE.ROAD)
                {
                    wheel.SetFriction(
                        ModSettings.GripCoeffS, ModSettings.GripCoeffS,
                        ModSettings.GripCoeffK, ModSettings.GripCoeffK);
                }
                else
                {
                    wheel.SetFriction(
                        ModSettings.GripCoeffK * 1.1f, ModSettings.GripCoeffK,
                        ModSettings.GripCoeffK * 1.1f, ModSettings.GripCoeffK);
                }
            }
        }

        // Function runs immediately after PhysicsFrictionCalculation. Feeds updated wheel velocity back to the engine.
        protected virtual void PhysicsFeedbackWheelAndEngine(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {
            float engineRps = 0.0f;

            foreach (Wheel w in m_wheelObjects)
            {
                // record distance travelled from previous tick
                m_distanceTravelled += w.wheelRadps * w.wheelRadius * Time.fixedDeltaTime / wheelCount;

                // apply wheel drag from previous tick
                w.ApplyDrag();

                engineRps += w.wheelRadps * w.wheelTorqueFract;
            }

            m_radpsTrans = engineRps;

            if (IsNeutral())
            {
                engineRps = m_throttle * enginePeakRPS;
            }
            else
            {
                engineRps *= m_gearRatios[m_gear];
            }

            m_prevRadps = m_radps;
            engineRps = Mathf.Clamp(engineRps, engineIdleRPS, engineOverRPS);
            m_radps = Mathf.Lerp(engineRps, m_radps, s_engine_inertia);
        }

        // Function runs immediately after PhysicsFrictionCalculation if the vehicle is a trailer. Feeds updated wheel velocity back to the engine.
        protected virtual void PhysicsFeedbackWheelAndEngineTrailer(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {
            float radpsTrans = 0.0f;

            foreach (Wheel w in m_wheelObjects)
            {
                // record distance travelled from previous tick
                m_distanceTravelled += w.wheelRadps * w.wheelRadius * Time.fixedDeltaTime / wheelCount;

                // apply wheel drag from previous tick
                w.ApplyDrag();

                radpsTrans += w.wheelRadps;
            }

            m_radpsTrans = radpsTrans / wheelCount;

            m_prevRadps = m_radps;
            radpsTrans = Mathf.Clamp(radpsTrans, 0.0f, engineOverRPS);
            m_radps = Mathf.Lerp(radpsTrans, m_radps, s_engine_inertia);
            if (s_primaryVehicle.m_prevVelocity.magnitude < m_prevVelocity.magnitude)
            {
                m_handbrake = Mathf.Max(m_handbrake, Mathf.Clamp01(m_prevVelocity.magnitude - s_primaryVehicle.m_prevVelocity.magnitude));
            }
        }

        // Torque curve.
        protected virtual float GetTorque(float radps) // Torque curve 27x(k-x)/(4k^3)+max(3(k/2-x)^3/k^4,0)
        {
            // Check https://www.desmos.com/calculator/fp0csjaazj for formulation.
            float k = enginePeakRPS;
            float x = Mathf.Max(radps, engineIdleRPS);
            float rawval = 27.0f * x * (k - x) / (4.0f * k * k * k) + Mathf.Max(3 * Mathf.Pow(k * 0.5f - x, 3.0f) / (k * k * k * k), 0.0f);
            return enginePower * DriveCommon.KW_TO_W * (1.0f - DRAG_DRIVETRAIN) * rawval;
        }

        // Power curve. Should not be modified. Derived from torque curve.
        protected float GetPower(float radps) // Power curve 27x^2(k-x)/(4k^3)
        {
            return GetTorque(radps) * radps;
        }

        // Function runs immediately after PhysicsFeedbackWheelAndEngine with auto transmissions. Selects a new gear based on engine state.
        protected virtual void PhysicsSelectGear(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {
            if (m_driveMode == ENGINE_MODE_FORWARD)
            {
                int chosenGear = Mathf.Max(m_gear, m_gearNeutral + 1);
                float currTorque = m_gearRatios[chosenGear] * GetTorque(m_radps);
                float predTransRps = m_radps / (IsNeutral() ? 1.0f : m_gearRatios[m_gear]);

                for (int gear = m_gearNeutral + 1; gear < m_gearRatios.Length; gear++)
                {
                    float tmpTorque = m_gearRatios[gear] * GetTorque(predTransRps * m_gearRatios[gear]);
                    if (tmpTorque > currTorque * (1.0f + ENGINE_AUTO_SHIFT_THRESH))
                    {
                        chosenGear = gear;
                        currTorque = tmpTorque;
                    }
                }

                if (m_gear == chosenGear)
                {
                    m_lastThisGear = Time.time;
                }

                if (m_gear != chosenGear && Time.time > m_nextGearChange && ( IsNeutral() || Time.time > m_lastThisGear + GEAR_CONFIRM))
                {
                    m_gear = chosenGear;
                    m_nextGearChange = Time.time + GEAR_RESP_AUTO;
                }
            }
            else if (m_driveMode == ENGINE_MODE_REVERSE)
            {
                int chosenGear = Mathf.Min(m_gear, m_gearNeutral - 1);
                float currTorque = m_gearRatios[chosenGear] * GetTorque(m_radps);
                float predTransRps = m_radps / (IsNeutral() ? -1.0f : m_gearRatios[m_gear]);

                for (int gear = m_gearNeutral - 1; gear >= 0; gear--)
                {
                    float tmpTorque = m_gearRatios[gear] * GetTorque(predTransRps * m_gearRatios[gear]);
                    if (tmpTorque < currTorque * (1.0f + ENGINE_AUTO_SHIFT_THRESH))
                    {
                        chosenGear = gear;
                        currTorque = tmpTorque;
                    }
                }

                if (m_gear == chosenGear)
                {
                    m_lastThisGear = Time.time;
                }

                if (m_gear != chosenGear && Time.time > m_nextGearChange && (IsNeutral() || Time.time > m_lastThisGear + GEAR_CONFIRM))
                {
                    m_gear = chosenGear;
                    m_nextGearChange = Time.time + GEAR_RESP_AUTO;
                }
            }
            else
            {
                m_gear = m_gearNeutral;
            }
        }

        // PostProcess function that runs after all physics calculations.
        protected virtual void PhysicsPostProcess(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel, Vector3 upVec, Vector3 forwardVec)
        {

        }

        protected virtual void HandleInputOnFixedUpdate(int invert)
        {
            // Throttle and Brake
            bool throttling = false;
            bool braking = false;
            float st = Input.GetAxisRaw(DriveCommon.AXIS_STEER);
            float tb = -Input.GetAxisRaw(DriveCommon.AXIS_THROTTLEBRAKE);
            if (Input.GetKey((KeyCode)Settings.ModSettings.KeyMoveForward.Key) || tb > 0.0f)
            {
                if (ModSettings.AutoTrans)
                {
                    if (invert < 0)
                    {
                        if (m_driveMode <= ENGINE_MODE_NEUTRAL)
                        {
                            m_throttle = 0.0f;
                            m_brake = Mathf.Clamp01(m_brake + Time.fixedDeltaTime * THROTTLE_RESP);
                            if (tb > 0.0f) // override with controller value if present
                            {
                                m_brake = tb;
                            }
                            braking = true;
                        }
                    }
                    else if (m_throttle == 0.0f && Time.time > m_nextGearChange && m_driveMode <= ENGINE_MODE_NEUTRAL)
                    {
                        m_driveMode++;
                        m_nextGearChange = Time.time + GEAR_RESP_AUTO;
                    }
                    if (m_driveMode > ENGINE_MODE_NEUTRAL)
                    {
                        m_brake = 0.0f;
                        m_throttle = Mathf.Clamp01(m_throttle + Time.fixedDeltaTime * THROTTLE_RESP);
                        if (tb > 0.0f) // override with controller value if present
                        {
                            m_throttle = tb;
                        }
                        throttling = true;
                    }
                }
                else // ManualTrans
                {
                    m_throttle = Mathf.Clamp01(m_throttle + Time.fixedDeltaTime * THROTTLE_RESP);
                    if (tb > 0.0f) // override with controller value if present
                    {
                        m_throttle = tb;
                    }
                    throttling = true;
                }
            }
            if (Input.GetKey((KeyCode)Settings.ModSettings.KeyMoveBackward.Key) || tb < 0.0f)
            {
                if (ModSettings.AutoTrans)
                {
                    if (invert > 0)
                    {
                        if (m_driveMode >= ENGINE_MODE_NEUTRAL)
                        {
                            m_throttle = 0.0f;
                            m_brake = Mathf.Clamp01(m_brake + Time.fixedDeltaTime * THROTTLE_RESP);
                            if (tb < 0.0f) // override with controller value if present
                            {
                                m_brake = -tb;
                            }
                            braking = true;
                        }
                    }
                    else if (m_throttle == 0.0f && Time.time > m_nextGearChange && m_driveMode >= ENGINE_MODE_NEUTRAL)
                    {
                        m_driveMode--;
                        m_nextGearChange = Time.time + GEAR_RESP_AUTO;
                    }
                    if (m_driveMode < ENGINE_MODE_NEUTRAL)
                    {
                        m_brake = 0.0f;
                        m_throttle = Mathf.Clamp01(m_throttle + Time.fixedDeltaTime * THROTTLE_RESP);
                        if (tb < 0.0f) // override with controller value if present
                        {
                            m_throttle = -tb;
                        }
                        throttling = true;
                    }
                }
                else // ManualTrans
                {
                    m_brake = Mathf.Clamp01(m_brake + Time.fixedDeltaTime * THROTTLE_RESP);
                    if (tb < 0.0f) // override with controller value if present
                    {
                        m_brake = -tb;
                    }
                    braking = true;
                }
            }
            if (ModSettings.AutoTrans && invert == 0 && m_throttle == 0.0f)
            {
                if (m_driveMode != ENGINE_MODE_NEUTRAL && Time.time > m_nextGearChange)
                {
                    m_driveMode = ENGINE_MODE_NEUTRAL;
                    m_nextGearChange = Time.time + GEAR_RESP_AUTO;
                }
                m_brake = 1.0f;
                braking = true;
            }
            if (!throttling)
            {
                m_throttle = Mathf.Clamp01(m_throttle - Time.fixedDeltaTime * THROTTLE_REST);
            }
            if (!braking)
            {
                m_brake = Mathf.Clamp01(m_brake - Time.fixedDeltaTime * THROTTLE_REST);
            }

            // Steering
            m_isTurning = false;
            float steerLimit = Mathf.Clamp(1.0f - STEER_DECAY * Vector3.Magnitude(m_vehicleRigidBody.velocity), 0.01f, 1.0f);
            if (Input.GetKey((KeyCode)Settings.ModSettings.KeyMoveRight.Key))
            {
                float factor = (m_steer < 0.0f) ? STEER_RESP + STEER_REST : STEER_RESP;
                m_steer = Mathf.Clamp(m_steer + Time.fixedDeltaTime * factor, -steerLimit, steerLimit);
                m_isTurning = true;
            }
            if (Input.GetKey((KeyCode)Settings.ModSettings.KeyMoveLeft.Key))
            {
                float factor = (m_steer > 0.0f) ? STEER_RESP + STEER_REST : STEER_RESP;
                m_steer = Mathf.Clamp(m_steer - Time.fixedDeltaTime * factor, -steerLimit, steerLimit);
                m_isTurning = true;
            }
            if (st != 0.0f)
            {
                m_isTurning = true;
                m_steer = st;
            }
            if (!m_isTurning)
            {
                if (m_steer > 0.0f)
                {
                    m_steer = Mathf.Clamp(m_steer - Time.fixedDeltaTime * STEER_REST, 0.0f, steerLimit);
                }
                if (m_steer < 0.0f)
                {
                    m_steer = Mathf.Clamp(m_steer + Time.fixedDeltaTime * STEER_REST, -steerLimit, 0.0f);
                }
            }

            // Handbrake
            if (Input.GetKey((KeyCode)Settings.ModSettings.KeyHandbrake.Key) || Input.GetKey(DriveCommon.s_handbrakeController1) || Input.GetKey(DriveCommon.s_handbrakeController2))
            {
                m_handbrake = Mathf.Clamp01(m_handbrake + Time.fixedDeltaTime * THROTTLE_RESP);
            }
            else
            {
                m_handbrake = Mathf.Clamp01(m_handbrake - Time.fixedDeltaTime * THROTTLE_REST);
            }
        }

        protected virtual void AwakeExt()
        {

        }

        protected virtual void HandleInputOnUpdate()
        {
            if (Input.GetKeyDown((KeyCode)Settings.ModSettings.KeyResetVehicle.Key) && m_lastReset + RESET_FREQ < Time.time)
            {
                Vector3 dir = m_vehicleRigidBody.transform.TransformDirection(Vector3.forward);
                Vector3 terrainNorm = MapUtils.TerrainNormal(m_vehicleRigidBody.transform.position, out _);
                if (Mathf.Abs(Vector3.Dot(dir, terrainNorm)) > 1.0f - DriveCommon.FLOAT_ERROR)
                {
                    dir += Vector3.forward;
                }
                dir = dir - Vector3.Dot(dir, terrainNorm) * terrainNorm;
                dir = dir.normalized;
                Quaternion rot = Quaternion.LookRotation(dir, terrainNorm);
                Vector3 pos = m_vehicleRigidBody.transform.position;
                pos.y = MapUtils.CalculateHeight(pos, RESET_SCAN_HEIGHT, out var _) - m_groundY + RESET_HEIGHT;
                m_vehicleRigidBody.transform.SetPositionAndRotation(pos, rot);
                m_lastReset = Time.time;
            }
            if (!ModSettings.AutoTrans)
            {
                if ((Input.GetKeyDown((KeyCode)Settings.ModSettings.KeyGearUp.Key) || Input.GetKeyDown(DriveCommon.s_upshiftController1) || Input.GetKeyDown(DriveCommon.s_upshiftController2))
                    && m_nextGearChange < Time.time
                    && m_gear < m_gearRatios.Length - 1)
                {
                    m_gear += 1;
                    m_nextGearChange = Time.time + GEAR_RESP;
                }
                if ((Input.GetKeyDown((KeyCode)Settings.ModSettings.KeyGearDown.Key) || Input.GetKeyDown(DriveCommon.s_downshiftController1) || Input.GetKeyDown(DriveCommon.s_downshiftController2))
                    && m_nextGearChange < Time.time
                    && m_gear > 0)
                {
                    m_gear -= 1;
                    m_nextGearChange = Time.time + GEAR_RESP;
                }
            }
        }

        private void Awake()
        {
            m_vehicleRigidBody = gameObject.AddComponent<Rigidbody>();
            m_vehicleRigidBody.isKinematic = false;
            m_vehicleRigidBody.useGravity = false;
            m_vehicleRigidBody.freezeRotation = false;
            m_vehicleRigidBody.interpolation = RigidbodyInterpolation.Interpolate;

            PhysicMaterial material = new PhysicMaterial();
            material.bounciness = 0.05f;
            material.staticFriction = 0.1f;

            m_vehicleCollider = gameObject.AddComponent<BoxCollider>();
            m_vehicleCollider.material = material;

            m_effects = gameObject.AddComponent<DriveEffects>();
            m_effects.Initialize(this);

            if (s_first_create)
            {
                s_first_create = false;
                s_engine_inertia = (float)System.Math.Pow(ENGINE_INERTIA, Time.fixedDeltaTime);
                s_drag_wheel_powered = (float)(1.0 - System.Math.Pow(1.0 - DRAG_WHEEL_POWERED, Time.fixedDeltaTime));
                s_drag_wheel = (float)(1.0 - System.Math.Pow(1.0 - DRAG_WHEEL, Time.fixedDeltaTime));
                s_primaryVehicle = this;
            }

            AwakeExt();
        }

        private void Update()
        {
            HandleInputOnUpdate();

            DebugHelper.DrawDebugBox(m_vehicleCollider.size, m_vehicleCollider.transform.TransformPoint(m_vehicleCollider.center), m_vehicleCollider.transform.rotation, Color.magenta);
        }
        private void FixedUpdate()
        {
            Vector3 vehiclePos = m_vehicleRigidBody.transform.position;
            Vector3 vehicleVel = m_vehicleRigidBody.velocity;
            Vector3 vehicleAngularVel = m_vehicleRigidBody.angularVelocity;

            float speed = Vector3.Dot(Vector3.forward, m_vehicleRigidBody.transform.InverseTransformDirection(vehicleVel));
            int invert = Mathf.Abs(speed) < parkSpeed ? 0 : (speed > 0.0f ? 1 : -1);

            if (IsTrailer())
            {   
                m_brake = s_primaryVehicle.m_brake;
                m_handbrake = s_primaryVehicle.m_handbrake;
            }
            else
            {
                HandleInputOnFixedUpdate(invert);
            }

            WheelPhysics(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel);

            LimitVelocity();

            m_prevPrevVelocity = m_prevVelocity;
            m_prevVelocity = vehicleVel;
            m_prevPosition = vehiclePos;
        }

        private void OnCollisionEnter(Collision collision)
        {
            LimitVelocity();

            ColliderContainer container = collision.collider.gameObject.GetComponent<ColliderContainer>();
            if (container?.Type == ColliderContainer.ContainerType.TYPE_VEHICLE)
            {
                Array16<Vehicle> buffer = Singleton<VehicleManager>.instance.m_vehicles;
                if (container.ID >= buffer.m_buffer.Length)
                {
                    return;
                }

                ref Vehicle otherVehicle = ref buffer.m_buffer[container.ID];
                if ((otherVehicle.m_flags & Vehicle.Flags.Created) == 0)
                {
                    return;
                }

                ref Vector3 otherVelocity = ref (otherVehicle.m_lastFrame <= 1 ?
                    ref (otherVehicle.m_lastFrame == 0 ? ref otherVehicle.m_frame0.m_velocity : ref otherVehicle.m_frame1.m_velocity) :
                    ref (otherVehicle.m_lastFrame == 2 ? ref otherVehicle.m_frame2.m_velocity : ref otherVehicle.m_frame3.m_velocity));

                // Never write an invalid value back into the game's own vehicle data; a NaN
                // velocity here would corrupt the game simulation and can freeze it.
                if (!DriveCommon.IsFinite(otherVelocity) || !DriveCommon.IsFinite(m_vehicleRigidBody.velocity))
                {
                    return;
                }

                float collisionOrientation = Vector3.Dot(Vector3.Normalize(m_vehicleRigidBody.position - collision.collider.transform.position), Vector3.Normalize(otherVelocity));

                otherVelocity = otherVelocity * 0.8f * (0.5f + (-collisionOrientation + 1.0f) * 0.25f);
            }
        }

        private void OnCollisionStay(Collision collision)
        {
            LimitVelocity();
        }

        private void OnCollisionExit(Collision collision)
        {
            LimitVelocity();
        }
        private void OnGUI()
        {
            if (Event.current.type == EventType.Repaint && Logging.DetailLogging)
            {
                StringBuilder debugString = new StringBuilder();
                debugString.AppendFormat("v: {0}\n", this);
                debugString.AppendFormat("dm: {0} g: {1}\n", m_driveMode, m_gear);
                debugString.AppendFormat("t: {0} b: {1} hb: {2}\n", m_throttle.ToString("0.000"), m_brake.ToString("0.000"), m_handbrake.ToString("0.000"));
                debugString.AppendFormat("st: {0}\n", m_steer.ToString("0.000"));
                debugString.AppendFormat("rps: {0} rpst: {1}\n", m_radps.ToString("0.000"), m_radpsTrans.ToString("0.000"));
                debugString.AppendFormat("m: {0} wct: {1} rwct: {2} fwct: {3}\n", m_vehicleRigidBody.mass, wheelCount, rightCount, frontCount);
                for (int index = 0; index < m_wheelObjects.Count; index++)
                {
                    Wheel w = m_wheelObjects[index];
                    debugString.AppendFormat("w[{0}] o:{1} g:{2} s:{3} rps:{4}\n", index, w.wheelOrigin, w.isOnGround, w.wheelSlip.ToString("0.000"), w.wheelRadps.ToString("0.000"));
                }

                GUIStyle m_style = new GUIStyle(GUI.skin.label);
                m_style.fontSize = 20;
                m_style.normal.textColor = Color.white;

                GUI.Label(new Rect(100f, 100f + (IsTrailer() ? 350f : 0f), 700f, 350f), debugString.ToString(), m_style);
            }
        }

        private void WheelPhysics(ref Vector3 vehiclePos, ref Vector3 vehicleVel, ref Vector3 vehicleAngularVel)
        {
            Vector3 upVec = m_vehicleRigidBody.transform.TransformDirection(Vector3.up).normalized;
            Vector3 forwardVec = m_vehicleRigidBody.transform.TransformDirection(Vector3.forward).normalized;

            PhysicsPreProcess(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);

            m_vehicleRigidBody.AddForce(Vector3.down * (ModSettings.Gravity * m_vehicleRigidBody.mass) - upVec * downForce * Mathf.Abs(Vector3.Dot(vehicleVel, forwardVec)), ForceMode.Force);

            ApplySteering();

            foreach (Wheel w in m_wheelObjects)
            {
                // first calculate the heights and tbn at each wheel.
                w.CalcRoadState();
            }

            PhysicsAfterTBN(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);

            foreach (Wheel w in m_wheelObjects)
            {
                w.CalcWheelState(upVec);
            }

            PhysicsAdjustSuspension(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);

            PhysicsFrictionCalculation(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);

            // calculate new engine and wheel angular velocity
            if (!IsTrailer())
            {
                PhysicsFeedbackWheelAndEngine(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);
            }
            else
            {
                PhysicsFeedbackWheelAndEngineTrailer(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);
            }

            if (ModSettings.AutoTrans && !IsTrailer())
            {
                PhysicsSelectGear(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);
            }

            PhysicsFeedForwardWheelAndEngine(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);

            int brakeHoldWheelCount = 0;
            foreach (Wheel w in m_wheelObjects)
            {
                if (w.isOnGround
                    && (m_brake > DriveCommon.FLOAT_ERROR
                        || (m_handbrake > DriveCommon.FLOAT_ERROR && !w.isFront)))
                {
                    brakeHoldWheelCount++;
                }
            }

            bool brakeHoldRequested = (m_brake > DriveCommon.FLOAT_ERROR || m_handbrake > DriveCommon.FLOAT_ERROR)
                && m_throttle <= DriveCommon.FLOAT_ERROR
                && brakeHoldWheelCount > 0;

            float totalGroundNormal = TotalGroundNormalImpulse();
            foreach (Wheel w in m_wheelObjects)
            {
                // calculate the lateral and longitudinal forces. Apply all forces.
                if (w.isOnGround)
                {
                    ApplyTireForces(w, brakeHoldWheelCount, brakeHoldRequested, totalGroundNormal);
                }
            }

            PhysicsPostProcess(ref vehiclePos, ref vehicleVel, ref vehicleAngularVel, upVec, forwardVec);
        }

        private float CalculateContactEffectiveMass(Vector3 contactPoint, Vector3 direction)
        {
            Vector3 leverArm = contactPoint - m_vehicleRigidBody.worldCenterOfMass;
            Vector3 torqueAxis = Vector3.Cross(leverArm, direction);
            Quaternion inertiaRotation = m_vehicleRigidBody.transform.rotation * m_vehicleRigidBody.inertiaTensorRotation;
            Vector3 localTorque = Quaternion.Inverse(inertiaRotation) * torqueAxis;
            Vector3 inertia = m_vehicleRigidBody.inertiaTensor;
            Vector3 localAngularResponse = new Vector3(
                localTorque.x / Mathf.Max(inertia.x, DriveCommon.FLOAT_ERROR),
                localTorque.y / Mathf.Max(inertia.y, DriveCommon.FLOAT_ERROR),
                localTorque.z / Mathf.Max(inertia.z, DriveCommon.FLOAT_ERROR));
            Vector3 angularResponse = inertiaRotation * localAngularResponse;
            Vector3 pointResponse = Vector3.Cross(angularResponse, leverArm);
            float inverseMass = 1.0f / Mathf.Max(m_vehicleRigidBody.mass, DriveCommon.FLOAT_ERROR)
                + Vector3.Dot(pointResponse, direction);
            return 1.0f / inverseMass;
        }

        private void LimitVelocity()
        {
            Vector3 velocity = m_vehicleRigidBody.velocity;
            if (!DriveCommon.IsFinite(velocity))
            {
                // Every NaN comparison is false, so a NaN velocity would slip through the
                // magnitude check below and propagate through the solver; zero it instead.
                m_vehicleRigidBody.velocity = Vector3.zero;
                return;
            }

            if (velocity.magnitude > Settings.ModSettings.MaxVelocity / DriveCommon.MS_TO_KMPH)
            {
                m_vehicleRigidBody.AddForce(velocity.normalized * Settings.ModSettings.MaxVelocity / DriveCommon.MS_TO_KMPH - velocity, ForceMode.VelocityChange);
            }
        }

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
        private void ApplySteering()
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
            float currentNormalLoad = w.wheelNormalImpulse / Time.fixedDeltaTime;
            float staticNormalLoad = Mathf.Max(w.wheelStaticLoad, DriveCommon.FLOAT_ERROR);
            float loadRatio = Mathf.Max(currentNormalLoad / staticNormalLoad, DriveCommon.FLOAT_ERROR);
            float loadScale = Mathf.Clamp(
                Mathf.Pow(loadRatio, -TIRE_LOAD_SENSITIVITY),
                TIRE_MIN_LOAD_SCALE,
                TIRE_MAX_LOAD_SCALE);
            float peakLongImpulse = w.wheelNormalImpulse * w.wheelGripCoeffSZ * loadScale;
            float peakLatImpulse = w.wheelNormalImpulse * w.wheelGripCoeffSX * loadScale;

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
            float rollingImpulse = relativeSpeed / inverseRelativeMass;

            // ---- Combined-slip tire curve ----
            TireModel.CombinedSlip(
                relativeSpeed / Mathf.Max(Mathf.Abs(longSpeed), DriveCommon.LOW_SPEED_SLIP_FLOOR),
                w.wheelLateralSlipAngleFiltered,
                w.wheelOptimalLongitudinalSlip,
                TIRE_LAT_PEAK_ANGLE,
                w.wheelGripCoeffKZ / Mathf.Max(w.wheelGripCoeffSZ, DriveCommon.FLOAT_ERROR),
                w.wheelGripCoeffKX / Mathf.Max(w.wheelGripCoeffSX, DriveCommon.FLOAT_ERROR),
                TireDirectionalBlend(),
                out float longNorm,
                out float latNorm);

            // Implicit clamp: never apply more than the impulse that would zero the slip velocity.
            // That limit includes the wheel's own inertia (a free wheel only needs to spin up to ground speed).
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
