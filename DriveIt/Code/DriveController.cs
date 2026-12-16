using DriveIt.Settings;
using DriveIt.UI;
using DriveIt.Utils;
using DriveIt.Vehicles;
using UnifiedUI.Helpers;
using UnityEngine;
using static DriveIt.Vehicles.VehicleGeneric;

namespace DriveIt
{
    public class DriveController : MonoBehaviour
    {
        private const float DEFAULT_CAM_DISTANCE = 1.5f;

        public static DriveController instance { get; private set; }

        /// <summary>
        /// Everything needed to (re)create a driven vehicle and its optional trailer.
        /// </summary>
        private class SpawnParams
        {
            public VehicleInfo info;
            public Vehicle.Flags flags;
            public int variation;
            public Color color;

            public VehicleInfo infoAlt;
            public Vehicle.Flags flagsAlt;
            public int variationAlt;
            public Color colorAlt;

            public SpawnParams Clone() => (SpawnParams)MemberwiseClone();
        }

        private DriveColliders m_collidersManager = new DriveColliders();
        private RoadColliders m_roadColliders = new RoadColliders();
        private SpawnParams m_pending = new SpawnParams();   // what the next StartDriving(position, rotation) will spawn
        private SpawnParams m_lastSpawn = null;              // what was most recently spawned, kept across StopDriving
        private VehicleGeneric m_vehicle;
        private VehicleGeneric m_vehicleAlt;

        public bool OnEsc()
        {
            if (enabled)
            {
                StopDriving();
                return true;
            }
            return false;
        }

        public void UpdateColors(Color color, Color colorAlt)
        {
            UpdateColor(color);
            UpdateColorAlt(colorAlt);
        }

        public void UpdateColor(Color color)
        {
            m_pending.color = color;
        }

        public void UpdateColorAlt(Color color)
        {
            m_pending.colorAlt = color;
        }

        public void UpdateVehicleInfos(VehicleInfo info, VehicleInfo infoAlt)
        {
            UpdateVehicleInfo(info);
            UpdateVehicleInfoAlt(infoAlt);
        }

        public void UpdateVehicleInfo(VehicleInfo info)
        {
            m_pending.info = info;
            m_pending.flags = 0;
            m_pending.variation = 0;
        }

        public void UpdateVehicleInfoAlt(VehicleInfo info)
        {
            m_pending.infoAlt = info;
            m_pending.flagsAlt = 0;
            m_pending.variationAlt = 0;
        }

        public bool IsVehicleInfoSet()
        {
            return m_pending.info != null;
        }

        public bool IsVehicleInfoAltSet()
        {
            return m_pending.infoAlt != null;
        }

        /// <summary>
        /// True if a vehicle has been spawned at least once this session.
        /// </summary>
        public bool HasLastSpawn()
        {
            return m_lastSpawn != null && m_lastSpawn.info != null;
        }

        /// <summary>
        /// Makes the last spawned vehicles (with their colors, flags and variations) the pending spawn,
        /// so the next StartDriving(position, rotation) recreates them.
        /// </summary>
        public bool LoadLastSpawn()
        {
            if (!HasLastSpawn())
            {
                return false;
            }
            m_pending = m_lastSpawn.Clone();
            return true;
        }

        /// <summary>
        /// While driving, replaces the current vehicle in place with the last spawned vehicles.
        /// </summary>
        public bool Respawn()
        {
            if (!enabled || !HasLastSpawn())
            {
                return false;
            }
            StartDriving(Vector3.zero, Quaternion.identity, m_lastSpawn);
            return true;
        }

        public void StartDriving(Vector3 position, Quaternion rotation) => StartDriving(position, rotation, m_pending);

        public void StartDriving(Vector3 position, Quaternion rotation,
            VehicleInfo vehicleInfo, Vehicle.Flags flags, int variation,
            VehicleInfo vehicleInfoAlt, Vehicle.Flags flagsAlt, int variationAlt, Color vehicleColor)
            => StartDriving(position, rotation, vehicleInfo, flags, variation, vehicleInfoAlt, flagsAlt, variationAlt, vehicleColor, vehicleColor);

        public void StartDriving(Vector3 position, Quaternion rotation,
            VehicleInfo vehicleInfo, Vehicle.Flags flags, int variation,
            VehicleInfo vehicleInfoAlt, Vehicle.Flags flagsAlt, int variationAlt,
            Color vehicleColor, Color vehicleColorAlt)
        {
            StartDriving(position, rotation, new SpawnParams
            {
                info = vehicleInfo,
                flags = flags,
                variation = variation,
                color = vehicleColor,
                infoAlt = vehicleInfoAlt,
                flagsAlt = flagsAlt,
                variationAlt = variationAlt,
                colorAlt = vehicleColorAlt,
            });
        }

        private void StartDriving(Vector3 position, Quaternion rotation, SpawnParams spawn)
        {
            if (spawn == null || spawn.info == null)
            {
                return;
            }

            SpawnParams p = spawn.Clone();

            Vector3 spawnPosition = position;
            Quaternion spawnRotation = rotation;
            bool alreadyCreated = false;

            if (m_vehicle)
            {
                spawnPosition = m_vehicle.transform.position;
                spawnRotation = m_vehicle.transform.rotation;
                alreadyCreated = true;
            }

            // Validate before touching any state: an invalid position (NaN/out of bounds) or a
            // prefab with broken mesh bounds would spawn a vehicle that immediately explodes
            // out of the world or corrupts the physics solver.
            if (!DriveCommon.IsFinite(spawnPosition) || !DriveCommon.IsInsideWorld(spawnPosition)
                || !DriveCommon.IsValidPrefab(p.info)
                || (p.infoAlt && !DriveCommon.IsValidPrefab(p.infoAlt)))
            {
                Debug.LogError("[DriveIt] Spawn refused: invalid spawn position or vehicle prefab bounds.");
                return;
            }

            enabled = true;
            DestroyVehicles();

            m_vehicle = InstanceVehicle(p.info, true);
            m_vehicle.Initialize(spawnPosition, spawnRotation, p.info, p.flags, p.variation, p.color);

            if (p.infoAlt)
            {
                m_vehicleAlt = InstanceVehicle(p.infoAlt, false);
                m_vehicleAlt.Initialize(spawnPosition + spawnRotation * (m_vehicle.backLink - m_vehicleAlt.frontLink), spawnRotation, p.infoAlt, p.flagsAlt, p.variationAlt, p.colorAlt);

                ConfigurableJoint joint = m_vehicle.ConfigureJoint();
                joint.connectedBody = m_vehicleAlt.GetRigidbody();
            }

            m_lastSpawn = p;
            m_pending = p.Clone();

            // First drive start bakes the whole map into the road mesh cache; later
            // drive starts only re-validate/re-bake changed segments (the cache
            // survives StopDriving).
            m_roadColliders.OnDrivingStarted();

            if (!alreadyCreated)
            {
                DriveCam.instance.EnableCam(m_vehicle.GetRigidbody(), m_vehicle.GetBoxCollider().size.z * DEFAULT_CAM_DISTANCE);
                DriveButton.instance.SetDisable();
            }
            else
            {
                DriveCam.instance.RetargetCam(m_vehicle.GetRigidbody(), m_vehicle.GetBoxCollider().size.z * DEFAULT_CAM_DISTANCE);
            }
        }

        public void StopDriving()
        {
            StartCoroutine(m_collidersManager.DisableColliders());
            StartCoroutine(m_roadColliders.DisableColliders());
            DriveCam.instance?.DisableCam();
            DriveButton.instance?.SetEnable();
            DestroyVehicles();
            m_pending = new SpawnParams(); // m_lastSpawn is intentionally kept for respawning.
            enabled = false;
        }

        private void DestroyVehicles()
        {
            if (m_vehicle)
            {
                m_vehicle.Deinitialize();
                m_vehicle.Destroy();
                GameObject.Destroy(m_vehicle.gameObject);
                m_vehicle = null;
            }
            if (m_vehicleAlt)
            {
                m_vehicleAlt.Deinitialize();
                m_vehicleAlt.Destroy();
                GameObject.Destroy(m_vehicleAlt.gameObject);
                m_vehicleAlt = null;
            }
        }

        private void Awake()
        {
            if (instance)
            {
                Destroy(this);
                return;
            }
            instance = this;

            StartCoroutine(m_collidersManager.InitializeColliders());
            StartCoroutine(m_roadColliders.InitializeColliders());

            // Best-effort: bake the road mesh cache during map load so the one-time cost
            // lands on the loading screen instead of the first drive start. This component
            // is created from the mod's OnLevelLoaded hook, i.e. once the level has loaded;
            // TryPreBakeOnMapLoad no-ops (deferring the bake to the first drive start) if
            // the net data is not ready yet, so this is safe regardless of load ordering.
            m_roadColliders.TryPreBakeOnMapLoad();

            enabled = false;
        }

        private void FixedUpdate()
        {
            if (m_vehicle)
            {
                m_collidersManager.UpdateColliders(m_vehicle.GetRigidbody().transform);
                m_collidersManager.UpdateGroundCollider(m_vehicle.GetBoxCollider(), m_vehicleAlt?.GetBoxCollider());
                m_roadColliders.Update(m_vehicle.GetRigidbody().transform.position);
            }
        }

        private void OnDestroy()
        {
            StopDriving();
            m_collidersManager.DestroyColliders();
            m_roadColliders.DestroyColliders();
        }
    }
}
