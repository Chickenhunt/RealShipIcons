using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Rendering;

namespace RealShipIcons
{
    internal sealed class SnapshotResult
    {
        public Color32[] Pixels;     // row 0 at the bottom, as Unity expects
        public int Width;
        public int Height;
        public float Extent;         // longest dimension of the craft in metres
        public bool HasNose;
        public Vector3 NoseLocal;    // the craft's nose in the vessel's own space (for orienting the icon on the map)
        public Vector3 NoseDir;      // the direction that is pointing right (or up) in the picture, in the input space
        public float NoseAngle;      // where that direction points in the picture: 0 = right, 90 = up
        public Vector3 CenterWorld;  // framing, kept so animation frames can reuse it
        public Quaternion Rot;
        public float HalfZ;
        public float Crop;           // world size of the picture frame (grows when exhausts are in the picture)
        public float Comp;           // icon size compensation for a stretched frame (0 = leave the stored value alone)
    }

    /// <summary>
    /// Photographs a vessel with a private orthographic camera and returns an image with a transparent
    /// background, cropped tightly to the craft and seen from a 3/4 angle (turned and tilted down, like the
    /// preview picture in the vehicle editor).
    ///
    /// Two sources:
    ///  - Render(Vessel): a loaded vessel's real meshes, as they look right now.
    ///  - RenderProto(ProtoVessel): an unloaded vessel, rebuilt from the part models listed in the save.
    ///
    /// How it stays cheap and safe:
    ///  - Only mesh objects on one spare Unity layer are drawn. For a loaded vessel its meshes are moved to
    ///    that layer for the duration of a few synchronous Camera.Render calls and restored right after.
    ///  - The camera and two private lights only see that layer, so nothing else in the scene is drawn or lit.
    ///  - A tiny 64 px probe render measures the real silhouette, so the final picture is framed tightly.
    ///  - Transparency comes from rendering on black and on white and solving for alpha, which also gives
    ///    clean anti-aliased edges and handles glass and other translucent shaders.
    /// </summary>
    internal static class SnapshotRenderer
    {
        private const int ProbeSize = 64;

        private struct MeshPiece
        {
            public Mesh Mesh;
            public Material[] Materials;
            public Matrix4x4 Local;      // mesh object relative to its part's transform
        }

        // crop of the last full photo, reused by animation frames
        private static System.Guid frameId;
        private static bool frameValid;
        private static float frameCx, frameCy, frameOrtho;
        private static int frameW, frameH;

        // animation: everything needed to re-photograph the flown vessel cheaply, taken from its last full photo
        private static bool animReady;
        private static System.Guid animId;
        private static Part animRoot;
        private static int animPartCount;
        private static Vector3 animCenterLocal;
        private static Quaternion animRotLocal;
        private static float animHalfZ, animCx, animCy, animOrtho, animExtent;
        private static int animW, animH;
        private static bool animDirectOk;            // one render with a clear background gives the same silhouette as two
        private static bool lastDirectOk;
        private static Color32[] animPixels;
        private static readonly List<Renderer> animRenderers = new List<Renderer>();

        private static GameObject rig;
        private static Camera cam;
        private static Light keyLight;
        private static Light fillLight;

        private static readonly Dictionary<int, Texture2D> ReadTextures = new Dictionary<int, Texture2D>();
        private static readonly Dictionary<AvailablePart, List<MeshPiece>> PieceCache =
            new Dictionary<AvailablePart, List<MeshPiece>>();

        private static readonly List<Renderer> Renderers = new List<Renderer>();
        private static readonly List<Renderer> PartBuffer = new List<Renderer>();
        private static readonly List<Vector3> Corners = new List<Vector3>(4096);
        private static readonly List<GameObject> Touched = new List<GameObject>();
        private static readonly List<int> TouchedLayers = new List<int>();

        // ------------------------------------------------------------------------------------------
        // entry points
        // ------------------------------------------------------------------------------------------

        /// <param name="reuseFrame">Animation: skip the probe and use the crop of the last full photo of this vessel.</param>
        public static SnapshotResult Render(Vessel v, bool reuseFrame = false)
        {
            if (v == null || v.rootPart == null || v.parts == null) return null;
            if (!EnsureRig()) return null;

            try
            {
                CollectRenderers(v);
                if (Renderers.Count == 0) return null;

                Transform frame = v.ReferenceTransform != null ? v.ReferenceTransform : v.rootPart.transform;
                Vector3 gear;
                bool hasGear = GearHint(v, out gear);
                SnapshotResult res = RenderCore(frame.up, frame.right, frame.forward, v.id, reuseFrame, hasGear, gear,
                    v.vesselType == VesselType.EVA || v.vesselType == VesselType.Flag);
                if (res != null)
                {
                    Quaternion vr = Quaternion.Inverse(v.transform.rotation);
                    res.NoseLocal = vr * res.NoseDir;
                    res.HasNose = true;

                    if (!reuseFrame && v == FlightGlobals.ActiveVessel) RememberForAnimation(v, res);
                }
                return res;
            }
            finally
            {
                Renderers.Clear();
            }
        }

        /// <summary>Rebuilds an unloaded vessel from the part models named in its save data and photographs it.</summary>
        public static SnapshotResult RenderProto(ProtoVessel pv)
        {
            if (pv == null || pv.protoPartSnapshots == null || pv.protoPartSnapshots.Count == 0) return null;
            if (!EnsureRig()) return null;

            GameObject root = new GameObject("RSI_ProtoRoot");
            root.hideFlags = HideFlags.HideAndDontSave;
            root.layer = Settings.CaptureLayer;

            try
            {
                Renderers.Clear();
                List<ProtoPartSnapshot> snaps = pv.protoPartSnapshots;

                // The part whose orientation defines the craft's "forward", like the vessel's reference transform.
                ProtoPartSnapshot frameSnap = null;
                uint refId = ReflectionUtil.GetMember<uint>(pv, "refTransform", 0u);
                if (refId != 0u)
                {
                    for (int i = 0; i < snaps.Count; i++)
                    {
                        if (snaps[i] != null && ReflectionUtil.GetMember<uint>(snaps[i], "flightID", 0u) == refId)
                        {
                            frameSnap = snaps[i];
                            break;
                        }
                    }
                }
                if (frameSnap == null)
                {
                    int ri = ReflectionUtil.GetMember<int>(pv, "rootIndex", 0);
                    frameSnap = (ri >= 0 && ri < snaps.Count) ? snaps[ri] : snaps[0];
                }

                for (int i = 0; i < snaps.Count; i++) BuildPart(snaps[i], root.transform);
                if (Renderers.Count == 0) return null;

                Quaternion fr = frameSnap != null ? frameSnap.rotation : Quaternion.identity;
                Vector3 gear;
                bool hasGear = GearHint(pv, out gear);
                SnapshotResult res = RenderCore(fr * Vector3.up, fr * Vector3.right, fr * Vector3.forward, pv.vesselID, false, hasGear, gear,
                    pv.vesselType == VesselType.EVA || pv.vesselType == VesselType.Flag);
                if (res != null)
                {
                    res.NoseLocal = res.NoseDir;
                    res.HasNose = true;
                }
                return res;
            }
            finally
            {
                Renderers.Clear();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        // ------------------------------------------------------------------------------------------
        // animation: cheap repeat photos of the flown vessel
        // ------------------------------------------------------------------------------------------

        private static void RememberForAnimation(Vessel v, SnapshotResult res)
        {
            animReady = false;
            if (!Settings.Animated || v.rootPart == null) return;

            Transform root = v.rootPart.transform;
            animRoot = v.rootPart;
            animId = v.id;
            animPartCount = v.parts.Count;
            animCenterLocal = root.InverseTransformPoint(res.CenterWorld);
            animRotLocal = Quaternion.Inverse(root.rotation) * res.Rot;
            animHalfZ = res.HalfZ;
            animCx = frameCx;
            animCy = frameCy;
            animOrtho = frameOrtho;
            animW = res.Width;
            animH = res.Height;
            animExtent = res.Extent;
            animDirectOk = lastDirectOk;
            animRenderers.Clear();
            animRenderers.AddRange(Renderers);
            animReady = animRenderers.Count > 0;
        }

        /// <summary>
        /// A repeat photo of the vessel using the framing of its last full photo: no renderer search, no size
        /// measuring, no probe, and (when it gives the same silhouette) one render instead of two.
        /// Returns null when the vessel changed since the full photo; the next full photo makes it usable again.
        /// </summary>
        public static SnapshotResult RenderAnimated(Vessel v)
        {
            if (!animReady || v == null || v.id != animId || v.rootPart == null || v.rootPart != animRoot) return null;
            if (v.parts == null || v.parts.Count != animPartCount) return null;
            if (!EnsureRig()) return null;
            for (int i = 0; i < animRenderers.Count; i++)
            {
                if (animRenderers[i] == null)
                {
                    animReady = false;
                    return null;
                }
            }

            Transform root = animRoot.transform;
            Quaternion rot = root.rotation * animRotLocal;
            Vector3 center = root.TransformPoint(animCenterLocal);

            int layer = Settings.CaptureLayer;
            int mask = 1 << layer;
            Touched.Clear();
            TouchedLayers.Clear();
            for (int i = 0; i < animRenderers.Count; i++)
            {
                GameObject go = animRenderers[i].gameObject;
                if (go.layer == layer) continue;
                Touched.Add(go);
                TouchedLayers.Add(go.layer);
                go.layer = layer;
            }

            bool oldFog = RenderSettings.fog;
            Color oldAmbient = RenderSettings.ambientLight;
            bool flatAmbient = RenderSettings.ambientMode == AmbientMode.Flat;
            SnapshotResult result = null;

            try
            {
                RenderSettings.fog = false;
                if (flatAmbient) RenderSettings.ambientLight = new Color(0.36f, 0.38f, 0.44f);

                cam.cullingMask = mask;
                keyLight.cullingMask = mask;
                fillLight.cullingMask = mask;
                keyLight.enabled = true;
                fillLight.enabled = true;
                keyLight.transform.rotation = rot * Quaternion.Euler(40f, 30f, 0f);
                fillLight.transform.rotation = rot * Quaternion.Euler(-25f, -140f, 0f);

                PlaceCamera(center + rot * new Vector3(animCx, animCy, 0f), rot, animOrtho, animHalfZ);

                int n = animW * animH;
                if (animPixels == null || animPixels.Length != n) animPixels = new Color32[n];
                if (animDirectOk)
                {
                    RenderDirect(animW, animH, animPixels);
                }
                else
                {
                    Color32[] pair = RenderPair(animW, animH, 4);
                    System.Array.Copy(pair, animPixels, n);
                }

                result = new SnapshotResult();
                result.Pixels = animPixels;
                result.Width = animW;
                result.Height = animH;
                result.Extent = animExtent;
                result.Crop = animOrtho;
                result.HasNose = false;          // keep the orientation stored by the full photo
            }
            finally
            {
                keyLight.enabled = false;
                fillLight.enabled = false;
                cam.targetTexture = null;

                RenderSettings.fog = oldFog;
                if (flatAmbient) RenderSettings.ambientLight = oldAmbient;

                for (int i = 0; i < Touched.Count; i++)
                    if (Touched[i] != null) Touched[i].layer = TouchedLayers[i];
                Touched.Clear();
                TouchedLayers.Clear();
            }
            return result;
        }

        /// <summary>One render on a transparent background; colours are un-premultiplied afterwards.</summary>
        private static void RenderDirect(int w, int h, Color32[] dst)
        {
            RenderTexture rtex = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Default, 4);
            try
            {
                cam.targetTexture = rtex;
                cam.aspect = (float)w / h;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                cam.Render();

                Texture2D tex = ReadTexture(w, h);
                RenderTexture prev = RenderTexture.active;
                RenderTexture.active = rtex;
                tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
                RenderTexture.active = prev;

                NativeArray<Color32> raw = tex.GetRawTextureData<Color32>();   // RGBA32: same layout as Color32, no copy of managed arrays
                raw.CopyTo(dst);
            }
            finally
            {
                cam.targetTexture = null;
                RenderTexture.ReleaseTemporary(rtex);
            }

            long sumR = 0, sumG = 0, sumB = 0, solid = 0;
            for (int i = 0; i < dst.Length; i++)
            {
                Color32 p = dst[i];
                if (p.a == 0) continue;
                if (p.a < 255)
                {
                    int a = p.a;
                    p.r = (byte)Mathf.Min(255, p.r * 255 / a);
                    p.g = (byte)Mathf.Min(255, p.g * 255 / a);
                    p.b = (byte)Mathf.Min(255, p.b * 255 / a);
                    dst[i] = p;
                }
                else
                {
                    sumR += p.r; sumG += p.g; sumB += p.b; solid++;
                }
            }

            // transparent pixels take the craft's average colour, as in the two-render version
            if (solid > 0)
            {
                Color32 avg = new Color32((byte)(sumR / solid), (byte)(sumG / solid), (byte)(sumB / solid), 0);
                for (int i = 0; i < dst.Length; i++)
                    if (dst[i].a == 0) dst[i] = avg;
            }
        }

        /// <summary>True if one render on a transparent background matches the two-render silhouette.</summary>
        private static bool ValidateDirect(int w, int h, Color32[] matte)
        {
            try
            {
                Color32[] direct = new Color32[w * h];
                RenderDirect(w, h, direct);
                int covered = 0, wrong = 0;
                for (int i = 0; i < matte.Length; i++)
                {
                    int a = matte[i].a;
                    if (a > 128) covered++;
                    if (Mathf.Abs(a - direct[i].a) > 60) wrong++;
                }
                bool ok = covered > 0 && wrong <= covered / 100 + 4;
                Log.Dbg("Animation: single-render check " + (ok ? "passed" : "failed") + " (" + wrong + " of " + covered + " pixels differ).");
                return ok;
            }
            catch (System.Exception)
            {
                return false;
            }
        }

        // ------------------------------------------------------------------------------------------
        // wheels and legs: tell the camera which side of the craft is "down"
        // ------------------------------------------------------------------------------------------

        private static bool IsGearModule(PartModule m)
        {
            if (m == null) return false;
            string n = m.GetType().Name;
            return n.IndexOf("Wheel", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("LandingGear", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("LandingLeg", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsGearPart(Part p)
        {
            if (p == null || p.Modules == null) return false;
            for (int i = 0; i < p.Modules.Count; i++)
                if (IsGearModule(p.Modules[i])) return true;
            return false;
        }

        /// <summary>Offset from the craft's middle to the middle of its wheels and legs, in world space.</summary>
        private static bool GearHint(Vessel v, out Vector3 hint)
        {
            hint = Vector3.zero;
            Vector3 all = Vector3.zero, gear = Vector3.zero;
            int nAll = 0, nGear = 0;
            for (int i = 0; i < v.parts.Count; i++)
            {
                Part p = v.parts[i];
                if (p == null) continue;
                all += p.transform.position;
                nAll++;
                if (IsGearPart(p))
                {
                    gear += p.transform.position;
                    nGear++;
                }
            }
            if (nGear == 0 || nAll == 0) return false;
            hint = gear / nGear - all / nAll;
            return true;
        }

        /// <summary>Same for an unloaded vessel, in the vessel's own space.</summary>
        private static bool GearHint(ProtoVessel pv, out Vector3 hint)
        {
            hint = Vector3.zero;
            Vector3 all = Vector3.zero, gear = Vector3.zero;
            int nAll = 0, nGear = 0;
            List<ProtoPartSnapshot> snaps = pv.protoPartSnapshots;
            for (int i = 0; i < snaps.Count; i++)
            {
                ProtoPartSnapshot s = snaps[i];
                if (s == null) continue;
                all += s.position;
                nAll++;
                if (s.partInfo != null && IsGearPart(s.partInfo.partPrefab))
                {
                    gear += s.position;
                    nGear++;
                }
            }
            if (nGear == 0 || nAll == 0) return false;
            hint = gear / nGear - all / nAll;
            return true;
        }

        // ------------------------------------------------------------------------------------------
        // core: orientation, framing, render
        // ------------------------------------------------------------------------------------------

        /// <summary>
        /// Renders everything in Renderers. nose/axisA/axisB are the craft's own axes in world (or vessel) space:
        /// nose = the direction the craft points, axisB = the belly direction for aircraft built in the SPH.
        /// </summary>
        private static SnapshotResult RenderCore(Vector3 nose, Vector3 axisA, Vector3 axisB, System.Guid id, bool reuseFrame,
            bool hasGear, Vector3 gearHint, bool upright)
        {
            Corners.Clear();
            for (int i = 0; i < Renderers.Count; i++) AppendCorners(Renderers[i]);
            if (Corners.Count == 0) return null;

            float extNose = Extent(nose);
            float extA = Extent(axisA);
            float extB = Extent(axisB);
            float maxDim = Mathf.Max(extNose, Mathf.Max(extA, extB));

            ViewOverride ov;
            bool hasOv = ViewOverrides.TryGet(id, out ov);
            float viewYaw = hasOv ? ov.Yaw : Settings.ViewYaw;
            float viewPitch = hasOv ? ov.Pitch : Settings.ViewPitch;
            float viewRoll = hasOv ? ov.Roll : 0f;
            int layout = hasOv ? ov.Layout : 0;
            if (layout == 0 && upright) layout = 1;            // kerbals and flags stand up
            bool flip = hasOv && ov.Flip;

            Vector3 up0 = Vector3.up, look0 = Vector3.forward;
            Vector3 noseDir = nose;
            bool noseRight = false;
            bool done = false;

            // ---- vehicles on wheels or legs (planes, rovers): side view from above, wheels down ----
            if (hasGear && layout == 0)
            {
                int vi = 0;                                    // thinnest axis: 0 = nose, 1 = A, 2 = B
                float thin = extNose, other1 = extA, other2 = extB;
                if (extA < thin) { vi = 1; thin = extA; other1 = extNose; other2 = extB; }
                if (extB < thin) { vi = 2; thin = extB; other1 = extNose; other2 = extA; }
                float mid = Mathf.Min(other1, other2);

                if (thin < 0.75f * mid)
                {
                    Vector3 vAxis = (vi == 0 ? nose : (vi == 1 ? axisA : axisB)).normalized;
                    float proj = Vector3.Dot(gearHint, vAxis);
                    Vector3 dorsal;
                    if (Mathf.Abs(proj) > 0.03f * Mathf.Max(0.1f, thin)) dorsal = proj > 0f ? -vAxis : vAxis;   // away from the wheels
                    else dorsal = vi == 2 ? -vAxis : vAxis;                                                 // editor convention

                    Vector3 fwd = vi != 0 ? nose : (extA >= extB ? axisA : axisB);
                    fwd = Vector3.ProjectOnPlane(fwd, dorsal);
                    if (fwd.sqrMagnitude > 1e-6f)
                    {
                        up0 = dorsal;
                        noseDir = fwd.normalized;
                        look0 = Vector3.Cross(noseDir, up0);
                        noseRight = true;
                        done = true;
                    }
                }
            }

            // ---- everything else: nose up (rockets) or nose right (long flat craft) ----
            if (!done)
            {
                bool bThin = extB < extA * 0.85f;                 // belly axis clearly thinner than the other lateral axis
                bool lookAlongA = !bThin;
                float extInPlane = lookAlongA ? extB : extA;

                NoseMode mode = layout == 1 ? NoseMode.Up : (layout == 2 ? NoseMode.Right : Settings.Nose);
                switch (mode)
                {
                    case NoseMode.Up: noseRight = false; break;
                    case NoseMode.Right: noseRight = true; break;
                    default: noseRight = extNose < extInPlane * 0.8f; break;
                }

                if (noseRight)
                {
                    // side profile, nose to the right of the picture
                    up0 = bThin ? -axisB : axisA;
                    look0 = Vector3.Cross(nose, up0);
                }
                else
                {
                    up0 = nose;
                    look0 = lookAlongA ? -axisA : -axisB;
                }
                noseDir = nose;
            }
            if (look0.sqrMagnitude < 1e-6f || up0.sqrMagnitude < 1e-6f) return null;

            // hand-made "turn upside down": half a turn about the picture's horizontal axis
            float noseAngle = noseRight ? 0f : 90f;
            noseAngle += viewRoll;
            if (flip)
            {
                up0 = -up0;
                look0 = -look0;
                if (!noseRight) noseAngle = -90f;
            }

            Quaternion rot0 = Quaternion.LookRotation(look0, up0);

            // ---- 3/4 view: turn around the vertical axis (towards the nose side for sideways craft), tilt down ----
            float yaw = (noseRight ? -1f : 1f) * viewYaw;
            Quaternion rot = Quaternion.AngleAxis(yaw, up0.normalized) * rot0 * Quaternion.Euler(viewPitch, 0f, 0f) * Quaternion.Euler(0f, 0f, -viewRoll);
            Quaternion inv = Quaternion.Inverse(rot);

            // ---- loose fit from the mesh boxes ----
            Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            Vector3 mx = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            for (int i = 0; i < Corners.Count; i++)
            {
                Vector3 q = inv * Corners[i];
                mn = Vector3.Min(mn, q);
                mx = Vector3.Max(mx, q);
            }
            Vector3 half = (mx - mn) * 0.5f;
            Vector3 centerWorld = rot * ((mn + mx) * 0.5f);
            float loose = Mathf.Max(0.05f, Mathf.Max(half.x, half.y) * 1.02f);

            // ---- put the craft on the capture layer (loaded vessels only; rebuilt ones already are) ----
            int layer = Settings.CaptureLayer;
            int mask = 1 << layer;

            Touched.Clear();
            TouchedLayers.Clear();
            for (int i = 0; i < Renderers.Count; i++)
            {
                GameObject go = Renderers[i].gameObject;
                if (go.layer == layer) continue;
                Touched.Add(go);
                TouchedLayers.Add(go.layer);
                go.layer = layer;
            }

            bool oldFog = RenderSettings.fog;
            Color oldAmbient = RenderSettings.ambientLight;
            bool flatAmbient = RenderSettings.ambientMode == AmbientMode.Flat;
            SnapshotResult result = null;

            try
            {
                RenderSettings.fog = false;
                if (flatAmbient) RenderSettings.ambientLight = new Color(0.36f, 0.38f, 0.44f);

                cam.cullingMask = mask;
                keyLight.cullingMask = mask;
                fillLight.cullingMask = mask;
                keyLight.enabled = true;
                fillLight.enabled = true;
                keyLight.transform.rotation = rot * Quaternion.Euler(40f, 30f, 0f);
                fillLight.transform.rotation = rot * Quaternion.Euler(-25f, -140f, 0f);

                float cx, cy, ortho;
                int w, h;
                if (reuseFrame && frameValid && frameId == id)
                {
                    cx = frameCx; cy = frameCy; ortho = frameOrtho; w = frameW; h = frameH;
                }
                else
                {
                    // ---- probe: a tiny render to find where the craft really is inside the loose box ----
                    PlaceCamera(centerWorld, rot, loose, half.z);
                    Color32[] probe = RenderPair(ProbeSize, ProbeSize, 1);

                    int x0 = ProbeSize, x1 = -1, y0 = ProbeSize, y1 = -1;
                    for (int y = 0; y < ProbeSize; y++)
                    {
                        int row = y * ProbeSize;
                        for (int x = 0; x < ProbeSize; x++)
                        {
                            if (probe[row + x].a <= 24) continue;
                            if (x < x0) x0 = x;
                            if (x > x1) x1 = x;
                            if (y < y0) y0 = y;
                            if (y > y1) y1 = y;
                        }
                    }

                    cx = 0f; cy = 0f; float hx = half.x, hy = half.y;
                    if (x1 >= 0)
                    {
                        float px = 2f * loose / ProbeSize;          // world units per probe pixel
                        float margin = 2f * px;
                        cx = ((x0 + x1 + 1) * 0.5f - ProbeSize * 0.5f) * px;
                        cy = ((y0 + y1 + 1) * 0.5f - ProbeSize * 0.5f) * px;
                        hx = (x1 - x0 + 1) * 0.5f * px + margin;
                        hy = (y1 - y0 + 1) * 0.5f * px + margin;
                    }
                    hx = Mathf.Max(hx, 0.05f);
                    hy = Mathf.Max(hy, 0.05f);

                    // ---- final picture: tight crop, texture shape follows the craft's shape ----
                    float aspect = Mathf.Clamp(hx / hy, 0.4f, 2.5f);
                    ortho = Mathf.Max(hy, hx / aspect) * Settings.Padding;

                    float sizeScale = Settings.SizeScaleFor(maxDim);
                    int longSide = Settings.LongSideFor(sizeScale);
                    if (aspect >= 1f)
                    {
                        w = longSide;
                        h = Snap(longSide / aspect);
                    }
                    else
                    {
                        h = longSide;
                        w = Snap(longSide * aspect);
                    }
                    frameId = id; frameValid = id != System.Guid.Empty;
                    frameCx = cx; frameCy = cy; frameOrtho = ortho; frameW = w; frameH = h;
                }

                PlaceCamera(centerWorld + rot * new Vector3(cx, cy, 0f), rot, ortho, half.z);
                Color32[] pixels = RenderPair(w, h, 4);

                result = new SnapshotResult();
                result.Pixels = pixels;
                result.Width = w;
                result.Height = h;
                result.Extent = maxDim;
                result.Crop = ortho;
                result.NoseDir = noseDir;
                result.NoseAngle = noseAngle;
                result.CenterWorld = centerWorld;
                result.Rot = rot;
                result.HalfZ = half.z;

                // is the cheaper single-render path good enough for animation frames of this craft?
                if (!reuseFrame && id != System.Guid.Empty && Settings.Animated) lastDirectOk = ValidateDirect(w, h, pixels);
            }
            finally
            {
                keyLight.enabled = false;
                fillLight.enabled = false;
                cam.targetTexture = null;

                RenderSettings.fog = oldFog;
                if (flatAmbient) RenderSettings.ambientLight = oldAmbient;

                for (int i = 0; i < Touched.Count; i++)
                    if (Touched[i] != null) Touched[i].layer = TouchedLayers[i];
                Touched.Clear();
                TouchedLayers.Clear();
            }

            return result;
        }

        private static int Snap(float v)
        {
            return Mathf.Max(32, Mathf.RoundToInt(v / 16f) * 16);
        }

        private static void PlaceCamera(Vector3 center, Quaternion rot, float orthoSize, float halfDepth)
        {
            float dist = halfDepth + 2f;
            cam.transform.SetPositionAndRotation(center - (rot * Vector3.forward) * dist, rot);
            cam.orthographicSize = orthoSize;
            cam.nearClipPlane = 0.1f;
            cam.farClipPlane = dist + halfDepth + 2f;
        }

        /// <summary>Renders the scene twice (black and white background) and returns the matted RGBA picture.</summary>
        private static Color32[] RenderPair(int w, int h, int antiAliasing)
        {
            RenderTexture rtex = RenderTexture.GetTemporary(w, h, 24, RenderTextureFormat.ARGB32,
                RenderTextureReadWrite.Default, antiAliasing);
            try
            {
                cam.targetTexture = rtex;
                cam.aspect = (float)w / h;

                cam.backgroundColor = Color.black;
                cam.Render();
                Color32[] onBlack = ReadBack(rtex, w, h);

                cam.backgroundColor = Color.white;
                cam.Render();
                Color32[] onWhite = ReadBack(rtex, w, h);

                return Matte(onBlack, onWhite);
            }
            finally
            {
                cam.targetTexture = null;
                RenderTexture.ReleaseTemporary(rtex);
            }
        }

        // ------------------------------------------------------------------------------------------
        // rig
        // ------------------------------------------------------------------------------------------

        private static bool EnsureRig()
        {
            if (rig != null && cam != null && keyLight != null && fillLight != null) return true;

            rig = new GameObject("RealShipIcons_Rig");
            rig.hideFlags = HideFlags.HideAndDontSave;
            Object.DontDestroyOnLoad(rig);

            GameObject camGo = new GameObject("Camera");
            camGo.transform.SetParent(rig.transform, false);
            cam = camGo.AddComponent<Camera>();
            cam.enabled = false;               // rendered by hand, never by Unity's loop
            cam.orthographic = true;
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.allowHDR = false;
            cam.allowMSAA = true;
            cam.useOcclusionCulling = false;

            keyLight = MakeLight("Key", 1.15f, new Color(1f, 0.98f, 0.93f));
            fillLight = MakeLight("Fill", 0.4f, new Color(0.75f, 0.82f, 1f));
            return true;
        }

        private static Light MakeLight(string name, float intensity, Color color)
        {
            GameObject go = new GameObject(name);
            go.transform.SetParent(rig.transform, false);
            Light l = go.AddComponent<Light>();
            l.type = LightType.Directional;
            l.intensity = intensity;
            l.color = color;
            l.shadows = LightShadows.None;
            l.enabled = false;
            return l;
        }

        // ------------------------------------------------------------------------------------------
        // loaded vessels
        // ------------------------------------------------------------------------------------------

        private static void CollectRenderers(Vessel v)
        {
            Renderers.Clear();
            List<Part> parts = v.parts;
            for (int i = 0; i < parts.Count; i++)
            {
                Part p = parts[i];
                if (p == null) continue;

                PartBuffer.Clear();
                p.GetComponentsInChildren<Renderer>(false, PartBuffer);
                for (int j = 0; j < PartBuffer.Count; j++)
                {
                    Renderer r = PartBuffer[j];
                    if (IsUsable(r)) Renderers.Add(r);
                }
            }
            PartBuffer.Clear();
        }

        private static bool IsUsable(Renderer r)
        {
            if (r == null || !r.enabled) return false;
            if (!(r is MeshRenderer) && !(r is SkinnedMeshRenderer)) return false;   // skips particles, trails, lines
            if (r.sharedMaterial == null) return false;
            return true;
        }

        // ------------------------------------------------------------------------------------------
        // unloaded vessels: rebuild from part prefabs
        // ------------------------------------------------------------------------------------------

        private static List<MeshPiece> PiecesFor(AvailablePart info)
        {
            List<MeshPiece> list;
            if (PieceCache.TryGetValue(info, out list)) return list;

            list = new List<MeshPiece>();
            PieceCache[info] = list;       // stored first: a failure must not be retried for every part

            Part prefab = info.partPrefab;
            if (prefab == null) return list;

            Transform pt = prefab.transform;
            Matrix4x4 worldToPart = pt.worldToLocalMatrix;

            // includeInactive = true: prefabs live in a deactivated hierarchy
            MeshRenderer[] meshRenderers = prefab.GetComponentsInChildren<MeshRenderer>(true);
            for (int i = 0; i < meshRenderers.Length; i++)
            {
                MeshRenderer r = meshRenderers[i];
                if (!PrefabRendererOk(r, pt)) continue;
                MeshFilter mf = r.GetComponent<MeshFilter>();
                if (mf == null || mf.sharedMesh == null) continue;
                AddPiece(list, mf.sharedMesh, r.sharedMaterials, worldToPart * r.transform.localToWorldMatrix);
            }

            SkinnedMeshRenderer[] skinned = prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            for (int i = 0; i < skinned.Length; i++)
            {
                SkinnedMeshRenderer r = skinned[i];
                if (!PrefabRendererOk(r, pt) || r.sharedMesh == null) continue;
                AddPiece(list, r.sharedMesh, r.sharedMaterials, worldToPart * r.transform.localToWorldMatrix);
            }

            return list;
        }

        private static bool PrefabRendererOk(Renderer r, Transform partRoot)
        {
            if (r == null || !r.enabled || r.sharedMaterial == null) return false;
            if (r.name.IndexOf("collider", System.StringComparison.OrdinalIgnoreCase) >= 0) return false;

            // skip anything that is switched off inside the part (hidden by default)
            for (Transform t = r.transform; t != null && t != partRoot; t = t.parent)
                if (!t.gameObject.activeSelf) return false;
            return true;
        }

        private static void AddPiece(List<MeshPiece> list, Mesh mesh, Material[] mats, Matrix4x4 local)
        {
            if (mats == null || mats.Length == 0) return;
            MeshPiece piece;
            piece.Mesh = mesh;
            piece.Materials = mats;
            piece.Local = local;
            list.Add(piece);
        }

        private static void BuildPart(ProtoPartSnapshot snap, Transform parent)
        {
            if (snap == null || snap.partInfo == null) return;

            List<MeshPiece> pieces = PiecesFor(snap.partInfo);
            if (pieces.Count == 0) return;

            Vector3 mirror = ReflectionUtil.GetMember<Vector3>(snap, "mirror", Vector3.one);
            if (Mathf.Approximately(mirror.x, 0f) || Mathf.Approximately(mirror.y, 0f) || Mathf.Approximately(mirror.z, 0f))
                mirror = Vector3.one;

            Matrix4x4 partMatrix = Matrix4x4.TRS(snap.position, snap.rotation, mirror);
            int layer = Settings.CaptureLayer;

            for (int i = 0; i < pieces.Count; i++)
            {
                MeshPiece piece = pieces[i];

                GameObject go = new GameObject("p");
                go.layer = layer;
                go.transform.SetParent(parent, false);
                ApplyMatrix(go.transform, partMatrix * piece.Local);

                MeshFilter mf = go.AddComponent<MeshFilter>();
                mf.sharedMesh = piece.Mesh;
                MeshRenderer mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterials = piece.Materials;
                mr.shadowCastingMode = ShadowCastingMode.Off;
                mr.receiveShadows = false;
                Renderers.Add(mr);
            }
        }

        /// <summary>Sets a transform's local position/rotation/scale from a matrix (handles mirrored parts).</summary>
        private static void ApplyMatrix(Transform t, Matrix4x4 m)
        {
            Vector3 cx = m.GetColumn(0);
            Vector3 cy = m.GetColumn(1);
            Vector3 cz = m.GetColumn(2);
            Vector3 scale = new Vector3(cx.magnitude, cy.magnitude, cz.magnitude);
            if (scale.x < 1e-6f || scale.y < 1e-6f || scale.z < 1e-6f)
            {
                t.localScale = Vector3.zero;
                return;
            }
            if (Vector3.Dot(Vector3.Cross(cx, cy), cz) < 0f) scale.x = -scale.x;

            t.localPosition = m.GetColumn(3);
            t.localRotation = Quaternion.LookRotation(cz / scale.z, cy / scale.y);
            t.localScale = scale;
        }

        // ------------------------------------------------------------------------------------------
        // measuring and reading back
        // ------------------------------------------------------------------------------------------

        private static void AppendCorners(Renderer r)
        {
            Bounds b;
            bool local = false;
            MeshRenderer mr = r as MeshRenderer;
            if (mr != null)
            {
                MeshFilter mf = mr.GetComponent<MeshFilter>();
                if (mf != null && mf.sharedMesh != null)
                {
                    b = mf.sharedMesh.bounds;   // local space: tighter than the world-space AABB
                    local = true;
                }
                else
                {
                    b = r.bounds;
                }
            }
            else
            {
                b = r.bounds;
            }

            Vector3 c = b.center;
            Vector3 e = b.extents;
            Matrix4x4 m = r.transform.localToWorldMatrix;
            for (int i = 0; i < 8; i++)
            {
                Vector3 p = new Vector3(
                    c.x + ((i & 1) == 0 ? -e.x : e.x),
                    c.y + ((i & 2) == 0 ? -e.y : e.y),
                    c.z + ((i & 4) == 0 ? -e.z : e.z));
                Corners.Add(local ? m.MultiplyPoint3x4(p) : p);
            }
        }

        private static float Extent(Vector3 axis)
        {
            float lo = float.MaxValue;
            float hi = float.MinValue;
            for (int i = 0; i < Corners.Count; i++)
            {
                float d = Vector3.Dot(Corners[i], axis);
                if (d < lo) lo = d;
                if (d > hi) hi = d;
            }
            return hi - lo;
        }

        private static Texture2D ReadTexture(int w, int h)
        {
            int key = (w << 16) | h;
            Texture2D t;
            if (ReadTextures.TryGetValue(key, out t) && t != null) return t;

            if (ReadTextures.Count >= 16)
            {
                foreach (KeyValuePair<int, Texture2D> kv in ReadTextures)
                    if (kv.Value != null) Object.Destroy(kv.Value);
                ReadTextures.Clear();
            }

            t = new Texture2D(w, h, TextureFormat.RGBA32, false);
            t.name = "RSI_Readback";   // unique name: texture-replacement mods match by name
            ReadTextures[key] = t;
            return t;
        }

        private static Color32[] ReadBack(RenderTexture rtex, int w, int h)
        {
            Texture2D tex = ReadTexture(w, h);
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rtex;
            tex.ReadPixels(new Rect(0, 0, w, h), 0, 0, false);
            RenderTexture.active = prev;
            return tex.GetPixels32();
        }

        /// <summary>
        /// Difference matting: a pixel with coverage a shows C*a on black and C*a + (1-a) on white,
        /// so a = 1 - (white - black) and C = black / a.
        /// </summary>
        private static Color32[] Matte(Color32[] black, Color32[] white)
        {
            int n = black.Length;
            Color32[] outp = new Color32[n];
            long sumR = 0, sumG = 0, sumB = 0, solid = 0;

            for (int i = 0; i < n; i++)
            {
                float dr = (white[i].r - black[i].r) / 255f;
                float dg = (white[i].g - black[i].g) / 255f;
                float db = (white[i].b - black[i].b) / 255f;
                float a = Mathf.Clamp01(1f - (dr + dg + db) / 3f);

                if (a < 0.01f)
                {
                    outp[i] = new Color32(0, 0, 0, 0);
                    continue;
                }

                float inv = 1f / a;
                byte r = (byte)Mathf.Clamp(Mathf.RoundToInt(black[i].r * inv), 0, 255);
                byte g = (byte)Mathf.Clamp(Mathf.RoundToInt(black[i].g * inv), 0, 255);
                byte b = (byte)Mathf.Clamp(Mathf.RoundToInt(black[i].b * inv), 0, 255);
                outp[i] = new Color32(r, g, b, (byte)Mathf.RoundToInt(a * 255f));

                if (a > 0.5f)
                {
                    sumR += r; sumG += g; sumB += b; solid++;
                }
            }

            // Give fully transparent pixels the craft's average colour so bilinear filtering and mipmaps
            // do not pull dark fringes into the edges.
            if (solid > 0)
            {
                byte mr = (byte)(sumR / solid);
                byte mg = (byte)(sumG / solid);
                byte mb = (byte)(sumB / solid);
                for (int i = 0; i < n; i++)
                    if (outp[i].a == 0) outp[i] = new Color32(mr, mg, mb, 0);
            }
            return outp;
        }
    }
}
