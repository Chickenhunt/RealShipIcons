using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace RealShipIcons
{
    // DefaultExecutionOrder 32000 = run after every other script's Update/LateUpdate, so if a theme or
    // texture-replacement mod re-applies its own sprite during the frame, ours is the last word and the
    // icon never flickers back to the stock one.
    [KSPAddon(KSPAddon.Startup.Flight, false)]
    [DefaultExecutionOrder(32000)]
    public class SnapshotIconSwapperFlight : IconSwapper { }

    [KSPAddon(KSPAddon.Startup.TrackingStation, false)]
    [DefaultExecutionOrder(32000)]
    public class SnapshotIconSwapperTrackingStation : IconSwapper
    {
        protected override bool ScanList { get { return true; } }
    }

    /// <summary>
    /// Replaces the icon of vessels that have a snapshot: on their map node (map view and tracking station)
    /// and, in the tracking station, on their entry in the vessel list.
    ///
    /// It never edits shared textures (like the stock icon atlas that themes replace); it only swaps the
    /// sprite on individual icon images, and it remembers what was there, so when a snapshot goes away the
    /// icon returns to whatever the stock game or the active theme shows.
    ///
    /// Map icons are drawn larger for larger craft (see Settings.SizeScaleFor).
    ///
    /// A map node can contain more than one picture of the vessel icon. Besides the one that gets the
    /// snapshot, any other icon image at the same place and about the same size is made invisible (its alpha
    /// is set to 0, so it still receives clicks) for as long as the snapshot is shown.
    /// </summary>
    public abstract class IconSwapper : MonoBehaviour
    {
        private const string OurPrefix = "RSI_";

        private class Tracked
        {
            public Graphic Graphic;
            public bool IsList;
            public bool HasOrig;
            public Sprite OrigSprite;
            public Image.Type OrigType;
            public bool OrigPreserve;
            public Texture OrigTexture;
            public Rect OrigUv;
            public Color OrigColor;
            public bool HasColor;
            public Vector3 OrigScale;
            public bool HasScale;
            public Quaternion OrigRot;
            public bool HasRot;
            public CanvasGroup Group;
            public bool AddedGroup;
            public float Fade;
            public float Declutter = 1f;
            public bool WasActive;
            public bool HasLast;
            public Vector3 LastCenter;
            public Quaternion LastRot;
            public Vector2 LastSize;
            public Vector3 LastLossy;
            public Transform CanvasRoot;
            public float AppliedScale = 1f;
            public Sprite AppliedSprite;
            public Texture AppliedTexture;
            public Rect LastScreen;
            public bool HasScreen;
            public float HoverAmt;
        }

        private class Ghost
        {
            public GameObject Go;
            public CanvasGroup Group;
            public float Start;
            public float Age;
        }

        private readonly List<Ghost> ghosts = new List<Ghost>();
        private readonly Dictionary<Guid, float> angles = new Dictionary<Guid, float>();
        private int exposureBudget;

        /// <summary>The flown vessel's id while its map icon is actually visible, else Guid.Empty (animation only runs then).</summary>
        internal static Guid VisibleActiveId = Guid.Empty;

        private static readonly string[] ProtectedNameParts =
            { "select", "highlight", "hover", "glow", "caption", "label", "text", "pinbutton", "lockbutton", "ring" };

        private static readonly Vector3[] WorldCorners = new Vector3[4];

        private readonly Dictionary<Graphic, Tracked> tracked = new Dictionary<Graphic, Tracked>();
        private readonly HashSet<Graphic> seenMap = new HashSet<Graphic>();
        private readonly HashSet<Graphic> seenList = new HashSet<Graphic>();
        private readonly Dictionary<Guid, Graphic> mapCache = new Dictionary<Guid, Graphic>();
        private readonly Dictionary<Guid, float> mapCacheAt = new Dictionary<Guid, float>();
        private readonly List<Graphic> toRestore = new List<Graphic>();

        // duplicate stock icons hidden on map nodes
        private readonly Dictionary<Graphic, List<Graphic>> duplicates = new Dictionary<Graphic, List<Graphic>>();
        private readonly Dictionary<Graphic, float> duplicatesAt = new Dictionary<Graphic, float>();
        private readonly HashSet<Graphic> hiddenNow = new HashSet<Graphic>();
        private readonly HashSet<Graphic> hiddenEver = new HashSet<Graphic>();
        private readonly List<Graphic> tmpList = new List<Graphic>();

        private Type widgetType;
        private float nextListScan;
        private bool dumpedMap, dumpedList, warnedNoWidget, warnedNoMapNode;

        protected virtual bool ScanList { get { return false; } }

        private void Start()
        {
            Settings.EnsureLoaded();
            widgetType = ReflectionUtil.FindType("KSP.UI.Screens.TrackingStationWidget");
        }

        private void LateUpdate()
        {
            // --- map nodes: every frame; only vessels that have a snapshot are touched ---
            exposureBudget = 3;
            items.Clear();
            ShownIds.Clear();
            seenMap.Clear();
            hiddenNow.Clear();
            List<Vessel> vessels = FlightGlobals.Vessels;
            if (vessels != null && Settings.Enabled)
            {
                for (int i = 0; i < vessels.Count; i++)
                {
                    Vessel v = vessels[i];
                    if (v == null) continue;

                    IconEntry entry = Settings.ShouldCapture(v.vesselType) ? IconCache.Get(v.id) : null;
                    if (entry == null)
                    {
                        // No replaced icon for this vessel (type switched off, or no snapshot yet): its stock icon is
                        // left alone, but labels and the hover ring still work on it.
                        if ((Settings.CustomLabels || Settings.OrbitTrails) && Settings.LabelsApplyTo(v.vesselType))
                        {
                            GameObject proot;
                            Graphic pg = ResolveMapGraphic(v, out proot);
                            if (pg != null) AddItem(v, 0f, pg, proot, true, null);
                        }
                        continue;
                    }

                    GameObject root;
                    Graphic g = ResolveMapGraphic(v, out root);
                    float extra = g != null ? IconAngle(v, entry) : 0f;
                    if (g != null && Apply(g, entry, false, extra))
                    {
                        seenMap.Add(g);
                        HideDuplicates(g, root);
                        AddItem(v, entry.Extent, g, root, false, entry);
                    }
                }
            }
            RestoreUnseen(false, seenMap);
            RestoreHidden();
            FinishIcons();
            UpdateGhosts();
            HideStockCaption();

            // --- tracking-station list: twice a second ---
            if (ScanList && Settings.Enabled && Time.unscaledTime >= nextListScan)
            {
                nextListScan = Time.unscaledTime + 0.5f;
                seenList.Clear();
                ScanListWidgets();
                RestoreUnseen(true, seenList);
            }
            else if (ScanList && !Settings.Enabled && tracked.Count > 0 && Time.unscaledTime >= nextListScan)
            {
                nextListScan = Time.unscaledTime + 0.5f;
                seenList.Clear();
                RestoreUnseen(true, seenList);       // switched off: give the list its stock icons back
            }
        }

        private Graphic ResolveMapGraphic(Vessel v, out GameObject root)
        {
            root = null;
            if (v.mapObject == null) return null;

            object node = v.mapObject.uiNode;   // typed as object on purpose: no dependency on MapNode's namespace
            root = ReflectionUtil.GetGameObject(node);
            if (root == null)
            {
                if (node != null && !warnedNoMapNode)
                {
                    warnedNoMapNode = true;
                    Log.Warn("Could not get a GameObject from the vessel map node (" + node.GetType().FullName + ").");
                }
                return null;
            }

            // The node's children can still be getting built when we first look, so a cached pick is re-checked
            // about once a second instead of being trusted forever.
            Graphic cached;
            float checkedAt;
            if (mapCache.TryGetValue(v.id, out cached) && cached != null && cached.transform.IsChildOf(root.transform) &&
                mapCacheAt.TryGetValue(v.id, out checkedAt) && Time.unscaledTime - checkedAt < 1f)
                return cached;

            if (Log.Verbose && !dumpedMap)
            {
                dumpedMap = true;
                IconLocator.DumpTree(root, "map node of '" + v.vesselName + "'");
            }

            Graphic g = IconLocator.Find(root, Settings.MapIconObject);
            if (g != null)
            {
                if (Log.Verbose && g != cached) Log.Dbg("Map icon of '" + v.vesselName + "' is '" + g.name + "'.");
                mapCache[v.id] = g;
                mapCacheAt[v.id] = Time.unscaledTime;
            }
            return g;
        }

        private void ScanListWidgets()
        {
            if (widgetType == null)
            {
                if (!warnedNoWidget)
                {
                    warnedNoWidget = true;
                    Log.Warn("KSP.UI.Screens.TrackingStationWidget not found; vessel list icons will stay stock.");
                }
                return;
            }

            UnityEngine.Object[] widgets = FindObjectsOfType(widgetType);
            for (int i = 0; i < widgets.Length; i++)
            {
                Component w = widgets[i] as Component;
                if (w == null) continue;

                Vessel v = ReflectionUtil.FindMember<Vessel>(w);
                if (v == null) continue;

                if (Log.Verbose && !dumpedList)
                {
                    dumpedList = true;
                    IconLocator.DumpTree(w.gameObject, "tracking list entry of '" + v.vesselName + "'");
                }

                if (!Settings.ShouldCapture(v.vesselType)) continue;
                IconEntry entry = IconCache.Get(v.id);
                if (entry == null) continue;

                Graphic g = IconLocator.Find(w.gameObject, Settings.ListIconObject);
                if (g != null && Apply(g, entry, true, 0f)) seenList.Add(g);
            }
        }

        private static bool IsOurs(string objectName)
        {
            return objectName != null && objectName.StartsWith(OurPrefix, StringComparison.Ordinal);
        }

        private bool Apply(Graphic g, IconEntry entry, bool isList, float extraRot)
        {
            Image img = g as Image;
            RawImage raw = g as RawImage;
            if (img == null && raw == null) return false;

            if (exposureBudget > 0 && IconCache.NeedsExposure(entry))
            {
                exposureBudget--;
                IconCache.ApplyExposure(entry);
            }

            Tracked t;
            if (!tracked.TryGetValue(g, out t))
            {
                t = new Tracked();
                t.Graphic = g;
                t.IsList = isList;
                tracked[g] = t;
            }

            if (img != null)
            {
                Sprite sprite = entry.Sprite;
                if (sprite == null) return false;

                Sprite cur = img.sprite;
                if (cur != sprite)
                {
                    // First time, or stock/theme code put its own icon back: remember what it wants, then override.
                    // A sprite of ours that was replaced by a newer one (size change) is not worth remembering.
                    bool ours = cur != null && IsOurs(cur.name);
                    if (!ours && (cur != null || !t.HasOrig))
                    {
                        t.OrigSprite = cur;
                        t.OrigType = img.type;
                        t.OrigPreserve = img.preserveAspect;
                        t.HasOrig = true;
                    }
                    if (!t.HasColor)
                    {
                        t.OrigColor = img.color;
                        t.HasColor = true;
                    }
                    img.sprite = sprite;
                    img.type = Image.Type.Simple;
                    img.preserveAspect = true;
                }
                if (!Settings.KeepStockTint) img.color = Color.white;
                t.AppliedSprite = sprite;
            }
            else
            {
                Texture2D tex = entry.Texture;
                if (tex == null) return false;

                Texture cur = raw.texture;
                if (cur != tex)
                {
                    bool ours = cur != null && IsOurs(cur.name);
                    if (!ours && (cur != null || !t.HasOrig))
                    {
                        t.OrigTexture = cur;
                        t.OrigUv = raw.uvRect;
                        t.HasOrig = true;
                    }
                    if (!t.HasColor)
                    {
                        t.OrigColor = raw.color;
                        t.HasColor = true;
                    }
                    raw.texture = tex;
                    raw.uvRect = new Rect(0f, 0f, 1f, 1f);
                }
                if (!Settings.KeepStockTint) raw.color = Color.white;
                t.AppliedTexture = tex;
            }

            // Bigger craft get a bigger map icon; list entries have a fixed layout, so they only use the global scale.
            float scale = isList ? Settings.ListIconScale : Settings.MapIconScale * entry.SizeScale;
            if (!isList)
            {
                // Gentle grow while the mouse is over the icon (the last frame's rect, a little wider once growing).
                bool over = false;
                if (Settings.HoverGrow && t.HasScreen && t.Declutter > 0.5f)
                {
                    Rect r = t.LastScreen;
                    float pad = t.HoverAmt > 0.05f ? 4f : 0f;
                    r = new Rect(r.x - pad, r.y - pad, r.width + pad * 2f, r.height + pad * 2f);
                    over = r.Contains(new Vector2(Input.mousePosition.x, Input.mousePosition.y));
                }
                t.HoverAmt = Mathf.MoveTowards(t.HoverAmt, over ? 1f : 0f, Time.unscaledDeltaTime / 0.12f);
                float ease = t.HoverAmt * t.HoverAmt * (3f - 2f * t.HoverAmt);
                scale *= 1f + HoverGrowAmount * ease;
            }
            ApplyScale(g, t, scale, extraRot);
            if (!isList) UpdateFade(g, t);
            return true;
        }

        private static void ApplyScale(Graphic g, Tracked t, float scale, float extraRot)
        {
            t.AppliedScale = scale;
            RectTransform rt = g.rectTransform;

            if (!Mathf.Approximately(scale, 1f) || t.HasScale)
            {
                if (!t.HasScale)
                {
                    t.OrigScale = rt.localScale;
                    t.HasScale = true;
                }
                Vector3 target = t.OrigScale * scale;
                if (rt.localScale != target) rt.localScale = target;
            }

            float rot = extraRot;
            if (Mathf.Abs(rot) > 0.01f || t.HasRot)
            {
                if (!t.HasRot)
                {
                    t.OrigRot = rt.localRotation;
                    t.HasRot = true;
                }
                Quaternion q = t.OrigRot * Quaternion.Euler(0f, 0f, rot);
                if (rt.localRotation != q) rt.localRotation = q;
            }
        }

        // ---- fading ----

        private void UpdateFade(Graphic g, Tracked t)
        {
            if (t.Group == null)
            {
                t.Group = g.GetComponent<CanvasGroup>();
                if (t.Group == null)
                {
                    t.Group = g.gameObject.AddComponent<CanvasGroup>();
                    t.AddedGroup = true;
                }
                // a freshly created map node appears at once; only icons that stock hides and shows again fade
                t.Fade = 1f;
                t.WasActive = true;
            }

            float fadeSec = Settings.FadeSeconds;
            RectTransform rt = g.rectTransform;
            bool active = g.gameObject.activeInHierarchy && g.enabled;
            float dt = Time.unscaledDeltaTime;

            if (fadeSec <= 0.001f)
            {
                t.Fade = 1f;
                t.WasActive = active;
                return;
            }

            if (active)
            {
                if (!t.WasActive) t.Fade = 0f;
                t.Fade = Mathf.MoveTowards(t.Fade, 1f, dt / fadeSec);

                t.HasLast = true;
                t.LastCenter = rt.TransformPoint(rt.rect.center);
                t.LastRot = rt.rotation;
                t.LastSize = rt.rect.size;
                t.LastLossy = rt.lossyScale;
                Canvas canvas = g.canvas;
                t.CanvasRoot = canvas != null && canvas.rootCanvas != null ? canvas.rootCanvas.transform : null;
            }
            else if (t.WasActive)
            {
                SpawnGhost(t);
                t.Fade = 0f;
            }

            t.WasActive = active;
        }

        // ---- clutter, opacity, labels ----

        private const float HoverGrowAmount = 0.30f;

        // ---- hiding the stock hover text (name, Vel:, Alt:) while custom labels are on ----
        // Narrow on purpose: only the text graphics of the caption next to the hovered vessel icon are made
        // transparent, only while that icon is hovered, and they are restored the moment the hover ends. Nothing
        // else (orbit node captions, other panels) is touched.

        private readonly List<Graphic> captionTexts = new List<Graphic>();
        private Canvas[] captionCanvases;
        private float captionCanvasesAt, nextCaptionScan, captionHoverAt;
        private Guid captionFor;
        private bool captionHidden, captionLogged, captionFailed;
        private static readonly Dictionary<Type, System.Reflection.PropertyInfo> TextProps = new Dictionary<Type, System.Reflection.PropertyInfo>();
        private static readonly System.Text.RegularExpressions.Regex CaptionRx = new System.Text.RegularExpressions.Regex(
            @"^\s*(Alt|Vel)\w*\s*:", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Multiline);
        private static readonly System.Text.RegularExpressions.Regex TagRx = new System.Text.RegularExpressions.Regex("<[^>]*>");

        // The caption graphics are remembered between hovers (stock reuses them), so on the next hover they are
        // hidden in the very frame the caption appears. The final hide also runs in Canvas.willRenderCanvases,
        // i.e. after every other script has run and just before the canvases are drawn.
        private bool captionHooked, captionHovering;
        private IconItem captionItem;

        private void RestoreCaptions()
        {
            for (int i = 0; i < captionTexts.Count; i++)
                if (captionTexts[i] != null) captionTexts[i].canvasRenderer.SetAlpha(1f);
            captionHidden = false;
            captionHovering = false;
            captionFor = Guid.Empty;
        }

        private void ApplyCaptionHide()
        {
            if (!captionHovering || captionFailed) return;
            try
            {
                if (Time.unscaledTime >= nextCaptionScan)
                {
                    nextCaptionScan = Time.unscaledTime + (Time.unscaledTime - captionHoverAt < 0.7f ? 0f : 0.25f);
                    ScanCaption(captionItem);
                }
                for (int i = captionTexts.Count - 1; i >= 0; i--)
                {
                    Graphic g = captionTexts[i];
                    if (g == null) { captionTexts.RemoveAt(i); continue; }
                    g.canvasRenderer.SetAlpha(0f);
                    captionHidden = true;
                }
            }
            catch (Exception ex)
            {
                captionFailed = true;
                Log.Warn("Hiding the stock hover text failed (switched off): " + ex.Message);
            }
        }

        private void HideStockCaption()
        {
            if (captionFailed) return;
            try
            {
                int hov = -1;
                if (Settings.Enabled && Settings.CustomLabels)
                {
                    Vector2 mouse = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
                    for (int i = 0; i < items.Count; i++)
                        {
                            if (items[i].V == null) continue;
                            Rect r = items[i].Screen;
                            r = new Rect(r.x - 14f, r.y - 14f, r.width + 28f, r.height + 28f);   // stock hover starts a hair earlier
                            if (r.Contains(mouse)) { hov = i; break; }
                        }
                }
                if (hov < 0)
                {
                    if (captionHidden) RestoreCaptions();
                    return;
                }

                IconItem it = items[hov];
                if (!captionHooked) { captionHooked = true; Canvas.willRenderCanvases += ApplyCaptionHide; }
                if (captionFor != it.V.id) { captionFor = it.V.id; nextCaptionScan = 0f; captionHoverAt = Time.unscaledTime; captionCanvasesAt = -99f; }
                captionItem = it;
                captionHovering = true;
                ApplyCaptionHide();
            }
            catch (Exception ex)
            {
                captionFailed = true;
                Log.Warn("Hiding the stock hover text failed (switched off): " + ex.Message);
            }
        }

        private static string ReadText(Graphic g)
        {
            Type t = g.GetType();
            System.Reflection.PropertyInfo pi;
            if (!TextProps.TryGetValue(t, out pi))
            {
                pi = t.GetProperty("text", typeof(string));
                TextProps[t] = pi;
            }
            if (pi == null) return null;
            try { return pi.GetValue(g, null) as string; } catch (Exception) { return null; }
        }

        private void ScanCaption(IconItem it)
        {
            if (captionCanvases == null || Time.unscaledTime - captionCanvasesAt > 3f)
            {
                captionCanvasesAt = Time.unscaledTime;
                List<Canvas> roots = new List<Canvas>();
                Canvas[] all = UnityEngine.Object.FindObjectsOfType<Canvas>();
                for (int i = 0; i < all.Length; i++) if (all[i] != null && all[i].isRootCanvas) roots.Add(all[i]);
                captionCanvases = roots.ToArray();
            }

            List<Graphic> hits = new List<Graphic>();
            List<Vector2> hitPos = new List<Vector2>();
            List<Graphic> names = new List<Graphic>();
            List<Vector2> namePos = new List<Vector2>();

            for (int c = 0; c < captionCanvases.Length; c++)
            {
                Canvas canvas = captionCanvases[c];
                if (canvas == null || !canvas.gameObject.activeInHierarchy) continue;
                Camera cam = canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                Graphic[] gs = canvas.GetComponentsInChildren<Graphic>(false);
                for (int i = 0; i < gs.Length; i++)
                {
                    Graphic g = gs[i];
                    if (g == null || g.canvasRenderer == null || g.GetType().Name.IndexOf("Text", StringComparison.Ordinal) < 0) continue;
                    string txt = ReadText(g);
                    if (string.IsNullOrEmpty(txt)) continue;
                    txt = TagRx.Replace(txt, "").Trim();
                    if (txt.Length == 0) continue;

                    bool isCaption = CaptionRx.IsMatch(txt);
                    bool isName = !isCaption && string.Equals(txt, it.V.vesselName, StringComparison.OrdinalIgnoreCase);
                    if (!isCaption && !isName) continue;
                    if (g.GetComponentInParent<ScrollRect>() != null) continue;     // lists, not the map caption

                    Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, g.transform.position);
                    if ((sp - it.Center).magnitude > 400f) continue;                 // not next to this icon
                    if (isCaption)
                    {
                        hits.Add(g); hitPos.Add(sp);
                    } else { names.Add(g); namePos.Add(sp); }
                }
            }

            for (int i = 0; i < hits.Count; i++)
                if (!captionTexts.Contains(hits[i])) captionTexts.Add(hits[i]);
            for (int i = 0; i < names.Count; i++)
            {
                // the name line only counts if it sits right beside a Vel:/Alt: line
                bool near = false;
                for (int j = 0; j < hitPos.Count && !near; j++) near = (namePos[i] - hitPos[j]).magnitude < 150f;
                if (near && !captionTexts.Contains(names[i])) captionTexts.Add(names[i]);
            }
            if (!captionLogged && captionTexts.Count > 0)
            {
                captionLogged = true;
                Log.Info("Hiding stock hover text: " + captionTexts.Count + " text graphic(s), e.g. '" + captionTexts[0].name + "'.");
            }
        }

        private struct IconItem
        {
            public Vessel V;
            public Tracked T;
            public Vector2 Center;
            public float Radius;
            public float Priority;
            public Rect Screen;     // screen pixels, origin bottom left
            public GameObject Root; // the vessel's map node
            public IconEntry Entry;  // null for icons that are not replaced
            public float IconW, IconH, IconAngle;   // the icon's rect on screen: size and rotation (degrees, counter-clockwise)
            public float RestHalfH; // half the icon's height without the hover growth (labels anchor to this)
        }

        private readonly List<IconItem> items = new List<IconItem>();
        private readonly List<bool> itemHidden = new List<bool>();
        private readonly Dictionary<Guid, FuelInfo> fuelCache = new Dictionary<Guid, FuelInfo>();

        private struct FuelInfo
        {
            public float At;
            public bool Has;
            public float Fraction;
        }

        /// <summary>Vessels whose map icon is currently on screen (used by the orbit trails to honour the stock filters).</summary>
        internal static readonly HashSet<Guid> ShownIds = new HashSet<Guid>();

        private readonly Dictionary<Graphic, Tracked> plainTracked = new Dictionary<Graphic, Tracked>();

        private void AddItem(Vessel v, float extent, Graphic g, GameObject root, bool plain, IconEntry entry)
        {
            if (!g.gameObject.activeInHierarchy) return;
            Tracked t;
            if (plain)
            {
                if (!plainTracked.TryGetValue(g, out t))
                {
                    t = new Tracked();
                    plainTracked[g] = t;
                    if (plainTracked.Count > 400) plainTracked.Clear();
                }
            }
            else if (!tracked.TryGetValue(g, out t)) return;

            Canvas canvas = g.canvas != null ? g.canvas.rootCanvas : null;
            Camera cam = (canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay) ? canvas.worldCamera : null;

            g.rectTransform.GetWorldCorners(WorldCorners);
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            Vector2 c0 = Vector2.zero, c1 = Vector2.zero, c3 = Vector2.zero;
            for (int i = 0; i < 4; i++)
            {
                Vector2 sp = RectTransformUtility.WorldToScreenPoint(cam, WorldCorners[i]);
                if (i == 0) c0 = sp; else if (i == 1) c1 = sp; else if (i == 3) c3 = sp;
                if (sp.x < minX) minX = sp.x;
                if (sp.y < minY) minY = sp.y;
                if (sp.x > maxX) maxX = sp.x;
                if (sp.y > maxY) maxY = sp.y;
            }

            IconItem it = new IconItem();
            it.V = v;
            it.T = t;
            it.Screen = Rect.MinMaxRect(minX, minY, maxX, maxY);
            it.Root = root;
            it.Entry = entry;
            it.IconW = (c3 - c0).magnitude;
            it.IconH = (c1 - c0).magnitude;
            it.IconAngle = Mathf.Atan2(c3.y - c0.y, c3.x - c0.x) * Mathf.Rad2Deg;
            t.LastScreen = it.Screen;
            t.HasScreen = true;
            it.Center = it.Screen.center;
            it.Radius = 0.5f * Mathf.Min(it.Screen.width, it.Screen.height);
            float hv = plain ? 0f : t.HoverAmt;
            float grow = 1f + HoverGrowAmount * (hv * hv * (3f - 2f * hv));
            it.RestHalfH = 0.5f * it.Screen.height / grow;
            it.Priority = (v == FlightGlobals.ActiveVessel ? 1e6f : 0f) + extent;
            items.Add(it);
            ShownIds.Add(v.id);
        }

        /// <summary>Fades the smaller of two icons that overlap, then sets every map icon's final alpha.</summary>
        private void FinishIcons()
        {
            float dt = Time.unscaledDeltaTime;
            int n = items.Count;

            itemHidden.Clear();
            for (int i = 0; i < n; i++) itemHidden.Add(false);

            if (Settings.Declutter && n > 1)
            {
                items.Sort(delegate (IconItem a, IconItem b) { return b.Priority.CompareTo(a.Priority); });
                for (int i = 0; i < n; i++)
                {
                    if (itemHidden[i]) continue;
                    for (int j = i + 1; j < n; j++)
                    {
                        if (itemHidden[j]) continue;
                        float d = (items[i].Center - items[j].Center).magnitude;
                        if (d < 0.55f * (items[i].Radius + items[j].Radius)) itemHidden[j] = true;
                    }
                }
            }

            for (int i = 0; i < n; i++)
            {
                Tracked t = items[i].T;
                t.Declutter = Mathf.MoveTowards(t.Declutter, itemHidden[i] ? 0f : 1f, dt / 0.15f);
            }

            VisibleActiveId = Guid.Empty;
            Vessel flown = FlightGlobals.ActiveVessel;
            for (int i = 0; i < n; i++)
                if (items[i].V == flown && flown != null && items[i].T.Declutter > 0.3f && items[i].T.Fade > 0.3f) VisibleActiveId = flown.id;

            foreach (KeyValuePair<Graphic, Tracked> kv in tracked)
            {
                Tracked t = kv.Value;
                if (t.IsList || t.Group == null) continue;
                t.Group.alpha = t.Fade * t.Declutter;
                t.Group.blocksRaycasts = t.Declutter > 0.3f;
            }
        }

        private static bool IsPropellant(string name)
        {
            switch (name)
            {
                case "ElectricCharge":
                case "Ore":
                case "Ablator":
                case "IntakeAir":
                case "IntakeAtm":
                case "EVA Propellant":
                case "Dirt":
                case "Water":
                case "Substrate":
                    return false;
            }
            return true;
        }

        private bool GetFuel(Vessel v, out float fraction)
        {
            fraction = 0f;
            FuelInfo fi;
            float now = Time.unscaledTime;
            if (fuelCache.TryGetValue(v.id, out fi) && now - fi.At < 1.5f)
            {
                fraction = fi.Fraction;
                return fi.Has;
            }

            double amt = 0.0, max = 0.0;
            if (v.loaded && v.parts != null)
            {
                for (int i = 0; i < v.parts.Count; i++)
                {
                    Part p = v.parts[i];
                    if (p == null || p.Resources == null) continue;
                    for (int j = 0; j < p.Resources.Count; j++)
                    {
                        PartResource r = p.Resources[j];
                        if (r == null || !IsPropellant(r.resourceName)) continue;
                        amt += r.amount;
                        max += r.maxAmount;
                    }
                }
            }
            else if (v.protoVessel != null && v.protoVessel.protoPartSnapshots != null)
            {
                List<ProtoPartSnapshot> snaps = v.protoVessel.protoPartSnapshots;
                for (int i = 0; i < snaps.Count; i++)
                {
                    if (snaps[i] == null || snaps[i].resources == null) continue;
                    for (int j = 0; j < snaps[i].resources.Count; j++)
                    {
                        ProtoPartResourceSnapshot r = snaps[i].resources[j];
                        if (r == null || !IsPropellant(r.resourceName)) continue;
                        amt += ReflectionUtil.GetMember<double>(r, "amount", 0.0);
                        max += ReflectionUtil.GetMember<double>(r, "maxAmount", 0.0);
                    }
                }
            }

            fi.At = now;
            fi.Has = max > 0.0001;
            fi.Fraction = fi.Has ? (float)Mathf.Clamp01((float)(amt / max)) : 0f;
            fuelCache[v.id] = fi;
            fraction = fi.Fraction;
            return fi.Has;
        }

        private GUIStyle nameStyle, fuelStyle, lineStyle, cardStyle;
        private readonly Dictionary<Guid, float> outlineAmt = new Dictionary<Guid, float>();
        private Texture2D cardTexture;

        /// <summary>A small rounded, slightly translucent tile with a faint light edge (9-slice).</summary>
        private static Texture2D MakeCardTexture()
        {
            const int n = 24;
            const float radius = 9f;
            Texture2D t = new Texture2D(n, n, TextureFormat.ARGB32, false);
            t.name = "RSI_Card";
            t.wrapMode = TextureWrapMode.Clamp;
            t.filterMode = FilterMode.Bilinear;
            Color32[] px = new Color32[n * n];
            Color fill = new Color(0.08f, 0.10f, 0.14f, 0.80f);
            Color edge = new Color(0.75f, 0.85f, 1f, 0.35f);
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    // distance outside the rounded rectangle (negative = inside)
                    float dx = Mathf.Max(Mathf.Abs(x + 0.5f - n * 0.5f) - (n * 0.5f - radius), 0f);
                    float dy = Mathf.Max(Mathf.Abs(y + 0.5f - n * 0.5f) - (n * 0.5f - radius), 0f);
                    float d = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    float inside = Mathf.Clamp01(0.5f - d);                  // anti-aliased shape
                    float rim = Mathf.Clamp01(1f - Mathf.Abs(d + 0.75f));    // thin edge line just inside
                    Color c = Color.Lerp(fill, edge, rim * edge.a / Mathf.Max(0.01f, edge.a));
                    c.a = Mathf.Lerp(fill.a, 0.5f, rim) * inside;
                    px[y * n + x] = c;
                }
            }
            t.SetPixels32(px);
            t.Apply(false, true);
            return t;
        }

        private void EnsureLabelStyles()
        {
            if (cardStyle != null) return;
            cardTexture = MakeCardTexture();

            cardStyle = new GUIStyle();
            cardStyle.normal.background = cardTexture;
            cardStyle.border = new RectOffset(9, 9, 9, 9);

            nameStyle = new GUIStyle(GUI.skin.label);
            nameStyle.fontSize = 15;
            nameStyle.fontStyle = FontStyle.Bold;
            nameStyle.alignment = TextAnchor.MiddleCenter;
            nameStyle.wordWrap = false;
            nameStyle.clipping = TextClipping.Overflow;
            nameStyle.padding = new RectOffset(0, 0, 0, 0);
            nameStyle.margin = new RectOffset(0, 0, 0, 0);

            fuelStyle = new GUIStyle(nameStyle);
            fuelStyle.fontSize = 13;
            fuelStyle.alignment = TextAnchor.MiddleLeft;

            lineStyle = new GUIStyle(nameStyle);
            lineStyle.fontStyle = FontStyle.Normal;
            lineStyle.alignment = TextAnchor.MiddleCenter;

        }

        // ---- green outline around hovered / selected icons ----

        private sealed class OutlineInfo
        {
            public int Hash;
            public Texture2D Tex;
            public int Pad, W, H;   // source size and the padding added on every side
        }

        private readonly Dictionary<Guid, OutlineInfo> outlines = new Dictionary<Guid, OutlineInfo>();

        private bool IsSelectedVessel(Vessel v)
        {
            if (v == null) return false;
            if (FlightGlobals.fetch != null && FlightGlobals.fetch.VesselTarget != null &&
                FlightGlobals.fetch.VesselTarget.GetVessel() == v) return true;
            if (HighLogic.LoadedScene == GameScenes.TRACKSTATION)
            {
                KSP.UI.Screens.SpaceTracking st = KSP.UI.Screens.SpaceTracking.Instance;
                if (st != null)
                {
                    Vessel sel = ReflectionUtil.GetMember<Vessel>(st, "SelectedVessel", null);
                    if (sel == null) sel = ReflectionUtil.GetMember<Vessel>(st, "selectedVessel", null);
                    if (sel == v) return true;
                }
            }
            else if (v != FlightGlobals.ActiveVessel && v.orbitRenderer != null && v.orbitRenderer.isFocused) return true;
            return false;
        }

        /// <summary>The icon's silhouette grown by a few pixels, minus the icon itself: a ring of green that hugs the shape.</summary>
        private OutlineInfo GetOutline(IconEntry e, float restTexel)
        {
            if (e.Texture == null || e.Base == null) return null;
            int w = e.Texture.width, h = e.Texture.height;
            if (e.Base.Length != w * h) return null;

            // thickness of about 2 screen pixels whatever the texture size (big craft have big textures)
            int r = Mathf.Clamp(Mathf.RoundToInt(2.2f / Mathf.Max(0.05f, restTexel)), 1, 10);

            OutlineInfo info;
            if (outlines.TryGetValue(e.Id, out info) && info.Hash == e.Hash && info.Pad == r && info.Tex != null) return info;
            int W = w + r * 2, H = h + r * 2;
            float[] a0 = new float[W * H];
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                    a0[(y + r) * W + x + r] = e.Base[y * w + x].a / 255f;

            // disc-shaped dilation: horizontal maxima for every needed half-width, then the best of them per row offset
            float[][] hmax = new float[r + 1][];
            for (int e2 = 0; e2 <= r; e2++)
            {
                float[] hm = new float[W * H];
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        float m = 0f;
                        int x0 = Math.Max(0, x - e2), x1 = Math.Min(W - 1, x + e2);
                        for (int xx = x0; xx <= x1; xx++) { float v = a0[y * W + xx]; if (v > m) m = v; }
                        hm[y * W + x] = m;
                    }
                hmax[e2] = hm;
            }
            int[] ext = new int[2 * r + 1];
            for (int dy = -r; dy <= r; dy++) ext[dy + r] = Mathf.FloorToInt(Mathf.Sqrt(Mathf.Max(0f, r * r + 0.5f - dy * dy)));
            float[] dil = new float[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float m = 0f;
                    for (int dy = -r; dy <= r; dy++)
                    {
                        int yy = y + dy;
                        if (yy < 0 || yy >= H) continue;
                        float v = hmax[ext[dy + r]][yy * W + x];
                        if (v > m) m = v;
                    }
                    dil[y * W + x] = m;
                }

            Color32[] px = new Color32[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    // light 3x3 blur of the grown shape rounds the square corners a little
                    float sum = 0f; int cnt = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy;
                            if (xx < 0 || yy < 0 || xx >= W || yy >= H) continue;
                            sum += dil[yy * W + xx]; cnt++;
                        }
                    float grown = sum / cnt;
                    float a = Mathf.Clamp01(grown * 1.5f - 0.25f) * (1f - a0[y * W + x]);
                    px[y * W + x] = new Color32(70, 255, 90, (byte)Mathf.RoundToInt(a * 255f));
                }

            if (info == null) { info = new OutlineInfo(); outlines[e.Id] = info; }
            if (info.Tex != null) UnityEngine.Object.Destroy(info.Tex);
            Texture2D tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
            tex.name = "RSI_Outline";
            tex.wrapMode = TextureWrapMode.Clamp;
            tex.SetPixels32(px);
            tex.Apply(false, true);
            info.Tex = tex; info.Hash = e.Hash; info.Pad = r; info.W = w; info.H = h;
            if (outlines.Count > 60)
            {
                foreach (KeyValuePair<Guid, OutlineInfo> kv in new List<KeyValuePair<Guid, OutlineInfo>>(outlines))
                    if (kv.Key != e.Id) { if (kv.Value.Tex != null) UnityEngine.Object.Destroy(kv.Value.Tex); outlines.Remove(kv.Key); }
            }
            return info;
        }

        private void DrawOutline(IconItem it, float amt)
        {
            IconEntry e = it.Entry;
            if (e == null || e.Texture == null || it.IconW < 1f || it.IconH < 1f || it.RestHalfH < 0.5f) return;
            int tw = e.Texture.width, th = e.Texture.height;

            // the picture is drawn aspect-correct inside the icon's rect
            float aspect = (float)tw / th;
            float dw = it.IconW, dh = it.IconH;
            if (dw / dh > aspect) dw = dh * aspect; else dh = dw / aspect;
            float growth = Mathf.Max(1f, it.IconH / (2f * it.RestHalfH));
            float restTexel = dw / growth / tw;

            OutlineInfo o = GetOutline(e, restTexel);
            if (o == null) return;
            float texel = dw / o.W;
            float outW = (o.W + o.Pad * 2) * texel, outH = (o.H + o.Pad * 2) * texel;

            Vector2 pivot = new Vector2(it.Center.x, Screen.height - it.Center.y);
            Matrix4x4 keep = GUI.matrix;
            GUIUtility.RotateAroundPivot(-it.IconAngle, pivot);
            GUI.color = new Color(1f, 1f, 1f, amt);
            GUI.DrawTexture(new Rect(pivot.x - outW * 0.5f, pivot.y - outH * 0.5f, outW, outH), o.Tex);
            GUI.matrix = keep;
        }

        private struct LabelLine
        {
            public string Text;
            public Color Col;
            public bool Adv;      // belongs to the Telem+ group
            public float Alpha;   // fade of its part
            public LabelLine(string text, Color col) { Text = text; Col = col; Adv = false; Alpha = 1f; }
        }

        // Vel/Alt colour: bright green with a touch of yellow.
        private static readonly Color TelColor = new Color(0.38f, 1f, 0.12f, 1f);
        private readonly List<LabelLine> lineBuf = new List<LabelLine>();
        private readonly Dictionary<Guid, float[]> labelAmt = new Dictionary<Guid, float[]>();

        private static bool ModeOn(int mode, bool hover, bool isActive)
        {
            return mode == 2 || (mode == 1 && hover);   // 0 = off
        }

        private static string Num(double v, string fmt)
        {
            return v.ToString(fmt, System.Globalization.CultureInfo.InvariantCulture);
        }

        private static string Span(double s)
        {
            if (double.IsNaN(s) || double.IsInfinity(s) || s <= 0) return "-";
            const double day = 21600.0, year = 9201600.0;   // Kerbin day and year
            if (s >= year) return Math.Floor(s / year) + "y " + Math.Floor((s % year) / day) + "d";
            if (s >= day) return Math.Floor(s / day) + "d " + Math.Floor((s % day) / 3600.0) + "h";
            if (s >= 3600.0) return Math.Floor(s / 3600.0) + "h " + Math.Floor((s % 3600.0) / 60.0) + "m";
            return Math.Floor(s / 60.0) + "m " + Math.Floor(s % 60.0) + "s";
        }

        /// <summary>For vessels sitting on the surface: "Landed" plus latitude and longitude, like the stock caption.</summary>
        private static bool SurfaceLines(Vessel v, List<LabelLine> into)
        {
            Vessel.Situations st = v.situation;
            if (st != Vessel.Situations.LANDED && st != Vessel.Situations.SPLASHED && st != Vessel.Situations.PRELAUNCH) return false;

            double lat = v.latitude, lon = v.longitude;
            if (!v.loaded && v.protoVessel != null) { lat = v.protoVessel.latitude; lon = v.protoVessel.longitude; }
            while (lon > 180.0) lon -= 360.0;
            while (lon < -180.0) lon += 360.0;

            string text = st == Vessel.Situations.SPLASHED ? "Splashed" : (st == Vessel.Situations.PRELAUNCH ? "Pre-launch" : "Landed");
            into.Add(new LabelLine(text, TelColor));
            into.Add(new LabelLine("Lat: " + Num(Math.Abs(lat), "0.0000") + "\u00B0 " + (lat >= 0.0 ? "N" : "S"), TelColor));
            into.Add(new LabelLine("Lon: " + Num(Math.Abs(lon), "0.0000") + "\u00B0 " + (lon >= 0.0 ? "E" : "W"), TelColor));
            return true;
        }

        private static string AltText(Vessel v)
        {
            double alt = v.altitude;
            if (!v.loaded && v.orbit != null && v.orbit.referenceBody != null && !v.LandedOrSplashed)
            {
                // unloaded vessels do not update their altitude field; take it from the orbit
                alt = v.orbit.getRelativePositionAtUT(Planetarium.GetUniversalTime()).magnitude - v.orbit.referenceBody.Radius;
            }
            return "Alt: " + Num(alt, "N0") + " m";
        }

        private static string VelText(Vessel v)
        {
            double speed = v.obt_speed;
            if (!v.loaded && v.orbit != null)
            {
                // unloaded vessels do not update obt_speed (it reads 0 in the tracking station)
                speed = v.orbit.getOrbitalVelocityAtUT(Planetarium.GetUniversalTime()).magnitude;
            }
            return "Vel: " + Num(speed, "0.0") + " m/s";
        }

        /// <summary>Time until the next planned maneuver, or -1 if there is none.</summary>
        private static double NextManeuverIn(Vessel v)
        {
            double ut = Planetarium.GetUniversalTime();
            double best = double.MaxValue;
            try
            {
                if (v.patchedConicSolver != null && v.patchedConicSolver.maneuverNodes != null)
                {
                    List<ManeuverNode> nodes = v.patchedConicSolver.maneuverNodes;
                    for (int i = 0; i < nodes.Count; i++)
                        if (nodes[i] != null && nodes[i].UT >= ut - 1.0 && nodes[i].UT < best) best = nodes[i].UT;
                }
                if (best == double.MaxValue && v.protoVessel != null)
                {
                    ConfigNode plan = ReflectionUtil.GetMember<ConfigNode>(v.protoVessel, "flightPlan", null);
                    if (plan != null)
                    {
                        ConfigNode[] mn = plan.GetNodes("MANEUVER");
                        for (int i = 0; i < mn.Length; i++)
                        {
                            double u;
                            if (double.TryParse(mn[i].GetValue("UT"), System.Globalization.NumberStyles.Float,
                                                System.Globalization.CultureInfo.InvariantCulture, out u) && u >= ut - 1.0 && u < best) best = u;
                        }
                    }
                }
            }
            catch (Exception) { }
            return best == double.MaxValue ? -1.0 : Math.Max(0.0, best - ut);
        }

        /// <summary>Crew on board and crew capacity, for loaded and unloaded vessels alike (read from the parts / save data).</summary>
        private static void CrewInfo(Vessel v, out int crew, out int cap)
        {
            crew = 0; cap = 0;
            try
            {
                if (v.loaded && v.parts != null)
                {
                    for (int i = 0; i < v.parts.Count; i++)
                    {
                        Part p = v.parts[i];
                        if (p == null) continue;
                        cap += p.CrewCapacity;
                        if (p.protoModuleCrew != null) crew += p.protoModuleCrew.Count;
                    }
                }
                else if (v.protoVessel != null && v.protoVessel.protoPartSnapshots != null)
                {
                    List<ProtoPartSnapshot> parts = v.protoVessel.protoPartSnapshots;
                    for (int i = 0; i < parts.Count; i++)
                    {
                        ProtoPartSnapshot pp = parts[i];
                        if (pp == null) continue;
                        if (pp.partInfo != null && pp.partInfo.partPrefab != null) cap += pp.partInfo.partPrefab.CrewCapacity;
                        if (pp.protoModuleCrew != null) crew += pp.protoModuleCrew.Count;
                    }
                }
            }
            catch (Exception) { }
        }

        private static Color TypeColor(VesselType t)
        {
            switch (t)
            {
                case VesselType.Ship: return new Color(0.20f, 0.50f, 1.00f);      // blue
                case VesselType.Plane: return new Color(0.10f, 0.95f, 1.00f);     // cyan
                case VesselType.Probe: return new Color(1.00f, 0.90f, 0.10f);     // yellow
                case VesselType.Lander: return new Color(1.00f, 0.50f, 0.05f);    // orange
                case VesselType.Rover: return new Color(0.45f, 1.00f, 0.10f);     // lime
                case VesselType.Station: return new Color(0.70f, 0.30f, 1.00f);   // violet
                case VesselType.Base: return new Color(0.05f, 1.00f, 0.55f);      // green-teal
                case VesselType.Relay: return new Color(1.00f, 0.15f, 0.70f);     // magenta
                case VesselType.EVA: return new Color(1.00f, 1.00f, 1.00f);       // white
                default: return new Color(1.00f, 0.25f, 0.25f);                   // debris and others: red
            }
        }

        /// <summary>Colour-coded extras: Ap, Pe, inclination, period, crew, time to the next maneuver.</summary>
        private static void AdvLines(Vessel v, List<LabelLine> into)
        {
            Orbit o = v.orbit;
            if (o != null && !v.LandedOrSplashed && v.situation != Vessel.Situations.PRELAUNCH)
            {
                bool closed = o.eccentricity < 1.0;
                if (closed) into.Add(new LabelLine("Ap: " + Num(o.ApA, "N0") + " m", new Color(0.45f, 0.78f, 1f)));
                into.Add(new LabelLine("Pe: " + Num(o.PeA, "N0") + " m", new Color(1f, 0.58f, 0.38f)));
                into.Add(new LabelLine("Inc: " + Num(o.inclination, "0.0") + "\u00B0", new Color(0.78f, 0.62f, 1f)));
                if (closed) into.Add(new LabelLine("Period: " + Span(o.period), new Color(0.55f, 1f, 0.62f)));
            }

            int cap, crew;
            CrewInfo(v, out crew, out cap);
            if (cap > 0) into.Add(new LabelLine("Crew: " + crew + "/" + cap, new Color(0.5f, 0.95f, 0.9f)));

            if (o != null && !v.LandedOrSplashed &&
                (o.patchEndTransition == Orbit.PatchTransitionType.ENCOUNTER || o.patchEndTransition == Orbit.PatchTransitionType.ESCAPE))
            {
                double left = o.EndUT - Planetarium.GetUniversalTime();
                if (left > 0.0 && !double.IsInfinity(left))
                {
                    string target = o.nextPatch != null && o.nextPatch.referenceBody != null ? o.nextPatch.referenceBody.bodyName : "escape";
                    into.Add(new LabelLine("SOI: " + target + " in " + Span(left), new Color(1f, 0.8f, 0.3f)));
                }
            }

            double node = NextManeuverIn(v);
            if (node >= 0.0) into.Add(new LabelLine("Maneuver in " + Span(Math.Max(node, 1.0)), new Color(1f, 0.55f, 0.85f)));
        }


        private void OnGUI()
        {
            if (!Settings.Enabled || items.Count == 0) return;
            bool labels = Settings.CustomLabels;
            if (!labels && !Settings.IconOutline) return;
            if (Event.current.type != EventType.Repaint) return;

            EnsureLabelStyles();
            Vessel active = FlightGlobals.ActiveVessel;
            Vector2 mouse = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
            float dt = Time.unscaledDeltaTime;
            Color old = GUI.color;
            bool overMenu = IconMenu.MouseOverMenu;

            for (int i = 0; i < items.Count; i++)
            {
                IconItem it = items[i];
                if (it.V == null || it.T.Declutter < 0.5f) continue;

                // a slightly generous hit area, so labels do not wait for the icon to finish growing
                Rect hit = new Rect(it.Screen.x - 6f, it.Screen.y - 6f, it.Screen.width + 12f, it.Screen.height + 12f);
                bool hover = !overMenu && hit.Contains(mouse);
                bool isActive = it.V == active;

                if (Settings.IconOutline && it.Entry != null)
                {
                    float amt;
                    outlineAmt.TryGetValue(it.V.id, out amt);
                    bool sel = IsSelectedVessel(it.V);
                    amt = Mathf.MoveTowards(amt, (hover || sel) ? 1f : 0f, dt / 0.12f);
                    outlineAmt[it.V.id] = amt;
                    if (amt > 0.01f) DrawOutline(it, amt);
                }

                if (!labels) continue;

                VesselType vt = it.V.vesselType;
                float[] A;
                if (!labelAmt.TryGetValue(it.V.id, out A)) { A = new float[4]; labelAmt[it.V.id] = A; }
                float step = dt / 0.14f;
                A[0] = Mathf.MoveTowards(A[0], ModeOn(Settings.LabelModeFor(vt, Settings.LabelName), hover, isActive) ? 1f : 0f, step);
                A[1] = Mathf.MoveTowards(A[1], ModeOn(Settings.LabelModeFor(vt, Settings.LabelTel), hover, isActive) ? 1f : 0f, step);
                A[2] = Mathf.MoveTowards(A[2], ModeOn(Settings.LabelModeFor(vt, Settings.LabelAdv), hover, isActive) ? 1f : 0f, step);
                A[3] = Mathf.MoveTowards(A[3], ModeOn(Settings.LabelModeFor(vt, Settings.LabelFuel), hover, isActive) ? 1f : 0f, step);

                bool showName = A[0] > 0.01f, showTel = A[1] > 0.01f, showAdv = A[2] > 0.01f;
                float frac = 0f;
                bool showFuel = A[3] > 0.01f && GetFuel(it.V, out frac);
                lineBuf.Clear();
                if (showTel)
                {
                    int first0 = lineBuf.Count;
                    if (SurfaceLines(it.V, lineBuf))
                    {
                        // landed / splashed / on the pad: situation and coordinates instead of velocity and altitude
                    }
                    else
                    {
                        lineBuf.Add(new LabelLine(VelText(it.V), TelColor));
                        lineBuf.Add(new LabelLine(AltText(it.V), TelColor));
                    }
                    for (int q = first0; q < lineBuf.Count; q++)
                    {
                        LabelLine l0 = lineBuf[q]; l0.Alpha = A[1]; lineBuf[q] = l0;
                    }
                }
                if (showAdv)
                {
                    int first = lineBuf.Count;
                    AdvLines(it.V, lineBuf);
                    for (int q = first; q < lineBuf.Count; q++)
                    {
                        LabelLine l = lineBuf[q]; l.Adv = true; l.Alpha = A[2]; lineBuf[q] = l;
                    }
                }
                if (!showName && !showFuel && lineBuf.Count == 0) continue;

                float lead = Mathf.Max(Mathf.Max(A[0], A[1]), Mathf.Max(A[2], showFuel ? A[3] : 0f));
                float ease = lead * lead * (3f - 2f * lead);
                DrawCard(it.V.vesselName, showName, A[0], frac, showFuel, A[3], lineBuf, TypeColor(vt), it.Center.x,
                         Screen.height - (it.Center.y - it.RestHalfH * 0.88f) + 2f + (1f - ease) * 6f, ease);
            }
            GUI.color = old;
        }

        private static void ShadowLabel(Rect r, string text, GUIStyle style, Color col, float alpha)
        {
            GUI.color = new Color(0f, 0f, 0f, 0.75f * alpha);
            GUI.Label(new Rect(r.x + 1f, r.y + 1f, r.width, r.height), text, style);   // soft shadow keeps text readable without a box
            col.a *= alpha;
            GUI.color = col;
            GUI.Label(r, text, style);
        }

        /// <summary>
        /// One tile under an icon, centred: name (white), telemetry lines, then a fainter, smaller Telem+ group
        /// under a hairline, and/or a fuel bar. Parts fade with their own alpha; the whole tile slides up as it appears.
        /// </summary>
        private void DrawCard(string vesselName, bool showName, float nameA, float fuel, bool showFuel, float fuelA,
                              List<LabelLine> lines, Color accent, float centerX, float top, float boxA)
        {
            float k = Mathf.Clamp(Settings.LabelScale, 0.6f, 2.5f);
            float padX = 10f * k, padY = 2f * k, barW = 52f * k, barH = 6f * k, gap = 6f * k;
            float nameGap = 3f * k, groupGap = 4f * k, fuelGap = 2f * k;
            int nameFont = Mathf.Max(8, Mathf.RoundToInt(15f * k));
            int lineFont = Mathf.Max(8, Mathf.RoundToInt(14f * k));
            int advFont = Mathf.Max(8, Mathf.RoundToInt(12.5f * k));
            int fuelFont = Mathf.Max(8, Mathf.RoundToInt(13f * k));
            nameStyle.fontSize = nameFont;
            fuelStyle.fontSize = fuelFont;

            int mainCount = 0, advCount = 0;
            float linesW = 0f;
            for (int i = 0; i < lines.Count; i++)
            {
                lineStyle.fontSize = lines[i].Adv ? advFont : lineFont;
                linesW = Mathf.Max(linesW, lineStyle.CalcSize(new GUIContent(lines[i].Text)).x);
                if (lines[i].Adv) advCount++; else mainCount++;
            }

            // Row heights follow the font size directly; the style's own height adds a lot of empty space.
            float nameH = showName ? nameFont * 1.05f : 0f;
            float lineH = lineFont * 1.0f, advH = advFont * 1.0f;
            float nameW = showName ? nameStyle.CalcSize(new GUIContent(vesselName)).x : 0f;
            string pct = Mathf.RoundToInt(fuel * 100f) + "%";
            float pctW = showFuel ? fuelStyle.CalcSize(new GUIContent(pct)).x : 0f;
            float fuelRowW = showFuel ? barW + gap + pctW : 0f;
            float fuelRowH = showFuel ? Mathf.Max(fuelFont * 1.05f, barH) : 0f;

            bool group1 = showName || mainCount > 0;
            float h = padY * 2f + nameH + lineH * mainCount + advH * advCount + fuelRowH;
            if (showName && (mainCount > 0 || advCount > 0 || showFuel)) h += nameGap;
            if (group1 && advCount > 0) h += groupGap;
            if (showFuel && (group1 || advCount > 0)) h += fuelGap;
            float w = Mathf.Max(Mathf.Max(nameW, fuelRowW), linesW) + padX * 2f;
            Rect card = new Rect(centerX - w * 0.5f, top, w, h);

            if (Settings.LabelBox)
            {
                GUI.color = new Color(1f, 1f, 1f, boxA);
                GUI.Box(card, GUIContent.none, cardStyle);
            }

            if (Settings.AccentStripes && Settings.LabelBox)
            {
                accent.a = 0.95f * boxA;                                  // vessel-type stripe on the left edge
                GUI.color = accent;
                GUI.DrawTexture(new Rect(card.x + 3.5f * k, card.y + 4f * k, 2.5f * k, Mathf.Max(2f, h - 8f * k)), Texture2D.whiteTexture);
            }
            else if (Settings.AccentStripes && showName)
            {
                // no box: just a short line next to the name
                float sx = card.x + (card.width - nameW) * 0.5f - 7f * k;
                float sy = card.y + padY + nameH * 0.12f, sh = nameH * 0.76f;
                GUI.color = new Color(0f, 0f, 0f, 0.6f * nameA);          // dark edge so the line reads on any background
                GUI.DrawTexture(new Rect(sx - 1f, sy - 1f, 3f * k + 2f, sh + 2f), Texture2D.whiteTexture);
                accent.a = 0.95f * nameA;
                GUI.color = accent;
                GUI.DrawTexture(new Rect(sx, sy, 3f * k, sh), Texture2D.whiteTexture);
            }

            float y = card.y + padY;
            if (showName)
            {
                ShadowLabel(new Rect(card.x, y, card.width, nameH), vesselName, nameStyle, Color.white, nameA);
                y += nameH;
                if (mainCount > 0 || advCount > 0 || showFuel) y += nameGap;
            }

            bool sepDone = false;
            for (int i = 0; i < lines.Count; i++)
            {
                LabelLine l = lines[i];
                if (l.Adv && !sepDone)
                {
                    sepDone = true;
                    if (group1)
                    {
                        float sw = card.width * 0.55f;
                        GUI.color = new Color(1f, 1f, 1f, 0.2f * l.Alpha);
                        GUI.DrawTexture(new Rect(card.x + (card.width - sw) * 0.5f, y + groupGap * 0.5f - 0.5f, sw, 1f), Texture2D.whiteTexture);
                        y += groupGap;
                    }
                }
                lineStyle.fontSize = l.Adv ? advFont : lineFont;
                float lh = l.Adv ? advH : lineH;
                Color lc = l.Adv ? Color.Lerp(l.Col, new Color(0.8f, 0.82f, 0.88f), 0.18f) : l.Col;
                ShadowLabel(new Rect(card.x, y, card.width, lh), l.Text, lineStyle, lc, l.Alpha);
                y += lh;
            }

            if (showFuel)
            {
                if (group1 || advCount > 0) y += fuelGap;
                Color level = fuel > 0.5f ? new Color(0.45f, 0.9f, 0.5f)
                            : (fuel > 0.2f ? new Color(1f, 0.82f, 0.3f) : new Color(1f, 0.4f, 0.35f));
                float fuelX = card.x + (card.width - fuelRowW) * 0.5f;
                float barY = y + (fuelRowH - barH) * 0.5f;

                GUI.color = new Color(1f, 1f, 1f, 0.16f * fuelA);
                GUI.DrawTexture(new Rect(fuelX, barY, barW, barH), Texture2D.whiteTexture);         // track
                level.a = fuelA;
                GUI.color = level;
                GUI.DrawTexture(new Rect(fuelX, barY, Mathf.Max(1f, barW * Mathf.Clamp01(fuel)), barH), Texture2D.whiteTexture);
                level.a = 1f;
                ShadowLabel(new Rect(fuelX + barW + gap, y, pctW + 2f, fuelRowH), pct, fuelStyle, level, fuelA);
            }
        }

        /// <summary>A stand-in copy of an icon that stock UI just hid; it fades out where the icon was.</summary>
        private void SpawnGhost(Tracked t)
        {
            if (!t.HasLast || t.CanvasRoot == null || t.Fade <= 0.02f) return;
            if (t.AppliedSprite == null && t.AppliedTexture == null) return;

            GameObject go = new GameObject("RSI_Ghost", typeof(RectTransform));
            go.transform.SetParent(t.CanvasRoot, false);
            RectTransform rt = (RectTransform)go.transform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = t.LastSize;
            rt.position = t.LastCenter;
            rt.rotation = t.LastRot;
            Vector3 pl = t.CanvasRoot.lossyScale;
            if (Mathf.Abs(pl.x) > 1e-6f && Mathf.Abs(pl.y) > 1e-6f)
                rt.localScale = new Vector3(t.LastLossy.x / pl.x, t.LastLossy.y / pl.y, 1f);

            if (t.AppliedSprite != null)
            {
                Image im = go.AddComponent<Image>();
                im.sprite = t.AppliedSprite;
                im.preserveAspect = true;
                im.raycastTarget = false;
            }
            else
            {
                RawImage ri = go.AddComponent<RawImage>();
                ri.texture = t.AppliedTexture;
                ri.raycastTarget = false;
            }

            CanvasGroup cg = go.AddComponent<CanvasGroup>();
            cg.alpha = t.Fade;
            cg.blocksRaycasts = false;
            cg.interactable = false;
            go.transform.SetAsLastSibling();

            Ghost gh = new Ghost();
            gh.Go = go;
            gh.Group = cg;
            gh.Start = t.Fade;
            ghosts.Add(gh);
        }

        private void UpdateGhosts()
        {
            if (ghosts.Count == 0) return;
            float fadeSec = Mathf.Max(0.05f, Settings.FadeSeconds);
            float dt = Time.unscaledDeltaTime;
            for (int i = ghosts.Count - 1; i >= 0; i--)
            {
                Ghost gh = ghosts[i];
                gh.Age += dt;
                float a = gh.Start * (1f - gh.Age / fadeSec);
                if (gh.Go == null || a <= 0f)
                {
                    if (gh.Go != null) Destroy(gh.Go);
                    ghosts.RemoveAt(i);
                }
                else gh.Group.alpha = a;
            }
        }

        // ---- orientation ----

        /// <summary>Screen rotation in degrees for this vessel's map icon, smoothed over time.</summary>
        private float IconAngle(Vessel v, IconEntry e)
        {
            if (Settings.Orientation == IconOrientation.Fixed) return Settings.FixedRotation;

            float target = 0f;
            bool ok = ScreenAngle(v, e, true, out target);
            float cur;
            bool have = angles.TryGetValue(v.id, out cur);
            if (!ok && !have) ok = ScreenAngle(v, e, false, out target);

            if (!have)
            {
                if (!ok) return 0f;
                angles[v.id] = target;
                return target;
            }
            if (ok)
            {
                // ease towards the target along the shortest way round; a failed reading keeps the last angle
                cur += Mathf.DeltaAngle(cur, target) * (1f - Mathf.Exp(-12f * Time.unscaledDeltaTime));
                angles[v.id] = cur;
            }
            return cur;
        }

        /// <summary>
        /// Rotation that makes the picture's nose point where it should on screen: along the craft's real nose
        /// (useShip) or along its orbit's direction of travel.
        /// </summary>
        private static bool ScreenAngle(Vessel v, IconEntry e, bool useShip, out float angle)
        {
            angle = 0f;
            Camera cam = PlanetariumCamera.Camera;
            if (cam == null || v.orbit == null) return false;

            double ut = Planetarium.GetUniversalTime();
            Vector3 p0, p1;
            float k;

            if (useShip)
            {
                Vector3 nose;
                if (e.HasNose)
                {
                    Quaternion q = v.transform.rotation;
                    if (!v.loaded && q == Quaternion.identity && v.mainBody != null && v.mainBody.bodyTransform != null)
                        q = v.mainBody.bodyTransform.rotation * v.srfRelRotation;
                    nose = q * e.NoseLocal;
                }
                else if (v.loaded && v.ReferenceTransform != null) nose = v.ReferenceTransform.up;
                else return false;

                if (nose.sqrMagnitude < 1e-6f) return false;
                p0 = (Vector3)ScaledSpace.LocalToScaledSpace(v.orbit.getTruePositionAtUT(ut));
                k = 0.02f * Vector3.Distance(cam.transform.position, p0);
                p1 = p0 + nose.normalized * k;
            }
            else
            {
                if (v.LandedOrSplashed) return false;
                double period = v.orbit.period;
                double dt = (period > 1.0 && !double.IsInfinity(period) && !double.IsNaN(period)) ? period * 0.02 : 60.0;
                // a chord centred on now is the tangent at now
                p0 = (Vector3)ScaledSpace.LocalToScaledSpace(v.orbit.getTruePositionAtUT(ut - dt * 0.5));
                p1 = (Vector3)ScaledSpace.LocalToScaledSpace(v.orbit.getTruePositionAtUT(ut + dt * 0.5));
                k = (p1 - p0).magnitude;
            }

            Vector3 s0 = cam.WorldToScreenPoint(p0);
            Vector3 s1 = cam.WorldToScreenPoint(p1);
            if (s0.z <= 0f || s1.z <= 0f) return false;

            Vector2 d = new Vector2(s1.x - s0.x, s1.y - s0.y);

            // a nose pointing at or away from the camera has no usable screen direction
            Vector3 sr = cam.WorldToScreenPoint(p0 + cam.transform.right * Mathf.Max(k, 1e-6f));
            float full = new Vector2(sr.x - s0.x, sr.y - s0.y).magnitude;
            if (d.magnitude < 0.12f * Mathf.Max(full, 1e-4f) || d.sqrMagnitude < 1e-6f) return false;

            float noseAngle = e.HasNose ? e.NoseAngle : 90f;
            angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg - noseAngle;
            return true;
        }

        // ---- hiding the stock icon that is drawn over a snapshot ----

        private void HideDuplicates(Graphic target, GameObject root)
        {
            if (root == null) return;

            List<Graphic> list;
            float at;
            duplicates.TryGetValue(target, out list);
            duplicatesAt.TryGetValue(target, out at);
            if (list == null || Time.unscaledTime - at > 2f)
            {
                list = FindDuplicates(target, root);
                duplicates[target] = list;
                duplicatesAt[target] = Time.unscaledTime;
            }

            for (int i = 0; i < list.Count; i++)
            {
                Graphic d = list[i];
                if (d == null) continue;
                // CanvasRenderer alpha, not Graphic.color: stock code rewrites the colour, not this.
                // Alpha 0 hides it but it keeps receiving clicks, so selecting the vessel still works.
                d.canvasRenderer.SetAlpha(0f);
                hiddenNow.Add(d);
                hiddenEver.Add(d);
            }
        }

        private List<Graphic> FindDuplicates(Graphic target, GameObject root)
        {
            List<Graphic> result = new List<Graphic>();

            // Compare against the target's size before our size scaling, which the stock icon does not have.
            Rect mine = WorldRect(target.rectTransform);
            Tracked tt;
            float s = tracked.TryGetValue(target, out tt) ? tt.AppliedScale : 1f;
            if (s > 0.01f && !Mathf.Approximately(s, 1f))
            {
                Vector2 size = mine.size / s;
                mine = new Rect(mine.center - size * 0.5f, size);
            }

            Graphic[] all = root.GetComponentsInChildren<Graphic>(true);
            for (int i = 0; i < all.Length; i++)
            {
                Graphic g = all[i];
                if (g == target || !IconLocator.IsPicture(g) || tracked.ContainsKey(g)) continue;

                if (Settings.IsHideListed(g.name))
                {
                    result.Add(g);
                    continue;
                }

                if (!Settings.HideOverlappingIcons || !g.isActiveAndEnabled || IsProtectedName(g.name)) continue;
                if (SimilarRect(mine, WorldRect(g.rectTransform))) result.Add(g);
            }

            if (Log.Verbose && result.Count > 0)
            {
                string names = "";
                for (int i = 0; i < result.Count; i++) names += "'" + result[i].name + "' ";
                Log.Dbg("Hiding duplicate icon image(s) " + names + "next to '" + target.name + "'.");
            }
            return result;
        }

        private void RestoreHidden()
        {
            if (hiddenEver.Count == 0) return;

            tmpList.Clear();
            foreach (Graphic d in hiddenEver)
                if (d == null || !hiddenNow.Contains(d)) tmpList.Add(d);

            for (int i = 0; i < tmpList.Count; i++)
            {
                Graphic d = tmpList[i];
                hiddenEver.Remove(d);
                if (d != null) d.canvasRenderer.SetAlpha(1f);
            }
            tmpList.Clear();
        }

        private static bool IsProtectedName(string objectName)
        {
            for (int i = 0; i < ProtectedNameParts.Length; i++)
                if (objectName.IndexOf(ProtectedNameParts[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        private static Rect WorldRect(RectTransform rt)
        {
            rt.GetWorldCorners(WorldCorners);
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            for (int i = 0; i < 4; i++)
            {
                Vector3 c = WorldCorners[i];
                if (c.x < minX) minX = c.x;
                if (c.y < minY) minY = c.y;
                if (c.x > maxX) maxX = c.x;
                if (c.y > maxY) maxY = c.y;
            }
            return Rect.MinMaxRect(minX, minY, maxX, maxY);
        }

        /// <summary>Same place and roughly the same size (frames, backgrounds and hit areas are usually much bigger).</summary>
        private static bool SimilarRect(Rect a, Rect b)
        {
            if (a.width <= 0f || a.height <= 0f || b.width <= 0f || b.height <= 0f) return false;

            float rw = b.width / a.width;
            float rh = b.height / a.height;
            if (rw < 0.5f || rw > 2.2f || rh < 0.5f || rh > 2.2f) return false;

            float dx = Mathf.Abs(a.center.x - b.center.x);
            float dy = Mathf.Abs(a.center.y - b.center.y);
            return dx <= 0.5f * Mathf.Max(a.width, b.width) && dy <= 0.5f * Mathf.Max(a.height, b.height);
        }

        // ---- restoring ----

        private void RestoreUnseen(bool list, HashSet<Graphic> seen)
        {
            toRestore.Clear();
            foreach (KeyValuePair<Graphic, Tracked> kv in tracked)
            {
                if (kv.Value.IsList != list) continue;
                if (kv.Key == null || !seen.Contains(kv.Key)) toRestore.Add(kv.Key);
            }

            for (int i = 0; i < toRestore.Count; i++)
            {
                Graphic g = toRestore[i];
                Tracked t = tracked[g];
                tracked.Remove(g);
                duplicates.Remove(g);
                duplicatesAt.Remove(g);

                // the icon is gone or hidden by stock UI: let a copy of it fade out where it was
                if (!t.IsList && t.WasActive && Settings.FadeSeconds > 0.001f && (g == null || !g.gameObject.activeInHierarchy))
                    SpawnGhost(t);
                if (g == null) continue;

                if (t.HasScale) g.rectTransform.localScale = t.OrigScale;
                if (t.HasRot) g.rectTransform.localRotation = t.OrigRot;
                if (t.Group != null)
                {
                    if (t.AddedGroup) Destroy(t.Group); else t.Group.alpha = 1f;
                }

                // Only undo our own override; if stock or a theme already replaced it, leave their value alone.
                Image img = g as Image;
                RawImage raw = g as RawImage;
                if (img != null && img.sprite == t.AppliedSprite)
                {
                    img.sprite = t.OrigSprite;
                    img.type = t.OrigType;
                    img.preserveAspect = t.OrigPreserve;
                    if (t.HasColor) img.color = t.OrigColor;
                }
                else if (raw != null && raw.texture == t.AppliedTexture)
                {
                    raw.texture = t.OrigTexture;
                    raw.uvRect = t.OrigUv;
                    if (t.HasColor) raw.color = t.OrigColor;
                }
            }
        }

        private void OnDestroy()
        {
            if (captionHooked) { Canvas.willRenderCanvases -= ApplyCaptionHide; captionHooked = false; }
            // The scene is going away and its UI dies with it; nothing to restore.
            tracked.Clear();
            mapCache.Clear();
            duplicates.Clear();
            duplicatesAt.Clear();
            hiddenNow.Clear();
            hiddenEver.Clear();
            if (cardTexture != null) Destroy(cardTexture);
            for (int i = 0; i < ghosts.Count; i++) if (ghosts[i].Go != null) Destroy(ghosts[i].Go);
            ghosts.Clear();
        }
    }
}
