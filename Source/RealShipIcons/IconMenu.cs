using System;
using System.Collections.Generic;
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
            if (!vis) SetPresetKeyLock(false);
            bool hover = vis && window.Contains(new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));
            // Locking the camera controls the whole time the cursor rests on the menu made the map camera turn along with
            // a spinning vessel, so the lock is only held while a mouse button or the wheel is in use over the menu.
            if (hover && (Input.GetMouseButton(0) || Input.GetMouseButton(1) || Input.GetMouseButton(2) || Mathf.Abs(Input.mouseScrollDelta.y) > 0.001f))
                lockUntil = Time.unscaledTime + 0.25f;
            SetLock(hover && Time.unscaledTime < lockUntil);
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

        private float lockUntil;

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
            int sig = tab * 16 + (InTrackingStation ? 2 : 0) + (Settings.OrbitTrails ? 4 : 0) + (Settings.CustomLabels ? 8 : 0) + (typesOpen ? 1024 : 0) + (Settings.NotesEnabled ? 4096 : 0) + (Settings.PinnedEnabled ? 8192 : 0) + (presetsOpen ? 16384 : 0) + presetNames.Count * 32768;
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
        private static readonly string[] TabLabels = { "Icons", "Labels", "Label Sorter", "Orbits", "Camera" };
        private static readonly string[] TabLabelsStation = { "Icons", "Labels", "Label Sorter", "Orbits" };   // no camera tab in the tracking station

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
                case 2: DrawTelemTab(); break;
                case 3: DrawOrbits(); break;
                default: DrawVesselCamera(); break;
            }

            GUILayout.Space(4f);
            if (tab == 0) DrawPresets(); else SetPresetKeyLock(false);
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
                    Settings.SizeGrowth = 1f;
                    Settings.MinSizeScale = 1f;
                    Settings.Exposure = 1f;
                    Settings.Orientation = IconOrientation.RealDirection;
                    Settings.Quality = 1;
                    Settings.Animated = false;
                    Settings.HoverGrow = true;
                    Settings.HoverArea = 0.6f;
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
                    Settings.SpreadLabels = true;
                    Settings.NotesEnabled = false;
                    Settings.DropdownButton = true;
                    Settings.NotesMode = 2;
                    Settings.PinnedEnabled = false;
                    break;
                case 2:
                    Settings.ResetAdvTopics();
                    break;
                case 3:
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

            GUILayout.Label("Ship Size Influence: " + Settings.SizeGrowth.ToString("0.0"));
            v = GUILayout.HorizontalSlider(Settings.SizeGrowth, 0.1f, 2.5f);
            if (Changed(v, Settings.SizeGrowth)) { Settings.SizeGrowth = Round(v); Touch(); }

            float basePx = IconSwapper.BaseIconPx;
            GUILayout.Label("Minimum icon size: " + Settings.MinSizeScale.ToString("0.00") + "x" +
                            (basePx > 1f ? "  (" + Mathf.RoundToInt(basePx * Settings.MapIconScale * Settings.MinSizeScale) + " px)" : ""));
            v = GUILayout.HorizontalSlider(Settings.MinSizeScale, 0.25f, 3f);
            if (Changed(v, Settings.MinSizeScale)) { Settings.MinSizeScale = Round(v); Touch(); }

            GUILayout.Label("Icon hover area: " + Settings.HoverArea.ToString("0.0") + "x");
            v = GUILayout.HorizontalSlider(Settings.HoverArea, 0.2f, 2f);
            if (Changed(v, Settings.HoverArea)) { Settings.HoverArea = Round(v); Touch(); }

            GUILayout.Label("Icon Brightness: " + Settings.Exposure.ToString("0.00"));
            v = GUILayout.HorizontalSlider(Settings.Exposure, 0.3f, 2.5f);
            if (Changed(v, Settings.Exposure)) { Settings.Exposure = Round(v); Touch(); }

            GUILayout.Label("Icon Orientation");
            int o = GUILayout.SelectionGrid((int)Settings.Orientation, OrientationLabels, 2);
            if (o != (int)Settings.Orientation) { Settings.Orientation = (IconOrientation)o; Touch(); }

            GUILayout.Label("Icon Quality");
            int qq = GUILayout.SelectionGrid(Settings.Quality, QualityLabels, 3);
            if (qq != Settings.Quality) { Settings.Quality = qq; Touch(); }

            bool b = GUILayout.Toggle(Settings.Animated, "Animated icon (current vessel)");
            if (b != Settings.Animated)
            {
                Settings.Animated = b;
                if (b) VesselCapturer.RequestRefreshAll();   // a full photo of every vessel prepares the cheap repeat photos
                Touch();
            }

            b = GUILayout.Toggle(Settings.HoverGrow, "Enlarge icon on hover");
            if (b != Settings.HoverGrow) { Settings.HoverGrow = b; Touch(); }

            b = GUILayout.Toggle(Settings.IconOutline, "Icon outline");
            if (b != Settings.IconOutline) { Settings.IconOutline = b; Touch(); }

            DrawTypeDropdown();
        }

        private void DrawOrbits()
        {
            bool b = GUILayout.Toggle(Settings.OrbitTrails, "Orbit trails - longer trails = more performance cost");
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

        private static readonly string[] FieldTitles = { "Name", "Telemetry", "Telemetry+" };
        private static readonly string[] ModeNames = { "Off", "Hover", "Always" };
        private static readonly Color[] ModeTints =
        {
            new Color(0.65f, 0.65f, 0.65f), Color.white, new Color(0.6f, 1f, 0.65f)
        };

        /// <summary>With the dropdown button enabled, "Off" for Telemetry+ reads "Toggle" (the chevron opens it).</summary>
        private static string ModeName(int mode, int field)
        {
            return (mode == 0 && field == Settings.LabelAdv && Settings.DropdownButton) ? "Toggle" : ModeNames[mode];
        }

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
            for (int f = 0; f < 3; f++)
            {
                if (GUILayout.Button(FieldTitles[f], GUILayout.Width(92f)))
                {
                    int next = NextMode(Settings.LabelModeFor(LabelTypes[0], f), f);
                    for (int i = 0; i < LabelTypes.Length; i++) Settings.SetLabelMode(LabelTypes[i], f, next);
                    Settings.SetRoleMode(true, f, next);
                    Settings.SetRoleMode(false, f, next);
                    Touch();
                }
            }
            GUILayout.EndHorizontal();

            Color old = GUI.color;
            for (int i = 0; i < LabelTypes.Length; i++)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(LabelTypes[i].ToString(), GUILayout.Width(56f));
                for (int f = 0; f < 3; f++)
                {
                    int cur = Settings.LabelModeFor(LabelTypes[i], f);
                    GUI.color = ModeTints[cur];
                    if (GUILayout.Button(ModeName(cur, f), GUILayout.Width(92f)))
                    {
                        Settings.SetLabelMode(LabelTypes[i], f, NextMode(cur, f));
                        Touch();
                    }
                }
                GUI.color = old;
                GUILayout.EndHorizontal();
            }

            for (int r = 0; r < 2; r++)
            {
                bool curRole = r == 0;
                GUILayout.BeginHorizontal();
                GUILayout.Label(curRole ? "Current" : "Target", GUILayout.Width(56f));
                for (int f = 0; f < 3; f++)
                {
                    int cur = Settings.RoleModeFor(curRole, f);
                    GUI.color = ModeTints[cur];
                    if (GUILayout.Button(ModeName(cur, f), GUILayout.Width(92f)))
                    {
                        Settings.SetRoleMode(curRole, f, NextMode(cur, f));
                        Touch();
                    }
                }
                GUI.color = old;
                GUILayout.EndHorizontal();
            }

            if (Settings.PinnedEnabled)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("Pinned", GUILayout.Width(56f));
                for (int f = 0; f < 3; f++)
                {
                    int cur = Settings.PinnedModeFor(f);
                    GUI.color = ModeTints[cur];
                    GUI.enabled = f != Settings.LabelName;      // the name of a pinned vessel is always shown
                    if (GUILayout.Button(ModeName(cur, f), GUILayout.Width(92f)))
                    {
                        Settings.SetPinnedMode(f, NextMode(cur, f));
                        Touch();
                    }
                    GUI.enabled = true;
                }
                GUI.color = old;
                GUILayout.EndHorizontal();
            }
        }

        /// <summary>Label Sorter tab: switch each label line on or off and move it up or down.</summary>
        private Vector2 telemScroll;

        private void DrawTelemTab()
        {
            GUILayout.Label("Label sorter");
            GUILayout.Label("Use the arrows to move items up/down. Use the toggles to turn items on/off");
            int move = -1, dir = 0;
            int n = Settings.AdvTopicCount, split = Settings.AdvSplit;
            telemScroll = GUILayout.BeginScrollView(telemScroll, GUILayout.Height(620f));
            for (int pos = 0; pos <= n; pos++)
            {
                if (pos == split) GUILayout.Label("\u2500\u2500\u2500 Telemetry+ (below) \u2500\u2500\u2500");
                if (pos == n) break;
                int id = Settings.AdvOrder[pos];
                GUILayout.BeginHorizontal();
                // the arrows sit side by side in a column on the left (down, then up), the name follows
                GUI.enabled = pos < n - 1 || pos == split - 1;
                if (GUILayout.Button("\u25BC", GUILayout.Width(30f))) { move = pos; dir = 1; }
                GUI.enabled = pos > 0 || pos == split;
                if (GUILayout.Button("\u25B2", GUILayout.Width(30f))) { move = pos; dir = -1; }
                GUI.enabled = true;
                bool on = Settings.AdvTopicOn(id);
                bool nb = GUILayout.Toggle(on, Settings.AdvTopicNames[id]);
                if (nb != on) { Settings.SetAdvTopic(id, nb); Touch(); }
                GUILayout.EndHorizontal();
            }
            GUILayout.EndScrollView();
            if (move >= 0) { Settings.MoveAdvTopic(move, dir); Touch(); }   // after the loop, so the layout stays stable
        }

        private void DrawLabels()
        {
            bool cl = GUILayout.Toggle(Settings.CustomLabels, "Custom labels");
            if (cl != Settings.CustomLabels) { Settings.CustomLabels = cl; Touch(); }

            if (Settings.CustomLabels)
            {
                GUILayout.Label("Label Scale: " + Settings.LabelScale.ToString("0.0") + "x");
                float v = GUILayout.HorizontalSlider(Settings.LabelScale, 0.1f, 2.5f);
                if (Changed(v, Settings.LabelScale)) { Settings.LabelScale = Round(v); Touch(); }

                bool bx = GUILayout.Toggle(Settings.LabelBox, "Box");
                if (bx != Settings.LabelBox) { Settings.LabelBox = bx; Touch(); }

                bool ac = GUILayout.Toggle(Settings.AccentStripes, "Accent stripes");
                if (ac != Settings.AccentStripes) { Settings.AccentStripes = ac; Touch(); }

                bool sl = GUILayout.Toggle(Settings.SpreadLabels, "Labels move aside");
                if (sl != Settings.SpreadLabels) { Settings.SpreadLabels = sl; Touch(); }

                bool dd = GUILayout.Toggle(Settings.DropdownButton, "Dropdown button");
                if (dd != Settings.DropdownButton) { Settings.DropdownButton = dd; Touch(); }

                bool pe = GUILayout.Toggle(Settings.PinnedEnabled, "Pinned vessels");
                if (pe != Settings.PinnedEnabled) { Settings.PinnedEnabled = pe; Touch(); }

                bool ne = GUILayout.Toggle(Settings.NotesEnabled, "Notes");
                if (ne != Settings.NotesEnabled) { Settings.NotesEnabled = ne; Touch(); }

                if (Settings.NotesEnabled)
                {
                    GUILayout.Label("Show notes");
                    int nm = GUILayout.SelectionGrid(Settings.NotesMode == 2 ? 0 : 1, new string[] { "Always", "On hover" }, 2);
                    int nmv = nm == 0 ? 2 : 1;
                    if (nmv != Settings.NotesMode) { Settings.NotesMode = nmv; Touch(); }
                }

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

            GUILayout.Label("Vessel: " + vesselName);
            GUILayout.Label("Angle of the camera that takes pictures for this vessels icon");
            bool changed = false;

            GUILayout.Label("Camera yaw: " + Mathf.RoundToInt(vYaw) + " deg");
            float f = Mathf.Round(GUILayout.HorizontalSlider(vYaw, -180f, 180f));
            if (f != vYaw) { vYaw = f; changed = true; }

            GUILayout.Label("Camera pitch: " + Mathf.RoundToInt(vPitch) + " deg");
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

        // ---- presets ----

        private bool presetsOpen = true, presetsInit;
        private List<string> presetNames = new List<string>();
        private string presetName = "";
        private string presetNotice = "";
        private string confirmDelete;
        private bool presetKeyLock;

        private void SetPresetKeyLock(bool on)
        {
            if (on == presetKeyLock) return;
            presetKeyLock = on;
            if (on) InputLockManager.SetControlLock(ControlTypes.KEYBOARDINPUT, "RealShipIcons_PresetName");
            else InputLockManager.RemoveControlLock("RealShipIcons_PresetName");
        }

        /// <summary>Everything the four settings tabs hold back to its defaults (the per-vessel cameras stay).</summary>
        private void ResetAllTabs()
        {
            int keep = tab;
            for (int t = 0; t < 4; t++) { tab = t; ResetTab(); }
            tab = keep;
        }

        private void AfterSettingsReplaced()
        {
            VesselCapturer.RequestRefreshAll();          // orientation / quality / size may have changed
            layoutSig = -1;
            Touch();
        }

        private void DrawPresets()
        {
            if (!presetsInit) { presetsInit = true; presetNames = Settings.PresetNames(); }
            if (GUILayout.Button(presetsOpen ? "Presets \u25B2" : "Presets \u25BC"))
            {
                presetsOpen = !presetsOpen;
                confirmDelete = null;
                presetNotice = "";
                if (presetsOpen) presetNames = Settings.PresetNames();
            }
            if (!presetsOpen) { SetPresetKeyLock(false); return; }

            string loadName = null, delName = null;
            bool loadDefaults = false;
            GUILayout.BeginHorizontal();
            GUILayout.Label("Defaults");
            if (GUILayout.Button("Load", GUILayout.Width(70f))) loadDefaults = true;
            GUILayout.Space(70f);
            GUILayout.EndHorizontal();
            for (int i = 0; i < presetNames.Count; i++)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(presetNames[i]);
                if (GUILayout.Button("Load", GUILayout.Width(70f))) loadName = presetNames[i];
                bool sure = confirmDelete == presetNames[i];
                if (GUILayout.Button(sure ? "Sure?" : "Delete", GUILayout.Width(70f)))
                {
                    if (sure) delName = presetNames[i]; else confirmDelete = presetNames[i];
                }
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            GUI.SetNextControlName("RSI_PresetName");
            presetName = GUILayout.TextField(presetName, 24);
            if (GUILayout.Button("Save as preset", GUILayout.Width(120f)))
            {
                string clean = Settings.CleanPresetName(presetName);
                if (clean.Length == 0) presetNotice = "Type a name for the preset first.";
                else if (Settings.SavePreset(clean))
                {
                    presetNotice = "Saved \"" + clean + "\".";
                    presetNames = Settings.PresetNames();
                    presetName = "";
                }
                else presetNotice = "Could not save the preset.";
            }
            GUILayout.EndHorizontal();
            SetPresetKeyLock(GUI.GetNameOfFocusedControl() == "RSI_PresetName");
            if (presetNotice.Length > 0) GUILayout.Label(presetNotice);

            if (loadDefaults) { ResetAllTabs(); AfterSettingsReplaced(); presetNotice = "Loaded the defaults."; }
            if (loadName != null)
            {
                presetNotice = Settings.LoadPreset(loadName) ? "Loaded \"" + loadName + "\"." : "Could not load \"" + loadName + "\".";
                AfterSettingsReplaced();
            }
            if (delName != null)
            {
                Settings.DeletePreset(delName);
                presetNames = Settings.PresetNames();
                confirmDelete = null;
                presetNotice = "Deleted \"" + delName + "\".";
            }
        }

        private void CloseWindow()
        {
            SetPresetKeyLock(false);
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
