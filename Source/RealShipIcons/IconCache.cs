using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;

namespace RealShipIcons
{
    internal sealed class IconEntry
    {
        public Guid Id;
        public Texture2D Texture;
        public Sprite Sprite;
        public int Hash;
        public bool Dirty;
        public float LastWrite;

        /// <summary>Longest dimension of the craft in metres (0 = unknown).</summary>
        public float Extent;

        /// <summary>Drawn this much bigger when the picture is stretched to fit engine exhausts, so the craft itself keeps its size.</summary>
        public float Comp = 1f;

        /// <summary>The photographed pixels, before the exposure setting is applied.</summary>
        public Color32[] Base;
        public float Exposure = 1f;

        /// <summary>The craft's nose in the vessel's own space, and whether the picture shows it pointing right (else up).</summary>
        public bool HasNose;
        public Vector3 NoseLocal;
        public float NoseAngle = 90f;

        /// <summary>How much bigger than a stock icon this craft's icon is drawn on the map.</summary>
        public float SizeScale { get { return Settings.SizeScaleFor(Extent); } }
    }

    /// <summary>
    /// Holds each vessel's latest snapshot as a texture + sprite, and persists it as a PNG under
    /// saves/&lt;save&gt;/RealShipIcons/ so the tracking station can show vessels that are not loaded.
    /// An index.cfg next to the PNGs remembers each craft's size; an icon without an index entry comes from an
    /// older version of this mod and is rebuilt by the backfill.
    ///
    /// Compatibility notes (HUDReplacer, ZTheme and other texture-replacement mods):
    ///  - Files live under saves/, not GameData, so GameDatabase and texture packs never see them.
    ///  - Every texture and sprite gets a unique "RSI_&lt;vessel id&gt;" name. Replacement mods match by name,
    ///    so they can never mistake a snapshot for one of their targets.
    ///  - Existing textures are updated in place where possible, so the Sprite object (and anything holding
    ///    it) stays valid.
    /// </summary>
    internal static class IconCache
    {
        private static readonly Dictionary<Guid, IconEntry> Entries = new Dictionary<Guid, IconEntry>();
        private static readonly HashSet<Guid> NoFile = new HashSet<Guid>();
        private static readonly Dictionary<Guid, float> Extents = new Dictionary<Guid, float>();
        private struct Orient
        {
            public Vector3 Nose;
            public float Angle;
        }

        private static readonly Dictionary<Guid, Orient> Orients = new Dictionary<Guid, Orient>();
        private static Color32[] scratch;
        private static readonly HashSet<Guid> Stale = new HashSet<Guid>();
        private static string currentSave;
        private static bool indexDirty;
        private static float lastIndexWrite;

        private static string FolderFor(string save)
        {
            if (string.IsNullOrEmpty(save)) return null;
            return Path.Combine(Path.Combine(Path.Combine(KSPUtil.ApplicationRootPath, "saves"), save),
                "RealShipIcons");
        }

        private static string FileFor(string save, Guid id)
        {
            string folder = FolderFor(save);
            return folder == null ? null : Path.Combine(folder, id.ToString("N") + ".png");
        }

        private static string IndexFile(string save)
        {
            string folder = FolderFor(save);
            return folder == null ? null : Path.Combine(folder, "index.cfg");
        }

        /// <summary>Switches to the current save's folder, flushing and discarding the previous save's icons.</summary>
        private static void EnsureSave()
        {
            string save = HighLogic.SaveFolder;
            if (save == currentSave) return;

            if (currentSave != null) FlushDirty(true);
            foreach (IconEntry e in Entries.Values)
            {
                if (e.Sprite != null) UnityEngine.Object.Destroy(e.Sprite);
                if (e.Texture != null) UnityEngine.Object.Destroy(e.Texture);
            }
            Entries.Clear();
            NoFile.Clear();
            Extents.Clear();
            Orients.Clear();
            Stale.Clear();
            indexDirty = false;
            currentSave = save;

            LoadIndex();
        }

        /// <summary>True if this vessel has an icon made by the current version (it has a size on record).</summary>
        public static bool HasCurrent(Guid id)
        {
            EnsureSave();
            return Extents.ContainsKey(id) && !Stale.Contains(id);
        }

        /// <summary>Marks one vessel's icon as out of date so it is rebuilt.</summary>
        public static void Invalidate(Guid id)
        {
            EnsureSave();
            if (Extents.ContainsKey(id)) Stale.Add(id);
        }

        /// <summary>Marks every icon as out of date (e.g. after the viewing angle changed) so it is rebuilt.</summary>
        public static void InvalidateAll()
        {
            EnsureSave();
            foreach (Guid id in Extents.Keys) Stale.Add(id);
        }

        /// <summary>The vessel's icon, loading it from disk on first request; null if it has never been photographed.</summary>
        public static IconEntry Get(Guid id)
        {
            EnsureSave();

            IconEntry e;
            if (Entries.TryGetValue(id, out e)) return e;
            if (NoFile.Contains(id)) return null;

            string file = FileFor(currentSave, id);
            if (file == null || !File.Exists(file))
            {
                NoFile.Add(id);
                return null;
            }

            try
            {
                byte[] bytes = File.ReadAllBytes(file);
                Texture2D tex = new Texture2D(2, 2, TextureFormat.ARGB32, true);
                if (!ImageConversion.LoadImage(tex, bytes))
                {
                    UnityEngine.Object.Destroy(tex);
                    NoFile.Add(id);
                    return null;
                }
                e = MakeEntry(id, tex);
                e.Base = tex.GetPixels32();
                float extent;
                if (Extents.TryGetValue(id, out extent)) e.Extent = extent;
                CopyOrient(id, e);
                Entries[id] = e;
                return e;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not load icon " + file + ": " + ex.Message);
                NoFile.Add(id);
                return null;
            }
        }

        /// <summary>Stores a fresh snapshot, updating the existing texture in place when there is one.</summary>
        /// <returns>true if the picture differs from the previous one</returns>
        public static bool Store(Guid id, SnapshotResult r)
        {
            EnsureSave();
            int width = r.Width, height = r.Height;
            float extent = r.Extent;

            IconEntry e;
            if (!Entries.TryGetValue(id, out e))
            {
                Texture2D tex = new Texture2D(width, height, TextureFormat.ARGB32, true);
                e = MakeEntry(id, tex);
                Entries[id] = e;
                NoFile.Remove(id);
            }
            else if (e.Texture.width != width || e.Texture.height != height)
            {
                // the craft's shape or size class changed since the last picture
                e.Texture.Resize(width, height, TextureFormat.ARGB32, true);
                if (e.Sprite != null) UnityEngine.Object.Destroy(e.Sprite);
                e.Sprite = MakeSprite(e.Texture, id);
            }

            if (e.Base == null || e.Base.Length != r.Pixels.Length) e.Base = new Color32[r.Pixels.Length];
            Array.Copy(r.Pixels, e.Base, r.Pixels.Length);
            e.Exposure = -1f;               // force the texture to be filled with the current exposure
            ApplyExposure(e);
            e.Extent = extent;
            if (r.Comp > 0f) e.Comp = r.Comp;
            Stale.Remove(id);

            float old;
            if (!Extents.TryGetValue(id, out old) || Mathf.Abs(old - extent) > 0.02f * Mathf.Max(0.01f, old))
            {
                Extents[id] = extent;
                indexDirty = true;
            }

            if (r.HasNose)
            {
                Orient o;
                if (!Orients.TryGetValue(id, out o) || (o.Nose - r.NoseLocal).sqrMagnitude > 0.0004f || Mathf.Abs(o.Angle - r.NoseAngle) > 0.5f)
                {
                    Orient n = new Orient();
                    n.Nose = r.NoseLocal;
                    n.Angle = r.NoseAngle;
                    Orients[id] = n;
                    indexDirty = true;
                }
                CopyOrient(id, e);
            }

            int h = HashOf(e.Base);
            if (h != e.Hash)
            {
                e.Hash = h;
                e.Dirty = true;
                return true;
            }
            return false;
        }

        private static void CopyOrient(Guid id, IconEntry e)
        {
            Orient o;
            if (Orients.TryGetValue(id, out o))
            {
                e.HasNose = true;
                e.NoseLocal = o.Nose;
                e.NoseAngle = o.Angle;
            }
        }

        public static bool NeedsExposure(IconEntry e)
        {
            return e.Base != null && Mathf.Abs(e.Exposure - Settings.Exposure) > 0.002f;
        }

        /// <summary>Fills the entry's texture with its photographed pixels multiplied by the exposure setting.</summary>
        public static void ApplyExposure(IconEntry e)
        {
            Color32[] src = e.Base;
            if (src == null || e.Texture == null) return;

            float g = Settings.Exposure;
            if (Mathf.Abs(g - 1f) < 0.002f)
            {
                e.Texture.SetPixels32(src);
            }
            else
            {
                if (scratch == null || scratch.Length < src.Length) scratch = new Color32[src.Length];
                for (int i = 0; i < src.Length; i++)
                {
                    Color32 p = src[i];
                    scratch[i] = new Color32(Mul(p.r, g), Mul(p.g, g), Mul(p.b, g), p.a);
                }
                // SetPixels32 needs the exact length
                if (scratch.Length == src.Length) e.Texture.SetPixels32(scratch);
                else
                {
                    Color32[] exact = new Color32[src.Length];
                    Array.Copy(scratch, exact, src.Length);
                    e.Texture.SetPixels32(exact);
                }
            }
            e.Texture.Apply(true, false);
            e.Exposure = g;
        }

        private static byte Mul(byte v, float g)
        {
            float f = v * g;
            return (byte)(f > 255f ? 255 : f);
        }

        /// <summary>Writes changed icons to disk. Unforced calls write each icon at most every 30 seconds.</summary>
        public static void FlushDirty(bool force)
        {
            float now = Time.realtimeSinceStartup;
            foreach (IconEntry e in Entries.Values)
            {
                if (!e.Dirty) continue;
                if (!force && now - e.LastWrite < 30f) continue;
                Save(e);
            }

            if (indexDirty && (force || now - lastIndexWrite > 30f)) SaveIndex();
        }

        // ------------------------------------------------------------------------------------------

        private static IconEntry MakeEntry(Guid id, Texture2D tex)
        {
            tex.name = "RSI_" + id.ToString("N");
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.filterMode = FilterMode.Bilinear;

            IconEntry e = new IconEntry();
            e.Id = id;
            e.Texture = tex;
            e.Sprite = MakeSprite(tex, id);
            return e;
        }

        private static Sprite MakeSprite(Texture2D tex, Guid id)
        {
            Sprite s = Sprite.Create(tex, new Rect(0f, 0f, tex.width, tex.height), new Vector2(0.5f, 0.5f), 100f);
            s.name = "RSI_" + id.ToString("N");
            return s;
        }

        private static void Save(IconEntry e)
        {
            try
            {
                string file = FileFor(currentSave, e.Id);
                if (file == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                byte[] png;
                if (e.Base != null && Mathf.Abs(e.Exposure - 1f) > 0.002f)
                {
                    // the file keeps the photographed pixels, not the exposure-adjusted ones
                    Texture2D tmp = new Texture2D(e.Texture.width, e.Texture.height, TextureFormat.ARGB32, false);
                    tmp.SetPixels32(e.Base);
                    tmp.Apply(false);
                    png = ImageConversion.EncodeToPNG(tmp);
                    UnityEngine.Object.Destroy(tmp);
                }
                else png = ImageConversion.EncodeToPNG(e.Texture);
                if (png != null) File.WriteAllBytes(file, png);
                e.LastWrite = Time.realtimeSinceStartup;
            }
            catch (Exception ex)
            {
                Log.Warn("Could not save icon for " + e.Id + ": " + ex.Message);
            }
            e.Dirty = false;
        }

        private static void LoadIndex()
        {
            try
            {
                string file = IndexFile(currentSave);
                if (file == null || !File.Exists(file)) return;

                ConfigNode root = ConfigNode.Load(file);
                if (root == null) return;
                foreach (ConfigNode n in root.GetNodes("ICON"))
                {
                    Guid id;
                    float extent;
                    if (Guid.TryParse(n.GetValue("id"), out id) &&
                        float.TryParse(n.GetValue("extent"), NumberStyles.Float, CultureInfo.InvariantCulture, out extent))
                    {
                        Extents[id] = extent;
                        string nv = n.GetValue("nose");
                        float angle = 90f;
                        bool haveAngle = float.TryParse(n.GetValue("noseAngle"), NumberStyles.Float, CultureInfo.InvariantCulture, out angle);
                        bool right;
                        if (!haveAngle && bool.TryParse(n.GetValue("noseRight"), out right))
                        {
                            angle = right ? 0f : 90f;
                            haveAngle = true;
                        }
                        if (!string.IsNullOrEmpty(nv) && haveAngle)
                        {
                            string[] parts = nv.Split(',');
                            float x, y, z;
                            if (parts.Length == 3 &&
                                float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x) &&
                                float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y) &&
                                float.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out z))
                            {
                                Orient o = new Orient();
                                o.Nose = new Vector3(x, y, z);
                                o.Angle = angle;
                                Orients[id] = o;
                            }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Could not read icon index: " + ex.Message);
            }
        }

        private static void SaveIndex()
        {
            indexDirty = false;
            lastIndexWrite = Time.realtimeSinceStartup;
            try
            {
                string file = IndexFile(currentSave);
                if (file == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(file));

                ConfigNode root = new ConfigNode();
                foreach (KeyValuePair<Guid, float> kv in Extents)
                {
                    ConfigNode n = root.AddNode("ICON");
                    n.AddValue("id", kv.Key.ToString("N"));
                    n.AddValue("extent", kv.Value.ToString("0.###", CultureInfo.InvariantCulture));
                    Orient o;
                    if (Orients.TryGetValue(kv.Key, out o))
                    {
                        n.AddValue("nose", o.Nose.x.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                                           o.Nose.y.ToString("0.###", CultureInfo.InvariantCulture) + "," +
                                           o.Nose.z.ToString("0.###", CultureInfo.InvariantCulture));
                        n.AddValue("noseAngle", o.Angle.ToString("0.#", CultureInfo.InvariantCulture));
                    }
                }
                root.Save(file);
            }
            catch (Exception ex)
            {
                Log.Warn("Could not save icon index: " + ex.Message);
            }
        }

        private static int HashOf(Color32[] px)
        {
            unchecked
            {
                int h = 17;
                for (int i = 0; i < px.Length; i++)
                {
                    Color32 c = px[i];
                    h = h * 31 + (c.r | (c.g << 8) | (c.b << 16) | (c.a << 24));
                }
                return h;
            }
        }
    }
}
