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
            // icon moved aside because it overlaps a more important one
            public Vector2 ShiftPx;       // the shift in screen pixels that is currently applied
            public Vector2 ShiftTarget;   // and where it is heading
            public bool HasShift;
            public Vector3 LastPos;       // where we last put the map node, and where stock had it
            public Vector3 LastBase;
            public Guid LockAnchor;       // the hovered / selected vessel this icon was pushed away from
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
            ComputeHover();
            UpdateGhosts();
            HideStockCaption();
            ApplyBlocker();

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
            float scale = isList ? Settings.ListIconScale : Settings.MapIconScale * entry.SizeScale * entry.Comp;
            if (!isList)
            {
                // Gentle grow while the mouse is over the icon (the last frame's rect, a little wider once growing).
                bool over = false;
                if (Settings.HoverGrow && t.HasScreen && t.Declutter > 0.5f)
                {
                    over = ReferenceEquals(t, hoverT);       // the one icon nearest the cursor (decided at the end of the last frame)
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
            public Vector2 BaseCenter; // where the icon really is (Center is where it is drawn once moved aside)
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
            bool isTarget = false;
            try { isTarget = FlightGlobals.fetch != null && FlightGlobals.fetch.VesselTarget != null && ReferenceEquals(FlightGlobals.fetch.VesselTarget as Vessel, v); }
            catch (Exception) { }
            // the flown vessel first, then its target, then everything else (debris last)
            it.Priority = (v == FlightGlobals.ActiveVessel ? 1e6f : 0f) + (isTarget ? 5e5f : 0f) +
                          (v.vesselType == VesselType.Debris ? 0f : 1e4f) + extent;
            it.BaseCenter = it.Center;
            items.Add(it);
            ShownIds.Add(v.id);
        }

        /// <summary>Fades the smaller of two icons that overlap, then sets every map icon's final alpha.</summary>
        // Only one icon reacts to the cursor: of the icons whose hit area (the icon plus a little padding, sized by the
        // "Icon selection area" setting) contains it, the one the cursor is closest to the centre of.
        private Tracked hoverT;
        private Guid hoverId;

        private void ComputeHover()
        {
            Guid prevHover = hoverId;
            hoverT = null;
            hoverId = Guid.Empty;
            if (IconMenu.MouseOverMenu) return;
            Vector2 m = new Vector2(Input.mousePosition.x, Input.mousePosition.y);
            float area = Mathf.Clamp(Settings.HoverArea, 0.2f, 2f);
            float best = float.MaxValue;
            // the cursor inside an icon's label (or its crew card) keeps that icon hovered, grown and outlined
            Vector2 mg = new Vector2(m.x, Screen.height - m.y);
            for (int i = 0; i < items.Count; i++)
            {
                IconItem li = items[i];
                if (li.V == null || li.T == null || li.T.Declutter < 0.5f) continue;
                Rect lr;
                if (cardRects.TryGetValue(li.V.id, out lr) && lr.Contains(mg)) { hoverT = li.T; hoverId = li.V.id; return; }
            }
            for (int i = 0; i < items.Count; i++)
            {
                IconItem it = items[i];
                if (it.V == null || it.T == null || it.T.Declutter < 0.5f) continue;
                float hw = (it.Screen.width * 0.5f + 6f) * area, hh = (it.Screen.height * 0.5f + 6f) * area;
                if (hw < 1f || hh < 1f) continue;
                float dx = Mathf.Abs(m.x - it.Center.x) / hw, dy = Mathf.Abs(m.y - it.Center.y) / hh;
                if (dx > 1f || dy > 1f) continue;
                float d = dx * dx + dy * dy;
                if (it.V.id == prevHover) d *= 0.4f;          // stay on the icon already hovered unless another is clearly closer
                if (d < best) { best = d; hoverT = it.T; hoverId = it.V.id; }
            }
        }

        private void FinishIcons()
        {
            float dt = Time.unscaledDeltaTime;
            int n = items.Count;

            itemHidden.Clear();
            for (int i = 0; i < n; i++) itemHidden.Add(false);

            if (n > 1) items.Sort(delegate (IconItem a, IconItem b) { return b.Priority.CompareTo(a.Priority); });
            SpreadItems(dt);
            StackOrder();
            MeasureBasePx();

            for (int i = 0; i < n; i++)
            {
                Tracked t = items[i].T;
                t.Declutter = 1f;          // icons are no longer faded when they overlap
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

        /// <summary>The icon rect size (screen px) at Icon Scale 1.0 and size scale 1.0, for the menu.</summary>
        internal static float BaseIconPx;

        private void MeasureBasePx()
        {
            for (int i = 0; i < items.Count; i++)
            {
                IconItem it = items[i];
                if (it.Entry == null || it.T == null || it.T.AppliedScale < 0.05f || it.IconW < 2f) continue;
                BaseIconPx = Mathf.Lerp(BaseIconPx, it.IconW / it.T.AppliedScale, BaseIconPx < 1f ? 1f : 0.1f);
                return;
            }
        }

        // ---- stacking: the flown vessel's icon on top, debris below everything else ----

        private readonly Dictionary<Transform, int> debrisPerParent = new Dictionary<Transform, int>();

        private void StackOrder()
        {
            Vessel flown = FlightGlobals.ActiveVessel;
            debrisPerParent.Clear();
            for (int i = 0; i < items.Count; i++)
            {
                IconItem it = items[i];
                if (it.V == null || it.Root == null || it.V.vesselType != VesselType.Debris) continue;
                Transform p = it.Root.transform.parent;
                if (p == null) continue;
                int c;
                debrisPerParent.TryGetValue(p, out c);
                debrisPerParent[p] = c + 1;
            }
            for (int i = 0; i < items.Count; i++)
            {
                IconItem it = items[i];
                if (it.V == null || it.Root == null) continue;
                Transform tr = it.Root.transform, p = tr.parent;
                if (p == null) continue;
                if (it.V.vesselType == VesselType.Debris)
                {
                    int c;
                    debrisPerParent.TryGetValue(p, out c);
                    if (tr.GetSiblingIndex() >= c) tr.SetAsFirstSibling();
                }
                else if (it.V == flown)
                {
                    if (tr.GetSiblingIndex() != p.childCount - 1) tr.SetAsLastSibling();
                }
            }
        }

        // ---- spreading: overlapping icons are pushed away from the more important one ----

        private readonly List<int> anchorIdx = new List<int>();

        private static bool WithinSpreadRange(Vessel a, Vessel b)
        {
            try { return (a.GetWorldPos3D() - b.GetWorldPos3D()).magnitude <= Settings.SpreadRangeKm * 1000.0; }
            catch (Exception) { return true; }
        }

        /// <summary>Would an icon of radius r at this position (screen pixels, bottom-left origin) lie under another vessel's label box?</summary>
        private bool HitsCard(Vector2 c, float r, Guid self)
        {
            Rect ir = new Rect(c.x - r - 2f, Screen.height - c.y - r - 2f, 2f * r + 4f, 2f * r + 4f);
            foreach (KeyValuePair<Guid, Rect> kv in cardRects)
                if (kv.Key != self && kv.Value.Overlaps(ir)) return true;
            return false;
        }

        private float noAnchorTime, spreadIdle;
        private Guid spreadAnchor;
        private readonly HashSet<Guid> selAnch = new HashSet<Guid>();

        private void SpreadItems(float dt)
        {
            int n = items.Count;
            // 1. where each icon really is (the stock position), and what we had added to it
            for (int i = 0; i < n; i++)
            {
                IconItem it = items[i];
                Tracked t = it.T;
                Vector2 cur = Vector2.zero;
                if (it.Root != null && t.HasShift && it.Root.transform.position == t.LastPos) cur = t.ShiftPx;
                it.BaseCenter = it.Center - cur;
                items[i] = it;
            }

            // 2. where each one should be: icons that the hovered / selected icon would cover move out of its way
            //    and then stay put (locked) for as long as that anchor stays hovered / selected, so nothing jitters
            // The hovered vessel becomes the "group anchor" and stays it while the cursor is on it or on one of the
            // icons it pushed aside, so hovering a pushed icon never re-triggers the spreading.
            selAnch.Clear();
            for (int i = 0; i < n; i++)
                if (items[i].V != null && items[i].Root != null && IsSelectedVessel(items[i].V)) selAnch.Add(items[i].V.id);
            if (hoverId != Guid.Empty)
            {
                bool inGroup = hoverId == spreadAnchor;
                if (!inGroup)
                    for (int i = 0; i < n && !inGroup; i++)
                        if (items[i].V != null && items[i].V.id == hoverId)
                        {
                            Guid la = items[i].T.LockAnchor;
                            inGroup = la != Guid.Empty && (la == spreadAnchor || selAnch.Contains(la));
                        }
                if (!inGroup) spreadAnchor = hoverId;
                spreadIdle = 0f;
            }
            else
            {
                spreadIdle += dt;
                if (spreadIdle > 0.3f) spreadAnchor = Guid.Empty;
            }
            anchorIdx.Clear();
            for (int i = 0; i < n; i++)
                if (items[i].V != null && items[i].Root != null && (items[i].V.id == spreadAnchor || selAnch.Contains(items[i].V.id))) anchorIdx.Add(i);
            if (anchorIdx.Count > 0) noAnchorTime = 0f; else noAnchorTime += dt;
            for (int i = 0; i < n; i++)
            {
                IconItem it = items[i];
                Tracked t = it.T;
                bool isAnchor = anchorIdx.Contains(i);
                Vector2 target = Vector2.zero;
                if (isAnchor)
                {
                    target = t.ShiftTarget;                                              // an anchor keeps where it is: no jumping back
                }
                else if (it.Root != null && (it.Entry == null || t.Fade > 0.2f))
                {
                    bool lockValid = false;
                    if (t.LockAnchor != Guid.Empty)
                    {
                        for (int q = 0; q < anchorIdx.Count && !lockValid; q++) lockValid = items[anchorIdx[q]].V.id == t.LockAnchor;
                        if (!lockValid && anchorIdx.Count == 0 && noAnchorTime < 0.5f) lockValid = true;   // brief gap between two hovers
                    }
                    Vector2 pos = it.BaseCenter;
                    float rj = Mathf.Max(4f, it.RestHalfH);
                    Guid pusher = Guid.Empty;
                    Vector2 lastHi = Vector2.zero;
                    for (int q = 0; q < anchorIdx.Count; q++)
                    {
                        IconItem hi = items[anchorIdx[q]];
                        if (!WithinSpreadRange(it.V, hi.V)) continue;                    // far apart in space: just move the camera
                        float minD = 1.3f * Mathf.Max(4f, hi.RestHalfH) + rj + 6f;      // the hovered icon grows a little
                        Vector2 hiPos = hi.BaseCenter + hi.T.ShiftTarget;                // where that icon is drawn
                        Vector2 d = pos - hiPos;
                        float dist = d.magnitude;
                        if (dist >= minD) continue;
                        Vector2 dir;
                        if (dist < 0.5f)
                        {
                            float ang = (i * 2.399f) + q;                                // exactly on top: pick a direction
                            dir = new Vector2(Mathf.Cos(ang), Mathf.Sin(ang));
                        }
                        else dir = d / dist;
                        pos = hiPos + dir * minD;
                        pusher = hi.V.id;
                        lastHi = hiPos;
                    }
                    float cap = 4f * rj + 10f;
                    if (pusher != Guid.Empty && lockValid && t.LockAnchor == pusher && t.ShiftTarget.sqrMagnitude > 0.01f)
                    {
                        target = t.ShiftTarget;                                          // already moved aside: stay put
                    }
                    else if (pusher != Guid.Empty)
                    {
                        Vector2 pushed = pos - it.BaseCenter;
                        // an icon that would end up under a label box can't be clicked: look for a free spot around the anchor
                        Vector2 rel = pos - lastHi;
                        float relLen = rel.magnitude;
                        if (relLen > 0.01f && HitsCard(pos, rj, it.V.id))
                        {
                            Vector2 bd = rel / relLen;
                            bool found = false;
                            for (int ring = 0; ring < 3 && !found; ring++)
                            {
                                float rr = relLen * (1f + 0.35f * ring);
                                for (int a = 1; a <= 12 && !found; a++)
                                {
                                    float ang = ((a + 1) / 2) * 25f * (a % 2 == 1 ? 1f : -1f) * Mathf.Deg2Rad;
                                    Vector2 cd = new Vector2(bd.x * Mathf.Cos(ang) - bd.y * Mathf.Sin(ang), bd.x * Mathf.Sin(ang) + bd.y * Mathf.Cos(ang));
                                    Vector2 cp = lastHi + cd * rr;
                                    if (HitsCard(cp, rj, it.V.id)) continue;
                                    if ((cp - it.BaseCenter).magnitude > cap + 40f) continue;
                                    pushed = cp - it.BaseCenter;
                                    found = true;
                                }
                            }
                            if (found) cap += 40f;
                        }
                        if (pushed.magnitude > cap) pushed = pushed.normalized * cap;
                        target = pushed;
                        t.LockAnchor = pusher;
                    }
                    else if (lockValid) target = t.ShiftTarget;                          // locked in place
                    else t.LockAnchor = Guid.Empty;
                }
                else t.LockAnchor = Guid.Empty;
                t.ShiftTarget = target;
            }

            // 3. move there smoothly and put it on the map node
            float f = 1f - Mathf.Exp(-dt * 12f);
            for (int i = 0; i < n; i++)
            {
                IconItem it = items[i];
                Tracked t = it.T;
                if (it.Root == null) continue;
                Transform rt = it.Root.transform;
                bool ours = t.HasShift && rt.position == t.LastPos;
                Vector3 basePos = ours ? t.LastBase : rt.position;
                Vector2 cur = ours ? t.ShiftPx : Vector2.zero;                  // what is already in this frame's position
                Vector2 from = t.HasShift ? t.ShiftPx : Vector2.zero;           // where the smoothing continues from

                Vector2 next = Vector2.Lerp(from, t.ShiftTarget, f);
                if ((next - t.ShiftTarget).sqrMagnitude < 0.04f) next = t.ShiftTarget;
                if (next.sqrMagnitude < 0.01f && t.ShiftTarget.sqrMagnitude < 0.01f)
                {
                    if (t.HasShift) { rt.position = basePos; t.HasShift = false; }
                    t.ShiftPx = Vector2.zero;
                    continue;
                }

                Vector3 world = PxToWorld(rt, basePos, next);
                rt.position = world;
                t.HasShift = true;
                t.ShiftPx = next;
                t.LastPos = rt.position;
                t.LastBase = basePos;

                Vector2 delta = next - cur;
                it.Center += delta;
                it.Screen = new Rect(it.Screen.x + delta.x, it.Screen.y + delta.y, it.Screen.width, it.Screen.height);
                t.LastScreen = it.Screen;
                items[i] = it;
            }
        }

        private static Vector3 PxToWorld(Transform node, Vector3 basePos, Vector2 px)
        {
            Canvas c = node.GetComponentInParent<Canvas>();
            Canvas root = c != null ? c.rootCanvas : null;
            Camera cam = (root != null && root.renderMode != RenderMode.ScreenSpaceOverlay) ? root.worldCamera : null;
            if (cam == null) return basePos + new Vector3(px.x, px.y, 0f);
            Vector3 sp = cam.WorldToScreenPoint(basePos);
            return cam.ScreenToWorldPoint(new Vector3(sp.x + px.x, sp.y + px.y, sp.z));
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
            public int Kind;      // 0 = text, 1 = fuel bar (Frac), 2 = crew line (has the names button)
            public float Frac;
            public LabelLine(string text, Color col) { Text = text; Col = col; Adv = false; Alpha = 1f; Kind = 0; Frac = 0f; }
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

        private static CelestialBody BodyOf(Vessel v)
        {
            if (v.mainBody != null) return v.mainBody;
            return v.orbit != null ? v.orbit.referenceBody : null;
        }

        private static double AltValue(Vessel v)
        {
            if (!v.loaded && v.orbit != null && v.orbit.referenceBody != null && !v.LandedOrSplashed)
                return v.orbit.getRelativePositionAtUT(Planetarium.GetUniversalTime()).magnitude - v.orbit.referenceBody.Radius;
            return v.altitude;
        }

        private static string StatusText(Vessel v)
        {
            CelestialBody b = BodyOf(v);
            string bn = b != null ? b.bodyName : "";
            switch (v.situation)
            {
                case Vessel.Situations.ORBITING: return "Orbiting " + bn;
                case Vessel.Situations.SUB_ORBITAL: return "Sub-orbital over " + bn;
                case Vessel.Situations.ESCAPING: return "Escaping " + bn;
                case Vessel.Situations.FLYING: return "Flying over " + bn;
                case Vessel.Situations.LANDED: return "Landed on " + bn;
                case Vessel.Situations.SPLASHED: return "Splashed down on " + bn;
                case Vessel.Situations.PRELAUNCH: return "Pre-launch at " + bn;
                default: return v.situation.ToString();
            }
        }

        /// <summary>"Low orbit" / "High orbit" in space, the biome name on the ground or in the air.</summary>
        private static string BiomeText(Vessel v)
        {
            try
            {
                CelestialBody b = BodyOf(v);
                if (b == null) return null;
                Vessel.Situations st = v.situation;
                if (st == Vessel.Situations.ORBITING || st == Vessel.Situations.SUB_ORBITAL || st == Vessel.Situations.ESCAPING)
                {
                    double thr = b.scienceValues != null ? b.scienceValues.spaceAltitudeThreshold : 0.0;
                    bool low = AltValue(v) < thr;
                    if (st == Vessel.Situations.ORBITING) return low ? "Low orbit" : "High orbit";
                    return low ? "Low space" : "High space";
                }
                if (b.BiomeMap == null) return null;
                double lat = v.latitude, lon = v.longitude;
                if (!v.loaded && v.protoVessel != null) { lat = v.protoVessel.latitude; lon = v.protoVessel.longitude; }
                CBAttributeMapSO.MapAttribute att = b.BiomeMap.GetAtt(lat * Math.PI / 180.0, lon * Math.PI / 180.0);
                if (att == null) return null;
                string name = !string.IsNullOrEmpty(att.displayname) ? att.displayname : att.name;
                return string.IsNullOrEmpty(name) ? null : name;
            }
            catch (Exception) { return null; }
        }

        private static string MassText(Vessel v)
        {
            try
            {
                double t = 0.0;
                if (v.loaded && v.parts != null) t = v.GetTotalMass();
                else if (v.protoVessel != null && v.protoVessel.protoPartSnapshots != null)
                {
                    List<ProtoPartSnapshot> pps = v.protoVessel.protoPartSnapshots;
                    for (int i = 0; i < pps.Count; i++)
                    {
                        ProtoPartSnapshot pp = pps[i];
                        if (pp == null) continue;
                        t += pp.mass;
                        if (pp.resources == null) continue;
                        for (int r = 0; r < pp.resources.Count; r++)
                        {
                            PartResourceDefinition def = PartResourceLibrary.Instance.GetDefinition(pp.resources[r].resourceName);
                            if (def != null) t += pp.resources[r].amount * def.density;
                        }
                    }
                }
                if (t <= 0.0) return null;
                if (t < 1.0) return "Mass: " + Num(t * 1000.0, "0") + " kg";
                return "Mass: " + Num(t, "0.00") + " t";
            }
            catch (Exception) { return null; }
        }

        /// <summary>"Level 3 Pilot" for an EVA kerbal; nothing for any other vessel.</summary>
        private static string KerbalLevelText(Vessel v)
        {
            try
            {
                if (!v.isEVA) return null;
                List<ProtoCrewMember> crew = v.GetVesselCrew();
                if (crew == null || crew.Count == 0 || crew[0] == null) return null;
                ProtoCrewMember k = crew[0];
                string trait = k.trait;
                return "Level " + k.experienceLevel + (string.IsNullOrEmpty(trait) ? "" : " " + trait);
            }
            catch (Exception) { return null; }
        }

        private static string DistText(double d)
        {
            if (d < 1000.0) return Num(d, "0") + " m";
            if (d < 1e6) return Num(d / 1000.0, "0.0") + " km";
            if (d < 1e9) return Num(d / 1e6, "0.00") + " Mm";
            return Num(d / 1e9, "0.00") + " Gm";
        }

        /// <summary>Time to the next apoapsis or periapsis, whichever comes first.</summary>
        private static string NextApsisText(Vessel v)
        {
            try
            {
                Orbit o = v.orbit;
                if (o == null || v.LandedOrSplashed || o.eccentricity >= 1.0 || o.period <= 1.0) return null;
                double ut = Planetarium.GetUniversalTime();
                double obt = o.getObtAtUT(ut);                                   // time since periapsis
                double toPe = (o.period - obt) % o.period;
                double toAp = (o.period * 1.5 - obt) % o.period;
                return toAp < toPe ? "Ap in " + Span(Math.Max(toAp, 1.0)) : "Pe in " + Span(Math.Max(toPe, 1.0));
            }
            catch (Exception) { return null; }
        }

        /// <summary>Shape and orientation in words: "Circular, polar", "Elliptical, retrograde", "Geostationary", "Hyperbolic".</summary>
        private static string OrbitTypeText(Vessel v)
        {
            Orbit o = v.orbit;
            if (o == null || v.LandedOrSplashed || v.situation == Vessel.Situations.PRELAUNCH) return null;
            if (o.eccentricity >= 1.0) return "Hyperbolic";
            double inc = o.inclination;
            CelestialBody b = o.referenceBody;
            if (b != null && b.rotationPeriod > 0.0 && Math.Abs(o.period - b.rotationPeriod) < b.rotationPeriod * 0.01 && o.eccentricity < 0.01)
                return inc < 1.0 ? "Geostationary" : "Geosynchronous";
            string shape = o.eccentricity < 0.01 ? "Circular" : "Elliptical";
            string tilt = inc < 2.0 ? "equatorial" : (Math.Abs(inc - 90.0) <= 2.0 ? "polar" : (inc > 92.0 ? "retrograde" : null));
            return tilt != null ? shape + ", " + tilt : shape;
        }

        // ---- docked vessels (from the names the parts remember: a docked vessel's old root part keeps its vessel name) ----

        private readonly Dictionary<Guid, KeyValuePair<float, string>> dockedCache = new Dictionary<Guid, KeyValuePair<float, string>>();

        private static string NamingOf(object partOrProto)
        {
            if (partOrProto == null) return null;
            try
            {
                const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
                System.Type t = partOrProto.GetType();
                object naming = null;
                System.Reflection.FieldInfo f = t.GetField("vesselNaming", F);
                if (f != null) naming = f.GetValue(partOrProto);
                else
                {
                    System.Reflection.PropertyInfo pr = t.GetProperty("vesselNaming", F);
                    if (pr != null) naming = pr.GetValue(partOrProto, null);
                }
                if (naming == null) return null;
                System.Type nt = naming.GetType();
                object name = null;
                System.Reflection.FieldInfo nf = nt.GetField("vesselName", F);
                if (nf != null) name = nf.GetValue(naming);
                else
                {
                    System.Reflection.PropertyInfo np = nt.GetProperty("vesselName", F);
                    if (np != null) name = np.GetValue(naming, null);
                }
                string str = name as string;
                return string.IsNullOrEmpty(str) ? null : str;
            }
            catch (Exception) { return null; }
        }

        private string DockedText(Vessel v)
        {
            float now = Time.unscaledTime;
            KeyValuePair<float, string> c;
            if (dockedCache.TryGetValue(v.id, out c) && now - c.Key < 1.5f) return c.Value;

            string result = null;
            try
            {
                List<string> names = new List<string>();
                if (v.loaded && v.parts != null)
                {
                    for (int i = 0; i < v.parts.Count; i++)
                    {
                        Part p = v.parts[i];
                        if (p == null || p == v.rootPart) continue;
                        string n = NamingOf(p);
                        if (n != null && n != v.vesselName && !names.Contains(n)) names.Add(n);
                    }
                }
                else if (v.protoVessel != null && v.protoVessel.protoPartSnapshots != null)
                {
                    List<ProtoPartSnapshot> pps = v.protoVessel.protoPartSnapshots;
                    for (int i = 0; i < pps.Count; i++)
                    {
                        string n = NamingOf(pps[i]);
                        if (n != null && n != v.vesselName && !names.Contains(n)) names.Add(n);
                    }
                }
                if (names.Count > 0)
                {
                    string list = names[0];
                    if (names.Count > 1) list += ", " + names[1];
                    if (names.Count > 2) list += " +" + (names.Count - 2);
                    result = "Docked: " + names.Count + " (" + list + ")";
                }
            }
            catch (Exception) { result = null; }
            dockedCache[v.id] = new KeyValuePair<float, string>(now, result);
            return result;
        }

        private static string PartsText(Vessel v)
        {
            if (v.loaded && v.parts != null) return "Parts: " + v.parts.Count;
            if (v.protoVessel != null && v.protoVessel.protoPartSnapshots != null) return "Parts: " + v.protoVessel.protoPartSnapshots.Count;
            return null;
        }

        /// <summary>Sunlight strength as a percentage of the light at Kerbin's distance from the sun.</summary>
        private static string SolarText(Vessel v)
        {
            try
            {
                Orbit o = v.orbit;
                CelestialBody sun = Planetarium.fetch != null ? Planetarium.fetch.Sun : null;
                CelestialBody home = FlightGlobals.GetHomeBody();
                if (o == null || sun == null || home == null || home.orbit == null) return null;
                double d = (o.getPositionAtUT(Planetarium.GetUniversalTime()) - sun.position).magnitude;
                if (d < 1.0) return null;
                double pct = home.orbit.semiMajorAxis * home.orbit.semiMajorAxis / (d * d) * 100.0;
                return "Solar: " + Num(pct, pct >= 10.0 ? "0" : (pct >= 1.0 ? "0.0" : "0.00")) + "%";
            }
            catch (Exception) { return null; }
        }

        /// <summary>Thrust, mass-flow and mass of the vessel's current engines (lit ones, otherwise the lowest stage); false if none.</summary>
        private static bool EngineStats(Vessel v, out double thrustKN, out double flow, out double massT, out HashSet<string> props)
        {
            thrustKN = 0.0; flow = 0.0; massT = 0.0; props = new HashSet<string>();
            List<ModuleEngines> eng = new List<ModuleEngines>();
            List<int> stg = new List<int>();
            if (v.loaded && v.parts != null)
            {
                massT = v.GetTotalMass();
                for (int i = 0; i < v.parts.Count; i++)
                {
                    Part p = v.parts[i];
                    if (p == null) continue;
                    List<ModuleEngines> me = p.FindModulesImplementing<ModuleEngines>();
                    for (int j = 0; j < me.Count; j++) { eng.Add(me[j]); stg.Add(p.inverseStage); }
                }
            }
            else if (v.protoVessel != null && v.protoVessel.protoPartSnapshots != null)
            {
                List<ProtoPartSnapshot> pps = v.protoVessel.protoPartSnapshots;
                for (int i = 0; i < pps.Count; i++)
                {
                    ProtoPartSnapshot pp = pps[i];
                    if (pp == null) continue;
                    massT += pp.mass;
                    if (pp.resources != null)
                        for (int r = 0; r < pp.resources.Count; r++)
                        {
                            PartResourceDefinition def = PartResourceLibrary.Instance.GetDefinition(pp.resources[r].resourceName);
                            if (def != null) massT += pp.resources[r].amount * def.density;
                        }
                    if (pp.partInfo == null || pp.partInfo.partPrefab == null) continue;
                    List<ModuleEngines> me = pp.partInfo.partPrefab.FindModulesImplementing<ModuleEngines>();
                    for (int j = 0; j < me.Count; j++) { eng.Add(me[j]); stg.Add(pp.inverseStageIndex); }
                }
            }
            if (eng.Count == 0 || massT <= 0.0) return false;

            bool anyLit = false;
            int minStage = int.MaxValue;
            for (int i = 0; i < eng.Count; i++)
            {
                if (eng[i].maxThrust <= 0f) continue;
                if (v.loaded && eng[i].EngineIgnited) anyLit = true;
                if (stg[i] < minStage) minStage = stg[i];
            }
            for (int i = 0; i < eng.Count; i++)
            {
                ModuleEngines e = eng[i];
                if (e.maxThrust <= 0f) continue;
                if (anyLit ? !e.EngineIgnited : stg[i] != minStage) continue;
                double f = e.maxThrust * e.thrustPercentage * 0.01;
                double isp = e.atmosphereCurve != null ? e.atmosphereCurve.Evaluate(0f) : 0.0;     // vacuum
                if (f <= 0.0 || isp <= 0.0) continue;
                thrustKN += f;
                flow += f / (isp * 9.80665);
                if (e.propellants != null)
                    for (int q = 0; q < e.propellants.Count; q++) props.Add(e.propellants[q].name);
            }
            return thrustKN > 0.0 && flow > 0.0;
        }

        private static string TwrText(Vessel v)
        {
            try
            {
                double thrust, flow, mass;
                HashSet<string> props;
                CelestialBody b = BodyOf(v);
                if (b == null || !EngineStats(v, out thrust, out flow, out mass, out props)) return null;
                double g = b.GeeASL * 9.80665;
                if (g <= 0.0) return null;
                return "TWR: " + Num(thrust / (mass * g), "0.00");
            }
            catch (Exception) { return null; }
        }

        /// <summary>Delta-v: the game's own figure when it exists, otherwise a rough estimate from the current engines and all propellant on board.</summary>
        private static string DvText(Vessel v)
        {
            try
            {
                object calc = ReflectionUtil.GetMember<object>(v, "VesselDeltaV", null);
                if (calc != null)
                {
                    double vac = ReflectionUtil.GetMember<float>(calc, "TotalDeltaVVac", -1f);
                    if (vac < 0.0) vac = ReflectionUtil.GetMember<double>(calc, "TotalDeltaVVac", -1.0);
                    if (vac > 0.5) return "Dv: " + Num(vac, "N0") + " m/s";
                }
                double thrust, flow, mass;
                HashSet<string> props;
                if (!EngineStats(v, out thrust, out flow, out mass, out props)) return null;
                double prop = 0.0;
                if (v.loaded && v.parts != null)
                {
                    for (int i = 0; i < v.parts.Count; i++)
                    {
                        Part p = v.parts[i];
                        if (p == null || p.Resources == null) continue;
                        for (int r = 0; r < p.Resources.Count; r++)
                        {
                            PartResource pr = p.Resources[r];
                            if (props.Contains(pr.resourceName) && pr.info != null) prop += pr.amount * pr.info.density;
                        }
                    }
                }
                else if (v.protoVessel != null && v.protoVessel.protoPartSnapshots != null)
                {
                    List<ProtoPartSnapshot> pps = v.protoVessel.protoPartSnapshots;
                    for (int i = 0; i < pps.Count; i++)
                    {
                        if (pps[i] == null || pps[i].resources == null) continue;
                        for (int r = 0; r < pps[i].resources.Count; r++)
                        {
                            if (!props.Contains(pps[i].resources[r].resourceName)) continue;
                            PartResourceDefinition def = PartResourceLibrary.Instance.GetDefinition(pps[i].resources[r].resourceName);
                            if (def != null) prop += pps[i].resources[r].amount * def.density;
                        }
                    }
                }
                if (prop <= 0.0 || prop >= mass) return null;
                double ve = thrust / flow;
                return "Dv: " + Num(ve * Math.Log(mass / (mass - prop)), "N0") + " m/s";
            }
            catch (Exception) { return null; }
        }

        private static string TargetDistText(Vessel v)
        {
            try
            {
                if (FlightGlobals.fetch == null || v.orbit == null) return null;
                ITargetable t = FlightGlobals.fetch.VesselTarget;
                if (t == null || t.GetVessel() == v) return null;
                Orbit to = t.GetOrbit();
                if (to == null) return null;
                double ut = Planetarium.GetUniversalTime();
                return "To target: " + DistText((v.orbit.getPositionAtUT(ut) - to.getPositionAtUT(ut)).magnitude);
            }
            catch (Exception) { return null; }
        }

        /// <summary>Orbits since launch, counted from the current orbit's period (approximate after manoeuvres).</summary>
        private static string OrbitsDoneText(Vessel v)
        {
            Orbit o = v.orbit;
            if (o == null || v.situation != Vessel.Situations.ORBITING || o.eccentricity >= 1.0 || o.period <= 1.0 || v.launchTime <= 0.0) return null;
            double n = Math.Floor((Planetarium.GetUniversalTime() - v.launchTime) / o.period);
            return n >= 0.0 ? "Orbits: " + Num(n, "0") : null;
        }

        private static void AddSignalLine(Vessel v, List<LabelLine> into)
        {
            try
            {
                object conn = ReflectionUtil.GetMember<object>(v, "connection", null);
                if (conn == null) return;
                double strength = ReflectionUtil.GetMember<double>(conn, "SignalStrength", -1.0);
                if (strength < 0.0) return;
                bool connected = ReflectionUtil.GetMember<bool>(conn, "IsConnected", true);
                if (!connected || strength <= 0.0) { into.Add(new LabelLine("No signal", new Color(1f, 0.4f, 0.4f))); return; }
                Color c = strength > 0.6 ? new Color(0.5f, 1f, 0.6f) : (strength > 0.25 ? new Color(1f, 0.85f, 0.4f) : new Color(1f, 0.55f, 0.4f));
                into.Add(new LabelLine("Signal: " + Num(strength * 100.0, "0") + "%", c));
            }
            catch (Exception) { }
        }

        /// <summary>Bounding size in metres, longest first. Kerbals get none; unloaded vessels only know their longest side.</summary>
        private static string DimensionsText(Vessel v)
        {
            try
            {
                if (v.isEVA) return null;
                Vector3 sz = v.vesselSize;
                if (sz.sqrMagnitude > 0.01f)
                {
                    float[] d = { sz.x, sz.y, sz.z };
                    Array.Sort(d);
                    return "Size: " + Num(d[2], "0.0") + " x " + Num(d[1], "0.0") + " x " + Num(d[0], "0.0") + " m";
                }
                IconEntry e = IconCache.Get(v.id);
                if (e != null && e.Extent > 0.01f) return "Length: " + Num(e.Extent, "0.0") + " m";
                return null;
            }
            catch (Exception) { return null; }
        }

        /// <summary>Stored science: number of data items and their size in Mits (experiments and containers).</summary>
        private static string ScienceText(Vessel v)
        {
            try
            {
                int count = 0;
                double mits = 0.0;
                if (v.loaded && v.parts != null)
                {
                    for (int i = 0; i < v.parts.Count; i++)
                    {
                        Part p = v.parts[i];
                        if (p == null) continue;
                        List<IScienceDataContainer> cs = p.FindModulesImplementing<IScienceDataContainer>();
                        for (int c = 0; c < cs.Count; c++)
                        {
                            ScienceData[] data = cs[c].GetData();
                            if (data == null) continue;
                            for (int d = 0; d < data.Length; d++) { count++; mits += data[d].dataAmount; }
                        }
                    }
                }
                else if (v.protoVessel != null && v.protoVessel.protoPartSnapshots != null)
                {
                    List<ProtoPartSnapshot> pps = v.protoVessel.protoPartSnapshots;
                    for (int i = 0; i < pps.Count; i++)
                    {
                        if (pps[i] == null || pps[i].modules == null) continue;
                        for (int m = 0; m < pps[i].modules.Count; m++)
                        {
                            ConfigNode node = pps[i].modules[m].moduleValues;
                            if (node == null) continue;
                            ConfigNode[] sd = node.GetNodes("ScienceData");
                            for (int k = 0; k < sd.Length; k++)
                            {
                                double amt;
                                count++;
                                if (double.TryParse(sd[k].GetValue("data"), System.Globalization.NumberStyles.Float,
                                                    System.Globalization.CultureInfo.InvariantCulture, out amt)) mits += amt;
                            }
                        }
                    }
                }
                if (count == 0) return null;
                return "Science: " + count;
            }
            catch (Exception) { return null; }
        }

        private static string AgeText(Vessel v)
        {
            double age = Planetarium.GetUniversalTime() - v.launchTime;
            if (v.launchTime <= 0.0 || age <= 0.0) age = v.missionTime;
            return age > 0.0 ? "Age: " + Span(age) : null;
        }

        /// <summary>The Telem+ lines the player switched on, in the player's order.</summary>
        private void BuildLines(Vessel v, List<LabelLine> into, bool wantBase, bool wantAdv, float baseA, float advA)
        {
            bool surfaceDone = false;
            Orbit o = v.orbit;
            bool inSpace = o != null && !v.LandedOrSplashed && v.situation != Vessel.Situations.PRELAUNCH;
            bool closed = o != null && o.eccentricity < 1.0;
            int[] order = Settings.AdvOrder;
            for (int n = 0; n < order.Length; n++)
            {
                int topic = order[n];
                bool isBase = n < Settings.AdvSplit;
                if (isBase ? !wantBase : !wantAdv) continue;
                if (!Settings.AdvTopicOn(topic)) continue;
                int firstNew = into.Count;
                string text;
                switch (topic)
                {
                    case Settings.AdvVel:
                        // landed / splashed / on the pad: situation and coordinates take the place of velocity and altitude
                        if (SurfaceLines(v, into)) surfaceDone = true;
                        else into.Add(new LabelLine(VelText(v), TelColor));
                        break;
                    case Settings.AdvType:
                        into.Add(new LabelLine("Type: " + v.vesselType.ToString(), new Color(0.82f, 0.86f, 0.95f)));
                        break;
                    case Settings.AdvAlt:
                        if (!surfaceDone) into.Add(new LabelLine(AltText(v), TelColor));
                        break;
                    case Settings.AdvAp:
                        if (inSpace && closed) into.Add(new LabelLine("Ap: " + Num(o.ApA, "N0") + " m", new Color(0.45f, 0.78f, 1f)));
                        break;
                    case Settings.AdvPe:
                        if (inSpace) into.Add(new LabelLine("Pe: " + Num(o.PeA, "N0") + " m", new Color(1f, 0.58f, 0.38f)));
                        break;
                    case Settings.AdvInc:
                        if (inSpace) into.Add(new LabelLine("Inc: " + Num(o.inclination, "0.0") + "\u00B0", new Color(0.78f, 0.62f, 1f)));
                        break;
                    case Settings.AdvPeriod:
                        if (inSpace && closed) into.Add(new LabelLine("Period: " + Span(o.period), new Color(0.55f, 1f, 0.62f)));
                        break;
                    case Settings.AdvCrew:
                        int cap, crew;
                        if (v.vesselType == VesselType.EVA) break;               // a kerbal on EVA needs no crew line
                        CrewInfo(v, out crew, out cap);
                        if (cap > 0)
                        {
                            LabelLine cl = new LabelLine("Crew: " + crew + "/" + cap, new Color(0.5f, 0.95f, 0.9f));
                            if (crew > 0) cl.Kind = 2;
                            into.Add(cl);
                        }
                        break;
                    case Settings.AdvFuel:
                        float ff;
                        if (GetFuel(v, out ff))
                        {
                            LabelLine fl = new LabelLine("", Color.white);
                            fl.Kind = 1; fl.Frac = ff;
                            into.Add(fl);
                        }
                        break;
                    case Settings.AdvSoi:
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
                        break;
                    case Settings.AdvManeuver:
                        double node = NextManeuverIn(v);
                        if (node >= 0.0) into.Add(new LabelLine("Maneuver in " + Span(Math.Max(node, 1.0)), new Color(1f, 0.55f, 0.85f)));
                        break;
                    case Settings.AdvStatus:
                        into.Add(new LabelLine(StatusText(v), new Color(0.86f, 0.9f, 0.98f)));
                        break;
                    case Settings.AdvBiome:
                        text = BiomeText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.9f, 0.8f, 0.55f)));
                        break;
                    case Settings.AdvLevel:
                        text = KerbalLevelText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.7f, 0.95f, 0.55f)));
                        break;
                    case Settings.AdvEcc:
                        if (inSpace) into.Add(new LabelLine("Ecc: " + Num(o.eccentricity, "0.0000"), new Color(0.95f, 0.85f, 0.6f)));
                        break;
                    case Settings.AdvNextApPe:
                        text = NextApsisText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.6f, 0.85f, 1f)));
                        break;
                    case Settings.AdvOrbitType:
                        text = OrbitTypeText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.8f, 0.7f, 1f)));
                        break;
                    case Settings.AdvParts:
                        text = PartsText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.85f, 0.85f, 0.85f)));
                        break;
                    case Settings.AdvSolar:
                        text = SolarText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(1f, 0.92f, 0.45f)));
                        break;
                    case Settings.AdvTwr:
                        text = TwrText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(1f, 0.7f, 0.45f)));
                        break;
                    case Settings.AdvDv:
                        text = DvText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.55f, 0.9f, 1f)));
                        break;
                    case Settings.AdvTarget:
                        text = TargetDistText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.45f, 1f, 0.85f)));
                        break;
                    case Settings.AdvOrbits:
                        text = OrbitsDoneText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.7f, 0.9f, 0.6f)));
                        break;
                    case Settings.AdvSignal:
                        AddSignalLine(v, into);
                        break;
                    case Settings.AdvDims:
                        text = DimensionsText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.8f, 0.85f, 0.7f)));
                        break;
                    case Settings.AdvScience:
                        text = ScienceText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.6f, 0.8f, 1f)));
                        break;
                    case Settings.AdvMass:
                        text = MassText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.95f, 0.72f, 0.62f)));
                        break;
                    case Settings.AdvAge:
                        text = AgeText(v);
                        if (text != null) into.Add(new LabelLine(text, new Color(0.78f, 0.78f, 0.92f)));
                        break;
                }
                for (int q = firstNew; q < into.Count; q++)
                {
                    LabelLine ll = into[q];
                    ll.Adv = !isBase;
                    ll.Alpha = isBase ? baseA : advA;
                    into[q] = ll;
                }
            }
        }

        private static Type pauseType;
        private static System.Reflection.PropertyInfo pauseProp;
        private static System.Reflection.FieldInfo pauseField;
        private static bool pauseLooked;

        /// <summary>Is the escape (pause) menu open? Looked up by name, since where the class lives differs between versions.</summary>
        private static bool PauseMenuOpen()
        {
            try
            {
                if (!pauseLooked)
                {
                    pauseLooked = true;
                    pauseType = ReflectionUtil.FindType("KSP.UI.Screens.PauseMenu") ?? ReflectionUtil.FindType("PauseMenu");
                    if (pauseType != null)
                    {
                        const System.Reflection.BindingFlags f = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
                        pauseProp = pauseType.GetProperty("isOpen", f);
                        if (pauseProp == null) pauseField = pauseType.GetField("isOpen", f);
                    }
                }
                if (pauseProp != null) return (bool)pauseProp.GetValue(null, null);
                if (pauseField != null) return (bool)pauseField.GetValue(null);
            }
            catch (Exception) { }
            return false;
        }

        private void OnGUI()
        {
            if (!Settings.Enabled || items.Count == 0 || PauseMenuOpen())
            {
                blockWanted = false;
                if (editId != Guid.Empty) CloseEditor();
                return;                                  // labels are drawn on top of everything, so they step back for the escape menu
            }
            bool labels = Settings.CustomLabels;
            bool notes = labels && Settings.NotesEnabled;
            if (!notes && editId != Guid.Empty) CloseEditor();
            Event ev = Event.current;
            if (ev.type != EventType.Repaint)
            {
                // the pin / note buttons and the note editor need mouse and key events, not just the repaint
                if (labels) { EnsureLabelStyles(); if (editId != Guid.Empty) DrawEditor(ev); else HandleButtonClick(ev); }
                return;
            }

            EnsureLabelStyles();
            noteBtns.Clear();
            pinBtns.Clear();
            crewBtns.Clear();
            chevBtns.Clear();
            chevPer2.Clear();
            blockWanted = false;
            Vector2 mouseGui = new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y);
            Vessel active = FlightGlobals.ActiveVessel;
            float dt = Time.unscaledDeltaTime;
            Color old = GUI.color;
            bool overMenu = IconMenu.MouseOverMenu;
            obstacles.Clear();
            if (labels && Settings.SpreadLabels)
            {
                // the hovered / selected vessels' labels and icons: other labels move out of their way
                for (int i = 0; i < items.Count; i++)
                {
                    IconItem ai = items[i];
                    if (ai.V == null || !(ai.V.id == hoverId || ai.V == active || IsSelectedVessel(ai.V))) continue;
                    Rect ar;
                    if (cardRects.TryGetValue(ai.V.id, out ar)) obstacles.Add(ar);
                    float gr = 1.3f;
                    obstacles.Add(new Rect(ai.Center.x - ai.Screen.width * 0.5f * gr, Screen.height - ai.Center.y - ai.Screen.height * 0.5f * gr,
                                           ai.Screen.width * gr, ai.Screen.height * gr));
                }
            }

            // connector lines first, so every label box and text is drawn on top of them
            for (int i = 0; i < items.Count; i++)
            {
                IconItem it = items[i];
                if (it.V == null || it.T.Declutter < 0.5f) continue;
                if (it.T.ShiftPx.sqrMagnitude > 9f) DrawOrigin(it);
                Rect lc; Vector2 lo; float[] la;
                if (labels && lastCard.TryGetValue(it.V.id, out lc) && labelOff.TryGetValue(it.V.id, out lo) && lo.sqrMagnitude > 100f &&
                    labelAmt.TryGetValue(it.V.id, out la))
                    DrawLeader(it, lc, Mathf.Max(la[0], Mathf.Max(la[1], la[2])));
            }

            for (int i = 0; i < items.Count; i++)
            {
                IconItem it = items[i];
                if (it.V == null || it.T.Declutter < 0.5f) continue;

                bool hover = !overMenu && it.V.id == hoverId;
                if (labels && !overMenu)
                {
                    Rect cr;   // the label card (with its buttons) keeps the hover, so the buttons can be reached
                    if (cardRects.TryGetValue(it.V.id, out cr) && cr.Contains(mouseGui)) hover = true;
                }
                if (notes && editId == it.V.id) hover = true;
                if (!hover && crewOpen.Count > 0) crewOpen.Remove(it.V.id);     // the crew card must be opened again after leaving the hover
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
                bool pin = Settings.PinnedEnabled && VesselMarks.IsPinned(it.V.id);
                float[] A;
                if (!labelAmt.TryGetValue(it.V.id, out A)) { A = new float[5]; labelAmt[it.V.id] = A; }
                float step = dt / 0.14f;
                bool isCur = it.V == FlightGlobals.ActiveVessel || (HighLogic.LoadedScene == GameScenes.TRACKSTATION && IsSelectedVessel(it.V));
                bool isTgt = false;
                try { isTgt = FlightGlobals.fetch != null && FlightGlobals.fetch.VesselTarget != null && ReferenceEquals(FlightGlobals.fetch.VesselTarget as Vessel, it.V); } catch (Exception) { }
                bool nameOn = ModeOn(Settings.ResolveMode(pin, isCur, isTgt, vt, Settings.LabelName), hover, isActive);
                A[0] = Mathf.MoveTowards(A[0], nameOn ? 1f : 0f, step);
                int advMode = Settings.ResolveMode(pin, isCur, isTgt, vt, Settings.LabelAdv);
                int nameMode = Settings.ResolveMode(pin, isCur, isTgt, vt, Settings.LabelName);
                // The dropdown chevron: only where Telemetry+ is off, and not on labels that are always shown (unless pinned).
                bool chevMode = Settings.DropdownButton && advMode == 0;
                int telMode = Settings.ResolveMode(pin, isCur, isTgt, vt, Settings.LabelTel);
                // labels that are always on screen (and pinned ones) open one vessel at a time; hover labels share one state
                bool alwaysShown = nameMode == 2 || telMode == 2;
                bool chevPer = pin;
                bool chevState = chevPer ? VesselMarks.IsExpanded(it.V.id) : Settings.DropdownOpen;
                // for labels that are always shown, the drawer is only open while that vessel is hovered (its state is remembered)
                bool dropped = chevMode && chevState && (!alwaysShown || pin || hover);
                bool advWant = ModeOn(advMode, hover, isActive);
                // an opened dropdown keeps the base telemetry showing as well (while the label itself is shown)
                bool telWant = ModeOn(telMode, hover, isActive) || (dropped && nameOn && telMode != 0);
                A[1] = Mathf.MoveTowards(A[1], telWant ? 1f : 0f, step);
                A[2] = Mathf.MoveTowards(A[2], advWant ? 1f : 0f, step);
                // Drawer reveal: animates only when the chevron is clicked while the label is shown; a label that
                // appears with the drawer already open (or closed) starts in that state.
                float dropT = dropped ? 1f : 0f;
                bool hoverStart = hover && A[3] < 0.5f;       // coming back onto a vessel: its drawer is simply there, no opening animation
                A[3] = hover ? 1f : 0f;
                A[4] = (A[0] < 0.5f || hoverStart) ? dropT : Mathf.MoveTowards(A[4], dropT, dt / 0.16f);

                bool showName = A[0] > 0.01f, showTel = A[1] > 0.01f;
                bool showAdv = chevMode ? (A[4] > 0.01f && showName) : A[2] > 0.01f;
                float advA = chevMode ? A[4] * A[0] : A[2];
                float advReveal = chevMode ? A[4] : 1f;
                lineBuf.Clear();
                if (showTel || showAdv) BuildLines(it.V, lineBuf, showTel, showAdv, A[1], advA);
                DrawNote(it, hover, dt);
                if (!showName && lineBuf.Count == 0) { cardRects.Remove(it.V.id); crewBtns.Remove(it.V.id); lastCard.Remove(it.V.id); labelOff.Remove(it.V.id); continue; }

                float lead = Mathf.Max(Mathf.Max(A[0], A[1]), advA);
                float ease = lead * lead * (3f - 2f * lead);
                cardNoteBtn = notes && showName;
                cardPinBtn = Settings.PinnedEnabled && showName;
                cardPinned = pin;
                cardHasNote = VesselMarks.GetNote(it.V.id).Length > 0;
                float bAmt;
                btnAmt.TryGetValue(it.V.id, out bAmt);
                bAmt = Mathf.MoveTowards(bAmt, hover ? 1f : 0f, dt / 0.14f);
                btnAmt[it.V.id] = bAmt;
                cardBtnAmt = bAmt;
                cardBtnOut = Rect.zero;
                cardPinOut = Rect.zero;
                cardCrewOut = Rect.zero;
                cardChevOut = Rect.zero;
                cardNameOut = Rect.zero;
                cardChevBtn = chevMode && showName;      // Telemetry+ is off for this label: offer the dropdown
                cardChevOpen = chevMode && chevState;
                cardCrewOpen = crewOpen.Contains(it.V.id);
                cardCrewY = 0f;
                // labels that would cover a more important vessel's label step aside (flown vessel first, then its target)
                Vector2 curOff;
                labelOff.TryGetValue(it.V.id, out curOff);
                Vector2 wantOff = Vector2.zero;
                Rect lastR;
                bool anchorHere = it.V.id == hoverId || it.V == active || IsSelectedVessel(it.V);
                if (!anchorHere && obstacles.Count > 0 && lastCard.TryGetValue(it.V.id, out lastR))
                    wantOff = FindLabelOffset(new Rect(lastR.x - curOff.x, lastR.y - curOff.y, lastR.width, lastR.height));
                curOff = Vector2.Lerp(curOff, wantOff, 1f - Mathf.Exp(-dt * 14f));
                if ((curOff - wantOff).sqrMagnitude < 0.16f) curOff = wantOff;
                labelOff[it.V.id] = curOff;

                DrawCard(it.V.vesselName, showName, A[0], lineBuf, advReveal, TypeColor(vt), it.Center.x + curOff.x,
                         Screen.height - (it.Center.y - it.RestHalfH * 0.88f) + 2f + (1f - ease) * 6f + curOff.y, ease);
                lastCard[it.V.id] = cardRectOut;
                Rect full = cardRectOut;
                float cAmt;
                crewAmt.TryGetValue(it.V.id, out cAmt);
                cAmt = Mathf.MoveTowards(cAmt, (cardCrewOpen && cardCrewY > 0f) ? 1f : 0f, dt / 0.18f);
                crewAmt[it.V.id] = cAmt;
                if (cAmt > 0.01f && cardCrewY > 0f) full = DrawCrewCard(it.V, cardRectOut, cAmt, mouseGui, ref blockRect, ref blockWanted, overMenu);
                cardRects[it.V.id] = new Rect(full.x - 3f, full.y - 3f, full.width + 6f, full.height + 6f);
                if (cardCrewOut.width > 0f && bAmt > 0.5f)
                {
                    crewBtns[it.V.id] = cardCrewOut;
                    if (!overMenu && cardCrewOut.Contains(mouseGui)) { blockRect = cardCrewOut; blockWanted = true; }
                }
                else crewBtns.Remove(it.V.id);
                if (cardBtnOut.width > 0f && bAmt > 0.5f)
                {
                    noteBtns[it.V.id] = cardBtnOut;
                    if (!overMenu && cardBtnOut.Contains(mouseGui)) { blockRect = cardBtnOut; blockWanted = true; }
                }
                if (cardChevOut.width > 0f && (bAmt > 0.5f || pin))
                {
                    // the chevron and the vessel name next to it both work as the button
                    Rect cr2 = Rect.MinMaxRect(Mathf.Min(cardNameOut.x, cardChevOut.x), Mathf.Min(cardNameOut.y, cardChevOut.y),
                                               Mathf.Max(cardNameOut.xMax, cardChevOut.xMax), Mathf.Max(cardNameOut.yMax, cardChevOut.yMax));
                    chevBtns[it.V.id] = cr2;
                    if (chevPer) chevPer2.Add(it.V.id);
                    if (!overMenu && cr2.Contains(mouseGui)) { blockRect = cr2; blockWanted = true; }
                }
                if (cardPinOut.width > 0f && (bAmt > 0.5f || pin))
                {
                    pinBtns[it.V.id] = cardPinOut;
                    if (!overMenu && cardPinOut.Contains(mouseGui)) { blockRect = cardPinOut; blockWanted = true; }
                }
            }
            if (notes && editId != Guid.Empty) DrawEditor(ev);
            GUI.color = old;
        }

        // ---- pin / note buttons, note editor and note card ----

        private readonly Dictionary<Guid, Rect> cardRects = new Dictionary<Guid, Rect>();
        private readonly Dictionary<Guid, Rect> lastCard = new Dictionary<Guid, Rect>();
        private readonly Dictionary<Guid, Vector2> labelOff = new Dictionary<Guid, Vector2>();
        private readonly List<Rect> obstacles = new List<Rect>();
        private readonly List<Vector2> offCands = new List<Vector2>();

        /// <summary>How far (px, any direction) a label whose unshifted rect is at0 must move to clear the obstacles.</summary>
        private Vector2 FindLabelOffset(Rect at0)
        {
            bool hit = false;
            for (int i = 0; i < obstacles.Count && !hit; i++) hit = at0.Overlaps(obstacles[i]);
            if (!hit) return Vector2.zero;

            offCands.Clear();
            for (int i = 0; i < obstacles.Count; i++)
            {
                Rect o = obstacles[i];
                offCands.Add(new Vector2(o.xMax + 4f - at0.x, 0f));
                offCands.Add(new Vector2(o.x - 4f - at0.xMax, 0f));
                offCands.Add(new Vector2(0f, o.yMax + 4f - at0.y));
                offCands.Add(new Vector2(0f, o.y - 4f - at0.yMax));
            }
            offCands.Sort(delegate (Vector2 a, Vector2 b) { return a.sqrMagnitude.CompareTo(b.sqrMagnitude); });
            for (int c = 0; c < offCands.Count; c++)
            {
                Vector2 off = offCands[c];
                if (off.magnitude > 320f) break;
                Rect r = new Rect(at0.x + off.x, at0.y + off.y, at0.width, at0.height);
                if (r.x < 0f || r.y < 0f || r.xMax > Screen.width || r.yMax > Screen.height) continue;
                bool clash = false;
                for (int i = 0; i < obstacles.Count && !clash; i++) clash = r.Overlaps(obstacles[i]);
                if (!clash) return off;
            }
            return Vector2.zero;
        }

        private static void DrawLine(Vector2 a, Vector2 b, float width, Color c)
        {
            Vector2 d = b - a;
            float len = d.magnitude;
            if (len < 1f) return;
            Matrix4x4 m = GUI.matrix;
            GUI.color = c;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg, a);
            GUI.DrawTexture(new Rect(a.x, a.y - width * 0.5f, len, width), Texture2D.whiteTexture);
            GUI.matrix = m;
        }

        private static readonly Color LinkColor = new Color(0.82f, 0.85f, 0.9f);

        /// <summary>A solid, neutral line with a soft dark edge and a round-ish dot at each end.</summary>
        private static void DrawLink(Vector2 from, Vector2 to, float alpha)
        {
            Vector2 d = to - from;
            if (d.magnitude < 4f) return;
            DrawLine(from, to, 4f, new Color(0f, 0f, 0f, 0.5f * alpha));
            DrawLine(from, to, 2f, new Color(0.93f, 0.95f, 0.98f, 0.95f * alpha));
            Vector2[] ends = { from, to };
            for (int i = 0; i < 2; i++)
            {
                GUI.color = new Color(0f, 0f, 0f, 0.55f * alpha);
                GUI.DrawTexture(new Rect(ends[i].x - 4f, ends[i].y - 4f, 8f, 8f), Texture2D.whiteTexture);
                GUI.color = new Color(0.93f, 0.95f, 0.98f, 1f * alpha);
                GUI.DrawTexture(new Rect(ends[i].x - 3f, ends[i].y - 3f, 6f, 6f), Texture2D.whiteTexture);
            }
            GUI.color = Color.white;
        }

        /// <summary>A line from a moved label back to its icon.</summary>
        private static void DrawLeader(IconItem it, Rect card, float alpha)
        {
            Vector2 c = new Vector2(it.Center.x, Screen.height - it.Center.y);
            Vector2 to = new Vector2(Mathf.Clamp(c.x, card.x + 4f, card.xMax - 4f), Mathf.Clamp(c.y, card.y + 1f, card.yMax - 1f));
            Vector2 d = to - c;
            float len = d.magnitude;
            if (len < 6f) return;
            Vector2 from = c + d / len * Mathf.Min(len * 0.5f, Mathf.Max(4f, it.RestHalfH * 0.8f));     // starts at the icon's edge
            DrawLink(from, to, alpha);
        }

        /// <summary>Marks where an icon that was moved aside really is.</summary>
        private static void DrawOrigin(IconItem it)
        {
            Vector2 o = new Vector2(it.BaseCenter.x, Screen.height - it.BaseCenter.y);
            Vector2 c = new Vector2(it.Center.x, Screen.height - it.Center.y);
            Vector2 d = c - o;
            float len = d.magnitude;
            if (len < 4f) return;
            Vector2 edge = c - d / len * Mathf.Min(len * 0.5f, Mathf.Max(4f, it.RestHalfH * 0.9f));
            float a = Mathf.Clamp01(it.T.ShiftPx.magnitude / 12f);
            DrawLink(o, edge, a);
        }
        private readonly Dictionary<Guid, Rect> noteBtns = new Dictionary<Guid, Rect>();
        private readonly Dictionary<Guid, Rect> pinBtns = new Dictionary<Guid, Rect>();
        private readonly Dictionary<Guid, Rect> crewBtns = new Dictionary<Guid, Rect>();
        private readonly HashSet<Guid> crewOpen = new HashSet<Guid>();
        private readonly Dictionary<Guid, Rect> chevBtns = new Dictionary<Guid, Rect>();
        private bool cardChevBtn, cardChevOpen;
        private Rect cardNameOut;
        private readonly HashSet<Guid> chevPer2 = new HashSet<Guid>();      // chevron buttons that act on their own vessel only
        private Rect cardChevOut;
        private readonly Dictionary<Guid, float> crewAmt = new Dictionary<Guid, float>();
        private bool cardCrewOpen;
        private float cardCrewY;
        private Rect cardCrewOut;
        private readonly Dictionary<Guid, float> btnAmt = new Dictionary<Guid, float>();
        private readonly Dictionary<Guid, float> noteAmt = new Dictionary<Guid, float>();
        private float cardBtnAmt;
        private bool cardNoteBtn, cardHasNote, cardPinBtn, cardPinned;
        private Rect cardBtnOut, cardPinOut, cardRectOut;
        private GUIStyle noteStyle;

        private Guid editId;
        private string editText = "";
        private bool editFocusPending;
        private Rect editRect;
        private GUIStyle editStyle;
        private bool editKeyLock;

        // an invisible UI image under a button / the editor so the click does not also reach the map icons
        private bool blockWanted;
        private Rect blockRect;
        private GameObject blockGo;
        private RectTransform blockRt;

        private void ApplyBlocker()
        {
            bool want = blockWanted && Settings.Enabled && Settings.CustomLabels;
            if (!want) { if (blockGo != null && blockGo.activeSelf) blockGo.SetActive(false); return; }
            if (blockGo == null)
            {
                blockGo = new GameObject("RSI_NoteBlocker", typeof(RectTransform));
                Canvas c = blockGo.AddComponent<Canvas>();
                c.renderMode = RenderMode.ScreenSpaceOverlay;
                c.sortingOrder = 32766;
                blockGo.AddComponent<GraphicRaycaster>();
                GameObject img = new GameObject("Block", typeof(RectTransform));
                img.transform.SetParent(blockGo.transform, false);
                Image im = img.AddComponent<Image>();
                im.color = new Color(0f, 0f, 0f, 0f);
                im.raycastTarget = true;
                blockRt = (RectTransform)img.transform;
                blockRt.anchorMin = blockRt.anchorMax = Vector2.zero;
                blockRt.pivot = Vector2.zero;
            }
            if (!blockGo.activeSelf) blockGo.SetActive(true);
            blockRt.anchoredPosition = new Vector2(blockRect.x, Screen.height - blockRect.yMax);
            blockRt.sizeDelta = new Vector2(blockRect.width, blockRect.height);
        }

        /// <summary>Note button: a small page with a folded corner and text lines (amber when a note exists).</summary>
        private void DrawNoteButton(Rect r, float alpha)
        {
            r.x = Mathf.Round(r.x); r.y = Mathf.Round(r.y);
            cardBtnOut = r;
            bool over = r.Contains(Event.current.mousePosition);
            NoteGlyph(r, new Vector2(1f, 1f), alpha, true, over);      // shadow, keeps it readable on any background
            NoteGlyph(r, Vector2.zero, alpha, false, over);
        }

        private void NoteGlyph(Rect r, Vector2 o, float alpha, bool shadow, bool over)
        {
            Color page = shadow ? new Color(0f, 0f, 0f, 0.65f * alpha)
                       : (over ? new Color(1f, 0.93f, 0.55f, alpha)
                       : (cardHasNote ? new Color(1f, 0.78f, 0.25f, alpha) : new Color(0.84f, 0.88f, 0.96f, 0.95f * alpha)));
            float s = r.width;
            float px = r.x + s * 0.2f + o.x, py = r.y + s * 0.08f + o.y, pw = s * 0.6f, ph = s * 0.84f, fold = s * 0.22f;
            GUI.color = page;
            GUI.DrawTexture(new Rect(px, py, pw - fold, ph), Texture2D.whiteTexture);                          // page body
            GUI.DrawTexture(new Rect(px + pw - fold, py + fold, fold, ph - fold), Texture2D.whiteTexture);    // right part below the fold
            if (!shadow)
            {
                GUI.color = new Color(page.r * 0.6f, page.g * 0.6f, page.b * 0.6f, alpha);
                GUI.DrawTexture(new Rect(px + pw - fold, py, fold, fold), Texture2D.whiteTexture);            // folded-over corner
            }
            PlusGlyph(r, o, shadow ? page : new Color(1f, 1f, 1f, alpha), shadow);
        }

        /// <summary>A small + in the lower right corner of a button glyph ("opens something").</summary>
        private static void PlusGlyph(Rect r, Vector2 o, Color c, bool shadow)
        {
            float s = r.width, len = Mathf.Max(3f, s * 0.5f), th = Mathf.Max(1f, Mathf.Round(s * 0.14f));
            float cx = Mathf.Round(r.x + s * 0.8f + o.x), cy = Mathf.Round(r.y + s * 0.8f + o.y);
            if (!shadow)
            {
                // dark backing so the plus reads on top of the glyph
                GUI.color = new Color(0f, 0f, 0f, 0.8f * c.a);
                GUI.DrawTexture(new Rect(cx - len * 0.5f - 1f, cy - th * 0.5f - 1f, len + 2f, th + 2f), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(cx - th * 0.5f - 1f, cy - len * 0.5f - 1f, th + 2f, len + 2f), Texture2D.whiteTexture);
            }
            GUI.color = c;
            GUI.DrawTexture(new Rect(cx - len * 0.5f, cy - th * 0.5f, len, th), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(cx - th * 0.5f, cy - len * 0.5f, th, len), Texture2D.whiteTexture);
        }

        /// <summary>Pin button: a thumbtack, amber when the vessel is pinned.</summary>
        private void DrawPinButton(Rect r, float alpha)
        {
            r.x = Mathf.Round(r.x); r.y = Mathf.Round(r.y);
            cardPinOut = r;
            bool over = r.Contains(Event.current.mousePosition);
            PinGlyph(r, new Vector2(1f, 1f), alpha, true, over);
            PinGlyph(r, Vector2.zero, alpha, false, over);
        }

        private void PinGlyph(Rect r, Vector2 o, float alpha, bool shadow, bool over)
        {
            Color c = shadow ? new Color(0f, 0f, 0f, 0.65f * alpha)
                    : (over ? new Color(1f, 0.93f, 0.55f, alpha)
                    : (cardPinned ? new Color(1f, 0.78f, 0.18f, alpha) : new Color(0.84f, 0.88f, 0.96f, 0.95f * alpha)));
            float s = r.width;
            Vector2 mid = new Vector2(r.center.x + o.x, r.center.y + o.y);
            Matrix4x4 m = GUI.matrix;
            GUIUtility.RotateAroundPivot(35f, mid);
            GUI.color = c;
            GUI.DrawTexture(new Rect(mid.x - s * 0.24f, mid.y - s * 0.38f, s * 0.48f, s * 0.15f), Texture2D.whiteTexture);   // head
            GUI.DrawTexture(new Rect(mid.x - s * 0.13f, mid.y - s * 0.24f, s * 0.26f, s * 0.24f), Texture2D.whiteTexture);   // body
            GUI.DrawTexture(new Rect(mid.x - s * 0.22f, mid.y - s * 0.02f, s * 0.44f, s * 0.08f), Texture2D.whiteTexture);   // base plate
            GUI.DrawTexture(new Rect(mid.x - Mathf.Max(0.5f, s * 0.035f), mid.y + s * 0.06f, Mathf.Max(1f, s * 0.07f), s * 0.34f), Texture2D.whiteTexture);   // needle
            GUI.matrix = m;
        }

        private void HandleButtonClick(Event ev)
        {
            if (ev.type != EventType.MouseDown || ev.button != 0 || IconMenu.MouseOverMenu) return;
            foreach (KeyValuePair<Guid, Rect> kv in pinBtns)
            {
                if (!kv.Value.Contains(ev.mousePosition)) continue;
                bool nowPinned = !VesselMarks.IsPinned(kv.Key);
                VesselMarks.SetPinned(kv.Key, nowPinned);
                if (nowPinned) VesselMarks.SetExpanded(kv.Key, Settings.DropdownOpen);     // a pinned vessel starts with the shared state, then keeps its own
                ev.Use();
                return;
            }
            foreach (KeyValuePair<Guid, Rect> kv in chevBtns)
            {
                if (!kv.Value.Contains(ev.mousePosition)) continue;
                if (chevPer2.Contains(kv.Key)) VesselMarks.SetExpanded(kv.Key, !VesselMarks.IsExpanded(kv.Key));
                else { Settings.DropdownOpen = !Settings.DropdownOpen; Settings.SaveUser(); }
                ev.Use();
                return;
            }
            foreach (KeyValuePair<Guid, Rect> kv in crewBtns)
            {
                if (!kv.Value.Contains(ev.mousePosition)) continue;
                if (!crewOpen.Remove(kv.Key)) crewOpen.Add(kv.Key);
                ev.Use();
                return;
            }
            foreach (KeyValuePair<Guid, Rect> kv in noteBtns)
            {
                if (!kv.Value.Contains(ev.mousePosition)) continue;
                editId = kv.Key;
                editText = VesselMarks.GetNote(kv.Key);
                editFocusPending = true;
                if (!editKeyLock) { editKeyLock = true; InputLockManager.SetControlLock(ControlTypes.KEYBOARDINPUT, "RealShipIcons_NoteEdit"); }
                ev.Use();
                return;
            }
        }

        private void CloseEditor()
        {
            editId = Guid.Empty;
            if (editKeyLock) { editKeyLock = false; InputLockManager.RemoveControlLock("RealShipIcons_NoteEdit"); }
            GUIUtility.keyboardControl = 0;
            blockWanted = false;
        }

        private void CommitEditor()
        {
            if (editId != Guid.Empty) VesselMarks.SetNote(editId, editText);
            CloseEditor();
        }

        /// <summary>One-line note editor above the vessel's icon: Enter or clicking away saves, Esc cancels.</summary>
        private void DrawEditor(Event ev)
        {
            int idx = -1;
            for (int i = 0; i < items.Count; i++) if (items[i].V != null && items[i].V.id == editId) { idx = i; break; }
            if (idx < 0) { CloseEditor(); return; }
            IconItem it = items[idx];

            float k = Mathf.Clamp(Settings.LabelScale, 0.8f, 2f);
            float w = 270f * k, h = 28f * k;
            float iconTop = Screen.height - (it.Center.y + it.RestHalfH);
            editRect = new Rect(Mathf.Clamp(it.Center.x - w * 0.5f, 4f, Screen.width - w - 4f), Mathf.Max(4f, iconTop - 8f * k - h), w, h);
            blockRect = editRect; blockWanted = true;

            if (ev.type == EventType.KeyDown)
            {
                if (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter) { ev.Use(); CommitEditor(); return; }
                if (ev.keyCode == KeyCode.Escape) { ev.Use(); CloseEditor(); return; }
            }
            if (ev.type == EventType.MouseDown && !editRect.Contains(ev.mousePosition)) { CommitEditor(); return; }

            if (editStyle == null) editStyle = new GUIStyle(GUI.skin.textField);
            editStyle.fontSize = Mathf.Max(10, Mathf.RoundToInt(13f * k));

            if (ev.type == EventType.Repaint)
            {
                GUI.color = new Color(1f, 0.93f, 0.7f, 1f);
                GUI.Box(editRect, GUIContent.none, cardStyle);
                GUI.color = Color.white;
            }
            float bw = 46f * k;
            Rect field = new Rect(editRect.x + 5f, editRect.y + 4f, editRect.width - bw - 14f, editRect.height - 8f);
            GUI.color = Color.white;
            GUI.SetNextControlName("RSI_NoteEdit");
            editText = GUI.TextField(field, editText, VesselMarks.MaxNoteLength, editStyle);
            if (editFocusPending) { GUI.FocusControl("RSI_NoteEdit"); if (ev.type == EventType.Repaint) editFocusPending = false; }
            if (GUI.Button(new Rect(field.xMax + 4f, field.y, bw, field.height), "Save")) CommitEditor();
        }

        /// <summary>The vessel's note: its own small card above the icon, joined to it by a short stem.</summary>
        private void DrawNote(IconItem it, bool hover, float dt)
        {
            string note = (Settings.NotesEnabled && editId != it.V.id) ? VesselMarks.GetNote(it.V.id) : "";
            float amt;
            noteAmt.TryGetValue(it.V.id, out amt);
            amt = Mathf.MoveTowards(amt, (note.Length > 0 && (Settings.NotesMode == 2 || hover || (Settings.PinnedEnabled && VesselMarks.IsPinned(it.V.id)))) ? 1f : 0f, dt / 0.14f);
            noteAmt[it.V.id] = amt;
            if (amt < 0.01f || note.Length == 0) return;
            if (noteStyle == null)
            {
                noteStyle = new GUIStyle(lineStyle);
                noteStyle.wordWrap = true;
                noteStyle.alignment = TextAnchor.UpperLeft;
                noteStyle.clipping = TextClipping.Clip;
                noteStyle.fontStyle = FontStyle.Italic;
            }
            float k = Mathf.Clamp(Settings.LabelScale, 0.1f, 2.5f);
            int font = Mathf.Max(4, Mathf.RoundToInt(13f * k));
            noteStyle.fontSize = font;
            float maxW = 190f * k, pad = 6f * k;
            GUIContent gc = new GUIContent(note);
            float textW = Mathf.Min(maxW, noteStyle.CalcSize(gc).x + 2f);
            float textH = Mathf.Min(noteStyle.CalcHeight(gc, textW), font * 1.25f * 4f);   // at most 4 lines
            float w = textW + pad * 2f, h = textH + pad * 1.4f;
            float ease = amt * amt * (3f - 2f * amt);
            float stem = 7f * k;
            float iconTop = Screen.height - (it.Center.y + it.RestHalfH);
            Rect card = new Rect(Mathf.Round(it.Center.x - w * 0.5f), Mathf.Round(iconTop - stem - h - (1f - ease) * 5f), Mathf.Ceil(w), Mathf.Ceil(h));
            Color amber = new Color(1f, 0.78f, 0.25f, ease);

            GUI.color = new Color(1f, 0.93f, 0.7f, ease);
            GUI.Box(card, GUIContent.none, cardStyle);
            GUI.color = new Color(0f, 0f, 0f, 0.6f * ease);
            GUI.DrawTexture(Snap(it.Center.x - 1.5f, card.yMax - 1f, 3f, stem + 1f), Texture2D.whiteTexture);   // stem edge
            GUI.color = amber;
            GUI.DrawTexture(Snap(it.Center.x - 0.5f, card.yMax - 1f, 1f, stem + 1f), Texture2D.whiteTexture);
            ShadowLabel(new Rect(card.x + pad, card.y + pad * 0.7f, textW, textH), note, noteStyle, new Color(1f, 0.96f, 0.82f), ease);
        }

        private static Rect Snap(float x, float y, float w, float h)
        {
            return new Rect(Mathf.Round(x), Mathf.Round(y), Mathf.Max(1f, Mathf.Round(w)), Mathf.Max(1f, Mathf.Round(h)));
        }

        private static void ShadowLabel(Rect r, string text, GUIStyle style, Color col, float alpha)
        {
            r.x = Mathf.Round(r.x); r.y = Mathf.Round(r.y);     // text snaps to whole pixels; keep it in step with the shapes drawn beside it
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
        private void DrawCard(string vesselName, bool showName, float nameA,
                              List<LabelLine> lines, float advReveal, Color accent, float centerX, float top, float boxA)
        {
            // the icon moves a fraction of a pixel every frame; text and logos snap to whole pixels, so anchor on whole pixels too
            centerX = Mathf.Round(centerX);
            top = Mathf.Round(top);
            float k = Mathf.Clamp(Settings.LabelScale, 0.1f, 2.5f);
            float padX = 10f * k, padY = 2f * k, barW = 52f * k, barH = 6f * k, gap = 6f * k;
            float nameGap = 3f * k, groupGap = 4f * k, fuelGap = 2f * k;
            int nameFont = Mathf.Max(3, Mathf.RoundToInt(15f * k));
            int lineFont = Mathf.Max(3, Mathf.RoundToInt(14f * k));
            int advFont = Mathf.Max(3, Mathf.RoundToInt(12.5f * k));
            int fuelFont = Mathf.Max(3, Mathf.RoundToInt(13f * k));
            nameStyle.fontSize = nameFont;
            fuelStyle.fontSize = fuelFont;

            float ba = cardBtnAmt * cardBtnAmt * (3f - 2f * cardBtnAmt);
            float crewS = advFont * 1.0f;                                  // size of the crew-names button
            int mainCount = 0, advCount = 0;
            float linesW = 0f, linesH = 0f, advSum = 0f;
            float fuelRowH = Mathf.Max(fuelFont * 1.05f, barH);
            for (int i = 0; i < lines.Count; i++)
            {
                LabelLine ln = lines[i];
                if (ln.Kind == 1)
                {
                    fuelStyle.fontSize = fuelFont;
                    linesW = Mathf.Max(linesW, barW + gap + fuelStyle.CalcSize(new GUIContent(Mathf.RoundToInt(ln.Frac * 100f) + "%")).x);
                    if (ln.Adv) advSum += fuelRowH; else linesH += fuelRowH;
                }
                else
                {
                    lineStyle.fontSize = ln.Adv ? advFont : lineFont;
                    float tw = lineStyle.CalcSize(new GUIContent(ln.Text)).x;
                    if (ln.Kind == 2) tw += ba * (4f * k + crewS);
                    linesW = Mathf.Max(linesW, tw);
                    if (ln.Adv) advSum += advH0(advFont); else linesH += lineFont * 1.0f;
                }
                if (ln.Adv) advCount++; else mainCount++;
            }

            // Row heights follow the font size directly; the style's own height adds a lot of empty space.
            float lineH = lineFont * 1.0f, advH = advFont * 1.0f;
            float nameW = showName ? nameStyle.CalcSize(new GUIContent(vesselName)).x + 2f : 0f;
            // pin and note buttons sit left of the name, side by side (pin furthest left)
            bool stacked = false;
            float btnS = (cardNoteBtn && showName) ? nameFont * (stacked ? 0.62f : 1.1f) : 0f;
            float pinS = (cardPinBtn && showName) ? nameFont * (stacked ? 0.62f : 1.1f) : 0f;
            float chevS = (cardChevBtn && showName) ? nameFont * 1.1f : 0f;
            float nameH0 = nameFont * 1.05f;
            float nameH = !showName ? 0f : (stacked ? Mathf.Lerp(nameH0, Mathf.Max(nameH0, 2f * btnS + 1f), ba) : nameH0);
            float pba = cardPinned ? 1f : ba;                       // the pin stays visible while the vessel is pinned
            // The name stays centred where it is; the pin goes to its left, the note and chevron buttons to its right,
            // and the card widens symmetrically to make room for whatever is showing.
            // The card grows only on the side that needs it (the name and the text lines stay centred on the icon).
            float leftX = pba * (pinS > 0f ? 4f * k + pinS : 0f) + ba * (btnS > 0f ? 4f * k + btnS : 0f);
            float rightX = pba * (chevS > 0f ? 4f * k + chevS : 0f);
            float stripeLeft = leftX;                    // what really sits left of the name (pin / note), for the accent line
            if (leftX < 0.01f) leftX = rightX;           // only the chevron: keep the box symmetric

            bool group1 = showName || mainCount > 0;
            float rv = advReveal * advReveal * (3f - 2f * advReveal);       // Telemetry+ part opens like a drawer
            float advBlock = advCount > 0 ? advSum + (group1 ? groupGap : 0f) : 0f;
            float h = padY * 2f + nameH + linesH + advBlock * rv;
            if (showName && mainCount > 0) h += nameGap;
            else if (showName && advCount > 0) h += nameGap * rv;
            float leftHalf = Mathf.Max(nameW * 0.5f + leftX, linesW * 0.5f) + padX;
            float rightHalf = Mathf.Max(nameW * 0.5f + rightX, linesW * 0.5f) + padX;
            Rect card = new Rect(Mathf.Round(centerX - leftHalf), Mathf.Round(top), Mathf.Ceil(leftHalf + rightHalf), Mathf.Ceil(h));
            cardRectOut = card;
            float cw = Mathf.Max(leftHalf, rightHalf) * 2f;
            Rect cont = new Rect(centerX - cw * 0.5f, card.y, cw, card.height);     // centred on the icon, for the lines
            float nameX = Mathf.Round(centerX - nameW * 0.5f);
            float rowX = nameX - leftX;

            if (Settings.LabelBox)
            {
                GUI.color = new Color(1f, 1f, 1f, boxA);
                GUI.Box(card, GUIContent.none, cardStyle);
            }

            if (Settings.AccentStripes && Settings.LabelBox)
            {
                accent.a = 0.95f * boxA;                                  // vessel-type stripe on the left edge
                GUI.color = accent;
                GUI.DrawTexture(Snap(card.x + 3.5f * k, card.y + 4f * k, 2.5f * k, Mathf.Max(2f, h - 8f * k)), Texture2D.whiteTexture);
            }
            else if (Settings.AccentStripes && showName)
            {
                // no box: just a short line next to the name
                float sx = (nameX - stripeLeft) - 7f * k;
                float sy = card.y + padY + nameH * 0.12f, sh = nameH * 0.76f;
                GUI.color = new Color(0f, 0f, 0f, 0.6f * nameA);          // dark edge so the line reads on any background
                GUI.DrawTexture(Snap(sx - 1f, sy - 1f, 3f * k + 2f, sh + 2f), Texture2D.whiteTexture);
                accent.a = 0.95f * nameA;
                GUI.color = accent;
                GUI.DrawTexture(Snap(sx, sy, 3f * k, sh), Texture2D.whiteTexture);
            }

            float y = card.y + padY;
            if (showName)
            {
                float nx = nameX;
                float colH = stacked ? 2f * pinS + 1f : pinS;
                float pinY = y + (nameH - colH) * 0.5f;
                if (pinS > 0f && pba > 0.02f) DrawPinButton(new Rect(nx - 4f * k - pinS - ba * (btnS > 0f ? btnS + 4f * k : 0f), pinY, pinS, pinS), nameA * pba);
                ShadowLabel(new Rect(nx, y, nameW, nameH), vesselName, nameStyle, Color.white, nameA);
                cardNameOut = new Rect(nx, y, nameW, nameH);
                if (btnS > 0f && ba > 0.02f)
                    DrawNoteButton(new Rect(nx - 4f * k - btnS, stacked ? pinY + pinS + 1f : y + (nameH - btnS) * 0.5f, btnS, btnS), nameA * ba);
                if (chevS > 0f && pba > 0.02f)
                    DrawChevButton(new Rect(nx + nameW + 4f * k, y + (nameH - chevS) * 0.5f, chevS, chevS), nameA * pba);
                y += nameH;
                if (mainCount > 0 || advCount > 0) y += nameGap;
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
                        float sw = Mathf.Min(cont.width, linesW + padX * 2f) * 0.55f;
                        GUI.color = new Color(1f, 1f, 1f, 0.2f * l.Alpha * Mathf.Clamp01((card.yMax - padY - y) / groupGap));
                        GUI.DrawTexture(Snap(cont.x + (cont.width - sw) * 0.5f, y + groupGap * 0.5f - 0.5f, sw, 1f), Texture2D.whiteTexture);
                        y += groupGap;
                    }
                }
                // Telemetry+ lines appear as the card edge passes them (the drawer opening)
                float rowH0 = l.Kind == 1 ? fuelRowH : (l.Adv ? advH : lineH);
                float la = l.Alpha * (l.Adv ? Mathf.Clamp01((card.yMax - padY - y) / rowH0) : 1f);
                if (l.Kind == 1)
                {
                    DrawFuelRow(cont, y, l.Frac, la, barW, barH, gap, fuelRowH, fuelFont);
                    y += fuelRowH;
                    continue;
                }
                lineStyle.fontSize = l.Adv ? advFont : lineFont;
                float lh = l.Adv ? advH : lineH;
                Color lc = l.Adv ? Color.Lerp(l.Col, new Color(0.8f, 0.82f, 0.88f), 0.18f) : l.Col;
                if (l.Kind == 2)
                {
                    // crew line: the names button slides in to the right of the text while hovering
                    float tw = lineStyle.CalcSize(new GUIContent(l.Text)).x + 2f;
                    float rowW = tw + ba * (4f * k + crewS);
                    float tx = Mathf.Round(cont.x + (cont.width - rowW) * 0.5f);
                    ShadowLabel(new Rect(tx, y, tw, lh), l.Text, lineStyle, lc, la);
                    if (ba > 0.02f) DrawCrewButton(new Rect(tx + tw + 4f * k, y + (lh - crewS) * 0.5f, crewS, crewS), la * ba);
                    cardCrewY = y;
                }
                else ShadowLabel(new Rect(cont.x, y, cont.width, lh), l.Text, lineStyle, lc, la);
                y += lh;
            }
        }

        /// <summary>Chevron button: pointing down to expand Telemetry+, up (amber) to fold it again.</summary>
        private void DrawChevButton(Rect r, float alpha)
        {
            r.x = Mathf.Round(r.x); r.y = Mathf.Round(r.y);
            cardChevOut = r;
            bool over = r.Contains(Event.current.mousePosition);
            ChevGlyph(r, new Vector2(1f, 1f), alpha, true, over);
            ChevGlyph(r, Vector2.zero, alpha, false, over);
        }

        private void ChevGlyph(Rect r, Vector2 o, float alpha, bool shadow, bool over)
        {
            Color c = shadow ? new Color(0f, 0f, 0f, 0.65f * alpha)
                    : (over ? new Color(1f, 0.93f, 0.55f, alpha)
                    : (cardChevOpen ? new Color(1f, 0.78f, 0.25f, alpha) : new Color(0.84f, 0.88f, 0.96f, 0.95f * alpha)));
            float s = r.width, len = s * 0.55f, th = Mathf.Max(1.5f, s * 0.16f);
            float up = cardChevOpen ? -1f : 1f;
            Matrix4x4 m = GUI.matrix;
            GUI.color = c;
            for (int side = -1; side <= 1; side += 2)
            {
                Vector2 mid = new Vector2(r.center.x + o.x + side * s * 0.2f, r.center.y + o.y + up * s * 0.04f);
                GUIUtility.RotateAroundPivot(-side * up * 45f, mid);
                GUI.DrawTexture(new Rect(mid.x - len * 0.5f, mid.y - th * 0.5f, len, th), Texture2D.whiteTexture);
                GUI.matrix = m;
            }
        }

        private static float advH0(int advFont) { return advFont * 1.0f; }

        private void DrawFuelRow(Rect card, float y, float fuel, float alpha, float barW, float barH, float gap, float rowH, int fuelFont)
        {
            fuelStyle.fontSize = fuelFont;
            string pct = Mathf.RoundToInt(fuel * 100f) + "%";
            float pctW = fuelStyle.CalcSize(new GUIContent(pct)).x;
            float rowW = barW + gap + pctW;
            Color level = fuel > 0.5f ? new Color(0.45f, 0.9f, 0.5f)
                        : (fuel > 0.2f ? new Color(1f, 0.82f, 0.3f) : new Color(1f, 0.4f, 0.35f));
            float fx = card.x + (card.width - rowW) * 0.5f;
            float barY = y + (rowH - barH) * 0.5f;

            GUI.color = new Color(1f, 1f, 1f, 0.16f * alpha);
            GUI.DrawTexture(Snap(fx, barY, barW, barH), Texture2D.whiteTexture);         // track
            level.a = alpha;
            GUI.color = level;
            GUI.DrawTexture(Snap(fx, barY, Mathf.Max(1f, barW * Mathf.Clamp01(fuel)), barH), Texture2D.whiteTexture);
            level.a = 1f;
            ShadowLabel(new Rect(fx + barW + gap, y, pctW + 2f, rowH), pct, fuelStyle, level, alpha);
        }

        /// <summary>Crew button: a small person (head and shoulders), amber while the names card is open.</summary>
        private void DrawCrewButton(Rect r, float alpha)
        {
            r.x = Mathf.Round(r.x); r.y = Mathf.Round(r.y);
            cardCrewOut = r;
            bool over = r.Contains(Event.current.mousePosition);
            CrewGlyph(r, new Vector2(1f, 1f), alpha, true, over);
            CrewGlyph(r, Vector2.zero, alpha, false, over);
        }

        private void CrewGlyph(Rect r, Vector2 o, float alpha, bool shadow, bool over)
        {
            Color c = shadow ? new Color(0f, 0f, 0f, 0.65f * alpha)
                    : (over ? new Color(1f, 0.93f, 0.55f, alpha)
                    : (cardCrewOpen ? new Color(1f, 0.78f, 0.25f, alpha) : new Color(0.84f, 0.88f, 0.96f, 0.95f * alpha)));
            float s = r.width;
            GUI.color = c;
            GUI.DrawTexture(new Rect(r.x + s * 0.34f + o.x, r.y + s * 0.06f + o.y, s * 0.32f, s * 0.32f), Texture2D.whiteTexture);   // head
            GUI.DrawTexture(new Rect(r.x + s * 0.16f + o.x, r.y + s * 0.46f + o.y, s * 0.68f, s * 0.44f), Texture2D.whiteTexture);   // shoulders
            PlusGlyph(r, o, shadow ? c : new Color(1f, 1f, 1f, alpha), shadow);
        }

        /// <summary>The second label: first name, level in stars and job of each kerbal; it slides out from behind the main label.</summary>
        private Rect DrawCrewCard(Vessel v, Rect main, float amt, Vector2 mouseGui, ref Rect blockR, ref bool blockW, bool overMenu)
        {
            List<string> names = new List<string>();
            List<string> jobs = new List<string>();
            List<int> levels = new List<int>();
            try
            {
                List<ProtoCrewMember> crew = v.GetVesselCrew();
                if (crew != null)
                    for (int i = 0; i < crew.Count; i++)
                    {
                        ProtoCrewMember c = crew[i];
                        if (c == null) continue;
                        string n = c.name ?? "";
                        int sp = n.IndexOf(' ');
                        names.Add(sp > 0 ? n.Substring(0, sp) : n);
                        jobs.Add(c.trait ?? "");
                        levels.Add(Mathf.Clamp(c.experienceLevel, 0, 5));
                    }
            }
            catch (Exception) { }
            if (names.Count == 0) return main;

            float ease = amt * amt * (3f - 2f * amt);
            float k = Mathf.Clamp(Settings.LabelScale, 0.1f, 2.5f);
            int font = Mathf.Max(3, Mathf.RoundToInt(13f * k));
            lineStyle.fontSize = font;
            float lh = font * 1.05f, padX = 8f * k, padY = 4f * k, gap = 6f * k;
            float star = font * 0.85f, starsW = star * 5f + 1f * k * 4f;
            float nw = 0f, jw = 0f;
            for (int i = 0; i < names.Count; i++)
            {
                nw = Mathf.Max(nw, lineStyle.CalcSize(new GUIContent(names[i])).x);
                jw = Mathf.Max(jw, lineStyle.CalcSize(new GUIContent(jobs[i])).x);
            }
            float w = Mathf.Ceil(padX * 2f + nw + gap + starsW + gap + jw + 2f), h = Mathf.Ceil(names.Count * lh + padY * 2f);
            bool right = main.xMax + 4f * k + w <= Screen.width - 4f;
            float restX = right ? main.xMax + 4f * k : main.x - 4f * k - w;
            float hiddenX = right ? main.xMax - w : main.x;                    // tucked behind the main label
            float cx = Mathf.Round(Mathf.Lerp(hiddenX, restX, ease));
            Rect card = new Rect(cx, Mathf.Round(Mathf.Clamp(cardCrewY - padY, 2f, Screen.height - h - 2f)), w, h);

            // clip to the free side of the main label so the card really slides out from behind it
            Rect clip = right ? new Rect(main.xMax, 0f, Screen.width - main.xMax, Screen.height) : new Rect(0f, 0f, main.x, Screen.height);
            GUI.BeginClip(clip);
            Rect lc = new Rect(card.x - clip.x, card.y, card.width, card.height);
            GUI.color = new Color(1f, 1f, 1f, ease);          // the crew card always has its box, whatever the Box setting says
            GUI.Box(lc, GUIContent.none, cardStyle);
            TextAnchor keep = lineStyle.alignment;
            lineStyle.alignment = TextAnchor.MiddleLeft;
            Color teal = new Color(0.5f, 0.95f, 0.9f), job = new Color(0.85f, 0.88f, 0.95f);
            for (int i = 0; i < names.Count; i++)
            {
                float ry = lc.y + padY + i * lh;
                ShadowLabel(new Rect(lc.x + padX, ry, nw + 2f, lh), names[i], lineStyle, teal, ease);
                float sx = lc.x + padX + nw + gap;
                for (int q = 0; q < 5; q++)
                {
                    bool on = q < levels[i];
                    Color sc = on ? new Color(1f, 0.82f, 0.25f, ease) : new Color(1f, 1f, 1f, 0.18f * ease);
                    DrawStar(sx + q * (star + k), ry + (lh - star) * 0.5f, star, sc, ease, on);
                }
                ShadowLabel(new Rect(sx + starsW + gap, ry, jw + 2f, lh), jobs[i], lineStyle, job, ease);
            }
            lineStyle.alignment = keep;
            GUI.EndClip();
            if (!overMenu && ease > 0.5f && card.Contains(mouseGui)) { blockR = card; blockW = true; }

            float x0 = Mathf.Min(main.x, card.x), x1 = Mathf.Max(main.xMax, card.xMax);
            float y0 = Mathf.Min(main.y, card.y), y1 = Mathf.Max(main.yMax, card.yMax);
            return new Rect(x0, y0, x1 - x0, y1 - y0);
        }

        private static Texture2D starTex;

        /// <summary>A five-pointed star (white, tinted by GUI.color), built once.</summary>
        private static Texture2D StarTexture()
        {
            if (starTex != null) return starTex;
            const int N = 48, SS = 4;
            Vector2[] poly = new Vector2[10];
            for (int i = 0; i < 10; i++)
            {
                float ang = Mathf.PI * 0.5f + i * Mathf.PI / 5f;
                float rad = (i % 2 == 0) ? 1f : 0.4f;
                poly[i] = new Vector2(Mathf.Cos(ang) * rad, Mathf.Sin(ang) * rad);
            }
            Color[] px = new Color[N * N];
            for (int y = 0; y < N; y++)
                for (int x = 0; x < N; x++)
                {
                    int hit = 0;
                    for (int sy = 0; sy < SS; sy++)
                        for (int sx = 0; sx < SS; sx++)
                        {
                            float u = ((x + (sx + 0.5f) / SS) / N) * 2.1f - 1.05f;
                            float w = ((y + (sy + 0.5f) / SS) / N) * 2.1f - 1.05f - 0.04f;
                            bool inside = false;
                            for (int a = 0, b = 9; a < 10; b = a++)
                                if ((poly[a].y > w) != (poly[b].y > w) &&
                                    u < (poly[b].x - poly[a].x) * (w - poly[a].y) / (poly[b].y - poly[a].y) + poly[a].x) inside = !inside;
                            if (inside) hit++;
                        }
                    px[y * N + x] = new Color(1f, 1f, 1f, hit / (float)(SS * SS));
                }
            starTex = new Texture2D(N, N, TextureFormat.RGBA32, false);
            starTex.SetPixels(px);
            starTex.filterMode = FilterMode.Bilinear;
            starTex.wrapMode = TextureWrapMode.Clamp;
            starTex.Apply();
            return starTex;
        }

        private static void DrawStar(float x, float y, float s, Color c, float alpha, bool shadow)
        {
            Texture2D t = StarTexture();
            if (shadow)
            {
                GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha);
                GUI.DrawTexture(new Rect(x + 1f, y + 1f, s, s), t);
            }
            GUI.color = c;
            GUI.DrawTexture(new Rect(x, y, s, s), t);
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
            CloseEditor();
            if (blockGo != null) Destroy(blockGo);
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
