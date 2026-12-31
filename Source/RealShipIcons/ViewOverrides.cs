using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace RealShipIcons
{
    /// <summary>A hand-made camera setup for one vessel's icon.</summary>
    internal struct ViewOverride
    {
        public float Yaw;
        public float Pitch;
        public float Roll;      // turns the picture (degrees, counter-clockwise)
        public int Layout;      // 0 = automatic, 1 = nose up, 2 = nose right
        public bool Flip;       // turn the craft upside down in the picture
    }

    /// <summary>
    /// Per-vessel camera overrides, saved with the save game in saves/&lt;save&gt;/RealShipIcons/views.cfg.
    /// Vessels without an entry use the global camera settings.
    /// </summary>
    internal static class ViewOverrides
    {
        private static readonly Dictionary<Guid, ViewOverride> Items = new Dictionary<Guid, ViewOverride>();
        private static string currentSave;

        private static string FileFor(string save)
        {
            if (string.IsNullOrEmpty(save)) return null;
            return Path.Combine(Path.Combine(Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "saves"), save),
                "RealShipIcons"), "views.cfg");
        }

        private static void EnsureSave()
        {
            string save = HighLogic.SaveFolder;
            if (save == currentSave) return;
            currentSave = save;
            Items.Clear();

            try
            {
                string file = FileFor(save);
                if (file == null || !File.Exists(file)) return;
                ConfigNode root = ConfigNode.Load(file);
                if (root == null) return;
                foreach (ConfigNode n in root.GetNodes("VIEW"))
                {
                    Guid id;
                    if (!Guid.TryParse(n.GetValue("id"), out id)) continue;
                    ViewOverride o = new ViewOverride();
                    float f;
                    int i;
                    bool b;
                    if (float.TryParse(n.GetValue("yaw"), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) o.Yaw = f;
                    if (float.TryParse(n.GetValue("pitch"), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) o.Pitch = f;
                    if (float.TryParse(n.GetValue("roll"), NumberStyles.Float, CultureInfo.InvariantCulture, out f)) o.Roll = f;
                    if (int.TryParse(n.GetValue("layout"), NumberStyles.Integer, CultureInfo.InvariantCulture, out i)) o.Layout = Mathf.Clamp(i, 0, 2);
                    if (bool.TryParse(n.GetValue("flip"), out b)) o.Flip = b;
                    Items[id] = o;
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Could not read vessel camera overrides: " + ex.Message);
            }
        }

        public static bool TryGet(Guid id, out ViewOverride o)
        {
            EnsureSave();
            return Items.TryGetValue(id, out o);
        }

        public static void Set(Guid id, ViewOverride o)
        {
            EnsureSave();
            Items[id] = o;
            Save();
        }

        public static void Remove(Guid id)
        {
            EnsureSave();
            if (Items.Remove(id)) Save();
        }

        private static void Save()
        {
            try
            {
                string file = FileFor(currentSave);
                if (file == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(file));

                ConfigNode root = new ConfigNode();
                foreach (KeyValuePair<Guid, ViewOverride> kv in Items)
                {
                    ConfigNode n = root.AddNode("VIEW");
                    n.AddValue("id", kv.Key.ToString("N"));
                    n.AddValue("yaw", kv.Value.Yaw.ToString("0.#", CultureInfo.InvariantCulture));
                    n.AddValue("pitch", kv.Value.Pitch.ToString("0.#", CultureInfo.InvariantCulture));
                    n.AddValue("roll", kv.Value.Roll.ToString("0.#", CultureInfo.InvariantCulture));
                    n.AddValue("layout", kv.Value.Layout.ToString(CultureInfo.InvariantCulture));
                    n.AddValue("flip", kv.Value.Flip.ToString());
                }
                root.Save(file);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not save vessel camera overrides: " + ex.Message);
            }
        }
    }
}
