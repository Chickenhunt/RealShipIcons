using System;
using System.Reflection;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

namespace RealShipIcons
{
    /// <summary>
    /// KSP's map-icon and tracking-station UI internals are not a public API, so everything that touches
    /// them goes through name-agnostic helpers here. If a KSP update renames something, this degrades to
    /// "icon not swapped" plus a log hint instead of crashing.
    /// </summary>
    internal static class ReflectionUtil
    {
        private const BindingFlags Declared = BindingFlags.Instance | BindingFlags.Public |
                                              BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

        private static readonly Assembly GameAssembly = typeof(Vessel).Assembly;

        /// <summary>Reads a field or property by name (public or not); returns the fallback if missing or of another type.</summary>
        public static T GetMember<T>(object target, string name, T fallback)
        {
            if (target == null) return fallback;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            Type t = target.GetType();
            try
            {
                FieldInfo f = t.GetField(name, flags);
                if (f != null)
                {
                    object fv = f.GetValue(target);
                    if (fv is T) return (T)fv;
                }
                PropertyInfo p = t.GetProperty(name, flags);
                if (p != null && p.CanRead && p.GetIndexParameters().Length == 0)
                {
                    object pv = p.GetValue(target, null);
                    if (pv is T) return (T)pv;
                }
            }
            catch (Exception) { }
            return fallback;
        }

        public static Type FindType(string fullName)
        {
            return GameAssembly.GetType(fullName, false);
        }

        /// <summary>First field or property on the object (walking base classes) whose value is a T.</summary>
        public static T FindMember<T>(object target) where T : class
        {
            if (target == null) return null;
            for (Type t = target.GetType(); t != null && t != typeof(object); t = t.BaseType)
            {
                foreach (FieldInfo f in t.GetFields(Declared))
                {
                    if (!typeof(T).IsAssignableFrom(f.FieldType)) continue;
                    T val = f.GetValue(target) as T;
                    if (val != null) return val;
                }
                foreach (PropertyInfo p in t.GetProperties(Declared))
                {
                    if (!p.CanRead || p.GetIndexParameters().Length != 0) continue;
                    if (!typeof(T).IsAssignableFrom(p.PropertyType)) continue;
                    try
                    {
                        T val = p.GetValue(target, null) as T;
                        if (val != null) return val;
                    }
                    catch (Exception) { }
                }
            }
            return null;
        }

        /// <summary>The GameObject behind an object that is (or holds) a Unity component.</summary>
        public static GameObject GetGameObject(object o)
        {
            if (o == null) return null;

            Component c = o as Component;
            if (c != null) return c.gameObject;       // Unity null-check: false for destroyed objects
            if (o is Component) return null;           // destroyed component

            GameObject go = o as GameObject;
            if (go != null) return go;

            go = FindMember<GameObject>(o);
            if (go != null) return go;

            Component held = FindMember<Component>(o);
            return held != null ? held.gameObject : null;
        }
    }

    /// <summary>Finds the Image/RawImage that shows a vessel-type icon inside a UI hierarchy.</summary>
    internal static class IconLocator
    {
        private static readonly string[] LikelyNames =
            { "icon", "vesselicon", "iconimage", "typeicon", "image", "sprite" };

        public static bool IsPicture(Graphic g)
        {
            return g is Image || g is RawImage;
        }

        public static Graphic Find(GameObject root, string forcedName)
        {
            if (root == null) return null;
            Graphic[] all = root.GetComponentsInChildren<Graphic>(true);

            // 1. Explicit override from settings (for troubleshooting after a KSP update).
            if (!string.IsNullOrEmpty(forcedName))
            {
                foreach (Graphic g in all)
                    if (IsPicture(g) && string.Equals(g.name, forcedName, StringComparison.OrdinalIgnoreCase))
                        return g;
            }

            // 2. A picture living on an object that carries KSP's VesselIconSprite component.
            foreach (Graphic g in all)
                if (IsPicture(g) && HasComponentNamed(g.gameObject, "VesselIconSprite"))
                    return g;

            // 3. Well-known object names.
            foreach (string n in LikelyNames)
                foreach (Graphic g in all)
                    if (IsPicture(g) && string.Equals(g.name, n, StringComparison.OrdinalIgnoreCase))
                        return g;

            // 4. Anything with "icon" in its name.
            foreach (Graphic g in all)
                if (IsPicture(g) && g.name.IndexOf("icon", StringComparison.OrdinalIgnoreCase) >= 0)
                    return g;

            // 5. If there is exactly one picture, it has to be the icon.
            Graphic only = null;
            int count = 0;
            foreach (Graphic g in all)
            {
                if (!IsPicture(g)) continue;
                only = g;
                count++;
            }
            return count == 1 ? only : null;
        }

        private static bool HasComponentNamed(GameObject go, string typeName)
        {
            foreach (Component c in go.GetComponents<Component>())
                if (c != null && c.GetType().Name == typeName) return true;
            return false;
        }

        /// <summary>Logs the whole hierarchy under a root (names, components, picture details) plus its siblings.</summary>
        public static void DumpTree(GameObject root, string label)
        {
            if (root == null) return;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("UI tree for " + label + ":");
            DumpNode(root.transform, 0, sb);

            Transform parent = root.transform.parent;
            if (parent != null)
            {
                sb.AppendLine("Parent '" + parent.name + "' has " + parent.childCount + " children; first ones:");
                for (int i = 0; i < parent.childCount && i < 12; i++)
                    sb.AppendLine("  * " + parent.GetChild(i).name);
            }
            Log.Info(sb.ToString());
        }

        private static void DumpNode(Transform t, int depth, StringBuilder sb)
        {
            sb.Append(' ', depth * 2).Append("- ").Append(t.name);
            if (!t.gameObject.activeSelf) sb.Append(" (inactive)");

            sb.Append(" [");
            Component[] comps = t.GetComponents<Component>();
            for (int i = 0; i < comps.Length; i++)
            {
                if (comps[i] == null || comps[i] is Transform) continue;
                sb.Append(comps[i].GetType().Name).Append(' ');
            }
            sb.Append("]");

            Graphic g = t.GetComponent<Graphic>();
            if (g != null)
            {
                Image img = g as Image;
                RawImage raw = g as RawImage;
                if (img != null) sb.Append(" sprite=").Append(img.sprite != null ? img.sprite.name : "null");
                else if (raw != null) sb.Append(" texture=").Append(raw.texture != null ? raw.texture.name : "null");
                sb.Append(" alpha=").Append(g.color.a.ToString("0.##"));
                sb.Append(" size=").Append(g.rectTransform.rect.size.ToString());
                sb.Append(" enabled=").Append(g.enabled);
            }
            sb.AppendLine();

            for (int i = 0; i < t.childCount; i++) DumpNode(t.GetChild(i), depth + 1, sb);
        }

        /// <summary>Logs every picture under a root so you can see what to put in the settings overrides.</summary>
        public static void Dump(GameObject root, string label)
        {
            if (root == null) return;
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("UI dump for " + label + " (root '" + root.name + "'):");
            foreach (Graphic g in root.GetComponentsInChildren<Graphic>(true))
            {
                string content = "";
                Image img = g as Image;
                RawImage raw = g as RawImage;
                if (img != null) content = "Image sprite=" + (img.sprite != null ? img.sprite.name : "null");
                else if (raw != null) content = "RawImage texture=" + (raw.texture != null ? raw.texture.name : "null");
                else content = g.GetType().Name;
                sb.AppendLine("  - " + g.name + " [" + content + "]");
            }
            Log.Info(sb.ToString());
        }
    }
}
