using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealShipIcons
{
    /// <summary>
    /// Flight-scene scheduler: decides when each loaded vessel gets photographed.
    ///  - at most one photo per 0.25 s, so the cost is spread out and tiny;
    ///  - a vessel is photographed soon after it first loads, soon after it changes (staging, docking,
    ///    parts lost, ...), and again every refreshSeconds so deployed panels, gear, etc. show up;
    ///  - everything loaded is photographed once more when the flight scene is left, and when a
    ///    vessel is about to be packed (the last moment its parts exist).
    /// </summary>
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class VesselCapturer : MonoBehaviour
    {
        private const float SettleSeconds = 1f;      // let freshly loaded models finish setting up
        private const float ScanInterval = 0.25f;

        private readonly Dictionary<Guid, float> firstSeen = new Dictionary<Guid, float>();
        private readonly Dictionary<Guid, float> lastCapture = new Dictionary<Guid, float>();
        private readonly Dictionary<Guid, float> urgentAt = new Dictionary<Guid, float>();

        private static readonly List<Guid> pendingRefresh = new List<Guid>();

        /// <summary>Makes one loaded vessel be photographed again soon (its camera setup changed).</summary>
        public static void RequestRefresh(Guid id)
        {
            if (!pendingRefresh.Contains(id)) pendingRefresh.Add(id);
        }

        private static int refreshGeneration;
        private int seenGeneration;

        /// <summary>Makes every loaded vessel be photographed again, one after another.</summary>
        public static void RequestRefreshAll()
        {
            refreshGeneration++;
        }

        private float nextScan;
        private float nextAnim;
        private bool wasMap;
        private bool leaving;
        private bool warnedFailure;

        private void Start()
        {
            Settings.EnsureLoaded();
            GameEvents.onVesselWasModified.Add(OnVesselModified);
            GameEvents.onVesselGoOnRails.Add(OnVesselGoOnRails);
            GameEvents.onGameSceneLoadRequested.Add(OnSceneLoadRequested);
        }

        private void OnDestroy()
        {
            GameEvents.onVesselWasModified.Remove(OnVesselModified);
            GameEvents.onVesselGoOnRails.Remove(OnVesselGoOnRails);
            GameEvents.onGameSceneLoadRequested.Remove(OnSceneLoadRequested);
            IconCache.FlushDirty(true);
        }

        private void Update()
        {
            if (!Settings.Enabled) return;
            float now = Time.realtimeSinceStartup;
            bool map = MapView.MapIsEnabled;
            if (map && !wasMap && FlightGlobals.ActiveVessel != null)
            {
                // entering the map: make sure the flown vessel's icon is up to date right now, not at the next refresh
                urgentAt[FlightGlobals.ActiveVessel.id] = now;
                nextScan = 0f;
            }
            wasMap = map;

            if (pendingRefresh.Count > 0)
            {
                for (int i = 0; i < pendingRefresh.Count; i++) urgentAt[pendingRefresh[i]] = now;
                pendingRefresh.Clear();
                nextScan = 0f;
            }
            if (Settings.Animated && !leaving && map && now >= nextThrustCheck) CheckThrust(now);
            if (Settings.Animated && !leaving && now >= nextAnim) AnimateActive(now);
            if (leaving || now < nextScan) return;
            nextScan = now + ScanInterval;

            if (!FlightGlobals.ready) return;
            List<Vessel> vessels = FlightGlobals.Vessels;
            if (vessels == null) return;

            if (seenGeneration != refreshGeneration)
            {
                seenGeneration = refreshGeneration;
                lastCapture.Clear();
                urgentAt.Clear();
            }

            Vessel pick = null;
            float best = 0f;
            for (int i = 0; i < vessels.Count; i++)
            {
                Vessel v = vessels[i];
                if (!Eligible(v)) continue;
                float score = Score(v, now);
                if (score > best)
                {
                    best = score;
                    pick = v;
                }
            }

            if (pick != null) Capture(pick, now);
            IconCache.FlushDirty(false);
        }

        /// <summary>
        /// Live view: while the map is open, re-photograph the flown vessel several times a second so rotating
        /// parts and engine exhausts move. Only this one vessel is rendered (rendering is the cost; keeping the
        /// other vessels' pictures costs only memory), and the crop of its last full photo is reused so the
        /// icon does not jump around.
        /// </summary>
        private int animStable;

        // Engine exhaust only exists in the quick repeat photos if it was there during the last full photo, so a full
        // photo is requested shortly after the flown vessel's engines start or stop.
        private float nextThrustCheck;
        private float lastThrustPhoto = -100f;
        private Guid thrustId;
        private bool wasThrusting;

        private static bool IsThrusting(Vessel v)
        {
            if (v == null || v.parts == null) return false;
            for (int i = 0; i < v.parts.Count; i++)
            {
                Part p = v.parts[i];
                if (p == null || p.Modules == null) continue;
                for (int m = 0; m < p.Modules.Count; m++)
                {
                    ModuleEngines e = p.Modules[m] as ModuleEngines;
                    if (e != null && e.EngineIgnited && e.finalThrust > 0.01f) return true;
                }
            }
            return false;
        }

        private void CheckThrust(float now)
        {
            nextThrustCheck = now + 0.2f;
            Vessel v = FlightGlobals.ActiveVessel;
            if (!FlightGlobals.ready || v == null || !Eligible(v)) return;
            bool t = IsThrusting(v);
            if (thrustId != v.id) { thrustId = v.id; wasThrusting = t; return; }
            if (t == wasThrusting) return;
            wasThrusting = t;
            if (!t || now - lastThrustPhoto < 1.5f) return;      // engines stopping: the exhaust already vanishes by itself
            lastThrustPhoto = now;
            urgentAt[v.id] = now + 0.3f;                          // let the plume build up first
            nextScan = 0f;
        }

        private void AnimateActive(float now)
        {
            float baseInterval = 1f / Mathf.Max(1f, Settings.AnimatedFps);
            nextAnim = now + baseInterval;
            if (!FlightGlobals.ready || !MapView.MapIsEnabled || Time.unscaledDeltaTime > 0.1f) return;

            Vessel v = FlightGlobals.ActiveVessel;
            if (!Eligible(v) || !Settled(v, now) || !lastCapture.ContainsKey(v.id)) return;
            if (IconSwapper.VisibleActiveId != v.id) return;        // its icon is not on screen: nothing to animate

            try
            {
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                SnapshotResult shot = SnapshotRenderer.RenderAnimated(v);
                if (shot == null) return;                           // changed since its full photo; the next one fixes that
                bool changed = IconCache.Store(v.id, shot);
                float cost = (float)sw.Elapsed.TotalSeconds;

                animStable = changed ? 0 : animStable + 1;

                // stay inside the time budget: heavy craft are animated more slowly, static craft only checked now and then
                float interval = Mathf.Max(baseInterval, cost / Mathf.Max(0.005f, Settings.AnimatedBudget));
                if (animStable >= 4) interval = Mathf.Max(interval, 1f);
                nextAnim = now + interval;
            }
            catch (Exception ex)
            {
                if (!warnedFailure)
                {
                    warnedFailure = true;
                    Log.Error("Animated snapshot failed (further failures are not logged): " + ex);
                }
            }
        }

        // ---- events ----

        private void OnVesselModified(Vessel v)
        {
            if (v != null) urgentAt[v.id] = Time.realtimeSinceStartup + 0.5f;
        }

        private void OnVesselGoOnRails(Vessel v)
        {
            if (leaving || !Eligible(v)) return;
            float now = Time.realtimeSinceStartup;
            if (!Settled(v, now)) return;
            Capture(v, now);
        }

        private void OnSceneLoadRequested(GameScenes scene)
        {
            if (leaving) return;
            if (HighLogic.LoadedSceneIsFlight && FlightGlobals.Vessels != null)
            {
                float now = Time.realtimeSinceStartup;
                List<Vessel> vessels = FlightGlobals.Vessels;
                for (int i = 0; i < vessels.Count; i++)
                {
                    Vessel v = vessels[i];
                    if (!Eligible(v) || !Settled(v, now)) continue;
                    float last;
                    if (lastCapture.TryGetValue(v.id, out last) && now - last < 2f) continue;
                    Capture(v, now);
                }
            }
            leaving = true;
            IconCache.FlushDirty(true);
        }

        // ---- decisions ----

        private static bool Eligible(Vessel v)
        {
            if (v == null || !v.loaded || v.parts == null || v.parts.Count == 0 || v.rootPart == null) return false;
            if (v.state == Vessel.State.DEAD) return false;
            if (!Settings.ShouldCapture(v.vesselType)) return false;

            // In IVA the external model may be hidden; a photo then would miss parts.
            if (v == FlightGlobals.ActiveVessel && CameraManager.Instance != null &&
                CameraManager.Instance.currentCameraMode == CameraManager.CameraMode.IVA)
                return false;

            return true;
        }

        private bool Settled(Vessel v, float now)
        {
            float seen;
            return firstSeen.TryGetValue(v.id, out seen) && now - seen >= SettleSeconds;
        }

        /// <summary>0 = not due; larger = more overdue.</summary>
        private float Score(Vessel v, float now)
        {
            float seen;
            if (!firstSeen.TryGetValue(v.id, out seen))
            {
                firstSeen[v.id] = now;
                return 0f;
            }
            if (now - seen < SettleSeconds) return 0f;

            float due;
            if (urgentAt.TryGetValue(v.id, out due) && now >= due) return 1000f + (now - due);

            float last;
            if (!lastCapture.TryGetValue(v.id, out last)) return 500f;   // not photographed yet this session

            float interval = Settings.RefreshSeconds * Settings.RefreshMul * (v == FlightGlobals.ActiveVessel ? 1f : 3f);
            float age = now - last;
            return age >= interval ? age / interval : 0f;
        }

        // The picture is cropped to what is visible, so exhausts stretch it and the craft looks smaller on the map. The
        // crop of the last photo taken without thrust is the reference; the icon is drawn bigger by the difference.
        private struct IdleCrop { public float Crop; public int Parts; }
        private readonly Dictionary<Guid, IdleCrop> idleCrop = new Dictionary<Guid, IdleCrop>();

        private float CompFor(Vessel v, SnapshotResult shot)
        {
            if (shot.Crop <= 0.001f || v.parts == null) return 1f;
            if (!IsThrusting(v))
            {
                IdleCrop ic = new IdleCrop();
                ic.Crop = shot.Crop;
                ic.Parts = v.parts.Count;
                idleCrop[v.id] = ic;
                return 1f;
            }
            IdleCrop r;
            if (!idleCrop.TryGetValue(v.id, out r) || r.Parts != v.parts.Count || r.Crop <= 0.001f) return 1f;
            float ratio = shot.Crop / r.Crop;
            return ratio < 1.05f ? 1f : Mathf.Min(ratio, 3f);
        }

        private void Capture(Vessel v, float now)
        {
            lastCapture[v.id] = now;       // set first: a failure must not be retried every 0.25 s
            urgentAt.Remove(v.id);

            try
            {
                System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
                SnapshotResult shot = SnapshotRenderer.Render(v);
                if (shot == null)
                {
                    Log.Dbg("Nothing to photograph for '" + v.vesselName + "'.");
                    return;
                }
                shot.Comp = CompFor(v, shot);
                IconCache.Store(v.id, shot);
                Log.Dbg("Photographed '" + v.vesselName + "' (" + v.parts.Count + " parts) in " +
                        sw.ElapsedMilliseconds + " ms.");
            }
            catch (Exception ex)
            {
                if (!warnedFailure)
                {
                    warnedFailure = true;
                    Log.Error("Snapshot failed (further failures are not logged): " + ex);
                }
            }
        }
    }
}
