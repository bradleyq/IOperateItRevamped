using AlgernonCommons;
using ColossalFramework;
using ColossalFramework.Math;
using DriveIt.Settings;
using DriveIt.Utils;
using DriveIt.Vehicles;
using System.Collections.Generic;
using UnityEngine;

namespace DriveIt
{
    public class DriveEffects : MonoBehaviour
    {
        private const int MAX_CONCURRENT_SOUNDS = 24;
        private const float MAX_VISUAL_COMPRESSION = 0.25f;
        private const float VALUE_SMOOTHING = 0.85f;
        private const float ENGINE_PITCH = 125.0f;
        private const float ENGINE_VAA_PITCH = 20.0f;
        private const float LIGHT_HEADLIGHT_INTENSITY = 3.0f;
        private const float LIGHT_HEADLIGHT_RANGE = 125.0f;
        private const float LIGHT_HEADLIGHT_ANGLE = 60.0f;
        private const float LIGHT_TAILLIGHT_INTENSITY = 1.0f;
        private const float LIGHT_TAILLIGHT_IDLE_INTENSITY = 0.5f;
        private const float LIGHT_TAILLIGHT_RANGE = 15.0f;
        private const float LIGHT_TEXTURE_INTENSITY = 5.0f;
        private const float LIGHT_TEXTURE_IDLE_INTENSITY = 0.5f;
        private const float MAX_ROTOR_SPEED = 10.0f;
        private const float UI_SIZE = 1.0f / 4.0f;
        private const float UI_OFFSET = 1.0f / 12.0f;
        private const float UI_FILL = 1.0f;
        private const int TIRE_TRAIL_POOL = 64;
        private const float TIRE_TRAIL_END_DELAY = 0.1f;
        // Contact-patch relative speed thresholds, in m/s.
        private const float TIRE_SQUEAL_SLIP_SPEED = 2.0f;
        private const float TIRE_SQUEAL_FULL_SPEED = 6.0f;
        private const float TIRE_MARK_SLIP_SPEED = 4.0f;
        // Contact-patch slip speed (m/s) at which smoke starts and reaches full density.
        private const float SLIP_SPEED_START = 6.0f;
        private const float SLIP_SPEED_FULL = 15.0f;
        // Below this combined intensity a wheel emits nothing.
        private const float MIN_INTENSITY = 0.02f;
        // Lift of the spawn point off the road surface (m), so particles do not start inside the road mesh.
        private const float CONTACT_LIFT = 0.05f;
        // Fraction of the contact patch's ground velocity the smoke inherits.
        private const float VELOCITY_CARRY = 0.5f;
        // Smoke is thrown along the slip direction: backwards under wheelspin, forwards under lockup.
        private const float SLIP_THROW = 0.0f;
        private const float MAX_THROW = 1.0f;
        // Wheel radius (m) that gets a 1.0 size scale, and the scale range for small and large wheels.
        private const float MIN_SIZE_SCALE = 0.1f;
        private const float MAX_SIZE_SCALE = 5.0f;

        private static readonly Color UI_BG_COLOR = new Color(1.0f, 1.0f, 1.0f, 0.5f);
        private static readonly Color UI_FG_COLOR = new Color(1.0f, 1.0f, 1.0f, 0.5f);
        private static readonly Color SMOKE_COLOR = new Color(0.8f, 0.8f, 0.85f, 0.85f);

        private struct NetInfoBackup
        {
            public NetInfoBackup(NetInfo.Node[] nodes, NetInfo.Segment[] segments)
            {
                this.nodes = nodes;
                this.segments = segments;
            }

            public NetInfo.Node[] nodes;
            public NetInfo.Segment[] segments;
        }

        private class WheelExtraValues
        {
            public float trailStopTime = 0.0f;
            public float smoothSlip = 0.0f;
            public float smoothOptimSlip = 0.0f;
        }

        private VehicleGeneric m_vehicleInstance;
        private Color m_vehicleColor;
        private VehicleInfo m_vehicleInfo;
        private GameObject m_visualObject;
        private GameObject m_headlightObject;
        private GameObject m_taillightObject;
        private Light m_headlight;
        private Light m_taillight;
        private Vector4 m_lightState;
        private bool m_isExtrasEnabled = false;
        private bool m_isLightEnabled = false;
        private bool m_isDusty = false;
        private bool m_vehicleColorSet = false;
        private bool m_isTireVehicle = false;
        private bool m_isHeadlightVehicle = false;
        private bool m_isTaillightVehicle = false;
        private bool m_isVelocityAsAccelSound = false;
        private bool m_isIdleSilent = false;
        private bool m_isRotorVehicle = false;
        private float m_spCompression;
        private float m_spMaxExtension;
        private Vector3 m_spTangent;
        private Vector3 m_spBinormal;
        private Vector3 m_spNormal;

        private List<TrailRenderer> m_usedTireTrails = new List<TrailRenderer>();
        private List<WheelExtraValues> m_extraValues = new List<WheelExtraValues>();
        private List<LightEffect> m_lightEffects = new List<LightEffect>();
        private List<EngineSoundEffect> m_engineSoundEffects = new List<EngineSoundEffect>();
        private List<EffectInfo> m_regularEffects = new List<EffectInfo>();
        private List<EffectInfo> m_dustEffects = new List<EffectInfo>();
        private List<EffectInfo> m_specialEffects = new List<EffectInfo>();
        private Dictionary<VehicleInfo.MeshInfo, MeshRenderer> m_subMeshMap = new Dictionary<VehicleInfo.MeshInfo, MeshRenderer>();
        private SmokeEffect m_smokeEffect = null;
        private Dictionary<EffectInfo, List<MultiEffectWindow>> m_multiEffectWindows = new Dictionary<EffectInfo, List<MultiEffectWindow>>();

        private static GUIStyle s_speedoStyle;
        private static GUIStyle s_gearStyle;
        private static GUIStyle s_unitStyle;
        private static Material s_backupUndergroundMaterial = null;
        private static Material s_uiMaterial = null;
        private static Material s_renderMaterial = null;
        private static Material s_basicRenderMaterial = null;
        private static AudioGroup s_audioGroup = null;
        private static Queue<TrailRenderer> s_tireTrailPool = new Queue<TrailRenderer>();
        private static Dictionary<string, string> s_customUndergroundMappings = new Dictionary<string, string>();
        private static Dictionary<NetInfo, NetInfoBackup> s_backupPrefabData = new Dictionary<NetInfo, NetInfoBackup>();
        private static DriveEffects s_primaryEffect = null;
        public bool IsPrimary() { return this == s_primaryEffect; }
        public static void SetPrimary(DriveEffects effects) { s_primaryEffect = effects; }

        public void UpdateVehicleInfo(VehicleInfo info, Color color, bool setColor = false)
        {
            m_vehicleInfo = info;
            m_vehicleColorSet = setColor;
            if (setColor)
            {
                m_vehicleColor = color;
            }
        }

        public void Initialize(VehicleGeneric vehicle)
        {
            m_vehicleInstance = vehicle;
        }

        public void StartEffects()
        {
            this.enabled = true;
            m_vehicleColor.a = 0; // Make sure blinking is not set.
            m_lightState = Vector4.zero;
            m_isExtrasEnabled = false;
            m_isLightEnabled = false;
            m_isDusty = false;
            m_isTireVehicle = m_vehicleInstance is VehicleCar || m_vehicleInstance is VehicleBike;
            m_isHeadlightVehicle = (m_vehicleInstance is VehicleCar || m_vehicleInstance is VehicleBike || m_vehicleInstance is VehicleTrain) && !m_vehicleInstance.IsTrailer();
            m_isTaillightVehicle = m_vehicleInstance is VehicleCar || m_vehicleInstance is VehicleBike;
            m_isVelocityAsAccelSound = m_vehicleInstance is VehicleHeli;
            m_isIdleSilent = m_vehicleInstance is VehicleTrain || m_vehicleInstance is VehicleHeli || m_vehicleInstance is VehiclePlane;
            m_isRotorVehicle = m_vehicleInstance is VehiclePlane || m_vehicleInstance is VehicleHeli;
            m_spCompression = 0.0f;
            m_spMaxExtension = 0.0f;
            m_spTangent = Vector3.forward;
            m_spBinormal = Vector3.right;
            m_spNormal = Vector3.up;

            if (m_vehicleInfo.m_generatedInfo.m_tyres != null)
            {
                m_vehicleInfo.m_material.SetVectorArray(Singleton<VehicleManager>.instance.ID_TyreLocation, m_vehicleInfo.m_generatedInfo.m_tyres);
            }
            else
            {
                m_vehicleInfo.m_material.SetVectorArray(Singleton<VehicleManager>.instance.ID_TyreLocation, VehicleInfo.s_EmptyTyreArray);
            }

            Mesh vehicleMesh = m_vehicleInfo.m_mesh;

            Vector3 fullBounds = vehicleMesh.bounds.size;
            m_headlight.transform.localPosition = new Vector3(0.0f, fullBounds.y * 0.5f, fullBounds.z * 0.5f + DriveCommon.FLOAT_ERROR);
            m_taillight.transform.localPosition = new Vector3(0.0f, fullBounds.y * 0.5f, -fullBounds.z * 0.5f - DriveCommon.FLOAT_ERROR);

            m_visualObject.GetComponent<MeshFilter>().sharedMesh = vehicleMesh;
            m_visualObject.GetComponent<MeshRenderer>().sharedMaterial = m_vehicleInfo.m_material;
            m_visualObject.SetActive(true);

            foreach (VehicleInfo.MeshInfo subMesh in m_vehicleInfo.m_subMeshes)
            {
                if (subMesh.m_subInfo != null && 
                    subMesh.m_parkedFlagsRequired == 0)
                {
                    VehicleInfoBase subInfo = subMesh.m_subInfo;
                    GameObject subMeshObject = new GameObject(subInfo.name);
                    subMeshObject.transform.SetParent(m_visualObject.transform, false);

                    if (subInfo.m_generatedInfo.m_tyres != null)
                    {
                        subInfo.m_material.SetVectorArray(Singleton<VehicleManager>.instance.ID_TyreLocation, subInfo.m_generatedInfo.m_tyres);
                    }
                    else
                    {
                        subInfo.m_material.SetVectorArray(Singleton<VehicleManager>.instance.ID_TyreLocation, VehicleInfo.s_EmptyTyreArray);
                    }

                    MeshFilter meshFilter = subMeshObject.AddComponent<MeshFilter>();
                    meshFilter.sharedMesh = subInfo.m_mesh;

                    MeshRenderer meshRenderer = subMeshObject.AddComponent<MeshRenderer>();
                    meshRenderer.sharedMaterial = subInfo.m_material;
                    meshRenderer.enabled = true;

                    subMeshObject.SetActive(true);

                    m_subMeshMap.Add(subMesh, meshRenderer);
                }
                else if (subMesh.m_subInfo == null)
                {
                    m_subMeshMap.Add(subMesh, m_visualObject.GetComponent<MeshRenderer>());
                }
            }

            for (int i = 0; i < m_vehicleInstance.wheels.Count; i++)
            {
                m_usedTireTrails.Add(null);
                m_extraValues.Add(new WheelExtraValues());
            }

            if (IsPrimary())
            {
                OverridePrefabs();
                s_audioGroup.Reset();
                foreach (TrailRenderer trail in s_tireTrailPool)
                {
                    trail.enabled = true;
                }
            }

            AddEffects();
        }

        public void StopEffects()
        {
            RemoveEffects();

            foreach (TrailRenderer trail in m_usedTireTrails)
            {
                if (trail)
                {
                    s_tireTrailPool.Enqueue(trail);
                }
            }

            if (IsPrimary())
            {
                RestorePrefabs();
                s_audioGroup.Reset();
                foreach (TrailRenderer trail in s_tireTrailPool)
                {
                    trail.enabled = false;
                }
            }

            m_usedTireTrails.Clear();
            m_extraValues.Clear();

            foreach (MeshRenderer subMesh in m_subMeshMap.Values)
            {
                if (subMesh.gameObject != m_visualObject)
                {
                    Destroy(subMesh.gameObject);
                }
            }
            m_subMeshMap.Clear();
            m_visualObject.SetActive(false);
            this.enabled = false;
            m_vehicleColorSet = false;
            m_vehicleColor = default;
            m_vehicleInfo = null;
            m_lightState = Vector4.zero;
            m_isExtrasEnabled = false;
            m_isLightEnabled = false;
            m_isDusty = false;
            m_spCompression = 0.0f;
            m_spMaxExtension = 0.0f;
            m_spTangent = Vector3.forward;
            m_spBinormal = Vector3.right;
            m_spNormal = Vector3.up;
        }

        private void Awake()
        {
            m_visualObject = new GameObject("DriveEffects");
            m_visualObject.transform.SetParent(gameObject.transform, false);
            m_visualObject.AddComponent<MeshFilter>();
            m_visualObject.AddComponent<MeshRenderer>();
            m_visualObject.GetComponent<MeshRenderer>().enabled = true;

            m_headlightObject = new GameObject();
            m_headlight = m_headlightObject.AddComponent<Light>();
            m_headlight.type = LightType.Spot;
            m_headlight.intensity = LIGHT_HEADLIGHT_INTENSITY;
            m_headlight.range = LIGHT_HEADLIGHT_RANGE;
            m_headlight.spotAngle = LIGHT_HEADLIGHT_ANGLE;
            m_headlight.transform.SetParent(m_visualObject.transform, false);
            m_headlight.color = Color.white;
            m_headlight.enabled = false;

            m_taillightObject = new GameObject();
            m_taillight = m_taillightObject.AddComponent<Light>();
            m_taillight.type = LightType.Point;
            m_taillight.intensity = LIGHT_TAILLIGHT_IDLE_INTENSITY;
            m_taillight.range = LIGHT_TAILLIGHT_RANGE;
            m_taillight.transform.SetParent(m_visualObject.transform, false);
            m_taillight.color = Color.red;
            m_taillight.enabled = false;

            m_visualObject.SetActive(false);
            enabled = false;

            if (s_primaryEffect == null)
            {
                // Some tunnel names are atypical and need to be manually mapped.
                s_customUndergroundMappings["HighwayRamp Tunnel"] = "HighwayRampElevated";
                s_customUndergroundMappings["Metro Track"] = "Metro Track Elevated 01";
                s_customUndergroundMappings["Metro Station Track"] = "Metro Station Track Elevated 01";
                s_customUndergroundMappings["Large Oneway Road Tunnel"] = "Large Oneway Elevated";
                s_customUndergroundMappings["Metro Station Below Ground Bypass"] = "Metro Station Track Elevated Bypass";
                s_customUndergroundMappings["Metro Station Below Ground Dual Island"] = "Metro Station Track Elevated Dual Island";
                s_customUndergroundMappings["Metro Station Below Ground Island"] = "Metro Station Track Elevated Island Platform";

                RenderManager rm = Singleton<RenderManager>.instance;
                s_backupUndergroundMaterial = rm.m_groupLayerMaterials[MapUtils.LAYER_UNDERGROUND];
                s_renderMaterial = rm.m_groupLayerMaterials[MapUtils.LAYER_ROAD];

                Shader diffuseShader = Shader.Find("Hidden/Internal-Colored");
                s_basicRenderMaterial = new Material(diffuseShader);
                s_basicRenderMaterial.hideFlags = HideFlags.HideAndDontSave;
                s_basicRenderMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                s_basicRenderMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                s_basicRenderMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                s_basicRenderMaterial.SetInt("_ZWrite", 0);

                Shader flatShader = Shader.Find("Hidden/Internal-Colored");
                s_uiMaterial = new Material(flatShader);
                s_uiMaterial.hideFlags = HideFlags.HideAndDontSave;
                s_uiMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
                s_uiMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                s_uiMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
                s_uiMaterial.SetInt("_ZWrite", 0);

                s_speedoStyle = new GUIStyle();
                s_speedoStyle.fontSize = (int)(Screen.height * UI_SIZE * 0.3f);
                s_speedoStyle.normal.textColor = Color.white;
                s_speedoStyle.alignment = TextAnchor.LowerCenter;
                s_speedoStyle.fontStyle = FontStyle.Italic;
                s_speedoStyle.padding.right = s_speedoStyle.fontSize / 8;

                s_gearStyle = new GUIStyle();
                s_gearStyle.fontSize = (int)(Screen.height * UI_SIZE * 0.2f);
                s_gearStyle.normal.textColor = Color.white;
                s_gearStyle.alignment = TextAnchor.MiddleCenter;
                s_gearStyle.fontStyle = FontStyle.Italic;
                s_gearStyle.padding.right = s_gearStyle.fontSize / 8;

                s_unitStyle = new GUIStyle();
                s_unitStyle.fontSize = (int)(Screen.height * UI_SIZE * 0.1f);
                s_unitStyle.normal.textColor = Color.white;
                s_unitStyle.alignment = TextAnchor.LowerRight;
                s_unitStyle.fontStyle = FontStyle.Italic;
                s_unitStyle.padding.right = s_unitStyle.fontSize / 8;

                s_audioGroup = new AudioGroup(MAX_CONCURRENT_SOUNDS, new SavedFloat(global::Settings.effectAudioVolume, global::Settings.gameSettingsFile, DefaultSettings.effectAudioVolume, true));

                GameObject tireTrailRefObject = new GameObject();
                TrailRenderer tireTrailRef = tireTrailRefObject.AddComponent<TrailRenderer>();
                tireTrailRef.sharedMaterial = s_basicRenderMaterial;
                tireTrailRef.widthMultiplier = 1.0f;
                tireTrailRef.startColor = new Color(0.0f, 0.0f, 0.0f, 0.4f);
                tireTrailRef.endColor = new Color(0.0f, 0.0f, 0.0f, 0.0f);
                tireTrailRef.alignment = LineAlignment.Local;
                tireTrailRef.time = Mathf.Infinity;
                tireTrailRef.enabled = false;

                for (int i = 0; i < TIRE_TRAIL_POOL; i++)
                {
                    s_tireTrailPool.Enqueue(GameObject.Instantiate(tireTrailRefObject).GetComponent<TrailRenderer>());
                }

                s_primaryEffect = this;
            }
        }

        private void Update()
        {
            HandleInputOnUpdate();
            PlayEffects();

            MaterialPropertyBlock materialBlock = Singleton<VehicleManager>.instance.m_materialBlock;
            materialBlock.Clear();
            Vector4 tyrePosition = default;
            tyrePosition.x = m_vehicleInstance.steer / 180.0f * Mathf.PI;
            tyrePosition.y = m_vehicleInstance.odometer;
            tyrePosition.z = 0f;
            tyrePosition.w = 0f;
            materialBlock.SetVector(Singleton<VehicleManager>.instance.ID_TyrePosition, tyrePosition);

            m_lightState.x = m_isLightEnabled ? LIGHT_TEXTURE_INTENSITY : 0.0f;
            m_lightState.y = m_vehicleInstance.brake > 0.0f ? LIGHT_TEXTURE_INTENSITY : (m_isLightEnabled ? LIGHT_TEXTURE_IDLE_INTENSITY : 0.0f);
            m_lightState.z = 0.0f;
            if (m_isRotorVehicle)
            {
                m_lightState.w = m_vehicleInstance.tachometer * MAX_ROTOR_SPEED;
            }
            else
            {
                m_lightState.w = 0.0f;
            }
            materialBlock.SetVector(Singleton<VehicleManager>.instance.ID_LightState, m_lightState);
            if (m_vehicleColorSet)
            {
                materialBlock.SetColor(Singleton<VehicleManager>.instance.ID_Color, m_vehicleColor);
            }

            m_headlight.enabled = m_isLightEnabled && m_isHeadlightVehicle;

            float tailIntensity = m_isLightEnabled ? LIGHT_TEXTURE_IDLE_INTENSITY : 0.0f;
            tailIntensity = m_vehicleInstance.brake > 0.0f ? LIGHT_TAILLIGHT_INTENSITY : tailIntensity;
            if (tailIntensity > 0.0f)
            {
                m_taillight.intensity = tailIntensity;
                m_taillight.enabled = m_isTaillightVehicle;
            }
            else
            {
                m_taillight.enabled = false;
            }

            materialBlock.SetMatrix(Singleton<VehicleManager>.instance.ID_TyreMatrix, 
                Matrix4x4.TRS(Mathf.Clamp(m_spCompression + m_vehicleInstance.springOffset, m_vehicleInstance.springOffset - m_spMaxExtension, MAX_VISUAL_COMPRESSION) * Vector3.up,
                              Quaternion.LookRotation(m_spTangent, m_spNormal), 
                              Vector3.one));

            m_visualObject.GetComponent<MeshRenderer>().SetPropertyBlock(materialBlock);

            foreach(MeshRenderer subMesh in m_subMeshMap.Values)
            {
                if (subMesh.enabled && subMesh.gameObject != m_visualObject)
                {
                    subMesh.GetComponent<MeshRenderer>().SetPropertyBlock(materialBlock);
                }
            }
        }

        private void FixedUpdate()
        {
            UpdateWheelEffects();
            UpdateMesh();
        }

        private void LateUpdate()
        {
            if (IsPrimary())
            {
                s_audioGroup.UpdatePlayers(Singleton<AudioManager>.instance.CurrentListenerInfo, Singleton<AudioManager>.instance.MasterVolume);
            }
        }

        private void OnDestroy()
        {
        }

        private void OnGUI()
        {
            if (IsPrimary() && Event.current.type == EventType.Repaint)
            {
                float sizePx = UI_SIZE * Screen.height;
                float offsetPx = UI_OFFSET * Screen.height;
                float fillPx = sizePx * UI_FILL;
                float borderPx = (sizePx - fillPx) / 2;

                float x = Screen.width - (sizePx + offsetPx);
                float y = Screen.height - (sizePx + offsetPx);


                Rect area = new Rect(x + borderPx, y + borderPx, fillPx, fillPx);
                Rect bgarea = new Rect(x, y, sizePx, sizePx);

                // Background
                GUI.color = UI_BG_COLOR;
                GUI.DrawTexture(bgarea, DriveCommon.s_driveTextureGaugeCluster);
                GUI.color = UI_FG_COLOR;

                // text
                GUI.Label(area, DriveCommon.SPEEDUNIT_STRINGS[ModSettings.SpeedUnit], s_unitStyle);
                GUI.Label(area, m_vehicleInstance.gear, s_gearStyle);
                GUI.Label(area, Mathf.RoundToInt(m_vehicleInstance.speed * DriveCommon.SPEEDUNIT_RATIOS[ModSettings.SpeedUnit]).ToString(), s_speedoStyle);

                // Draw tach arc
                DriveCommon.DrawRingSegment(new Vector2(x + sizePx * 0.5f, y + sizePx * 0.5f),
                    fillPx * 0.5f, fillPx * 0.5f * 0.9f,
                    Mathf.PI * 5.0f / 4.0f, -Mathf.PI / 4.0f,
                    m_vehicleInstance.tachometer,
                    UI_FG_COLOR, s_uiMaterial);
            }
        }

        private void UpdateWheelEffects()
        {
            int dustyCount = 0;
            float maxExtensionSum = 0.0f;
            Vector3 frontSum = Vector3.zero;
            Vector3 rearSum = Vector3.zero;
            Vector3 rightSum = Vector3.zero;
            Vector3 leftSum = Vector3.zero;
            
            for (int i = 0; i < m_vehicleInstance.wheelCount; i++)
            {
                Wheel w = m_vehicleInstance.wheels[i];
                WheelExtraValues we = m_extraValues[i];
                maxExtensionSum += w.wheelMaxExtension;

                if (m_isTireVehicle)
                {
                    TrailRenderer trail = m_usedTireTrails[i];
                    bool trailFound = trail;

                    if (w.isOnGround && w.wheelGroundType == MapUtils.COLLISION_TYPE.ROAD
                        && w.wheelHighSlip > 0.0f
                        && w.wheelRelativeSlipVelocity >= TIRE_MARK_SLIP_SPEED)
                    {
                        we.trailStopTime = Time.time + TIRE_TRAIL_END_DELAY;
                    }

                    if (w.isOnGround && w.wheelGroundType == MapUtils.COLLISION_TYPE.GROUND)
                    {
                        dustyCount += 1;
                    }

                    if (we.trailStopTime > Time.time)
                    {
                        if (!trailFound)
                        {
                            trail = s_tireTrailPool.Dequeue();
                            trail.widthMultiplier = w.wheelRadius * 0.75f;
                            m_usedTireTrails[i] = trail;
                        }

                        trail.gameObject.transform.position = w.wheelContactPoint + 0.01f * w.wheelGroundNormal;
                        trail.gameObject.transform.rotation = Quaternion.LookRotation(-w.wheelGroundNormal);

                        if (!trailFound)
                        {
                            trail.Clear();
                        }
                    }
                    else if (trailFound)
                    {
                        s_tireTrailPool.Enqueue(trail);
                        m_usedTireTrails[i] = null;
                    }
                }

                Vector3 localPos = w.transform.localPosition;
                localPos.y -= w.wheelOrigin.y;
                if (w.isFront)
                {
                    frontSum += localPos;
                }
                else
                {
                    rearSum += localPos;
                }
                if (w.isRight)
                {
                    rightSum += localPos;
                }
                else
                {
                    leftSum += localPos;
                }

                we.smoothSlip = VALUE_SMOOTHING * we.smoothSlip + (1.0f - VALUE_SMOOTHING) * w.wheelSlip;
                we.smoothOptimSlip = VALUE_SMOOTHING * we.smoothOptimSlip + (1.0f - VALUE_SMOOTHING) * w.wheelOptimSlip;
            }

            m_spBinormal = Vector3.right;
            m_spTangent = Vector3.forward;
            m_spCompression = ((frontSum + rearSum) / m_vehicleInstance.wheelCount).y;
            m_spMaxExtension = maxExtensionSum / m_vehicleInstance.wheelCount;

            if (!m_vehicleInstance.inlineWheels)
            {
                m_spBinormal = Vector3.Normalize(rightSum / m_vehicleInstance.rightCount - leftSum / m_vehicleInstance.leftCount);
            }
            if (!m_vehicleInstance.parallelWheels)
            {
                Vector3 frontAvg = frontSum / m_vehicleInstance.frontCount;
                Vector3 rearAvg = rearSum / m_vehicleInstance.rearCount;
                float wblength = Mathf.Abs(frontAvg.z - rearAvg.z);
                m_spTangent = Vector3.Normalize(frontAvg - rearAvg);
                m_spCompression = frontAvg.y * Mathf.Abs(rearAvg.z) / wblength + rearAvg.y * Mathf.Abs(frontAvg.z) / wblength;
            }


            m_spNormal = Vector3.Normalize(Vector3.Cross(m_spTangent, m_spBinormal));

            m_isDusty = dustyCount >= m_vehicleInstance.wheelCount / 2;
        }

        private void UpdateMesh()
        {
            foreach(VehicleInfo.MeshInfo subInfo in m_subMeshMap.Keys)
            {
                MeshRenderer subMesh = m_subMeshMap[subInfo];
                subMesh.enabled = ((subInfo.m_vehicleFlagsRequired | subInfo.m_vehicleFlagsForbidden) & m_vehicleInstance.vehicleFlags) == subInfo.m_vehicleFlagsRequired && (subInfo.m_variationMask & m_vehicleInstance.variationMaskInv) == 0;
            }
        }

        private static void OverridePrefabs()
        {
            if(s_backupPrefabData.Count != 0)
            {
                Logging.Error("OverridePrefabs() called with prefab backups already populated!");
                return;
            }

            // override the underground material for all vehicles.
            for (uint prefabIndex = 0; prefabIndex < PrefabCollection<VehicleInfo>.PrefabCount(); prefabIndex++)
            {
                VehicleInfo prefabVehicleInfo = PrefabCollection<VehicleInfo>.GetPrefab(prefabIndex);
                if (prefabVehicleInfo == null) continue;
                prefabVehicleInfo.m_undergroundMaterial = prefabVehicleInfo.m_material;
                prefabVehicleInfo.m_undergroundLodMaterial = prefabVehicleInfo.m_lodMaterialCombined;
                foreach (VehicleInfo.MeshInfo submesh in prefabVehicleInfo.m_subMeshes)
                {
                    if (submesh.m_subInfo)
                    {
                        VehicleInfoSub subVehicleInfo = (VehicleInfoSub)submesh.m_subInfo;
                        subVehicleInfo.m_undergroundMaterial = subVehicleInfo.m_material;
                        subVehicleInfo.m_undergroundLodMaterial = subVehicleInfo.m_lodMaterialCombined;
                    }
                }
            }

            // override the underground material for all pedestrians.
            Singleton<CitizenManager>.instance.m_properties.m_undergroundShader = Shader.Find("Custom/Citizens/Citizen/Default");
            for (uint prefabIndex = 0; prefabIndex < PrefabCollection<CitizenInfo>.PrefabCount(); prefabIndex++)
            {
                CitizenInfo prefabCitizenInfo = PrefabCollection<CitizenInfo>.GetPrefab(prefabIndex);
                if (prefabCitizenInfo == null) continue;
                prefabCitizenInfo.m_undergroundLodMaterial = prefabCitizenInfo.m_lodMaterialCombined;
                prefabCitizenInfo.m_instancePool?.m_buffer?.Clear();
                prefabCitizenInfo.m_instancePool?.m_freeInstances?.Clear();
            }

            int prefabCount = PrefabCollection<NetInfo>.PrefabCount();

            // only modify prefabs with MetroTunnels item layer or underground render layer.
            for (uint prefabIndex = 0; prefabIndex < prefabCount; prefabIndex++)
            {
                NetInfo prefabNetInfo = PrefabCollection<NetInfo>.GetPrefab(prefabIndex);
                if (prefabNetInfo == null) continue;
                NetInfo prefabReplaceInfo = prefabNetInfo;
                bool bHasUndergroundLayer = false;
                bool bHasUndergroundVisibleNode = false;
                bool bOnlyUndergroundXray = true;
                bool bReplaceFound = false;

                for (int index = 0; index < prefabReplaceInfo.m_segments.Length; index++)
                {
                    bool bUndergroundLayer = prefabReplaceInfo.m_segments[index].m_layer == MapUtils.LAYER_UNDERGROUND;
                    bool bXray = prefabReplaceInfo.m_segments[index].m_material?.shader?.name == "Custom/Net/Metro";
                    bHasUndergroundLayer |= bUndergroundLayer;
                    bOnlyUndergroundXray &= bUndergroundLayer && bXray;
                }

                for (int index = 0; index < prefabReplaceInfo.m_nodes.Length; index++)
                {
                    bool bUndergroundLayer = prefabReplaceInfo.m_nodes[index].m_layer == MapUtils.LAYER_UNDERGROUND;
                    bool bXray = prefabReplaceInfo.m_nodes[index].m_material?.shader?.name == "Custom/Net/Metro";
                    bHasUndergroundLayer |= bUndergroundLayer;
                    bOnlyUndergroundXray &= bUndergroundLayer && bXray;
                    bHasUndergroundVisibleNode |= 
                        (!EnumExtensions.IsFlagSet(NetNode.Flags.Underground, prefabReplaceInfo.m_nodes[index].m_flagsForbidden) || 
                        EnumExtensions.IsFlagSet(NetNode.Flags.Underground, prefabReplaceInfo.m_nodes[index].m_flagsRequired)) 
                        && !prefabReplaceInfo.m_nodes[index].m_emptyTransparent
                        && !bXray;
                }

                if (bOnlyUndergroundXray && prefabNetInfo.m_class.m_layer == ItemClass.Layer.MetroTunnels)
                {
                    string replaceName = "";

                    // get underground to elvated mapping.
                    if (!s_customUndergroundMappings.TryGetValue(prefabNetInfo.name, out replaceName))
                    {
                        replaceName = prefabNetInfo.name.Replace(" Tunnel", " Elevated");
                    }

                    // find the elevated counterpart prefab to be used as a reference.
                    for (uint otherPrefabIndex = 0; otherPrefabIndex < prefabCount; otherPrefabIndex++)
                    {
                        NetInfo tmpInfo = PrefabCollection<NetInfo>.GetPrefab(otherPrefabIndex);
                        if (tmpInfo != null && tmpInfo.m_class?.m_layer == ItemClass.Layer.Default && tmpInfo.name == replaceName)
                        {
                            prefabReplaceInfo = tmpInfo;
                            bReplaceFound = true;
                            break;
                        }
                    }
                }

                if (bHasUndergroundLayer)
                {
                    s_backupPrefabData[prefabNetInfo] = new NetInfoBackup(prefabNetInfo.m_nodes, prefabNetInfo.m_segments);

                    {
                        NetInfo.Segment[] segments = new NetInfo.Segment[prefabReplaceInfo.m_segments.Length];
                        for (int index = 0; index < prefabReplaceInfo.m_segments.Length; index++)
                        {
                            NetInfo.Segment newSegment = CopySegment(prefabReplaceInfo.m_segments[index]);
                            if (newSegment.m_layer == MapUtils.LAYER_UNDERGROUND)
                            {
                                // disable segment underground xray component from rendering.
                                if (newSegment.m_material?.shader?.name == "Custom/Net/Metro")
                                {
                                    newSegment.m_forwardForbidden = NetSegment.Flags.All;
                                    newSegment.m_forwardRequired = NetSegment.Flags.None;
                                    newSegment.m_backwardForbidden = NetSegment.Flags.All;
                                    newSegment.m_backwardRequired = NetSegment.Flags.None;
                                }
                            }
                            // apply underground layer if the segment is being replaced from an overground component.
                            else if (bReplaceFound)
                            {
                                newSegment.m_layer = MapUtils.LAYER_UNDERGROUND;
                            }
                            segments[index] = newSegment;
                        }
                        prefabNetInfo.m_segments = segments;
                    }

                    {
                        NetInfo.Node[] nodes = new NetInfo.Node[prefabReplaceInfo.m_nodes.Length];
                        for (int index = 0; index < prefabReplaceInfo.m_nodes.Length; index++)
                        {
                            NetInfo.Node newNode = CopyNode(prefabReplaceInfo.m_nodes[index]);
                            if (newNode.m_layer == MapUtils.LAYER_UNDERGROUND)
                            {
                                // disable node underground xray component from rendering.
                                if (newNode.m_material?.shader?.name == "Custom/Net/Metro")
                                {
                                    newNode.m_flagsForbidden = NetNode.Flags.All;
                                    newNode.m_flagsRequired = NetNode.Flags.None;
                                }
                            }
                            // apply underground layer if the node is being replaced from an overground component.
                            else if (bReplaceFound)
                            {
                                newNode.m_layer = MapUtils.LAYER_UNDERGROUND;
                            }
                            else if (!bHasUndergroundVisibleNode)
                            {
                                newNode.m_flagsForbidden = newNode.m_flagsForbidden & ~NetNode.Flags.Underground;
                            }
                            nodes[index] = newNode;
                        }
                        prefabNetInfo.m_nodes = nodes;
                    }
                }
            }

            // replace the distant LOD material for underground and update LOD render groups.
            RenderManager rm = Singleton<RenderManager>.instance;
            rm.m_groupLayerMaterials[MapUtils.LAYER_UNDERGROUND] = s_renderMaterial;
            rm.UpdateGroups(MapUtils.LAYER_UNDERGROUND);
        }

        private static void RestorePrefabs()
        {
            // delete all underground vehicle materials. Cities will auto generate new ones.
            for (uint iter = 0; iter < PrefabCollection<VehicleInfo>.PrefabCount(); iter++)
            {
                VehicleInfo prefabVehicleInfo = PrefabCollection<VehicleInfo>.GetPrefab(iter);
                if (prefabVehicleInfo == null) continue;
                prefabVehicleInfo.m_undergroundMaterial = null;
                prefabVehicleInfo.m_undergroundLodMaterial = null;
                foreach (VehicleInfo.MeshInfo submesh in prefabVehicleInfo.m_subMeshes)
                {
                    if (submesh.m_subInfo)
                    {
                        VehicleInfoSub subVehicleInfo = (VehicleInfoSub)submesh.m_subInfo;
                        subVehicleInfo.m_undergroundMaterial = null;
                        subVehicleInfo.m_undergroundLodMaterial = null;
                    }
                }
            }

            // restore the underground material for all pedestrians. Cities will auto generate new ones.
            Singleton<CitizenManager>.instance.m_properties.m_undergroundShader = Shader.Find("Custom/Citizens/Citizen/Underground");
            for (uint prefabIndex = 0; prefabIndex < PrefabCollection<CitizenInfo>.PrefabCount(); prefabIndex++)
            {
                CitizenInfo prefabCitizenInfo = PrefabCollection<CitizenInfo>.GetPrefab(prefabIndex);
                if (prefabCitizenInfo == null) continue;
                prefabCitizenInfo.m_undergroundLodMaterial = null;
                prefabCitizenInfo.m_instancePool?.m_buffer?.Clear();
                prefabCitizenInfo.m_instancePool?.m_freeInstances?.Clear();
            }

            // restore road prefab segment and node data to before driving.
            int prefabCount = PrefabCollection<NetInfo>.PrefabCount();
            for (uint prefabIndex = 0; prefabIndex < prefabCount; prefabIndex++)
            {
                NetInfo prefabNetInfo = PrefabCollection<NetInfo>.GetPrefab(prefabIndex);
                if (prefabNetInfo == null) continue;

                if (s_backupPrefabData.ContainsKey(prefabNetInfo))
                {
                    if (s_backupPrefabData.TryGetValue(prefabNetInfo, out NetInfoBackup backupData))
                    {
                        prefabNetInfo.m_segments = backupData.segments;
                        prefabNetInfo.m_nodes = backupData.nodes;

                        s_backupPrefabData.Remove(prefabNetInfo);
                    }
                }
            }

            s_backupPrefabData.Clear();

            // restore the distant LOD material for underground and update LOD render groups.
            RenderManager rm = Singleton<RenderManager>.instance;
            rm.m_groupLayerMaterials[MapUtils.LAYER_UNDERGROUND] = s_backupUndergroundMaterial;
            rm.UpdateGroups(MapUtils.LAYER_UNDERGROUND);
        }

        private static NetInfo.Node CopyNode(NetInfo.Node node)
        {
            NetInfo.Node retval = new NetInfo.Node();
            retval.m_mesh = node.m_mesh;
            retval.m_lodMesh = node.m_lodMesh;
            retval.m_material = node.m_material;
            retval.m_lodMaterial = node.m_lodMaterial;
            retval.m_flagsRequired = node.m_flagsRequired;
            retval.m_flagsRequired2 = node.m_flagsRequired2;
            retval.m_flagsForbidden = node.m_flagsForbidden;
            retval.m_flagsForbidden2 = node.m_flagsForbidden2;
            retval.m_connectGroup = node.m_connectGroup;
            retval.m_directConnect = node.m_directConnect;
            retval.m_emptyTransparent = node.m_emptyTransparent;
            retval.m_tagsRequired = node.m_tagsRequired;
            retval.m_nodeTagsRequired = node.m_nodeTagsRequired;
            retval.m_tagsForbidden = node.m_tagsForbidden;
            retval.m_nodeTagsForbidden = node.m_nodeTagsForbidden;
            retval.m_forbidAnyTags = node.m_forbidAnyTags;
            retval.m_minSameTags = node.m_minSameTags;
            retval.m_maxSameTags = node.m_maxSameTags;
            retval.m_minOtherTags = node.m_minOtherTags;
            retval.m_maxOtherTags = node.m_maxOtherTags;
            retval.m_nodeMesh = node.m_nodeMesh;
            retval.m_nodeMaterial = node.m_nodeMaterial;
            retval.m_combinedLod = node.m_combinedLod;
            retval.m_lodRenderDistance = node.m_lodRenderDistance;
            retval.m_requireSurfaceMaps = node.m_requireSurfaceMaps;
            retval.m_requireWindSpeed = node.m_requireWindSpeed;
            retval.m_preserveUVs = node.m_preserveUVs;
            retval.m_generateTangents = node.m_generateTangents;
            retval.m_layer = node.m_layer;

            return retval;
        }

        private static NetInfo.Segment CopySegment(NetInfo.Segment segment)
        {
            NetInfo.Segment retval = new NetInfo.Segment();
            retval.m_mesh = segment.m_mesh;
            retval.m_lodMesh = segment.m_lodMesh;
            retval.m_material = segment.m_material;
            retval.m_lodMaterial = segment.m_lodMaterial;
            retval.m_forwardRequired = segment.m_forwardRequired;
            retval.m_forwardForbidden = segment.m_forwardForbidden;
            retval.m_backwardRequired = segment.m_backwardRequired;
            retval.m_backwardForbidden = segment.m_backwardForbidden;
            retval.m_emptyTransparent = segment.m_emptyTransparent;
            retval.m_disableBendNodes = segment.m_disableBendNodes;
            retval.m_segmentMesh = segment.m_segmentMesh;
            retval.m_segmentMaterial = segment.m_segmentMaterial;
            retval.m_combinedLod = segment.m_combinedLod;
            retval.m_lodRenderDistance = segment.m_lodRenderDistance;
            retval.m_requireSurfaceMaps = segment.m_requireSurfaceMaps;
            retval.m_requireHeightMap = segment.m_requireHeightMap;
            retval.m_requireWindSpeed = segment.m_requireWindSpeed;
            retval.m_preserveUVs = segment.m_preserveUVs;
            retval.m_generateTangents = segment.m_generateTangents;
            retval.m_layer = segment.m_layer;

            return retval;
        }

        // there are problems with replacing LodValue. It needs to be registered with NodeManager and/or RenderManager or there will be null reference errors.
        //private static NetInfo.LodValue CopyLodValue(NetInfo.LodValue value)
        //{
        //    NetInfo.LodValue retval = new NetInfo.LodValue();
        //    retval.m_key = value.m_key;
        //    retval.m_material = value.m_material;
        //    retval.m_lodMin = value.m_lodMin;
        //    retval.m_lodMax = value.m_lodMax;
        //    retval.m_surfaceTexA = value.m_surfaceTexA;
        //    retval.m_surfaceTexB = value.m_surfaceTexB;
        //    retval.m_surfaceMapping = value.m_surfaceMapping;
        //    retval.m_heightMap = value.m_heightMap;
        //    retval.m_heightMapping = value.m_heightMapping;

        //    return retval;
        //}

        private void HandleInputOnUpdate()
        {
            if (Input.GetKeyDown((KeyCode)Settings.ModSettings.KeyLightToggle.Key))
                m_isLightEnabled = !m_isLightEnabled;

            if (Input.GetKeyDown((KeyCode)Settings.ModSettings.KeyExtrasToggle.Key))
                m_isExtrasEnabled = !m_isExtrasEnabled;
        }

        // Timing window of a sub-effect of a MultiEffect that AddEffects() decomposed into the
        // flat effect lists. Otherwise, animation data is lost during decomposition.
        private class MultiEffectWindow
        {
            public float m_startTime;
            public float m_endTime;
            public float m_probability;
            public float m_duration;
            public bool m_useSimulationTime;
            public bool m_fixedRandom;

            public bool IsActive()
            {
                // Mirrors MultiEffect.RenderEffect: a zero duration leaves the cycle position at 0,
                // and the start/end window is still checked against it.
                float num = 0.0f;
                if (m_duration != 0.0f)
                {
                    float time = m_useSimulationTime ? Singleton<SimulationManager>.instance.m_simulationTimer : Time.time;
                    float f = time / m_duration;
                    num = (f - Mathf.Floor(f)) * m_duration;
                }
                if (num < m_startTime || num > m_endTime)
                {
                    return false;
                }
                if (m_probability < 1.0f)
                {
                    if (m_fixedRandom)
                    {
                        // Mirrors MultiEffect.RenderEffect, which seeds Randomizer(id.Index >> 1).
                        // DriveIt renders effects with an empty InstanceID, so index 0 is used.
                        if (new Randomizer(0).Int32(1000U) * (1.0 / 1000.0) > m_probability)
                        {
                            return false;
                        }
                    }
                    else if (UnityEngine.Random.value > m_probability)
                    {
                        return false;
                    }
                }
                return true;
            }
        }

        // An effect is active while ANY of its registered windows is active: a MultiEffect may
        // reference the same sub-effect several times with different windows (e.g. a double-flash
        // strobe authored as one light with two time windows), and the game renders it in each.
        private bool IsMultiEffectSubActive(EffectInfo effect)
        {
            List<MultiEffectWindow> windows;
            if (!m_multiEffectWindows.TryGetValue(effect, out windows))
            {
                return true;
            }
            for (int i = 0; i < windows.Count; i++)
            {
                if (windows[i].IsActive())
                {
                    return true;
                }
            }
            return false;
        }

        private void RegisterMultiEffectWindow(MultiEffect.SubEffect sub, MultiEffect parent)
        {
            List<MultiEffectWindow> windows;
            if (!m_multiEffectWindows.TryGetValue(sub.m_effect, out windows))
            {
                windows = new List<MultiEffectWindow>();
                m_multiEffectWindows[sub.m_effect] = windows;
            }
            windows.Add(new MultiEffectWindow
            {
                m_startTime = sub.m_startTime,
                m_endTime = sub.m_endTime,
                m_probability = sub.m_probability,
                m_duration = parent.m_duration,
                m_useSimulationTime = parent.m_useSimulationTime,
                m_fixedRandom = parent.m_fixedRandom
            });
        }

        private void AddEffects()
        {
            m_multiEffectWindows.Clear();
            if (m_vehicleInfo.m_effects != null)
            {
                foreach (var effect in m_vehicleInfo.m_effects)
                {
                    {
                        if (effect.m_effect != null)
                        {
                            if (effect.m_vehicleFlagsRequired.IsFlagSet(Vehicle.Flags.Emergency1 | Vehicle.Flags.Emergency2))
                                m_specialEffects.Add(effect.m_effect);
                            else if (effect.m_vehicleFlagsRequired.IsFlagSet(Vehicle.Flags.OnGravel))
                            {
                                m_dustEffects.Add(effect.m_effect);
                            }
                            else if (effect.m_effect is EngineSoundEffect esEffect0)
                            {
                                m_engineSoundEffects.Add(esEffect0);
                            }
                            else if (effect.m_effect is LightEffect lightEffect0)
                            {
                                m_lightEffects.Add(lightEffect0);
                            }
                            else if (effect.m_effect is MultiEffect multiEffect)
                            {
                                foreach (var sub in multiEffect.m_effects)
                                {
                                    RegisterMultiEffectWindow(sub, multiEffect);
                                    // The same effect instance may appear in several sub-entries
                                    if (sub.m_effect is EngineSoundEffect esEffect1)
                                    {
                                        if (!m_engineSoundEffects.Contains(esEffect1))
                                        {
                                            m_engineSoundEffects.Add(esEffect1);
                                        }
                                    }
                                    else if (sub.m_effect is LightEffect lightEffect1)
                                    {
                                        if (!m_lightEffects.Contains(lightEffect1))
                                        {
                                            m_lightEffects.Add(lightEffect1);
                                        }
                                    }
                                    else if (!m_regularEffects.Contains(sub.m_effect))
                                    {
                                        m_regularEffects.Add(sub.m_effect);
                                    }
                                }
                            }
                            else
                            {
                                m_regularEffects.Add(effect.m_effect);
                            }
                        }
                    }
                }
            }

            m_smokeEffect = SmokeEffect.CreateSmokeEffect();
        }
        private void PlayEffects()
        {
            Vector3 velocity = m_vehicleInstance.velocity;
            Vector3 position = m_visualObject.transform.position;
            Quaternion rotation = m_visualObject.transform.rotation;
            float acceleration = m_vehicleInstance.acceleration.magnitude;
            Vector3 scale = Vector3.one;
            Matrix4x4 matrix = Matrix4x4.TRS(position, rotation, scale); //m_vehicleInfo.m_vehicleAI.CalculateBodyMatrix(Vehicle.Flags.Created | Vehicle.Flags.Spawned, ref position, ref rotation, ref scale, ref swayPosition);
            AudioManager.ListenerInfo listenerInfo = Singleton<AudioManager>.instance.CurrentListenerInfo;
            RenderGroup.MeshData effectMeshData = m_vehicleInfo.m_vehicleAI.GetEffectMeshData();
            EffectInfo.SpawnArea area = new EffectInfo.SpawnArea(matrix, m_vehicleInfo.m_lodMeshData);
            EffectInfo.SpawnArea area2 = new EffectInfo.SpawnArea(matrix, effectMeshData, m_vehicleInfo.m_generatedInfo.m_tyres, m_vehicleInfo.m_lightPositions);
            float dt = Singleton<SimulationManager>.instance.m_simulationTimeDelta;

            foreach (var regularEffect in m_regularEffects)
            {
                if (!IsMultiEffectSubActive(regularEffect))
                {
                    continue;
                }
                // Vanilla vehicles render effects with timeOffset -1f (Vehicle.Render), which skips the
                // m_intensityCurve evaluation; keep that so effects look exactly like vanilla traffic.
                regularEffect.RenderEffect(default, area2, velocity, acceleration, 1f, -1f, dt, Singleton<RenderManager>.instance.CurrentCameraInfo);
                regularEffect.PlayEffect(default, area, velocity, acceleration, 1f, listenerInfo, s_audioGroup);
            }
            if (!m_isIdleSilent || !m_vehicleInstance.IsNeutral() || m_vehicleInstance.speed > 1.0f)
            {
                foreach (var engineEffect in m_engineSoundEffects)
                {
                    if (!IsMultiEffectSubActive(engineEffect))
                    {
                        continue;
                    }
                    float vel = ENGINE_PITCH * m_vehicleInstance.tachometer;
                    float accel = 0.0f;
                    if (m_isVelocityAsAccelSound)
                    {
                        accel = ENGINE_VAA_PITCH * m_vehicleInstance.tachometer;
                    }

                    engineEffect.PlayEffect(default, 
                                            area, 
                                            vel * Vector3.up,
                                            accel, 
                                            2.0f * (0.75f + 0.125f * m_vehicleInstance.tachometer + 0.125f * Mathf.Max(m_vehicleInstance.throttle, Mathf.Clamp01(m_vehicleInstance.angularAcceleration))), 
                                            listenerInfo,
                                            s_audioGroup);
                }
            }
            for (int iter = 0; iter < m_vehicleInstance.wheels.Count; iter++)
            {
                Wheel w = m_vehicleInstance.wheels[iter];
                WheelExtraValues we = m_extraValues[iter];

                if (w.isOnGround && w.wheelGroundType == MapUtils.COLLISION_TYPE.ROAD && m_isTireVehicle)
                {
                    EffectInfo.SpawnArea tireArea = new EffectInfo.SpawnArea(w.transform.localToWorldMatrix, effectMeshData);
                    float loadFactor = Mathf.Clamp01(w.wheelNormalImpulse / (w.wheelStaticLoad * Time.fixedDeltaTime));
                    float speedFactor = Mathf.Clamp01((w.wheelRelativeSlipVelocity - TIRE_SQUEAL_SLIP_SPEED) / (TIRE_SQUEAL_FULL_SPEED - TIRE_SQUEAL_SLIP_SPEED) * loadFactor);
                    if (speedFactor >= MIN_INTENSITY)
                    {
                        DriveCommon.s_driveSoundTireSqueal.PlaySound(default, listenerInfo, s_audioGroup, w.wheelContactPoint, w.wheelContactVelocity, DriveCommon.SND_RANGE, 1.5f * Mathf.Clamp01(we.smoothOptimSlip) * speedFactor, 0.8f + 0.4f * we.smoothSlip);
                    }
                    
                    // Slip past the optimum grows the smoke up to the heavy-slip point, slip speed filters out
                    // crawling-speed slip so a parked car turning its wheels does not smoke.
                    float slipRange = Mathf.Max(w.wheelHighLongitudinalSlip - w.wheelOptimalLongitudinalSlip, DriveCommon.FLOAT_ERROR);
                    float slipFactor = Mathf.Clamp01((w.wheelSlip - w.wheelOptimalLongitudinalSlip) / slipRange);
                    speedFactor = Mathf.Clamp01((w.wheelRelativeSlipVelocity - SLIP_SPEED_START) / (SLIP_SPEED_FULL - SLIP_SPEED_START) * loadFactor);
                    speedFactor = slipFactor * speedFactor;

                    Vector3 normal = w.wheelGroundNormal;
                    Vector3 tangent = w.wheelGroundTangent;
                    if (speedFactor >= MIN_INTENSITY && normal.sqrMagnitude > 0.5f && tangent.sqrMagnitude > 0.5f)
                    {
                        Vector3 contactVelocity = w.wheelContactVelocity;
                        float longitudinalSlip = w.wheelRadps * w.wheelRadius - Vector3.Dot(contactVelocity, tangent);
                        Vector3 smokeVelocity = contactVelocity * VELOCITY_CARRY
                            - tangent * Mathf.Clamp(longitudinalSlip * SLIP_THROW, -MAX_THROW, MAX_THROW);

                        // Plume points along the ground normal (matrix local +Z).
                        Matrix4x4 matrixW = Matrix4x4.TRS(
                            w.wheelContactPoint + normal * CONTACT_LIFT,
                            Quaternion.LookRotation(normal, tangent),
                            Vector3.one);
                        float sizeScale = Mathf.Clamp(w.wheelRadius, MIN_SIZE_SCALE, MAX_SIZE_SCALE);
                        Color smokeColor = SMOKE_COLOR;
                        smokeColor.a = speedFactor;
                        m_smokeEffect.EmitSmoke(matrixW, smokeVelocity, speedFactor, sizeScale, dt, Singleton<RenderManager>.instance.CurrentCameraInfo, smokeColor);
                    }

                }
                if (w.isOnGround && w.wheelGroundType == MapUtils.COLLISION_TYPE.ROAD && Mathf.Abs(w.wheelRadps) > 10.0f)
                {
                    EffectInfo.SpawnArea tireArea = new EffectInfo.SpawnArea(w.transform.localToWorldMatrix, effectMeshData);
                    float wheelSpeed = Mathf.Abs(w.wheelRadps) * w.wheelRadius;
                    DriveCommon.s_driveSoundTirePavement.PlaySound(default, listenerInfo, s_audioGroup, w.wheelContactPoint, w.wheelContactVelocity, DriveCommon.SND_RANGE, 1.5f * Mathf.Clamp01(wheelSpeed * 0.005f) * (1.0f - w.wheelSlip), 1.0f + wheelSpeed * 0.002f);
                }
                if (w.isOnGround && w.wheelGroundType == MapUtils.COLLISION_TYPE.GROUND && Mathf.Abs(w.wheelRadps) > 0.0f)
                {
                    EffectInfo.SpawnArea tireArea = new EffectInfo.SpawnArea(w.transform.localToWorldMatrix, effectMeshData);
                    float wheelSpeed = Mathf.Abs(w.wheelRadps) * w.wheelRadius;
                    DriveCommon.s_driveSoundTireGravel.PlaySound(default, listenerInfo, s_audioGroup, w.wheelContactPoint, w.wheelContactVelocity, DriveCommon.SND_RANGE, 1.5f * (0.6f * w.wheelSlip + 0.4f * Mathf.Clamp01(wheelSpeed * 0.1f)), 0.75f + wheelSpeed * 0.002f);
                }
            }

            if (m_isLightEnabled)
            {
                foreach (var light in m_lightEffects)
                {
                    if (!IsMultiEffectSubActive(light))
                    {
                        continue;
                    }
                    // Vanilla vehicles render lights with timeOffset -1f (Vehicle.Render), which skips the
                    // m_intensityCurve evaluation in LightEffect.RenderEffect. Feeding an animated timeOffset
                    // here would multiply the blink pattern by that curve and change the strobe rhythm, so
                    // lights stay unanimated exactly like the game's own traffic.
                    light.RenderEffect(default, area2, velocity, acceleration, 1f, -1f, dt, Singleton<RenderManager>.instance.CurrentCameraInfo);
                }
            }

            if (m_isExtrasEnabled)
            {
                foreach (var specialEffect in m_specialEffects)
                {
                    specialEffect.RenderEffect(default, area2, velocity, acceleration, 1f, -1f, dt, Singleton<RenderManager>.instance.CurrentCameraInfo);
                    specialEffect.PlayEffect(default, area, velocity, acceleration, 1f, listenerInfo, s_audioGroup);
                }
            }
            if (m_isDusty)
            {
                foreach (var dustEffect in m_dustEffects)
                {
                    dustEffect.RenderEffect(default, area2, velocity, acceleration, 1f, -1f, dt, Singleton<RenderManager>.instance.CurrentCameraInfo);
                }
            }
            m_vehicleInstance.ConfigureExtras(m_isExtrasEnabled);
        }

        private void RemoveEffects()
        {
            m_lightEffects.Clear();
            m_engineSoundEffects.Clear();
            m_regularEffects.Clear();
            m_dustEffects.Clear();
            m_specialEffects.Clear();
            m_multiEffectWindows.Clear();
            SmokeEffect.DestroySmokeEffect(m_smokeEffect);
        }
    }
}
