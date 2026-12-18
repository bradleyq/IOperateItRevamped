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
    /// Basic warp (decoded from the compiled shader; used by straight segments,
    /// bend road surfaces and junction pair patches):
    ///   u     = x * (0.5 / halfWidth) + 0.5        (negated for turn-around entries)
    ///   v     = z * (1 / segmentLength) + 0.5      (negated for turn-around entries)
    ///   B(v)  = ((1-v)^3, 3v(1-v)^2, 3v^2(1-v), v^3)   raw cubic bezier basis
    ///   pos   = lerp(LeftBezier(v), RightBezier(v), u)
    ///   pos.y += templateY                          (template height profile)
    ///   world = pos + segmentMidpoint               (render transform is translation only)
    ///
    /// Node end caps and junction center patches use the shader's "full"
    /// (NET_NODE) variant instead - four edge beziers blended across the template
    /// width, a pavement-driven lateral remap and a CenterPos pull-in (decoded
    /// separately; see AppendWarpedFullTemplate).
    ///
    /// The control points are the same corner / middle-point computation that
    /// NetSegment.RenderInstance uses for the render matrices. The row-3 cumulative
    /// values of the control matrices only feed the fragment path and are irrelevant
    /// here. Because the warp is linear in the control points, the surface passes
    /// exactly through the game's lane beziers (NetLane.m_bezier) - a useful
    /// validation oracle.
    ///
    /// Architecture: full-map pre-bake with a persistent cache.
    ///
    /// The first drive start bakes every trackable segment of the loaded map into
    /// m_cacheMeshes (a per-segment-ID mesh cache, unbudgeted one-time pass). The
    /// cache is owned by this instance, which lives for the whole map load, so it
    /// survives StopDriving / StartDriving. Subsequent drive starts only validate
    /// each cached entry against a geometry signature (SegmentSignature) and
    /// re-bake the entries whose segment changed - an unedited map costs just the
    /// O(N) comparison pass. Segments created mid-drive are baked into the cache
    /// on demand when they come near the vehicle.
    ///
    /// There is no per-frame build budget: the game has no persistent per-segment
    /// dirty bit (NetManager.m_updatedSegments is a transient renderer-update queue
    /// consumed and zeroed every simulation step, and m_buildIndex / m_modifiedIndex
    /// only advance on a few special AI paths), so the signature comparison IS the
    /// dirty check and rebuilds are only performed for actually-changed segments.
    ///
    /// A small pool of MeshCollider slots (NUM_ROAD_COLLIDERS) holds the colliders
    /// currently near the vehicle; slots reference cached meshes (they never own
    /// or destroy them). Colliders live on the "Road" layer and are sampled by
    /// MapUtils.CalculateHeight via downward raycasts - plain static MeshColliders,
    /// the same setup as the building colliders in DriveColliders - so the player's
    /// vehicle and trailer hitboxes physically contact road geometry too, while
    /// wheel contact stays on the analytic/precision-sampled height path.
    ///
    /// Only Road and PublicTransport service nets are processed (roads + tracks).
    /// Other net types - utility/pipe mods and the like - are skipped at the source;
    /// their meshes are frequently dummies or protected against vertex access.
    ///
    /// Intersections (nodes) are covered by the node half of this class (below the
    /// segment half): junction pair patches, junction center patches, bend corner
    /// patches and dead-end caps are baked with the same warp, cached and streamed
    /// the same way.
    ///
    /// Not covered (these areas fall back to the analytic lane/node sampling in
    /// MapUtils.CalculateHeight): fences, and the game's one-way variant skip rules
    /// (every passing variant is baked instead - mirroring does not change the
    /// covered surface, and skipping only omits decoration).
    /// </summary>
    public class RoadColliders
    {
        /// <summary>
        /// One pooled collider slot, shared by the segment and node halves: `id`
        /// holds the owning segment or node ID (0 when the slot is free). Slots
        /// never own or destroy their mesh - meshes are cache-owned, and staleness
        /// is tracked through the cache signatures (a slot's mesh is always the
        /// cache mesh of its ID).
        /// </summary>
        private class ColliderSlot
        {
            public GameObject gameObject;
            public MeshCollider collider;

            /// <summary>Cache-owned mesh currently assigned to this slot (never destroyed here).</summary>
            public Mesh mesh;

            /// <summary>Owning segment or node ID, 0 when the slot is free.</summary>
            public ushort id;
        }

        private const int NUM_ROAD_COLLIDERS = 16;
        private const float SCAN_RADIUS = 48f;
        private const float SCAN_RADIUS_SQR = SCAN_RADIUS * SCAN_RADIUS;
        private const float RESCAN_MOVE_THRESHOLD = 4f;
        private const float RESCAN_MOVE_THRESHOLD_SQR = RESCAN_MOVE_THRESHOLD * RESCAN_MOVE_THRESHOLD;
        private const float RESCAN_INTERVAL = 0.25f;
        private const float GRID_CELL_SIZE = 64f;   // NetManager.m_segmentGrid cell size
        private const int GRID_CELLS = 270;         // NetManager.m_segmentGrid is 270 x 270

        /// <summary>
        /// Per-segment geometry state used to decide whether a baked mesh is still valid.
        /// The game offers no persistent dirty bit to hook, so every geometry-affecting
        /// field is compared directly; any difference invalidates the cached mesh.
        ///
        /// Besides the segment's own fields, the signature also captures the corner
        /// outputs the warp is built from (FillSignatureCorners): those depend on the
        /// end nodes' flags, the nodes' connected segments and the nodes' height
        /// offsets, so a change to a neighbor (e.g. removing a connecting road at a
        /// junction) re-routes the corners without changing any of this segment's own
        /// fields. Capturing the outputs keeps the dirty check complete.
        /// </summary>
        private struct SegmentSignature
        {
            public NetInfo info;
            public uint buildIndex;
            public uint modifiedIndex;
            public ushort startNode;
            public ushort endNode;
            public NetSegment.Flags flags;
            public NetSegment.Flags2 flags2;
            public Vector3 startNodePos;
            public Vector3 endNodePos;
            public Vector3 cornerPos1, cornerPos2, cornerPos3, cornerPos4;
            public Vector3 cornerDir1, cornerDir2, cornerDir3, cornerDir4;
            public bool smooth1, smooth2;
        }

        /// <summary>
        /// Full-map baked-mesh cache, keyed by segment ID. Owned by this instance, so
        /// it survives StopDriving / StartDriving for the whole map load.
        /// </summary>
        private Dictionary<ushort, Mesh> m_cacheMeshes;
        private Dictionary<ushort, SegmentSignature> m_cacheSignatures;

        private ColliderSlot[] m_slots;

        private Vector3 m_lastScanPosition;
        private float m_lastScanTime = -1000f;
        private bool m_poolFullLogged;

        private readonly List<ushort> m_candidates = new List<ushort>(256);
        private readonly HashSet<ushort> m_activeSegments = new HashSet<ushort>();
        private readonly Dictionary<ushort, SegmentSignature> m_geometrylessSegments = new Dictionary<ushort, SegmentSignature>();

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

            m_slots = new ColliderSlot[NUM_ROAD_COLLIDERS];
            for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
            {
                GameObject gameObject = new GameObject("RoadCollider" + i);
                gameObject.layer = MapUtils.LAYER_ROAD;
                MeshCollider meshCollider = gameObject.AddComponent<MeshCollider>();
                meshCollider.convex = false;
                meshCollider.enabled = true;
                gameObject.SetActive(false);
                m_slots[i] = new ColliderSlot
                {
                    gameObject = gameObject,
                    collider = meshCollider,
                    id = 0,
                };
            }

            InitializeNodeColliders();
            yield return null;
        }

        /// <summary>
        /// Best-effort load-time pre-bake: runs from the mod's OnLevelLoaded hook so the
        /// one-time full-map bake is absorbed by the map-loading screen instead of the
        /// first drive start. Only bakes when the net data is actually ready (see
        /// IsNetDataReady); otherwise it is a no-op that leaves the cache null, so the
        /// first drive start performs the full pre-bake as a fallback. Returns true when
        /// a populated cache exists afterwards (either baked now or already baked).
        /// </summary>
        public bool TryPreBakeOnMapLoad()
        {
            if (m_cacheMeshes != null) return true;   // already baked this map load
            if (!IsNetDataReady())
            {
                Logging.Message("[RoadColliders] Prebake deferred: net data not ready at map load; will bake at first drive start.");
                return false;
            }
            return PreBakeAllSegments();
        }

        /// <summary>
        /// True when the game has finished deserializing simulation data (which includes
        /// the net/segment data) and it is safe to walk NetManager.m_segments.
        ///
        /// LoadingManager.m_simulationDataLoaded is the game's canonical "simulation data
        /// loaded" flag - the game itself gates every simulation-data access behind it
        /// (e.g. SimulationManager's tick, BuildingManager, GuideTriggerBase). NetManager.
        /// Deserialize fills m_segments during SimulationManager.Deserialize, which is part
        /// of that phase, so the flag being set implies the segment buffers are populated.
        /// The NetManager existence check is a defensive extra guard.
        /// </summary>
        private static bool IsNetDataReady()
        {
            if (!Singleton<LoadingManager>.exists) return false;
            if (!Singleton<LoadingManager>.instance.m_simulationDataLoaded) return false;
            if (!Singleton<NetManager>.exists) return false;
            NetManager netManager = Singleton<NetManager>.instance;
            return netManager != null && netManager.m_segments != null;
        }

        /// <summary>
        /// Called when driving starts. The first call bakes every trackable segment of
        /// the loaded map into the cache (one-time); later calls fully refresh it against
        /// the current map state: re-bake changed segments, evict dead ones, and bake any
        /// segment that appeared since (so the cache is always complete at drive start).
        /// </summary>
        public void OnDrivingStarted()
        {
            if (m_cacheMeshes == null)
            {
                PreBakeAllSegments();
            }
            else
            {
                ValidateCache();
            }
        }

        /// <summary>
        /// Keep the road colliders around the vehicle up to date: validate active slots
        /// (rebuilding changed geometry), then assign newly entered areas from the cache
        /// on a throttled grid scan.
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

            // ---- 1) Validate active slots: drop out-of-range / deleted segments,
            //         rebuild those whose geometry signature changed. ----
            m_activeSegments.Clear();
            for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
            {
                ColliderSlot slot = m_slots[i];
                if (slot.id == 0) continue;

                if (!IsTrackableSegment(slot.id))
                {
                    ReleaseSlot(slot);
                    continue;
                }

                ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[slot.id];
                Vector3 midpoint = GetSegmentMidpoint(ref segment);
                if ((midpoint - vehiclePosition).sqrMagnitude > SCAN_RADIUS_SQR)
                {
                    ReleaseSlot(slot);
                    continue;
                }

                m_activeSegments.Add(slot.id);

                // The slot's mesh is always the cache mesh of its ID, so the cache
                // signature is the slot's validity state.
                SegmentSignature cacheSignature;
                m_cacheSignatures.TryGetValue(slot.id, out cacheSignature);
                if (!SignatureMatches(cacheSignature, slot.id, ref segment))
                {
                    if (!RebuildSlot(slot, ref segment))
                    {
                        m_geometrylessSegments[slot.id] = CaptureSignature(slot.id, ref segment);
                        ReleaseSlot(slot);
                    }
                }
            }

            // ---- 1b) Validate active node slots (same pattern as segments). ----
            UpdateNodes(vehiclePosition);

            // ---- Debug visualization (Detailed Logging setting). ----
            if (Logging.DetailLogging)
            {
                DrawDebugColliders();
                DrawDebugNodeColliders();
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

            ScanAndAssign(vehiclePosition);
            ScanAndAssignNodes(vehiclePosition);
        }

        /// <summary>
        /// Scan the segment grid around the vehicle and assign free collider slots to
        /// nearby segments, nearest first. Meshes come from the cache (baked on demand
        /// for segments created after the pre-bake pass), so there is no build budget.
        /// </summary>
        private void ScanAndAssign(Vector3 vehiclePosition)
        {
            m_candidates.Clear();

            // 3x3 cells of 64 m around the vehicle guarantee at least SCAN_RADIUS
            // coverage in every direction (the vehicle may sit near a cell edge).
            int cellX, cellZ;
            GetGridCell(vehiclePosition, out cellX, out cellZ);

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
                            && !IsKnownGeometryless(segmentId)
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

            // Nearest first, so a limited pool degrades gracefully.
            m_candidates.Sort(delegate (ushort a, ushort b)
            {
                return (GetSegmentMidpointDistanceSqr(a, vehiclePosition)).CompareTo(GetSegmentMidpointDistanceSqr(b, vehiclePosition));
            });

            foreach (ushort segmentId in m_candidates)
            {
                ColliderSlot freeSlot = null;
                for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
                {
                    if (m_slots[i].id == 0)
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

                ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
                if (!TryAssignSlot(freeSlot, segmentId, ref segment))
                {
                    // No renderable segment geometry (e.g. unreadable template mesh):
                    // remember it, stamped with the signature it failed under, so the
                    // scan does not retry it while nothing has changed.
                    m_geometrylessSegments[segmentId] = CaptureSignature(segmentId, ref segment);
                }
            }
        }

        /// <summary>
        /// True when segmentId is recorded as geometryless AND the record still matches
        /// the segment's current state - i.e. it is the same failed segment and a retry
        /// would fail identically, so it can be skipped.
        ///
        /// Segment IDs are recycled from a free pool (Array16), so a record whose
        /// signature no longer matches means the ID was reused for a different segment
        /// (or the segment was edited). In that case the stale record is dropped and the
        /// segment is allowed to be retried - this keeps the blacklist correct across ID
        /// reuse without ever needing a wholesale clear.
        /// </summary>
        private bool IsKnownGeometryless(ushort segmentId)
        {
            SegmentSignature stored;
            if (!m_geometrylessSegments.TryGetValue(segmentId, out stored))
            {
                return false;
            }

            ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
            if (SignatureMatches(stored, segmentId, ref segment))
            {
                return true;
            }

            // Stale record (ID reused or segment edited): drop it and allow a retry.
            m_geometrylessSegments.Remove(segmentId);
            return false;
        }

        /// <summary>
        /// Reads and validates a template mesh's CPU-side arrays. Returns false when
        /// the mesh is unusable (null, unreadable, empty, or out-of-range indices) -
        /// blocked or damaged meshes can report isReadable/vertexCount > 0 while
        /// returning empty or short arrays, and assigning triangles that reference
        /// missing vertices raises "Mesh.vertices is too small".
        /// </summary>
        private static bool TryReadTemplate(Mesh template, out Vector3[] vertices, out int[] triangles)
        {
            vertices = null;
            triangles = null;
            if (template == null || !template.isReadable) return false;

            Vector3[] templateVerts = template.vertices;
            int[] templateTris = template.triangles;
            if (templateVerts.Length == 0) return false;

            for (int i = 0; i < templateTris.Length; i++)
            {
                if (templateTris[i] < 0 || templateTris[i] >= templateVerts.Length) return false;
            }

            vertices = templateVerts;
            triangles = templateTris;
            return true;
        }

        /// <summary>
        /// Cubic bezier evaluation: (1-v)^3*p0 + 3v(1-v)^2*p1 + 3v^2(1-v)*p2 + v^3*p3.
        /// </summary>
        private static Vector3 Bezier4(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float v)
        {
            float vm = 1f - v;
            return (vm * vm * vm) * p0 + (3f * v * vm * vm) * p1 + (3f * v * v * vm) * p2 + (v * v * v) * p3;
        }

        /// <summary>
        /// The vehicle's 3x3 neighborhood in the game's 64 m grid (m_segmentGrid /
        /// m_nodeGrid share the layout: cell = clamp(pos / 64 + 135), index = z * 270 + x).
        /// </summary>
        private static void GetGridCell(Vector3 position, out int cellX, out int cellZ)
        {
            cellX = Mathf.Clamp((int)(position.x / GRID_CELL_SIZE + 135f), 0, GRID_CELLS - 1);
            cellZ = Mathf.Clamp((int)(position.z / GRID_CELL_SIZE + 135f), 0, GRID_CELLS - 1);
        }

        /// <summary>Destroys every mesh in a baked-mesh cache and empties it.</summary>
        private static void DisposeMeshCache(Dictionary<ushort, Mesh> cache)
        {
            if (cache == null) return;
            foreach (KeyValuePair<ushort, Mesh> entry in cache)
            {
                if (entry.Value != null) Object.Destroy(entry.Value);
            }
            cache.Clear();
        }

        /// <summary>
        /// Logs the two-line pre-bake report for one cache (label + unit differ
        /// between the segment and node passes). Memory is an analytic estimate:
        /// 12 bytes per vertex position + 4 bytes per triangle index.
        /// </summary>
        private static void LogBakeReport(string label, string unit, Dictionary<ushort, Mesh> cache,
            int built, int limit, int skipped, double milliseconds)
        {
            long totalVertices = 0;
            long totalTriangles = 0;
            foreach (KeyValuePair<ushort, Mesh> entry in cache)
            {
                totalVertices += entry.Value.vertexCount;
                totalTriangles += entry.Value.triangles.Length;
            }

            long estimatedBytes = totalVertices * 12L + totalTriangles * 4L;
            Logging.Message(string.Format("[RoadColliders] {0}: baked {1} / {2} {3} ({4} skipped) in {5:F1} ms.",
                label, built, limit - 1, unit, skipped, milliseconds));
            Logging.Message(string.Format("[RoadColliders] {0}: cache ~{1:F2} MB estimated ({2} verts, {3} tris).",
                label, estimatedBytes / (1024.0 * 1024.0), totalVertices, totalTriangles));
        }

        /// <summary>
        /// Warp the segment's template mesh(s) on the CPU and cook them into the mesh.
        /// Returns false when the segment has no usable geometry.
        /// </summary>
        private static bool BuildSegmentMesh(ushort segmentId, Mesh mesh)
        {
            ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
            NetInfo info = segment.Info;
            if (info == null || info.m_segments == null || info.m_segments.Length == 0) return false;
            if (info.m_halfWidth <= 0f || info.m_segmentLength <= 0f) return false;   // malformed prefab: would divide by zero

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
            if (!DriveCommon.IsFinite(cornerPos1) || !DriveCommon.IsFinite(cornerPos2)
                || !DriveCommon.IsFinite(cornerPos3) || !DriveCommon.IsFinite(cornerPos4))
            {
                return false;
            }

            // Edge bezier control points - the LeftMatrix / RightMatrix columns.
            Vector3 leftMid1, leftMid2, rightMid1, rightMid2;
            NetSegment.CalculateMiddlePoints(cornerPos1, cornerDir1, cornerPos4, cornerDir4, smooth1, smooth2, out leftMid1, out leftMid2);
            NetSegment.CalculateMiddlePoints(cornerPos3, cornerDir3, cornerPos2, cornerDir2, smooth1, smooth2, out rightMid1, out rightMid2);

            WarpPatch patch;
            patch.left0 = cornerPos1;
            patch.left1 = leftMid1;
            patch.left2 = leftMid2;
            patch.left3 = cornerPos4;
            patch.right0 = cornerPos3;
            patch.right1 = rightMid1;
            patch.right2 = rightMid2;
            patch.right3 = cornerPos2;
            patch.scaleX = 0.5f / info.m_halfWidth;
            patch.scaleY = 1f / info.m_segmentLength;
            if (!PatchIsFinite(patch)) return false;

            List<Vector3> vertices = new List<Vector3>(512);
            List<int> triangles = new List<int>(1024);

            // Transition-segment discriminator: slope/transition nets carry Vehicle/Citizen
            // flags == Transition, proper tunnel bores carry Underground, overground
            // carries None. Underground wins, so only segments with Transition set and
            // Underground clear get the entrance-wall filter.
            bool transitionWalls = IsTransitionSegment(info);

            for (int e = 0; e < info.m_segments.Length; e++)
            {
                NetInfo.Segment entry = info.m_segments[e];
                // Underground/X-ray preview variants render on the MetroTunnels layer
                // (Custom/Net/Metro material); they are not the visible road surface
                // and must not enter the collider.
                if (entry.m_layer == MapUtils.LAYER_UNDERGROUND) continue;
                Mesh template = entry.m_segmentMesh != null ? entry.m_segmentMesh : entry.m_mesh;

                bool turnAround;
                if (!entry.CheckFlags(segment.m_flags, segment.m_flags2, out turnAround)) continue;

                // For road surfaces the render path uses wOffsetParent == 0 and
                // NetAI.CanAutoRenderInverted() == false, so CheckFlags' turnAround is
                // exactly what RenderSegments uses to negate _MeshScale. Unreadable
                // templates cannot be sampled on the CPU; AppendWarpedTemplate skips
                // them and lets the analytic fallback cover that road type.
                //
                // No midpoint translation is applied: CalculateCorner returns
                // world-space corners, so the warp result is already absolute. (The
                // renderer subtracts the midpoint when packing the control matrices
                // and adds it back through ObjectToWorld - adding it a second time
                // would offset every mesh by its segment's world position.)
                // The transition "black wall" filter only runs for slope/transition
                // segments (see transitionWalls above), never for tunnel bores.
                AppendWarpedTemplate(vertices, triangles, template, patch, turnAround, transitionWalls);
            }

            if (vertices.Count == 0 || triangles.Count == 0) return false;

            // Clear previous contents first: cached meshes are rebuilt in place when a
            // segment changes. Assigning a smaller vertex array while stale triangles
            // still reference higher indices raises "Mesh.vertices is too small" -
            // Unity validates the existing triangle data against the new vertex array
            // at assignment time.
            mesh.Clear();

            mesh.vertices = vertices.ToArray();
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateBounds();
            return true;
        }

        /// <summary>
        /// Assign a cache mesh to a free slot. Bakes into the cache on demand (segment
        /// created after the pre-bake pass) and rebuilds in place when the cached
        /// signature no longer matches (map changed mid-drive).
        /// </summary>
        private bool TryAssignSlot(ColliderSlot slot, ushort segmentId, ref NetSegment segment)
        {
            if (m_cacheMeshes == null)
            {
                // Safety net: the pre-bake failed earlier; build the cache lazily so
                // segments still get colliders instead of throwing.
                m_cacheMeshes = new Dictionary<ushort, Mesh>();
                m_cacheSignatures = new Dictionary<ushort, SegmentSignature>();
            }

            Mesh cached;
            if (!m_cacheMeshes.TryGetValue(segmentId, out cached))
            {
                cached = new Mesh { name = "RoadCachedMesh" + segmentId };
                if (!BuildSegmentMesh(segmentId, cached))
                {
                    Object.Destroy(cached);
                    return false;
                }
                m_cacheMeshes.Add(segmentId, cached);
            }

            SegmentSignature sig;
            m_cacheSignatures.TryGetValue(segmentId, out sig);
            if (!SignatureMatches(sig, segmentId, ref segment))
            {
                if (!BuildSegmentMesh(segmentId, cached))
                {
                    EvictCacheEntry(segmentId);
                    return false;
                }
                m_cacheSignatures[segmentId] = CaptureSignature(segmentId, ref segment);
            }

            slot.mesh = cached;
            slot.id = segmentId;
            slot.collider.sharedMesh = cached;
            slot.gameObject.SetActive(true);
            return true;
        }

        /// <summary>
        /// Rebuild the cached mesh of an active slot after its signature changed.
        /// Returns false (and evicts the cache entry) when the geometry became unusable.
        /// </summary>
        private bool RebuildSlot(ColliderSlot slot, ref NetSegment segment)
        {
            Mesh mesh = slot.mesh;
            if (mesh == null || !BuildSegmentMesh(slot.id, mesh))
            {
                EvictCacheEntry(slot.id);
                return false;
            }

            m_cacheSignatures[slot.id] = CaptureSignature(slot.id, ref segment);
            return true;
        }

        /// <summary>
        /// Remove a cache entry and its mesh. Any slot still referencing the mesh is
        /// released first so no slot ever points at a destroyed mesh.
        /// </summary>
        private void EvictCacheEntry(ushort segmentId)
        {
            if (m_slots != null)
            {
                for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
                {
                    ColliderSlot slot = m_slots[i];
                    if (slot != null && slot.id == segmentId)
                    {
                        slot.mesh = null;
                        ReleaseSlot(slot);
                    }
                }
            }

            Mesh mesh;
            if (m_cacheMeshes != null && m_cacheMeshes.TryGetValue(segmentId, out mesh) && mesh != null)
            {
                Object.Destroy(mesh);
            }
            if (m_cacheMeshes != null) m_cacheMeshes.Remove(segmentId);
            if (m_cacheSignatures != null) m_cacheSignatures.Remove(segmentId);
        }

        private static SegmentSignature CaptureSignature(ushort segmentId, ref NetSegment segment)
        {
            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            SegmentSignature sig = default(SegmentSignature);
            sig.info = segment.Info;
            sig.buildIndex = segment.m_buildIndex;
            sig.modifiedIndex = segment.m_modifiedIndex;
            sig.startNode = segment.m_startNode;
            sig.endNode = segment.m_endNode;
            sig.flags = segment.m_flags;
            sig.flags2 = segment.m_flags2;
            sig.startNodePos = nodes[segment.m_startNode].m_position;
            sig.endNodePos = nodes[segment.m_endNode].m_position;
            FillSignatureCorners(segmentId, ref segment, ref sig);
            return sig;
        }

        private static bool SignatureMatches(SegmentSignature sig, ushort segmentId, ref NetSegment segment)
        {
            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            if (!(sig.info == segment.Info
                && sig.buildIndex == segment.m_buildIndex
                && sig.modifiedIndex == segment.m_modifiedIndex
                && sig.startNode == segment.m_startNode
                && sig.endNode == segment.m_endNode
                && sig.flags == segment.m_flags
                && sig.flags2 == segment.m_flags2
                && sig.startNodePos == nodes[segment.m_startNode].m_position
                && sig.endNodePos == nodes[segment.m_endNode].m_position))
            {
                return false;
            }

            SegmentSignature cur = sig;
            FillSignatureCorners(segmentId, ref segment, ref cur);
            return CornerEquals(sig.cornerPos1, cur.cornerPos1)
                && CornerEquals(sig.cornerPos2, cur.cornerPos2)
                && CornerEquals(sig.cornerPos3, cur.cornerPos3)
                && CornerEquals(sig.cornerPos4, cur.cornerPos4)
                && CornerEquals(sig.cornerDir1, cur.cornerDir1)
                && CornerEquals(sig.cornerDir2, cur.cornerDir2)
                && CornerEquals(sig.cornerDir3, cur.cornerDir3)
                && CornerEquals(sig.cornerDir4, cur.cornerDir4)
                && sig.smooth1 == cur.smooth1
                && sig.smooth2 == cur.smooth2;
        }

        /// <summary>
        /// Computes the corner outputs the warp is built from - the exact values
        /// NetSegment.RenderInstance feeds into its control matrices (the same four
        /// CalculateCorner calls BuildSegmentMesh makes). They depend on the end
        /// nodes' flags, the nodes' connected segments and the nodes' height
        /// offsets, none of which is part of the segment itself: removing a
        /// connecting road at a junction re-routes the neighbors' corners (corner
        /// clipping and the Middle-flag direction adjustment both scan the node's
        /// segment list) without changing any of the segments' own fields.
        /// </summary>
        private static void FillSignatureCorners(ushort segmentId, ref NetSegment segment, ref SegmentSignature sig)
        {
            segment.CalculateCorner(segmentId, true, true, true, out sig.cornerPos1, out sig.cornerDir1, out sig.smooth1);
            segment.CalculateCorner(segmentId, true, false, true, out sig.cornerPos2, out sig.cornerDir2, out sig.smooth2);
            segment.CalculateCorner(segmentId, true, true, false, out sig.cornerPos3, out sig.cornerDir3, out sig.smooth1);
            segment.CalculateCorner(segmentId, true, false, false, out sig.cornerPos4, out sig.cornerDir4, out sig.smooth2);
        }

        /// <summary>
        /// Vector equality that treats two all-NaN vectors as equal. Degenerate
        /// nodes can produce NaN corners (BuildSegmentMesh rejects those as
        /// geometryless); with plain equality such a signature would never match
        /// again and the segment would be retried every frame.
        /// </summary>
        private static bool CornerEquals(Vector3 a, Vector3 b)
        {
            if (a == b) return true;
            return float.IsNaN(a.x) && float.IsNaN(a.y) && float.IsNaN(a.z)
                && float.IsNaN(b.x) && float.IsNaN(b.y) && float.IsNaN(b.z);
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
            // Created is set when the segment is built and cleared when its pool slot is
            // released; without this check a released slot (m_flags == None, stale
            // m_infoIndex intact) would keep its collider geometry forever.
            if ((segment.m_flags & NetSegment.Flags.Created) == NetSegment.Flags.None)
            {
                return false;
            }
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

        private static void ReleaseSlot(ColliderSlot slot)
        {
            slot.id = 0;
            slot.gameObject.SetActive(false);
        }

        /// <summary>
        /// Draws the warped collision mesh wireframe (cyan) for every active road
        /// collider, so the generated geometry can be compared against the rendered
        /// road. Gated by the Detailed Logging setting.
        /// </summary>
        private void DrawDebugColliders()
        {
            for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
            {
                ColliderSlot slot = m_slots[i];
                if (slot.id == 0 || slot.mesh == null) continue;
                DebugHelper.DrawDebugMesh(slot.mesh, Color.cyan);
            }
        }

        private void DeactivateAll()
        {
            if (m_slots != null)
            {
                for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
                {
                    if (m_slots[i].id != 0) ReleaseSlot(m_slots[i]);
                }
            }
            if (m_nodeSlots != null)
            {
                for (int i = 0; i < NUM_NODE_COLLIDERS; i++)
                {
                    if (m_nodeSlots[i].id != 0) ReleaseSlot(m_nodeSlots[i]);
                }
            }
        }

        /// <summary>
        /// Deactivate all colliders (driving stopped or the setting was disabled).
        /// The mesh cache is intentionally kept: the next drive start only revalidates it.
        /// </summary>
        public IEnumerator DisableColliders()
        {
            DeactivateAll();
            yield return null;
        }

        /// <summary>
        /// Destroy all pooled colliders, meshes and the cache (map unload).
        /// </summary>
        public void DestroyColliders()
        {
            if (m_slots != null)
            {
                for (int i = 0; i < NUM_ROAD_COLLIDERS; i++)
                {
                    ColliderSlot slot = m_slots[i];
                    if (slot == null) continue;
                    if (slot.gameObject != null) Object.Destroy(slot.gameObject);
                    m_slots[i] = null;
                }
                m_slots = null;
            }

            DisposeMeshCache(m_cacheMeshes);
            m_cacheMeshes = null;
            if (m_cacheSignatures != null)
            {
                m_cacheSignatures.Clear();
                m_cacheSignatures = null;
            }

            if (m_nodeSlots != null)
            {
                for (int i = 0; i < NUM_NODE_COLLIDERS; i++)
                {
                    ColliderSlot slot = m_nodeSlots[i];
                    if (slot == null) continue;
                    if (slot.gameObject != null) Object.Destroy(slot.gameObject);
                    m_nodeSlots[i] = null;
                }
                m_nodeSlots = null;
            }

            DisposeMeshCache(m_nodeCacheMeshes);
            m_nodeCacheMeshes = null;
            if (m_nodeCacheSignatures != null)
            {
                m_nodeCacheSignatures.Clear();
                m_nodeCacheSignatures = null;
            }
        }

        /// <summary>
        /// Bake every trackable segment in the loaded map into the cache in one
        /// unbudgeted pass. Scans the whole segment buffer - segment IDs come from a
        /// recycled slot pool (Array16), so 1..m_segmentCount is not dense, and slot 0
        /// is the game's reserved null sentinel (the save serializer iterates from
        /// index 1), so valid live IDs are 1..m_size-1. Only segments that exist in
        /// the loaded map are baked; nothing is generated.
        ///
        /// Logs a two-line report on success and an error (with rollback) on failure:
        /// a failed bake leaves the cache empty so the first drive start retries it.
        /// Returns true when the cache is populated afterwards.
        /// </summary>
        private bool PreBakeAllSegments()
        {
            NetManager netManager = Singleton<NetManager>.instance;
            if (netManager == null || m_cacheMeshes != null) return m_cacheMeshes != null;

            m_cacheMeshes = new Dictionary<ushort, Mesh>(netManager.m_segmentCount);
            m_cacheSignatures = new Dictionary<ushort, SegmentSignature>(netManager.m_segmentCount);
            m_nodeCacheMeshes = new Dictionary<ushort, Mesh>();
            m_nodeCacheSignatures = new Dictionary<ushort, NodeSignature>();

            try
            {
                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                int skipped;
                int built = BakeMissingSegments(out skipped);
                watch.Stop();

                System.Diagnostics.Stopwatch nodeWatch = System.Diagnostics.Stopwatch.StartNew();
                int skippedNodes;
                int builtNodes = BakeMissingNodes(out skippedNodes);
                nodeWatch.Stop();

                NetSegment[] buffer = netManager.m_segments.m_buffer;
                int limit = (int)netManager.m_segments.m_size;
                if (limit > buffer.Length) limit = buffer.Length;
                LogBakeReport("Prebake", "segments", m_cacheMeshes, built, limit, skipped, watch.Elapsed.TotalMilliseconds);

                NetNode[] nodeBuffer = netManager.m_nodes.m_buffer;
                int nodeLimit = (int)netManager.m_nodes.m_size;
                if (nodeLimit > nodeBuffer.Length) nodeLimit = nodeBuffer.Length;
                LogBakeReport("Node prebake", "nodes", m_nodeCacheMeshes, builtNodes, nodeLimit, skippedNodes, nodeWatch.Elapsed.TotalMilliseconds);
                return true;
            }
            catch (System.Exception exception)
            {
                // Roll the partial cache back so the state is consistent: the first
                // drive start then retries the full bake instead of validating a
                // half-built cache.
                Logging.Error("[RoadColliders] Prebake failed, cache discarded: ", exception.Message, " | ", exception.StackTrace);

                DisposeMeshCache(m_cacheMeshes);
                m_cacheMeshes = null;
                if (m_cacheSignatures != null)
                {
                    m_cacheSignatures.Clear();
                    m_cacheSignatures = null;
                }

                DisposeMeshCache(m_nodeCacheMeshes);
                m_nodeCacheMeshes = null;
                if (m_nodeCacheSignatures != null)
                {
                    m_nodeCacheSignatures.Clear();
                    m_nodeCacheSignatures = null;
                }
                return false;
            }
        }

        /// <summary>
        /// Bakes every trackable segment that is not yet in the cache. Scans the whole
        /// segment buffer (IDs come from a recycled slot pool, so 1..m_segmentCount is
        /// not dense, and slot 0 is the game's reserved null sentinel, so valid live IDs
        /// are 1..m_size-1). Entries already cached are left untouched, so this is safe
        /// to run against a populated cache. Returns the number of newly baked segments;
        /// skipped counts non-trackable slots and failed bakes.
        /// </summary>
        private int BakeMissingSegments(out int skipped)
        {
            NetManager netManager = Singleton<NetManager>.instance;
            NetSegment[] buffer = netManager.m_segments.m_buffer;
            int limit = (int)netManager.m_segments.m_size;
            if (limit > buffer.Length) limit = buffer.Length;

            int built = 0;
            skipped = 0;

            for (int i = 1; i < limit; i++)
            {
                ushort segmentId = (ushort)i;
                if (!IsTrackableSegment(segmentId))
                {
                    skipped++;
                    continue;
                }

                if (m_cacheMeshes.ContainsKey(segmentId)) continue;

                ref NetSegment segment = ref buffer[segmentId];
                Mesh mesh = new Mesh { name = "RoadCachedMesh" + segmentId };
                if (BuildSegmentMesh(segmentId, mesh))
                {
                    m_cacheMeshes.Add(segmentId, mesh);
                    m_cacheSignatures.Add(segmentId, CaptureSignature(segmentId, ref segment));
                    built++;
                }
                else
                {
                    Object.DestroyImmediate(mesh);
                    skipped++;
                }
            }

            return built;
        }

        /// <summary>
        /// Full refresh of the cache against the current map state: evict entries whose
        /// segment is gone or no longer trackable, re-bake entries whose geometry
        /// signature changed, and bake any trackable segment that is missing from the
        /// cache (built while parked, or recreated after eviction) so the cache is
        /// complete at drive start. On an unedited map this is a pure comparison pass
        /// plus the buffer scan, with zero mesh construction.
        /// </summary>
        private void ValidateCache()
        {
            if (m_cacheMeshes == null) return;

            System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                int unchanged = 0;
                int rebuilt = 0;
                int evicted = 0;
                List<ushort> evictList = new List<ushort>(16);
                List<ushort> rebuildList = new List<ushort>(16);

                foreach (KeyValuePair<ushort, Mesh> entry in m_cacheMeshes)
                {
                    ushort segmentId = entry.Key;
                    if (!IsTrackableSegment(segmentId))
                    {
                        evictList.Add(segmentId);
                        continue;
                    }

                    ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
                    SegmentSignature sig;
                    m_cacheSignatures.TryGetValue(segmentId, out sig);
                    if (!SignatureMatches(sig, segmentId, ref segment))
                    {
                        rebuildList.Add(segmentId);
                    }
                    else
                    {
                        unchanged++;
                    }
                }

                foreach (ushort segmentId in evictList)
                {
                    EvictCacheEntry(segmentId);
                    evicted++;
                }

                foreach (ushort segmentId in rebuildList)
                {
                    Mesh mesh;
                    if (!m_cacheMeshes.TryGetValue(segmentId, out mesh)) continue;

                    ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
                    if (BuildSegmentMesh(segmentId, mesh))
                    {
                        m_cacheSignatures[segmentId] = CaptureSignature(segmentId, ref segment);
                        rebuilt++;
                    }
                    else
                    {
                        // Geometry became unusable (e.g. segment demolished): evict it.
                        EvictCacheEntry(segmentId);
                        evicted++;
                    }
                }

                // Full refresh: bake trackable segments that appeared since the last
                // check, so the cache is complete at drive start. The lazy path in
                // TryAssignSlot then only acts as a safety net for anything created
                // mid-drive.
                int skippedNew;
                int bakedNew = BakeMissingSegments(out skippedNew);

                if (m_nodeCacheMeshes == null)
                {
                    m_nodeCacheMeshes = new Dictionary<ushort, Mesh>();
                    m_nodeCacheSignatures = new Dictionary<ushort, NodeSignature>();
                }
                ValidateNodeCache();

                watch.Stop();
                Logging.Message(string.Format("[RoadColliders] Cache: {0} unchanged, {1} rebuilt, {2} evicted, {3} new (cache size {4}) in {5:F1} ms.",
                    unchanged, rebuilt, evicted, bakedNew, m_cacheMeshes.Count, watch.Elapsed.TotalMilliseconds));
            }
            catch (System.Exception exception)
            {
                // Entries are validated/rebuilt independently and signatures only advance
                // on success, so a failure here leaves a consistent (if partially stale)
                // cache; the next drive start retries whatever was left.
                watch.Stop();
                Logging.Error("[RoadColliders] Cache validation failed: ", exception.Message, " | ", exception.StackTrace);
            }
        }

        // --------------------------------------------------------------------
        // Node half: junction / bend / dead-end collision geometry. Same cache /
        // signature / slot-pool architecture as the segment half above; see the
        // class documentation for the covered render paths.
        // --------------------------------------------------------------------
        private const int NUM_NODE_COLLIDERS = 12;

        private ColliderSlot[] m_nodeSlots;

        private bool m_nodePoolFullLogged;

        private readonly List<ushort> m_nodeCandidates = new List<ushort>(128);
        private readonly HashSet<ushort> m_activeNodes = new HashSet<ushort>();

        /// <summary>
        /// Nodes whose bake was attempted and failed, mapped to the geometry signature
        /// they had at failure time (version stamp - see IsKnownGeometrylessNode).
        /// </summary>
        private readonly Dictionary<ushort, NodeSignature> m_geometrylessNodes = new Dictionary<ushort, NodeSignature>();

        /// <summary>
        /// Full-map baked node-mesh cache, keyed by node ID. Created together with the
        /// segment cache, owned by this instance for the whole map load.
        /// </summary>
        private Dictionary<ushort, Mesh> m_nodeCacheMeshes;
        private Dictionary<ushort, NodeSignature> m_nodeCacheSignatures;

        /// <summary>
        /// Geometry state of one connection slot of a node. Node patches are built
        /// from the corners of the connected segments, so any change to a connected
        /// segment (rebuild, edit, or movement of its endpoint nodes through
        /// terraforming) invalidates the node's baked mesh.
        /// </summary>
        private struct ConnectionSignature
        {
            public ushort segmentId;
            public uint buildIndex;
            public uint modifiedIndex;
            public NetInfo info;
            public NetSegment.Flags flags;
            public Vector3 startPos;
            public Vector3 endPos;
        }

        /// <summary>
        /// Per-node geometry state used to decide whether a baked node mesh is still
        /// valid (the node-side equivalent of SegmentSignature).
        /// </summary>
        private struct NodeSignature
        {
            public NetInfo info;
            public uint buildIndex;
            public Vector3 position;
            public NetNode.Flags flags;
            public NetNode.Flags2 flags2;
            public byte heightOffset;
            public ConnectionSignature[] connections;   // always 8 entries
        }

        /// <summary>
        /// A single warped surface patch for the basic warp variant: the two edge
        /// beziers (absolute world-space control points) plus the shader's MeshScale
        /// x/y. Shared by the segment bake and the node paths that draw with the basic
        /// warp (bends, junction pair patches, direct-connect end caps). The row-3
        /// arc-length data and the pavement-blend components of MeshScale never affect
        /// position, so they are not carried here.
        /// </summary>
        private struct WarpPatch
        {
            public Vector3 left0, left1, left2, left3;
            public Vector3 right0, right1, right2, right3;
            public float scaleX;
            public float scaleY;
        }

        /// <summary>
        /// Set up the pooled node collider containers. Runs once from
        /// InitializeColliders, after the Road layer check.
        /// </summary>
        private void InitializeNodeColliders()
        {
            m_nodeSlots = new ColliderSlot[NUM_NODE_COLLIDERS];
            for (int i = 0; i < NUM_NODE_COLLIDERS; i++)
            {
                GameObject gameObject = new GameObject("NodeCollider" + i);
                gameObject.layer = MapUtils.LAYER_ROAD;
                MeshCollider meshCollider = gameObject.AddComponent<MeshCollider>();
                meshCollider.convex = false;
                meshCollider.enabled = true;
                gameObject.SetActive(false);
                m_nodeSlots[i] = new ColliderSlot
                {
                    gameObject = gameObject,
                    collider = meshCollider,
                    id = 0,
                };
            }
        }

        /// <summary>
        /// Validate active node slots: drop out-of-range / untrackable nodes, rebuild
        /// those whose geometry signature changed. The node-side counterpart of the
        /// segment validation in Update; the throttled rescan happens in
        /// ScanAndAssignNodes.
        /// </summary>
        private void UpdateNodes(Vector3 vehiclePosition)
        {
            if (m_nodeSlots == null) return;

            m_activeNodes.Clear();
            for (int i = 0; i < NUM_NODE_COLLIDERS; i++)
            {
                ColliderSlot slot = m_nodeSlots[i];
                if (slot.id == 0) continue;

                if (!IsTrackableNode(slot.id))
                {
                    ReleaseSlot(slot);
                    continue;
                }

                ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[slot.id];
                if ((node.m_position - vehiclePosition).sqrMagnitude > SCAN_RADIUS_SQR)
                {
                    ReleaseSlot(slot);
                    continue;
                }

                m_activeNodes.Add(slot.id);

                // The slot's mesh is always the cache mesh of its ID, so the cache
                // signature is the slot's validity state (same as the segment half).
                NodeSignature cacheSignature;
                m_nodeCacheSignatures.TryGetValue(slot.id, out cacheSignature);
                if (!NodeSignatureMatches(cacheSignature, slot.id))
                {
                    if (!RebuildNodeSlot(slot))
                    {
                        m_geometrylessNodes[slot.id] = CaptureNodeSignature(slot.id);
                        ReleaseSlot(slot);
                    }
                }
            }
        }

        /// <summary>
        /// Scan the node grid around the vehicle and assign free node collider slots
        /// (nearest first). Meshes come from the node cache (baked on demand for nodes
        /// created after the pre-bake pass). Shares the throttled scan gate of the
        /// segment scan.
        /// </summary>
        private void ScanAndAssignNodes(Vector3 vehiclePosition)
        {
            m_nodeCandidates.Clear();

            // Same 3x3 cells of 64 m as the segment scan (NetManager.m_nodeGrid uses
            // the identical cell layout).
            int cellX, cellZ;
            GetGridCell(vehiclePosition, out cellX, out cellZ);

            for (int dz = -1; dz <= 1; dz++)
            {
                int gz = cellZ + dz;
                if (gz < 0 || gz >= GRID_CELLS) continue;
                for (int dx = -1; dx <= 1; dx++)
                {
                    int gx = cellX + dx;
                    if (gx < 0 || gx >= GRID_CELLS) continue;

                    ushort nodeId = Singleton<NetManager>.instance.m_nodeGrid[gz * GRID_CELLS + gx];
                    while (nodeId != 0)
                    {
                        if (!m_activeNodes.Contains(nodeId)
                            && !IsKnownGeometrylessNode(nodeId)
                            && IsTrackableNode(nodeId))
                        {
                            ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[nodeId];
                            if ((node.m_position - vehiclePosition).sqrMagnitude <= SCAN_RADIUS_SQR)
                            {
                                m_nodeCandidates.Add(nodeId);
                            }
                        }
                        nodeId = Singleton<NetManager>.instance.m_nodes.m_buffer[nodeId].m_nextGridNode;
                    }
                }
            }

            if (m_nodeCandidates.Count == 0)
            {
                m_nodePoolFullLogged = false;
                return;
            }

            // Nearest first, so a limited pool degrades gracefully.
            m_nodeCandidates.Sort(delegate (ushort a, ushort b)
            {
                return (GetNodeDistanceSqr(a, vehiclePosition)).CompareTo(GetNodeDistanceSqr(b, vehiclePosition));
            });

            foreach (ushort nodeId in m_nodeCandidates)
            {
                ColliderSlot freeSlot = null;
                for (int i = 0; i < NUM_NODE_COLLIDERS; i++)
                {
                    if (m_nodeSlots[i].id == 0)
                    {
                        freeSlot = m_nodeSlots[i];
                        break;
                    }
                }

                if (freeSlot == null)
                {
                    if (!m_nodePoolFullLogged)
                    {
                        Logging.Message("Node colliders are full - distant intersections will use the analytic height fallback.");
                        m_nodePoolFullLogged = true;
                    }
                    break;
                }

                ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[nodeId];
                if (!TryAssignNodeSlot(freeSlot, nodeId, ref node))
                {
                    // No usable node geometry: remember it, stamped with the signature
                    // it failed under, so the scan does not retry it while nothing has
                    // changed.
                    m_geometrylessNodes[nodeId] = CaptureNodeSignature(nodeId);
                }
            }
        }

        /// <summary>
        /// True when nodeId is recorded as geometryless AND the record still matches
        /// the node's current state. Node IDs are recycled from a free pool, so a
        /// record whose signature no longer matches means the ID was reused (or the
        /// node was edited): the stale record is dropped and the node is retried.
        /// </summary>
        private bool IsKnownGeometrylessNode(ushort nodeId)
        {
            NodeSignature stored;
            if (!m_geometrylessNodes.TryGetValue(nodeId, out stored))
            {
                return false;
            }

            if (NodeSignatureMatches(stored, nodeId))
            {
                return true;
            }

            // Stale record (ID reused or node edited): drop it and allow a retry.
            m_geometrylessNodes.Remove(nodeId);
            return false;
        }

        /// <summary>
        /// Nodes eligible for collision geometry: road and public-transport nodes with
        /// a render-type flag set (End / Bend / Junction), created, and not deleted or
        /// collapsed. Mirrors NetNode.RenderInstance's prefab gates (bend nodes need
        /// segment entries - their road surface is drawn from them - junction and end
        /// nodes need node variants).
        /// </summary>
        private static bool IsTrackableNode(ushort nodeId)
        {
            ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[nodeId];
            NetInfo info = node.Info;
            if (info == null) return false;
            // Created is set when the node is built and cleared when its pool slot is
            // released; without this check a released slot (stale m_infoIndex intact)
            // would keep its collider geometry forever.
            if ((node.m_flags & NetNode.Flags.Created) == NetNode.Flags.None) return false;
            if ((node.m_flags & (NetNode.Flags.Deleted | NetNode.Flags.Collapsed)) != NetNode.Flags.None) return false;

            NetNode.FlagsLong longFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);
            if ((longFlags & (NetNode.FlagsLong.End | NetNode.FlagsLong.Bend | NetNode.FlagsLong.Junction)) == NetNode.FlagsLong.None)
            {
                return false;
            }

            if ((longFlags & NetNode.FlagsLong.Bend) != NetNode.FlagsLong.None)
            {
                if (info.m_segments == null || info.m_segments.Length == 0) return false;
            }
            else if (info.m_nodes == null || info.m_nodes.Length == 0)
            {
                return false;
            }

            ItemClass.Service service = info.m_class.m_service;
            return service == ItemClass.Service.Road || service == ItemClass.Service.PublicTransport;
        }

        /// <summary>
        /// Bake all render paths of a node into the mesh. Dispatch order matches
        /// NetNode.RenderInstance: Junction, then Bend, then End.
        /// </summary>
        private static bool BuildNodeMesh(ushort nodeId, Mesh mesh)
        {
            ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[nodeId];
            NetInfo info = node.Info;
            if (info == null) return false;

            NetNode.FlagsLong longFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);

            List<Vector3> vertices = new List<Vector3>(512);
            List<int> triangles = new List<int>(1024);

            bool built;
            if ((longFlags & NetNode.FlagsLong.Junction) != NetNode.FlagsLong.None)
            {
                built = BuildJunctionNode(nodeId, ref node, info, vertices, triangles);
            }
            else if ((longFlags & NetNode.FlagsLong.Bend) != NetNode.FlagsLong.None)
            {
                built = BuildBendNode(nodeId, ref node, info, vertices, triangles);
            }
            else if ((longFlags & NetNode.FlagsLong.End) != NetNode.FlagsLong.None)
            {
                built = BuildEndNode(nodeId, ref node, info, vertices, triangles);
            }
            else
            {
                return false;
            }

            if (!built || vertices.Count == 0 || triangles.Count == 0) return false;

            // Clear previous contents first: cached meshes are rebuilt in place when a
            // node changes (same reasoning as the segment bake).
            mesh.Clear();
            mesh.vertices = vertices.ToArray();
            mesh.triangles = triangles.ToArray();
            mesh.RecalculateBounds();
            return true;
        }

        /// <summary>
        /// Junction: one patch per compatible, sufficiently-turned segment pair,
        /// replicating RefreshJunctionData(nodeID, info, instanceIndex)'s pair loop
        /// and its pair-overload matrix construction - plus, for node prefabs with
        /// m_requireSegmentRenderers, one "center" patch per connected segment
        /// (GetCenterPositions + the center overload, drawn with the "full" warp).
        /// </summary>
        private static bool BuildJunctionNode(ushort nodeId, ref NetNode node, NetInfo nodeInfo, List<Vector3> vertices, List<int> triangles)
        {
            // NOTE: m_connectCount is NOT the connected-segment count - UpdateNode
            // fills it with the number of direct-renderer segment pairs, so plain
            // road junctions (requireDirectRenderers = false) always have 0 here
            // while carrying the Junction flag. The game's RefreshJunctionData
            // gates only its pair loop on m_connectCount > 0; the center-renderer
            // loop runs unconditionally. Do not gate this builder on connectCount.

            NetSegment[] segmentBuffer = Singleton<NetManager>.instance.m_segments.m_buffer;
            NetNode.FlagsLong nodeFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);
            int patches = 0;

            // Per-slot direction scales (the game's m_deltaDirBufferMain), consumed by
            // the center-position computation below.
            Vector3[] deltaDirs = new Vector3[8];

            for (int index1 = 0; index1 < 8; index1++)
            {
                ushort segmentId1 = node.GetSegment(index1);
                if (segmentId1 == 0) continue;
                ref NetSegment segment1 = ref segmentBuffer[segmentId1];
                NetInfo info1 = segment1.Info;
                if (info1 == null) continue;

                Vector3 dir1 = (int)nodeId != (int)segment1.m_startNode ? segment1.m_endDirection : segment1.m_startDirection;
                float maxDot = -1f;

                for (int index2 = 0; index2 < 8; index2++)
                {
                    ushort segmentId2 = node.GetSegment(index2);
                    if (segmentId2 == 0 || segmentId2 == segmentId1) continue;
                    ref NetSegment segment2 = ref segmentBuffer[segmentId2];
                    NetInfo info2 = segment2.Info;
                    if (info2 == null) continue;

                    // Connection compatibility gate (RefreshJunctionData).
                    ItemClass connectionClass1 = info1.GetConnectionClass();
                    ItemClass connectionClass2 = info2.GetConnectionClass();
                    bool compatible =
                        (connectionClass1.m_service == connectionClass2.m_service
                            && (!info1.m_onlySameConnectionGroup && !info2.m_onlySameConnectionGroup
                                || (info1.m_connectGroup & info2.m_connectGroup) != NetInfo.ConnectGroup.None))
                        || (info1.m_nodeConnectGroups & info2.m_connectGroup) != NetInfo.ConnectGroup.None
                        || (info2.m_nodeConnectGroups & info1.m_connectGroup) != NetInfo.ConnectGroup.None;
                    if (!compatible) continue;

                    Vector3 dir2 = (int)nodeId != (int)segment2.m_startNode ? segment2.m_endDirection : segment2.m_startDirection;
                    float dot = dir1.x * dir2.x + dir1.z * dir2.z;
                    if (connectionClass1.m_service == connectionClass2.m_service)
                    {
                        maxDot = Mathf.Max(maxDot, dot);
                    }

                    // Pairs are only emitted for index2 > index1 (the game checks this
                    // inside its loop); the maxDot accumulation above runs for all.
                    if (index2 <= index1) continue;

                    bool direct1 = info1.m_requireDirectRenderers
                        && (info1.m_nodeConnectGroups == NetInfo.ConnectGroup.None
                            || (info1.m_nodeConnectGroups & info2.m_connectGroup) != NetInfo.ConnectGroup.None);
                    bool direct2 = info2.m_requireDirectRenderers
                        && (info2.m_nodeConnectGroups == NetInfo.ConnectGroup.None
                            || (info2.m_nodeConnectGroups & info1.m_connectGroup) != NetInfo.ConnectGroup.None);
                    if (!direct1 && !direct2) continue;

                    // Turn-angle threshold: skip pairs that are (nearly) parallel.
                    float threshold = 0.01f - Mathf.Min(info1.m_maxTurnAngleCos, info2.m_maxTurnAngleCos);
                    if ((double)dot >= (double)threshold) continue;

                    // Priority decides which segment's prefab supplies the mesh scale
                    // (and the variant selection below).
                    float priority1 = direct1 ? info1.m_netAI.GetNodeInfoPriority(segmentId1, ref segment1) : -100000000f;
                    float priority2 = direct2 ? info2.m_netAI.GetNodeInfoPriority(segmentId2, ref segment2) : -100000000f;

                    bool appended;
                    if (priority1 >= priority2)
                    {
                        appended = AppendJunctionPairPatch(nodeId, nodeFlags, ref node, ref segment1, info1, segmentId1, ref segment2, info2, segmentId2, vertices, triangles);
                    }
                    else
                    {
                        appended = AppendJunctionPairPatch(nodeId, nodeFlags, ref node, ref segment2, info2, segmentId2, ref segment1, info1, segmentId1, vertices, triangles);
                    }
                    if (appended) patches++;
                }

                // Mirror the game's gate: RefreshJunctionData only fills its deltaDir
                // buffer inside the m_connectCount > 0 branch, so plain junctions
                // feed zeros (never written) into GetCenterPositions and their center
                // patches sit at the node position (plus the 2-partner Bezier
                // refinement below). Only direct-net junctions offset their centers.
                if (node.m_connectCount > 0)
                {
                    deltaDirs[index1] = dir1 * Mathf.Max(2f + maxDot * 2f, info1.m_minCornerOffset * 0.4f);
                }
            }

            // Center positions for the "center" renderers (GetCenterPositions): the
            // node position plus per-slot direction scales, refined to the midpoint of
            // the two corner beziers when exactly two compatible partners exist. The
            // game's caller overrides y with nodePos.y + heightOffset / 64.
            Vector3[] centerPositions = new Vector3[8];
            for (int index1 = 0; index1 < 8; index1++)
            {
                ushort segmentId1 = node.GetSegment(index1);
                if (segmentId1 == 0) continue;
                ref NetSegment segment1 = ref segmentBuffer[segmentId1];
                NetInfo info1 = segment1.Info;
                if (info1 == null || !info1.m_requireSegmentRenderers) continue;

                Vector3 centerPos = node.m_position + deltaDirs[index1];
                int partnerCount = 1;
                ushort secondId = 0;
                for (int index2 = 0; index2 < 8; index2++)
                {
                    ushort segmentId2 = node.GetSegment(index2);
                    if (segmentId2 == 0 || segmentId2 == segmentId1) continue;
                    ref NetSegment segment2 = ref segmentBuffer[segmentId2];
                    NetInfo info2 = segment2.Info;
                    if (info2 == null || !info2.m_requireSegmentRenderers) continue;

                    ItemClass connectionClass1 = info1.GetConnectionClass();
                    ItemClass connectionClass2 = info2.GetConnectionClass();
                    bool compatible =
                        (connectionClass1.m_service == connectionClass2.m_service
                            && (!info1.m_onlySameConnectionGroup && !info2.m_onlySameConnectionGroup
                                || (info1.m_connectGroup & info2.m_connectGroup) != NetInfo.ConnectGroup.None))
                        || (info1.m_nodeConnectGroups & info2.m_connectGroup) != NetInfo.ConnectGroup.None
                        || (info2.m_nodeConnectGroups & info1.m_connectGroup) != NetInfo.ConnectGroup.None;
                    if (!compatible) continue;

                    centerPos += deltaDirs[index2];
                    partnerCount++;
                    if (partnerCount == 2) secondId = segmentId2;
                }

                if (partnerCount == 2 && secondId != 0)
                {
                    // Midpoint of the two corner beziers between the segments
                    // (Bezier3.Position(0.5) == (a + 3b + 3c + d) * 0.125).
                    ref NetSegment segment2 = ref segmentBuffer[secondId];
                    bool start1 = (int)segment1.m_startNode == (int)nodeId;
                    bool start2 = (int)segment2.m_startNode == (int)nodeId;
                    Vector3 pos1, pos2, pos3, pos4;
                    Vector3 dirA, dirB, dirC, dirD;
                    bool smooth;
                    segment1.CalculateCorner(segmentId1, true, start1, false, out pos1, out dirA, out smooth);
                    segment2.CalculateCorner(secondId, true, start2, true, out pos2, out dirB, out smooth);
                    segment1.CalculateCorner(segmentId1, true, start1, true, out pos3, out dirC, out smooth);
                    segment2.CalculateCorner(secondId, true, start2, false, out pos4, out dirD, out smooth);
                    Vector3 mid1, mid2, mid3, mid4;
                    NetSegment.CalculateMiddlePoints(pos1, -dirA, pos2, -dirB, true, true, out mid1, out mid2);
                    NetSegment.CalculateMiddlePoints(pos3, -dirC, pos4, -dirD, true, true, out mid3, out mid4);
                    centerPos = ((pos1 + 3f * mid1 + 3f * mid2 + pos2) * 0.125f + (pos3 + 3f * mid3 + 3f * mid4 + pos4) * 0.125f) * 0.5f;
                }

                centerPos.y = node.m_position.y + node.m_heightOffset * (1f / 64f);
                centerPositions[index1] = centerPos;
            }

            // "Center" renderers: one per connected segment when the node prefab asks
            // for them (the game's m_requireSegmentRenderers path). Segments whose own
            // info lacks m_requireSegmentRenderers get no valid center position (the
            // game would reuse stale buffer data there), so they are skipped.
            if (nodeInfo.m_requireSegmentRenderers)
            {
                for (int index = 0; index < 8; index++)
                {
                    ushort segmentId = node.GetSegment(index);
                    if (segmentId == 0) continue;
                    NetInfo segmentInfo = segmentBuffer[segmentId].Info;
                    if (segmentInfo == null || !segmentInfo.m_requireSegmentRenderers) continue;
                    if (AppendJunctionCenterPatch(nodeId, nodeFlags, ref node, index, segmentId, centerPositions[index], vertices, triangles))
                    {
                        patches++;
                    }
                }
            }

            return patches > 0;
        }

        /// <summary>
        /// One junction pair patch plus its mesh variants (RefreshJunctionData's pair
        /// overload). segment1/info1 are the priority-winning pair member; the game
        /// draws this renderer's variants from buffer[segment1].Info.
        /// </summary>
        private static bool AppendJunctionPairPatch(
            ushort nodeId, NetNode.FlagsLong nodeFlags, ref NetNode node,
            ref NetSegment segment1, NetInfo info1, ushort segmentId1,
            ref NetSegment segment2, NetInfo info2, ushort segmentId2,
            List<Vector3> vertices, List<int> triangles)
        {
            if (info1.m_halfWidth <= 0f || info1.m_segmentLength <= 0f) return false;
            if (info2.m_halfWidth <= 0f) return false;

            bool start1 = (int)segment1.m_startNode == (int)nodeId;
            Vector3 cornerPos1, cornerPos2, cornerPos3, cornerPos4;
            Vector3 cornerDir1, cornerDir2, cornerDir3, cornerDir4;
            bool smooth1, smooth2, smooth3, smooth4;
            segment1.CalculateCorner(segmentId1, true, start1, false, out cornerPos1, out cornerDir1, out smooth1);
            segment1.CalculateCorner(segmentId1, true, start1, true, out cornerPos2, out cornerDir2, out smooth2);
            bool start2 = (int)segment2.m_startNode == (int)nodeId;
            segment2.CalculateCorner(segmentId2, true, start2, true, out cornerPos3, out cornerDir3, out smooth3);
            segment2.CalculateCorner(segmentId2, true, start2, false, out cornerPos4, out cornerDir4, out smooth4);

            // Degenerate corners can produce NaN; refuse this patch instead of cooking
            // broken geometry (same guard as the segment bake).
            if (!DriveCommon.IsFinite(cornerPos1) || !DriveCommon.IsFinite(cornerPos2)
                || !DriveCommon.IsFinite(cornerPos3) || !DriveCommon.IsFinite(cornerPos4))
            {
                return false;
            }

            // Width-mismatch adjustment (the pair overload's vector3_1..3).
            Vector3 widthAdjust = (cornerPos4 - cornerPos3) * (info1.m_halfWidth / info2.m_halfWidth * 0.5f - 0.5f);
            Vector3 leftEnd = cornerPos3 - widthAdjust;
            Vector3 rightEnd = cornerPos4 + widthAdjust;

            Vector3 leftMid1, leftMid2, rightMid1, rightMid2;
            NetSegment.CalculateMiddlePoints(cornerPos1, -cornerDir1, leftEnd, -cornerDir3, true, true, out leftMid1, out leftMid2);
            NetSegment.CalculateMiddlePoints(cornerPos2, -cornerDir2, rightEnd, -cornerDir4, true, true, out rightMid1, out rightMid2);

            WarpPatch patch;
            patch.left0 = cornerPos1;
            patch.left1 = leftMid1;
            patch.left2 = leftMid2;
            patch.left3 = leftEnd;
            patch.right0 = cornerPos2;
            patch.right1 = rightMid1;
            patch.right2 = rightMid2;
            patch.right3 = rightEnd;
            patch.scaleX = 0.5f / info1.m_halfWidth;
            patch.scaleY = 1f / info1.m_segmentLength;
            if (!PatchIsFinite(patch)) return false;

            // Variant-selection flags (the pair draw block's flags1): the node's flags
            // plus collapsed state and the segment-1 orientation modifier.
            NetNode.FlagsLong variantFlags = nodeFlags;
            if (((segment1.m_flags | segment2.m_flags) & NetSegment.Flags.Collapsed) != NetSegment.Flags.None)
            {
                variantFlags |= NetNode.FlagsLong.Collapsed;
            }
            if ((int)segment1.m_startNode == (int)nodeId)
            {
                variantFlags |= (segment1.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None
                    ? NetNode.FlagsLong.OnSegmentStart : NetNode.FlagsLong.OnSegmentEnd;
            }
            else if ((int)segment1.m_endNode == (int)nodeId)
            {
                variantFlags |= (segment1.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None
                    ? NetNode.FlagsLong.OnSegmentEnd : NetNode.FlagsLong.OnSegmentStart;
            }

            NetInfo.Node[] variants = info1.m_nodes;
            if (variants == null || variants.Length == 0) return false;

            bool appended = false;
            for (int i = 0; i < variants.Length; i++)
            {
                NetInfo.Node variant = variants[i];
                if (variant == null || !variant.m_directConnect) continue;
                if (variant.m_layer == MapUtils.LAYER_UNDERGROUND) continue; // X-ray preview variant
                if (variant.m_connectGroup != NetInfo.ConnectGroup.None
                    && (variant.m_connectGroup & info2.m_connectGroup & NetInfo.ConnectGroup.AllGroups) == NetInfo.ConnectGroup.None)
                {
                    continue;
                }
                if (!variant.CheckFlags(variantFlags)) continue;
                if (!variant.CheckTags(nodeId, ref node, info2)) continue;

                if (AppendWarpedTemplate(vertices, triangles, variant.m_nodeMesh, patch, false))
                {
                    appended = true;
                }
            }

            return appended;
        }

        /// <summary>
        /// One "center" junction patch (RefreshJunctionData's centerPos overload,
        /// drawn with the shader's "full" warp). The patch spans from this segment's
        /// node-side corners towards the two neighboring segments found by the game's
        /// alignment search (segmentID1 / segmentID2). When both neighbors exist, the
        /// four edge fans go to their corners with pavement-driven bezier ratios; the
        /// CenterPos is the caller-computed center position. Otherwise the patch falls
        /// back to the end-cap fan construction. Variants come from this segment's
        /// NetInfo (the draw block reassigns `info` to buffer[segment3].Info) and must
        /// be non-directConnect.
        /// </summary>
        private static bool AppendJunctionCenterPatch(
            ushort nodeId, NetNode.FlagsLong nodeFlags, ref NetNode node,
            int segmentIndex, ushort segmentId, Vector3 centerPos,
            List<Vector3> vertices, List<int> triangles)
        {
            NetSegment[] segmentBuffer = Singleton<NetManager>.instance.m_segments.m_buffer;

            ref NetSegment nodeSegment = ref segmentBuffer[segmentId];
            NetInfo info1 = nodeSegment.Info;
            if (info1 == null) return false;
            if (info1.m_halfWidth <= 0f || info1.m_segmentLength <= 0f) return false;

            ItemClass connectionClass1 = info1.GetConnectionClass();
            Vector3 dir1 = (int)nodeId != (int)nodeSegment.m_startNode ? nodeSegment.m_endDirection : nodeSegment.m_startDirection;

            // Alignment search: the most-aligned and most-opposed compatible neighbors
            // on either side of this segment (the game's segmentID1 / segmentID2).
            // Note: this gate has no nodeConnectGroups clause (unlike the pair loop).
            float bestDot1 = -4f;
            float bestDot2 = -4f;
            ushort segmentID1 = 0;
            ushort segmentID2 = 0;
            for (int index = 0; index < 8; index++)
            {
                ushort other = node.GetSegment(index);
                if (other == 0 || other == segmentId) continue;
                ref NetSegment otherSegment = ref segmentBuffer[other];
                NetInfo info2 = otherSegment.Info;
                if (info2 == null) continue;
                ItemClass connectionClass2 = info2.GetConnectionClass();
                if (!(connectionClass1.m_service == connectionClass2.m_service
                    && (!info1.m_onlySameConnectionGroup && !info2.m_onlySameConnectionGroup
                        || (info1.m_connectGroup & info2.m_connectGroup) != NetInfo.ConnectGroup.None)))
                {
                    continue;
                }
                Vector3 dir2 = (int)nodeId != (int)otherSegment.m_startNode ? otherSegment.m_endDirection : otherSegment.m_startDirection;
                float dot = dir1.x * dir2.x + dir1.z * dir2.z;
                float cross = dir2.z * dir1.x - dir2.x * dir1.z;
                if (cross < 0f)
                {
                    if (dot > bestDot1)
                    {
                        bestDot1 = dot;
                        segmentID1 = other;
                    }
                    float opposed = -2f - dot;
                    if (opposed > bestDot2)
                    {
                        bestDot2 = opposed;
                        segmentID2 = other;
                    }
                }
                else
                {
                    if (dot > bestDot2)
                    {
                        bestDot2 = dot;
                        segmentID2 = other;
                    }
                    float opposed = -2f - dot;
                    if (opposed > bestDot1)
                    {
                        bestDot1 = opposed;
                        segmentID1 = other;
                    }
                }
            }

            bool start1 = (int)nodeSegment.m_startNode == (int)nodeId;
            Vector3 cornerPos1, cornerPos2, cornerDir1, cornerDir2;
            bool smooth;
            nodeSegment.CalculateCorner(segmentId, true, start1, false, out cornerPos1, out cornerDir1, out smooth);
            nodeSegment.CalculateCorner(segmentId, true, start1, true, out cornerPos2, out cornerDir2, out smooth);
            if (!DriveCommon.IsFinite(cornerPos1) || !DriveCommon.IsFinite(cornerPos2)) return false;

            FullWarpPatch patch;
            float pavement = info1.m_pavementWidth / info1.m_halfWidth * 0.5f;

            if (segmentID1 != 0 && segmentID2 != 0)
            {
                // Pavement-driven bezier ratios toward each neighbor, then the four
                // edge fans through the (ratio-adjusted) middle points.
                float x = pavement;
                float y = 1f;
                float startRatio1 = 0.3f;
                float endRatio1 = 0.3f;

                ref NetSegment segment3 = ref segmentBuffer[segmentID1];
                NetInfo info3 = segment3.Info;
                if (info3 == null) return false;
                bool start2 = (int)segment3.m_startNode == (int)nodeId;
                Vector3 cornerPos3, cornerPos4, cornerDir3, cornerDir4;
                segment3.CalculateCorner(segmentID1, true, start2, true, out cornerPos3, out cornerDir3, out smooth);
                segment3.CalculateCorner(segmentID1, true, start2, false, out cornerPos4, out cornerDir4, out smooth);
                float num6 = info3.m_pavementWidth / info3.m_halfWidth * 0.5f;
                if (bestDot1 > -0.5 && info1.m_pavementWidth > 0f)
                {
                    startRatio1 = Mathf.Clamp(startRatio1 * (2f * num6 / (x + num6)), 0.05f, 0.7f);
                    endRatio1 = Mathf.Clamp(endRatio1 * (2f * x / (x + num6)), 0.05f, 0.7f);
                }
                x = (x + num6) * 0.5f;
                y = 2f * info1.m_halfWidth / (info1.m_halfWidth + info3.m_halfWidth);

                float z = pavement;
                float w = 1f;
                float startRatio2 = 0.3f;
                float endRatio2 = 0.3f;

                ref NetSegment segment4 = ref segmentBuffer[segmentID2];
                NetInfo info4 = segment4.Info;
                if (info4 == null) return false;
                bool start3 = (int)segment4.m_startNode == (int)nodeId;
                Vector3 cornerPos5, cornerPos6, cornerDir5, cornerDir6;
                segment4.CalculateCorner(segmentID2, true, start3, true, out cornerPos5, out cornerDir5, out smooth);
                segment4.CalculateCorner(segmentID2, true, start3, false, out cornerPos6, out cornerDir6, out smooth);
                float num9 = info4.m_pavementWidth / info4.m_halfWidth * 0.5f;
                if (bestDot2 > -0.5 && info1.m_pavementWidth > 0f)
                {
                    startRatio2 = Mathf.Clamp(startRatio2 * (2f * num9 / (z + num9)), 0.05f, 0.7f);
                    endRatio2 = Mathf.Clamp(endRatio2 * (2f * z / (z + num9)), 0.05f, 0.7f);
                }
                z = (z + num9) * 0.5f;
                w = 2f * info1.m_halfWidth / (info1.m_halfWidth + info4.m_halfWidth);

                Vector3 mid1_1, mid2_1, mid1_2, mid2_2, mid1_3, mid2_3, mid1_4, mid2_4;
                NetSegment.CalculateMiddlePoints(cornerPos1, -cornerDir1, cornerPos3, -cornerDir3, true, true, startRatio1, endRatio1, out mid1_1, out mid2_1);
                NetSegment.CalculateMiddlePoints(cornerPos2, -cornerDir2, cornerPos4, -cornerDir4, true, true, startRatio1, endRatio1, out mid1_2, out mid2_2);
                NetSegment.CalculateMiddlePoints(cornerPos1, -cornerDir1, cornerPos5, -cornerDir5, true, true, startRatio2, endRatio2, out mid1_3, out mid2_3);
                NetSegment.CalculateMiddlePoints(cornerPos2, -cornerDir2, cornerPos6, -cornerDir6, true, true, startRatio2, endRatio2, out mid1_4, out mid2_4);

                patch.la0 = cornerPos1; patch.la1 = mid1_1; patch.la2 = mid2_1; patch.la3 = cornerPos3;
                patch.ra0 = cornerPos2; patch.ra1 = mid1_2; patch.ra2 = mid2_2; patch.ra3 = cornerPos4;
                patch.lb0 = cornerPos1; patch.lb1 = mid1_3; patch.lb2 = mid2_3; patch.lb3 = cornerPos5;
                patch.rb0 = cornerPos2; patch.rb1 = mid1_4; patch.rb2 = mid2_4; patch.rb3 = cornerPos6;

                patch.meshScale = new Vector4(0.5f / info1.m_halfWidth, 1f / info1.m_segmentLength, 0.5f - pavement, pavement);
                patch.sideScale = new Vector4(x, y, z, w);
                patch.centerPos = centerPos;
            }
            else
            {
                // No usable neighbor pair: end-cap fan construction, centered between
                // the two corners (y keeps the caller's value).
                float radius = info1.m_netAI.GetEndRadius() * 1.33333337f;
                patch.la0 = cornerPos1;
                patch.la1 = cornerPos1 - cornerDir1 * radius;
                patch.la2 = cornerPos2 - cornerDir2 * radius;
                patch.la3 = cornerPos2;
                patch.ra0 = cornerPos2;
                patch.ra1 = cornerPos2 + cornerDir2 * radius;
                patch.ra2 = cornerPos1 + cornerDir1 * radius;
                patch.ra3 = cornerPos1;
                patch.lb0 = cornerPos1;
                patch.lb1 = cornerPos1 + cornerDir1 * radius;
                patch.lb2 = cornerPos2 + cornerDir2 * radius;
                patch.lb3 = cornerPos2;
                patch.rb0 = cornerPos2;
                patch.rb1 = cornerPos2 - cornerDir2 * radius;
                patch.rb2 = cornerPos1 - cornerDir1 * radius;
                patch.rb3 = cornerPos1;
                patch.meshScale = new Vector4(0.5f / info1.m_halfWidth, 1f / info1.m_segmentLength, 0.5f - pavement, pavement);
                patch.sideScale = new Vector4(pavement, 1f, pavement, 1f);
                centerPos.x = (cornerPos1.x + cornerPos2.x) * 0.5f;
                centerPos.z = (cornerPos1.z + cornerPos2.z) * 0.5f;
                patch.centerPos = centerPos;
            }

            if (!FullPatchIsFinite(patch)) return false;

            // Variant-selection flags (the center draw block's flags2): the node's
            // flags, the collapsed fallback, and this segment's orientation.
            NetNode.FlagsLong flags2 = nodeFlags;
            if ((nodeSegment.m_flags & NetSegment.Flags.Collapsed) != NetSegment.Flags.None)
            {
                flags2 |= NetNode.FlagsLong.Collapsed;
            }
            else
            {
                // All other connected segments collapsed: fall back to the End flags.
                int connectedCount = 0;
                for (int index = 0; index < 8; index++)
                {
                    if (node.GetSegment(index) != 0) connectedCount++;
                }
                bool allOthersCollapsed = true;
                for (int index = 0; index < connectedCount; index++)
                {
                    if (index == segmentIndex) continue;
                    if ((segmentBuffer[node.GetSegment(index)].m_flags & NetSegment.Flags.Collapsed) == NetSegment.Flags.None)
                    {
                        allOthersCollapsed = false;
                        break;
                    }
                }
                if (allOthersCollapsed)
                {
                    flags2 = (flags2 & ~NetNode.FlagsLong.Junction) | NetNode.FlagsLong.End | NetNode.FlagsLong.Collapsed;
                }
            }
            if ((int)nodeSegment.m_startNode == (int)nodeId)
            {
                flags2 |= (nodeSegment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None
                    ? NetNode.FlagsLong.OnSegmentEnd : NetNode.FlagsLong.OnSegmentStart;
            }
            else if ((int)nodeSegment.m_endNode == (int)nodeId)
            {
                flags2 |= (nodeSegment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None
                    ? NetNode.FlagsLong.OnSegmentStart : NetNode.FlagsLong.OnSegmentEnd;
            }

            NetInfo.Node[] variants = info1.m_nodes;
            if (variants == null) return false;

            bool appended = false;
            for (int i = 0; i < variants.Length; i++)
            {
                NetInfo.Node variant = variants[i];
                if (variant == null || variant.m_directConnect) continue;
                if (variant.m_layer == MapUtils.LAYER_UNDERGROUND) continue; // X-ray preview variant
                if (!variant.CheckFlags(flags2)) continue;
                if (!variant.CheckTags(nodeId, ref node)) continue;

                if (AppendWarpedFullTemplate(vertices, triangles, variant.m_nodeMesh, patch))
                {
                    appended = true;
                }
            }

            return appended;
        }

        /// <summary>
        /// Bend (curve) node: the corner patch of RefreshBendData, baked through both
        /// the node prefab's segment templates (the RenderSegments bend path that
        /// draws the road surface through the curve) and the directConnect node
        /// variants (overlays).
        /// </summary>
        private static bool BuildBendNode(ushort nodeId, ref NetNode node, NetInfo info, List<Vector3> vertices, List<int> triangles)
        {
            if (info.m_halfWidth <= 0f || info.m_segmentLength <= 0f) return false;

            NetSegment[] segmentBuffer = Singleton<NetManager>.instance.m_segments.m_buffer;
            NetNode.FlagsLong nodeFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);

            // RefreshBendData's two-segment selection (first/second corner slots).
            Vector3 cornerPos1 = Vector3.zero, cornerPos2 = Vector3.zero, cornerPos3 = Vector3.zero, cornerPos4 = Vector3.zero;
            Vector3 cornerDir1 = Vector3.zero, cornerDir2 = Vector3.zero, cornerDir3 = Vector3.zero, cornerDir4 = Vector3.zero;
            bool smooth;
            bool firstClaimed = false;
            int segmentCount = 0;
            ushort firstSegmentId = 0;
            ushort secondSegmentId = 0;

            for (int index = 0; index < 8; index++)
            {
                ushort segmentId = node.GetSegment(index);
                if (segmentId == 0) continue;
                ref NetSegment segment = ref segmentBuffer[segmentId];
                bool isFirst = ++segmentCount == 1;
                bool start = (int)segment.m_startNode == (int)nodeId;
                bool inverted = (segment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None;
                if ((!isFirst && !firstClaimed) || (isFirst && start == inverted))
                {
                    segment.CalculateCorner(segmentId, true, start, false, out cornerPos1, out cornerDir1, out smooth);
                    segment.CalculateCorner(segmentId, true, start, true, out cornerPos2, out cornerDir2, out smooth);
                    firstClaimed = true;
                    firstSegmentId = segmentId;
                }
                else
                {
                    segment.CalculateCorner(segmentId, true, start, true, out cornerPos3, out cornerDir3, out smooth);
                    segment.CalculateCorner(segmentId, true, start, false, out cornerPos4, out cornerDir4, out smooth);
                    secondSegmentId = segmentId;
                }
            }

            if (firstSegmentId == 0 || secondSegmentId == 0) return false;
            if (!DriveCommon.IsFinite(cornerPos1) || !DriveCommon.IsFinite(cornerPos2)
                || !DriveCommon.IsFinite(cornerPos3) || !DriveCommon.IsFinite(cornerPos4))
            {
                return false;
            }

            Vector3 leftMid1, leftMid2, rightMid1, rightMid2;
            NetSegment.CalculateMiddlePoints(cornerPos1, -cornerDir1, cornerPos3, -cornerDir3, true, true, out leftMid1, out leftMid2);
            NetSegment.CalculateMiddlePoints(cornerPos2, -cornerDir2, cornerPos4, -cornerDir4, true, true, out rightMid1, out rightMid2);

            WarpPatch patch;
            patch.left0 = cornerPos1;
            patch.left1 = leftMid1;
            patch.left2 = leftMid2;
            patch.left3 = cornerPos3;
            patch.right0 = cornerPos2;
            patch.right1 = rightMid1;
            patch.right2 = rightMid2;
            patch.right3 = cornerPos4;
            patch.scaleX = 0.5f / info.m_halfWidth;
            patch.scaleY = 1f / info.m_segmentLength;
            if (!PatchIsFinite(patch)) return false;

            bool appended = false;

            // 1) The node prefab's segment templates (RenderSegments bend path): the
            //    bend flags aggregate the collapsed state of all connected segments.
            NetSegment.Flags bendFlags = info.m_netAI.GetBendFlags(nodeId, ref node);
            NetSegment.Flags2 eventFlags = info.m_netAI.GetEventFlags(nodeId, ref node);
            for (int i = 0; i < 8; i++)
            {
                ushort connectedId = node.GetSegment(i);
                if (connectedId != 0)
                {
                    bendFlags |= segmentBuffer[connectedId].m_flags & NetSegment.Flags.Collapsed;
                }
            }
            for (int e = 0; e < info.m_segments.Length; e++)
            {
                NetInfo.Segment entry = info.m_segments[e];
                bool turnAround;
                if (!entry.CheckFlags(bendFlags, eventFlags, out turnAround)) continue;
                if (entry.m_disableBendNodes) continue;
                if (entry.m_layer == MapUtils.LAYER_UNDERGROUND) continue; // X-ray preview variant

                Mesh template = entry.m_segmentMesh != null ? entry.m_segmentMesh : entry.m_mesh;
                if (AppendWarpedTemplate(vertices, triangles, template, patch, turnAround))
                {
                    appended = true;
                }
            }

            // 2) The directConnect node variants (bend draw block), selected with the
            //    node flags plus collapsed state and the first segment's orientation.
            ref NetSegment firstSegment = ref segmentBuffer[firstSegmentId];
            ref NetSegment secondSegment = ref segmentBuffer[secondSegmentId];
            NetNode.FlagsLong variantFlags = nodeFlags;
            if (((firstSegment.m_flags | secondSegment.m_flags) & NetSegment.Flags.Collapsed) != NetSegment.Flags.None)
            {
                variantFlags |= NetNode.FlagsLong.Collapsed;
            }
            if ((int)firstSegment.m_startNode == (int)nodeId)
            {
                variantFlags |= (firstSegment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None
                    ? NetNode.FlagsLong.OnSegmentStart : NetNode.FlagsLong.OnSegmentEnd;
            }
            else if ((int)firstSegment.m_endNode == (int)nodeId)
            {
                variantFlags |= (firstSegment.m_flags & NetSegment.Flags.Invert) != NetSegment.Flags.None
                    ? NetNode.FlagsLong.OnSegmentEnd : NetNode.FlagsLong.OnSegmentStart;
            }

            NetInfo.Node[] variants = info.m_nodes;
            if (variants != null)
            {
                for (int i = 0; i < variants.Length; i++)
                {
                    NetInfo.Node variant = variants[i];
                    if (variant == null || !variant.m_directConnect) continue;
                    if (variant.m_layer == MapUtils.LAYER_UNDERGROUND) continue; // X-ray preview variant
                    if (variant.m_connectGroup != NetInfo.ConnectGroup.None
                        && (variant.m_connectGroup & info.m_connectGroup & NetInfo.ConnectGroup.AllGroups) == NetInfo.ConnectGroup.None)
                    {
                        continue;
                    }
                    if (!variant.CheckFlags(variantFlags)) continue;

                    if (AppendWarpedTemplate(vertices, triangles, variant.m_nodeMesh, patch, false))
                    {
                        appended = true;
                    }
                }
            }

            return appended;
        }

        /// <summary>
        /// Dead-end (End) node: the end-cap patch of RefreshEndData. The reachable
        /// branch of that method builds four edge bezier fans from the last connected
        /// segment's node-side corners, offset by the end radius. NET_NODE nets draw
        /// it with the shader's "full" warp (all four fans plus the pavement-driven
        /// lateral remap and the CenterPos pull-in); direct-connect nets draw the same
        /// data with the basic warp, which consumes only the two A fans. All
        /// non-directConnect variants are drawn.
        /// </summary>
        private static bool BuildEndNode(ushort nodeId, ref NetNode node, NetInfo info, List<Vector3> vertices, List<int> triangles)
        {
            if (info.m_halfWidth <= 0f || info.m_segmentLength <= 0f) return false;

            // RefreshEndData's loop overwrites its corner state on every connected
            // segment (its `flag` branch is unreachable in the shipped code), so the
            // patch is built from the last connected segment.
            ushort segmentId = 0;
            for (int index = 0; index < 8; index++)
            {
                ushort connected = node.GetSegment(index);
                if (connected != 0) segmentId = connected;
            }
            if (segmentId == 0) return false;

            ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
            bool start = (int)segment.m_startNode == (int)nodeId;
            Vector3 cornerPos1, cornerPos2, cornerDir1, cornerDir2;
            bool smooth1, smooth2;
            segment.CalculateCorner(segmentId, true, start, false, out cornerPos1, out cornerDir1, out smooth1);
            segment.CalculateCorner(segmentId, true, start, true, out cornerPos2, out cornerDir2, out smooth2);

            if (!DriveCommon.IsFinite(cornerPos1) || !DriveCommon.IsFinite(cornerPos2)) return false;

            float radius = info.m_netAI.GetEndRadius() * 1.33333337f;
            float pavement = info.m_pavementWidth / info.m_halfWidth * 0.5f;

            // Variants: non-directConnect entries selected by the plain node flags
            // (the End draw block applies no tag or connect-group rules).
            NetNode.FlagsLong nodeFlags = NetNode.GetFlags(node.m_flags, node.m_flags2);
            NetInfo.Node[] variants = info.m_nodes;
            if (variants == null) return false;

            if (info.m_requireSegmentRenderers)
            {
                // Full warp: the A pair bulges one way, the B pair the other.
                FullWarpPatch patch;
                patch.la0 = cornerPos1;
                patch.la1 = cornerPos1 - cornerDir1 * radius;
                patch.la2 = cornerPos2 - cornerDir2 * radius;
                patch.la3 = cornerPos2;
                patch.ra0 = cornerPos2;
                patch.ra1 = cornerPos2 + cornerDir2 * radius;
                patch.ra2 = cornerPos1 + cornerDir1 * radius;
                patch.ra3 = cornerPos1;
                patch.lb0 = cornerPos1;
                patch.lb1 = cornerPos1 + cornerDir1 * radius;
                patch.lb2 = cornerPos2 + cornerDir2 * radius;
                patch.lb3 = cornerPos2;
                patch.rb0 = cornerPos2;
                patch.rb1 = cornerPos2 - cornerDir2 * radius;
                patch.rb2 = cornerPos1 - cornerDir1 * radius;
                patch.rb3 = cornerPos1;
                patch.meshScale = new Vector4(0.5f / info.m_halfWidth, 1f / info.m_segmentLength, 0.5f - pavement, pavement);
                patch.sideScale = new Vector4(pavement, 1f, pavement, 1f);
                patch.centerPos = node.m_position + new Vector3(0f, node.m_heightOffset * (1f / 64f), 0f);
                if (!FullPatchIsFinite(patch)) return false;

                bool appended = false;
                for (int i = 0; i < variants.Length; i++)
                {
                    NetInfo.Node variant = variants[i];
                    if (variant == null || variant.m_directConnect) continue;
                    if (variant.m_layer == MapUtils.LAYER_UNDERGROUND) continue; // X-ray preview variant
                    if (!variant.CheckFlags(nodeFlags)) continue;

                    if (AppendWarpedFullTemplate(vertices, triangles, variant.m_nodeMesh, patch))
                    {
                        appended = true;
                    }
                }
                return appended;
            }

            // Basic warp: only the two A fans are consumed.
            WarpPatch patchBasic;
            patchBasic.left0 = cornerPos1;
            patchBasic.left1 = cornerPos1 - cornerDir1 * radius;
            patchBasic.left2 = cornerPos2 - cornerDir2 * radius;
            patchBasic.left3 = cornerPos2;
            patchBasic.right0 = cornerPos2;
            patchBasic.right1 = cornerPos2 + cornerDir2 * radius;
            patchBasic.right2 = cornerPos1 + cornerDir1 * radius;
            patchBasic.right3 = cornerPos1;
            patchBasic.scaleX = 0.5f / info.m_halfWidth;
            patchBasic.scaleY = 1f / info.m_segmentLength;
            if (!PatchIsFinite(patchBasic)) return false;

            bool appendedBasic = false;
            for (int i = 0; i < variants.Length; i++)
            {
                NetInfo.Node variant = variants[i];
                if (variant == null || variant.m_directConnect) continue;
                if (!variant.CheckFlags(nodeFlags)) continue;

                if (AppendWarpedTemplate(vertices, triangles, variant.m_nodeMesh, patchBasic, false))
                {
                    appendedBasic = true;
                }
            }
            return appendedBasic;
        }

        /// <summary>
        /// Warp a template mesh across a patch with the basic warp variant and append
        /// it to the vertex / triangle lists. Returns false when the template is
        /// unusable (see TryReadTemplate). `mirror` applies the (u, v) -> (1-u, 1-v)
        /// turn-around mirror; it is a point reflection (orientation preserving), so
        /// the template index order is reused as-is (MeshCollider raycasts hit both
        /// sides anyway).
        /// </summary>
        /// <summary>
        /// Transition-segment discriminator: slope/transition nets carry Vehicle/Citizen
        /// flags == Transition, proper tunnel bores carry Underground, overground carries
        /// None. Underground wins, so a transition segment has Transition set and
        /// Underground clear on both flag sets.
        /// </summary>
        private static bool IsTransitionSegment(NetInfo info)
        {
            if (info == null) return false;
            Vehicle.Flags vFlags = info.m_setVehicleFlags;
            CitizenInstance.Flags cFlags = info.m_setCitizenFlags;
            if ((vFlags & Vehicle.Flags.Underground) != 0) return false;   // proper tunnel bore
            if ((cFlags & CitizenInstance.Flags.Underground) != 0) return false;
            return (vFlags & Vehicle.Flags.Transition) != 0
                || (cFlags & CitizenInstance.Flags.Transition) != 0;
        }

        /// <summary>
        /// Geometric filter for walls baked into the vanilla tunnel-slope (transition)
        /// templates that seal the road in the collider but are not drivable surface.
        /// Detected by geometry alone (no texture access); only runs for transition (slope)
        /// segments. Two independent rules - either drops a triangle whose face normal lies
        /// along +/-z (perfectly vertical, facing along the road):
        ///  1. Entrance band: anything within ~6 m of the -z (tunnel entrance) template end
        ///     whose x span crosses the road (the black entrance wall, always at -z because
        ///     this runs on the raw template before the turn-around mirror).
        ///  2. Grounded barrier (special case): anywhere on the template, a triangle wider
        ///     than 6 m, taller than 1 m and with a vertex at ground level (y within +/-1) -
        ///     a solid wall across the road the asset was never meant to be driven through
        ///     (e.g. the industry-road slope's full-height wall at z ~ -16).
        /// </summary>
        private static int[] FilterTransitionWalls(Vector3[] verts, int[] tris)
        {
            float zMin = float.MaxValue;
            for (int i = 0; i < verts.Length; i++)
            {
                float z = verts[i].z;
                if (z < zMin) zMin = z;
            }

            const float endBand = 6f;            // rule 1: entrance walls sit within this distance of the -z end
            const float minCross = 1f;           // rule 1: minimum x span to count as crossing the road
            const float barrierCross = 6f;       // rule 2: triangle must be wider than this
            const float barrierMinHeight = 1f;   // rule 2: triangle must be taller than this
            const float groundTolerance = 1f;    // rule 2: a vertex counts as ground level within this

            int triCount = tris.Length / 3;
            bool[] candidate = new bool[triCount];
            bool any = false;

            for (int t = 0; t < triCount; t++)
            {
                Vector3 a = verts[tris[t * 3]], b = verts[tris[t * 3 + 1]], c = verts[tris[t * 3 + 2]];
                Vector3 n = Vector3.Cross(b - a, c - a);
                float len = n.magnitude;
                if (len < 1e-6f) continue;
                n /= len;
                // walls of interest are perfectly vertical with the normal exactly along +/-z
                if (Mathf.Abs(n.z) <= 0.95f || Mathf.Abs(n.y) >= 0.05f) continue;   // not a vertical wall facing along the road

                float xspan = Mathf.Max(a.x, b.x, c.x) - Mathf.Min(a.x, b.x, c.x);
                bool drop = false;

                // Rule 1: the black entrance wall within the -z end band.
                float cz = (a.z + b.z + c.z) / 3f;
                if (cz < zMin + endBand && xspan >= minCross) drop = true;

                // Rule 2 (special case): a wide, tall, perfectly-vertical wall facing +/-z that
                // touches ground level anywhere on the template is a barrier the asset was never
                // meant to be driven through - drop it so vehicles pass.
                if (!drop && xspan > barrierCross)
                {
                    bool touchesGround = Mathf.Abs(a.y) <= groundTolerance
                        || Mathf.Abs(b.y) <= groundTolerance
                        || Mathf.Abs(c.y) <= groundTolerance;
                    float ymin = Mathf.Min(a.y, b.y, c.y);
                    float ymax = Mathf.Max(a.y, b.y, c.y);
                    if (touchesGround && ymax - ymin > barrierMinHeight) drop = true;
                }

                if (drop)
                {
                    candidate[t] = true;
                    any = true;
                }
            }

            if (!any) return tris;   // nothing to drop

            List<int> kept = new List<int>(tris.Length);
            for (int t = 0; t < triCount; t++)
            {
                if (candidate[t]) continue;
                kept.Add(tris[t * 3]);
                kept.Add(tris[t * 3 + 1]);
                kept.Add(tris[t * 3 + 2]);
            }
            return kept.ToArray();
        }

        private static bool AppendWarpedTemplate(List<Vector3> vertices, List<int> triangles, Mesh template, WarpPatch patch, bool mirror, bool filterWalls = false)
        {
            Vector3[] templateVerts;
            int[] templateTris;
            if (!TryReadTemplate(template, out templateVerts, out templateTris)) return false;
            if (filterWalls) templateTris = FilterTransitionWalls(templateVerts, templateTris);

            int vertexOffset = vertices.Count;
            for (int i = 0; i < templateVerts.Length; i++)
            {
                Vector3 templatePos = templateVerts[i];
                float u = templatePos.x * patch.scaleX + 0.5f;
                float v = templatePos.z * patch.scaleY + 0.5f;
                if (mirror)
                {
                    u = 1f - u;
                    v = 1f - v;
                }

                Vector3 left = Bezier4(patch.left0, patch.left1, patch.left2, patch.left3, v);
                Vector3 right = Bezier4(patch.right0, patch.right1, patch.right2, patch.right3, v);
                Vector3 warped = left + u * (right - left);
                warped.y += templatePos.y;   // template height profile (curb / skirt / crown)
                vertices.Add(warped);
            }

            for (int i = 0; i < templateTris.Length; i++)
            {
                triangles.Add(vertexOffset + templateTris[i]);
            }

            return true;
        }

        private static bool PatchIsFinite(WarpPatch patch)
        {
            return DriveCommon.IsFinite(patch.left0) && DriveCommon.IsFinite(patch.left1)
                && DriveCommon.IsFinite(patch.left2) && DriveCommon.IsFinite(patch.left3)
                && DriveCommon.IsFinite(patch.right0) && DriveCommon.IsFinite(patch.right1)
                && DriveCommon.IsFinite(patch.right2) && DriveCommon.IsFinite(patch.right3);
        }

        /// <summary>
        /// A patch for the shader's "full" (NET_NODE) warp: four edge bezier fans (the
        /// A pair and the B pair), the pavement-driven MeshScale / SideScale vectors,
        /// and the CenterPos pull-in point. All control points and CenterPos are
        /// absolute (world space); the game feeds them as node-relative matrices plus
        /// a node-relative CenterPos, which cancels out.
        /// </summary>
        private struct FullWarpPatch
        {
            public Vector3 la0, la1, la2, la3;
            public Vector3 ra0, ra1, ra2, ra3;
            public Vector3 lb0, lb1, lb2, lb3;
            public Vector3 rb0, rb1, rb2, rb3;
            public Vector4 meshScale;
            public Vector4 sideScale;
            public Vector3 centerPos;
        }

        private static bool FullPatchIsFinite(FullWarpPatch patch)
        {
            return DriveCommon.IsFinite(patch.la0) && DriveCommon.IsFinite(patch.la1)
                && DriveCommon.IsFinite(patch.la2) && DriveCommon.IsFinite(patch.la3)
                && DriveCommon.IsFinite(patch.ra0) && DriveCommon.IsFinite(patch.ra1)
                && DriveCommon.IsFinite(patch.ra2) && DriveCommon.IsFinite(patch.ra3)
                && DriveCommon.IsFinite(patch.lb0) && DriveCommon.IsFinite(patch.lb1)
                && DriveCommon.IsFinite(patch.lb2) && DriveCommon.IsFinite(patch.lb3)
                && DriveCommon.IsFinite(patch.rb0) && DriveCommon.IsFinite(patch.rb1)
                && DriveCommon.IsFinite(patch.rb2) && DriveCommon.IsFinite(patch.rb3)
                && DriveCommon.IsFinite(patch.centerPos);
        }

        /// <summary>
        /// Warp a node template mesh with the shader's "full" (NET_NODE) variant and
        /// append it to the vertex / triangle lists. Decoded from the compiled shader:
        ///   - the edge beziers are evaluated at half the longitudinal parameter
        ///     (w = v / 2) with the standard cubic basis;
        ///   - the A and B edge fans are blended across the template's x axis with a
        ///     smoothstep s = t*t*(3-2t), t = clamp((x+1)/2, 0, 1);
        ///   - the lateral coordinate is remapped by the pavement-driven MeshScale /
        ///     SideScale vectors (this is what closes the cap: u collapses towards the
        ///     center line as v goes to 0);
        ///   - the result is pulled towards CenterPos by k = clamp(5*(w - |s-0.5| -
        ///     0.3), 0, 1) with a smoothstep ramp.
        /// The template index order is reused as-is (these paths never mirror).
        /// </summary>
        private static bool AppendWarpedFullTemplate(List<Vector3> vertices, List<int> triangles, Mesh template, FullWarpPatch patch)
        {
            Vector3[] templateVerts;
            int[] templateTris;
            if (!TryReadTemplate(template, out templateVerts, out templateTris)) return false;

            float msx = patch.meshScale.x;
            float msy = patch.meshScale.y;
            float msz = patch.meshScale.z;
            float msw = patch.meshScale.w;
            float ssx = patch.sideScale.x;
            float ssy = patch.sideScale.y;
            float ssz = patch.sideScale.z;
            float ssw = patch.sideScale.w;
            Vector3 centerPos = patch.centerPos;

            int vertexOffset = vertices.Count;
            for (int i = 0; i < templateVerts.Length; i++)
            {
                Vector3 templatePos = templateVerts[i];
                float x = templatePos.x;
                float y = templatePos.y;
                float v = templatePos.z * msy + 0.5f;
                float w = v * 0.5f;

                Vector3 leftA = Bezier4(patch.la0, patch.la1, patch.la2, patch.la3, w);
                Vector3 rightA = Bezier4(patch.ra0, patch.ra1, patch.ra2, patch.ra3, w);
                Vector3 leftB = Bezier4(patch.lb0, patch.lb1, patch.lb2, patch.lb3, w);
                Vector3 rightB = Bezier4(patch.rb0, patch.rb1, patch.rb2, patch.rb3, w);

                // A/B fan blend across the template's x axis.
                float t = Mathf.Clamp((x + 1f) * 0.5f, 0f, 1f);
                float s = t * t * (3f - 2f * t);
                Vector3 right = rightA + s * (rightB - rightA);
                Vector3 left = leftA + s * (leftB - leftA);

                // Lateral (u) remap. The epsilon guards stand in for the GPU's
                // divide-by-zero behavior on degenerate pavement widths.
                float xs = x * msx;
                float absXs = Mathf.Abs(xs);
                float c1 = Mathf.Clamp(absXs / Mathf.Max(msz, 1e-6f), 0f, 1f);
                float c2 = Mathf.Clamp((absXs - msz) / Mathf.Max(msw, 1e-6f), 0f, 1f);
                float c3 = Mathf.Clamp(absXs - 0.5f, 0f, 1f);
                float sideY = ssx + (x >= 0f ? ssz - ssx : 0f);
                float sideZ = ssy + (y >= -0.31f ? ssw - ssy : 0f);
                float blend = c1 * (0.5f - sideY) + c2 * sideY + c3 * sideZ - absXs;
                float signed = x > 0f ? 1f : (x < 0f ? -1f : 0f);
                float u = signed * (v * v * blend + absXs) + 0.5f;

                Vector3 warped = left + u * (right - left);

                // Pull towards the center point in the cap region.
                float k = Mathf.Clamp(5f * (w - Mathf.Abs(s - 0.5f) - 0.3f), 0f, 1f);
                float kf = k * k * (3f - 2f * k);
                warped = warped + kf * (centerPos - warped);

                warped.y += y;   // template height profile (curb / skirt / crown)
                vertices.Add(warped);
            }

            for (int i = 0; i < templateTris.Length; i++)
            {
                triangles.Add(vertexOffset + templateTris[i]);
            }

            return true;
        }

        /// <summary>
        /// Assign a cache mesh to a free node slot. Bakes into the cache on demand
        /// (node created after the pre-bake pass) and rebuilds in place when the
        /// cached signature no longer matches (map changed mid-drive).
        /// </summary>
        private bool TryAssignNodeSlot(ColliderSlot slot, ushort nodeId, ref NetNode node)
        {
            if (m_nodeCacheMeshes == null)
            {
                // Safety net: the pre-bake failed earlier; build the cache lazily so
                // nodes still get colliders instead of throwing.
                m_nodeCacheMeshes = new Dictionary<ushort, Mesh>();
                m_nodeCacheSignatures = new Dictionary<ushort, NodeSignature>();
            }

            Mesh cached;
            if (!m_nodeCacheMeshes.TryGetValue(nodeId, out cached))
            {
                cached = new Mesh { name = "NodeCachedMesh" + nodeId };
                if (!BuildNodeMesh(nodeId, cached))
                {
                    Object.Destroy(cached);
                    return false;
                }
                m_nodeCacheMeshes.Add(nodeId, cached);
            }

            NodeSignature sig;
            m_nodeCacheSignatures.TryGetValue(nodeId, out sig);
            if (!NodeSignatureMatches(sig, nodeId))
            {
                if (!BuildNodeMesh(nodeId, cached))
                {
                    EvictNodeCacheEntry(nodeId);
                    return false;
                }
                m_nodeCacheSignatures[nodeId] = CaptureNodeSignature(nodeId);
            }

            slot.mesh = cached;
            slot.id = nodeId;
            slot.collider.sharedMesh = cached;
            slot.gameObject.SetActive(true);
            return true;
        }

        /// <summary>
        /// Rebuild the cached mesh of an active node slot after its signature changed.
        /// Returns false (and evicts the cache entry) when the geometry became unusable.
        /// </summary>
        private bool RebuildNodeSlot(ColliderSlot slot)
        {
            Mesh mesh = slot.mesh;
            if (mesh == null || !BuildNodeMesh(slot.id, mesh))
            {
                EvictNodeCacheEntry(slot.id);
                return false;
            }

            m_nodeCacheSignatures[slot.id] = CaptureNodeSignature(slot.id);
            return true;
        }

        /// <summary>
        /// Remove a node cache entry and its mesh. Any slot still referencing the mesh
        /// is released first so no slot ever points at a destroyed mesh.
        /// </summary>
        private void EvictNodeCacheEntry(ushort nodeId)
        {
            if (m_nodeSlots != null)
            {
                for (int i = 0; i < NUM_NODE_COLLIDERS; i++)
                {
                    ColliderSlot slot = m_nodeSlots[i];
                    if (slot != null && slot.id == nodeId)
                    {
                        slot.mesh = null;
                        ReleaseSlot(slot);
                    }
                }
            }

            Mesh mesh;
            if (m_nodeCacheMeshes != null && m_nodeCacheMeshes.TryGetValue(nodeId, out mesh) && mesh != null)
            {
                Object.Destroy(mesh);
            }
            if (m_nodeCacheMeshes != null) m_nodeCacheMeshes.Remove(nodeId);
            if (m_nodeCacheSignatures != null) m_nodeCacheSignatures.Remove(nodeId);
        }

        private static NodeSignature CaptureNodeSignature(ushort nodeId)
        {
            NetNode[] nodeBuffer = Singleton<NetManager>.instance.m_nodes.m_buffer;
            NetSegment[] segmentBuffer = Singleton<NetManager>.instance.m_segments.m_buffer;
            ref NetNode node = ref nodeBuffer[nodeId];

            NodeSignature sig;
            sig.info = node.Info;
            sig.buildIndex = node.m_buildIndex;
            sig.position = node.m_position;
            sig.flags = node.m_flags;
            sig.flags2 = node.m_flags2;
            sig.heightOffset = node.m_heightOffset;
            sig.connections = new ConnectionSignature[8];

            for (int i = 0; i < 8; i++)
            {
                ushort segmentId = node.GetSegment(i);
                ConnectionSignature connection;
                connection.segmentId = segmentId;
                if (segmentId != 0)
                {
                    ref NetSegment segment = ref segmentBuffer[segmentId];
                    connection.buildIndex = segment.m_buildIndex;
                    connection.modifiedIndex = segment.m_modifiedIndex;
                    connection.info = segment.Info;
                    connection.flags = segment.m_flags;
                    connection.startPos = nodeBuffer[segment.m_startNode].m_position;
                    connection.endPos = nodeBuffer[segment.m_endNode].m_position;
                }
                else
                {
                    connection.buildIndex = 0u;
                    connection.modifiedIndex = 0u;
                    connection.info = null;
                    connection.flags = NetSegment.Flags.None;
                    connection.startPos = Vector3.zero;
                    connection.endPos = Vector3.zero;
                }
                sig.connections[i] = connection;
            }

            return sig;
        }

        private static bool NodeSignatureMatches(NodeSignature sig, ushort nodeId)
        {
            NetNode[] nodeBuffer = Singleton<NetManager>.instance.m_nodes.m_buffer;
            ref NetNode node = ref nodeBuffer[nodeId];

            if (sig.info != node.Info
                || sig.buildIndex != node.m_buildIndex
                || sig.position != node.m_position
                || sig.flags != node.m_flags
                || sig.flags2 != node.m_flags2
                || sig.heightOffset != node.m_heightOffset)
            {
                return false;
            }

            ConnectionSignature[] connections = sig.connections;
            if (connections == null) return false;

            NetSegment[] segmentBuffer = Singleton<NetManager>.instance.m_segments.m_buffer;
            for (int i = 0; i < 8; i++)
            {
                ushort segmentId = node.GetSegment(i);
                ConnectionSignature connection = connections[i];
                if (connection.segmentId != segmentId) return false;
                if (segmentId == 0) continue;

                ref NetSegment segment = ref segmentBuffer[segmentId];
                if (connection.buildIndex != segment.m_buildIndex
                    || connection.modifiedIndex != segment.m_modifiedIndex
                    || connection.info != segment.Info
                    || connection.flags != segment.m_flags)
                {
                    return false;
                }
                if (connection.startPos != nodeBuffer[segment.m_startNode].m_position
                    || connection.endPos != nodeBuffer[segment.m_endNode].m_position)
                {
                    return false;
                }
            }

            return true;
        }

        private static float GetNodeDistanceSqr(ushort nodeId, Vector3 position)
        {
            ref NetNode node = ref Singleton<NetManager>.instance.m_nodes.m_buffer[nodeId];
            return (node.m_position - position).sqrMagnitude;
        }

        /// <summary>
        /// Bakes every trackable node that is not yet in the cache into the node
        /// cache (same buffer-scan pattern as BakeMissingSegments: IDs come from a
        /// recycled slot pool, so valid live IDs are 1..m_size-1). Returns the number
        /// of newly baked nodes; skipped counts non-trackable slots and failed bakes.
        /// </summary>
        private int BakeMissingNodes(out int skipped)
        {
            NetManager netManager = Singleton<NetManager>.instance;
            NetNode[] buffer = netManager.m_nodes.m_buffer;
            int limit = (int)netManager.m_nodes.m_size;
            if (limit > buffer.Length) limit = buffer.Length;

            int built = 0;
            skipped = 0;

            for (int i = 1; i < limit; i++)
            {
                ushort nodeId = (ushort)i;
                if (!IsTrackableNode(nodeId))
                {
                    skipped++;
                    continue;
                }

                if (m_nodeCacheMeshes.ContainsKey(nodeId)) continue;

                Mesh mesh = new Mesh { name = "NodeCachedMesh" + nodeId };
                if (BuildNodeMesh(nodeId, mesh))
                {
                    m_nodeCacheMeshes.Add(nodeId, mesh);
                    m_nodeCacheSignatures.Add(nodeId, CaptureNodeSignature(nodeId));
                    built++;
                }
                else
                {
                    Object.DestroyImmediate(mesh);
                    skipped++;
                }
            }

            return built;
        }

        /// <summary>
        /// Full refresh of the node cache against the current map state (the node-side
        /// equivalent of ValidateCache): evict entries whose node is gone or no longer
        /// trackable, re-bake entries whose geometry signature changed, and bake any
        /// trackable node that is missing from the cache.
        /// </summary>
        private void ValidateNodeCache()
        {
            if (m_nodeCacheMeshes == null) return;

            int unchanged = 0;
            int rebuilt = 0;
            int evicted = 0;
            List<ushort> evictList = new List<ushort>(16);
            List<ushort> rebuildList = new List<ushort>(16);

            foreach (KeyValuePair<ushort, Mesh> entry in m_nodeCacheMeshes)
            {
                ushort nodeId = entry.Key;
                if (!IsTrackableNode(nodeId))
                {
                    evictList.Add(nodeId);
                    continue;
                }

                NodeSignature sig;
                m_nodeCacheSignatures.TryGetValue(nodeId, out sig);
                if (!NodeSignatureMatches(sig, nodeId))
                {
                    rebuildList.Add(nodeId);
                }
                else
                {
                    unchanged++;
                }
            }

            foreach (ushort nodeId in evictList)
            {
                EvictNodeCacheEntry(nodeId);
                evicted++;
            }

            foreach (ushort nodeId in rebuildList)
            {
                Mesh mesh;
                if (!m_nodeCacheMeshes.TryGetValue(nodeId, out mesh)) continue;

                if (BuildNodeMesh(nodeId, mesh))
                {
                    m_nodeCacheSignatures[nodeId] = CaptureNodeSignature(nodeId);
                    rebuilt++;
                }
                else
                {
                    // Geometry became unusable (e.g. node demolished): evict it.
                    EvictNodeCacheEntry(nodeId);
                    evicted++;
                }
            }

            int skippedNew;
            int bakedNew = BakeMissingNodes(out skippedNew);

            Logging.Message(string.Format("[RoadColliders] Node cache: {0} unchanged, {1} rebuilt, {2} evicted, {3} new (cache size {4}).",
                unchanged, rebuilt, evicted, bakedNew, m_nodeCacheMeshes.Count));
        }

        /// <summary>
        /// Draws the warped collision mesh wireframe (yellow) for every active node
        /// collider, so the generated geometry can be compared against the rendered
        /// intersections. Gated by the Detailed Logging setting.
        /// </summary>
        private void DrawDebugNodeColliders()
        {
            if (m_nodeSlots == null) return;
            for (int i = 0; i < NUM_NODE_COLLIDERS; i++)
            {
                ColliderSlot slot = m_nodeSlots[i];
                if (slot.id == 0 || slot.mesh == null) continue;
                DebugHelper.DrawDebugMesh(slot.mesh, Color.yellow);
            }
        }
    }
}