using System;
using System.Collections.Generic;
using UnityEngine;

namespace RealShipIcons
{
    /// <summary>
    /// Per-vessel pins and notes. Stored in GameData/RealShipIcons/PluginData/marks.cfg (separate from the
    /// menu settings, so "Reset this tab" never wipes them).
    /// </summary>
    internal static class VesselMarks
    {
        public const int MaxNoteLength = 140;

        private static readonly HashSet<Guid> pinned = new HashSet<Guid>();
        private static readonly Dictionary<Guid, string> notes = new Dictionary<Guid, string>();
        private static readonly HashSet<Guid> expanded = new HashSet<Guid>();   // vessels whose Telemetry+ was expanded with the chevron
        private static bool loaded;

        private static string FileName
        {
            get
            {
                string dir = System.IO.Path.Combine(KSPUtil.ApplicationRootPath, "GameData/RealShipIcons/PluginData");
                return System.IO.Path.Combine(dir, "marks.cfg");
            }
        }

        private static void EnsureLoaded()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                if (!System.IO.File.Exists(FileName)) return;
                ConfigNode n = ConfigNode.Load(FileName);
                if (n == null) return;
                string p = n.GetValue("pinned");
                if (!string.IsNullOrEmpty(p))
                    foreach (string s in p.Split(','))
                    {
                        Guid g;
                        if (Guid.TryParse(s.Trim(), out g)) pinned.Add(g);
                    }
                string ex = n.GetValue("expanded");
                if (!string.IsNullOrEmpty(ex))
                    foreach (string s2 in ex.Split(','))
                    {
                        Guid g2;
                        if (Guid.TryParse(s2.Trim(), out g2)) expanded.Add(g2);
                    }
                foreach (ConfigNode nn in n.GetNodes("NOTE"))
                {
                    Guid g;
                    string text = nn.GetValue("text");
                    if (Guid.TryParse(nn.GetValue("id") ?? "", out g) && !string.IsNullOrEmpty(text)) notes[g] = text;
                }
            }
            catch (Exception ex) { Log.Warn("Could not read pins and notes: " + ex.Message); }
        }

        private static void Save()
        {
            try
            {
                ConfigNode n = new ConfigNode("REAL_SHIP_ICONS_MARKS");
                string p = "";
                foreach (Guid g in pinned) p += (p.Length > 0 ? "," : "") + g.ToString();
                n.AddValue("pinned", p);
                string ex = "";
                foreach (Guid g in expanded) ex += (ex.Length > 0 ? "," : "") + g.ToString();
                n.AddValue("expanded", ex);
                foreach (KeyValuePair<Guid, string> kv in notes)
                {
                    ConfigNode nn = n.AddNode("NOTE");
                    nn.AddValue("id", kv.Key.ToString());
                    nn.AddValue("text", kv.Value);
                }
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FileName));
                n.Save(FileName);
            }
            catch (Exception ex) { Log.Warn("Could not save pins and notes: " + ex.Message); }
        }

        public static bool IsPinned(Guid id) { EnsureLoaded(); return pinned.Contains(id); }

        public static void SetPinned(Guid id, bool on)
        {
            EnsureLoaded();
            bool changed = on ? pinned.Add(id) : pinned.Remove(id);
            if (!on) expanded.Remove(id);      // an unpinned vessel follows the shared dropdown state again
            if (changed) Save();
        }

        public static bool IsExpanded(Guid id) { EnsureLoaded(); return expanded.Contains(id); }

        public static void SetExpanded(Guid id, bool on)
        {
            EnsureLoaded();
            if (on ? expanded.Add(id) : expanded.Remove(id)) Save();
        }

        public static string GetNote(Guid id)
        {
            EnsureLoaded();
            string t;
            return notes.TryGetValue(id, out t) ? t : "";
        }

        public static void SetNote(Guid id, string text)
        {
            EnsureLoaded();
            text = (text ?? "").Replace("\n", " ").Replace("\r", " ").Trim();
            if (text.Length > MaxNoteLength) text = text.Substring(0, MaxNoteLength);
            string old;
            notes.TryGetValue(id, out old);
            if ((old ?? "") == text) return;
            if (text.Length == 0) notes.Remove(id); else notes[id] = text;
            Save();
        }
    }
}
