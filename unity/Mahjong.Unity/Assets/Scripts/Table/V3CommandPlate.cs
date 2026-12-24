#nullable enable
using Mahjong.Unity.UI.Prototype;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mahjong.Unity.Table
{
    /// <summary>Decorative, non-interactive layer. Existing buttons own input and transitions.</summary>
    internal sealed class V3CommandPlate : MaskableGraphic
    {
        internal enum Kind { Jade, Blue, Amber, Win, Quiet, Mark, Bloom, Swap, Caption, Panel, Chi, Pon, Kan, Riichi, Pass, Ron, Tsumo }
        private const string Layer = "V3CommandPlate";
        [SerializeField] private Kind _kind;
        [SerializeField] private bool _armed;
        private Color _originalFill;
        private Graphic? _originalTarget;
        private ColorBlock _originalColors;
        private Selectable.Transition _originalTransition;
        private Color _originalText;
        private float _originalMin, _originalMax, _originalSize;
        private bool _originalAuto, _originalRich;
        private Vector4 _originalMargin;
        private Vector2 _minAnchor, _maxAnchor, _labelSize, _labelPosition;
        private TextAlignmentOptions _originalAlignment;
        private FontStyles _originalStyle;
        private bool _installed;
        private static readonly Color Gold = Hex(0xffcf79);
        private static readonly Color Light = Hex(0xfff1c6);

        private V3ShoutArt _art;
        private bool HasArtwork => _art.Texture != null;

        private static V3ShoutArt Artwork(Kind kind) => kind switch
        {
            Kind.Chi => V3ShoutArt.For(V3DeclarationEffect.Chi),
            Kind.Pon => V3ShoutArt.For(V3DeclarationEffect.Pon),
            Kind.Kan => V3ShoutArt.For(V3DeclarationEffect.Kan),
            Kind.Riichi => V3ShoutArt.For(V3DeclarationEffect.Riichi),
            Kind.Ron => V3ShoutArt.For(V3DeclarationEffect.Ron),
            Kind.Tsumo => V3ShoutArt.For(V3DeclarationEffect.Tsumo),
            Kind.Pass => V3ShoutArt.Pass,
            _ => default
        };

        internal static V3CommandPlate Mount(RectTransform host, Kind kind)
        {
            var layer = host.Find(Layer);
            V3CommandPlate plate;
            if (layer == null)
            {
                var go = new GameObject(Layer, typeof(RectTransform), typeof(V3CommandPlate));
                go.layer = host.gameObject.layer;
                plate = go.GetComponent<V3CommandPlate>();
                plate.raycastTarget = false;
                var rect = plate.rectTransform;
                rect.SetParent(host, false);
                rect.SetAsFirstSibling();
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.one;
                rect.offsetMin = rect.offsetMax = Vector2.zero;
            }
            else plate = layer.GetComponent<V3CommandPlate>();
            if (plate._kind != kind || (!plate._installed && kind >= Kind.Chi))
            {
                plate._kind = kind;
                plate._art = Artwork(kind);
                plate.SetVerticesDirty();
                plate.SetMaterialDirty();
            }
            plate.gameObject.SetActive(true);
            return plate;
        }

        internal static void Style(Button? button, Kind kind, float fontSize, bool armed = false)
        {
            if (button == null) return;
            var plate = Mount((RectTransform)button.transform, kind);
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (!plate._installed)
            {
                plate._installed = true;
                plate._originalTarget = button.targetGraphic;
                plate._originalColors = button.colors;
                plate._originalTransition = button.transition;
                if (button.image != null)
                {
                    plate._originalFill = button.image.color;
                    button.image.color = Color.clear;
                }
                if (label != null)
                {
                    plate._originalText = label.color;
                    plate._originalAuto = label.enableAutoSizing;
                    plate._originalMin = label.fontSizeMin;
                    plate._originalMax = label.fontSizeMax;
                    plate._originalSize = label.fontSize;
                    plate._originalMargin = label.margin;
                    plate._originalStyle = label.fontStyle;
                    plate._originalRich = label.richText;
                    plate._originalAlignment = label.alignment;
                    var rt = label.rectTransform;
                    plate._minAnchor = rt.anchorMin;
                    plate._maxAnchor = rt.anchorMax;
                    plate._labelSize = rt.sizeDelta;
                    plate._labelPosition = rt.anchoredPosition;
                    rt.anchorMin = Vector2.zero;
                    rt.anchorMax = Vector2.one;
                    rt.offsetMin = rt.offsetMax = Vector2.zero;
                }
                button.targetGraphic = plate;
                button.transition = Selectable.Transition.ColorTint;
                button.colors = new ColorBlock {
                    normalColor = Color.white, selectedColor = Color.white,
                    highlightedColor = new Color(1.25f,1.22f,1.18f),
                    pressedColor = new Color(.68f,.73f,.80f),
                    disabledColor = new Color(.42f,.49f,.58f,.93f),
                    colorMultiplier = 1f, fadeDuration = .08f
                };
            }
            if (plate._armed != armed) { plate._armed = armed; plate.SetVerticesDirty(); }
            if (label == null) return;
            bool skill = kind == Kind.Mark || kind == Kind.Bloom || kind == Kind.Swap;
            label.richText = true;
            label.enableAutoSizing = true;
            label.fontSizeMin = 10f;
            label.fontSizeMax = fontSize;
            float padding = fontSize >= 18 && plate.rectTransform.rect.width >= 60 ? 12 : 5;
            label.margin = skill ? new Vector4(3,29,3,3) : new Vector4(padding,0,padding,2);
            label.fontStyle = FontStyles.Bold;
            label.alignment = TextAlignmentOptions.Center;
            label.color = plate.HasArtwork ? Color.clear : button.interactable ? Light : Hex(0xb4bfcd);
        }

        internal static void Restore(Button? button)
        {
            if (button == null) return;
            var plate = button.transform.Find(Layer)?.GetComponent<V3CommandPlate>();
            if (plate == null || !plate._installed) return;
            plate._installed = false;
            button.targetGraphic = plate._originalTarget;
            button.transition = plate._originalTransition;
            button.colors = plate._originalColors;
            if (button.image != null) button.image.color = plate._originalFill;
            var label = button.GetComponentInChildren<TMP_Text>(true);
            if (label != null)
            {
                label.color = plate._originalText;
                label.enableAutoSizing = plate._originalAuto;
                label.fontSizeMin = plate._originalMin;
                label.fontSizeMax = plate._originalMax;
                label.fontSize = plate._originalSize;
                label.margin = plate._originalMargin;
                label.fontStyle = plate._originalStyle;
                label.richText = plate._originalRich;
                label.alignment = plate._originalAlignment;
                var rt = label.rectTransform;
                rt.anchorMin = plate._minAnchor;
                rt.anchorMax = plate._maxAnchor;
                rt.sizeDelta = plate._labelSize;
                rt.anchoredPosition = plate._labelPosition;
            }
            plate.gameObject.SetActive(false);
        }

        private static Color Hex(int rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);

        public override Texture mainTexture => HasArtwork ? _art.Texture! : Texture2D.whiteTexture;

        private void DrawShout(VertexHelper mesh, Rect bounds)
        {
            float height = _kind == Kind.Pass ? 34f : _kind == Kind.Riichi ? 46f : 43f;
            height = Mathf.Min(Mathf.Min(height, bounds.height), bounds.width / _art.Aspect);
            Vector2 half = new Vector2(height * _art.Aspect, height) * .5f;
            Vector2 lo = bounds.center - half, hi = bounds.center + half;
            float left = _art.UV.xMin, right = _art.UV.xMax;
            float top = _art.UV.yMax, bottom = _art.UV.yMin;
            mesh.AddVert(lo, color, new Vector2(left, bottom));
            mesh.AddVert(new Vector2(lo.x, hi.y), color, new Vector2(left, top));
            mesh.AddVert(hi, color, new Vector2(right, top));
            mesh.AddVert(new Vector2(hi.x, lo.y), color, new Vector2(right, bottom));
            mesh.AddTriangle(0,1,2);
            mesh.AddTriangle(0,2,3);
        }

        protected override void OnPopulateMesh(VertexHelper mesh)
        {
            mesh.Clear();
            var rect = rectTransform.rect;
            float w = rect.width, h = rect.height;
            if (w < 14 || h < 14) return;
            if (HasArtwork) { DrawShout(mesh, rect); return; }
            Vector2 At(float x, float y) => new Vector2(rect.xMin + x, rect.yMax - y);
            void Line(float x, float y, float x2, float y2, float thick, Color ink)
            {
                var a = At(x,y); var b = At(x2,y2);
                var d = Vector2.Perpendicular(b-a).normalized * (thick * .5f);
                int i = mesh.currentVertCount;
                mesh.AddVert(a+d, ink, Vector2.zero); mesh.AddVert(b+d, ink, Vector2.zero);
                mesh.AddVert(b-d, ink, Vector2.zero); mesh.AddVert(a-d, ink, Vector2.zero);
                mesh.AddTriangle(i,i+1,i+2); mesh.AddTriangle(i,i+2,i+3);
            }
            // Octagonal insets share the same cut lines at every button size.
            void Face(float inset, float bottom, float cut, Color top, Color low)
            {
                float x = inset, y = inset, r = w-inset, b = h-bottom;
                int first = mesh.currentVertCount;
                void Band(float y0, float l, float right)
                {
                    Color c = Color.Lerp(top,low,(y0-y)/(b-y));
                    mesh.AddVert(At(l,y0),c,Vector2.zero);
                    mesh.AddVert(At(right,y0),c,Vector2.zero);
                }
                Band(y,x+cut,r-cut); Band(y+cut,x,r);
                Band(b-cut,x,r); Band(b,x+cut,r-cut);
                for(int i = first; i < first+6; i+=2)
                {
                    mesh.AddTriangle(i,i+1,i+2); mesh.AddTriangle(i+1,i+3,i+2);
                }
            }

            Color tone = _kind switch
            {
                Kind.Jade => Hex(0x168877), Kind.Blue => Hex(0x3076b3),
                Kind.Amber => Hex(0xca7023), Kind.Win or Kind.Ron or Kind.Tsumo => Hex(0xc13c30),
                Kind.Mark => Hex(0x127870), Kind.Bloom => Hex(0x854775),
                Kind.Swap => Hex(0x345a9a), Kind.Quiet => Hex(0x455771),
                _ => Hex(0x152e49)
            };
            bool panel = _kind == Kind.Caption || _kind == Kind.Panel;
            bool quiet = _kind == Kind.Quiet;
            Color rim = quiet ? Hex(0xa1b6ce) : _armed ? Light : Gold;
            if (_armed) tone = Hex(0xb3611e);
            float bevel = panel ? 0 : 3;
            float cut = Mathf.Min(10, h*.21f);
            Face(0,0,cut,Hex(0x182232),Hex(0x050d18));
            Face(1,1+bevel,cut-1,rim, Color.Lerp(rim,Hex(0x6d3916),.56f));
            Face(2.3f,2.3f+bevel,cut-2,Color.Lerp(tone,Color.white,.14f),Color.Lerp(tone,Color.black,.57f));
            if (panel) return;
            Face(4,4+bevel,cut-3,Color.Lerp(tone,Color.white,.09f),Color.Lerp(tone,Hex(0x091b32),.55f));
            Line(cut+2,3,w-cut-2,3,1,new Color(1,1,.92f,.46f));
            Line(cut+3,h-6,w-cut-3,h-6,1,new Color(1,.85f,.53f,.27f));
            bool skill = _kind == Kind.Mark || _kind == Kind.Bloom || _kind == Kind.Swap;
            float mid = skill ? 17f : (h-bevel)*.5f;
            float cx = w * .5f;
            void Stroke(float x, float y, float x2, float y2, float t = 2)
                => Line(cx+x,mid+y,cx+x2,mid+y2,t,Light);
            switch (_kind)
            {
                case Kind.Mark:
                    // Droplet, with a small reflected glint.
                    Stroke(0,-10,-7,1); Stroke(0,-10,7,1);
                    Stroke(-7,0,-6,6); Stroke(7,0,6,6);
                    Stroke(-6,5,0,9); Stroke(6,5,0,9);
                    Stroke(-3,1,-2,4,1.5f); Stroke(-2,4,1,5,1.5f);
                    break;
                case Kind.Bloom:
                    for(int j=0; j<5; j++)
                    {
                        float a = j * Mathf.PI * .4f;
                        float dx = Mathf.Sin(a), dy = -Mathf.Cos(a);
                        Stroke(dx*2,dy*2,dx*7,dy*7,4);
                        Stroke(dx*5,dy*5,dx*9,dy*9,6);
                    }
                    Line(cx,mid-2,cx,mid+2,4,Gold);
                    break;
                case Kind.Swap:
                    for(int s=-1; s<=1; s+=2)
                    {
                        Stroke(-9*s,-4*s,8*s,-4*s);
                        Stroke(3*s,-9*s,8*s,-4*s);
                        Stroke(3*s,1*s,8*s,-4*s);
                    }
                    break;
                default:
                    if (w < 60 || h < 44) return;
                    for(int s=-1; s<=1; s+=2)
                    {
                        float x = w*.5f + s*(w*.5f-10);
                        Line(x-2,mid-2,x+2,mid+2,4,rim);
                        Line(x,mid-7,x,mid-14,1,rim);
                        Line(x,mid+7,x,mid+14,1,rim);
                    }
                    break;
            }
        }
    }
}
