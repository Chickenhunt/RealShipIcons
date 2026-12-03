using System;
using KSP.UI.Screens;
using UnityEngine;
using UnityEngine.UI;

namespace RealShipIcons
{
    [KSPAddon(KSPAddon.Startup.TrackingStation, false)]
    public class IconMenuTrackingStation : IconMenu
    {
        protected override bool InTrackingStation { get { return true; } }
    }

    [KSPAddon(KSPAddon.Startup.Flight, false)]
    public class IconMenuFlight : IconMenu { }

    /// <summary>
    /// Small settings window with a toolbar button (shown in the tracking station and in map view):
    /// icon size, growth with craft size, icon brightness, rotation, orientation, per-type switches and the debris switch. Choices are saved to
    /// GameData/RealShipIcons/PluginData/user.settings and take priority over Settings.cfg.
    /// </summary>
    public abstract class IconMenu : MonoBehaviour
    {
        private const int WindowId = 0x52534943;
        private const string LockId = "RealShipIcons_Menu";

        private ApplicationLauncherButton button;
        private bool open;
        private Rect window = new Rect(0f, 0f, 350f, 10f);
        private bool positioned;
        private bool settingsDirty;
        private float saveAt;
        private bool lockSet;
        private Guid vesselId;
        private string vesselName = "";
        private float vYaw, vPitch;
        private float applyAt;
        private Texture2D toolbarIcon;

        protected virtual bool InTrackingStation { get { return false; } }

        private void Start()
        {
            Settings.EnsureLoaded();

            GameEvents.onGUIApplicationLauncherReady.Add(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Add(RemoveButton);
            if (ApplicationLauncher.Ready) AddButton();
        }

        private void OnDestroy()
        {
            GameEvents.onGUIApplicationLauncherReady.Remove(AddButton);
            GameEvents.onGUIApplicationLauncherDestroyed.Remove(RemoveButton);
            RemoveButton();
            SetLock(false);
            MouseOverMenu = false;
            if (blocker != null) Destroy(blocker);
            if (settingsDirty) Settings.SaveUser();
            if (toolbarIcon != null) Destroy(toolbarIcon);
        }

        private void AddButton()
        {
            if (button != null || ApplicationLauncher.Instance == null) return;
            if (toolbarIcon == null) toolbarIcon = MakeIcon();

            ApplicationLauncher.AppScenes scenes = InTrackingStation
                ? ApplicationLauncher.AppScenes.TRACKSTATION
                : ApplicationLauncher.AppScenes.MAPVIEW;

            button = ApplicationLauncher.Instance.AddModApplication(
                delegate { open = true; }, delegate { open = false; },
                null, null, null, null, scenes, toolbarIcon);
        }

        private void RemoveButton()
        {
            if (button != null && ApplicationLauncher.Instance != null)
                ApplicationLauncher.Instance.RemoveModApplication(button);
            button = null;
        }

        private void Update()
        {
            if (applyAt > 0f && Time.unscaledTime >= applyAt) ApplyVessel();

            if (settingsDirty && Time.unscaledTime >= saveAt)
            {
                settingsDirty = false;
                Settings.SaveUser();
            }

            // keep clicks and scrolling over the window from reaching the map camera / vessel nodes
            bool vis = Visible();
            bool hover = vis && window.Contains(new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));
            SetLock(hover);
            MouseOverMenu = hover;
            UpdateBlocker(vis);
        }

        /// <summary>True while the mouse is over the open menu (icons underneath ignore hovering).</summary>
        internal static bool MouseOverMenu;

        // An invisible UI image under the menu window: the map icons are uGUI objects and would otherwise
        // still receive clicks through an IMGUI window.
        private GameObject blocker;
        private RectTransform blockerRt;

        private void UpdateBlocker(bool vis)
        {
            if (!vis) { if (blocker != null && blocker.activeSelf) blocker.SetActive(false); return; }
            if (blocker == null)
            {
                blocker = new GameObject("RSI_MenuBlocker", typeof(RectTransform));
                Canvas c = blocker.AddComponent<Canvas>();
                c.renderMode = RenderMode.ScreenSpaceOverlay;
                c.sortingOrder = 32767;
                blocker.AddComponent<GraphicRaycaster>();
                GameObject img = new GameObject("Block", typeof(RectTransform));
                img.transform.SetParent(blocker.transform, false);
                Image im = img.AddComponent<Image>();
                im.color = new Color(0f, 0f, 0f, 0f);
                im.raycastTarget = true;
                blockerRt = (RectTransform)img.transform;
                blockerRt.anchorMin = blockerRt.anchorMax = Vector2.zero;
                blockerRt.pivot = Vector2.zero;
            }
            if (!blocker.activeSelf) blocker.SetActive(true);
            blockerRt.anchoredPosition = new Vector2(window.x, Screen.height - window.y - window.height);
            blockerRt.sizeDelta = new Vector2(window.width, window.height);
        }


        private bool Visible()
        {
            if (!open) return false;
            if (InTrackingStation) return true;
            return MapView.MapIsEnabled;
        }

        private void SetLock(bool on)
        {
            if (on == lockSet) return;
            lockSet = on;
            if (on) InputLockManager.SetControlLock(ControlTypes.CAMERACONTROLS, LockId);
            else InputLockManager.RemoveControlLock(LockId);
        }

        private void OnGUI()
        {
            if (!Visible()) return;
            if (!positioned)
            {
                positioned = true;
                window.x = Screen.width - window.width - 60f;
                window.y = 80f;
            }

            GUI.skin = HighLogic.Skin;
            // Shrink the window only when its content actually changes. Resetting the height every frame made it
            // flicker, especially while being dragged.
            int sig = tab * 16 + (Settings.SizeScaling ? 1 : 0) + (InTrackingStation ? 2 : 0) + (Settings.OrbitTrails ? 4 : 0) + (Settings.CustomLabels ? 8 : 0) + (typesOpen ? 1024 : 0);
            if (sig != layoutSig)
            {
                layoutSig = sig;
                window.height = 0f;
            }
            window = GUILayout.Window(WindowId, window, DrawWindow, "Real Ship Icons", GUILayout.Width(380f));
            window.x = Mathf.Clamp(window.x, 0f, Screen.width - 60f);
            window.y = Mathf.Clamp(window.y, 0f, Screen.height - 40f);
        }

        private static string TypeLabel(VesselType t)
        {
            if (t == VesselType.EVA) return "Kerbals (EVA)";
            return t.ToString();
        }

        private static readonly string[] QualityLabels = { "Low", "Normal", "High" };
        private static readonly VesselType[] LabelTypes =
        {
            VesselType.Ship, VesselType.Plane, VesselType.Probe, VesselType.Lander, VesselType.Rover,
            VesselType.Station, VesselType.Base, VesselType.Relay, VesselType.EVA, VesselType.Debris
        };
        private static readonly string[] OrientationLabels = { "Real Direction", "Fixed" };
        private static readonly string[] TabLabels = { "Icons", "Labels", "Orbits", "Camera" };
        private static readonly string[] TabLabelsStation = { "Icons", "Labels", "Orbits" };   // no camera tab in the tracking station

        private int tab;
        private bool typesOpen;
        private int layoutSig = -1;

        private void DrawWindow(int id)
        {
            GUILayout.BeginVertical();

            string[] tabs = InTrackingStation ? TabLabelsStation : TabLabels;
            if (tab >= tabs.Length) tab = 0;
            tab = GUILayout.SelectionGrid(tab, tabs, tabs.Length);
            GUILayout.Space(4f);

            switch (tab)
            {
                case 0: DrawStandard(); break;
                case 1: DrawLabels(); break;
                case 2: DrawOrbits(); break;
                default: DrawVesselCamera(); break;
            }

            GUILayout.Space(4f);
            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Reset this tab")) ResetTab();
            if (GUILayout.Button("Close")) CloseWindow();
            GUILayout.EndHorizontal();

            GUILayout.EndVertical();
            GUI.DragWindow(new Rect(0f, 0f, 10000f, 22f));
        }

        /// <summary>Puts only the settings shown on the current tab back to their defaults.</summary>
        private void ResetTab()
        {
            switch (tab)
            {
                case 0:
                    Settings.Enabled = true;
                    Settings.MapIconScale = 1f;
                    Settings.ListIconScale = 1f;
                    Settings.SizeScaling = true;
                    Settings.SizeGrowth = 1f;
                    Settings.Exposure = 1f;
                    Settings.Orientation = IconOrientation.RealDirection;
                    Settings.Quality = 1;
                    Settings.Animated = false;
                    Settings.Declutter = true;
                    Settings.HoverGrow = true;
                    Settings.IconOutline = true;
                    for (int i = 0; i < Settings.MenuTypes.Length; i++) Settings.SetTypeEnabled(Settings.MenuTypes[i], true);
                    Settings.ShowDebris = true;
                    break;
                case 1:
                    Settings.CustomLabels = true;
                    Settings.ResetLabelModes();
                    Settings.LabelScale = 1f;
                    Settings.LabelBox = true;
                    Settings.AccentStripes = false;
                    break;
                case 2:
                    Settings.OrbitTrails = false;
                    Settings.TrailLength = 0.25f;
                    break;
                default:
                    Vessel v = TargetVessel();
                    if (v != null)
                    {
                        ViewOverrides.Remove(v.id);
                        vYaw = Settings.ViewYaw;
                        vPitch = Settings.ViewPitch;
                        applyAt = 0f;
                        RefreshIcon(v.id);
                    }
                    break;
            }
            Touch();
        }

        private void DrawStandard()
        {
            bool on0 = GUILayout.Toggle(Settings.Enabled, "Mod Enabled");
            if (on0 != Settings.Enabled) { Settings.Enabled = on0; Touch(); }

            GUILayout.Label("Icon Scale: " + Settings.MapIconScale.ToString("0.0") + "x");
            float v = GUILayout.HorizontalSlider(Settings.MapIconScale, 0.5f, 5f);
            if (Changed(v, Settings.MapIconScale)) { Settings.MapIconScale = Round(v); Touch(); }

            if (InTrackingStation)
            {
                GUILayout.Label("List Icon Scale: " + Settings.ListIconScale.ToString("0.0") + "x");
                v = GUILayout.HorizontalSlider(Settings.ListIconScale, 0.5f, 5f);
                if (Changed(v, Settings.ListIconScale)) { Settings.ListIconScale = Round(v); Touch(); }
            }

            bool b = GUILayout.Toggle(Settings.SizeScaling, "Larger craft get larger Icons");
            if (b != Settings.SizeScaling) { Settings.SizeScaling = b; Touch(); }

            if (Settings.SizeScaling)
            {
                GUILayout.Label("Ship Size Influence: " + Settings.SizeGrowth.ToString("0.0"));
                v = GUILayout.HorizontalSlider(Settings.SizeGrowth, 0.5f, 2.5f);
                if (Changed(v, Settings.SizeGrowth)) { Settings.SizeGrowth = Round(v); Touch(); }
            }

            GUILayout.Label("Icon Brightness: " + Settings.Exposure.ToString("0.00"));
            v = GUILayout.HorizontalSlider(Settings.Exposure, 0.3f, 2.5f);
            if (Changed(v, Settings.Exposure)) { Settings.Exposure = Round(v); Touch(); }

            GUILayout.Label("Icon Orientation");
            int o = GUILayout.SelectionGrid((int)Settings.Orientation, OrientationLabels, 2);
            if (o != (int)Settings.Orientation) { Settings.Orientation = (IconOrientation)o; Touch(); }

            GUILayout.Label("Icon Quality");
            int qq = GUILayout.SelectionGrid(Settings.Quality, QualityLabels, 3);
            if (qq != Settings.Quality) { Settings.Quality = qq; Touch(); }

            b = GUILayout.Toggle(Settings.Animated, "Animated icon (flown vessel)");
            if (b != Settings.Animated)
            {
                Settings.Animated = b;
                if (b) VesselCapturer.RequestRefreshAll();   // a full photo of every vessel prepares the cheap repeat photos
                Touch();
            }

            b = GUILayout.Toggle(Settings.Declutter, "Fade icons that overlap");
            if (b != Settings.Declutter) { Settings.Declutter = b; Touch(); }

            b = GUILayout.Toggle(Settings.HoverGrow, "Enlarge icon on hover");
            if (b != Settings.HoverGrow) { Settings.HoverGrow = b; Touch(); }

            b = GUILayout.Toggle(Settings.IconOutline, "Icon outline");
            if (b != Settings.IconOutline) { Settings.IconOutline = b; Touch(); }

            DrawTypeDropdown();
        }

        private void DrawOrbits()
        {
            bool b = GUILayout.Toggle(Settings.OrbitTrails, "Orbit trails");
            if (b != Settings.OrbitTrails) { Settings.OrbitTrails = b; Touch(); }
            if (Settings.OrbitTrails)
            {
                GUILayout.Label("Trail Length: " + Mathf.RoundToInt(Settings.TrailLength * 100f) + "% of orbit");
                float v = GUILayout.HorizontalSlider(Settings.TrailLength, 0.05f, 0.9f);
                if (Changed(v, Settings.TrailLength)) { Settings.TrailLength = Mathf.Round(v * 100f) / 100f; Touch(); }
            }
            else
            {
                GUILayout.Label("Shows a short trail behind each vessel; hover a vessel to see its whole orbit.");
            }

        }

        private static readonly string[] FieldTitles = { "Name", "Telem", "Telem+", "Fuel" };
        private static readonly string[] ModeNames = { "Off", "Hover", "Always" };
        private static readonly Color[] ModeTints =
        {
            new Color(0.65f, 0.65f, 0.65f), Color.white, new Color(0.6f, 1f, 0.65f)
        };

        private static int NextMode(int mode, int field)
        {
            bool canBeOff = field == Settings.LabelAdv || field == Settings.LabelFuel;
            int next = (mode + 1) % 3;
            if (!canBeOff && next == 0) next = 1;
            return next;
        }

        /// <summary>
        /// One small button per vessel type and label part: click to cycle Hover / Always (Telem+ and Fuel
        /// also Off). Clicking a column title sets the whole column to the next mode.
        /// </summary>
        private void DrawLabelMatrix()
        {
            GUILayout.Label("Label Selector");
            GUILayout.BeginHorizontal();
            GUILayout.Space(56f);
            for (int f = 0; f < 4; f++)
            {
                if (GUILayout.Button(FieldTitles[f], GUILayout.Width(70f)))
                {
                    int next = NextMode(Settings.LabelModeFor(LabelTypes[0], f), f);
                    for (int i = 0; i < LabelTypes.Length; i++) Settings.SetLabelMode(LabelTypes[i], f, next);
                    Touch();
                }
            }
            GUILayout.EndHorizontal();

            Color old = GUI.color;
            for (int i = 0; i < LabelTypes.Length; i++)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(LabelTypes[i].ToString(), GUILayout.Width(56f));
                for (int f = 0; f < 4; f++)
                {
                    int cur = Settings.LabelModeFor(LabelTypes[i], f);
                    GUI.color = ModeTints[cur];
                    if (GUILayout.Button(ModeNames[cur], GUILayout.Width(70f)))
                    {
                        Settings.SetLabelMode(LabelTypes[i], f, NextMode(cur, f));
                        Touch();
                    }
                }
                GUI.color = old;
                GUILayout.EndHorizontal();
            }

        }

        private void DrawLabels()
        {
            bool cl = GUILayout.Toggle(Settings.CustomLabels, "Custom labels");
            if (cl != Settings.CustomLabels) { Settings.CustomLabels = cl; Touch(); }

            if (Settings.CustomLabels)
            {
                GUILayout.Label("Label Scale: " + Settings.LabelScale.ToString("0.0") + "x");
                float v = GUILayout.HorizontalSlider(Settings.LabelScale, 0.6f, 2.5f);
                if (Changed(v, Settings.LabelScale)) { Settings.LabelScale = Round(v); Touch(); }

                bool bx = GUILayout.Toggle(Settings.LabelBox, "Box");
                if (bx != Settings.LabelBox) { Settings.LabelBox = bx; Touch(); }

                bool ac = GUILayout.Toggle(Settings.AccentStripes, "Accent stripes");
                if (ac != Settings.AccentStripes) { Settings.AccentStripes = ac; Touch(); }

                DrawLabelMatrix();
            }

        }

        /// <summary>Foldout list: which vessel types get a real icon.</summary>
        private void DrawTypeDropdown()
        {
            if (GUILayout.Button((typesOpen ? "\u25BE " : "\u25B8 ") + "Real icons per vessel type")) typesOpen = !typesOpen;
            if (!typesOpen) return;

            for (int i = 0; i < Settings.MenuTypes.Length; i++)
            {
                VesselType t = Settings.MenuTypes[i];
                bool on = Settings.IsTypeEnabled(t);
                bool nb = GUILayout.Toggle(on, "  " + TypeLabel(t));
                if (nb != on) { Settings.SetTypeEnabled(t, nb); Touch(); }
            }
            bool b = GUILayout.Toggle(Settings.ShowDebris, "  Debris");
            if (b != Settings.ShowDebris) { Settings.ShowDebris = b; Touch(); }
        }

        private Vessel TargetVessel()
        {
            if (!InTrackingStation) return FlightGlobals.ActiveVessel;
            SpaceTracking st = SpaceTracking.Instance;
            if (st == null) return null;
            Vessel sel = ReflectionUtil.GetMember<Vessel>(st, "SelectedVessel", null);
            if (sel == null) sel = ReflectionUtil.GetMember<Vessel>(st, "selectedVessel", null);
            return sel;
        }

        private void DrawVesselCamera()
        {
            Vessel v = TargetVessel();
            if (v == null)
            {
                GUILayout.Label(InTrackingStation ? "Select a vessel in the list." : "No active vessel.");
                return;
            }

            if (v.id != vesselId)
            {
                vesselId = v.id;
                ViewOverride o;
                if (ViewOverrides.TryGet(v.id, out o)) { vYaw = o.Yaw; vPitch = o.Pitch; }
                else { vYaw = Settings.ViewYaw; vPitch = Settings.ViewPitch; }
                vesselName = v.vesselName;
                applyAt = 0f;
            }

            GUILayout.Label(vesselName);
            bool changed = false;

            GUILayout.Label("Camera turn (yaw): " + Mathf.RoundToInt(vYaw) + " deg");
            float f = Mathf.Round(GUILayout.HorizontalSlider(vYaw, -180f, 180f));
            if (f != vYaw) { vYaw = f; changed = true; }

            GUILayout.Label("Camera tilt (pitch): " + Mathf.RoundToInt(vPitch) + " deg");
            f = Mathf.Round(GUILayout.HorizontalSlider(vPitch, -80f, 80f));
            if (f != vPitch) { vPitch = f; changed = true; }

            if (changed) applyAt = Time.unscaledTime + 0.5f;   // photograph again shortly after the last change

        }

        private void ApplyVessel()
        {
            applyAt = 0f;
            if (vesselId == Guid.Empty) return;
            ViewOverride o = new ViewOverride();
            o.Yaw = vYaw; o.Pitch = vPitch;
            ViewOverrides.Set(vesselId, o);
            RefreshIcon(vesselId);
        }

        /// <summary>Rebuilds one vessel's icon: re-photographed if it is loaded, otherwise rebuilt from the save.</summary>
        private static void RefreshIcon(Guid id)
        {
            IconCache.Invalidate(id);
            SnapshotBackfill.ResetAttempted();
            VesselCapturer.RequestRefresh(id);
        }

        private void CloseWindow()
        {
            open = false;
            if (button != null) button.SetFalse(false);
        }

        private void Touch()
        {
            settingsDirty = true;
            saveAt = Time.unscaledTime + 1f;
        }

        private static bool Changed(float a, float b)
        {
            return Mathf.Abs(a - b) > 0.004f;
        }

        private static float Round(float v)
        {
            return Mathf.Round(v * 100f) / 100f;
        }

        // ---- toolbar icon, drawn in code (no image file): a rocket crossing a tilted orbit on a blue tile ----

        private static Color Over(Color under, Color over)
        {
            float a = over.a + under.a * (1f - over.a);
            if (a <= 0f) return new Color(0f, 0f, 0f, 0f);
            Color r = (over * over.a + under * under.a * (1f - over.a)) / a;
            r.a = a;
            return r;
        }

        private static Color IconSample(float x, float y, float n)
        {
            Vector2 c = new Vector2(n * 0.5f, n * 0.5f);
            Vector2 p = new Vector2(x, y) - c;

            // tile: rounded square with a vertical gradient and a light rim
            float half = n * 0.5f - 1.2f, rad = 7f;
            Vector2 q = new Vector2(Mathf.Abs(p.x), Mathf.Abs(p.y)) - new Vector2(half - rad, half - rad);
            float sd = new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - rad;
            if (sd > 0.5f) return new Color(0f, 0f, 0f, 0f);
            float g = Mathf.Clamp01(y / n);
            Color col = Color.Lerp(new Color(0.07f, 0.11f, 0.20f), new Color(0.17f, 0.36f, 0.58f), g);
            col.a = Mathf.Clamp01(0.5f - sd);
            if (sd > -1.3f) col = Color.Lerp(col, new Color(0.65f, 0.85f, 1f, col.a), 0.55f);   // rim

            // tilted orbit ellipse
            float ang = -28f * Mathf.Deg2Rad, ca = Mathf.Cos(ang), sa = Mathf.Sin(ang);
            Vector2 e = new Vector2(p.x * ca + p.y * sa, -p.x * sa + p.y * ca);
            const float A = 15.5f, B = 5.8f;
            float dist = Mathf.Sqrt((e.x / A) * (e.x / A) + (e.y / B) * (e.y / B));
            float ring = Mathf.Clamp01(1f - Mathf.Abs(dist - 1f) * B / 0.9f);
            Color ringCol = new Color(0.55f, 0.88f, 1f, ring * 0.95f);
            bool front = e.y < 0f;
            if (!front) col = Over(col, ringCol);           // back half of the orbit sits behind the rocket

            // rocket, nose pointing up-right
            float ra = 45f * Mathf.Deg2Rad;
            Vector2 axis = new Vector2(Mathf.Cos(ra), Mathf.Sin(ra)), perp = new Vector2(-axis.y, axis.x);
            float u = Vector2.Dot(p, axis), v = Vector2.Dot(p, perp);
            float cov = 0f;
            Color body = new Color(0.95f, 0.97f, 1f, 1f);
            Color fin = new Color(1f, 0.38f, 0.28f, 1f);
            Color flame = Color.Lerp(new Color(1f, 0.55f, 0.1f), new Color(1f, 0.92f, 0.35f), Mathf.Clamp01((u + 12f) / 5f));
            Color rc = body;
            float halfW = 0f;
            if (u >= -7f && u <= 3.5f) halfW = 3.1f;
            else if (u > 3.5f && u <= 10f) halfW = 3.1f * Mathf.Sqrt(Mathf.Max(0f, 1f - ((u - 3.5f) / 6.5f) * ((u - 3.5f) / 6.5f)));
            if (halfW > 0f) cov = Mathf.Clamp01(halfW - Mathf.Abs(v) + 0.5f);
            if (u >= -8f && u < -2.5f)
            {
                float fh = 3.1f + (-2.5f - u) * 0.55f;
                float fc = Mathf.Clamp01(fh - Mathf.Abs(v) + 0.5f);
                if (Mathf.Abs(v) > 2.4f && fc > cov) { cov = fc; rc = fin; }
            }
            if (u < -7f && u >= -12.5f)
            {
                float fw = 2.2f * (1f - (-7f - u) / 5.5f);
                float fc = Mathf.Clamp01(fw - Mathf.Abs(v) + 0.5f);
                if (fc > cov) { cov = fc; rc = flame; }
            }
            if (cov > 0f)
            {
                float win = Mathf.Clamp01(1.9f - (new Vector2(u - 2.2f, v)).magnitude + 0.5f);
                if (win > 0f && rc == body) rc = Color.Lerp(body, new Color(0.25f, 0.55f, 0.9f), win);
                rc.a = cov;
                col = Over(col, rc);
            }

            if (front) col = Over(col, ringCol);            // front half passes over the rocket

            // a bright marker travelling on the orbit
            float th = 38f * Mathf.Deg2Rad;
            Vector2 dp = new Vector2(A * Mathf.Cos(th), B * Mathf.Sin(th));
            Vector2 dw = new Vector2(dp.x * ca - dp.y * sa, dp.x * sa + dp.y * ca);
            float dd = (p - dw).magnitude;
            float dot = Mathf.Clamp01(2.4f - dd + 0.5f);
            if (dot > 0f) col = Over(col, new Color(1f, 0.72f, 0.2f, dot));
            return col;
        }

        private static Texture2D MakeIcon()
        {
            const int n = 38, ss = 4;
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.name = "RSI_ToolbarIcon";
            Color32[] px = new Color32[n * n];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    Color sum = Color.clear;
                    float asum = 0f;
                    for (int sy = 0; sy < ss; sy++)
                        for (int sx = 0; sx < ss; sx++)
                        {
                            Color c = IconSample(x + (sx + 0.5f) / ss, y + (sy + 0.5f) / ss, n);
                            sum += new Color(c.r * c.a, c.g * c.a, c.b * c.a, 0f);
                            asum += c.a;
                        }
                    float cnt = ss * ss;
                    float a = asum / cnt;
                    Color o = a > 0f ? new Color(sum.r / cnt / a, sum.g / cnt / a, sum.b / cnt / a, a) : new Color(0f, 0f, 0f, 0f);
                    px[y * n + x] = o;
                }
            t.SetPixels32(px);
            t.Apply(false, false);
            return t;
        }
    }
}
