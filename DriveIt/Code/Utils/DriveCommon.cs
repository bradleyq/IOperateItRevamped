using AlgernonCommons;
using AlgernonCommons.UI;
using ColossalFramework;
using ColossalFramework.UI;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DriveIt.Utils
{
    internal static class DriveCommon
    {
        public const string MOD_NAME        = "DriveIt";
        public const string MOD_HARMONY_ID  = "bradleyq.DriveIt";

        #region Algernon Translation String Keys
        public const string TK_LANGUAGE                     = "LANGUAGE";
        public const string TK_LANGUAGE_CHOICE              = "LANGUAGE_CHOICE";
        public const string TK_LANGUAGE_GAME                = "LANGUAGE_GAME";
        public const string TK_NOTE_CLOSE                   = "NOTE_CLOSE";
        public const string TK_DONTSHOWAGAIN                = "NOTE_DONTSHOWAGAIN";
        public const string TK_NO                           = "NO";
        public const string TK_YES                          = "YES";
        public const string TK_PRESS_ANY_KEY                = "PRESS_ANY_KEY";
        public const string TK_CONFLICT_DETECTED            = "CONFLICT_DETECTED";
        public const string TK_UNABLE_TO_OPERATE            = "UNABLE_TO_OPERATE";
        public const string TK_CONFLICTING_MODS             = "CONFLICTING_MODS";
        public const string TK_HARMONY_ERROR                = "HARMONY_ERROR";
        public const string TK_HARMONY_PROBLEM_CAUSES       = "HARMONY_PROBLEM_CAUSES";
        public const string TK_HARMONY_NOT_INSTALLED        = "HARMONY_NOT_INSTALLED";
        public const string TK_HARMONY_MOD_ERROR            = "HARMONY_MOD_ERROR";
        public const string TK_HARMONY_MOD_CONFLICT         = "HARMONY_MOD_CONFLICT";
        public const string TK_DETAIL_LOGGING               = "DETAIL_LOGGING";
        #endregion

        #region DriveIt Translation String Keys
        public const string TK_WHATSNEW_L1                  = "WHATSNEW_L1";
        public const string TK_WHATSNEW_L2                  = "WHATSNEW_L2";
        public const string TK_MOD_DESCRIPTION              = "MOD_DESCRIPTION";
        public const string TK_SETTINGS_TAB_SETTINGS        = "SETTINGS_TAB_SETTINGS";
        public const string TK_SETTINGS_TAB_BIKE            = "SETTINGS_TAB_BIKE";
        public const string TK_SETTINGS_TAB_BOAT            = "SETTINGS_TAB_BOAT";
        public const string TK_SETTINGS_TAB_CAR             = "SETTINGS_TAB_CAR";
        public const string TK_SETTINGS_TAB_HELI            = "SETTINGS_TAB_HELI";
        public const string TK_SETTINGS_TAB_PLANE           = "SETTINGS_TAB_PLANE";
        public const string TK_SETTINGS_TAB_TRAILER         = "SETTINGS_TAB_TRAILER";
        public const string TK_SETTINGS_TAB_TRAIN           = "SETTINGS_TAB_TRAIN";
        public const string TK_SETTINGS_TAB_KEYS            = "SETTINGS_TAB_KEYS";
        public const string TK_SETTINGS_GROUP_GENERAL       = "SETTINGS_GROUP_GENERAL";
        public const string TK_SETTINGS_GROUP_VEHICLE       = "SETTINGS_GROUP_VEHICLE";
        public const string TK_SETTINGS_GROUP_BIKE          = "SETTINGS_GROUP_BIKE";
        public const string TK_SETTINGS_GROUP_BOAT          = "SETTINGS_GROUP_BOAT";
        public const string TK_SETTINGS_GROUP_CAR           = "SETTINGS_GROUP_CAR";
        public const string TK_SETTINGS_GROUP_HELI          = "SETTINGS_GROUP_HELI";
        public const string TK_SETTINGS_GROUP_PLANE         = "SETTINGS_GROUP_PLANE";
        public const string TK_SETTINGS_GROUP_TRAILER       = "SETTINGS_GROUP_TRAILER";
        public const string TK_SETTINGS_GROUP_TRAIN         = "SETTINGS_GROUP_TRAIN";
        public const string TK_SETTINGS_GROUP_CAMERA        = "SETTINGS_GROUP_CAMERA";
        public const string TK_SETTINGS_GROUP_GAME          = "SETTINGS_GROUP_GAME";
        public const string TK_SETTINGS_GROUP_KEYS          = "SETTINGS_GROUP_KEYS";
        public const string TK_SETTINGS_RESTOREDEFAULT      = "SETTINGS_RESTOREDEFAULT";
        public const string TK_SETTINGS_BUILDINGCOLLISION   = "SETTINGS_BUILDINGCOLLISION";
        public const string TK_SETTINGS_VEHICLECOLLISION    = "SETTINGS_VEHICLECOLLISION";
        public const string TK_SETTINGS_SPEEDUNIT           = "SETTINGS_SPEEDUNIT";
        public const string TK_SETTINGS_SPEEDUNIT_METRIC    = "SETTINGS_SPEEDUNIT_METRIC";
        public const string TK_SETTINGS_SPEEDUNIT_IMPERIAL  = "SETTINGS_SPEEDUNIT_IMPERIAL";
        public const string TK_SETTINGS_SPEEDUNIT_CITIES    = "SETTINGS_SPEEDUNIT_CITIES";
        public const string TK_SETTINGS_GRAVITY             = "SETTINGS_GRAVITY";
        public const string TK_SETTINGS_MAXVELOCITY         = "SETTINGS_MAXVELOCITY";
        public const string TK_SETTINGS_ENGINEPOWER         = "SETTINGS_ENGINEPOWER";
        public const string TK_SETTINGS_BRAKINGFORCE        = "SETTINGS_BRAKINGFORCE";
        public const string TK_SETTINGS_AUTOMATICTRANS      = "SETTINGS_AUTOMATICTRANS";
        public const string TK_SETTINGS_BRAKINGABS          = "SETTINGS_BRAKINGABS";
        public const string TK_SETTINGS_TRACTIONCTL         = "SETTINGS_TRACTIONCTL";
        public const string TK_SETTINGS_TRACTIONCTL_FULL    = "SETTINGS_TRACTIONCTL_FULL";
        public const string TK_SETTINGS_TRACTIONCTL_SPORT   = "SETTINGS_TRACTIONCTL_SPORT";
        public const string TK_SETTINGS_TRACTIONCTL_TRACK   = "SETTINGS_TRACTIONCTL_TRACK";
        public const string TK_SETTINGS_TRACTIONCTL_OFF     = "SETTINGS_TRACTIONCTL_OFF";
        public const string TK_SETTINGS_OFFSET_X            = "SETTINGS_OFFSET_X";
        public const string TK_SETTINGS_OFFSET_Y            = "SETTINGS_OFFSET_Y";
        public const string TK_SETTINGS_OFFSET_Z            = "SETTINGS_OFFSET_Z";
        public const string TK_SETTINGS_DOWNFORCE           = "SETTINGS_DOWNFORCE";
        public const string TK_SETTINGS_DRIVEBIAS           = "SETTINGS_DRIVEBIAS";
        public const string TK_SETTINGS_BRAKEBIAS           = "SETTINGS_BRAKEBIAS";
        public const string TK_SETTINGS_GRIPCOEFFS          = "SETTINGS_GRIPCOEFFS";
        public const string TK_SETTINGS_GRIPCOEFFK          = "SETTINGS_GRIPCOEFFK";
        public const string TK_SETTINGS_SPRINGDAMP          = "SETTINGS_SPRINGDAMP";
        public const string TK_SETTINGS_SPRINGOFFSET        = "SETTINGS_SPRINGOFFSET";
        public const string TK_SETTINGS_SPRINGSWAYBAR       = "SETTINGS_SPRINGSWAYBAR";
        public const string TK_SETTINGS_MASSCENTERHEIGHT    = "SETTINGS_MASSCENTERHEIGHT";
        public const string TK_SETTINGS_MASSCENTERBIAS      = "SETTINGS_MASSCENTERBIAS";
        public const string TK_SETTINGS_CAM_MOUSE_SENSE     = "SETTINGS_CAM_MOUSE_SENSE";
        public const string TK_SETTINGS_CAM_KEY_SENSE       = "SETTINGS_CAM_KEY_SENSE";
        public const string TK_SETTINGS_CAM_FIELD_OF_VIEW   = "SETTINGS_CAM_FIELD_OF_VIEW";
        public const string TK_SETTINGS_CAM_MAX_PITCH_DEG   = "SETTINGS_CAM_MAX_PITCH_DEG";
        public const string TK_SETTINGS_CAM_SMOOTHING       = "SETTINGS_CAM_SMOOTHING";
        public const string TK_SETTINGS_KEYUUITOGGLE        = "SETTINGS_KEYUUITOGGLE";
        public const string TK_SETTINGS_KEYLIGHTTOGGLE      = "SETTINGS_KEYLIGHTTOGGLE";
        public const string TK_SETTINGS_KEYEXTRASTOGGLE      = "SETTINGS_KEYEXTRASTOGGLE";
        public const string TK_SETTINGS_KEYMOVEFORWARD      = "SETTINGS_KEYMOVEFORWARD";
        public const string TK_SETTINGS_KEYMOVEBACKWARD     = "SETTINGS_KEYMOVEBACKWARD";
        public const string TK_SETTINGS_KEYMOVELEFT         = "SETTINGS_KEYMOVELEFT";
        public const string TK_SETTINGS_KEYMOVERIGHT        = "SETTINGS_KEYMOVERIGHT";
        public const string TK_SETTINGS_KEYPITCHUP          = "SETTINGS_KEYPITCHUP";
        public const string TK_SETTINGS_KEYPITCHDOWN        = "SETTINGS_KEYPITCHDOWN";
        public const string TK_SETTINGS_KEYHANDBRAKE        = "SETTINGS_KEYHANDBRAKE";
        public const string TK_SETTINGS_KEYRESETVEHICLE     = "SETTINGS_KEYRESETVEHICLE";
        public const string TK_SETTINGS_KEYGEARUP           = "SETTINGS_KEYGEARUP";
        public const string TK_SETTINGS_KEYGEARDOWN         = "SETTINGS_KEYGEARDOWN";
        public const string TK_SETTINGS_KEYCAMCURSORTOGGLE  = "SETTINGS_KEYCAMCURSORTOGGLE";
        public const string TK_SETTINGS_KEYCAMZOOMIN        = "SETTINGS_KEYCAMZOOMIN";
        public const string TK_SETTINGS_KEYCAMZOOMOUT       = "SETTINGS_KEYCAMZOOMOUT";
        public const string TK_SETTINGS_KEYCAMRESET         = "SETTINGS_KEYCAMRESET";
        public const string TK_SETTINGS_KEYROTATECAMUP      = "SETTINGS_KEYROTATECAMUP";
        public const string TK_SETTINGS_KEYROTATECAMDOWN    = "SETTINGS_KEYROTATECAMDOWN";
        public const string TK_SETTINGS_KEYROTATECAMLEFT    = "SETTINGS_KEYROTATECAMLEFT";
        public const string TK_SETTINGS_KEYROTATECAMRIGHT   = "SETTINGS_KEYROTATECAMRIGHT";
        public const string TK_MAINPANELBTN_TOOLTIP         = "MAINPANELBTN_TOOLTIP";
        public const string TK_DRIVEBTN_TOOLTIP             = "DRIVEBTN_TOOLTIP";
        public const string TK_SPAWNBTN_TEXT                = "SPAWNBTN_TEXT";
        public const string TK_RESPAWNBTN_TEXT              = "RESPAWNBTN_TEXT";
        public const string TK_TRAILERBOX_TEXT              = "TRAILERBOX_TEXT";
        public const string TK_ROAD_SELECT                  = "ROAD_SELECT";
        public const string TK_TERRAIN_SELECT               = "TERRAIN_SELECT";
        public const string TK_PREVIEWCOLORBTN_TOOLTIP      = "PREVIEWCOLORBTN_TOOLTIP";
        public const string TK_SPAWNBTN_TOOLTIP             = "SPAWNBTN_TOOLTIP";
        public const string TK_RESPAWNBTN_TOOLTIP           = "RESPAWNBTN_TOOLTIP";
        public const string TK_TRAILERBOX_TOOLTIP           = "TRAILERBOX_TOOLTIP";
        public const string TK_SORTBTN_PREFAB_TOOLTIP       = "SORTBTN_PREFAB_TOOLTIP";
        public const string TK_SORTBTN_ALPHA_TOOLTIP        = "SORTBTN_ALPHA_TOOLTIP";
        public const string TK_SORTBTN_AI_TOOLTIP           = "SORTBTN_AI_TOOLTIP";
        #endregion

        #region DriveIt Vehicle Specific Translation Strings
        public const string TK_SETTINGS_SPRINGOFFSET_BOAT   = "SETTINGS_SPRINGOFFSET_BOAT";
        public const string TK_SETTINGS_DOWNFORCE_PLANE     = "SETTINGS_DOWNFORCE_PLANE";
        public const string TK_SETTINGS_SPRINGOFFSET_PLANE  = "SETTINGS_SPRINGOFFSET_PLANE";

        #endregion

        #region Control Axis Settings
        public const string AXIS_THROTTLEBRAKE = "ZoomCamera";
        public const string AXIS_STEER = "Horizontal";
        public const string AXIS_PITCH = "Vertical";
        public const string AXIS_RH = "RotationHorizontalCamera";
        public const string AXIS_RV = "RotationVerticalCamera";
        public const string AXIS_MOUSEX = "Mouse X";
        public const string AXIS_MOUSEY = "Mouse Y";
        #endregion

        #region DriveIt General Constants
        public const float ROAD_WALL_HEIGHT = 0.5f;             // per tick height delta before the slope is considered a wall
        public const float ROAD_THICKNESS = 1.5f;               // height delta below road surface to be considered still part of the road
        public const float FLOAT_ERROR = 0.001f;                // a small float value
        public const float FLOAT_CENTER = 0.5f;                 // normalized center value 0.5
        public const float FLOAT_ZERO = 0.0f;                   // float zero
        public const float MS_TO_KMPH = 3.6f;                   // m/s to kmph
        public const float MS_TO_CSUS = 25.0f / 16.0f;          // m/s to uph
        public const float MS_TO_MPH =  2.23694f;               // m/s to mph
        public const float RPS_TO_RPM = 9.549f;                 // radians per second to rpm
        public const float KN_TO_N = 1000f;                     // KN to N
        public const float KW_TO_W = 1000f;                     // KW to W
        public const float LINKAGE_K = 5000000.0f;              // vehicle linkage spring tension
        public const float LINKAGE_D = 4000000.0f;              // vehicle linkage damping
        public const float LINKAGE_A = 10.0f;                   // vehicle angle limit
        public const float LOW_SPEED_PARK = 0.25f;              // standstill state: gear/auto-neutral logic, "stopped" detection (~0.56 mph)
        public const float LOW_SPEED_STOP = 0.6f;               // effectively stopped (~1.3 mph): standstill assist (velocity and yaw damping), lateral grip fully static, subclass braked lateral-velocity kill
        public const float LOW_SPEED_HOLD = 2.0f;               // low-speed handling range (~4.5 mph): brake static hold, ABS cutoff, slip-angle filter speed floor
        public const float LOW_SPEED_SLIP_FLOOR = 1.0f;         // minimum reference speed in the slip-ratio denominator (shared by Wheel and tire/TCS/ABS code)

        // Sanity bounds for driven vehicles. The playable area of Cities: Skylines is roughly
        // 24 km x 24 km centered on the origin, so anything beyond these limits is a runaway
        // vehicle (physics explosion) rather than a legitimate position.
        public const float VALID_POSITION_XZ = 30000f;
        public const float VALID_POSITION_CEILING = 5000f;
        public const float VALID_POSITION_FLOOR = -2000f;

        public enum TRACTIONCTL_LEVEL
        {
            FULL = 0,
            SPORT = 1,
            TRACK = 2,
            OFF = 3,
        }

        public enum SPEEDUNIT_SELECTION
        {
            METRIC = 0,
            IMPERIAL = 1,
            CITIES = 2,
        }

        public static readonly float[] SPEEDUNIT_RATIOS = { MS_TO_KMPH, MS_TO_MPH, MS_TO_CSUS };
        public static readonly string[] SPEEDUNIT_STRINGS = { "km/h", "MPH", "UPH" };
        #endregion

        public const string SETTINGS_PATH               = "DriveIt.xml";

        public const string TEX_BUTTON_ICON             = "Textures/DriveItIcon";
        public const string TEX_BUTTON_ICON_FULL_PATH   = "Resources/" + TEX_BUTTON_ICON + ".png";

        public const string TEX_BUTTON_BG               = "OptionBase";
        public const string TEX_BUTTON_BG_PRESSED       = "OptionBasePressed";
        public const string TEX_BUTTON_HOVER            = "OptionBaseHovered";
        public const string TEX_BUTTON_DISABLE          = "OptionBaseDisabled";

        public const string TEX_PALETTE_ICON = "Textures/PaletteIcon";
        public const string TEX_PALETTE_ICON_FULL_PATH = "Resources/" + TEX_PALETTE_ICON + ".png";

        // Placeholder sort icons (replace with real artwork later).
        public const string TEX_SORT_ICON_PREFAB = "Textures/SortIconPrefab";
        public const string TEX_SORT_ICON_ALPHA = "Textures/SortIconAlpha";
        public const string TEX_SORT_ICON_AI = "Textures/SortIconAI";

        public const int    TEX_ATLAS_COUNT  = 9;
        public const int    TEX_ATLAS_SIZE   = 1024;

        public const string TEX_GAUGE_CLUSTER           = "Textures/GaugeCluster";

        public const string SND_TIRE_SQUEAL             = "Sounds/TireSqueal";
        public const string SND_TIRE_SQUEAL_NAME        = "Tire Squeal";

        public const string SND_TIRE_GRAVEL             = "Sounds/TireGravel";
        public const string SND_TIRE_GRAVEL_NAME        = "Tire Gravel";

        public const string SND_TIRE_PAVEMENT           = "Sounds/TirePavement";
        public const string SND_TIRE_PAVEMENT_NAME      = "Tire Pavement";

        public const float  SND_RANGE                   = 50.0f;

        public const string SHADER_WIREFRAME            = "Shaders/wireframeshader";
        public const string SHADER_WIREFRAME_ASSET      = "Wireframe";

        // AI Types that support arbitrary color
        private static readonly Type[] CUSTOM_COLOR_AI_TYPES =
        {
            typeof(BusAI),
            typeof(CargoPlaneAI),
            typeof(CargoShipAI),
            typeof(CargoTrainAI),
            typeof(CarTrailerAI),
            typeof(PassengerFerryAI),
            typeof(PassengerHelicopterAI),
            typeof(PassengerPlaneAI),
            typeof(PassengerTrainAI),
            typeof(PrivatePlaneAI),
            typeof(RocketAI),
            typeof(TramAI),
            typeof(TrolleybusAI),
        };

        private static EffectsWrapper s_effectsWrapper;

        public static UITextureAtlas s_driveCommonAtlas;
        public static Texture2D s_driveTextureGaugeCluster;
        public static SoundEffect s_driveSoundTireSqueal;
        public static SoundEffect s_driveSoundTireGravel;
        public static SoundEffect s_driveSoundTirePavement;
        public static Shader s_driveWireframeShader;
        public static string s_handbrakeController1;
        public static string s_handbrakeController2;
        public static string s_upshiftController1;
        public static string s_upshiftController2;
        public static string s_downshiftController1;
        public static string s_downshiftController2;

        private static Dictionary<VehicleInfo, List<VehicleInfo>> s_trailerLeads;

        // Maximum number of trailer→lead hops when resolving custom colour support. Vanilla assets
        // never need more than one hop (trailers are only ever towed by vehicles); the cap is a
        // hard guarantee that lead resolution terminates even for pathological mod assets
        // (a trailer that tows another trailer, possibly in a cycle).
        private const int MAX_TRAILER_LEAD_DEPTH = 3;

        private static bool bInit = false;

        public static void Initialize()
        {
            if (!bInit)
            {
                bInit = true;

                s_effectsWrapper = Singleton<EffectManager>.instance.m_EffectsWrapper;

                // Pre-build the trailer lead map while loading
                BuildTrailerLeads();

                {
                    int index = 0;
                    Texture2D[] textures = new Texture2D[TEX_ATLAS_COUNT];
                    string[] names = new string[TEX_ATLAS_COUNT];

                    // Loaded custom textures
                    names[index] = TEX_BUTTON_ICON;
                    textures[index++] = DriveCommonLoadTexture(TEX_BUTTON_ICON);

                    // Existing core game textures
                    names[index] = TEX_BUTTON_BG;
                    textures[index++] = DriveCommonRipTexture(TEX_BUTTON_BG);

                    names[index] = TEX_BUTTON_BG_PRESSED;
                    textures[index++] = DriveCommonRipTexture(TEX_BUTTON_BG_PRESSED);

                    names[index] = TEX_BUTTON_HOVER;
                    textures[index++] = DriveCommonRipTexture(TEX_BUTTON_HOVER);

                    names[index] = TEX_BUTTON_DISABLE;
                    textures[index++] = DriveCommonRipTexture(TEX_BUTTON_DISABLE);

                    names[index] = TEX_PALETTE_ICON;
                    textures[index++] = DriveCommonLoadTexture(TEX_PALETTE_ICON);

                    names[index] = TEX_SORT_ICON_PREFAB;
                    textures[index++] = DriveCommonLoadTexture(TEX_SORT_ICON_PREFAB);

                    names[index] = TEX_SORT_ICON_ALPHA;
                    textures[index++] = DriveCommonLoadTexture(TEX_SORT_ICON_ALPHA);

                    names[index] = TEX_SORT_ICON_AI;
                    textures[index++] = DriveCommonLoadTexture(TEX_SORT_ICON_AI);

                    s_driveCommonAtlas = UITextures.CreateSpriteAtlas(MOD_HARMONY_ID + "_Atlas", TEX_ATLAS_SIZE, textures, names);
                }

                s_driveTextureGaugeCluster = DriveCommonLoadTexture(TEX_GAUGE_CLUSTER);

                {
                    AudioClip clip;
                
                    clip = DriveCommonLoadAudioClip(SND_TIRE_SQUEAL);
                    s_driveSoundTireSqueal = DriveCommonSoundEffect(clip, SND_TIRE_SQUEAL_NAME, 1.0f, true, true);

                    clip = DriveCommonLoadAudioClip(SND_TIRE_GRAVEL);
                    s_driveSoundTireGravel = DriveCommonSoundEffect(clip, SND_TIRE_GRAVEL_NAME, 1.0f, true, true);

                    clip = DriveCommonLoadAudioClip(SND_TIRE_PAVEMENT);
                    s_driveSoundTirePavement = DriveCommonSoundEffect(clip, SND_TIRE_PAVEMENT_NAME, 1.0f, true, true);
                }

                s_driveWireframeShader = DriveCommonLoadShader(SHADER_WIREFRAME, SHADER_WIREFRAME_ASSET);

                if (Application.platform == RuntimePlatform.OSXPlayer)
                {
                    s_handbrakeController1 = "joystick button 13";
                    s_handbrakeController2 = "joystick button 14";
                    s_upshiftController1 = "joystick button 19";
                    s_upshiftController2 = "joystick button 17";
                    s_downshiftController1 = "joystick button 18";
                    s_downshiftController2 = "joystick button 16";
                }
                else
                {
                    s_handbrakeController1 = "joystick button 4";
                    s_handbrakeController2 = "joystick button 5";
                    s_upshiftController1 = "joystick button 3";
                    s_upshiftController2 = "joystick button 1";
                    s_downshiftController1 = "joystick button 2";
                    s_downshiftController2 = "joystick button 0";
                }
            }
        }

        public static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        public static bool IsFinite(Vector3 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        }

        public static bool IsInsideWorld(Vector3 position)
        {
            return Mathf.Abs(position.x) <= VALID_POSITION_XZ
                && Mathf.Abs(position.z) <= VALID_POSITION_XZ
                && position.y <= VALID_POSITION_CEILING
                && position.y >= VALID_POSITION_FLOOR;
        }

        public static bool IsValidPrefab(VehicleInfo info)
        {
            if (info == null || info.m_mesh == null || info.m_lodMesh == null)
            {
                return false;
            }

            Bounds meshBounds = info.m_mesh.bounds;
            Bounds lodBounds = info.m_lodMesh.bounds;
            return IsFinite(meshBounds.center) && IsFinite(meshBounds.size)
                && IsFinite(lodBounds.center) && IsFinite(lodBounds.size)
                && lodBounds.size.x > 0.0f && lodBounds.size.y > 0.0f && lodBounds.size.z > 0.0f;
        }

        /// <summary>
        /// True when a prefab's vehicle AI supports custom colours, i.e. the model is expected to
        /// render correctly when tinted with an arbitrary colour.
        /// </summary>
        public static bool SupportsCustomColor(VehicleInfo info)
        {
            return SupportsCustomColor(info, 0);
        }

        // leadDepth counts the trailer→lead hops already made while resolving a trailer's towing
        // vehicles; it is capped at MAX_TRAILER_LEAD_DEPTH so lead resolution always terminates.
        private static bool SupportsCustomColor(VehicleInfo info, int leadDepth)
        {
            if (info == null || info.m_vehicleAI == null)
            {
                return false;
            }

            Type aiType = info.m_vehicleAI.GetType();
            foreach (Type allowed in CUSTOM_COLOR_AI_TYPES)
            {
                if (allowed.IsAssignableFrom(aiType))
                {
                    bool retVal = info.m_useColorVariations;

                    //Special case handling for certain AI types:

                    // Buses and trailers need special handling; every other type is decided by the whitelist.
                    if (info.m_vehicleAI is BusAI busAI)
                    {
                        retVal &= busAI.m_transportInfo != null
                               && busAI.m_transportInfo.m_transportType != TransportInfo.TransportType.EvacuationBus;
                    }

                    if (info.m_vehicleAI is CarTrailerAI)
                    {
                        // Trailer AI is shared by every trailer so custom colour support is
                        // inherited from the towing vehicle prefabs instead.
                        retVal &= TrailerLeadsSupportCustomColor(info, leadDepth);
                    }

                    return retVal;
                }
            }

            return false;
        }

        public static void DrawRingSegment(Vector2 center, float outerR, float innerR, float startAngle, float endAngle, float fill, Color color, Material mat)
        {
            int segments = 40;
            fill = Mathf.Clamp01(fill);
            center.y = Screen.height - center.y;

            float totalAngle = endAngle - startAngle;


            GL.PushMatrix();
            GL.LoadPixelMatrix();

            mat.SetPass(0);

            GL.Begin(GL.TRIANGLES);
            GL.Color(color);

            int segDraw = (int)Mathf.Ceil(segments * fill);

            for (int i = 0; i < segDraw; i++)
            {
                float t0 = i / (float)segments;
                float t1 = (i + 1) / (float)segments;

                float a0 = startAngle + totalAngle * t0;
                float a1 = startAngle + totalAngle * Mathf.Min(t1, fill);

                Vector2 o0 = center + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * outerR;
                Vector2 o1 = center + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * outerR;

                Vector2 i0 = center + new Vector2(Mathf.Cos(a0), Mathf.Sin(a0)) * innerR;
                Vector2 i1 = center + new Vector2(Mathf.Cos(a1), Mathf.Sin(a1)) * innerR;

                // Two triangles per segment
                GL.Vertex3(i0.x, i0.y, 0);
                GL.Vertex3(o0.x, o0.y, 0);
                GL.Vertex3(o1.x, o1.y, 0);

                GL.Vertex3(i0.x, i0.y, 0);
                GL.Vertex3(o1.x, o1.y, 0);
                GL.Vertex3(i1.x, i1.y, 0);
            }

            GL.End();
            GL.PopMatrix();
        }

        public static void FormatDriveButton(UIButton button)
        {
            FormatButton(button);
            button.normalFgSprite = TEX_BUTTON_ICON;
        }

        public static void FormatButton(UIButton button)
        {
            button.atlas = s_driveCommonAtlas;
            button.size = new Vector2(40f, 40f);
            button.scaleFactor = .8f;
            button.normalBgSprite = TEX_BUTTON_BG;
            button.pressedBgSprite = TEX_BUTTON_BG_PRESSED;
            button.hoveredBgSprite = TEX_BUTTON_HOVER;
            button.disabledBgSprite = TEX_BUTTON_DISABLE;
            button.normalFgSprite = TEX_BUTTON_ICON;
            button.textColor = new Color32(255, 255, 255, 255);
            button.disabledTextColor = new Color32(7, 7, 7, 255);
            button.hoveredTextColor = new Color32(255, 255, 255, 255);
            button.focusedTextColor = new Color32(255, 255, 255, 255);
            button.pressedTextColor = new Color32(30, 30, 44, 255);
            button.playAudioEvents = true;
        }

        // Hack to use Algernon load texture
        private static Texture2D DriveCommonLoadTexture(string name)
        {
            return UITextures.LoadCursor(name + ".png").m_texture;
        }

        // Rip texture from the default global atlas
        private static Texture2D DriveCommonRipTexture(string name)
        {
            foreach (UITextureAtlas.SpriteInfo si in UIView.GetAView().defaultAtlas.sprites)
            {
                if (si.name == name)
                {
                    return si.texture;
                }
            }
            return null;
        }
        private static AudioClip DriveCommonLoadAudioClip(string name)
        {
            string path = Path.Combine(AssemblyUtils.AssemblyPath, "Resources");
            path = Path.Combine(path, name + ".ogg");
            WWW www = new WWW(new Uri(path).AbsoluteUri);
            return www.GetAudioClip(true, false);
        }

        private static Shader DriveCommonLoadShader(string name, string assetName)
        {
            string path = Path.Combine(AssemblyUtils.AssemblyPath, "Resources");
            path = Path.Combine(path, name + ".asset");
            WWW www = new WWW(new Uri(path).AbsoluteUri);
            AssetBundle shaderBundle = www.assetBundle;
            return shaderBundle.LoadAsset<Shader>(assetName);
        }

        private static SoundEffect DriveCommonSoundEffect(AudioClip clip, string name, float volume, bool loop, bool random)
        {

            ICities.UserAudioSettings settings = new ICities.UserAudioSettings();
            settings.volume = volume;
            settings.pitch = 1.0f;
            settings.loop = loop;
            settings.is3D = true;
            settings.range = SND_RANGE;
            settings.fadeLength = 0.1f;
            settings.randomTime = random;

            SoundEffect clipEffect = s_effectsWrapper.CreateSoundEffect(name, clip, ref settings) as SoundEffect;

            return clipEffect;
        }

        private static void BuildTrailerLeads()
        {
            s_trailerLeads = new Dictionary<VehicleInfo, List<VehicleInfo>>();

            int prefabCount = PrefabCollection<VehicleInfo>.PrefabCount();
            for (int i = 0; i < prefabCount; i++)
            {
                VehicleInfo leadInfo = PrefabCollection<VehicleInfo>.GetPrefab((uint)i);
                if (leadInfo == null || leadInfo.m_trailers == null)
                {
                    continue;
                }

                foreach (VehicleInfo.VehicleTrailer trailer in leadInfo.m_trailers)
                {
                    if (trailer.m_info == null || !(trailer.m_info.m_vehicleAI is CarTrailerAI) || trailer.m_info == leadInfo)
                    {
                        continue;
                    }

                    List<VehicleInfo> existing;
                    if (!s_trailerLeads.TryGetValue(trailer.m_info, out existing))
                    {
                        existing = new List<VehicleInfo>();
                        s_trailerLeads.Add(trailer.m_info, existing);
                    }

                    if (!existing.Contains(leadInfo))
                    {
                        existing.Add(leadInfo);
                    }
                }
            }
        }

        private static bool TrailerLeadsSupportCustomColor(VehicleInfo trailerInfo, int leadDepth)
        {
            // Depth cap: do not resolve trailer chains deeper than the maximum.
            if (leadDepth >= MAX_TRAILER_LEAD_DEPTH)
            {
                return false;
            }

            // Built during Initialize(); this fallback only runs if that did not happen.
            if (s_trailerLeads == null)
            {
                BuildTrailerLeads();
            }

            List<VehicleInfo> leads;
            if (!s_trailerLeads.TryGetValue(trailerInfo, out leads))
            {
                // No towing vehicle found for this trailer: no custom colour support.
                return false;
            }

            // A trailer can be towed by several vehicle types; support is inherited when any of
            // the towing vehicles supports custom colours.
            foreach (VehicleInfo leadInfo in leads)
            {
                if ((leadInfo != trailerInfo) && SupportsCustomColor(leadInfo, leadDepth + 1))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
