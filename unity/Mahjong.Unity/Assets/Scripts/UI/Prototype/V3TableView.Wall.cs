#nullable enable
using System;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;
using UnityEngine.UI;
using UnityEngine.EventSystems;

namespace Mahjong.Unity.UI.Prototype
{
    public sealed partial class V3TableView
    {
        private const int WallRows = V3WallGridGraphic.WallRows;
        private const int WallColumnsPerPage = V3WallGridGraphic.WallColumnsPerPage;
        private const int WallCellsPerPage = V3WallGridGraphic.WallSlotsPerPage;
        private static readonly Color WallGoldColor = new Color32(255, 215, 130, 255);
        private static readonly Color WallAquaColor = new Color32(113, 243, 212, 255);
        private static readonly Color WallSoftColor = new Color32(188, 211, 233, 255);

        private const string WallFallbackWarmupChars =
            "牌山预览未来摸牌顺序本家视角落汗标记可选目标移花接木暂不可换换牌选择已开启放弃即也「」拖动手牌到青框松开交换或依次点选两张牌再按换右键取消正在等待收起" +
            "宝牌指示里宝牌指示岭上牌补牌位第巡每列从上往下摸牌鸣牌后顺序可能改变按步排当前阶段未确认者知仅，" +
            "上页后续巡目换出换入选牌清空选择保持原状确认换牌定位同步中可来源目标已扣点余额剩余秒不限时未" +
            "选择下方手牌和青色框内的目标牌" +
            "对计先槽王死充待东一二三四局南西北白发中赤万索筒0123456789/：；·: -<>（）()×xW";
        private static Font? s_wallOsSourceFont;
        private static TMP_FontAsset? s_wallOsFallbackFont;
        private static readonly System.Collections.Generic.Dictionary<TMP_FontAsset, TMP_FontAsset> s_wallFontCache =
            new System.Collections.Generic.Dictionary<TMP_FontAsset, TMP_FontAsset>();
        private V3WallBackdropGraphic? _wallBackdrop;
        private Button? _wallBackdropButton;
        private GameObject? _wallPanel;
        private Button? _wallToggle;
        private V3WallTabGraphic? _wallTab;
        private TextMeshProUGUI? _wallToggleLabel;
        private Button? _wallIndicatorToggle;
        private Button? _wallModeButton;
        private TextMeshProUGUI? _wallModeText;
        private Button? _wallCloseButton;
        private Button? _wallPrevious;
        private Button? _wallNext;
        private TextMeshProUGUI? _wallPageText;
        private TextMeshProUGUI? _wallHintText;
        private TextMeshProUGUI? _wallLegendTargetText;
        private TextMeshProUGUI? _wallDirectionHintText;
        private TextMeshProUGUI? _wallLeftRiichiText;
        private TextMeshProUGUI? _wallLeftHonbaText;
        private readonly TextMeshProUGUI?[] _wallRowBadges = new TextMeshProUGUI?[4];
        private readonly TextMeshProUGUI?[] _wallRowNames = new TextMeshProUGUI?[4];
        private readonly TextMeshProUGUI?[] _wallTurnHeaders = new TextMeshProUGUI?[12];
        private TextMeshProUGUI? _wallOfferText;
        private Button? _wallConfirm;
        private Button? _wallKeep;
        private V3WallGridGraphic? _wallGrid;
        private readonly Button?[] _wallCellButtons = new Button?[WallCellsPerPage];
        private readonly Button?[] _wallSpecialButtons = new Button?[18];
        private int _wallPage;
        private string _wallPressedKey = string.Empty;
        private string _wallActionKey = string.Empty;
        private string _wallActionPressed = string.Empty;
        private string _wallActionContextPressed = string.Empty;
        private long _wallActionRevision;
        private long _wallPressedRevision;
        private long _wallToggleGeneration;
        private string _wallTogglePressedKey = string.Empty;
        private long _wallTogglePressedGeneration;
        private bool _wallOfferActive;
        private bool _wallCanConfirm;
        private bool _wallCanKeep;
        private CanvasGroup? _wallPassiveGroup;
        private float _wallOpenStart = -1f;
        private float _wallCloseStart = -1f;
        private int _motionSiblingBeforeWall = -1;

        public bool IsWallOpen => _wallPanel != null && _wallPanel.activeSelf;
        public bool IsWallInteractive => IsWallOpen && (_wallPassiveGroup == null || _wallPassiveGroup.blocksRaycasts);

        public bool TryCaptureWallSlot(int kind, int index, string candidateId, out V3MotionPose pose)
        {
            pose = default;
            if (!IsWallOpen || _currentState == null || !_currentState.IsPrivateAuthorized || _graphic == null || string.IsNullOrEmpty(candidateId)) return false;
            V3WallSlot? match = null;
            foreach (V3WallSlot slot in _currentState.WallSlots)
                if (slot.Kind == kind && slot.Index == index && slot.Selectable && slot.Occupied &&
                    string.Equals(slot.CandidateId, candidateId, StringComparison.Ordinal))
                { if (match != null) return false; match = slot; }
            if (match == null) return false;
            FinishWallRevealImmediate();
            if (kind == 1 && match.Page != _wallPage)
            {
                _wallPage = match.Page;
                SyncWall(_currentState);
                Canvas.ForceUpdateCanvases();
            }
            int buttonIndex = kind == 1 ? match.Column * 4 + match.Row : kind == 2 ? index : kind == 3 ? 14 + index : -1;
            Button? button = kind == 1 ? (buttonIndex >= 0 && buttonIndex < _wallCellButtons.Length ? _wallCellButtons[buttonIndex] : null) :
                (buttonIndex >= 0 && buttonIndex < _wallSpecialButtons.Length ? _wallSpecialButtons[buttonIndex] : null);
            if (button == null || !button.gameObject.activeInHierarchy) return false;
            Rect rect = _graphic.rectTransform.rect;
            if (rect.width <= .001f || rect.height <= .001f) return false;
            var corners = new Vector3[4];
            ((RectTransform)button.transform).GetWorldCorners(corners);
            V3MotionPoint Point(int i)
            {
                Vector3 p = _graphic.rectTransform.InverseTransformPoint(corners[i]);
                return new V3MotionPoint((p.x - rect.xMin) * 1080f / rect.width, (rect.yMax - p.y) * 600f / rect.height);
            }
            pose = new V3MotionPose(Point(1), Point(2), Point(3), Point(0));
            return true;
        }

        public string VisibleWallRowLabel(int row)
        {
            if (row < 0 || row >= _wallRowNames.Length) return string.Empty;
            var label = _wallRowNames[row];
            return label != null && label.isActiveAndEnabled && !label.isTextOverflowing
                ? label.text : string.Empty;
        }

        public bool HasWallFontCharacters(string text)
        {
            if (_wallPageText == null || _wallPageText.font == null) return false;
            return _wallPageText.font.HasCharacters(text, out _, searchFallbacks: true, tryAddCharacter: true);
        }

        public event Action<int, int, string>? WallSlotClicked;
        public event Action? WallToggleRequested;
        public event Action? WallConfirmRequested;
        public event Action<int, uint, V3WallSlot>? WallTileDropped;
        public event Action? WallKeepRequested;
        public event Action? WallClearSelectionRequested;
        public event Action? WallModeRequested;
        public event Action<bool>? WallVisibilityChanged;

        private void InitializeWall(TMP_FontAsset? font)
        {
            TMP_FontAsset? wallFont = PrepareWallFont(font);

            var backdropGo = new GameObject("V3WallBackdrop", typeof(RectTransform), typeof(CanvasRenderer), typeof(V3WallBackdropGraphic), typeof(Button));
            backdropGo.transform.SetParent(transform, false);
            PlaceWallRect((RectTransform)backdropGo.transform, Vector2.zero, Vector2.one);
            _wallBackdrop = backdropGo.GetComponent<V3WallBackdropGraphic>();
            _wallBackdrop.raycastTarget = true;
            _wallBackdropButton = backdropGo.GetComponent<Button>();
            _wallBackdropButton.transition = Selectable.Transition.None;
            _wallBackdropButton.navigation = new Navigation { mode = Navigation.Mode.None };
            _wallBackdropButton.onClick.AddListener(() => { if (!_wallOfferActive && ConsumeWallToggle("backdrop")) CloseWall(); });
            _wallBackdropButton.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallToggle("backdrop");
            backdropGo.SetActive(false);

            var panel = new GameObject("V3WallPanel", typeof(RectTransform), typeof(Image));
            panel.transform.SetParent(transform, false);
            PlaceWallRect((RectTransform)panel.transform,
                new Vector2(V3WallGridGraphic.PanelX / V3WallGridGraphic.DesignWidth,
                    1f - (V3WallGridGraphic.PanelY + V3WallGridGraphic.PanelHeight) / V3WallGridGraphic.DesignHeight),
                new Vector2((V3WallGridGraphic.PanelX + V3WallGridGraphic.PanelWidth) / V3WallGridGraphic.DesignWidth,
                    1f - V3WallGridGraphic.PanelY / V3WallGridGraphic.DesignHeight));
            Image panelImg = panel.GetComponent<Image>();
            panelImg.color = Color.clear;
            panelImg.raycastTarget = true;
            _wallPanel = panel;
            _wallPassiveGroup = panel.AddComponent<CanvasGroup>();

            var grid = new GameObject("V3WallGridMesh", typeof(RectTransform), typeof(CanvasRenderer), typeof(V3WallGridGraphic));
            grid.transform.SetParent(panel.transform, false);
            Stretch((RectTransform)grid.transform);
            _wallGrid = grid.GetComponent<V3WallGridGraphic>();
            _wallGrid.FaceAtlas = _graphic != null ? _graphic.mainTexture : null;
            _wallGrid.raycastTarget = false;

            // Header labels and buttons
            TextMeshProUGUI titleLabel = MakeWallText(panel.transform, "WallTitle", "牌山预览", wallFont, 22f, WallGoldColor,
                TextAlignmentOptions.Left, FontStyles.Bold, 14f, 24f);
            PlacePanelRect((RectTransform)titleLabel.transform, 100f, 18f, 114f, 53f);

            _wallHintText = MakeWallText(panel.transform, "WallDrawHint", "", wallFont, 15f, WallSoftColor,
                TextAlignmentOptions.Left, FontStyles.Normal, 10f, 16f);
            PlacePanelRect((RectTransform)_wallHintText.transform, 224f, 20f, 404f, 50f);

            TextMeshProUGUI legendMark = MakeWallText(panel.transform, "WallLegendMark", "落汗标记", wallFont, 15f, WallGoldColor,
                TextAlignmentOptions.Left, FontStyles.Normal, 10f, 16f);
            PlacePanelRect((RectTransform)legendMark.transform, 660f, 25f, 100f, 39f);

            _wallLegendTargetText = MakeWallText(panel.transform, "WallLegendTarget", "本家摸牌", wallFont, 15f, WallAquaColor,
                TextAlignmentOptions.Left, FontStyles.Normal, 10f, 16f);
            PlacePanelRect((RectTransform)_wallLegendTargetText.transform, 796f, 25f, 118f, 39f);

            _wallModeButton = MakeWallButton(panel.transform, "WallModeButton", "暂不可换", wallFont, 16f, Color.white, Color.clear);
            PlacePanelRect((RectTransform)_wallModeButton.transform, 944f, 26f, 146f, 38f);
            _wallModeText = _wallModeButton.GetComponentInChildren<TextMeshProUGUI>();
            _wallModeButton.onClick.AddListener(() => { if (ConsumeWallAction("mode")) WallModeRequested?.Invoke(); });
            _wallModeButton.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallAction("mode");

            _wallCloseButton = MakeWallButton(panel.transform, "WallCloseButton", "收起   W", wallFont, 16f, Color.white, Color.clear);
            PlacePanelRect((RectTransform)_wallCloseButton.transform, 1105f, 26f, 108f, 38f);
            _wallCloseButton.GetComponent<Image>().raycastTarget = false;
            _wallCloseButton.onClick.AddListener(() => { if (ConsumeWallToggle("close")) CloseWall(); });
            _wallCloseButton.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallToggle("close");

            // Left dead-wall & replacement labels + sticks counters
            TextMeshProUGUI doraLbl = MakeWallText(panel.transform, "WallDeadDoraLabel", "宝牌指示", wallFont, 13f, WallGoldColor,
                TextAlignmentOptions.Center, FontStyles.Normal, 9f, 13f);
            PlacePanelRect((RectTransform)doraLbl.transform, 62f, 89f, 224f, 22f);

            TextMeshProUGUI uraLbl = MakeWallText(panel.transform, "WallDeadUraLabel", "里宝牌指示", wallFont, 13f, WallSoftColor,
                TextAlignmentOptions.Center, FontStyles.Normal, 9f, 13f);
            PlacePanelRect((RectTransform)uraLbl.transform, 62f, 153f, 224f, 22f);

            TextMeshProUGUI rinshanLbl = MakeWallText(panel.transform, "WallDeadRinshanLabel", "岭上牌", wallFont, 13f, WallGoldColor,
                TextAlignmentOptions.Center, FontStyles.Normal, 9f, 13f);
            PlacePanelRect((RectTransform)rinshanLbl.transform, 62f, 217f, 224f, 22f);

            TextMeshProUGUI repLbl = MakeWallText(panel.transform, "WallDeadReplacementLabel", "补牌位", wallFont, 13f, WallSoftColor,
                TextAlignmentOptions.Center, FontStyles.Normal, 9f, 13f);
            PlacePanelRect((RectTransform)repLbl.transform, 62f, 281f, 224f, 22f);

            _wallLeftRiichiText = MakeWallText(panel.transform, "WallCounterRiichi", "×0", wallFont, 16f, Color.white,
                TextAlignmentOptions.Left, FontStyles.Bold, 11f, 17f);
            PlacePanelRect((RectTransform)_wallLeftRiichiText.transform, 126f, 373f, 48f, 30f);

            _wallLeftHonbaText = MakeWallText(panel.transform, "WallCounterHonba", "×0", wallFont, 16f, Color.white,
                TextAlignmentOptions.Left, FontStyles.Bold, 11f, 17f);
            PlacePanelRect((RectTransform)_wallLeftHonbaText.transform, 226f, 373f, 48f, 30f);

            // Grid headers & row labels
            TextMeshProUGUI orderHdr = MakeWallText(panel.transform, "WallOrderHeader", "摸牌顺序", wallFont, 15f, WallSoftColor,
                TextAlignmentOptions.Center, FontStyles.Normal, 10f, 16f);
            PlacePanelRect((RectTransform)orderHdr.transform, 304f, 88f, 115f, 34f);

            for (int row = 0; row < WallRows; row++)
            {
                float cy = 160f + row * 69f;
                TextMeshProUGUI badge = MakeWallText(panel.transform, "WallRowBadge_" + row, "", wallFont, 18f, Color.white,
                    TextAlignmentOptions.Center, FontStyles.Bold, 12f, 20f);
                PlacePanelRect((RectTransform)badge.transform, 307f, cy - 19f, 28f, 38f);
                _wallRowBadges[row] = badge;

                TextMeshProUGUI rowName = MakeWallText(panel.transform, "WallRowName_" + row, "", wallFont, 16f, Color.white,
                    TextAlignmentOptions.Left, FontStyles.Normal, 11f, 18f);
                PlacePanelRect((RectTransform)rowName.transform, 339f, cy - 19f, 84f, 38f);
                _wallRowNames[row] = rowName;
            }

            for (int col = 0; col < WallColumnsPerPage; col++)
            {
                float cx = 456f + col * 64f;
                TextMeshProUGUI turnHdr = MakeWallText(panel.transform, "WallTurnHeader_" + col, "", wallFont, 14f, WallSoftColor,
                    TextAlignmentOptions.Center, FontStyles.Normal, 9f, 15f);
                PlacePanelRect((RectTransform)turnHdr.transform, cx - 31f, 89f, 62f, 32f);
                _wallTurnHeaders[col] = turnHdr;
            }

            _wallDirectionHintText = MakeWallText(panel.transform, "WallDirectionHint", "每列从上往下摸牌，鸣牌后顺序可能改变",
                wallFont, 13f, WallSoftColor, TextAlignmentOptions.Left, FontStyles.Normal, 9f, 14f);
            PlacePanelRect((RectTransform)_wallDirectionHintText.transform, 310f, 403f, 540f, 32f);

            // Live wall cells (48) & special dead-wall / replacement cells (18)
            for (int i = 0; i < WallCellsPerPage; i++)
            {
                int cell = i;
                Button button = MakeWallButton(panel.transform, "WallCell_" + i, "", wallFont, 12f, Color.white, Color.clear);
                int column = i / 4;
                int row = i % 4;
                Rect bounds = V3WallGridGraphic.LiveCell(column, row);
                PlaceWallRect((RectTransform)button.transform, bounds.min, bounds.max);
                _wallCellButtons[i] = button;
                button.onClick.AddListener(() => OnWallCellClicked(cell));
                button.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallPointer(FindWallCell(_currentState, _wallPage, cell));
            }
            for (int i = 0; i < _wallSpecialButtons.Length; i++)
            {
                int cell = i;
                Button button = MakeWallButton(panel.transform, "WallSpecial_" + i, "", wallFont, 12f, Color.white, Color.clear);
                Rect bounds = V3WallGridGraphic.SpecialCell(i);
                PlaceWallRect((RectTransform)button.transform, bounds.min, bounds.max);
                _wallSpecialButtons[i] = button;
                button.onClick.AddListener(() => OnWallSpecialClicked(cell));
                button.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallPointer(FindSpecial(_currentState, cell < 14 ? 2 : 3, cell < 14 ? cell : cell - 14));
            }

            // Footer pagination (aligned to WallPrevious, WallPage, WallNext names)
            _wallPrevious = MakeWallButton(panel.transform, "WallPrevious", "< 上页", wallFont, 14f, Color.white, Color.clear);
            PlacePanelRect((RectTransform)_wallPrevious.transform, 865f, 403f, 110f, 30f);
            _wallPrevious.onClick.AddListener(() => { _wallPage--; SyncWall(_currentState); });

            Button pageLabel = MakeWallButton(panel.transform, "WallPage", "", wallFont, 14f, WallSoftColor, Color.clear);
            pageLabel.interactable = false;
            pageLabel.GetComponent<Image>().raycastTarget = false;
            PlacePanelRect((RectTransform)pageLabel.transform, 980f, 403f, 96f, 30f);
            _wallPageText = pageLabel.GetComponentInChildren<TextMeshProUGUI>();

            _wallNext = MakeWallButton(panel.transform, "WallNext", "后续巡目 >", wallFont, 14f, Color.white, Color.clear);
            PlacePanelRect((RectTransform)_wallNext.transform, 1081f, 403f, 124f, 30f);
            _wallNext.onClick.AddListener(() => { _wallPage++; SyncWall(_currentState); });

            _wallOfferText = MakeWallText(panel.transform, "WallOfferStatus", "", wallFont, 14f, WallSoftColor,
                TextAlignmentOptions.Left, FontStyles.Normal, 10f, 15f);
            PlacePanelRect(_wallOfferText.rectTransform, 310f, 403f, 540f, 32f);

            _wallKeep = MakeWallButton(panel.transform, "WallKeep", "放弃换牌", wallFont, 15f, WallSoftColor, Color.clear);
            PlacePanelRect((RectTransform)_wallKeep.transform, 944f, 26f, 146f, 38f);
            _wallKeep.onClick.AddListener(() => { if (ConsumeWallAction("keep")) WallKeepRequested?.Invoke(); });
            _wallKeep.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallAction("keep");

            _wallConfirm = MakeWallButton(panel.transform, "WallConfirm", "换", wallFont, 17f,
                new Color32(33, 27, 17, 255), WallGoldColor);
            _wallConfirm.GetComponentInChildren<TextMeshProUGUI>().fontStyle = FontStyles.Bold;
            _wallConfirm.onClick.AddListener(() => { if (ConsumeWallAction("confirm")) WallConfirmRequested?.Invoke(); });
            _wallConfirm.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallAction("confirm");

            // Place toggle and indicator triggers after panel so closing via either toggle works unobstructed.
            _wallToggle = MakeWallButton(transform, "V3WallToggle", "", wallFont, 14f, WallGoldColor, Color.clear);
            _wallToggleLabel = _wallToggle.GetComponentInChildren<TextMeshProUGUI>();
            var tab = new GameObject("WallTab", typeof(RectTransform), typeof(V3WallTabGraphic));
            tab.transform.SetParent(_wallToggle.transform, false);
            tab.transform.SetAsFirstSibling();
            Stretch((RectTransform)tab.transform);
            _wallTab = tab.GetComponent<V3WallTabGraphic>();
            _wallTab.raycastTarget = false;
            SyncWallTogglePlacement(open: false);
            _wallToggle.onClick.AddListener(() => { if (ConsumeWallToggle("toggle")) WallToggleRequested?.Invoke(); });
            _wallToggle.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallToggle("toggle");

            _wallIndicatorToggle = MakeWallButton(transform, "V3WallIndicatorToggle", "", wallFont);
            Rect rack = V3TableGraphic.DoraRackTableRect;
            PlaceWallRect((RectTransform)_wallIndicatorToggle.transform,
                new Vector2(rack.xMin / 1080f, 1f - rack.yMax / 600f),
                new Vector2(rack.xMax / 1080f, 1f - rack.yMin / 600f));
            _wallIndicatorToggle.GetComponent<Image>().color = Color.clear;
            _wallIndicatorToggle.onClick.AddListener(() => { if (ConsumeWallToggle("indicator")) WallToggleRequested?.Invoke(); });
            _wallIndicatorToggle.gameObject.AddComponent<V3WallPointer>().Pressed = () => CaptureWallToggle("indicator");

            var ghost = new GameObject("WallDragTile", typeof(RectTransform), typeof(V3WallDragGraphic));
            ghost.transform.SetParent(transform, false);
            _wallDragGraphic = ghost.GetComponent<V3WallDragGraphic>();
            _wallDragGraphic.raycastTarget = false;
            _wallDragGraphic.Atlas = _graphic?.mainTexture;
            PlaceWallRect(_wallDragGraphic.rectTransform, new Vector2(.5f - 30f / 1280, .5f - 39f / 720),
                new Vector2(.5f + 30f / 1280, .5f + 39f / 720));
            ghost.SetActive(false);
            SyncWallActions(null);
            panel.SetActive(false);
        }

        private TMP_FontAsset? PrepareWallFont(TMP_FontAsset? primary)
        {
            if (primary == null) return null;
            if (s_wallFontCache.TryGetValue(primary, out TMP_FontAsset? cached) && cached != null) return cached;
            if (s_wallOsFallbackFont == null)
            {
                TMP_FontAsset? osTmp = CreateWallOsFallbackFont();
                if (osTmp == null) return primary;
                osTmp.hideFlags = HideFlags.HideAndDontSave;
                if (osTmp.material != null) osTmp.material.hideFlags = HideFlags.HideAndDontSave;
                if (osTmp.atlasTextures != null)
                {
                    foreach (Texture2D tex in osTmp.atlasTextures)
                        if (tex != null) tex.hideFlags = HideFlags.HideAndDontSave;
                }
                osTmp.TryAddCharacters(WallFallbackWarmupChars, out _);
                if (osTmp.atlasTextures != null)
                {
                    foreach (Texture2D tex in osTmp.atlasTextures)
                        if (tex != null) tex.hideFlags = HideFlags.HideAndDontSave;
                }
                s_wallOsFallbackFont = osTmp;
            }
            var fallbackChain = new System.Collections.Generic.List<TMP_FontAsset> { primary };
            if (primary.fallbackFontAssetTable != null)
            {
                foreach (TMP_FontAsset? existing in primary.fallbackFontAssetTable)
                    if (existing != null && !fallbackChain.Contains(existing)) fallbackChain.Add(existing);
            }
            s_wallOsFallbackFont.fallbackFontAssetTable = fallbackChain;
            s_wallFontCache[primary] = s_wallOsFallbackFont;
            return s_wallOsFallbackFont;
        }

        private static TMP_FontAsset? CreateWallOsFallbackFont()
        {
            string? fontPath = FindWindowsWallFontPath();
            if (!string.IsNullOrEmpty(fontPath) && File.Exists(fontPath))
            {
                TMP_FontAsset? fileFont = TMP_FontAsset.CreateFontAsset(
                    fontPath, 0, 36, 4, GlyphRenderMode.SDFAA, 1024, 1024);
                if (fileFont != null) return fileFont;
            }

            Font? osFont = s_wallOsSourceFont != null
                ? s_wallOsSourceFont
                : Mahjong.Unity.UI.FontFallbackResolver.CreateWindowsSystemFont(WallFallbackWarmupChars, 36);
            if (osFont == null) return null;
            osFont.hideFlags = HideFlags.HideAndDontSave;
            s_wallOsSourceFont = osFont;
            return TMP_FontAsset.CreateFontAsset(osFont);
        }

        private static string? FindWindowsWallFontPath()
        {
            if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
                return null;
            string[] preferredNames = { "msyh.ttc", "msyhl.ttc", "msyhbd.ttc", "simhei.ttf", "simsun.ttc" };
            string[] osPaths = Font.GetPathsToOSFonts();
            foreach (string preferred in preferredNames)
            {
                foreach (string path in osPaths)
                {
                    if (!string.IsNullOrEmpty(path) &&
                        string.Equals(Path.GetFileName(path), preferred, StringComparison.OrdinalIgnoreCase) &&
                        File.Exists(path))
                        return path;
                }
                string fallbackWinPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), preferred);
                if (File.Exists(fallbackWinPath)) return fallbackWinPath;
            }
            return null;
        }

        private static TextMeshProUGUI MakeWallText(
            Transform parent, string name, string content, TMP_FontAsset? font,
            float fontSize, Color color, TextAlignmentOptions align,
            FontStyles style = FontStyles.Normal, float minSize = 9f, float maxSize = 20f)
        {
            var go = new GameObject(name);
            go.SetActive(false);
            go.AddComponent<RectTransform>();
            go.transform.SetParent(parent, false);
            var text = go.AddComponent<TextMeshProUGUI>();
            if (font != null) text.font = font;
            text.text = content;
            text.fontSize = fontSize;
            text.fontStyle = style;
            text.color = color;
            text.alignment = align;
            text.enableAutoSizing = true;
            text.fontSizeMin = minSize;
            text.fontSizeMax = maxSize;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Overflow;
            text.raycastTarget = false;
            go.SetActive(true);
            return text;
        }

        private static Button MakeWallButton(
            Transform parent, string name, string label, TMP_FontAsset? font,
            float fontSize = 15f, Color? textColor = null, Color? bgColor = null)
        {
            var go = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
            go.transform.SetParent(parent, false);
            Image bg = go.GetComponent<Image>();
            bg.color = bgColor ?? new Color(.10f, .27f, .34f, 1f);
            var btn = go.GetComponent<Button>();
            btn.transition = Selectable.Transition.None;
            btn.navigation = new Navigation { mode = Navigation.Mode.None };
            go.AddComponent<UiPointerLifecycleTrigger>();

            var textGo = new GameObject("Label");
            textGo.SetActive(false);
            textGo.AddComponent<RectTransform>();
            textGo.transform.SetParent(go.transform, false);
            Stretch((RectTransform)textGo.transform);
            var text = textGo.AddComponent<TextMeshProUGUI>();
            if (font != null) text.font = font;
            text.text = label;
            text.fontSize = fontSize;
            text.color = textColor ?? Color.white;
            text.alignment = TextAlignmentOptions.Center;
            text.enableAutoSizing = true;
            text.fontSizeMin = 8f;
            text.fontSizeMax = Math.Max(14f, fontSize + 2f);
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Overflow;
            text.raycastTarget = false;
            textGo.SetActive(true);
            return btn;
        }

        private static void PlacePanelRect(RectTransform rect, float x, float y, float w, float h)
        {
            Rect norm = V3WallGridGraphic.PanelNormalizedRect(x, y, w, h);
            PlaceWallRect(rect, norm.min, norm.max);
        }

        private static void PlaceWallRect(RectTransform rect, Vector2 min, Vector2 max)
        {
            rect.anchorMin = min;
            rect.anchorMax = max;
            rect.offsetMin = rect.offsetMax = Vector2.zero;
        }

        public void ToggleWall()
        {
            if (_currentState == null || (!_currentState.HasLocalWallPositions && !_currentState.HasWallOffer) || _wallPanel == null) return;
            if (IsWallOpen) { CloseWall(); return; }
            if (HasActiveMotion) FastForwardMotion();
            CloseOpponentBubble();
            ShowWallPanel(animate: _motionMode == V3MotionMode.Normal);
            SyncWall(_currentState);
            WallVisibilityChanged?.Invoke(true);
        }

        public void CloseWall() => CloseWallCore(true);

        private void CloseWallCore(bool cancelMotion)
        {
            CancelWallDrag();
            bool wasOpen = IsWallOpen;
            bool dismissing = _wallCloseStart >= 0f;
            _wallOpenStart = -1f;
            _wallCloseStart = -1f;
            if (_wallPanel != null) ((RectTransform)_wallPanel.transform).anchoredPosition = Vector2.zero;
            if (_wallPassiveGroup != null) { _wallPassiveGroup.alpha = 1f; _wallPassiveGroup.blocksRaycasts = true; _wallPassiveGroup.interactable = true; }
            if (_wallBackdrop != null) { _wallBackdrop.raycastTarget = true; _wallBackdrop.gameObject.SetActive(false); }
            if (_motionSiblingBeforeWall >= 0 && _motionGraphic != null)
            { _motionGraphic.transform.SetSiblingIndex(_motionSiblingBeforeWall); _motionSiblingBeforeWall = -1; }
            if (_wallGrid != null) { _wallGrid.HiddenKind = 0; _wallGrid.HiddenIndex = -1; _wallGrid.SetVerticesDirty(); }
            if (_wallPanel != null) _wallPanel.SetActive(false);
            RefreshTenpaiVisibility();
            SyncWallTogglePlacement(open: false);
            _wallPressedKey = string.Empty;
            _wallActionPressed = string.Empty;
            _wallActionContextPressed = string.Empty;
            _wallTogglePressedKey = string.Empty;
            _wallActionRevision++;
            _wallToggleGeneration++;
            if (wasOpen) WallVisibilityChanged?.Invoke(false);
            if (cancelMotion && dismissing && HasActiveMotion) FastForwardMotion();
        }

        private void ShowWallPanel(bool animate)
        {
            if (_wallPanel == null) return;
            _wallCloseStart = -1f;
            _wallActionPressed = string.Empty;
            _wallActionContextPressed = string.Empty;
            _wallTogglePressedKey = string.Empty;
            _wallActionRevision++;
            _wallToggleGeneration++;
            _wallPanel.SetActive(true);
            RefreshTenpaiVisibility();
            SyncWallTogglePlacement(open: true);
            if (_wallBackdrop != null) { _wallBackdrop.gameObject.SetActive(true); _wallBackdrop.raycastTarget = true; }
            if (animate && _motionMode == V3MotionMode.Normal)
            {
                _wallOpenStart = Time.realtimeSinceStartup;
                TickWallReveal();
            }
            else
            {
                FinishWallRevealImmediate();
            }
        }

        private void FinishWallRevealImmediate()
        {
            _wallOpenStart = -1f;
            if (_wallPanel != null) ((RectTransform)_wallPanel.transform).anchoredPosition = Vector2.zero;
            if (_wallToggle != null) ((RectTransform)_wallToggle.transform).anchoredPosition = Vector2.zero;
            if (_wallPassiveGroup != null && _wallCloseStart < 0f) _wallPassiveGroup.alpha = 1f;
        }

        private void TickWallReveal()
        {
            if (_wallOpenStart < 0f || _wallPanel == null || _wallPassiveGroup == null) return;
            if (_motionMode != V3MotionMode.Normal) { FinishWallRevealImmediate(); return; }
            float t = Mathf.Clamp01((Time.realtimeSinceStartup - _wallOpenStart) / .14f);
            float inv = 1f - t;
            float slide = 24f * inv * inv * inv;
            ((RectTransform)_wallPanel.transform).anchoredPosition = new Vector2(0f, slide);
            if (_wallToggle != null && IsWallOpen) ((RectTransform)_wallToggle.transform).anchoredPosition = new Vector2(0f, slide);
            _wallPassiveGroup.alpha = Mathf.Lerp(0.35f, 1f, t);
            if (t >= 1f) FinishWallRevealImmediate();
        }

        public bool HoldWallForConfirmedExchange()
        {
            if (!IsWallOpen || _wallPassiveGroup == null) return false;
            FinishWallRevealImmediate();
            _wallPassiveGroup.blocksRaycasts = false;
            _wallPassiveGroup.interactable = false;
            if (_wallToggle != null) _wallToggle.interactable = false;
            if (_wallBackdrop != null) _wallBackdrop.raycastTarget = false;
            return true;
        }

        private void SyncWallTogglePlacement(bool open)
        {
            if (_wallToggle == null) return;
            _wallToggle.interactable = true;
            var rt = (RectTransform)_wallToggle.transform;
            if (_wallTab != null) _wallTab.gameObject.SetActive(!open);
            var label = _wallToggleLabel;
            if (label != null)
            {
                label.text = open ? "收起   W" : "牌山预览   W";
                label.color = open ? Color.white : new Color32(255, 221, 148, 255);
                float inset = open ? 0f : 32f / V3WallTabGraphic.TabWidth;
                PlaceWallRect(label.rectTransform, new Vector2(inset, 0f), new Vector2(1f - inset, 1f));
            }
            if (open)
            {
                PlaceWallRect(rt,
                    new Vector2(1105f / V3WallGridGraphic.DesignWidth, 1f - 64f / V3WallGridGraphic.DesignHeight),
                    new Vector2(1213f / V3WallGridGraphic.DesignWidth, 1f - 26f / V3WallGridGraphic.DesignHeight));
                if (_wallCloseButton != null) _wallCloseButton.gameObject.SetActive(false);
            }
            else
            {
                const float halfWidth = V3WallTabGraphic.TabWidth / (2f * V3WallGridGraphic.DesignWidth);
                const float top = 1f - V3WallTabGraphic.TabTop / V3WallGridGraphic.DesignHeight;
                PlaceWallRect(rt,
                    new Vector2(.5f - halfWidth, top - V3WallTabGraphic.TabHeight / V3WallGridGraphic.DesignHeight),
                    new Vector2(.5f + halfWidth, top));
                if (_wallCloseButton != null) _wallCloseButton.gameObject.SetActive(true);
            }
        }

        public void BeginWallDismiss(int kind, int index)
        {
            if (!IsWallOpen || _wallPassiveGroup == null) return;
            FinishWallRevealImmediate();
            if (_wallGrid != null) { _wallGrid.HiddenKind = kind; _wallGrid.HiddenIndex = index; _wallGrid.SetVerticesDirty(); }
            if (_wallBackdrop != null) { _wallBackdrop.raycastTarget = false; _wallBackdrop.gameObject.SetActive(false); }
            _wallCloseStart = Time.realtimeSinceStartup;
            if (_motionGraphic != null)
            {
                _motionSiblingBeforeWall = _motionGraphic.transform.GetSiblingIndex();
                _motionGraphic.transform.SetAsLastSibling();
            }
        }

        private void TickWallDismiss()
        {
            if (_wallCloseStart < 0f || _wallPassiveGroup == null) return;
            float t = Mathf.Clamp01((Time.realtimeSinceStartup - _wallCloseStart) / .24f);
            _wallPassiveGroup.alpha = 1f - t;
            if (t >= 1f) CloseWallCore(false);
        }

        public bool OpenWallAt(int kind, int index)
        {
            if (_currentState == null || (!_currentState.HasLocalWallPositions && !_currentState.HasWallOffer) || _wallPanel == null) return false;
            bool located = false;
            foreach (V3WallSlot slot in _currentState.WallSlots)
                if (slot.Kind == kind && slot.Index == index && slot.Occupied && slot.Selectable)
                { _wallPage = slot.Page; located = true; break; }
            CloseOpponentBubble();
            bool wasOpen = IsWallOpen;
            ShowWallPanel(animate: !wasOpen && _motionMode == V3MotionMode.Normal);
            SyncWall(_currentState);
            if (!wasOpen) WallVisibilityChanged?.Invoke(true);
            return _currentState.HasLocalWallPositions && located;
        }

        public void SetWallOfferStatus(bool active, string text, bool canConfirm, bool canKeep)
        {
            if (_wallOfferActive != active || _wallCanConfirm != canConfirm || _wallCanKeep != canKeep) _wallActionRevision++;
            _wallOfferActive = active;
            _wallCanConfirm = canConfirm;
            _wallCanKeep = canKeep;
            if (!active) CancelWallDrag();
            if (_wallOfferText != null) _wallOfferText.text = active ? text : string.Empty;
            if (_wallConfirm != null) _wallConfirm.interactable = active && canConfirm;
            if (_wallKeep != null) _wallKeep.interactable = active && canKeep;
            SyncWallActions(_currentState);
            SyncBackdropLayout();
            SyncHeaderAndGridState(_currentState);
        }

        private void SyncBackdropLayout()
        {
            if (_wallBackdrop == null) return;
            var rt = (RectTransform)_wallBackdrop.transform;
            if (_wallOfferActive)
                PlaceWallRect(rt, new Vector2(0f, 1f - 565f / V3WallGridGraphic.DesignHeight), Vector2.one);
            else
                PlaceWallRect(rt, Vector2.zero, Vector2.one);
            _wallBackdrop.Swapping = _wallOfferActive;
            _wallBackdrop.SetVerticesDirty();
        }

        private void SyncWallActions(V3TableRenderState? state)
        {
            _wallModeButton?.gameObject.SetActive(!_wallOfferActive);
            _wallDirectionHintText?.gameObject.SetActive(!_wallOfferActive);
            _wallOfferText?.gameObject.SetActive(_wallOfferActive);
            _wallKeep?.gameObject.SetActive(_wallOfferActive);
            if (_wallConfirm == null) return;
            if (_wallOfferActive && _wallCanConfirm && _dragSlot < 0 && state != null)
            {
                foreach (var slot in state.WallSlots)
                {
                    if (!slot.Selected || !slot.Selectable || !slot.Occupied || (slot.Kind == 1 && slot.Page != _wallPage)) continue;
                    Rect cell = slot.Kind == 1 ? V3WallGridGraphic.LiveCell(slot.Column, slot.Row)
                        : V3WallGridGraphic.SpecialCell(slot.Kind == 2 ? slot.Index : 14 + slot.Index);
                    // Overlap the bottom edge of this tile without covering adjacent hit targets.
                    Vector2 center = new Vector2(cell.center.x, cell.yMin);
                    Vector2 half = new Vector2(17f / V3WallGridGraphic.PanelWidth, 13f / V3WallGridGraphic.PanelHeight);
                    PlaceWallRect((RectTransform)_wallConfirm.transform, center - half, center + half);
                    _wallConfirm.gameObject.SetActive(true);
                    return;
                }
            }
            _wallConfirm.gameObject.SetActive(false);
        }

        private static void SetWallButtonTextTint(Button? btn, bool interactable)
        {
            if (btn == null) return;
            var txt = btn.GetComponentInChildren<TextMeshProUGUI>();
            if (txt != null) txt.color = interactable ? Color.white : new Color(0.55f, 0.65f, 0.75f, 0.7f);
        }

        private void SyncHeaderAndGridState(V3TableRenderState? state)
        {
            bool hasDrawOrder = state != null && state.WallRowSeat(0) >= 0;
            if (_wallHintText != null)
            {
                if (_wallOfferActive)
                {
                    _wallHintText.text = state?.HasLocalWallPositions == true
                        ? "拖到青框松开即换，或点选两张牌再按「换」"
                        : "正在同步牌山定位，可放弃换牌";
                }
                else if (state != null)
                {
                    _wallHintText.text = hasDrawOrder
                        ? $"未来摸牌顺序  /  {state.RoundName}  ·  {state.WallDrawHint}"
                        : $"{state.RoundName}  ·  摸牌顺序未知（仅按步序展示）";
                }
                else _wallHintText.text = string.Empty;
            }
            if (_wallLegendTargetText != null)
            {
                bool showTargetLegend = _wallOfferActive || hasDrawOrder;
                _wallLegendTargetText.gameObject.SetActive(showTargetLegend);
                if (showTargetLegend)
                    _wallLegendTargetText.text = _wallOfferActive ? "可选目标" : "本家摸牌";
            }
            bool modeInteractable = !_wallOfferActive && state != null && state.WallCanModeAction;
            if (_wallModeButton != null) _wallModeButton.interactable = modeInteractable;
            if (_wallModeText != null)
            {
                _wallModeText.text = _wallOfferActive
                    ? "换牌选择"
                    : (state != null && !string.IsNullOrEmpty(state.WallModeActionLabel) ? state.WallModeActionLabel : "暂不可换");
                _wallModeText.color = (_wallOfferActive || modeInteractable) ? Color.white : new Color(0.55f, 0.65f, 0.75f, 0.7f);
            }
            if (_wallDirectionHintText != null)
            {
                _wallDirectionHintText.text = hasDrawOrder
                    ? "每列从上往下摸牌，鸣牌后顺序可能改变"
                    : "每列从上往下按摸牌步序排列；当前阶段未确认摸牌者，鸣牌后顺序可能改变";
            }
            if (_wallGrid != null)
            {
                _wallGrid.ShowOfferMode = _wallOfferActive;
                _wallGrid.ModeInteractable = _wallOfferActive || modeInteractable;
                _wallGrid.SetVerticesDirty();
            }
        }

        private void SyncWall(V3TableRenderState? state)
        {
            bool available = state != null && (state.HasLocalWallPositions || state.HasWallOffer);
            string actionKey = state == null
                ? string.Empty
                : string.Concat(
                    state.WallAuthorityKey, "|",
                    state.WallSnapshotKey, "|",
                    state.WallOfferId, "|",
                    state.WallSelectionKey, "|",
                    state.HasWallOffer ? "1" : "0", "|",
                    state.WallCanModeAction ? "1" : "0", "|",
                    state.WallModeActionLabel);
            if (!string.Equals(_wallActionKey, actionKey, StringComparison.Ordinal)) { _wallActionKey = actionKey; _wallActionRevision++; }
            if (_wallToggle != null) _wallToggle.gameObject.SetActive(available);
            if (_wallIndicatorToggle != null) _wallIndicatorToggle.gameObject.SetActive(available);
            if (!available)
            {
                CloseWall();
                if (_wallGrid != null) { _wallGrid.State = null; _wallGrid.SetVerticesDirty(); }
                return;
            }

            int span = Math.Max(0, state!.WallSpan);
            int pageCount = Math.Max(1, (span + WallCellsPerPage - 1) / WallCellsPerPage);
            _wallPage = Math.Max(0, Math.Min(_wallPage, pageCount - 1));
            if (_wallPageText != null) _wallPageText.text = $"{_wallPage + 1} / {pageCount}";
            bool prevInteractable = _wallPage > 0;
            bool nextInteractable = _wallPage + 1 < pageCount;
            if (_wallPrevious != null)
            {
                _wallPrevious.gameObject.SetActive(pageCount > 1);
                _wallPrevious.interactable = prevInteractable;
                SetWallButtonTextTint(_wallPrevious, prevInteractable);
            }
            if (_wallNext != null)
            {
                _wallNext.gameObject.SetActive(pageCount > 1);
                _wallNext.interactable = nextInteractable;
                SetWallButtonTextTint(_wallNext, nextInteractable);
            }

            if (_wallLeftRiichiText != null) _wallLeftRiichiText.text = $"×{state.RiichiSticks}";
            if (_wallLeftHonbaText != null) _wallLeftHonbaText.text = $"×{state.Honba}";

            for (int row = 0; row < WallRows; row++)
            {
                int seat = state.WallRowSeat(row);
                Color color = seat < 0 ? WallSoftColor : seat == 0 ? WallAquaColor : Color.white;
                TextMeshProUGUI? badge = _wallRowBadges[row];
                TextMeshProUGUI? rowName = _wallRowNames[row];
                if (badge != null) { badge.text = (row + 1).ToString(); badge.color = color; }
                if (rowName != null) { rowName.text = state.WallRowLabel(row); rowName.color = color; }
            }

            var colHasSlot = new bool[WallColumnsPerPage];
            foreach (V3WallSlot slot in state.WallSlots)
            {
                if (slot.Kind == 1 && slot.Page == _wallPage && slot.Column >= 0 && slot.Column < WallColumnsPerPage)
                    colHasSlot[slot.Column] = true;
            }
            for (int col = 0; col < WallColumnsPerPage; col++)
            {
                TextMeshProUGUI? turnHdr = _wallTurnHeaders[col];
                if (turnHdr == null) continue;
                bool activeCol = colHasSlot[col];
                turnHdr.gameObject.SetActive(activeCol);
                if (activeCol)
                {
                    int turn = _wallPage * WallColumnsPerPage + col + 1;
                    turnHdr.text = $"第{turn}巡";
                    turnHdr.color = (_wallPage == 0 && col == 0) ? WallGoldColor : WallSoftColor;
                }
            }

            if (_wallGrid != null)
            {
                _wallGrid.State = state;
                _wallGrid.Page = _wallPage;
                _wallGrid.PreviousInteractable = prevInteractable;
                _wallGrid.NextInteractable = nextInteractable;
            }

            for (int i = 0; i < WallCellsPerPage; i++)
            {
                V3WallSlot? slot = FindWallCell(state, _wallPage, i);
                if (_wallCellButtons[i] == null) continue;
                _wallCellButtons[i]!.gameObject.SetActive(slot != null && slot.Occupied);
                _wallCellButtons[i]!.interactable = slot != null && slot.Selectable;
            }
            for (int i = 0; i < _wallSpecialButtons.Length; i++)
            {
                int kind = i < 14 ? 2 : 3;
                int index = i < 14 ? i : i - 14;
                V3WallSlot? slot = FindSpecial(state, kind, index);
                Button? button = _wallSpecialButtons[i];
                if (button == null) continue;
                button.gameObject.SetActive(slot != null);
                button.interactable = slot != null && slot.Selectable;
            }

            if (_dragSlot >= 0 && !SameWallPress(_dragSlot)) CancelWallDrag();
            SyncWallActions(state);
            SyncBackdropLayout();
            SyncHeaderAndGridState(state);
        }

        private static V3WallSlot? FindWallCell(V3TableRenderState? state, int page, int cell)
        {
            if (state == null) return null;
            foreach (V3WallSlot slot in state.WallSlots)
                if (slot.Kind == 1 && slot.Page == page && slot.Column * 4 + slot.Row == cell) return slot;
            return null;
        }

        private V3WallDragGraphic? _wallDragGraphic;
        private int _dragSlot = -1;
        private int _dragPointer;
        private int _dragPage;
        private uint _dragTileId;
        private long _dragGeneration;
        private long _dragRevision;

        private void PressOwnSlot(int slot, PointerEventData data)
        {
            var input = UiInputLifecycle.Instance;
            if (_dragSlot >= 0) { CancelWallDrag(); return; }
            if (input.IsArmed && input.PrimaryPointerId != data.pointerId) return;
            OwnTileSlotPointerDown?.Invoke(slot);
            _dragRevision = -1;
            if (!CanDragSlot(slot)) return;
            _dragRevision = _wallActionRevision;
            _dragPage = _wallPage;
            _dragTileId = _currentState!.HandTileIds[slot];
            _dragGeneration = input.PressGeneration;
            _dragPointer = data.pointerId;
        }

        private bool CanDragSlot(int slot) =>
            IsWallInteractive && _wallOfferActive && _currentState != null &&
            _currentState.IsPrivateAuthorized && _currentState.HasWallOffer && _currentState.HasLocalWallPositions &&
            slot >= 0 && slot < _currentState.Hand.Count && slot < _currentState.HandTileIds.Count &&
            slot < _currentState.HandDisabled.Count && !_currentState.HandDisabled[slot] &&
            _currentState.HandTileIds[slot] != _currentState.DrawnTileId;

        private bool SameWallPress(int slot) =>
            CanDragSlot(slot) && UiInputLifecycle.Instance.AcceptingInput &&
            _dragGeneration == UiInputLifecycle.Instance.PressGeneration && _dragRevision == _wallActionRevision &&
            _dragPage == _wallPage && _currentState!.HandTileIds[slot] == _dragTileId;

        private void BeginWallDrag(int slot, PointerEventData data)
        {
            var input = UiInputLifecycle.Instance;
            if (data.button != PointerEventData.InputButton.Left || _wallDragGraphic == null || _dragSlot >= 0 ||
                !input.IsArmed || input.PrimaryPointerId != data.pointerId || _dragPointer != data.pointerId ||
                !SameWallPress(slot)) return;

            // Claim this press before the generic click-distance guard runs. A drag can never discard.
            data.eligibleForClick = false;
            input.CancelArm();
            _dragGeneration = input.PressGeneration;
            _dragSlot = slot;
            _wallDragGraphic.State = _currentState;
            _wallDragGraphic.Slot = slot;
            _wallDragGraphic.transform.SetAsLastSibling();
            _wallDragGraphic.gameObject.SetActive(true);
            SetWallDragVisuals(slot);
            MoveWallDrag(slot, data);
        }

        private void SetWallDragVisuals(int slot)
        {
            if (_graphic != null) { _graphic.WallDragSlot = slot; _graphic.SetVerticesDirty(); }
            if (_handGraphic != null) { _handGraphic.WallDragSlot = slot; _handGraphic.SetVerticesDirty(); }
            if (_wallGrid != null)
            {
                _wallGrid.Dragging = slot >= 0;
                _wallGrid.Hovered = null;
                _wallGrid.SetVerticesDirty();
            }
            SyncOwnHandSlots(_currentState);
            SyncWallActions(_currentState);
        }

        private V3WallSlot? WallDropTarget(PointerEventData data)
        {
            // Only accept the topmost raycast, so a modal or a disabled tile blocks the drop.
            GameObject hit = data.pointerCurrentRaycast.gameObject;
            if (hit == null || _currentState == null) return null;
            V3WallSlot? target = null;
            for (int i = 0; i < _wallCellButtons.Length; i++)
                if (_wallCellButtons[i]?.gameObject == hit) { target = FindWallCell(_currentState, _wallPage, i); break; }
            for (int i = 0; i < _wallSpecialButtons.Length && target == null; i++)
                if (_wallSpecialButtons[i]?.gameObject == hit)
                    target = FindSpecial(_currentState, i < 14 ? 2 : 3, i < 14 ? i : i - 14);
            return target != null && target.Occupied && target.Selectable && !string.IsNullOrEmpty(target.CandidateId)
                ? target : null;
        }

        private void MoveWallDrag(int slot, PointerEventData data)
        {
            if (_dragSlot != slot || data.pointerId != _dragPointer || _wallDragGraphic == null || _wallGrid == null) return;
            if (!SameWallPress(slot)) { CancelWallDrag(); return; }
            var target = WallDropTarget(data);
            if (_wallGrid.Hovered != target)
            {
                _wallGrid.Hovered = target;
                _wallGrid.SetVerticesDirty();
            }
            var root = (RectTransform)transform;
            if (RectTransformUtility.ScreenPointToLocalPointInRectangle(root, data.position, data.pressEventCamera, out var point))
            {
                // Offset the carried tile so both the highlighted target and its mark stay visible.
                var offset = target == null ? new Vector2(0, 14f) : new Vector2(51f, 19f);
                _wallDragGraphic.rectTransform.localPosition = point + Vector2.Scale(offset,
                    new Vector2(root.rect.width / 1280f, root.rect.height / 720f));
            }
        }

        private void EndWallDrag(int slot, PointerEventData data)
        {
            if (_dragSlot != slot || _dragPointer != data.pointerId) return;
            var target = SameWallPress(slot) && data.button == PointerEventData.InputButton.Left ? WallDropTarget(data) : null;
            CancelWallDrag();
            if (target != null) WallTileDropped?.Invoke(slot, _dragTileId, target);
        }

        private void CancelWallDrag()
        {
            if (_dragSlot < 0) return;
            _dragSlot = -1;
            if (_wallDragGraphic != null)
            {
                _wallDragGraphic.gameObject.SetActive(false);
                _wallDragGraphic.State = null;
            }
            SetWallDragVisuals(-1);
        }

        private void TickWallInput()
        {
            if (_dragSlot >= 0 && !SameWallPress(_dragSlot)) CancelWallDrag();
            if (!IsWallInteractive || !_wallOfferActive || !UiInputLifecycle.Instance.AcceptingInput ||
                UnityEngine.InputSystem.Mouse.current?.rightButton.wasPressedThisFrame != true) return;
            CancelWallDrag();
            UiInputLifecycle.Instance.CancelArm();
            WallClearSelectionRequested?.Invoke();
        }

        private void OnWallCellClicked(int cell)
        {
            if (_currentState == null || !IsWallOpen) return;
            V3WallSlot? slot = FindWallCell(_currentState, _wallPage, cell);
            if (slot != null && slot.Selectable && ConsumeWallPointer(slot)) WallSlotClicked?.Invoke(slot.Kind, slot.Index, slot.CandidateId);
        }

        private static V3WallSlot? FindSpecial(V3TableRenderState? state, int kind, int index)
        {
            if (state == null) return null;
            foreach (V3WallSlot slot in state.WallSlots)
                if (slot.Kind == kind && slot.Index == index) return slot;
            return null;
        }

        private void OnWallSpecialClicked(int cell)
        {
            if (_currentState == null || !IsWallOpen) return;
            V3WallSlot? slot = FindSpecial(_currentState, cell < 14 ? 2 : 3, cell < 14 ? cell : cell - 14);
            if (slot != null && slot.Selectable && ConsumeWallPointer(slot)) WallSlotClicked?.Invoke(slot.Kind, slot.Index, slot.CandidateId);
        }

        private string WallPointerKey(V3WallSlot? slot) => slot == null || !slot.Selectable || _currentState == null
            ? string.Empty
            : _currentState.WallAuthorityKey + "|" + _currentState.WallSnapshotKey + "|" + _currentState.WallOfferId + "|" + slot.Kind + "|" + slot.Index + "|" + slot.CandidateId + "|" +
              (slot.CandidateTileId.HasValue ? slot.CandidateTileId.Value.ToString() : "?");

        private void CaptureWallPointer(V3WallSlot? slot) => _wallPressedKey = WallPointerKey(slot);

        private bool ConsumeWallPointer(V3WallSlot slot)
        {
            string key = WallPointerKey(slot);
            bool valid = key.Length > 0 && string.Equals(_wallPressedKey, key, StringComparison.Ordinal);
            _wallPressedKey = string.Empty;
            return valid;
        }

        private string BuildWallActionContext(string action)
        {
            if (_currentState == null || !IsWallOpen) return string.Empty;
            bool valid = action switch
            {
                "confirm" => _wallOfferActive && _wallCanConfirm,
                "keep" => _wallOfferActive && _wallCanKeep,
                "mode" => !_wallOfferActive && _currentState.WallCanModeAction && (_wallModeButton?.interactable == true),
                _ => false
            };
            if (!valid) return string.Empty;
            return string.Concat(
                action, "|",
                _currentState.WallAuthorityKey, "|",
                _currentState.WallSnapshotKey, "|",
                _currentState.WallOfferId, "|",
                _currentState.WallSelectionKey, "|",
                _currentState.HasWallOffer ? "1" : "0", "|",
                _currentState.WallCanModeAction ? "1" : "0", "|",
                _currentState.WallModeActionLabel, "|",
                _wallOfferActive ? "1" : "0", "|",
                _wallCanKeep ? "1" : "0", "|",
                _wallCanConfirm ? "1" : "0");
        }

        private void CaptureWallAction(string action)
        {
            string context = BuildWallActionContext(action);
            _wallActionPressed = context.Length > 0 ? action : string.Empty;
            _wallActionContextPressed = context;
            _wallPressedRevision = _wallActionRevision;
        }

        private bool ConsumeWallAction(string action)
        {
            string context = BuildWallActionContext(action);
            bool valid = context.Length > 0 &&
                _wallPressedRevision == _wallActionRevision &&
                string.Equals(_wallActionPressed, action, StringComparison.Ordinal) &&
                string.Equals(_wallActionContextPressed, context, StringComparison.Ordinal);
            _wallActionPressed = string.Empty;
            _wallActionContextPressed = string.Empty;
            return valid;
        }

        private string BuildWallToggleContext(string source)
        {
            if (_currentState == null || (!_currentState.HasLocalWallPositions && !_currentState.HasWallOffer))
                return string.Empty;
            if ((string.Equals(source, "close", StringComparison.Ordinal) || string.Equals(source, "backdrop", StringComparison.Ordinal)) && !IsWallOpen)
                return string.Empty;
            return string.Concat(
                source, "|",
                IsWallOpen ? "open" : "closed", "|",
                _currentState.WallAuthorityKey, "|",
                _currentState.WallSnapshotKey, "|",
                _currentState.WallOfferId, "|",
                _wallOfferActive ? "1" : "0");
        }

        private void CaptureWallToggle(string source)
        {
            _wallTogglePressedKey = BuildWallToggleContext(source);
            _wallTogglePressedGeneration = _wallToggleGeneration;
        }

        private bool ConsumeWallToggle(string source)
        {
            string key = BuildWallToggleContext(source);
            bool valid = key.Length > 0 &&
                _wallTogglePressedGeneration == _wallToggleGeneration &&
                string.Equals(_wallTogglePressedKey, key, StringComparison.Ordinal);
            _wallTogglePressedKey = string.Empty;
            return valid;
        }

        private sealed class V3WallPointer : MonoBehaviour, IPointerDownHandler
        {
            public Action? Pressed;
            public void OnPointerDown(PointerEventData eventData) => Pressed?.Invoke();
        }
    }
}
