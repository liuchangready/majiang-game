#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using Mahjong.Client;
using Mahjong.Contracts.Wire;
using Mahjong.Unity.UI;
using Mahjong.Unity.UI.Session;

namespace Mahjong.Unity.Spectator
{
    public sealed class SettlementPresenter : MonoBehaviour
    {
        private const double AutoContinueSeconds = 5;
        private const double FourWindsNoticeSeconds = 1.5;
        [SerializeField] private TextMeshProUGUI? _titleText;
        [SerializeField] private TextMeshProUGUI? _roundInfoText;
        [SerializeField] private TextMeshProUGUI? _winSummaryText;
        [SerializeField] private TextMeshProUGUI? _yakuListText;
        [SerializeField] private TextMeshProUGUI? _scoreBreakdownText;
        [SerializeField] private TextMeshProUGUI? _paymentsText;
        [SerializeField] private TextMeshProUGUI? _newScoresText;
        [SerializeField] private GameObject? _matchSummaryRoot;
        [SerializeField] private TextMeshProUGUI? _matchRankingsText;
        [SerializeField] private PrivateLedgerPresenter? _privateLedger;
        [SerializeField] private ConnectionBannerPresenter? _connectionBanner;
        [SerializeField] private GameObject? _incompatibleBannerRoot;
        [SerializeField] private TextMeshProUGUI? _incompatibleBannerText;
        [SerializeField] private Button? _backButton;
        private Button? _restartButton;
        private bool _localLiteMode;
        private bool _restarting;
        private bool _returningToMenu;
        private ILocalLiteOpeningPreparation? _activePreparation;
        private string? _countdownRoundId;
        private double _continueAt = double.PositiveInfinity;

        private IAppNavigation? _navigation;
        private ISessionView? _sessionView;
        private long _lastGeneration = -1;
        private string? _lastLiteSettlementRound;
        private readonly FocusRouter _focusRouter = new FocusRouter();

        public TextMeshProUGUI? TitleText => _titleText;
        public TextMeshProUGUI? RoundInfoText => _roundInfoText;
        public TextMeshProUGUI? WinSummaryText => _winSummaryText;
        public TextMeshProUGUI? YakuListText => _yakuListText;
        public TextMeshProUGUI? ScoreBreakdownText => _scoreBreakdownText;
        public TextMeshProUGUI? PaymentsText => _paymentsText;
        public TextMeshProUGUI? NewScoresText => _newScoresText;
        public string? CurrentRoundInfoSummary => _roundInfoText != null ? _roundInfoText.text : null;
        public string? CurrentPaymentsSummary => _paymentsText != null ? _paymentsText.text : null;
        public string? CurrentNewScoresSummary => _newScoresText != null ? _newScoresText.text : null;
        public GameObject? MatchSummaryRoot => _matchSummaryRoot;
        public TextMeshProUGUI? MatchRankingsText => _matchRankingsText;
        public PrivateLedgerPresenter? PrivateLedger => _privateLedger;
        public ConnectionBannerPresenter? ConnectionBanner => _connectionBanner;
        public GameObject? IncompatibleBannerRoot => _incompatibleBannerRoot;
        public TextMeshProUGUI? IncompatibleBannerText => _incompatibleBannerText;
        public Button? BackButton => _backButton;

        public void Configure(
            TextMeshProUGUI? titleText = null,
            TextMeshProUGUI? roundInfoText = null,
            TextMeshProUGUI? winSummaryText = null,
            TextMeshProUGUI? yakuListText = null,
            TextMeshProUGUI? scoreBreakdownText = null,
            TextMeshProUGUI? paymentsText = null,
            TextMeshProUGUI? newScoresText = null,
            GameObject? matchSummaryRoot = null,
            TextMeshProUGUI? matchRankingsText = null,
            PrivateLedgerPresenter? privateLedger = null,
            ConnectionBannerPresenter? connectionBanner = null,
            GameObject? incompatibleBannerRoot = null,
            TextMeshProUGUI? incompatibleBannerText = null,
            Button? backButton = null)
        {
            if (titleText != null) _titleText = titleText;
            if (roundInfoText != null) _roundInfoText = roundInfoText;
            if (winSummaryText != null) _winSummaryText = winSummaryText;
            if (yakuListText != null) _yakuListText = yakuListText;
            if (scoreBreakdownText != null) _scoreBreakdownText = scoreBreakdownText;
            if (paymentsText != null) _paymentsText = paymentsText;
            if (newScoresText != null) _newScoresText = newScoresText;
            if (matchSummaryRoot != null) _matchSummaryRoot = matchSummaryRoot;
            if (matchRankingsText != null) _matchRankingsText = matchRankingsText;
            if (privateLedger != null) _privateLedger = privateLedger;
            if (connectionBanner != null) _connectionBanner = connectionBanner;
            if (incompatibleBannerRoot != null) _incompatibleBannerRoot = incompatibleBannerRoot;
            if (incompatibleBannerText != null) _incompatibleBannerText = incompatibleBannerText;
            if (backButton != null) _backButton = backButton;
        }

        public void Initialize(IAppNavigation navigation, ISessionView? sessionView = null)
        {
            _navigation = navigation;
            _localLiteMode = LocalLiteRunContext.Enabled;
            Rebind(sessionView);
        }

        public void Rebind(ISessionView? sessionView)
        {
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionChanged;
            }

            _sessionView = sessionView;
            _lastGeneration = -1;
            ClearDisplay();

            if (isActiveAndEnabled && _sessionView != null)
            {
                _sessionView.Changed += OnSessionChanged;
                UpdateSessionState(_sessionView.Current);
            }
        }

        private void OnEnable()
        {
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionChanged;
                _sessionView.Changed += OnSessionChanged;
                UpdateSessionState(_sessionView.Current);
            }
        }

        private void OnDisable()
        {
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionChanged;
            }
            ClearDisplay();
        }

        private void Start()
        {
            EnsurePointerLifecycleTrigger(_backButton);
            if (_localLiteMode && _backButton != null) ConfigureLiteActions();
            if (_sessionView != null) UpdateSessionState(_sessionView.Current);
            if (_backButton != null)
            {
                _backButton.onClick.AddListener(OnBackClicked);
            }

            var selectables = new List<Selectable>();
            if (_backButton != null) selectables.Add(_backButton);
            var canvas = GetComponentInParent<Canvas>();
            if (canvas != null)
            {
                foreach (var s in canvas.GetComponentsInChildren<Selectable>(true))
                {
                    if (!selectables.Contains(s)) selectables.Add(s);
                }
            }
            _focusRouter.RegisterSelectables(selectables);

            Button? defaultButton = _localLiteMode && _restartButton != null &&
                                    _restartButton.gameObject.activeInHierarchy && _countdownRoundId != null
                ? _restartButton : _backButton;
            if (defaultButton != null)
            {
                if (UnityEngine.EventSystems.EventSystem.current != null)
                {
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(defaultButton.gameObject);
                }
                else
                {
                    defaultButton.Select();
                }
            }
        }

        private void Update()
        {
            if (Time.realtimeSinceStartupAsDouble < _continueAt) return;
            _continueAt = double.PositiveInfinity;
            if ((_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress is { Finished: false })
                BeginNextRound();
        }

        private void OnDestroy()
        {
            if (_backButton != null)
            {
                _backButton.onClick.RemoveListener(OnBackClicked);
            }
            if (_restartButton != null)
            {
                _restartButton.onClick.RemoveListener(OnRestartClicked);
                Destroy(_restartButton.gameObject);
            }
            if (_sessionView != null)
            {
                _sessionView.Changed -= OnSessionChanged;
            }
        }

        private void OnSessionChanged(object? sender, SessionViewState state)
        {
            if (!ReferenceEquals(sender, _sessionView))
            {
                return;
            }
            if (!isActiveAndEnabled)
            {
                return;
            }
            UpdateSessionState(state);
        }

        public void UpdateSessionState(SessionViewState? state)
        {
            if (state == null)
            {
                ClearDisplay();
                return;
            }

            if (state.Generation < _lastGeneration && _lastGeneration != -1)
            {
                return;
            }
            _lastGeneration = state.Generation;

            if (_connectionBanner != null)
            {
                _connectionBanner.UpdateState(state);
            }

            bool isIncompatible = state.State == TableConnectionState.Faulted &&
                !string.IsNullOrEmpty(state.LastError) &&
                (state.LastError.Contains("version", StringComparison.OrdinalIgnoreCase) ||
                 state.LastError.Contains("protocol", StringComparison.OrdinalIgnoreCase) ||
                 state.LastError.Contains("incompat", StringComparison.OrdinalIgnoreCase));

            if (isIncompatible)
            {
                if (_incompatibleBannerRoot != null) _incompatibleBannerRoot.SetActive(true);
                if (_incompatibleBannerText != null) _incompatibleBannerText.text = $"[严重警告] 服务端协议版本不兼容 ({state.LastError})";
            }
            else
            {
                if (_incompatibleBannerRoot != null) _incompatibleBannerRoot.SetActive(false);
            }

            SettlementViewModel settlement = SettlementModelExtractor.Extract(state);
            UpdateDisplay(settlement);
            if (_localLiteMode && settlement.Round != null &&
                !string.Equals(_lastLiteSettlementRound, settlement.Round.RoundId, StringComparison.Ordinal))
            {
                _lastLiteSettlementRound = settlement.Round.RoundId;
                LocalLiteRunContext.RecordStage(LocalLiteRunContext.CurrentCaseId, "settlement");
            }
        }

        private void UpdateDisplay(SettlementViewModel model)
        {
            var round = model.Round;
            var match = model.Match;
            var ledger = model.Ledger;
            LocalLiteMatchProgress? liteMatch =
                (_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress;
            bool fourWinds = round?.DrawReason == "FOUR_WINDS";
            bool fastContinue = fourWinds && liteMatch is { Finished: false };

            if (_titleText != null)
            {
                string nextWindLabel = liteMatch?.RoundWind switch
                {
                    1 => "东",
                    2 => "南",
                    3 => "西",
                    4 => "北",
                    _ => "东"
                };
                _titleText.text = _localLiteMode
                    ? liteMatch == null ? "【单局结算】 G2 Local Lite"
                        : liteMatch.Finished ? "【整场结算】"
                        : fastContinue ? "四风连打，进入下一小局"
                        : "【本局结算】 下一局：" +
                          nextWindLabel +
                          (liteMatch.RoundNumber + 1) + "局（5 秒后继续）"
                    : match.IsFinished ? "【终局对局结算】" : "【本局结算】";
            }

            if (_localLiteMode && _restartButton != null && liteMatch != null)
            {
                bool canContinue = round != null && !string.IsNullOrEmpty(round.RoundId) && !liteMatch.Finished;
                _restartButton.gameObject.SetActive(canContinue);
                if (_backButton != null)
                {
                    RectTransform? backRt = _backButton.GetComponent<RectTransform>();
                    if (backRt != null)
                    {
                        backRt.anchoredPosition = canContinue ? new Vector2(-150f, -325f) : new Vector2(0f, -325f);
                    }
                }
                if (!canContinue)
                {
                    _continueAt = double.PositiveInfinity;
                }
                else if (!string.Equals(_countdownRoundId, round!.RoundId, StringComparison.Ordinal))
                {
                    _countdownRoundId = round.RoundId;
                    if (isActiveAndEnabled && !_returningToMenu && !_restarting && _activePreparation == null)
                        _continueAt = Time.realtimeSinceStartupAsDouble +
                            (fastContinue ? FourWindsNoticeSeconds : AutoContinueSeconds);
                }
            }

            // Round settlement
            if (round != null)
            {
                if (_roundInfoText != null)
                {
                    _roundInfoText.text = $"局: {round.RoundId} | 结果: {round.SummaryText}";
                }

                if (_winSummaryText != null)
                {
                    if (round.WinnerSeat >= 0)
                    {
                        string triggerInfo = round.LoserSeat >= 0 ? $" (放铳席位: {round.LoserSeat})" : "";
                        _winSummaryText.text = $"胜者席位: {round.WinnerSeat}{triggerInfo} | 得分: {round.Score}点 | {round.Han}番{round.Fu}符";
                    }
                    else if (!string.IsNullOrEmpty(round.DrawReason))
                    {
                        string reasonText = YakuTextMapper.GetDrawGameReasonLabel(round.DrawReason);
                        _winSummaryText.text = $"流局结算原因: {reasonText}";
                    }
                    else
                    {
                        _winSummaryText.text = "结算数据处理中...";
                    }
                }

                if (_yakuListText != null)
                {
                    bool hasLiteDora = _localLiteMode &&
                                       round.Breakdown != null &&
                                       (round.Breakdown.DoraCount > 0 ||
                                        (round.Breakdown.UraAuthorized && round.Breakdown.UraCount > 0));
                    if (round.Yaku.Count > 0 || hasLiteDora)
                    {
                        var sb = new StringBuilder("【役种列表】\n");
                        sb.AppendLine($"席位{round.WinnerSeat}:");
                        foreach (var y in round.Yaku)
                        {
                            sb.AppendLine($"  - {y.Label} ({y.Han}番)");
                        }
                        if (round.Breakdown != null && round.Breakdown.DoraCount > 0)
                        {
                            sb.AppendLine($"  - 宝牌 ({round.Breakdown.DoraCount}番)");
                        }
                        if (_localLiteMode && round.Breakdown != null && round.Breakdown.UraAuthorized && round.Breakdown.UraCount > 0)
                        {
                            sb.AppendLine($"  - 里宝牌 ({round.Breakdown.UraCount}番)");
                        }
                        _yakuListText.text = sb.ToString().TrimEnd();
                    }
                    else
                    {
                        _yakuListText.text = string.Empty;
                    }
                }

                if (_scoreBreakdownText != null)
                {
                    if (round.WinnerSeat >= 0)
                    {
                        if (_localLiteMode)
                        {
                            string winTileLabel = FormatTileLabel(round.WinTileId);
                            _scoreBreakdownText.text = $"【番符得分明细】\n席位{round.WinnerSeat}: {round.Han}番{round.Fu}符 (和牌: {winTileLabel}) -> 算分总计: {round.Score}点";
                        }
                        else
                        {
                            _scoreBreakdownText.text = $"【番符得分明细】\n席位{round.WinnerSeat}: {round.Han}番{round.Fu}符 -> 算分总计: {round.Score}点";
                        }
                    }
                    else if (_localLiteMode && !string.IsNullOrEmpty(round.DrawReason))
                    {
                        if (round.TenpaiSeats.Count > 0)
                        {
                            var sb = new StringBuilder("【流局听牌席位】\n");
                            for (int i = 0; i < round.TenpaiSeats.Count; i++)
                            {
                                if (i > 0) sb.Append(" | ");
                                sb.Append($"席位{round.TenpaiSeats[i]}");
                            }
                            _scoreBreakdownText.text = sb.ToString();
                        }
                        else
                        {
                            _scoreBreakdownText.text = "【流局听牌席位】\n无人听牌";
                        }
                    }
                    else
                    {
                        _scoreBreakdownText.text = string.Empty;
                    }
                }

                LocalLiteRoundSettlementSummary? liteSummary = _localLiteMode
                    ? liteMatch?.LastRoundSettlement ?? (_navigation as ILocalLiteRoundSettlementSource)?.LastRoundSettlement
                    : null;
                bool hasMatchedLiteSummary = liteSummary != null &&
                                             !string.IsNullOrEmpty(round.RoundId) &&
                                             string.Equals(liteSummary.RoundId, round.RoundId, StringComparison.Ordinal);

                if (_paymentsText != null)
                {
                    if (round.Payments.Count > 0)
                    {
                        var sb = new StringBuilder("【点棒收付变动】\n");
                        foreach (var p in round.Payments)
                        {
                            sb.AppendLine(p.FormatTransfer());
                        }
                        _paymentsText.text = sb.ToString().TrimEnd();
                    }
                    else if (_localLiteMode && hasMatchedLiteSummary && liteSummary!.TotalDeltas.Count == 4)
                    {
                        bool anyDelta = false;
                        for (int s = 0; s < 4; s++)
                        {
                            if (liteSummary.TotalDeltas[s] != 0)
                            {
                                anyDelta = true;
                                break;
                            }
                        }

                        if (!anyDelta)
                        {
                            _paymentsText.text = "【点棒收付变动】\n无点棒变动（各席 0点）";
                        }
                        else
                        {
                            var sb = new StringBuilder("【点棒收付变动】\n");
                            for (int s = 0; s < 4; s++)
                            {
                                if (s > 0) sb.Append(" | ");
                                long delta = liteSummary.TotalDeltas[s];
                                string signed = delta > 0 ? $"+{delta}" : delta.ToString();
                                sb.Append($"席位{s}: {signed}点");
                            }
                            _paymentsText.text = sb.ToString();
                        }
                    }
                    else if (_localLiteMode)
                    {
                        _paymentsText.text = "【点棒收付变动】\n权威点棒明细尚未到达";
                    }
                    else
                    {
                        _paymentsText.text = string.Empty;
                    }
                }

                if (_newScoresText != null)
                {
                    IReadOnlyList<SeatScoreItem> effectiveScores = round.NewScores;
                    if (effectiveScores.Count == 0 && _localLiteMode && hasMatchedLiteSummary && liteSummary!.FinalScores.Count == 4)
                    {
                        var fallbackScores = new List<SeatScoreItem>(4);
                        for (int s = 0; s < 4; s++)
                        {
                            fallbackScores.Add(new SeatScoreItem(s, liteSummary.FinalScores[s]));
                        }
                        effectiveScores = fallbackScores;
                    }

                    if (effectiveScores.Count > 0)
                    {
                        var sb = new StringBuilder("【结算后点棒】: ");
                        for (int i = 0; i < effectiveScores.Count; i++)
                        {
                            if (i > 0) sb.Append(" | ");
                            sb.Append($"席位{effectiveScores[i].Seat}: {effectiveScores[i].Score}点");
                        }
                        _newScoresText.text = sb.ToString();
                    }
                    else if (_localLiteMode)
                    {
                        _newScoresText.text = "【结算后点棒】: 数据尚未到达";
                    }
                    else
                    {
                        _newScoresText.text = string.Empty;
                    }
                }
            }
            else
            {
                if (_roundInfoText != null) _roundInfoText.text = "等待本局结算结果...";
                if (_winSummaryText != null) _winSummaryText.text = "暂无局结算数据";
                if (_yakuListText != null) _yakuListText.text = string.Empty;
                if (_scoreBreakdownText != null) _scoreBreakdownText.text = string.Empty;
                if (_paymentsText != null) _paymentsText.text = string.Empty;
                if (_newScoresText != null) _newScoresText.text = string.Empty;
            }

            // Match rankings
            if (_matchSummaryRoot != null)
            {
                _matchSummaryRoot.SetActive(liteMatch?.Finished == true ||
                    (!_localLiteMode && (match.IsFinished || match.Rankings.Count > 0)));
            }

            if (_matchRankingsText != null)
            {
                if (liteMatch?.Finished == true)
                {
                    var sb = new StringBuilder("【整场最终名次】\n");
                    for (int i = 0; i < liteMatch.RankingSeats.Count; i++)
                    {
                        int seat = liteMatch.RankingSeats[i];
                        sb.AppendLine($"{i + 1}. 席位{seat}: {liteMatch.Scores[seat]}点");
                    }
                    _matchRankingsText.text = sb.ToString().TrimEnd();
                }
                else if (match.Rankings.Count > 0)
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("【整场终局名次】");
                    for (int i = 0; i < match.Rankings.Count; i++)
                    {
                        MatchRankingItem r = match.Rankings[i];
                        string scoreStr = r.FinalScore.HasValue ? $"{r.FinalScore.Value}点" : "点数未知";
                        sb.AppendLine($"第{r.Rank}位: 席位{r.Seat} ({scoreStr})");
                    }
                    _matchRankingsText.text = sb.ToString().TrimEnd();
                }
                else
                {
                    _matchRankingsText.text = string.Empty;
                }
            }

            // Private ledger
            if (_privateLedger != null)
            {
                _privateLedger.UpdateView(ledger);
            }
        }

        public void ClearDisplay()
        {
            _continueAt = double.PositiveInfinity;
            _countdownRoundId = null;
            _lastLiteSettlementRound = null;
            _restarting = false;
            _returningToMenu = false;
            _activePreparation = null;
            if (_titleText != null) _titleText.text = "结算画面";
            if (_roundInfoText != null) _roundInfoText.text = string.Empty;
            if (_winSummaryText != null) _winSummaryText.text = string.Empty;
            if (_yakuListText != null) _yakuListText.text = string.Empty;
            if (_scoreBreakdownText != null) _scoreBreakdownText.text = string.Empty;
            if (_paymentsText != null) _paymentsText.text = string.Empty;
            if (_newScoresText != null) _newScoresText.text = string.Empty;
            if (_matchSummaryRoot != null) _matchSummaryRoot.SetActive(false);
            if (_matchRankingsText != null) _matchRankingsText.text = string.Empty;
            if (_incompatibleBannerRoot != null) _incompatibleBannerRoot.SetActive(false);
            if (_incompatibleBannerText != null) _incompatibleBannerText.text = string.Empty;

            if (_privateLedger != null)
            {
                _privateLedger.Clear();
            }
        }

        public void OnBackClicked()
        {
            if (_activePreparation != null || _restarting || _returningToMenu) return;
            if (!UiInputLifecycle.Instance.ConsumeClickOrSubmit(_backButton != null ? _backButton.gameObject : null))
            {
                return;
            }
            Debug.Log("SETTLEMENT_BACK_CLICKED: Returning to menu...");
            if (_localLiteMode)
            {
                _continueAt = double.PositiveInfinity;
                _ = ReturnLiteToMenuAsync();
                return;
            }
            _navigation?.BackToMenu();
        }

        private async System.Threading.Tasks.Task ReturnLiteToMenuAsync()
        {
            if (_navigation is not ILocalLiteNavigation lite) return;
            _returningToMenu = true;
            try
            {
                if (!await lite.ReturnToMenuLiteAsync())
                {
                    LocalLiteRunContext.SetPublicError("LOCAL_ROOM_CLOSE_FAILED");
                    if (_titleText != null) _titleText.text = "Close failed; no new round was started";
                }
            }
            finally { _returningToMenu = false; }
        }

        private void ConfigureLiteActions()
        {
            if (_backButton == null) return;
            _restartButton = Instantiate(_backButton, _backButton.transform.parent);
            _restartButton.name = "LocalLiteRestartButton";
            EnsurePointerLifecycleTrigger(_restartButton);
            _restartButton.onClick.RemoveAllListeners();
            _restartButton.onClick.AddListener(OnRestartClicked);
            SetLiteLabel(_backButton, "返回开始", "Back to menu");
            RectTransform back = _backButton.GetComponent<RectTransform>();
            if (back != null) back.anchoredPosition = new Vector2(-150f, -325f);
            if ((_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress != null)
                SetLiteLabel(_restartButton, "确定", "Confirm");
            else
                SetLiteLabel(_restartButton, "再开一局", "New round");
            RectTransform restart = _restartButton.GetComponent<RectTransform>();
            if (restart != null) restart.anchoredPosition = new Vector2(150f, -325f);
        }

        private static void EnsurePointerLifecycleTrigger(Button? button)
        {
            if (button != null && button.GetComponent<UiPointerLifecycleTrigger>() == null)
            {
                button.gameObject.AddComponent<UiPointerLifecycleTrigger>();
            }
        }

        private static void SetLiteLabel(Button button, string label, string fallback)
        {
            TMP_Text? source = button.GetComponentInChildren<TMP_Text>(true);
            if (source == null) return;
            source.text = label;
            source.enabled = true;
            if (Application.platform != RuntimePlatform.WindowsPlayer && Application.platform != RuntimePlatform.WindowsEditor)
                return;
            Transform? oldLabel = source.transform.Find("LocalLiteSystemFontLabel");
            if (oldLabel != null)
            {
                oldLabel.gameObject.SetActive(false);
                Destroy(oldLabel.gameObject);
            }
            int size = Mathf.Max(1, Mathf.RoundToInt(source.fontSize));
            Font? font = Mahjong.Unity.UI.FontFallbackResolver.CreateWindowsSystemFont(label, size);
            if (font == null)
            {
                source.text = fallback;
                return;
            }
            source.enabled = false;
            var labelObject = new GameObject("LocalLiteSystemFontLabel", typeof(RectTransform), typeof(UnityEngine.UI.Text));
            labelObject.transform.SetParent(source.transform, false);
            RectTransform rect = (RectTransform)labelObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            UnityEngine.UI.Text text = labelObject.GetComponent<UnityEngine.UI.Text>();
            text.font = font;
            text.fontSize = size;
            text.color = source.color;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            text.text = label;
        }

        private static void SetLabel(Button button, string label)
        {
            TMP_Text? text = button.GetComponentInChildren<TMP_Text>(true);
            if (text != null) text.text = label;
        }

        private static string FormatTileLabel(uint tileId)
        {
            if (tileId > 135) return $"?[{tileId}]";
            if (tileId == 19) return "赤5万";
            if (tileId == 55) return "赤5索";
            if (tileId == 91) return "赤5筒";

            int kind = (int)(tileId / 4);
            if (kind < 9) return $"{kind + 1}万";
            if (kind < 18) return $"{kind - 8}索";
            if (kind < 27) return $"{kind - 17}筒";
            return kind switch
            {
                27 => "东",
                28 => "南",
                29 => "西",
                30 => "北",
                31 => "白",
                32 => "发",
                33 => "中",
                _ => $"?[{tileId}]"
            };
        }

        private void OnRestartClicked()
        {
            if (!UiInputLifecycle.Instance.ConsumeClickOrSubmit(_restartButton != null ? _restartButton.gameObject : null)) return;
            BeginNextRound();
        }

        private void BeginNextRound()
        {
            if (_restarting || _activePreparation != null || _returningToMenu ||
                _restartButton == null || !_restartButton.isActiveAndEnabled) return;
            if ((_navigation as ILocalLiteMatchNavigation)?.CurrentMatchProgress is { } match &&
                (match.Finished || _countdownRoundId == null)) return;
            _continueAt = double.PositiveInfinity;
            if (_navigation is ILocalLitePreparationNavigation prepared && _restartButton != null)
            {
                try
                {
                    _activePreparation = prepared.BeginOpeningPreparation();
                    LocalLiteOpeningPreparationDialog.Show(_restartButton, _activePreparation, () =>
                    {
                        ILocalLiteOpeningPreparation choice = _activePreparation;
                        _activePreparation = null;
                        _ = RestartLiteAsync(choice);
                    });
                }
                catch (Exception ex)
                {
                    _activePreparation = null;
                    if (_titleText != null) _titleText.text = "Opening preparation failed";
                    Debug.LogWarning("OPENING_PREPARATION_FAILED: " + ex.GetType().Name);
                }
                return;
            }
            _ = RestartLiteAsync(null);
        }

        private async System.Threading.Tasks.Task RestartLiteAsync(ILocalLiteOpeningPreparation? preparation)
        {
            if (_navigation is not ILocalLiteNavigation lite) return;
            _restarting = true;
            if (_restartButton != null) _restartButton.interactable = false;
            if (_titleText != null) _titleText.text = "Closing old round and starting new...";
            try
            {
                LocalGameStartResult result = preparation != null &&
                                              lite is ILocalLiteMatchNavigation matchNavigation &&
                                              matchNavigation.CurrentMatchProgress != null
                    ? await matchNavigation.ContinuePreparedLocalMatchAsync(preparation)
                    : preparation != null && lite is ILocalLitePreparationNavigation prepared
                        ? await prepared.RestartPreparedLocalGameAsync(preparation)
                        : await lite.RestartLocalGameAsync();
                if (result.Status == LocalGameStartStatus.Started) return;
                if (result.Status != LocalGameStartStatus.Started) LocalLiteRunContext.SetPublicError(result.StableErrorCode ?? result.Status.ToString());
                if (_titleText != null) _titleText.text = result.IsTerminal
                    ? "Close failed; new round was not started"
                    : "Restart failed: " + (result.StableErrorCode ?? result.Status.ToString());
            }
            catch (Exception ex)
            {
                if (_titleText != null) _titleText.text = "Restart failed: LOCAL_GAME_START_FAILED";
                Debug.LogWarning("LOCAL_LITE_RESTART_FAILED: LOCAL_GAME_START_FAILED " + ex.GetType().Name);
            }
            finally
            {
                _restarting = false;
                if (_restartButton != null) _restartButton.interactable = true;
            }
        }
    }
}
