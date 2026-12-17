#nullable enable
using System;
using Mahjong.Domain.Stacking;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mahjong.Unity.UI
{
    /// <summary>Local-only opening choice view; the LocalHost session owns the deadline.</summary>
    public sealed class LocalLiteOpeningPreparationDialog : MonoBehaviour
    {
        private ILocalLiteOpeningPreparation? _preparation;
        private Action? _onReady;
        private ShuffleTarget? _target;
        private bool _seeThrough;
        private bool _finishing;
        private Text? _status;
        private bool _statusChinese;
        private Button? _targetButton;
        private Button? _seeThroughButton;
        private Button? _confirmButton;

        public static LocalLiteOpeningPreparationDialog Show(
            Button template, ILocalLiteOpeningPreparation preparation, Action onReady)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (preparation == null) throw new ArgumentNullException(nameof(preparation));
            if (onReady == null) throw new ArgumentNullException(nameof(onReady));
            Canvas canvasParent = template.GetComponentInParent<Canvas>()
                ?? throw new InvalidOperationException("The opening choice needs a Canvas.");
            var root = new GameObject("LocalLiteOpeningPreparationDialog",
                typeof(RectTransform), typeof(Image), typeof(LocalLiteOpeningPreparationDialog));
            root.transform.SetParent(canvasParent.transform, false);
            root.transform.SetAsLastSibling();
            RectTransform rect = (RectTransform)root.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            Canvas overlay = root.AddComponent<Canvas>();
            overlay.overrideSorting = true;
            overlay.sortingOrder = 1000;
            root.AddComponent<GraphicRaycaster>();
            Image backdrop = root.GetComponent<Image>();
            backdrop.color = new Color(0.025f, 0.045f, 0.06f, 0.94f);
            backdrop.raycastTarget = true;
            LocalLiteOpeningPreparationDialog dialog = root.GetComponent<LocalLiteOpeningPreparationDialog>();
            dialog._preparation = preparation;
            dialog._onReady = onReady;
            dialog._status = dialog.CreateStatus();
            dialog._targetButton = dialog.CreateButton(template, "OpeningTargetChoice",
                new Vector2(0f, 60f), new Vector2(410f, 64f), dialog.CycleTarget);
            dialog._seeThroughButton = dialog.CreateButton(template, "OpeningSeeThroughChoice",
                new Vector2(0f, -25f), new Vector2(410f, 64f), dialog.ToggleSeeThrough);
            dialog._confirmButton = dialog.CreateButton(template, "OpeningChoiceConfirm",
                new Vector2(0f, -120f), new Vector2(260f, 60f), dialog.Confirm);
            dialog.Render();
            return dialog;
        }

        private Text CreateStatus()
        {
            var label = new GameObject("OpeningChoiceStatus", typeof(RectTransform), typeof(Text));
            label.transform.SetParent(transform, false);
            RectTransform rect = (RectTransform)label.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = new Vector2(0f, 157f);
            rect.sizeDelta = new Vector2(700f, 72f);
            Text text = label.GetComponent<Text>();
            Font? chineseFont = FontFallbackResolver.CreateWindowsSystemFont("开局千术准备秒已完成", 28);
            _statusChinese = chineseFont != null;
            text.font = chineseFont ?? Font.CreateDynamicFontFromOSFont("Arial", 28);
            text.fontSize = 28;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = Color.white;
            text.raycastTarget = false;
            return text;
        }

        private Button CreateButton(Button template, string name, Vector2 position,
            Vector2 size, UnityEngine.Events.UnityAction action)
        {
            Button button = Instantiate(template, transform);
            button.name = name;
            if (button.GetComponent<UiPointerLifecycleTrigger>() == null)
                button.gameObject.AddComponent<UiPointerLifecycleTrigger>();
            button.onClick.RemoveAllListeners();
            button.onClick.AddListener(action);
            RectTransform rect = button.GetComponent<RectTransform>();
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.anchoredPosition = position;
            rect.sizeDelta = size;
            return button;
        }

        private static void SetLabel(Button? button, string chinese, string english)
        {
            if (button == null) return;
            TMP_Text? source = button.GetComponentInChildren<TMP_Text>(true);
            if (source == null) return;
            Font? font = FontFallbackResolver.CreateWindowsSystemFont(chinese, 26);
            Transform? existing = source.transform.Find("LocalLiteSystemFontLabel");
            if (font == null)
            {
                source.text = english;
                source.enabled = true;
                if (existing != null) existing.gameObject.SetActive(false);
                return;
            }
            source.enabled = false;
            GameObject label = existing != null ? existing.gameObject :
                new GameObject("LocalLiteSystemFontLabel", typeof(RectTransform), typeof(Text));
            if (existing == null) label.transform.SetParent(source.transform, false);
            RectTransform rect = (RectTransform)label.transform;
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            Text text = label.GetComponent<Text>();
            text.font = font;
            text.fontSize = 26;
            text.alignment = TextAnchor.MiddleCenter;
            text.color = source.color;
            text.raycastTarget = false;
            text.text = chinese;
            label.SetActive(true);
        }

        private void Update()
        {
            if (_finishing || _preparation == null) return;
            RenderStatus();
            if (_preparation.CanFinalize) Finish();
        }

        private void CycleTarget()
        {
            if (_finishing || _targetButton == null ||
                !UiInputLifecycle.Instance.ConsumeClickOrSubmit(_targetButton.gameObject)) return;
            _target = LocalLiteOpeningShuffleChoice.Next(_target);
            Render();
        }

        private void ToggleSeeThrough()
        {
            if (_finishing || _seeThroughButton == null ||
                !UiInputLifecycle.Instance.ConsumeClickOrSubmit(_seeThroughButton.gameObject)) return;
            _seeThrough = !_seeThrough;
            Render();
        }

        private void Confirm()
        {
            if (_finishing || _confirmButton == null || _preparation == null ||
                !UiInputLifecycle.Instance.ConsumeClickOrSubmit(_confirmButton.gameObject)) return;
            if (_preparation.SubmitOwn(_target, _seeThrough)) Finish();
        }

        private void Render()
        {
            SetLabel(_targetButton, LocalLiteOpeningShuffleChoice.Label(_target),
                LocalLiteOpeningShuffleChoice.EnglishLabel(_target));
            SetLabel(_seeThroughButton, _seeThrough ? "看穿：使用（10点）" : "看穿：不使用（0点）",
                _seeThrough ? "See through: On (10)" : "See through: Off (0)");
            SetLabel(_confirmButton, "确认选择", "Confirm choice");
            RenderStatus();
        }

        private void RenderStatus()
        {
            if (_status == null || _preparation == null) return;
            long seconds = (_preparation.RemainingMilliseconds + 999L) / 1000L;
            _status.text = _statusChinese
                ? "开局千术准备  " + seconds + " 秒  ·  已完成 " + _preparation.ReadyCount + "/4"
                : "Opening choice  " + seconds + "s  ·  Ready " + _preparation.ReadyCount + "/4";
        }

        private void Finish()
        {
            if (_finishing) return;
            _finishing = true;
            gameObject.SetActive(false);
            Action? callback = _onReady;
            _onReady = null;
            if (Application.isPlaying) Destroy(gameObject);
            else DestroyImmediate(gameObject);
            callback?.Invoke();
        }
    }
}
