using AlgernonCommons;
using ColossalFramework;
using DriveIt.Settings;
using DriveIt.Utils;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace DriveIt
{
    /// <summary>
    /// Precise road-surface collision geometry.
    ///
    /// The game stores no per-segment road mesh: every road prefab renders a shared
    /// template mesh (NetInfo.Segment.m_segmentMesh) warped on the GPU by bezier
    /// control matrices (_LeftMatrix / _RightMatrix / _MeshScale of the
    /// "Custom/Net/Road" shader). This class rebuilds that warp on the CPU, so the
    /// collision surface matches the rendered road exactly - full prefab
    /// cross-section including surface, curbs, sidewalks and bed skirt.
    ///
    /// Warp (decoded from the compiled shader; identical math in every variant):
    ///   u     = x * (0.5 / halfWidth) + 0.5        (negated for turn-around entries)
    ///   v     = z * (1 / segmentLength) + 0.5      (negated for turn-around entries)
    ///   B(v)  = ((1-v)^3, 3v(1-v)^2, 3v^2(1-v), v^3)   raw cubic bezier basis
    ///   pos   = lerp(LeftBezier(v), RightBezier(v), u)
    ///   pos.y += templateY                          (template height profile)
    ///   world = pos + segmentMidpoint               (render transform is translation only)
    ///
    /// The control points are the same corner / middle-point computation that
    /// NetSegment.RenderInstance uses for the render matrices. The row-3 cumulative
    /// values of the control matrices only feed the fragment path and are irrelevant
    /// here. Because the warp is linear in the control points, the surface passes
    /// exactly through the game's lane beziers (NetLane.m_bezier) - a useful
    /// validation oracle.
    ///
    /// Colliders live on the "Road" layer and are sampled by MapUtils.CalculateHeight
    /// via downward raycasts. They are plain static MeshColliders - the same setup as
    /// the building colliders in DriveColliders - so the player's vehicle and trailer
    /// hitboxes physically contact road geometry too, while wheel contact stays on the
    /// analytic/precision-sampled height path.
    ///
    /// Only Road and PublicTransport service nets are processed (roads + tracks).
    /// Other net types - utility/pipe mods and the like - are skipped at the source;
    /// their meshes are frequently dummies or protected against vertex access.
    ///
    /// Intersections (nodes) are not covered - junction areas fall back to the
    /// analytic lane/node sampling in MapUtils.CalculateHeight.
    /// </summary>
    public class RoadColliders
    {
        private class RoadColliderSlot
        {
            public GameObject gameObject;
            public MeshCollider collider;
            public Mesh mesh;

            /// <summary>Owning segment, 0 when the slot is free.</summary>
            public ushort segmentId;

            // Rebuild signature: any change invalidates the cooked mesh.
            public NetInfo info;
            public uint buildIndex;
            public uint modifiedIndex;
            public ushort startNode;
            public ushort endNode;
            public NetSegment.Flags flags;
            public NetSegment.Flags2 flags2;
            public Vector3 startNodePos;
            public Vector3 endNodePos;
        }

        private const int NUM_ROAD_COLLIDERS = 64;
        private const float SCAN_RADIUS = 48f;
        private const float SCAN_RADIUS_SQR = SCAN_RADIUS * SCAN_RADIUS;
        private const float RESCAN_MOVE_THRESHOLD = 4f;
        private const float RESCAN_MOVE_THRESHOLD_SQR = RESCAN_MOVE_THRESHOLD * RESCAN_MOVE_THRESHOLD;
        private const float RESCAN_INTERVAL = 0.25f;
        private const int MAX_BUILDS_PER_FRAME = 3;
        private const float GRID_CELL_SIZE = 64f;   // NetManager.m_segmentGrid cell size
        private const int GRID_CELLS = 270;         // NetManager.m_segmentGrid is 270 x 270

        private RoadColliderSlot[] m_slots;

        private Vector3 m_lastScanPosition;
        private float m_lastScanTime = -1000f;
        private bool m_poolFullLogged;

        private readonly List<ushort> m_candidates = new List<ushort>(256);
        private readonly HashSet<ushort> m_activeSegments = new HashSet<ushort>();
        private readonly HashSet<ushort> m_geometrylessSegments = new HashSet<ushort>();

        /// <summary>
        /// Set up the pooled collider containers. Runs once while driving is set up.
        /// </summary>
        public IEnumerator InitializeColliders()
        {
            if (MapUtils.LAYER_ROAD < 0)
            {
                Logging.Message("Road collision disabled: 'Road' layer not found.");
                yield break;
            }

            m_slots = new RoadColliderSlot[NUM_ROAD_COLLIDERS];
            for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
            {
                GameObject gameObject = new GameObject("RoadCollider" + i);
                gameObject.layer = MapUtils.LAYER_ROAD;
                MeshCollider meshCollider = gameObject.AddComponent<MeshCollider>();
                meshCollider.convex = false;
                meshCollider.enabled = true;
                gameObject.SetActive(false);
                m_slots[i] = new RoadColliderSlot
                {
                    gameObject = gameObject,
                    collider = meshCollider,
                    segmentId = 0,
                };
            }
            yield return null;
        }

        /// <summary>
        /// Keep the road colliders around the vehicle up to date: validate and rebuild
        /// active slots, then stream in newly entered areas on a throttled grid scan.
        /// </summary>
        /// <param name="vehiclePosition">Player vehicle position.</param>
        public void Update(Vector3 vehiclePosition)
        {
            if (m_slots == null) return;

            if (!ModSettings.RoadCollision)
            {
                DeactivateAll();
                return;
            }

            if (!DriveCommon.IsFinite(vehiclePosition)) return;

            int buildBudget = MAX_BUILDS_PER_FRAME;

            // ---- 1) Validate active slots: drop out-of-range / deleted segments,
            //         rebuild those whose geometry signature changed. ----
            m_activeSegments.Clear();
            for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
            {
                RoadColliderSlot slot = m_slots[i];
                if (slot.segmentId == 0) continue;

                if (!IsTrackableSegment(slot.segmentId))
                {
                    ReleaseSlot(slot);
                    continue;
                }

                ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[slot.segmentId];
                Vector3 midpoint = GetSegmentMidpoint(ref segment);
                if ((midpoint - vehiclePosition).sqrMagnitude > SCAN_RADIUS_SQR)
                {
                    ReleaseSlot(slot);
                    continue;
                }

                m_activeSegments.Add(slot.segmentId);

                if (!SignatureMatches(slot, ref segment) && buildBudget > 0)
                {
                    if (!RebuildSlot(slot, ref segment))
                    {
                        m_geometrylessSegments.Add(slot.segmentId);
                        ReleaseSlot(slot);
                    }
                    buildBudget--;
                }
            }

            // ---- Debug visualization (Detailed Logging setting). ----
            if (Logging.DetailLogging)
            {
                DrawDebugColliders();
            }

            // ---- 2) Throttled grid rescan: pick up newly entered areas. ----
            float now = Time.realtimeSinceStartup;
            if ((vehiclePosition - m_lastScanPosition).sqrMagnitude < RESCAN_MOVE_THRESHOLD_SQR
                && now - m_lastScanTime < RESCAN_INTERVAL)
            {
                return;
            }
            m_lastScanPosition = vehiclePosition;
            m_lastScanTime = now;

            ScanAndAssign(vehiclePosition, ref buildBudget);
        }

        /// <summary>
        /// Scan the segment grid around the vehicle and assign free collider slots to
        /// nearby segments, nearest first, within the per-frame build budget.
        /// </summary>
        private void ScanAndAssign(Vector3 vehiclePosition, ref int buildBudget)
        {
            m_candidates.Clear();

            // 3x3 cells of 64 m around the vehicle guarantee at least SCAN_RADIUS
            // coverage in every direction (the vehicle may sit near a cell edge).
            int cellX = Mathf.Clamp((int)(vehiclePosition.x / GRID_CELL_SIZE + 135f), 0, GRID_CELLS - 1);
            int cellZ = Mathf.Clamp((int)(vehiclePosition.z / GRID_CELL_SIZE + 135f), 0, GRID_CELLS - 1);

            for (int dz = -1; dz <= 1; dz++)
            {
                int gz = cellZ + dz;
                if (gz < 0 || gz >= GRID_CELLS) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int gx = cellX + dx;
                    if (gx < 0 || gx >= GRID_CELLS) continue;

                    ushort segmentId = Singleton<NetManager>.instance.m_segmentGrid[gz * GRID_CELLS + gx];
                    while (segmentId != 0)
                    {
                        if (!m_activeSegments.Contains(segmentId)
                            && !m_geometrylessSegments.Contains(segmentId)
                            && IsTrackableSegment(segmentId))
                        {
                            ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
                            Vector3 midpoint = GetSegmentMidpoint(ref segment);
                            if ((midpoint - vehiclePosition).sqrMagnitude <= SCAN_RADIUS_SQR)
                            {
                                m_candidates.Add(segmentId);
                            }
                        }
                        segmentId = Singleton<NetManager>.instance.m_segments.m_buffer[segmentId].m_nextGridSegment;
                    }
                }
            }

            if (m_candidates.Count == 0)
            {
                m_poolFullLogged = false;
                return;
            }

            // Nearest first, so limited pools and build budgets degrade gracefully.
            m_candidates.Sort(delegate (ushort a, ushort b)
            {
                return (GetSegmentMidpointDistanceSqr(a, vehiclePosition)).CompareTo(GetSegmentMidpointDistanceSqr(b, vehiclePosition));
            });

            foreach (ushort segmentId in m_candidates)
            {
                RoadColliderSlot freeSlot = null;
                for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
                {
                    if (m_slots[i].segmentId == 0)
                    {
                        freeSlot = m_slots[i];
                        break;
                    }
                }

                if (freeSlot == null)
                {
                    if (!m_poolFullLogged)
                    {
                        Logging.Message("Road colliders are full - distant roads will use the analytic height fallback.");
                        m_poolFullLogged = true;
                    }
                    break;
                }

                if (buildBudget <= 0) break;

                ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
                if (!TryBuildSlot(freeSlot, segmentId, ref segment))
                {
                    // No renderable segment geometry (e.g. path/quay nets): remember it
                    // so the scan does not retry it forever.
                    m_geometrylessSegments.Add(segmentId);
                    continue;
                }
                buildBudget--;
            }
        }

        /// <summary>
        /// Warp the segment's template mesh(s) on the CPU and cook them into the slot.
        /// Returns false when the segment has no usable geometry.
        /// </summary>
        private static bool BuildSegmentMesh(ushort segmentId, Mesh mesh)
        {
            ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
            NetInfo info = segment.Info;
            if (info == null || info.m_segments == null || info.m_segments.Length == 0) return false;
            if (info.m_halfWidth <= 0f || info.m_segmentLength <= 0f) return false;   // malformed prefab: would divide by zero

            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            Vector3 midpoint = (nodes[segment.m_startNode].m_position + nodes[segment.m_endNode].m_position) * 0.5f;

            // Corners - identical to NetSegment.RenderInstance's render-matrix builder.
            Vector3 cornerPos1, cornerPos2, cornerPos3, cornerPos4;
            Vector3 cornerDir1, cornerDir2, cornerDir3, cornerDir4;
            bool smooth1, smooth2;
            segment.CalculateCorner(segmentId, true, true, true, out cornerPos1, out cornerDir1, out smooth1);
            segment.CalculateCorner(segmentId, true, false, true, out cornerPos2, out cornerDir2, out smooth2);
            segment.CalculateCorner(segmentId, true, true, false, out cornerPos3, out cornerDir3, out smooth1);
            segment.CalculateCorner(segmentId, true, false, false, out cornerPos4, out cornerDir4, out smooth2);

            // Degenerate nodes (zero-length directions etc.) can produce NaN corners;
            // refuse the build instead of cooking a broken mesh.
            if (!DriveCommon.IsFinite(midpoint)
                || !DriveCommon.IsFinite(cornerPos1) || !DriveCommon.IsFinite(cornerPos2)
                || !DriveCommon.IsFinite(cornerPos3) || !DriveCommon.IsFinite(cornerPos4))
            {
                return false;
            }

            // Edge bezier control points - the LeftMatrix / RightMatrix columns.
            Vector3 leftMid1, leftMid2, rightMid1, rightMid2;
            NetSegment.CalculateMiddlePoints(cornerPos1, cornerDir1, cornerPos4, cornerDir4, smooth1, smooth2, out leftMid1, out leftMid2);
            NetSegment.CalculateMiddlePoints(cornerPos3, cornerDir3, cornerPos2, cornerDir2, smooth1, smooth2, out rightMid1, out rightMid2);

            float scaleX = 0.5f / info.m_halfWidth;
            float scaleZ = 1f / info.m_segmentLength;

            List<Vector3> vertices = new List<Vector3>(512);
            List<int> triangles = new List<int>(1024);

            for (int e = 0; e < info.m_segments.Length; e++)
            {
                NetInfo.Segment entry = info.m_segments[e];
                Mesh template = entry.m_segmentMesh != null ? entry.m_segmentMesh : entry.m_mesh;
                if (template == null) continue;

                bool turnAround;
                if (!entry.CheckFlags(segment.m_flags, segment.m_flags2, out turnAround)) continue;

                // For road surfaces the render path uses wOffsetParent == 0 and
                // NetAI.CanAutoRenderInverted() == false, so CheckFlags' turnAround is
                // exactly what RenderSegments uses to negate _MeshScale.

                // Unreadable templates cannot be sampled on the CPU; skip them and let
                // the analytic fallback cover that road type.
                if (!template.isReadable) continue;

                Vector3[] templateVerts = template.vertices;
                int[] templateTris = template.triangles;

                // Blocked or damaged meshes can report isReadable/vertexCount > 0 while
                // returning empty or short vertex data. Validate against the array we
                // actually received: assigning triangles that reference missing vertices
                // raises "Mesh.vertices is too small".
                if (templateVerts.Length == 0) continue;

                bool indicesValid = true;
                for (int i = 0; i < templateTris.Length; i++)
                {
                    if (templateTris[i] < 0 || templateTris[i] >= templateVerts.Length)
                    {
                        indicesValid = false;
                        break;
                    }
                }
                if (!indicesValid) continue;

                int vertexOffset = vertices.Count;

                for (int i = 0; i < templateVerts.Length; i++)
                {
                    Vector3 templatePos = templateVerts[i];
                    float u = templatePos.x * scaleX + 0.5f;
                    float v = templatePos.z * scaleZ + 0.5f;
                    if (turnAround)
                    {
                        u = 1f - u;
                        v = 1f - v;
                    }

                    float vm = 1f - v;
                    float b0 = vm * vm * vm;
                    float b1 = 3f * v * vm * vm;
                    float b2 = 3f * v * v * vm;
                    float b3 = v * v * v;

                    Vector3 left = b0 * cornerPos1 + b1 * leftMid1 + b2 * leftMid2 + b3 * cornerPos4;
                    Vector3 right = b0 * cornerPos3 + b1 * rightMid1 + b2 * rightMid2 + b3 * cornerPos2;
                    Vector3 warped = left + u * (right - left);
                    warped.y += templatePos.y;   // template height profile (curb / skirt / crown)
                    // No midpoint translation here: CalculateCorner returns world-space
                    // corners, so the warp result is already absolute. (The renderer
                    // subtracts the midpoint when packing the control matrices and adds
                    // it back through ObjectToWorld - adding it a second time would
                    // offset every mesh by its segment's world position.)
                    vertices.Add(warped);
                }

                // The (u, v) -> (1-u, 1-v) mirror is a point reflection (orientation
                // preserving), and MeshCollider raycasts hit both sides anyway, so the
                // template index order is reused as-is.
                for (int i = 0; i < templateTris.Length; i++)
                {
                    triangles.Add(vertexOffset + templateTris[i]);
                }
            }

            if (vertices.Count == 0 || triangles.Count == 0) return false;

            // Clear previous contents first: mesh objects are pooled and reused across
            // segments of different sizes. Assigning a smaller vertex array while stale
            // triangles still reference higher indices raises "Mesh.vertices is too
            // small" - Unity validates the existing triangle data against the new vertex
            // array at assignment time.
            mesh.Clear();

            mesh.vertices = vertices.ToArray();
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateBounds();
            return true;
        }

        private bool TryBuildSlot(RoadColliderSlot slot, ushort segmentId, ref NetSegment segment)
        {
            if (slot.mesh == null)
            {
                slot.mesh = new Mesh { name = "RoadColliderMesh" + segmentId };
            }

            if (!BuildSegmentMesh(segmentId, slot.mesh)) return false;

            CaptureSignature(slot, ref segment);
            slot.segmentId = segmentId;
            slot.collider.sharedMesh = slot.mesh;
            slot.gameObject.SetActive(true);
            return true;
        }

        private bool RebuildSlot(RoadColliderSlot slot, ref NetSegment segment)
        {
            if (slot.mesh == null || !BuildSegmentMesh(slot.segmentId, slot.mesh)) return false;
            CaptureSignature(slot, ref segment);
            return true;
        }

        private static void CaptureSignature(RoadColliderSlot slot, ref NetSegment segment)
        {
            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            slot.info = segment.Info;
            slot.buildIndex = segment.m_buildIndex;
            slot.modifiedIndex = segment.m_modifiedIndex;
            slot.startNode = segment.m_startNode;
            slot.endNode = segment.m_endNode;
            slot.flags = segment.m_flags;
            slot.flags2 = segment.m_flags2;
            slot.startNodePos = nodes[segment.m_startNode].m_position;
            slot.endNodePos = nodes[segment.m_endNode].m_position;
        }

        private static bool SignatureMatches(RoadColliderSlot slot, ref NetSegment segment)
        {
            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            return slot.info == segment.Info
                && slot.buildIndex == segment.m_buildIndex
                && slot.modifiedIndex == segment.m_modifiedIndex
                && slot.startNode == segment.m_startNode
                && slot.endNode == segment.m_endNode
                && slot.flags == segment.m_flags
                && slot.flags2 == segment.m_flags2
                && slot.startNodePos == nodes[segment.m_startNode].m_position
                && slot.endNodePos == nodes[segment.m_endNode].m_position;
        }

        /// <summary>
        /// Segments eligible for collision geometry: roads and tracks only (the same two
        /// services MapUtils.CalculateHeight raycasts for). Other net types are excluded -
        /// utility/pipe mods in particular may register dummy or protected meshes whose
        /// vertex access fails even when isReadable reports true.
        /// </summary>
        private static bool IsTrackableSegment(ushort segmentId)
        {
            ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
            if (segment.Info == null) return false;
            if ((segment.m_flags & (NetSegment.Flags.Deleted | NetSegment.Flags.Collapsed | NetSegment.Flags.Flooded)) != NetSegment.Flags.None)
            {
                return false;
            }

            ItemClass.Service service = segment.Info.m_class.m_service;
            return service == ItemClass.Service.Road || service == ItemClass.Service.PublicTransport;
        }

        private static Vector3 GetSegmentMidpoint(ref NetSegment segment)
        {
            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            return (nodes[segment.m_startNode].m_position + nodes[segment.m_endNode].m_position) * 0.5f;
        }

        private static float GetSegmentMidpointDistanceSqr(ushort segmentId, Vector3 position)
        {
            ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
            return (GetSegmentMidpoint(ref segment) - position).sqrMagnitude;
        }

        private static void ReleaseSlot(RoadColliderSlot slot)
        {
            slot.segmentId = 0;
            slot.gameObject.SetActive(false);
        }

        /// <summary>
        /// Draws a wireframe bounding box (green) and the warped collision mesh
        /// wireframe (cyan) for every active road collider, so the generated
        /// geometry can be compared against the rendered road. Gated by the
        /// Detailed Logging setting (DrawDebugBox/DrawDebugMesh check it too).
        /// </summary>
        private void DrawDebugColliders()
        {
            for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
            {
                RoadColliderSlot slot = m_slots[i];
                if (slot.segmentId == 0 || slot.mesh == null) continue;

                Bounds bounds = slot.mesh.bounds;
                DebugHelper.DrawDebugBox(bounds.size, bounds.center, Quaternion.identity, Color.green);
                DebugHelper.DrawDebugMesh(slot.mesh, Color.cyan);
            }
        }

        private void DeactivateAll()
        {
            if (m_slots == null) return;
            for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
            {
                if (m_slots[i].segmentId != 0) ReleaseSlot(m_slots[i]);
            }
        }

        /// <summary>
        /// Deactivate all colliders (driving stopped or the setting was disabled).
        /// </summary>
        public IEnumerator DisableColliders()
        {
            DeactivateAll();
            yield return null;
        }

        /// <summary>
        /// Destroy all pooled colliders and meshes.
        /// </summary>
        public void DestroyColliders()
        {
            if (m_slots == null) return;
            for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
            {
                RoadColliderSlot slot = m_slots[i];
                if (slot == null) continue;
                if (slot.mesh != null) Object.Destroy(slot.mesh);
                if (slot.gameObject != null) Object.Destroy(slot.gameObject);
                m_slots[i] = null;
            }
            m_slots = null;
        }
    }
}