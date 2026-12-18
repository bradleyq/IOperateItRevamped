using ColossalFramework;
using DriveIt.Settings;
using UnityEngine;
using static ItemClass;
using static PathUnit;

namespace DriveIt.Utils
{
    public class MapUtils : ToolBase
    {
        public const string LAYER_NETBUILDINGS_NAME = "NetBuildings";
        public const string LAYER_UNDERGROUND_NAME = "MetroTunnels";
        public const string LAYER_BUILDINGS_NAME = "Buildings";
        public const string LAYER_VEHICLES_NAME = "Vehicles";
        public const string LAYER_CITIZENS_NAME = "Citizens";
        public const string LAYER_IGNORE_NAME = "Ignore";
        public const string LAYER_ROAD_NAME = "Road";

        public static readonly int LAYER_NETBUILDINGS = LayerMask.NameToLayer(LAYER_NETBUILDINGS_NAME); // road buildings (concourse).
        public static readonly int LAYER_UNDERGROUND = LayerMask.NameToLayer(LAYER_UNDERGROUND_NAME); // underground render layer.
        public static readonly int LAYER_BUILDINGS = LayerMask.NameToLayer(LAYER_BUILDINGS_NAME); // building render layer.
        public static readonly int LAYER_VEHICLES = LayerMask.NameToLayer(LAYER_VEHICLES_NAME); // vehicle render layer.
        public static readonly int LAYER_CITIZENS = LayerMask.NameToLayer(LAYER_CITIZENS_NAME); // pedestrian render layer.
        public static readonly int LAYER_IGNORE = LayerMask.NameToLayer(LAYER_IGNORE_NAME); // ignore render layer.
        public static readonly int LAYER_ROAD = LayerMask.NameToLayer(LAYER_ROAD_NAME); // road render layer.

        public enum COLLISION_TYPE
        {
            GROUND = 0,
            WATER = 1,
            COLLIDER = 2,
            ROAD = 3,
        }

        private const float ROAD_RAYCAST_UPPER = DriveCommon.ROAD_THICKNESS;
        private const float ROAD_RAYCAST_LOWER = -7.5f;
        private const float ROAD_VALID_LANE_DIST_MULT = 1.25f;
        private const float ROAD_VALID_LANE_H_DIFF = 0.75f;

        // Precise road-surface sampling (RoadColliders): raycast origin above the
        // sample point, downward depth (the vehicle-relative height range the
        // collider may contribute to).
        private const float ROAD_PRECISION_START_MARGIN = 1.0f;
        private const float ROAD_PRECISION_DEPTH = 8.0f;

        // The terrain/road max clamp (CalculateHeight) is skipped only when the
        // sample point is inside an underground net the vehicle drives through:
        // then the terrain above is real but not the vehicle's ground. The margin
        // keeps a vehicle on the ground directly above a tunnel out of the bypass.
        private const float UNDERGROUND_TERRAIN_MARGIN = 1.0f;
        private static readonly int ROAD_COLLIDER_LAYER_MASK = LAYER_ROAD >= 0 ? 1 << LAYER_ROAD : 0;
        public static bool RayCast(RaycastInput rayCastInput, out RaycastOutput result)
        {
            result = default;
            // Perform a single raycast if no offset is provided
            if (ToolBase.RayCast(rayCastInput, out var result2))
            {
                result = result2;
                return true;
            }
            else
            {
                return false;
            }
        }

        public static RaycastInput GetRaycastInput(Vector3 position)
            => GetRaycastInput(position, -100f, 100f);

        public static RaycastInput GetRaycastInput(Vector3 position, float min, float max)
            => GetRaycastInput(position + Vector3.up * max, Vector3.down, max - min);

        public static RaycastInput GetRaycastInput(Vector3 position, Vector3 dir, float dist, bool ignoreTerrain = true)
        {
            var input = new RaycastInput(new Ray(position, dir), dist);
            input.m_ignoreTerrain = ignoreTerrain;
            return input;
        }

        public static bool RaycastRoad(out RaycastOutput raycastOutput)
        {
            RaycastInput raycastInput = new RaycastInput(Camera.main.ScreenPointToRay(Input.mousePosition), Camera.main.farClipPlane);
            raycastInput.m_netService.m_service = ItemClass.Service.Road;
            raycastInput.m_netService.m_itemLayers = ItemClass.Layer.Default | ItemClass.Layer.MetroTunnels;
            raycastInput.m_netService2.m_service = ItemClass.Service.Beautification;
            raycastInput.m_netService2.m_itemLayers = ItemClass.Layer.Default | ItemClass.Layer.MetroTunnels;
            raycastInput.m_ignoreSegmentFlags = NetSegment.Flags.None;
            raycastInput.m_ignoreNodeFlags = NetNode.Flags.None;
            raycastInput.m_ignoreTerrain = false;

            return RayCast(raycastInput, out raycastOutput);
        }

        public static Vector3 TerrainNormal(Vector3 pos, out COLLISION_TYPE collisionType)
        {
            Vector3 pos1 = pos + Vector3.right * 0.5f;
            Vector3 pos2 = pos + Vector3.forward * 0.5f;
            pos.y = TerrainHeight(pos, out collisionType);
            pos1.y = TerrainHeight(pos1, out _);
            pos2.y = TerrainHeight(pos2, out _);
            return Vector3.Cross(pos2 - pos, pos1 - pos).normalized;
        }

        public static float TerrainHeight(Vector3 pos, out COLLISION_TYPE collisionType)
        {
            collisionType = COLLISION_TYPE.GROUND;

            float height = Singleton<TerrainManager>.instance.SampleDetailHeightSmooth(pos);
            float tmpHeight = Singleton<TerrainManager>.instance.WaterLevel(new Vector2(pos.x, pos.z));

            if (tmpHeight > height)
            {
                collisionType = COLLISION_TYPE.WATER;
                height = tmpHeight;
            }

            return height;
        }

        public static float CalculateHeight(Vector3 position, float objectHeight, out COLLISION_TYPE collisionType, bool ignoreColliders = false)
        {
            ushort segmentId = 0;
            ToolBase.RaycastInput input;
            ToolBase.RaycastOutput output;
            Vector3 roadPos;

            collisionType = COLLISION_TYPE.GROUND;

            float height = TerrainHeight(position, out collisionType);
            float terrainHeight = height;
            COLLISION_TYPE terrainType = collisionType;

            if (!ignoreColliders 
                && Physics.Raycast(position + Vector3.up * objectHeight, Vector3.down, out RaycastHit hitInfo, objectHeight - ROAD_RAYCAST_LOWER, LayerMask.GetMask(MapUtils.LAYER_VEHICLES_NAME, MapUtils.LAYER_BUILDINGS_NAME)) 
                && hitInfo.point.y > height)
            {
                collisionType = COLLISION_TYPE.COLLIDER;
                height = hitInfo.point.y;
            }

            input = GetRaycastInput(position, ROAD_RAYCAST_LOWER, objectHeight + ROAD_RAYCAST_UPPER); // Configure raycast input parameters.
            input.m_ignoreTerrain = true;
            input.m_ignoreSegmentFlags = NetSegment.Flags.Deleted |
                                         NetSegment.Flags.Collapsed |
                                         NetSegment.Flags.Flooded;

            input.m_netService.m_service = ItemClass.Service.Road;  // General roads
            input.m_netService.m_itemLayers = ItemClass.Layer.Default |
                                              ItemClass.Layer.MetroTunnels;
            input.m_netService2.m_service = ItemClass.Service.None;

            if (RayCast(input, out output) && output.m_netSegment != 0)
            {
                height = Mathf.Max(height, output.m_hitPos.y);
                segmentId = output.m_netSegment;
            }

            input.m_netService.m_service = ItemClass.Service.PublicTransport; // For tracks
            input.m_netService.m_itemLayers = ItemClass.Layer.Default |
                                              ItemClass.Layer.MetroTunnels;
            input.m_netService2.m_service = ItemClass.Service.Beautification; // For paths, quays, pedestrian bridges
            input.m_netService2.m_itemLayers = ItemClass.Layer.Default |
                                               ItemClass.Layer.MetroTunnels;

            if (RayCast(input, out output) && output.m_netSegment != 0)
            {
                // Retry without beautification if an unrendered segment is found
                if (!Singleton<NetManager>.instance.m_segments.m_buffer[output.m_netSegment].Info.m_requireSegmentRenderers)
                {
                    input.m_netService2.m_service = ItemClass.Service.None;
                    RayCast(input, out output);
                }

                if (output.m_netSegment != 0)
                {
                    ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[output.m_netSegment];

                    if (segment.Info.m_requireSegmentRenderers && (segmentId == 0 || height < output.m_hitPos.y))
                    {
                        height = Mathf.Max(height, output.m_hitPos.y);
                        segmentId = output.m_netSegment;
                    }
                }
            }

            // If a road was found, try to find a lane and find the precise height.
            if (segmentId != 0)
            {
                float offset = 0f;
                int lane = 0;
                ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];

                if (GetClosestLanePositionFiltered(ref segment, position, out roadPos, out offset, out lane, true))
                {
                    height = roadPos.y;

                    // special case ignore setting road status for gravel. Use ground instead.
                    if ((segment.Info.m_setVehicleFlags & Vehicle.Flags.OnGravel) > 0)
                    {
                        collisionType = COLLISION_TYPE.GROUND;
                    }
                    else
                    {
                        collisionType = COLLISION_TYPE.ROAD;
                    }

                    if (offset == 0f || offset == 1f)
                    {
                        ushort nodeId = offset == 0f ? segment.m_startNode : segment.m_endNode;
                        ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[nodeId];
                        if (node.CountSegments() > 1)
                        {
                            GetClosestLanePositionOnNodeFiltered(nodeId, segmentId, (ushort)lane, position, ref roadPos);
                            height = roadPos.y;
                        }
                    }
                }

                // Precise road surface: the baked collider (full prefab cross-section)
                // is the source of truth - take the nearest hit below the sample point
                // as-is. 
                if (ModSettings.RoadCollision && !ignoreColliders && ROAD_COLLIDER_LAYER_MASK != 0)
                {
                    Vector3 rayOrigin = position + Vector3.up * (objectHeight + ROAD_PRECISION_START_MARGIN);
                    if (Physics.Raycast(rayOrigin, Vector3.down, out RaycastHit roadHit, objectHeight + ROAD_PRECISION_DEPTH, ROAD_COLLIDER_LAYER_MASK))
                    {
                        height = Mathf.Max(height, roadHit.point.y);
                    }
                }
            }

            // Never below terrain: unless the sample point sits on a surface the game
            // itself treats as the visible ground (terrain-clip zone or underground
            // net), the final height is the highest of the terrain and whatever the
            // road data produced.
            if ((segmentId == 0 || !IsGroundOverride(segmentId, terrainHeight, position))
                && height < terrainHeight)
            {
                height = terrainHeight;
                collisionType = terrainType;
            }

            return height;
        }

        /// <summary>
        /// True when the road under the sample point is the visible ground even
        /// though it lies below the terrain height sample:
        /// 1. Terrain-clip zone - the game stamps clip masks (TerrainModify
        ///    Surface.Clip, for m_clipTerrain nets) into the detail surface cells
        ///    and the terrain shader hides the terrain there, so the road is the
        ///    visible surface and must never be clamped away.
        /// 2. Underground-net declaration - the net's AI says underground, the net
        ///    lives on the MetroTunnels item layer, its per-net instance flags
        ///    (m_setVehicleFlags / m_setCitizenFlags) carry Underground or
        ///    Transition, or an endpoint node carries the Underground flag (set
        ///    when the node is more than 8 m below terrain). The margin test keeps
        ///    a vehicle on the ground directly above a tunnel using the terrain
        ///    instead of the buried net.
        /// </summary>
        private static bool IsGroundOverride(ushort segmentId, float terrainHeight, Vector3 position)
        {
            TerrainManager tm = Singleton<TerrainManager>.instance;
            if (tm != null)
            {
                int cx = Mathf.Clamp((int)((position.x + 8640f) * 0.25f), 0, 4319);
                int cz = Mathf.Clamp((int)((position.z + 8640f) * 0.25f), 0, 4319);
                if (tm.GetSurfaceCell(cx, cz).m_clipped > 0) return true;
            }

            if (segmentId != 0 && terrainHeight > position.y + UNDERGROUND_TERRAIN_MARGIN)
            {
                ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
                NetInfo info = segment.Info;
                if (info != null)
                {
                    if (info.m_netAI != null && info.m_netAI.IsUnderground()) return true;
                    if (info.m_class?.m_layer == ItemClass.Layer.MetroTunnels) return true;
                    // Per-net instance declarations: normal roads carry none, slope
                    // segments Transition, proper tunnels Underground (both flags
                    // agree; either is sufficient).
                    if ((info.m_setVehicleFlags & (Vehicle.Flags.Underground | Vehicle.Flags.Transition)) != 0
                        || (info.m_setCitizenFlags & (CitizenInstance.Flags.Underground | CitizenInstance.Flags.Transition)) != 0) return true;
                    for (int e = 0; e < 2; e++)
                    {
                        ushort nodeId = e == 0 ? segment.m_startNode : segment.m_endNode;
                        if (nodeId == 0) continue;
                        ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[nodeId];
                        if ((node.m_flags & NetNode.Flags.Underground) != 0) return true;
                    }
                }
            }
            return false;
        }

        private static void GetClosestLanePositionOnNodeFiltered(ushort currNodeId, ushort currSegmentId, ushort currLaneId, Vector3 inPos, ref Vector3 currClosest)
        {
            int iter = 0;
            ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[currNodeId];
            float currClosestDist = Vector3.Magnitude(currClosest - inPos);
            ushort currClosestSegment = currSegmentId;
            bool transitionNode = (node.m_flags & NetNode.Flags.Transition) > 0;
            float currLaneVOffset = Singleton<NetManager>.instance.m_segments.m_buffer[currSegmentId].Info.m_lanes[currLaneId].m_verticalOffset;
            float lowest = 10000.0f;

            while (iter < 8) // Cities only supports 8 segments per node.
            {
                ushort altSegmentId = node.GetSegment(iter);

                if (altSegmentId != 65535)
                {
                    ref NetSegment tmpSegment = ref Singleton<NetManager>.instance.m_segments.m_buffer[altSegmentId];

                    if (transitionNode)
                    {
                        foreach (var laneObj in tmpSegment.Info.m_lanes)
                        {
                            lowest = Mathf.Min(lowest, laneObj.m_verticalOffset);
                        }
                    }

                    if (altSegmentId != currSegmentId)
                    {
                        Vector3 roadPos;
                        float offset;
                        int lane;

                        if (GetClosestLanePositionFiltered(ref tmpSegment, inPos, out roadPos, out offset, out lane, true))
                        {
                            Vector3 horzOffset = inPos - roadPos;
                            horzOffset.y = 0;
                            float tmpDist = Vector3.Magnitude(horzOffset);
                            if (offset != 0 && offset != 1)
                            {
                                if (tmpDist < ROAD_VALID_LANE_DIST_MULT * tmpSegment.Info.m_lanes[lane].m_width)
                                {
                                    currClosest = roadPos;
                                    return;
                                }
                            }
                            else if (tmpDist < currClosestDist)
                            {
                                currClosestSegment = altSegmentId;
                                currClosestDist = tmpDist;
                                currClosest = roadPos;
                                currLaneVOffset = tmpSegment.Info.m_lanes[lane].m_verticalOffset;
                            }
                        }
                    }
                }
                iter++;
            }

            if (transitionNode)
            {
                Vector3 closestDir = Singleton<NetManager>.instance.m_segments.m_buffer[currClosestSegment].GetDirection(currNodeId);
                currClosest.y += Mathf.Lerp(0.0f, lowest - currLaneVOffset, Mathf.Clamp(Vector3.Dot(currClosest - inPos, Vector3.Normalize(closestDir)) * 0.5f, 0.0f, 1.0f));
            }
        }

        private static bool GetClosestLanePositionFiltered(ref NetSegment segmentIn, Vector3 posIn, out Vector3 posOut, out float offsetOut, out int laneIndex, bool smooth = default)
        {
            uint lane = segmentIn.m_lanes;
            float dist = 10000.0f;
            bool found = false;
            int index = 0;
            laneIndex = -1;
            NetInfo.LaneType type;
            Vector3[] lanePos = new Vector3[segmentIn.Info.m_lanes.Length];

            posOut = Vector3.zero;
            offsetOut = -1f;

            while (lane != 0)
            {
                type = segmentIn.Info.m_lanes[index].m_laneType;

                if (type != NetInfo.LaneType.None)
                {
                    Singleton<NetManager>.instance.m_lanes.m_buffer[lane].GetClosestPosition(posIn, out var posTmp, out var offsetTmp);
                    if ((offsetTmp != 0f && offsetTmp != 1f) || ((type & NetInfo.LaneType.Pedestrian) == 0))
                    {
                        float distTmp = Vector3.Magnitude(posTmp - posIn);
                        lanePos[index] = posTmp;

                        if (distTmp < dist)
                        {
                            dist = distTmp;
                            posOut = posTmp;
                            offsetOut = offsetTmp;
                            laneIndex = index;
                            found = true;
                        }
                    }
                }
                lane = Singleton<NetManager>.instance.m_lanes.m_buffer[lane].m_nextLane;
                index++;
            }

            if (smooth && found)
            {
                Vector3 dist2D = posOut - posIn;
                Vector3 posAdj = Vector3.zero;
                bool adjFound = false;

                dist = 10000.0f;
                dist2D.y = 0.0f;

                for (int adjLane = 0; adjLane < lanePos.Length; adjLane++)
                {
                    Vector3 posAdjTmp = lanePos[adjLane];

                    if (adjLane != laneIndex && posAdjTmp != Vector3.zero && Mathf.Abs(posAdjTmp.y - posOut.y) < ROAD_VALID_LANE_H_DIFF)
                    {
                        Vector3 dist2DTmp = posAdjTmp - posIn;
                        float distTmp = Vector3.Magnitude(posAdjTmp - posIn);
                        dist2DTmp.y = 0.0f;
                        if (Vector3.Dot(dist2D, dist2DTmp) < 0.0f && distTmp < dist)
                        {
                            dist = distTmp;
                            posAdj = posAdjTmp;
                            adjFound = true;
                        }
                    }
                }

                if (adjFound) 
                {
                    Vector3 distAdj2D = posAdj - posIn;
                    distAdj2D.y = 0.0f;
                    float dist2DM = Vector3.Magnitude(dist2D);
                    float distAdj2DM = Vector3.Magnitude(distAdj2D);
                    posOut = Vector3.Lerp(posOut, posAdj, dist2DM / (dist2DM + distAdj2DM));
                }
            }

            return found;
        }
    }
}
