#nullable enable
using System;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.InputSystem;
using TMPro;
using System.Collections.Generic;
using System.Threading.Tasks;
using Mahjong.Domain;

namespace Mahjong.Unity.UI
{
    public sealed class MenuPresenter : MonoBehaviour
    {
        [SerializeField] private Button? _playButton;
        [SerializeField] private Button? _quitButton;
        [SerializeField] private TextMeshProUGUI? _titleText;
        [SerializeField] private ModalPresenter? _quitModal;
        [SerializeField] private bool _localLiteMode;

        private IAppNavigation? _navigation;
        private FocusRouter _focusRouter = new FocusRouter();
        private Button? _testButton;
        private Button? _characterMenuButton;
        private Button? _matchLengthButton;
        private readonly List<Button> _scenarioButtons = new List<Button>();
        private readonly List<Button> _characterButtons = new List<Button>();
        private string _selectedCharacterId = "player";
        private bool _scenarioListOpen;
        private bool _characterListOpen;
        private ILocalLiteOpeningPreparation? _activePreparation;
        private const string CharacterPreferenceKey = "LocalLite.SelectedCharacter";
        private const string MatchLengthPreferenceKey = "LocalLite.MatchLength";
        private MatchLength _selectedMatchLength = MatchLength.Hanchan;
        private bool _starting;
        private bool _started;
        private bool _liteConfigured;
        private ClubMenu? _club;

        public void Initialize(IAppNavigation navigation) => Initialize(navigation, false);

        public void Initialize(IAppNavigation navigation, bool localLiteMode)
        {
            _navigation = navigation;
            _localLiteMode = localLiteMode;
            if (_started && _localLiteMode && !_liteConfigured)
            {
                ConfigureLiteMenu();
            }
        }

        public void ShowLiteError(string error)
        {
            LocalLiteRunContext.SetPublicError(error);
            if (_titleText != null) _titleText.text = "G2 Local Lite: " + error;
        }

        private void Start()
        {
            _started = true;
            Debug.Log("MENU_PRESENTER_STARTED");
            if (_localLiteMode && !_liteConfigured) ConfigureLiteMenu();
            if (_club != null) return;
            if (_playButton != null)
            {
                _playButton.onClick.AddListener(OnPlayClicked);
            }

            if (_quitButton != null)
            {
                _quitButton.onClick.AddListener(OnQuitClicked);
            }

            var selectables = new System.Collections.Generic.List<Selectable>();
            if (_playButton != null) selectables.Add(_playButton);
            if (_characterMenuButton != null) selectables.Add(_characterMenuButton);
            if (_matchLengthButton != null) selectables.Add(_matchLengthButton);
            foreach (Button button in _characterButtons) selectables.Add(button);
            if (_testButton != null) selectables.Add(_testButton);
            if (_quitButton != null) selectables.Add(_quitButton);
            _focusRouter.RegisterSelectables(selectables);

            if (_playButton != null)
            {
                if (UnityEngine.EventSystems.EventSystem.current != null)
                {
                    UnityEngine.EventSystems.EventSystem.current.SetSelectedGameObject(_playButton.gameObject);
                }
                else
                {
                    _playButton.Select();
                }
            }
        }

        private void Update()
        {
            if (_activePreparation != null || !UiInputLifecycle.Instance.AcceptingInput)
            {
                return;
            }

            if (Keyboard.current != null && (_quitModal == null || !_quitModal.IsOpen))
            {
                var kb = Keyboard.current;
                bool shift = kb.leftShiftKey.isPressed || kb.rightShiftKey.isPressed;
                if (kb.tabKey.wasPressedThisFrame)
                {
                    if (shift)
                    {
                        _focusRouter.FocusPrevious();
                    }
                    else
                    {
                        _focusRouter.FocusNext();
                    }
                }
            }
        }

        private void OnDestroy()
        {
            if (_club != null) Destroy(_club.gameObject);
            if (_playButton != null) _playButton.onClick.RemoveListener(OnPlayClicked);
            if (_quitButton != null) _quitButton.onClick.RemoveListener(OnQuitClicked);
            if (_testButton != null) _testButton.onClick.RemoveListener(OnTestClicked);
            if (_characterMenuButton != null) _characterMenuButton.onClick.RemoveListener(OnCharacterMenuClicked);
            if (_matchLengthButton != null) _matchLengthButton.onClick.RemoveListener(OnMatchLengthClicked);
            foreach (Button button in _scenarioButtons) Destroy(button.gameObject);
            _scenarioButtons.Clear();
            foreach (Button button in _characterButtons) Destroy(button.gameObject);
            _characterButtons.Clear();
            if (_testButton != null) Destroy(_testButton.gameObject);
            if (_characterMenuButton != null) Destroy(_characterMenuButton.gameObject);
            if (_matchLengthButton != null) Destroy(_matchLengthButton.gameObject);
        }

        public void OnPlayClicked()
        {
            if (_quitModal != null && _quitModal.IsOpen)
            {
                return;
            }
            if (!UiInputLifecycle.Instance.ConsumeClickOrSubmit(_playButton != null ? _playButton.gameObject : null))
            {
                return;
            }
            Debug.Log("PLAY_BUTTON_CLICKED: Opening lobby...");
            if (_localLiteMode)
            {
                if (_navigation is ILocalLitePreparationNavigation prepared && _playButton != null)
                {
                    if (_starting || _activePreparation != null) return;
                    try
                    {
                        _activePreparation = prepared.BeginOpeningPreparation();
                        LocalLiteOpeningPreparationDialog.Show(_playButton, _activePreparation, () =>
                        {
                            ILocalLiteOpeningPreparation choice = _activePreparation;
                            _activePreparation = null;
                            _ = StartLiteGameAsync(null, _selectedCharacterId, choice);
                        });
                    }
                    catch (Exception ex)
                    {
                        _activePreparation = null;
                        ShowLiteError("OPENING_PREPARATION_FAILED");
                        Debug.LogWarning("OPENING_PREPARATION_FAILED: " + ex.GetType().Name);
                    }
                }
                else _ = StartLiteGameAsync(null, _selectedCharacterId);
                return;
            }
            if (_navigation != null)
            {
                _navigation.OpenLobby();
            }
        }

        private void ConfigureLiteMenu()
        {
            if (_liteConfigured) return;
            _liteConfigured = true;
            if (Application.platform == RuntimePlatform.WindowsPlayer && _navigation is ILocalLitePreparationNavigation prepared)
            {
                _club = ClubMenu.Show(prepared.BeginOpeningPreparation, (characters, length, prep) =>
                {
                    _selectedCharacterId = characters.ForSeat(0);
                    _selectedMatchLength = length;
                    _ = StartLiteGameAsync(null, _selectedCharacterId, prep, characters);
                });
                if (_playButton != null) _playButton.gameObject.SetActive(false);
                if (_quitButton != null) _quitButton.gameObject.SetActive(false);
                return;
            }
            if (Application.platform == RuntimePlatform.WindowsPlayer)
            {
                _selectedCharacterId = PlayerPrefs.GetString(CharacterPreferenceKey, "player") == "octopus" ? "octopus" : "player";
                _selectedMatchLength = PlayerPrefs.GetInt(MatchLengthPreferenceKey, 1) == 0
                    ? MatchLength.Tonpuusen : MatchLength.Hanchan;
            }
            if (_titleText != null) _titleText.text = "G2 Local Lite v" + Application.version;
            SetLabel(_playButton, "开始一局");
            SetLabel(_quitButton, "退出");
            if (_playButton == null) return;

            RectTransform playRect = _playButton.GetComponent<RectTransform>();
            if (playRect != null) playRect.anchoredPosition = new Vector2(0f, -12f);
            if (_quitButton != null)
            {
                RectTransform quitRect = _quitButton.GetComponent<RectTransform>();
                if (quitRect != null) quitRect.anchoredPosition = new Vector2(0f, -184f);
            }

            _testButton = Instantiate(_playButton, _playButton.transform.parent);
            _testButton.name = "LocalLiteTestButton";
            _testButton.onClick.RemoveAllListeners();
            _testButton.onClick.AddListener(OnTestClicked);
            if (!SetWindowsSystemFontLabel(_testButton, "\u6D4B\u8BD5\u5C40\u9762"))
                SetLabel(_testButton, "Test cases");
            RectTransform testRect = _testButton.GetComponent<RectTransform>();
            if (testRect != null) testRect.anchoredPosition = new Vector2(0f, -94f);
            _testButton.transform.SetSiblingIndex(_playButton.transform.GetSiblingIndex() + 1);

            _characterMenuButton = Instantiate(_playButton, _playButton.transform.parent);
            _characterMenuButton.name = "LocalLiteCharacterMenuButton";
            _characterMenuButton.onClick.RemoveAllListeners();
            _characterMenuButton.onClick.AddListener(OnCharacterMenuClicked);
            RectTransform characterMenuRect = _characterMenuButton.GetComponent<RectTransform>();
            if (characterMenuRect != null)
            {
                characterMenuRect.sizeDelta = new Vector2(260f, 56f);
                characterMenuRect.anchoredPosition = new Vector2(0f, 142f);
            }

            _matchLengthButton = Instantiate(_playButton, _playButton.transform.parent);
            _matchLengthButton.name = "LocalLiteMatchLengthButton";
            _matchLengthButton.onClick.RemoveAllListeners();
            _matchLengthButton.onClick.AddListener(OnMatchLengthClicked);
            RectTransform matchRect = _matchLengthButton.GetComponent<RectTransform>();
            if (matchRect != null)
            {
                matchRect.sizeDelta = new Vector2(260f, 56f);
                matchRect.anchoredPosition = new Vector2(0f, 66f);
            }
            UpdateMatchLengthLabel();

            string[] characterIds = { "player", "octopus" };
            string[] characterLabels = { "\u724C\u624B", "\u516B\u722A\u9C7C" };
            for (int i = 0; i < characterIds.Length; i++)
            {
                int index = i;
                Button option = Instantiate(_playButton, _playButton.transform.parent);
                option.name = "LocalLiteCharacter-" + characterIds[i];
                option.onClick.RemoveAllListeners();
                option.onClick.AddListener(() => OnCharacterClicked(characterIds[index]));
                RectTransform rect = option.GetComponent<RectTransform>();
                if (rect != null)
                {
                    rect.sizeDelta = new Vector2(190f, 56f);
                    rect.anchoredPosition = new Vector2((i == 0 ? -1f : 1f) * 275f, 142f);
                }
                if (!SetWindowsSystemFontLabel(option, characterLabels[i]))
                    SetLabel(option, i == 0 ? "Player" : "Octopus");
                _characterButtons.Add(option);
                option.gameObject.SetActive(false);
            }
            UpdateCharacterLabels();

            string[] ids = { "pon", "chi", "riichi", "closed-kan", "dealer-tsumo" };
            string[] labels = { "碰", "吃", "立直", "暗杠", "庄家自摸" };
            for (int i = 0; i < ids.Length; i++)
            {
                int index = i;
                Button option = Instantiate(_playButton, _playButton.transform.parent);
                option.name = "LocalLiteScenario-" + ids[i];
                option.onClick.RemoveAllListeners();
                option.onClick.AddListener(() => OnScenarioClicked(ids[index]));
                RectTransform rect = option.GetComponent<RectTransform>();
                if (rect != null)
                {
                    rect.sizeDelta = new Vector2(220f, 44f);
                    rect.anchoredPosition = new Vector2(335f, 100f - 52f * i);
                }
                if (!SetWindowsSystemFontLabel(option, labels[i]))
                    SetLabel(option, new[] { "Pon", "Chi", "Riichi", "Closed kan", "Dealer tsumo" }[i]);
                option.gameObject.SetActive(false);
                _scenarioButtons.Add(option);
            }
            bool fontReady = SetWindowsSystemFontLabel(_playButton, "\u5F00\u59CB\u5BF9\u5C40");
            if (!fontReady) SetLabel(_playButton, "New game");
            if (_quitButton != null && !SetWindowsSystemFontLabel(_quitButton, "\u9000\u51FA"))
                SetLabel(_quitButton, "Exit");
            if (_titleText != null)
                _titleText.text = LocalLiteRunContext.LastFailure ?? LocalLiteRunContext.LastPublicError ??
                    (!fontReady ? "Windows Chinese font unavailable; English labels are active" : "G2 Local Lite v" + Application.version);
        }

        private static void SetLabel(Button? button, string label)
        {
            TMP_Text? text = button != null ? button.GetComponentInChildren<TMP_Text>(true) : null;
            if (text == null) return;
            text.text = label;
            text.enabled = true;
            Transform? fallback = text.transform.Find("LocalLiteSystemFontLabel");
            if (fallback != null)
            {
                fallback.gameObject.SetActive(false);
                UnityEngine.UI.Text? fallbackText = fallback.GetComponent<UnityEngine.UI.Text>();
                if (fallbackText != null) fallbackText.enabled = false;
            }
        }

        private static bool SetWindowsSystemFontLabel(Button button, string label)
        {
            TMP_Text? source = button.GetComponentInChildren<TMP_Text>(true);
            if (source == null) return false;
            source.text = label;
            source.enabled = true;
            Transform? existing = source.transform.Find("LocalLiteSystemFontLabel");
            int sourceSize = Mathf.Max(1, Mathf.RoundToInt(source.fontSize));
            RectTransform? buttonRect = button.GetComponent<RectTransform>();
            int size = buttonRect != null && buttonRect.sizeDelta.y > 0f && buttonRect.sizeDelta.y < 60f
                ? Mathf.Min(sourceSize, 24)
                : sourceSize;
            Font? font = FontFallbackResolver.CreateWindowsSystemFont(label, size);
            if (font == null)
            {
                if (existing != null)
                {
                    existing.gameObject.SetActive(false);
                    UnityEngine.UI.Text? existingText = existing.GetComponent<UnityEngine.UI.Text>();
                    if (existingText != null) existingText.enabled = false;
                }
                return false;
            }

            source.enabled = false;
            GameObject labelObject;
            if (existing != null)
            {
                labelObject = existing.gameObject;
                labelObject.SetActive(true);
            }
            else
            {
                labelObject = new GameObject("LocalLiteSystemFontLabel", typeof(RectTransform), typeof(UnityEngine.UI.Text));
                labelObject.transform.SetParent(source.transform, false);
            }
            RectTransform rect = (RectTransform)labelObject.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            UnityEngine.UI.Text text = labelObject.GetComponent<UnityEngine.UI.Text>() ?? labelObject.AddComponent<UnityEngine.UI.Text>();
            text.font = font;
            text.fontSize = size;
            text.color = source.color;
            text.alignment = TextAnchor.MiddleCenter;
            text.raycastTarget = false;
            text.text = label;
            text.enabled = true;
            return true;
        }

        private void OnTestClicked()
        {
            if (_starting || _activePreparation != null || !UiInputLifecycle.Instance.ConsumeClickOrSubmit(_testButton != null ? _testButton.gameObject : null)) return;
            _scenarioListOpen = !_scenarioListOpen;
            foreach (Button button in _scenarioButtons) button.gameObject.SetActive(_scenarioListOpen);
            if (_titleText != null) _titleText.text = _scenarioListOpen ? "Select a test case" : "G2 Local Lite v" + Application.version;
        }

        private void OnScenarioClicked(string scenarioId)
        {
            if (_starting || _activePreparation != null || !UiInputLifecycle.Instance.ConsumeClickOrSubmit(EventSystemTarget(scenarioId))) return;
            _ = StartLiteGameAsync(scenarioId, _selectedCharacterId);
        }

        private void OnCharacterClicked(string characterId)
        {
            Button? button = _characterButtons.Find(value => value.name == "LocalLiteCharacter-" + characterId);
            if (_starting || _activePreparation != null || !UiInputLifecycle.Instance.ConsumeClickOrSubmit(button != null ? button.gameObject : null)) return;
            _selectedCharacterId = characterId == "octopus" ? "octopus" : "player";
            if (Application.platform == RuntimePlatform.WindowsPlayer)
            {
                PlayerPrefs.SetString(CharacterPreferenceKey, _selectedCharacterId);
                PlayerPrefs.Save();
            }
            _characterListOpen = false;
            foreach (Button option in _characterButtons) option.gameObject.SetActive(false);
            UpdateCharacterLabels();
        }

        private void OnCharacterMenuClicked()
        {
            if (_starting || _activePreparation != null ||
                !UiInputLifecycle.Instance.ConsumeClickOrSubmit(_characterMenuButton != null ? _characterMenuButton.gameObject : null)) return;
            _characterListOpen = !_characterListOpen;
            foreach (Button option in _characterButtons) option.gameObject.SetActive(_characterListOpen);
        }

        private void OnMatchLengthClicked()
        {
            if (_starting || _activePreparation != null ||
                !UiInputLifecycle.Instance.ConsumeClickOrSubmit(_matchLengthButton != null ? _matchLengthButton.gameObject : null)) return;
            _selectedMatchLength = _selectedMatchLength == MatchLength.Hanchan
                ? MatchLength.Tonpuusen : MatchLength.Hanchan;
            if (Application.platform == RuntimePlatform.WindowsPlayer)
            {
                PlayerPrefs.SetInt(MatchLengthPreferenceKey,
                    _selectedMatchLength == MatchLength.Tonpuusen ? 0 : 1);
                PlayerPrefs.Save();
            }
            UpdateMatchLengthLabel();
        }

        private void UpdateMatchLengthLabel()
        {
            if (_matchLengthButton == null) return;
            bool hanchan = _selectedMatchLength == MatchLength.Hanchan;
            if (!SetWindowsSystemFontLabel(_matchLengthButton,
                    hanchan ? "\u5355\u673A\u6E38\u620F\uFF1A\u534A\u5E84" : "\u5355\u673A\u6E38\u620F\uFF1A\u4E1C\u98CE\u6218"))
                SetLabel(_matchLengthButton, hanchan ? "Solo: Hanchan" : "Solo: East only");
        }

        private void UpdateCharacterLabels()
        {
            string[] ids = { "player", "octopus" };
            string[] labels = { "\u724C\u624B", "\u516B\u722A\u9C7C" };
            for (int i = 0; i < _characterButtons.Count; i++)
            {
                bool selected = ids[i] == _selectedCharacterId;
                if (!SetWindowsSystemFontLabel(_characterButtons[i], (selected ? "\u2713 " : string.Empty) + labels[i]))
                    SetLabel(_characterButtons[i], (selected ? "> " : string.Empty) + (i == 0 ? "Player" : "Octopus"));
            }
            if (_characterMenuButton != null &&
                !SetWindowsSystemFontLabel(_characterMenuButton,
                    "选择角色：" + (_selectedCharacterId == "octopus" ? "八爪鱼" : "牌手")))
                SetLabel(_characterMenuButton, "Character: " + (_selectedCharacterId == "octopus" ? "Octopus" : "Player"));
        }

        private GameObject? EventSystemTarget(string scenarioId)
        {
            foreach (Button button in _scenarioButtons)
                if (button.name == "LocalLiteScenario-" + scenarioId) return button.gameObject;
            return null;
        }

        private async Task StartLiteGameAsync(string? scenarioId, string characterId = "player",
            ILocalLiteOpeningPreparation? preparation = null, Mahjong.Domain.Cheat.SeatCharacters? characters = null)
        {
            if (_starting) return;
            if (_navigation is not ILocalLiteNavigation liteNavigation)
            {
                if (_titleText != null) _titleText.text = "Local table unavailable";
                return;
            }

            _starting = true;
            LocalLiteRunContext.RecordStage(scenarioId, "starting");
            SetLiteButtonsInteractable(false);
            if (_titleText != null) _titleText.text = scenarioId == null ? "Creating a new round..." : "Preparing test case...";
            try
            {
                LocalGameStartResult result = scenarioId == null && preparation != null &&
                                              liteNavigation is ILocalLiteMatchNavigation matchNavigation
                    ? await matchNavigation.StartPreparedLocalMatchAsync(_selectedMatchLength, characterId, preparation, characters)
                    : preparation != null && liteNavigation is ILocalLitePreparationNavigation prepared
                        ? await prepared.StartPreparedLocalGameAsync(scenarioId, characterId, preparation)
                        : await liteNavigation.StartLocalGameAsync(scenarioId, characterId);
                if (result.Status == LocalGameStartStatus.Started)
                {
                LocalLiteRunContext.RecordStage(scenarioId, "table");
                    return;
                }
                LocalLiteRunContext.RecordStage(scenarioId, "failed-" + (result.StableErrorCode ?? result.Status.ToString()));
                if (_titleText != null)
                    _titleText.text = result.IsTerminal ? "Close failed; start stopped" :
                        "Start failed: " + (result.StableErrorCode ?? result.Status.ToString());
                Debug.LogWarning("LOCAL_LITE_START_FAILED: " + (result.StableErrorCode ?? result.Status.ToString()));
                if (result.IsTerminal) return;
            }
            catch (Exception ex)
            {
                if (_titleText != null) _titleText.text = "Start failed: LOCAL_GAME_START_FAILED";
                Debug.LogWarning("LOCAL_LITE_START_FAILED: LOCAL_GAME_START_FAILED " + ex.GetType().Name);
            }
            _starting = false;
            if (_club != null) _club.Fail(_titleText != null ? _titleText.text : "对局启动失败");
            SetLiteButtonsInteractable(true);
        }

        private void SetLiteButtonsInteractable(bool value)
        {
            if (_playButton != null) _playButton.interactable = value;
            if (_testButton != null) _testButton.interactable = value;
            if (_characterMenuButton != null) _characterMenuButton.interactable = value;
            if (_matchLengthButton != null) _matchLengthButton.interactable = value;
            if (_quitButton != null) _quitButton.interactable = value;
            foreach (Button button in _scenarioButtons) button.interactable = value;
            foreach (Button button in _characterButtons) button.interactable = value;
        }

        public void OnQuitClicked()
        {
            if (_activePreparation != null) return;
            if (_quitModal != null && _quitModal.IsOpen)
            {
                return;
            }
            if (!UiInputLifecycle.Instance.ConsumeClickOrSubmit(_quitButton != null ? _quitButton.gameObject : null))
            {
                return;
            }
            Debug.Log("QUIT_BUTTON_CLICKED: Showing quit modal...");
            if (_quitModal != null)
            {
                _quitModal.Show(
                    "退出游戏",
                    "确定要退出千术麻将吗？",
                    confirmText: "确定",
                    cancelText: "取消",
                    onConfirm: () =>
                    {
                        Debug.Log("QUIT_CONFIRMED: Application quit confirmed by user.");
                        _navigation?.RequestQuit();
                    },
                    onCancel: null);
            }
            else
            {
                _navigation?.RequestQuit();
            }
        }
    }
}
