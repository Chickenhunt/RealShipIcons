using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine;

namespace RealShipIcons
{
    internal enum NoseMode { Auto, Up, Right }

    internal enum IconOrientation { RealDirection, Fixed }

    /// <summary>User settings, read once from the REAL_SHIP_ICONS_SETTINGS node in GameData, then overridden by the in-game menu's saved choices.</summary>
    internal static class Settings
    {
        /// <summary>Long side of the icon texture in pixels for small craft (larger craft get more, see MaxIconSize).</summary>
        public static int IconSize = 128;

        /// <summary>Upper limit for the long side of a texture.</summary>
        public static int MaxIconSize = 512;

        /// <summary>Seconds between re-photographing a loaded vessel (the active vessel; others use 3x this).</summary>
        public static float RefreshSeconds = 20f;

        /// <summary>
        /// Unity layer the vessel's meshes are moved to for the duration of one render, and the only layer
        /// the capture camera and lights see. Must not hold anything else near the vessel.
        /// </summary>
        public static int CaptureLayer = 6;

        /// <summary>Margin around the vessel in the icon (1.0 = touching the edge).</summary>
        public static float Padding = 1.03f;

        /// <summary>Degrees the camera is turned around the craft, and tilted down onto it (0 and 0 = flat side view).</summary>
        public static float ViewYaw = 35f;
        public static float ViewPitch = 25f;

        public static NoseMode Nose = NoseMode.Auto;

        /// <summary>
        /// Bigger craft get a bigger icon on the map: scale = (longest dimension / reference) ^ (exponent * influence).
        /// influence 1.0 is the standard behaviour; higher values make size differences count for more.
        /// </summary>
        public static float SizeReference = 5f;
        public static float SizeExponent = 0.4f;
        public static float SizeGrowth = 1f;
        public static float MinSizeScale = 1f;
        public static float MaxSizeScale = 12f;

        /// <summary>Icon quality: 0 = low, 1 = normal, 2 = high (texture detail and refresh rate).</summary>
        public static int Quality = 1;
        public static float TexMul { get { return Quality == 0 ? 0.75f : (Quality == 2 ? 1.5f : 1f); } }
        public static float RefreshMul { get { return Quality == 0 ? 2f : (Quality == 2 ? 0.5f : 1f); } }

        /// <summary>Fade out the smaller of two map icons that sit on top of each other.</summary>
        /// <summary>Labels of other vessels step aside from the hovered, selected or flown vessel's label.</summary>
        public static bool SpreadLabels = true;
        /// <summary>Icons only move aside for vessels closer than this (km); farther apart, the player just moves the camera.</summary>
        public static float SpreadRangeKm = 35f;

        /// <summary>Orbit look: short trail behind each vessel, full orbit only on hover.</summary>
        public static bool OrbitTrails = false;
        public static float TrailLength = 0.25f;

        /// <summary>Custom labels replace the stock hover text (name, Alt, Vel); off = stock text again.</summary>
        public static bool CustomLabels = true;
        public static bool IconOutline = true;
        public static bool AccentStripes = false;

        /// <summary>Telem+ content: which lines are on (a bit per topic) and the order they appear in.</summary>
        public const int AdvAp = 0, AdvPe = 1, AdvInc = 2, AdvPeriod = 3, AdvCrew = 4, AdvSoi = 5, AdvManeuver = 6,
                         AdvStatus = 7, AdvBiome = 8, AdvMass = 9, AdvAge = 10, AdvLevel = 11,
                         AdvEcc = 12, AdvNextApPe = 13, AdvOrbitType = 14, AdvParts = 15, AdvSolar = 16, AdvTwr = 17, AdvDv = 18,
                         AdvTarget = 19, AdvOrbits = 20, AdvSignal = 21, AdvDims = 22, AdvScience = 23, AdvFuel = 24, AdvVel = 25, AdvAlt = 26, AdvType = 27;
        public const int AdvTopicCount = 28;
        public static readonly string[] AdvTopicNames =
            { "Apoapsis", "Periapsis", "Inclination", "Period", "Crew", "SOI change", "Maneuver", "Status", "Biome", "Mass", "Vessel age", "Kerbal level",
              "Eccentricity", "Next Ap/Pe time", "Orbit type", "Part count", "Solar efficiency", "TWR", "Delta-v", "Distance to target", "Orbits completed", "Signal",
              "Dimensions", "Science stored", "Fuel bar", "Velocity", "Altitude", "Vessel type" };
        public const int AdvTopicsAll = (1 << AdvTopicCount) - 1;
        public const int AdvTopicsDefault = AdvTopicsAll & ~((1 << AdvMass) | (1 << AdvAge) | (1 << AdvNextApPe) | (1 << AdvEcc) | (1 << AdvParts) |
                                                     (1 << AdvSolar) | (1 << AdvTwr) | (1 << AdvOrbits) | (1 << AdvSignal) | (1 << AdvDims) | (1 << AdvScience) | (1 << AdvType));
        public static int AdvTopics = AdvTopicsDefault;
        private static readonly int[] AdvOrderDefault =
        {
            AdvVel, AdvAlt, AdvCrew, AdvLevel,
            AdvStatus, AdvType, AdvBiome, AdvOrbitType, AdvAp, AdvPe, AdvEcc, AdvInc, AdvPeriod, AdvNextApPe, AdvOrbits, AdvSoi, AdvManeuver,
            AdvParts, AdvDims, AdvMass, AdvTwr, AdvSolar, AdvSignal, AdvScience, AdvAge, AdvTarget, AdvDv, AdvFuel
        };
        /// <summary>The first AdvSplit lines of the order belong to the base Telemetry part of the label, the rest to Telemetry+.</summary>
        public static int AdvSplit = 4;
        public static readonly int[] AdvOrder = (int[])AdvOrderDefault.Clone();
        public static bool AdvTopicOn(int topic) { return (AdvTopics & (1 << topic)) != 0; }
        public static void SetAdvTopic(int topic, bool on) { AdvTopics = on ? (AdvTopics | (1 << topic)) : (AdvTopics & ~(1 << topic)); }

        /// <summary>
        /// Moves the line at list position pos up (delta -1) or down (+1). The first Telemetry+ line moving up joins the
        /// base Telemetry part; the last base line moving down leaves it.
        /// </summary>
        public static void MoveAdvTopic(int pos, int delta)
        {
            if (pos < 0 || pos >= AdvTopicCount) return;
            if (delta < 0 && pos == AdvSplit) { AdvSplit++; return; }
            if (delta > 0 && pos == AdvSplit - 1) { AdvSplit--; return; }
            int to = pos + delta;
            if (to < 0 || to >= AdvTopicCount) return;
            int t = AdvOrder[pos]; AdvOrder[pos] = AdvOrder[to]; AdvOrder[to] = t;
        }

        public static void ResetAdvTopics()
        {
            AdvTopics = AdvTopicsDefault;
            AdvSplit = 4;
            for (int i = 0; i < AdvTopicCount; i++) AdvOrder[i] = AdvOrderDefault[i];
        }

        private static string AdvOrderToString()
        {
            string r = "";
            for (int i = 0; i < AdvTopicCount; i++) r += (i > 0 ? "," : "") + AdvOrder[i];
            return r;
        }

        private static void AdvOrderFromString(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            List<int> list = new List<int>();
            foreach (string part in text.Split(','))
            {
                int v;
                if (!int.TryParse(part.Trim(), out v) || v < 0 || v >= AdvTopicCount || list.Contains(v)) return;
                list.Add(v);
            }
            // an order saved by an older version: Kerbal level goes under Status, other new lines at the bottom
            if (list.Count < AdvTopicCount && list.Count >= 11 && !list.Contains(AdvLevel))
            {
                int at = list.IndexOf(AdvStatus);
                list.Insert(at >= 0 ? at + 1 : list.Count, AdvLevel);
            }
            for (int i = 0; i < AdvTopicCount && list.Count < AdvTopicCount; i++)
                if (!list.Contains(i)) list.Add(i);
            if (list.Count != AdvTopicCount) return;
            for (int i = 0; i < AdvTopicCount; i++) AdvOrder[i] = list[i];
        }

        private const string AdvVersion = "7";

        private static void ReadAdvTopics(ConfigNode n)
        {
            // Topics and order saved before the defaults were reworked (no advVersion) are not used, so the new defaults apply once.
            if (n.GetValue("advVersion") != AdvVersion) return;
            if (n.HasValue("advTopics4")) ReadInt(n, "advTopics4", ref AdvTopics, 0, AdvTopicsAll);
            ReadInt(n, "advSplit", ref AdvSplit, 0, AdvTopicCount);
            AdvOrderFromString(n.GetValue("advOrder"));
        }
        public static bool HoverGrow = true;
        /// <summary>Notes: the note button next to a vessel's name (Enable), and when notes are drawn (2 = always, 1 = on hover).</summary>
        public static bool NotesEnabled = false;
        /// <summary>How big the area around an icon is that counts as hovering it (1.0 = standard).</summary>
        public static float HoverArea = 0.6f;
        /// <summary>The chevron button on labels whose Telemetry+ is off, and whether it is currently open (for every vessel but pinned ones).</summary>
        public static bool DropdownButton = true;
        public static bool DropdownOpen = false;
        public static int NotesMode = 2;
        /// <summary>Pinned vessels: the pin button and the Pinned label row.</summary>
        public static bool PinnedEnabled = false;

        /// <summary>
        /// When each part of the label under an icon shows, per vessel type: 0 = off, 1 = on hover, 2 = always.
        /// Field: 0 name, 1 telemetry (Vel + Alt), 2 advanced telemetry (Ap, Pe, Inc, period), 3 fuel.
        /// Name and telemetry cannot be off (the master switch does that).
        /// </summary>
        public static int DefaultLabelMode = 1;
        private static readonly Dictionary<VesselType, int[]> LabelModes = new Dictionary<VesselType, int[]>();

        /// <summary>Label text scale and the dark box behind the text.</summary>
        public static float LabelScale = 1f;
        public static bool LabelBox = true;

        public const int LabelName = 0, LabelTel = 1, LabelAdv = 2, LabelFuel = 3;

        public static int LabelModeFor(VesselType t, int field)
        {
            int[] m;
            if (LabelModes.TryGetValue(t, out m)) return m[field];
            if (field == LabelAdv || field == LabelFuel) return 0;
            int d = Math.Max(1, Math.Min(2, DefaultLabelMode));
            return d;
        }

        public static void SetLabelMode(VesselType t, int field, int mode)
        {
            int[] m;
            if (!LabelModes.TryGetValue(t, out m))
            {
                m = new int[4];
                for (int i = 0; i < 4; i++) m[i] = LabelModeFor(t, i);
                LabelModes[t] = m;
            }
            bool canBeOff = field == LabelAdv || field == LabelFuel;
            m[field] = Math.Max(canBeOff ? 0 : 1, Math.Min(2, mode));
        }

        /// <summary>Label parts for pinned vessels (same codes as above): name and telemetry always, Telem+ and fuel off.</summary>
        private static readonly int[] PinnedModes = { 2, 2, 0, 0 };

        public static int PinnedModeFor(int field) { return PinnedModes[field]; }

        public static void SetPinnedMode(int field, int mode)
        {
            if (field == LabelName) { PinnedModes[0] = 2; return; }   // a pinned vessel's name is always shown
            bool canBeOff = field == LabelAdv || field == LabelFuel;
            PinnedModes[field] = Math.Max(canBeOff ? 0 : 1, Math.Min(2, mode));
        }

        /// <summary>Label parts for the current vessel and its target (same codes as for the vessel types).</summary>
        private static readonly int[] CurrentModes = { 2, 1, 0, 0 };
        private static readonly int[] TargetModes = { 2, 1, 0, 0 };

        public static int RoleModeFor(bool current, int field) { return (current ? CurrentModes : TargetModes)[field]; }

        public static void SetRoleMode(bool current, int field, int mode)
        {
            int[] m = current ? CurrentModes : TargetModes;
            bool canBeOff = field == LabelAdv || field == LabelFuel;
            if (mode == 0 && !canBeOff) mode = 1;
            m[field] = Math.Max(0, Math.Min(2, mode));
        }

        /// <summary>The mode that applies to one vessel: pinned, then current vessel, then target vessel, then its type.</summary>
        public static int ResolveMode(bool pinned, bool isCurrent, bool isTarget, VesselType t, int field)
        {
            if (pinned) return PinnedModeFor(field);
            if (isCurrent) return CurrentModes[field];
            if (isTarget) return TargetModes[field];
            return LabelModeFor(t, field);
        }

        private static int PinnedResetDefault(int field) { return field == 0 ? 2 : (field >= 2 ? 0 : 1); }

        public static void ResetLabelModes()
        {
            for (int i = 0; i < 4; i++) { CurrentModes[i] = PinnedResetDefault(i); TargetModes[i] = PinnedResetDefault(i); }
            PinnedModes[0] = 2; PinnedModes[1] = 2; PinnedModes[2] = 0; PinnedModes[3] = 0;
            LabelModes.Clear();
            DefaultLabelMode = 1;
        }

        private static string LabelModesToString()
        {
            string r = "";
            foreach (KeyValuePair<VesselType, int[]> kv in LabelModes)
                r += (r.Length > 0 ? "," : "") + kv.Key + "=" + kv.Value[0] + kv.Value[1] + kv.Value[2] + kv.Value[3];
            return r;
        }

        private static void LabelModesFromString(string text)
        {
            if (string.IsNullOrEmpty(text)) return;
            foreach (string piece in text.Split(','))
            {
                string[] kv = piece.Split('=');
                VesselType vt;
                if (kv.Length != 2 || !Enum.TryParse<VesselType>(kv[0].Trim(), true, out vt)) continue;
                string d = kv[1].Trim();
                if (d.Length != 4) continue;
                for (int i = 0; i < 4; i++)
                {
                    int m = d[i] - '0';
                    if (m >= 0 && m <= 2) SetLabelMode(vt, i, m);
                }
            }
        }

        /// <summary>Master switch: false restores the stock icons and stops all photographing.</summary>
        public static bool Enabled = true;

        /// <summary>Build icons for unloaded vessels from the save's part data.</summary>
        public static bool Backfill = true;

        /// <summary>
        /// RealDirection: the icon follows the craft's real attitude as seen in the map (falls back to the orbit's
        /// direction of travel when the attitude is unknown). Fixed: every icon keeps the angle it was photographed at,
        /// turned by FixedRotation degrees.
        /// </summary>
        public static IconOrientation Orientation = IconOrientation.RealDirection;

        /// <summary>Extra turn in degrees for the Fixed orientation.</summary>
        public static float FixedRotation = -20f;

        /// <summary>Re-photograph the flown vessel several times a second while the map is open (live view).</summary>
        public static bool Animated = false;
        public static float AnimatedFps = 8f;

        /// <summary>Largest share of the frame time animation may use; it slows down on heavy craft to stay within it.</summary>
        public static float AnimatedBudget = 0.03f;


        /// <summary>Brightness of the icon pictures (1 = as photographed).</summary>
        public static float Exposure = 1f;

        /// <summary>Seconds map icons take to fade in and out when they appear or disappear (0 = off).</summary>
        public static float FadeSeconds = 0.2f;

        /// <summary>Types the menu offers a switch for.</summary>
        public static readonly VesselType[] MenuTypes =
        {
            VesselType.Ship, VesselType.Plane, VesselType.Probe, VesselType.Lander,
            VesselType.Rover, VesselType.Station, VesselType.Base, VesselType.Relay,
            VesselType.EVA
        };

        /// <summary>Give debris an icon too (off by default).</summary>
        public static bool ShowDebris = true;

        /// <summary>Multiplies the on-screen size of the icon (1.0 = stock size).</summary>
        public static float MapIconScale = 1f;
        public static float ListIconScale = 1f;

        /// <summary>
        /// false (default): icons are drawn in their true colours. true: keep whatever tint stock or theme code
        /// applies to the icon (e.g. a ZTheme highlight colour), which multiplies the snapshot's colours.
        /// </summary>
        public static bool KeepStockTint = false;

        /// <summary>
        /// Hide any other icon image sitting on top of the snapshot on a map node (same place, similar size),
        /// which is how the stock vessel icon shows through.
        /// </summary>
        public static bool HideOverlappingIcons = true;

        private static readonly HashSet<string> HideObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Troubleshooting overrides: name of the GameObject holding the icon image.</summary>
        public static string MapIconObject = "";
        public static string ListIconObject = "";

        private static readonly HashSet<VesselType> CaptureTypes = new HashSet<VesselType>
        {
            VesselType.Ship, VesselType.Plane, VesselType.Probe, VesselType.Lander,
            VesselType.Rover, VesselType.Station, VesselType.Base, VesselType.Relay,
            VesselType.EVA
        };

        private static bool loaded;

        /// <summary>True if the user listed this UI object name in hideObjects.</summary>
        public static bool IsHideListed(string objectName)
        {
            return HideObjects.Count > 0 && HideObjects.Contains(objectName);
        }

        /// <summary>Labels and the hover ring work for every real vessel type, whether or not its icon is replaced.</summary>
        public static bool LabelsApplyTo(VesselType type)
        {
            return type != VesselType.Flag && type != VesselType.SpaceObject && type != VesselType.Unknown;
        }

        public static bool ShouldCapture(VesselType type)
        {
            if (type == VesselType.Debris) return ShowDebris;
            if (type == VesselType.Flag) return false;        // flags keep their stock icon
            return CaptureTypes.Contains(type);
        }

        public static bool IsTypeEnabled(VesselType t)
        {
            return CaptureTypes.Contains(t);
        }

        public static void SetTypeEnabled(VesselType t, bool on)
        {
            if (on) CaptureTypes.Add(t); else CaptureTypes.Remove(t);
        }

        private static void ReadOrientation(string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            string v = value.Trim().Replace(" ", "");
            if (v.Equals("Fixed", StringComparison.OrdinalIgnoreCase) || v.Equals("Upright", StringComparison.OrdinalIgnoreCase))
                Orientation = IconOrientation.Fixed;
            else if (v.Equals("RealDirection", StringComparison.OrdinalIgnoreCase) || v.Equals("Ship", StringComparison.OrdinalIgnoreCase) ||
                     v.Equals("Orbit", StringComparison.OrdinalIgnoreCase))
                Orientation = IconOrientation.RealDirection;
        }

        private static void ParseTypes(string types)
        {
            if (string.IsNullOrEmpty(types)) return;
            List<VesselType> parsed = new List<VesselType>();
            foreach (string piece in types.Split(','))
            {
                VesselType vt;
                if (Enum.TryParse<VesselType>(piece.Trim(), true, out vt)) parsed.Add(vt);
            }
            if (parsed.Count == 0) return;
            CaptureTypes.Clear();
            foreach (VesselType p in parsed) CaptureTypes.Add(p);
        }

        private static string UserFile
        {
            get
            {
                return System.IO.Path.Combine(KSPUtil.ApplicationRootPath,
                    "GameData/RealShipIcons/PluginData/user.settings");
            }
        }

        /// <summary>Saves the values the in-game menu can change (the cfg file is never rewritten).</summary>
        public static void SaveUser() { SaveUserTo(UserFile); }

        private static bool SaveUserTo(string file)
        {
            try
            {
                ConfigNode n = new ConfigNode("REAL_SHIP_ICONS_USER");
                n.AddValue("mapIconScale", MapIconScale.ToString("0.###", CultureInfo.InvariantCulture));
                n.AddValue("listIconScale", ListIconScale.ToString("0.###", CultureInfo.InvariantCulture));
                n.AddValue("orientationMode", Orientation.ToString());
                n.AddValue("animatedMode", Animated.ToString());
                n.AddValue("enabled", Enabled.ToString());
                n.AddValue("quality", Quality.ToString(CultureInfo.InvariantCulture));
                n.AddValue("spreadLabels", SpreadLabels.ToString());
                n.AddValue("orbitTrails", OrbitTrails.ToString());
                n.AddValue("customLabels", CustomLabels.ToString());
                n.AddValue("hoverGrow", HoverGrow.ToString());
                n.AddValue("iconOutline", IconOutline.ToString());
                n.AddValue("accentStripes", AccentStripes.ToString());
                n.AddValue("notesEnabled", NotesEnabled.ToString());
                n.AddValue("dropdownButton", DropdownButton.ToString());
                n.AddValue("dropdownOpen", DropdownOpen.ToString());
                n.AddValue("hoverArea3", HoverArea.ToString("0.###", CultureInfo.InvariantCulture));
                n.AddValue("advVersion", AdvVersion);
                n.AddValue("advSplit", AdvSplit.ToString(CultureInfo.InvariantCulture));
                n.AddValue("notesMode", NotesMode.ToString(CultureInfo.InvariantCulture));
                n.AddValue("pinnedEnabled", PinnedEnabled.ToString());
                n.AddValue("advTopics4", AdvTopics.ToString(CultureInfo.InvariantCulture));
                n.AddValue("advOrder", AdvOrderToString());
                n.AddValue("labelScale", LabelScale.ToString("0.###", CultureInfo.InvariantCulture));
                n.AddValue("labelBox", LabelBox.ToString());
                n.AddValue("labelModes2", LabelModesToString());
                n.AddValue("labelPinned", "" + PinnedModes[0] + PinnedModes[1] + PinnedModes[2] + PinnedModes[3]);
                n.AddValue("labelCurrent", "" + CurrentModes[0] + CurrentModes[1] + CurrentModes[2] + CurrentModes[3]);
                n.AddValue("labelTarget", "" + TargetModes[0] + TargetModes[1] + TargetModes[2] + TargetModes[3]);
                n.AddValue("trailLength", TrailLength.ToString("0.###", CultureInfo.InvariantCulture));
                n.AddValue("exposure", Exposure.ToString("0.###", CultureInfo.InvariantCulture));
                string typeList = "";
                foreach (VesselType t in CaptureTypes) typeList += (typeList.Length > 0 ? ", " : "") + t;
                n.AddValue("vesselTypes", typeList.Length > 0 ? typeList : "None");
                n.AddValue("influence", SizeGrowth.ToString("0.###", CultureInfo.InvariantCulture));
                n.AddValue("minIconSize", MinSizeScale.ToString("0.###", CultureInfo.InvariantCulture));
                n.AddValue("showDebris", ShowDebris.ToString());
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
                n.Save(file);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not save menu settings: " + ex.Message);
                return false;
            }
        }

        // ---- presets: a named copy of all menu settings (not pins, notes or per-vessel cameras) ----

        private static string PresetDir
        {
            get { return System.IO.Path.Combine(KSPUtil.ApplicationRootPath, "GameData/RealShipIcons/PluginData/Presets"); }
        }

        /// <summary>Keeps letters, digits, space, - and _ (the name becomes a file name).</summary>
        public static string CleanPresetName(string name)
        {
            string r = "";
            foreach (char c in (name ?? ""))
                if (char.IsLetterOrDigit(c) || c == ' ' || c == '-' || c == '_') r += c;
            r = r.Trim();
            return r.Length > 24 ? r.Substring(0, 24).Trim() : r;
        }

        public static List<string> PresetNames()
        {
            List<string> list = new List<string>();
            try
            {
                if (System.IO.Directory.Exists(PresetDir))
                    foreach (string f in System.IO.Directory.GetFiles(PresetDir, "*.cfg"))
                        list.Add(System.IO.Path.GetFileNameWithoutExtension(f));
                list.Sort(StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception ex) { Log.Warn("Could not list presets: " + ex.Message); }
            return list;
        }

        public static bool SavePreset(string name)
        {
            name = CleanPresetName(name);
            return name.Length > 0 && SaveUserTo(System.IO.Path.Combine(PresetDir, name + ".cfg"));
        }

        public static bool LoadPreset(string name)
        {
            bool open = DropdownOpen;                  // the shared dropdown state is not part of a preset
            bool ok = LoadUserFrom(System.IO.Path.Combine(PresetDir, CleanPresetName(name) + ".cfg"));
            DropdownOpen = open;
            if (ok) SaveUser();
            return ok;
        }

        public static void DeletePreset(string name)
        {
            try
            {
                string f = System.IO.Path.Combine(PresetDir, CleanPresetName(name) + ".cfg");
                if (System.IO.File.Exists(f)) System.IO.File.Delete(f);
            }
            catch (Exception ex) { Log.Warn("Could not delete preset: " + ex.Message); }
        }

        private static void LoadUser() { LoadUserFrom(UserFile); }

        private static bool LoadUserFrom(string file)
        {
            try
            {
                if (!System.IO.File.Exists(file)) return false;
                ConfigNode n = ConfigNode.Load(file);
                if (n == null) return false;
                ReadFloat(n, "mapIconScale", ref MapIconScale, 0.25f, 5f);
                ReadFloat(n, "listIconScale", ref ListIconScale, 0.25f, 5f);
                ReadFloat(n, "influence", ref SizeGrowth, 0.1f, 2.5f);
                ReadFloat(n, "minIconSize", ref MinSizeScale, 0.25f, 3f);
                ReadBool(n, "animatedMode", ref Animated);
                ReadBool(n, "enabled", ref Enabled);
                ReadInt(n, "quality", ref Quality, 0, 2);
                ReadBool(n, "spreadLabels", ref SpreadLabels);
                ReadBool(n, "orbitTrails", ref OrbitTrails);
                ReadBool(n, "customLabels", ref CustomLabels);
                ReadBool(n, "hoverGrow", ref HoverGrow);
                ReadBool(n, "iconOutline", ref IconOutline);
                ReadBool(n, "accentStripes", ref AccentStripes);
                ReadBool(n, "notesEnabled", ref NotesEnabled);
                ReadFloat(n, "hoverArea3", ref HoverArea, 0.2f, 2f);
                ReadBool(n, "dropdownButton", ref DropdownButton);
                ReadBool(n, "dropdownOpen", ref DropdownOpen);
                ReadInt(n, "notesMode", ref NotesMode, 1, 2);
                ReadBool(n, "pinnedEnabled", ref PinnedEnabled);
                ReadAdvTopics(n);
                ReadFloat(n, "trailLength", ref TrailLength, 0.05f, 0.9f);
                ReadFloat(n, "labelScale", ref LabelScale, 0.1f, 2.5f);
                ReadBool(n, "labelBox", ref LabelBox);
                LabelModesFromString(n.GetValue("labelModes2"));
                string pm = n.GetValue("labelPinned");
                if (pm != null && pm.Trim().Length == 4)
                    for (int i = 0; i < 4; i++) { int m = pm.Trim()[i] - '0'; if (m >= 0 && m <= 2) SetPinnedMode(i, m); }                for (int r = 0; r < 2; r++)
                {
                    string rm = n.GetValue(r == 0 ? "labelCurrent" : "labelTarget");
                    if (rm != null && rm.Trim().Length == 4)
                        for (int i = 0; i < 4; i++) { int m = rm.Trim()[i] - '0'; if (m >= 0 && m <= 2) SetRoleMode(r == 0, i, m); }
                }

                ReadBool(n, "showDebris", ref ShowDebris);
                ReadFloat(n, "exposure", ref Exposure, 0.3f, 2.5f);
                ReadOrientation(n.GetValue("orientationMode"));
                string ut = n.GetValue("vesselTypes");
                if (ut != null && ut.Trim().Equals("None", StringComparison.OrdinalIgnoreCase)) CaptureTypes.Clear();
                else ParseTypes(ut);
                return true;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not read menu settings: " + ex.Message);
                return false;
            }
        }

        /// <summary>On-screen size multiplier for a craft whose longest dimension is extent metres.</summary>
        public static float SizeScaleFor(float extent)
        {
            if (extent <= 0.01f) return 1f;
            float s = Mathf.Pow(extent / Mathf.Max(0.5f, SizeReference), SizeExponent * SizeGrowth);
            return Mathf.Clamp(s, MinSizeScale, Mathf.Max(MinSizeScale, MaxSizeScale));
        }

        /// <summary>Texture long side in pixels: bigger craft get more detail, up to MaxIconSize.</summary>
        public static int LongSideFor(float sizeScale)
        {
            float f = 1f + (sizeScale - 1f) * 0.45f;
            float baseSize = IconSize * TexMul;
            float maxSize = Mathf.Max(baseSize, MaxIconSize * TexMul);
            int v = Mathf.RoundToInt(baseSize * f / 32f) * 32;
            return Mathf.Clamp(v, Mathf.Max(32, Mathf.RoundToInt(baseSize / 32f) * 32), Mathf.RoundToInt(maxSize / 32f) * 32);
        }

        public static void EnsureLoaded()
        {
            if (loaded) return;
            if (GameDatabase.Instance == null || !GameDatabase.Instance.IsReady()) return;
            loaded = true;

            foreach (ConfigNode n in GameDatabase.Instance.GetConfigNodes("REAL_SHIP_ICONS_SETTINGS"))
            {
                ReadInt(n, "iconSize", ref IconSize, 32, 512);
                ReadInt(n, "maxIconSize", ref MaxIconSize, 32, 512);
                ReadFloat(n, "refreshSeconds", ref RefreshSeconds, 2f, 3600f);
                ReadInt(n, "captureLayer", ref CaptureLayer, 1, 31);
                ReadFloat(n, "padding", ref Padding, 1f, 2f);
                ReadFloat(n, "viewYaw", ref ViewYaw, -180f, 180f);
                ReadFloat(n, "viewPitch", ref ViewPitch, -80f, 80f);
                ReadFloat(n, "mapIconScale", ref MapIconScale, 0.25f, 5f);
                ReadFloat(n, "listIconScale", ref ListIconScale, 0.25f, 5f);
                ReadFloat(n, "sizeReferenceMeters", ref SizeReference, 0.5f, 500f);
                ReadFloat(n, "sizeExponent", ref SizeExponent, 0f, 2f);
                ReadFloat(n, "sizeInfluence", ref SizeGrowth, 0.1f, 2.5f);
                ReadBool(n, "enabled", ref Enabled);
                ReadInt(n, "quality", ref Quality, 0, 2);
                ReadBool(n, "spreadLabels", ref SpreadLabels);
                ReadFloat(n, "spreadRangeKm", ref SpreadRangeKm, 1f, 100000f);
                ReadBool(n, "orbitTrails", ref OrbitTrails);
                ReadBool(n, "customLabels", ref CustomLabels);
                ReadBool(n, "hoverGrow", ref HoverGrow);
                ReadBool(n, "iconOutline", ref IconOutline);
                ReadBool(n, "accentStripes", ref AccentStripes);
                ReadBool(n, "notesEnabled", ref NotesEnabled);
                ReadFloat(n, "hoverArea3", ref HoverArea, 0.2f, 2f);
                ReadBool(n, "dropdownButton", ref DropdownButton);
                ReadBool(n, "dropdownOpen", ref DropdownOpen);
                ReadInt(n, "notesMode", ref NotesMode, 1, 2);
                ReadBool(n, "pinnedEnabled", ref PinnedEnabled);
                ReadAdvTopics(n);
                ReadFloat(n, "trailLength", ref TrailLength, 0.05f, 0.9f);
                ReadInt(n, "labelMode", ref DefaultLabelMode, 0, 3);
                ReadFloat(n, "labelScale", ref LabelScale, 0.1f, 2.5f);
                ReadBool(n, "labelBox", ref LabelBox);
                ReadFloat(n, "minSizeScale", ref MinSizeScale, 0.25f, 3f);
                ReadFloat(n, "maxSizeScale", ref MaxSizeScale, 0.25f, 16f);

                ReadBool(n, "debug", ref Log.Verbose);
                ReadBool(n, "backfill", ref Backfill);
                ReadBool(n, "showDebris", ref ShowDebris);
                ReadBool(n, "keepStockTint", ref KeepStockTint);
                ReadBool(n, "hideOverlappingIcons", ref HideOverlappingIcons);

                string hideNames = n.GetValue("hideObjects");
                if (!string.IsNullOrEmpty(hideNames))
                {
                    foreach (string item in hideNames.Split(','))
                    {
                        string trimmed = item.Trim();
                        if (trimmed.Length > 0) HideObjects.Add(trimmed);
                    }
                }

                NoseMode nm;
                string nose = n.GetValue("noseDirection");
                if (!string.IsNullOrEmpty(nose) && Enum.TryParse<NoseMode>(nose.Trim(), true, out nm)) Nose = nm;

                string s = n.GetValue("mapIconObject");
                if (!string.IsNullOrEmpty(s)) MapIconObject = s.Trim();
                s = n.GetValue("listIconObject");
                if (!string.IsNullOrEmpty(s)) ListIconObject = s.Trim();

                ParseTypes(n.GetValue("captureTypes"));
                ReadFloat(n, "iconExposure", ref Exposure, 0.3f, 2.5f);
                ReadFloat(n, "fadeSeconds", ref FadeSeconds, 0f, 3f);
                ReadOrientation(n.GetValue("orientation"));
                ReadFloat(n, "fixedRotation", ref FixedRotation, -180f, 180f);
                ReadBool(n, "animated", ref Animated);
                ReadFloat(n, "animatedFps", ref AnimatedFps, 1f, 30f);
                float budgetPercent = AnimatedBudget * 100f;
                ReadFloat(n, "animatedBudgetPercent", ref budgetPercent, 0.5f, 20f);
                AnimatedBudget = budgetPercent / 100f;
            }

            LoadUser();

            Log.Info("Settings: icon " + IconSize + "-" + MaxIconSize + "px, view yaw " + ViewYaw + " pitch " + ViewPitch +
                     ", backfill " + Backfill + ", capture layer " + CaptureLayer + ".");
        }

        private static void ReadBool(ConfigNode n, string key, ref bool field)
        {
            bool v;
            if (bool.TryParse(n.GetValue(key), out v)) field = v;
        }

        private static void ReadInt(ConfigNode n, string key, ref int field, int min, int max)
        {
            int v;
            if (int.TryParse(n.GetValue(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out v))
                field = Math.Max(min, Math.Min(max, v));
        }

        private static void ReadFloat(ConfigNode n, string key, ref float field, float min, float max)
        {
            float v;
            if (float.TryParse(n.GetValue(key), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                field = Math.Max(min, Math.Min(max, v));
        }
    }
}
