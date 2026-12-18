using DriveIt.Settings;
using DriveIt.Utils;
using UnityEngine;

namespace DriveIt.Vehicles
{
    public class Wheel : MonoBehaviour
    {
        private const float GRIP_SLIP_SPEED_LOW = 8.0f;
        private const float GRIP_SLIP_SPEED_HIGH = 40.0f;
        private const float SLIP_SPEED_REFERENCE_MIN = DriveCommon.LOW_SPEED_SLIP_FLOOR;
        private const float RELAXATION_LENGTH = 0.3f;
        private const float RELAXATION_MIN_SPEED = DriveCommon.LOW_SPEED_HOLD;
        // Bump-stop limits for suspension travel. Extension is capped at the static sag (maxExtension)
        private const float BUMP_STOP_TRAVEL_MULT = 3.0f;
        private const float BUMP_STOP_MIN_TRAVEL = DriveCommon.ROAD_WALL_HEIGHT;
        // Rate limit on suspension travel velocity (m/s). 
        private const float MAX_SPRING_VEL = 10.0f;
        // Cap on the normal impulse per tick, as a multiple of the wheel's static preload impulse
        // (springMass * gravity * dt).
        private const float MAX_IMPULSE_MULT = 10.0f;

        public const float GRIP_HIGH_SLIP = 0.5f;
        public const float GRIP_OPTIM_SLIP = 0.2f;
        public const float VALID_INCLINE = 0.5f;
        public float wheelLateralSlipAngleFiltered { get => lateralSlipAngleFiltered; }
        public bool isOnGround { get => onGround; }
        public MapUtils.COLLISION_TYPE wheelGroundType { get => groundType; }
        public Vector3 wheelGroundNormal { get => normal; }
        public Vector3 wheelGroundTangent { get => tangent; }
        public Vector3 wheelGroundBinormal { get => binormal; }
        public Vector3 wheelContactPoint { get => contactPoint; }
        public Vector3 wheelContactVelocity { get => contactVelocity; }
        public float wheelNormalImpulse { get => impulse.y; }
        public float wheelStaticLoad { get => springMass * ModSettings.Gravity; }
        public float wheelTangentImpulse { get => impulse.z; }
        public float wheelBinormalImpulse { get => impulse.x; }
        public float wheelTorqueFract { get => torqueFract; }
        public float wheelBrakeForce { get => brakeForce; }
        public float wheelHandbrakeForce { get => handbrakeForce; }
        public float wheelRadps { get => radps; }
        public float wheelSlip { get => slip; }
        public float wheelLongitudinalSlip { get => longitudinalSlip; }
        public float wheelLateralSlipAngle { get => lateralSlipAngle; }
        public float wheelRelativeSlipVelocity { get => relativeSlipVelocity; }
        public bool wheelBrakeStopPending { get => brakeStopPending; }
        public float wheelOptimalLongitudinalSlip { get => GRIP_OPTIM_SLIP; }
        public float wheelHighLongitudinalSlip { get => GRIP_HIGH_SLIP; }
        public float wheelOptimSlip { get => slip - GRIP_OPTIM_SLIP; }
        public float wheelHighSlip { get => slip - GRIP_HIGH_SLIP; }
        public float wheelGripCoeffSX { get => gripCoeffSX; }
        public float wheelGripCoeffSZ { get => gripCoeffSZ; }
        public float wheelGripCoeffKX { get => gripCoeffKX; }
        public float wheelGripCoeffKZ { get => gripCoeffKZ; }
        public float wheelCompression { get => compression; }
        public float wheelMaxExtension { get => maxExtension; }
        public Vector3 wheelOrigin { get => origin; }
        public float wheelRadius { get => radius; }
        public float wheelMoment { get => moment; }
        public bool isPowered { get => powered && (torqueFract > 0.0f); }
        public bool isSteerable { get => steerable; }
        public bool isInvertedSteer { get => inverted; }
        public bool isFront { get => front; }
        public bool isRight { get => right; }

        private VehicleGeneric vehicle;
        private MapUtils.COLLISION_TYPE groundType;
        private Vector3 origin;
        private Vector3 tangent;
        private Vector3 binormal;
        private Vector3 normal;
        private Vector3 heightSample;
        private Vector3 contactPoint;
        private Vector3 contactVelocity;
        private Vector3 impulse;
        private float radius;
        private float moment;
        private float radps;
        private float drag;
        private float torqueFract;
        private float brakeForce;
        private float handbrakeForce;
        private float compression;
        private float travel;
        private float springMass;
        private float springStiffness;
        private float springDamping;
        private float maxExtension;
        private float gripCoeffSX;
        private float gripCoeffSZ;
        private float gripCoeffKX;
        private float gripCoeffKZ;
        private float slip;
        private float longitudinalSlip;
        private float lateralSlipAngle;
        private float lateralSlipAngleFiltered;
        private float relativeSlipVelocity;
        private bool brakeStopPending;
        private bool onGround;
        private bool powered;
        private bool steerable;
        private bool inverted;
        private bool front;
        private bool right;


        public static Wheel InstanceWheel(VehicleGeneric parent, Vector3 localpos, float moment, float radius, bool isPowered = true, bool isSteerable = false, bool isInvertedSteer = false)
        {
            GameObject wheelObject = new GameObject("Wheel");
            Wheel w = wheelObject.AddComponent<Wheel>();
            wheelObject.transform.SetParent(parent.transform);
            wheelObject.transform.localPosition = localpos;
            w.vehicle = parent;
            w.tangent = Vector3.zero;
            w.binormal = Vector3.zero;
            w.normal = Vector3.zero;
            w.heightSample = Vector3.zero;
            w.contactPoint = Vector3.zero;
            w.contactVelocity = Vector3.zero;
            w.impulse = Vector3.zero;
            w.origin = localpos;
            w.moment = moment;
            w.radius = radius;
            w.radps = 0.0f;
            w.drag = 0.0f;
            w.torqueFract = 0.0f;
            w.brakeForce = 0.0f;
            w.handbrakeForce = 0.0f;
            w.compression = 0.0f;
            w.travel = 0.0f;
            w.springMass = parent.GetRigidbody().mass / Mathf.Max(parent.wheelCount, 1);
            w.springStiffness = 0.0f;
            w.springDamping = 0.0f;
            w.maxExtension = 0.0f;
            w.gripCoeffSX = ModSettings.GripCoeffS;
            w.gripCoeffSZ = ModSettings.GripCoeffS;
            w.gripCoeffKX = ModSettings.GripCoeffK;
            w.gripCoeffKZ = ModSettings.GripCoeffK;
            w.slip = 0.0f;
            w.longitudinalSlip = 0.0f;
            w.lateralSlipAngle = 0.0f;
            w.relativeSlipVelocity = 0.0f;
            w.brakeStopPending = false;
            w.onGround = false;
            w.powered = isPowered;
            w.steerable = isSteerable;
            w.inverted = isInvertedSteer;
            w.front = localpos.z > 0.0f;
            w.right = localpos.x > 0.0f;

            w.vehicle.RegisterWheel(w);

            return w;
        }

        public void AdjustWheel(float torqueFract = 0.0f, float brakeForce = 0.0f, float handbrakeForce = 0.0f, float drag = 0.0f)
        {
            this.torqueFract = torqueFract;
            this.brakeForce = brakeForce;
            this.handbrakeForce = handbrakeForce;
            this.drag = drag;
        }

        public void ApplyDrag()
        {
            this.radps *= 1.0f - this.drag;
        }

        public void AddVelocity(float radps)
        {
            this.radps += radps;
        }

        public void SetVelocity(float radps)
        {
            this.radps = radps;
        }

        public void SetBrakeStopPending(bool pending)
        {
            this.brakeStopPending = pending;
        }

        public void OnDestroy()
        {
            this.vehicle.DeRegisterWheel(this);
        }

        // Calculate the road tbn and height at the wheel position.
        public void CalcRoadState()
        {
            Vector3 pos = this.gameObject.transform.position;
            Vector3 xdisp = pos;
            Vector3 zdisp = pos;

            xdisp.x += 0.1f;
            zdisp.z += 0.1f;
            pos.y = MapUtils.CalculateHeight(pos, 0.0f, out this.groundType);
            xdisp.y = MapUtils.CalculateHeight(xdisp, 0.0f, out var _);
            zdisp.y = MapUtils.CalculateHeight(zdisp, 0.0f, out var _);

            this.heightSample = pos;
            this.normal = Vector3.Normalize(Vector3.Cross(zdisp - pos, xdisp - pos));
            this.binormal = Vector3.Normalize(Vector3.Cross(this.gameObject.transform.TransformDirection(Vector3.forward), this.normal));
            this.tangent = Vector3.Normalize(Vector3.Cross(this.normal, this.binormal));
        }

        // Adjust current wheel speed with previous tick sim and calculate new suspension position and state.
        public void CalcWheelState(Vector3 upVec)
        {
            // calculate fist pass normal impulses. Update wheel suspension position.
            this.onGround = false;
            this.impulse = Vector3.zero;
            this.slip = 1.0f;
            this.longitudinalSlip = 0.0f;
            this.lateralSlipAngle = 0.0f;
            this.relativeSlipVelocity = 0.0f;
            float normDotUp = Vector3.Dot(this.normal, upVec);
            if (normDotUp > VALID_INCLINE)
            {
                Vector3 originWheelBottom = vehicle.GetRigidbody().transform.TransformPoint(this.origin + Vector3.down * this.radius);
                // Positive travel is compression above the configured rest origin;
                // negative travel is extension below it.
                float rawTravel = Vector3.Dot(this.heightSample - originWheelBottom, this.normal) / normDotUp;
                float maxCompression = Mathf.Max(this.maxExtension * BUMP_STOP_TRAVEL_MULT, BUMP_STOP_MIN_TRAVEL);
                float travel = Mathf.Clamp(rawTravel, -this.maxExtension, maxCompression);
                float springVel = Mathf.Clamp((travel - this.travel) / Time.fixedDeltaTime,
                    -MAX_SPRING_VEL, MAX_SPRING_VEL);
                // Exact fixed-step response for a critically damped spring returning
                // to zero compression. Parameters are calculated per wheel at init.
                float omega = this.springDamping / (2.0f * Mathf.Max(this.springMass, DriveCommon.FLOAT_ERROR));
                float decay = Mathf.Exp(-omega * Time.fixedDeltaTime);
                float targetVel = decay * ((1.0f - omega * Time.fixedDeltaTime) * springVel
                    - omega * omega * Time.fixedDeltaTime * travel);
                float deltaVel = targetVel - springVel;

                this.gameObject.transform.localPosition = new Vector3(this.origin.x, this.origin.y + travel, this.origin.z);
                this.travel = travel;
                this.compression = Mathf.Max(travel, 0.0f);

                // Static preload impulse for this wheel's share of vehicle weight; also the
                // reference for the maximum suspension force cap below.
                float staticImpulse = this.springMass * ModSettings.Gravity * Time.fixedDeltaTime;
                // Clamp the normal impulse to [0, MAX_IMPULSE_MULT * static] so a sharply compressed
                // wheel (curb step) cannot launch the vehicle.
                float normalImpulse = Mathf.Clamp((-deltaVel) * this.springMass + staticImpulse,
                    0.0f, MAX_IMPULSE_MULT * staticImpulse);
                if (rawTravel >= -this.maxExtension - 0.01f && normalImpulse > DriveCommon.FLOAT_ERROR)
                {
                    this.onGround = true;
                    this.impulse.y = normalImpulse;
                    this.contactPoint = this.gameObject.transform.TransformPoint(new Vector3(0.0f, -this.radius, 0.0f));
                    this.contactVelocity = vehicle.GetRigidbody().GetPointVelocity(this.contactPoint);
                    float longSpeed = Vector3.Dot(this.contactVelocity, this.tangent);
                    float lateralSpeed = Vector3.Dot(this.contactVelocity, this.binormal);
                    float slipVelocityLongitudinal = this.radps * this.radius - longSpeed;
                    this.relativeSlipVelocity = Mathf.Sqrt(
                        slipVelocityLongitudinal * slipVelocityLongitudinal
                        + lateralSpeed * lateralSpeed);
                    float speedReference = Mathf.Max(Mathf.Abs(longSpeed), SLIP_SPEED_REFERENCE_MIN);

                    this.longitudinalSlip = slipVelocityLongitudinal / speedReference;
                    this.lateralSlipAngle = Mathf.Atan2(lateralSpeed, speedReference);
                    float relax = Mathf.Clamp01(Mathf.Max(Mathf.Abs(longSpeed), RELAXATION_MIN_SPEED) * Time.fixedDeltaTime / RELAXATION_LENGTH);
                    this.lateralSlipAngleFiltered += (this.lateralSlipAngle - this.lateralSlipAngleFiltered) * relax;

                    // Combined slip is retained for effects/debugging, while TCS
                    // and ABS use longitudinalSlip directly.
                    this.slip = Mathf.Clamp01(Mathf.Sqrt(
                        this.longitudinalSlip * this.longitudinalSlip
                        + Mathf.Tan(this.lateralSlipAngle) * Mathf.Tan(this.lateralSlipAngle)));
                }
            }
            else
            {
                this.compression = 0.0f;
                this.travel = 0.0f;
                this.gameObject.transform.localPosition = this.origin;
            }

            if (!this.onGround) this.lateralSlipAngleFiltered = 0.0f;
        }

        // staticX/staticZ are the peak (static) grip coefficients, slideX/slideZ the sliding
        // (kinetic) grip coefficients. The tire solver derives per-axis slide ratios from them.
        public void SetFriction(float staticX, float staticZ, float slideX, float slideZ)
        {
            this.gripCoeffSX = staticX;
            this.gripCoeffSZ = staticZ;
            this.gripCoeffKX = slideX;
            this.gripCoeffKZ = slideZ;
        }

        public void ConfigureSuspension(float mass, float stiffness, float damping)
        {
            this.springMass = Mathf.Max(mass, DriveCommon.FLOAT_ERROR);
            this.springStiffness = Mathf.Max(stiffness, 0.0f);
            this.springDamping = Mathf.Max(damping, 0.0f);
            this.maxExtension = this.springStiffness > DriveCommon.FLOAT_ERROR
                ? this.springMass * ModSettings.Gravity / this.springStiffness : 0.0f;
        }

        public void AddImpulses(float impulseX = 0.0f, float impulseY = 0.0f, float impulseZ = 0.0f, bool applyWheelReaction = true)
        {
            this.impulse.x += impulseX;
            this.impulse.y = Mathf.Max(this.impulse.y + impulseY, 0.0f);
            this.impulse.z += impulseZ;
            if (applyWheelReaction)
            {
                // Apply the equal-and-opposite angular reaction immediately so the
                // wheel and chassis use the same contact solve step. 
                this.radps -= impulseZ * this.radius / Mathf.Max(this.moment, DriveCommon.FLOAT_ERROR);
            }
        }
    }
}
