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
    /// Intersections (nodes) are not covered - junction areas fall back to the
    /// analytic lane/node sampling in MapUtils.CalculateHeight.
    /// </summary>
    public class RoadColliders
    {
        private class RoadColliderSlot
        {
            public GameObject gameObject;
            public MeshCollider collider;

            /// <summary>Cache-owned mesh currently assigned to this slot (never destroyed here).</summary>
            public Mesh mesh;

            /// <summary>Owning segment, 0 when the slot is free.</summary>
            public ushort segmentId;

            /// <summary>Geometry state at the time the slot's mesh was last baked.</summary>
            public SegmentSignature signature;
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
        }

        /// <summary>
        /// Full-map baked-mesh cache, keyed by segment ID. Owned by this instance, so
        /// it survives StopDriving / StartDriving for the whole map load.
        /// </summary>
        private Dictionary<ushort, Mesh> m_cacheMeshes;
        private Dictionary<ushort, SegmentSignature> m_cacheSignatures;

        private RoadColliderSlot[] m_slots;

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

                if (!SignatureMatches(slot.signature, ref segment))
                {
                    if (!RebuildSlot(slot, ref segment))
                    {
                        m_geometrylessSegments[slot.segmentId] = CaptureSignature(ref segment);
                        ReleaseSlot(slot);
                    }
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

            ScanAndAssign(vehiclePosition);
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

                ref NetSegment segment = ref Singleton<NetManager>.instance.m_segments.m_buffer[segmentId];
                if (!TryAssignSlot(freeSlot, segmentId, ref segment))
                {
                    // No renderable segment geometry (e.g. unreadable template mesh):
                    // remember it, stamped with the signature it failed under, so the
                    // scan does not retry it while nothing has changed.
                    m_geometrylessSegments[segmentId] = CaptureSignature(ref segment);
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
            if (SignatureMatches(stored, ref segment))
            {
                return true;
            }

            // Stale record (ID reused or segment edited): drop it and allow a retry.
            m_geometrylessSegments.Remove(segmentId);
            return false;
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
        private bool TryAssignSlot(RoadColliderSlot slot, ushort segmentId, ref NetSegment segment)
        {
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
            if (!SignatureMatches(sig, ref segment))
            {
                if (!BuildSegmentMesh(segmentId, cached))
                {
                    EvictCacheEntry(segmentId);
                    return false;
                }
            }

            slot.signature = CaptureSignature(ref segment);
            m_cacheSignatures[segmentId] = slot.signature;
            slot.mesh = cached;
            slot.segmentId = segmentId;
            slot.collider.sharedMesh = cached;
            slot.gameObject.SetActive(true);
            return true;
        }

        /// <summary>
        /// Rebuild the cached mesh of an active slot after its signature changed.
        /// Returns false (and evicts the cache entry) when the geometry became unusable.
        /// </summary>
        private bool RebuildSlot(RoadColliderSlot slot, ref NetSegment segment)
        {
            Mesh mesh = slot.mesh;
            if (mesh == null || !BuildSegmentMesh(slot.segmentId, mesh))
            {
                EvictCacheEntry(slot.segmentId);
                return false;
            }

            slot.signature = CaptureSignature(ref segment);
            m_cacheSignatures[slot.segmentId] = slot.signature;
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
                    RoadColliderSlot slot = m_slots[i];
                    if (slot != null && slot.segmentId == segmentId)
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

        private static SegmentSignature CaptureSignature(ref NetSegment segment)
        {
            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            SegmentSignature sig;
            sig.info = segment.Info;
            sig.buildIndex = segment.m_buildIndex;
            sig.modifiedIndex = segment.m_modifiedIndex;
            sig.startNode = segment.m_startNode;
            sig.endNode = segment.m_endNode;
            sig.flags = segment.m_flags;
            sig.flags2 = segment.m_flags2;
            sig.startNodePos = nodes[segment.m_startNode].m_position;
            sig.endNodePos = nodes[segment.m_endNode].m_position;
            return sig;
        }

        private static bool SignatureMatches(SegmentSignature sig, ref NetSegment segment)
        {
            NetNode[] nodes = Singleton<NetManager>.instance.m_nodes.m_buffer;
            return sig.info == segment.Info
                && sig.buildIndex == segment.m_buildIndex
                && sig.modifiedIndex == segment.m_modifiedIndex
                && sig.startNode == segment.m_startNode
                && sig.endNode == segment.m_endNode
                && sig.flags == segment.m_flags
                && sig.flags2 == segment.m_flags2
                && sig.startNodePos == nodes[segment.m_startNode].m_position
                && sig.endNodePos == nodes[segment.m_endNode].m_position;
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
                    RoadColliderSlot slot = m_slots[i];
                    if (slot == null) continue;
                    if (slot.gameObject != null) Object.Destroy(slot.gameObject);
                    m_slots[i] = null;
                }
                m_slots = null;
            }

            if (m_cacheMeshes != null)
            {
                foreach (KeyValuePair<ushort, Mesh> entry in m_cacheMeshes)
                {
                    if (entry.Value != null) Object.Destroy(entry.Value);
                }
                m_cacheMeshes.Clear();
                m_cacheMeshes = null;
            }
            if (m_cacheSignatures != null)
            {
                m_cacheSignatures.Clear();
                m_cacheSignatures = null;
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

            try
            {
                System.Diagnostics.Stopwatch watch = System.Diagnostics.Stopwatch.StartNew();
                int skipped;
                int built = BakeMissingSegments(out skipped);
                watch.Stop();

                long totalVertices = 0;
                long totalTriangles = 0;
                foreach (KeyValuePair<ushort, Mesh> entry in m_cacheMeshes)
                {
                    totalVertices += entry.Value.vertexCount;
                    totalTriangles += entry.Value.triangles.Length;
                }

                NetSegment[] buffer = netManager.m_segments.m_buffer;
                int limit = (int)netManager.m_segments.m_size;
                if (limit > buffer.Length) limit = buffer.Length;

                long estimatedBytes = totalVertices * 12L + totalTriangles * 4L;
                Logging.Message(string.Format("[RoadColliders] Prebake: baked {0} / {1} segments ({2} skipped) in {3:F1} ms.",
                    built, limit - 1, skipped, watch.Elapsed.TotalMilliseconds));
                Logging.Message(string.Format("[RoadColliders] Prebake: cache ~{0:F2} MB estimated ({1} verts, {2} tris).",
                    estimatedBytes / (1024.0 * 1024.0), totalVertices, totalTriangles));
                return true;
            }
            catch (System.Exception exception)
            {
                // Roll the partial cache back so the state is consistent: the first
                // drive start then retries the full bake instead of validating a
                // half-built cache.
                Logging.Error("[RoadColliders] Prebake failed, cache discarded: ", exception.Message, " | ", exception.StackTrace);

                if (m_cacheMeshes != null)
                {
                    foreach (KeyValuePair<ushort, Mesh> entry in m_cacheMeshes)
                    {
                        if (entry.Value != null) Object.Destroy(entry.Value);
                    }
                    m_cacheMeshes.Clear();
                    m_cacheMeshes = null;
                }
                if (m_cacheSignatures != null)
                {
                    m_cacheSignatures.Clear();
                    m_cacheSignatures = null;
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
                    m_cacheSignatures.Add(segmentId, CaptureSignature(ref segment));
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
                    if (!SignatureMatches(sig, ref segment))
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
                        m_cacheSignatures[segmentId] = CaptureSignature(ref segment);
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
    }
}