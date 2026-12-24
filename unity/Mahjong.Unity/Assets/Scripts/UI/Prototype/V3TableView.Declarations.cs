#nullable enable
using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mahjong.Unity.UI.Prototype
{
    public enum V3DeclarationEffect { Chi, Pon, Kan, Riichi, Ron, Tsumo }

    // Buttons and confirmed declarations use the same source pixels. Normalized UVs
    // survive Unity's platform-dependent texture resizing without changing aspect.
    public readonly struct V3ShoutArt
    {
        private static Texture2D? _calls, _wins;
        public readonly Texture2D? Texture;
        public readonly Rect UV;
        public readonly float Aspect;

        private V3ShoutArt(int x, int top, int w, int h, bool win = false)
        {
            if (win)
            {
                if (_wins == null) _wins = Resources.Load<Texture2D>("Club/WinShouts");
                Texture = _wins;
            }
            else
            {
                if (_calls == null) _calls = Resources.Load<Texture2D>("Club/Shouts");
                Texture = _calls;
            }
            float width = win ? 1254f : 1536f, height = win ? 1254f : 1024f;
            UV = new Rect(x / width, 1f - (top + h) / height, w / width, h / height);
            Aspect = (float)w / h;
        }

        public static V3ShoutArt Pass => new V3ShoutArt(970, 600, 385, 340);
        public static V3ShoutArt For(V3DeclarationEffect kind) => kind switch
        {
            V3DeclarationEffect.Chi => new V3ShoutArt(38, 90, 422, 365),
            V3DeclarationEffect.Pon => new V3ShoutArt(536, 93, 430, 360),
            V3DeclarationEffect.Kan => new V3ShoutArt(1042, 100, 447, 355),
            V3DeclarationEffect.Riichi => new V3ShoutArt(223, 566, 529, 391),
            V3DeclarationEffect.Tsumo => new V3ShoutArt(241, 32, 786, 594, true),
            V3DeclarationEffect.Ron => new V3ShoutArt(193, 644, 842, 586, true),
            _ => default
        };
    }

    public sealed partial class V3TableView
    {
        private RawImage? _declarationArt;
        private float _declarationAspect;
        private TextMeshProUGUI? _callHint;
        private long _declarationStart;
        private V3DeclarationEffect _declarationKind;
        private int _declarationSeat;
        private bool _declarationActive, _hasDeclarationCoordinate;
        private ulong _declarationSequence;
        private uint _declarationOrdinal;
        private readonly Queue<(V3DeclarationEffect kind, int seat, ulong sequence, uint ordinal)> _pendingDeclarations = new Queue<(V3DeclarationEffect, int, ulong, uint)>();

        private void InitializeDeclarations(TMP_FontAsset? font)
        {
            _callHint = CreateCompassLabel("V3ConfirmedCallHint", font, 28f, Color.white, 0);
            _callHint.gameObject.SetActive(false);
            var go = new GameObject("V3ConfirmedDeclaration", typeof(RectTransform), typeof(CanvasRenderer), typeof(RawImage));
            go.transform.SetParent(transform, false);
            var rect = (RectTransform)go.transform;
            rect.anchorMin = rect.anchorMax = new Vector2(0f, 1f);
            rect.pivot = new Vector2(.5f, .5f);
            _declarationArt = go.GetComponent<RawImage>();
            _declarationArt.raycastTarget = false;
            _declarationArt.maskable = false;
            _declarationArt.enabled = false;
        }

        public bool BeginConfirmedDeclaration(V3DeclarationEffect kind, ulong sequence, uint ordinal, int screenSeat)
        {
            if (_motionMode != V3MotionMode.Normal || _currentState == null || !_currentState.IsPrivateAuthorized ||
                !isActiveAndEnabled || screenSeat < 0 || screenSeat > 3 || sequence == 0 ||
                (_hasDeclarationCoordinate && (sequence < _declarationSequence ||
                 (sequence == _declarationSequence && ordinal <= _declarationOrdinal)))) return false;
            _hasDeclarationCoordinate = true; _declarationSequence = sequence; _declarationOrdinal = ordinal;
            if (_declarationActive)
            {
                if (_pendingDeclarations.Count >= 8) return false;
                _pendingDeclarations.Enqueue((kind, screenSeat, sequence, ordinal));
                return true;
            }
            StartDeclaration(kind, screenSeat, sequence, ordinal);
            return true;
        }

        private void StartDeclaration(V3DeclarationEffect kind, int screenSeat, ulong sequence, uint ordinal)
        {
            ReportPublicCall(sequence, ordinal, screenSeat, "declaration-started", kind.ToString());
            _declarationKind = kind; _declarationSeat = screenSeat;
            _declarationStart = (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
            if (_declarationArt != null)
            {
                var glyph = V3ShoutArt.For(kind);
                _declarationArt.texture = glyph.Texture;
                _declarationArt.uvRect = glyph.UV;
                _declarationAspect = glyph.Aspect;
            }
            if (_callHint != null)
            {
                _callHint.text = kind switch
                {
                    V3DeclarationEffect.Chi => "吃", V3DeclarationEffect.Pon => "碰",
                    V3DeclarationEffect.Kan => "杠", V3DeclarationEffect.Riichi => "立直",
                    V3DeclarationEffect.Tsumo => "自摸", V3DeclarationEffect.Ron => "荣和",
                    _ => string.Empty
                };
            }
            _declarationActive = true;
            TickDeclarations(_declarationStart);
        }

        private void TickDeclarations(long now)
        {
            if (!_declarationActive || _callHint == null || _declarationArt == null) return;
            float seconds = Mathf.Max(0f, (now - _declarationStart) / 1000f);
            bool call = _declarationKind == V3DeclarationEffect.Chi || _declarationKind == V3DeclarationEffect.Pon || _declarationKind == V3DeclarationEffect.Kan;
            float duration = call ? .30f : _declarationKind == V3DeclarationEffect.Ron ? .94f :
                _declarationKind == V3DeclarationEffect.Tsumo ? 1.05f : .78f;
            if (seconds >= duration)
            {
                _declarationActive = false; _callHint.gameObject.SetActive(false); _declarationArt.enabled = false;
                if (_pendingDeclarations.Count > 0)
                {
                    var next = _pendingDeclarations.Dequeue(); StartDeclaration(next.kind, next.seat, next.sequence, next.ordinal);
                }
                return;
            }
            Rect bounds = ((RectTransform)transform).rect;
            float sx = bounds.width / 1080f, sy = bounds.height / 600f;
            bool hasArt = _declarationArt.texture != null;
            _declarationArt.enabled = hasArt;
            _callHint.gameObject.SetActive(call || !hasArt);
            if (call || !hasArt)
            {
                Vector2 p = !call ? new Vector2(540, 262.5f) :
                    _declarationSeat == 0 ? new Vector2(540, 420) : _declarationSeat == 1 ? new Vector2(240, 275) :
                    _declarationSeat == 2 ? new Vector2(540, 105) : new Vector2(840, 275);
                var position = new Vector2(p.x * sx, -p.y * sy);
                float alpha = Mathf.Min(1f, seconds / .08f) * Mathf.Clamp01((duration - seconds) / .10f);
                _callHint.rectTransform.anchoredPosition = position;
                _callHint.color = hasArt ? Color.clear : new Color(1f, .92f, .65f, alpha);
                if (!hasArt) return;
                var hint = _declarationArt.rectTransform;
                hint.localRotation = Quaternion.identity;
                hint.anchoredPosition = position;
                float height = 64f * Mathf.Min(sx, sy);
                hint.sizeDelta = new Vector2(height * _declarationAspect, height);
                _declarationArt.color = new Color(1, 1, 1, alpha);
                return;
            }
            bool ron = _declarationKind == V3DeclarationEffect.Ron, tsumo = _declarationKind == V3DeclarationEffect.Tsumo;
            float Smooth(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }
            float inTime = tsumo ? .14f : ron ? .09f : .10f;
            float enter = 1f - Mathf.Pow(1f - Mathf.Clamp01(seconds / inTime), 3f);
            float settle = Smooth((seconds - inTime) / .145f), exit = Smooth((seconds - duration + .16f) / .16f);
            float peak = ron ? 1.16f : tsumo ? 1.10f : 1.07f;
            float scale = Mathf.Lerp(ron ? 1.62f : tsumo ? .52f : .82f, peak, enter) - (peak - 1f) * settle;
            float width = (ron ? 284f : tsumo ? 266f : 246f) * Mathf.Min(sx, sy) * scale * (1f + .04f * exit);
            Vector2 from = ron ? new Vector2(-55f, -15f) : tsumo ? new Vector2(0, -80f) : new Vector2(260f, 0);
            float lift = settle >= 1f ? 0f : Mathf.Sin(Mathf.PI * settle) * (tsumo ? 8f : 2.5f);
            Vector2 offset = from * (1f - enter) + Vector2.up * (12f * exit + lift);
            RectTransform art = _declarationArt.rectTransform;
            art.anchoredPosition = new Vector2((540f + offset.x) * sx, (-262.5f + offset.y) * sy);
            art.localRotation = Quaternion.Euler(0, 0, (ron ? -9f : tsumo ? 6f : -4f) * (1f - enter));
            art.sizeDelta = new Vector2(width, width / _declarationAspect);
            _declarationArt.color = new Color(1, 1, 1, Smooth(seconds / .045f) * (1f - exit));
        }

        public void CancelDeclarations(bool resetCoordinate = false) => ClearDeclarations(resetCoordinate);

        private void ClearDeclarations(bool resetCoordinate)
        {
            _declarationActive = false;
            _pendingDeclarations.Clear();
            if (_callHint != null) _callHint.gameObject.SetActive(false);
            if (_declarationArt != null) _declarationArt.enabled = false;
            if (resetCoordinate) { _hasDeclarationCoordinate = false; _declarationSequence = 0; _declarationOrdinal = 0; }
        }
    }
}
