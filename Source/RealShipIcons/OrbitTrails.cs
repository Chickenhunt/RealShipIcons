using System;
using System.Collections.Generic;
using System.Reflection;
using KSP.UI.Screens;
using UnityEngine;

namespace RealShipIcons
{
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(32000)]
    public class OrbitTrailsFlight : OrbitTrails
    {
        protected override bool SceneActive { get { return MapView.MapIsEnabled; } }
        protected override bool SkipActive { get { return true; } }   // the flown vessel keeps its stock full orbit and maneuver nodes
    }

    [KSPAddon(KSPAddon.Startup.TrackingStation, false)]
    [DefaultExecutionOrder(32000)]
    public class OrbitTrailsTrackingStation : OrbitTrails
    {
        protected override bool SceneActive { get { return true; } }
        protected override bool SkipActive { get { return false; } }
    }

    /// <summary>
    /// Alternative orbit look: instead of a complete ring, each vessel gets a short fading trail behind it.
    /// Hovering the vessel (or selecting / targeting it) fades in its complete orbit. The stock line is
    /// hidden through OrbitRenderer.drawMode and restored when the option is switched off.
    /// </summary>
    public abstract class OrbitTrails : MonoBehaviour
    {
        protected abstract bool SceneActive { get; }
        protected abstract bool SkipActive { get; }

        private readonly Dictionary<Guid, float> full = new Dictionary<Guid, float>();
        private readonly Dictionary<Guid, OrbitRendererBase.DrawMode> saved = new Dictionary<Guid, OrbitRendererBase.DrawMode>();
        private Material mat;
        private bool warned;

        private const int FullSamples = 220;
        private const int TrailSamples = 72;

        private void Start() { Settings.EnsureLoaded(); }

        private void OnDestroy() { Restore(); if (mat != null) Destroy(mat); }

        private bool Active()
        {
            return Settings.Enabled && SceneActive && Settings.OrbitTrails;
        }

        private void LateUpdate()
        {
            try
            {
                if (!Active() || !Settings.OrbitTrails) { Restore(); return; }
                List<Vessel> vs = FlightGlobals.Vessels;
                if (vs == null) return;
                for (int i = 0; i < vs.Count; i++)
                {
                    Vessel v = vs[i];
                    if (v == null || v.orbitRenderer == null || v.orbit == null) continue;
                    if (SkipActive && v == FlightGlobals.ActiveVessel) continue;
                    if (!Settings.LabelsApplyTo(v.vesselType)) continue;   // flags, asteroids: stock lines
                    if (IsSelected(v, v.orbitRenderer))
                    {
                        // the selected vessel gets its normal stock orbit line
                        OrbitRendererBase.DrawMode back;
                        if (saved.TryGetValue(v.id, out back)) { v.orbitRenderer.drawMode = back; saved.Remove(v.id); }
                        continue;
                    }
                    if (v.orbitRenderer.drawMode != OrbitRendererBase.DrawMode.OFF)
                    {
                        saved[v.id] = v.orbitRenderer.drawMode;
                        v.orbitRenderer.drawMode = OrbitRendererBase.DrawMode.OFF;
                    }
                }
            }
            catch (Exception ex) { Warn(ex); }
        }

        private static MethodInfo filterMethod;
        private static bool filterTried;

        /// <summary>False if the map / tracking station filters (top bar) hide this vessel.</summary>
        private static bool IsShown(Vessel v)
        {
            // The icon scan sees which vessels have a map icon on screen; filtered-out vessels have none.
            if (IconSwapper.ShownIds.Count > 0 && !IconSwapper.ShownIds.Contains(v.id)) return false;
            ShownEntry se;
            if (shownCache.TryGetValue(v.id, out se) && Time.unscaledTime - se.At < 0.3f) return se.Val;
            bool res = ShownSlow(v);
            shownCache[v.id] = new ShownEntry { Val = res, At = Time.unscaledTime };
            return res;
        }

        private struct ShownEntry { public bool Val; public float At; }
        private static readonly Dictionary<Guid, ShownEntry> shownCache = new Dictionary<Guid, ShownEntry>();

        private static bool ShownSlow(Vessel v)
        {
            try
            {
                if (!filterTried)
                {
                    filterTried = true;
                    Type t = ReflectionUtil.FindType("MapViewFiltering");
                    if (t != null)
                        filterMethod = t.GetMethod("CheckAgainstFilter", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                                                   null, new Type[] { typeof(Vessel) }, null);
                    Log.Info("Orbit trails: vessel filter lookup " + (filterMethod != null ? "found" : "NOT found") + ".");
                }
                if (filterMethod != null && !(bool)filterMethod.Invoke(null, new object[] { v })) return false;
                if (v.mapObject != null)
                {
                    GameObject node = ReflectionUtil.GetGameObject(v.mapObject.uiNode);
                    if (node != null && !node.activeInHierarchy) return false;
                }
            }
            catch (Exception) { }
            return true;
        }

        // Selection state is looked up once per frame instead of once per vessel (it uses reflection in the tracking station).
        private int cFrame = -1;
        private Vessel cTarget, cCam, cSel;

        private void RefreshFrame()
        {
            if (cFrame == Time.frameCount) return;
            cFrame = Time.frameCount;
            cTarget = null; cCam = null; cSel = null;
            if (FlightGlobals.fetch != null && FlightGlobals.fetch.VesselTarget != null)
                cTarget = FlightGlobals.fetch.VesselTarget.GetVessel();
            // the vessel the map camera is focused on (what a click selects)
            if (PlanetariumCamera.fetch != null && PlanetariumCamera.fetch.target != null)
                cCam = PlanetariumCamera.fetch.target.vessel;
            if (!SkipActive)
            {
                SpaceTracking st = SpaceTracking.Instance;
                if (st != null)
                {
                    cSel = ReflectionUtil.GetMember<Vessel>(st, "SelectedVessel", null);
                    if (cSel == null) cSel = ReflectionUtil.GetMember<Vessel>(st, "selectedVessel", null);
                }
            }
        }

        /// <summary>Selected / targeted vessels already get a full stock orbit line.</summary>
        private bool IsSelected(Vessel v, OrbitRendererBase r)
        {
            RefreshFrame();
            if (r != null && r.isFocused) return true;
            return v == cTarget || v == cCam || v == cSel;
        }

        /// <summary>Gives every orbit line back to the stock renderer.</summary>
        private void Restore()
        {
            if (saved.Count == 0) return;
            try
            {
                List<Vessel> vs = FlightGlobals.Vessels;
                if (vs != null)
                {
                    for (int i = 0; i < vs.Count; i++)
                    {
                        Vessel v = vs[i];
                        OrbitRendererBase.DrawMode m;
                        if (v == null || v.orbitRenderer == null || !saved.TryGetValue(v.id, out m)) continue;
                        v.orbitRenderer.drawMode = m;
                    }
                }
            }
            catch (Exception ex) { Warn(ex); }
            saved.Clear();
            full.Clear();
        }

        private void Warn(Exception ex)
        {
            if (warned) return;
            warned = true;
            Log.Warn("Orbit trails failed (not logged again): " + ex);
        }

        private void EnsureMaterial()
        {
            if (mat != null) return;
            Shader sh = Shader.Find("Hidden/Internal-Colored");
            if (sh == null) return;
            mat = new Material(sh);
            mat.hideFlags = HideFlags.HideAndDontSave;
            mat.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
            mat.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
            mat.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
            mat.SetInt("_ZWrite", 0);
            mat.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.Always);
        }

        private void OnGUI()
        {
            if (Event.current.type != EventType.Repaint) return;
            try
            {
                if (!Active()) return;
                Camera cam = PlanetariumCamera.Camera;
                if (cam == null || !cam.enabled) return;
                List<Vessel> vs = FlightGlobals.Vessels;
                if (vs == null) return;
                EnsureMaterial();
                if (mat == null) return;

                double ut = Planetarium.GetUniversalTime();
                Vector2 mouse = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
                float dt = Time.unscaledDeltaTime;
                float reach = 14f + 12f * Mathf.Clamp(Settings.MapIconScale, 0.5f, 5f);

                ringBuilds = 0;
                mat.SetPass(0);
                GL.PushMatrix();
                GL.LoadPixelMatrix();

                for (int i = 0; i < vs.Count; i++)
                {
                    Vessel v = vs[i];
                    if (v == null || v.orbit == null) continue;
                    bool flown = SkipActive && v == FlightGlobals.ActiveVessel;
                    OrbitRendererBase rr = v.orbitRenderer;
                    if (rr == null && !flown) continue;
                    if (v.situation != Vessel.Situations.ORBITING && v.situation != Vessel.Situations.SUB_ORBITAL &&
                        v.situation != Vessel.Situations.ESCAPING) continue;
                    if (!Settings.LabelsApplyTo(v.vesselType)) continue;
                    if (!flown && !IsShown(v)) continue; // hidden by the top bar's vessel filters

                    if (flown || IsSelected(v, rr))
                    {
                        continue;   // the flown / selected vessel keeps its stock orbit line
                    }
                    if (!Settings.OrbitTrails) continue;

                    Orbit o = v.orbit;
                    Vector3 head = (Vector3)ScaledSpace.LocalToScaledSpace(o.getPositionAtUT(ut));
                    Vector3 sp = cam.WorldToScreenPoint(head);
                    if (sp.z <= 0f) continue;

                    bool want = rr.mouseOver || (new Vector2(sp.x, sp.y) - mouse).sqrMagnitude < reach * reach;

                    float a;
                    full.TryGetValue(v.id, out a);
                    a = Mathf.MoveTowards(a, want ? 1f : 0f, dt / 0.15f);
                    full[v.id] = a;

                    Color c = v.orbitDriver != null ? v.orbitDriver.orbitColor : Color.white;
                    c.a = 1f;

                    // Full orbit first (underneath), fading in.
                    if (a > 0.01f) DrawOrbitFast(cam, v, o, ut, c, 0.8f * a, 2.6f, false, 0.0);
                    // The trail behind the vessel, always: a tapering line that brightens towards the vessel.
                    float frac = Mathf.Clamp(Settings.TrailLength, 0.05f, 0.9f);
                    DrawOrbitFast(cam, v, o, ut, c, 1f - 0.35f * a, 4.6f, true, frac);
                }

                GL.PopMatrix();
            }
            catch (Exception ex) { Warn(ex); try { GL.PopMatrix(); } catch { } }
        }

        // ---------------------------------------------------------------------------------------------
        // Fast path for closed orbits. The shape of an orbit never changes between manoeuvres, so it is sampled
        // once (uniform in eccentric anomaly, so periapsis stays smooth) and cached relative to the body. Each frame
        // only the two end points are solved exactly; everything between is read from the cache, thinned out by
        // screen distance and drawn as two triangle strips instead of one quad pair per segment.
        // ---------------------------------------------------------------------------------------------

        private const int RingN = 256;
        private const int MaxRingBuildsPerFrame = 4;
        private const float MinPointGap = 5f;     // screen px between ribbon points

        private sealed class Ring
        {
            public CelestialBody Body;
            public double Sma, Ecc, Inc, Lan, Arg, Mae, Epoch;
            public double Period, TPeri;
            public Vector3d[] Rel = new Vector3d[RingN];
            public double[] TOff = new double[RingN];

            public bool Matches(Orbit o)
            {
                return Body == o.referenceBody && Sma == o.semiMajorAxis && Ecc == o.eccentricity && Inc == o.inclination &&
                       Lan == o.LAN && Arg == o.argumentOfPeriapsis && Mae == o.meanAnomalyAtEpoch && Epoch == o.epoch;
            }
        }

        private readonly Dictionary<Guid, Ring> rings = new Dictionary<Guid, Ring>();
        private int ringBuilds;

        private Ring GetRing(Guid id, Orbit o)
        {
            Ring r;
            rings.TryGetValue(id, out r);
            if (r != null && r.Matches(o)) return r;
            if (ringBuilds >= MaxRingBuildsPerFrame) return null;     // spread first-time builds over a few frames
            ringBuilds++;
            if (r == null) { r = new Ring(); rings[id] = r; }
            r.Body = o.referenceBody;
            r.Sma = o.semiMajorAxis; r.Ecc = o.eccentricity; r.Inc = o.inclination; r.Lan = o.LAN;
            r.Arg = o.argumentOfPeriapsis; r.Mae = o.meanAnomalyAtEpoch; r.Epoch = o.epoch;
            r.Period = o.period;
            r.TPeri = o.epoch - o.meanAnomalyAtEpoch * o.period / (2.0 * Math.PI);
            Vector3d bp = o.referenceBody.position;
            for (int i = 0; i < RingN; i++)
            {
                double E = 2.0 * Math.PI * i / RingN;
                double off = (E - o.eccentricity * Math.Sin(E)) / (2.0 * Math.PI) * o.period;
                r.TOff[i] = off;
                r.Rel[i] = o.getPositionAtUT(r.TPeri + off) - bp;
            }
            return r;
        }

        /// <summary>First unwrapped sample index whose time is >= t.</summary>
        private static long LowerBound(Ring r, double t)
        {
            double rel = t - r.TPeri;
            double c = Math.Floor(rel / r.Period);
            double rem = rel - c * r.Period;
            int lo = 0, hi = RingN;
            while (lo < hi)
            {
                int mid = (lo + hi) >> 1;
                if (r.TOff[mid] < rem) lo = mid + 1; else hi = mid;
            }
            return (long)c * RingN + lo;
        }

        private static void Unwrap(long j, out long cycle, out int idx)
        {
            cycle = j >= 0 ? j / RingN : -((-j + RingN - 1) / RingN);
            idx = (int)(j - cycle * RingN);
        }

        // scratch buffers, reused every call
        private Vector2[] bufP = new Vector2[RingN * 2 + 8];
        private float[] bufK = new float[RingN * 2 + 8];
        private bool[] bufOk = new bool[RingN * 2 + 8];
        private int bufN;

        private void AddPoint(Camera cam, Vector3d world, float k, Vector3 camPos, Vector3 bodyPos, float bodyRad, bool force)
        {
            if (bufN >= bufP.Length) return;
            Vector3 w = (Vector3)ScaledSpace.LocalToScaledSpace(world);
            Vector3 s = cam.WorldToScreenPoint(w);
            bool ok = s.z > 0f && !Occluded(camPos, w, bodyPos, bodyRad);
            Vector2 p = new Vector2(s.x, s.y);
            if (!force && bufN > 0 && ok && bufOk[bufN - 1] && (p - bufP[bufN - 1]).sqrMagnitude < MinPointGap * MinPointGap) return;
            bufP[bufN] = p; bufK[bufN] = k; bufOk[bufN] = ok; bufN++;
        }

        private void DrawOrbitFast(Camera cam, Vessel v, Orbit o, double ut, Color col, float alpha, float width, bool trail, double frac)
        {
            bool closed = o.eccentricity < 0.999 && o.period > 1.0 && !double.IsInfinity(o.period) && !double.IsNaN(o.period);
            if (!closed)
            {
                DrawOrbit(cam, o, ut, col, alpha, width, trail, frac, trail ? TrailSamples : FullSamples);
                return;
            }
            Ring r = GetRing(v.id, o);
            if (r == null) return;

            double tA, tB;
            if (trail) { tA = ut - frac * o.period; tB = ut; }
            else { tA = ut; tB = ut + o.period; }
            double span = tB - tA;
            if (span < 1e-3) return;

            Vector3 bodyPos = (Vector3)ScaledSpace.LocalToScaledSpace(o.referenceBody.position);
            float bodyRad = (float)(o.referenceBody.Radius * ScaledSpace.InverseScaleFactor);
            Vector3 camPos = cam.transform.position;
            Vector3d bpos = o.referenceBody.position;

            bufN = 0;
            AddPoint(cam, o.getPositionAtUT(tA), 0f, camPos, bodyPos, bodyRad, true);
            long ja = LowerBound(r, tA), jb = LowerBound(r, tB);
            for (long j = ja; j < jb; j++)
            {
                long c; int idx;
                Unwrap(j, out c, out idx);
                double t = r.TPeri + c * r.Period + r.TOff[idx];
                AddPoint(cam, bpos + r.Rel[idx], (float)((t - tA) / span), camPos, bodyPos, bodyRad, false);
            }
            AddPoint(cam, o.getPositionAtUT(tB), 1f, camPos, bodyPos, bodyRad, true);
            if (bufN < 2) return;

            float ff = Mathf.Clamp01((float)frac);
            float floorA = Mathf.Lerp(0f, 0.3f, ff), floorW = Mathf.Lerp(0.15f, 0.55f, ff);

            // per point colour, half width and normal
            int n = bufN;
            if (colBuf.Length < n) { colBuf = new Color[n + 64]; hwBuf = new float[n + 64]; nrmBuf = new Vector2[n + 64]; }
            for (int i = 0; i < n; i++)
            {
                float k = bufK[i];
                Color c = trail ? Color.Lerp(col, Color.white, 0.5f * k * k) : col;
                c.a = alpha * (trail ? floorA + (1f - floorA) * Mathf.Pow(k, 1.5f) : (1f - 0.6f * k));
                float wid = trail ? width * Mathf.Lerp(floorW, 1f, Mathf.Sqrt(k)) : width;
                if (trail)
                {
                    float tp = Mathf.Clamp01(k / 0.2f);
                    wid *= tp;
                    c.a *= Mathf.SmoothStep(0f, 1f, tp);
                }
                colBuf[i] = c;
                hwBuf[i] = wid * 0.5f;

                Vector2 d = Vector2.zero;
                if (i > 0 && bufOk[i - 1] && bufOk[i]) d += (bufP[i] - bufP[i - 1]).normalized;
                if (i < n - 1 && bufOk[i + 1] && bufOk[i]) d += (bufP[i + 1] - bufP[i]).normalized;
                if (d.sqrMagnitude < 1e-6f) d = Vector2.right;
                d.Normalize();
                nrmBuf[i] = new Vector2(-d.y, d.x);
            }

            int s0 = 0;
            while (s0 < n)
            {
                if (!bufOk[s0]) { s0++; continue; }
                int e0 = s0;
                while (e0 + 1 < n && bufOk[e0 + 1]) e0++;
                if (e0 > s0)
                {
                    for (int side = -1; side <= 1; side += 2)
                    {
                        GL.Begin(GL.TRIANGLE_STRIP);
                        for (int i = s0; i <= e0; i++)
                        {
                            Color c = colBuf[i];
                            Color edge = c; edge.a = 0f;
                            Vector2 p = bufP[i];
                            Vector2 q = p + nrmBuf[i] * (hwBuf[i] * side);
                            GL.Color(edge); GL.Vertex3(q.x, q.y, 0f);
                            GL.Color(c); GL.Vertex3(p.x, p.y, 0f);
                        }
                        GL.End();
                    }
                }
                s0 = e0 + 1;
            }
        }

        private Color[] colBuf = new Color[RingN * 2 + 8];
        private float[] hwBuf = new float[RingN * 2 + 8];
        private Vector2[] nrmBuf = new Vector2[RingN * 2 + 8];

        /// <summary>
        /// Draws an orbit as a screen-space ribbon. trail=true: from frac of an orbit behind the vessel up to
        /// the vessel, fading in towards it. trail=false: the whole orbit (or the open part of an escape path).
        /// </summary>
        private void DrawOrbit(Camera cam, Orbit o, double ut, Color col, float alpha, float width, bool trail, double frac, int samples)
        {
            double t0, t1;
            bool closed = o.eccentricity < 0.999 && o.period > 1.0 && !double.IsInfinity(o.period) && !double.IsNaN(o.period);
            if (closed)
            {
                if (trail) { t0 = ut - frac * o.period; t1 = ut; }
                else { t0 = ut; t1 = ut + o.period; }
            }
            else
            {
                double ahead = o.timeToTransition1;
                if (double.IsInfinity(ahead) || double.IsNaN(ahead) || ahead <= 0 || ahead > 3e7) ahead = 2e6;
                double behind = Math.Min(ahead, Math.Max(0.0, ut - o.StartUT));
                if (trail) { t0 = ut - Math.Min(behind, ahead * 0.3 * frac * 2.0); t1 = ut; }
                else { t0 = ut - behind; t1 = ut + ahead; }
            }
            if (t1 - t0 < 1e-3) return;

            Vector3 bodyPos = (Vector3)ScaledSpace.LocalToScaledSpace(o.referenceBody.position);
            float bodyRad = (float)(o.referenceBody.Radius * ScaledSpace.InverseScaleFactor);
            Vector3 camPos = cam.transform.position;

            bool havePrev = false;
            Vector2 prev = Vector2.zero;
            Color prevCol = col;
            float prevW = width;
            bool prevOk = false;
            float acc = 0f;                      // distance along the line, for the dash pattern

            GL.Begin(GL.QUADS);
            for (int i = 0; i <= samples; i++)
            {
                float k = i / (float)samples;
                double t = t0 + (t1 - t0) * k;
                Vector3 w = (Vector3)ScaledSpace.LocalToScaledSpace(o.getPositionAtUT(t));
                Vector3 s = cam.WorldToScreenPoint(w);
                bool ok = s.z > 0f && !Occluded(camPos, w, bodyPos, bodyRad);
                Vector2 p = new Vector2(s.x, s.y);

                // Trail: fades in towards the vessel, tapers to a point at the tail and turns whiter at the head.
                // Full orbit: a plain line, fading along its path away from the vessel.
                Color c = trail ? Color.Lerp(col, Color.white, 0.5f * k * k) : col;
                // long trails keep a firmer tail (it would otherwise be a thin, dim hair at 90%)
                float ff = Mathf.Clamp01((float)frac);
                float floorA = Mathf.Lerp(0f, 0.3f, ff), floorW = Mathf.Lerp(0.15f, 0.55f, ff);
                c.a = alpha * (trail ? floorA + (1f - floorA) * Mathf.Pow(k, 1.5f) : (1f - 0.6f * k));
                float wid = trail ? width * Mathf.Lerp(floorW, 1f, Mathf.Sqrt(k)) : width;
                if (trail)
                {
                    // the very end of the tail narrows to a true point and fades out with it
                    float tp = Mathf.Clamp01(k / 0.2f);
                    wid *= tp;
                    c.a *= Mathf.SmoothStep(0f, 1f, tp);
                }

                if (havePrev && ok && prevOk)
                {
                    Vector2 d = p - prev;
                    float len = d.magnitude;
                    if (len > 0.05f)
                    {
                        Vector2 dir = d / len;
                        Vector2 perp = new Vector2(-dir.y, dir.x);
                        float pos = 0f;
                        while (pos < len)
                        {
                            float step = len - pos;
                            {
                                float f0 = pos / len, f1 = (pos + step) / len;
                                Ribbon(prev + dir * pos, prev + dir * (pos + step),
                                       perp * (Mathf.Lerp(prevW, wid, f0) * 0.5f), perp * (Mathf.Lerp(prevW, wid, f1) * 0.5f),
                                       Color.Lerp(prevCol, c, f0), Color.Lerp(prevCol, c, f1));
                            }
                            pos += step;
                            acc += step;
                        }
                    }
                }
                havePrev = true; prev = p; prevCol = c; prevW = wid; prevOk = ok;
            }
            GL.End();
        }

        /// <summary>A line segment with soft, feathered edges: opaque in the middle, transparent at both sides.</summary>
        private static void Ribbon(Vector2 a, Vector2 b, Vector2 na, Vector2 nb, Color ca, Color cb)
        {
            Color ea = ca; ea.a = 0f;
            Color eb = cb; eb.a = 0f;
            GL.Color(ea); GL.Vertex3(a.x - na.x, a.y - na.y, 0f);
            GL.Color(ca); GL.Vertex3(a.x, a.y, 0f);
            GL.Color(cb); GL.Vertex3(b.x, b.y, 0f);
            GL.Color(eb); GL.Vertex3(b.x - nb.x, b.y - nb.y, 0f);

            GL.Color(ca); GL.Vertex3(a.x, a.y, 0f);
            GL.Color(ea); GL.Vertex3(a.x + na.x, a.y + na.y, 0f);
            GL.Color(eb); GL.Vertex3(b.x + nb.x, b.y + nb.y, 0f);
            GL.Color(cb); GL.Vertex3(b.x, b.y, 0f);
        }

        /// <summary>True if the planet's sphere blocks the view from the camera to the point.</summary>
        private static bool Occluded(Vector3 cam, Vector3 pt, Vector3 center, float radius)
        {
            Vector3 d = pt - cam;
            float len = d.magnitude;
            if (len < 1e-4f) return false;
            Vector3 dir = d / len;
            Vector3 toC = center - cam;
            float t = Vector3.Dot(toC, dir);
            if (t <= 0f || t >= len) return false;
            float dist2 = (toC - dir * t).sqrMagnitude;
            return dist2 < radius * radius * 0.98f;
        }
    }
}
