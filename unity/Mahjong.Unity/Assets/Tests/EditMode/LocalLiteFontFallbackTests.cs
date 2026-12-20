#if UNITY_EDITOR
using Mahjong.Unity.UI;
using Mahjong.Unity.Spectator;
using Mahjong.Unity.App;
using NUnit.Framework;
using System.Reflection;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEditor;
using Mahjong.Unity.Table;
using System.Threading.Tasks;
using Mahjong.Domain.Stacking;

namespace Mahjong.Unity.Tests.EditMode
{
    public sealed class LocalLiteFontFallbackTests
    {
        private sealed class PendingOpeningChoice : ILocalLiteOpeningPreparation, ILocalLiteOpeningPreparationFeedback
        {
            public long RemainingMilliseconds { get; set; } = 10000;
            public int ReadyCount => 3;
            public bool CanFinalize { get; set; }
            public bool Accept { get; set; }
            public LocalLiteOpeningRejection LastRejection { get; set; } = LocalLiteOpeningRejection.Unknown;
            public int Calls { get; private set; }
            public bool SubmitOwn(ShuffleTarget? target, bool seeThrough) { Calls++; return Accept; }
        }

        [Test]
        public void OpeningChoice_RealRouterAdapterReportsInvalidTargetAndFinalizesWhenAllSeatsReady()
        {
            UiInputLifecycle.ResetForTest();
            FontFallbackResolver.WindowsSystemFontProviderForTest = (_, _) => null;
            var root = new GameObject("RealOpeningChoice", typeof(RectTransform), typeof(Canvas));
            try
            {
                var authority = Mahjong.LocalHost.LocalOpeningPreparation.Begin();
                var adapterType = typeof(AppRouter).GetNestedType("PreparedOpening", BindingFlags.NonPublic)!;
                var choice = (ILocalLiteOpeningPreparation)System.Activator.CreateInstance(adapterType, authority)!;
                int ready = 0;
                var dialog = LocalLiteOpeningPreparationDialog.Show(MakeButton(root.transform, "Template", "template"), choice, () => ready++);
                var target = typeof(LocalLiteOpeningPreparationDialog).GetField("_target", BindingFlags.Instance | BindingFlags.NonPublic)!;
                target.SetValue(dialog, (ShuffleTarget)255);
                var update = typeof(LocalLiteOpeningPreparationDialog).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic)!;
                Assert.DoesNotThrow(() => update.Invoke(dialog, null));
                Button confirm = dialog.transform.Find("OpeningChoiceConfirm")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                Assert.DoesNotThrow(() => confirm.onClick.Invoke());
                Assert.AreEqual(LocalLiteOpeningRejection.InvalidTarget, ((ILocalLiteOpeningPreparationFeedback)choice).LastRejection);
                Assert.AreEqual(3, choice.ReadyCount);
                Assert.IsNull(target.GetValue(dialog));
                Assert.IsTrue(confirm.interactable);
                Assert.DoesNotThrow(() => update.Invoke(dialog, null));
                UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                confirm.onClick.Invoke();
                Assert.AreEqual(4, choice.ReadyCount);
                Assert.IsTrue(choice.CanFinalize);
                Assert.AreEqual(1, ready);
                Assert.IsFalse(choice.SubmitOwn(null, false));
                Assert.AreEqual(LocalLiteOpeningRejection.AlreadySubmitted,
                    ((ILocalLiteOpeningPreparationFeedback)choice).LastRejection);
            }
            finally
            {
                FontFallbackResolver.WindowsSystemFontProviderForTest = null;
                UiInputLifecycle.ResetForTest();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [TestCase(LocalLiteOpeningRejection.InvalidTarget, "Invalid target", true)]
        [TestCase(LocalLiteOpeningRejection.Frozen, "Preparation closed", false)]
        [TestCase(LocalLiteOpeningRejection.Expired, "Preparation expired", false)]
        [TestCase(LocalLiteOpeningRejection.AlreadySubmitted, "Choice already submitted", false)]
        public void OpeningChoice_ReportsAuthorityRejectionAndOnlyRetryableChoiceRemainsEnabled(
            LocalLiteOpeningRejection rejection, string expected, bool retryable)
        {
            UiInputLifecycle.ResetForTest();
            FontFallbackResolver.WindowsSystemFontProviderForTest = (_, _) => null;
            var root = new GameObject("OpeningChoiceRejection", typeof(RectTransform), typeof(Canvas));
            try
            {
                var choice = new PendingOpeningChoice { LastRejection = rejection };
                var dialog = LocalLiteOpeningPreparationDialog.Show(MakeButton(root.transform, "Template", "template"), choice, () => Assert.Fail("Must not finalize"));
                Button confirm = dialog.transform.Find("OpeningChoiceConfirm")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                confirm.onClick.Invoke();
                StringAssert.Contains(expected, dialog.transform.Find("OpeningChoiceStatus")!.GetComponent<Text>().text);
                Assert.AreEqual(retryable, confirm.interactable);
                if (!retryable)
                {
                    UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                    confirm.onClick.Invoke();
                    Assert.AreEqual(1, choice.Calls);
                }
            }
            finally
            {
                FontFallbackResolver.WindowsSystemFontProviderForTest = null;
                UiInputLifecycle.ResetForTest();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void OpeningChoice_RejectionCanBeRetriedAndAcceptedChoiceWaitsOnce()
        {
            UiInputLifecycle.ResetForTest();
            FontFallbackResolver.WindowsSystemFontProviderForTest = (_, _) => null;
            var root = new GameObject("OpeningChoicePending", typeof(RectTransform), typeof(Canvas));
            try
            {
                var choice = new PendingOpeningChoice();
                int ready = 0;
                var dialog = LocalLiteOpeningPreparationDialog.Show(MakeButton(root.transform, "Template", "template"), choice, () => ready++);
                Button confirm = dialog.transform.Find("OpeningChoiceConfirm")!.GetComponent<Button>();
                Text status = dialog.transform.Find("OpeningChoiceStatus")!.GetComponent<Text>();
                UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                confirm.onClick.Invoke();
                Assert.AreEqual(1, choice.Calls);
                StringAssert.Contains("not accepted", status.text);
                Assert.IsTrue(confirm.interactable);
                choice.Accept = true;
                UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                confirm.onClick.Invoke();
                Assert.AreEqual(2, choice.Calls);
                Assert.IsFalse(confirm.interactable);
                StringAssert.Contains("preparing round", status.text);
                UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                confirm.onClick.Invoke();
                Assert.AreEqual(2, choice.Calls);
                Assert.AreEqual(0, ready);
                choice.CanFinalize = true;
                Invoke(dialog, "Update");
                Assert.AreEqual(1, ready);
            }
            finally
            {
                FontFallbackResolver.WindowsSystemFontProviderForTest = null;
                UiInputLifecycle.ResetForTest();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void OpeningChoice_TimeoutUsesExistingFinalizePathWithoutSubmitting()
        {
            UiInputLifecycle.ResetForTest();
            var root = new GameObject("OpeningChoiceTimeout", typeof(RectTransform), typeof(Canvas));
            try
            {
                var choice = new PendingOpeningChoice { RemainingMilliseconds = 0, CanFinalize = true };
                int ready = 0;
                var dialog = LocalLiteOpeningPreparationDialog.Show(MakeButton(root.transform, "Template", "template"), choice, () => ready++);
                Invoke(dialog, "Update");
                Assert.AreEqual(1, ready);
                Assert.AreEqual(0, choice.Calls);
            }
            finally
            {
                UiInputLifecycle.ResetForTest();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void Phase5Wall_BundledFontCoversAllDynamicLabelsAndTileNames()
        {
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Art/UI/Fonts/NotoSansSC-Regular SDF.asset");
            var required = Resources.Load<TextAsset>("V3/phase5-wall-font-characters");
            Assert.IsNotNull(font);
            Assert.IsNotNull(required);
            string text = required!.text.Replace("\n", "").Replace("\r", "");
            for (uint tile = 0; tile < 136; tile++) text += TileTextHelper.FormatTile(tile);
            foreach (PlayerBeamSwapSlotKind kind in new[] { PlayerBeamSwapSlotKind.Wall, PlayerBeamSwapSlotKind.DeadWall, PlayerBeamSwapSlotKind.Replacement })
                text += TileTextHelper.FormatBeamSwapSlotKind(kind, 135);
            Assert.IsTrue(font!.TryAddCharacters(text, out string missing), "Bundled Phase 5 font is missing: " + missing);
            Assert.IsFalse(font.TryAddCharacters("\u0378", out _), "The missing-glyph negative control must fail.");
        }
        [Test]
        public void Settlement_BundledTmpFontRendersSettlementStatusAndPaymentGlyphs()
        {
            UiThemeProvider.EnsureLineBreakingRules();
            var font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Art/UI/Fonts/NotoSansSC-Regular SDF.asset");
            Assert.IsNotNull(font);
            var root = new GameObject("SettlementGlyphs", typeof(RectTransform), typeof(Canvas));
            try
            {
                var labelObject = new GameObject("SettlementLabel", typeof(RectTransform), typeof(TextMeshProUGUI));
                labelObject.transform.SetParent(root.transform, false);
                var label = labelObject.GetComponent<TextMeshProUGUI>();
                label.font = font;
                label.rectTransform.sizeDelta = new Vector2(1800, 800);
                string[] cases = {
                    "下局未开始，可以重试", "（5.0 秒后开始下局）", "（1.5 秒后开始下局）",
                    "整局点数变动: +12000", "【整局点数变动（支付明细暂无）】",
                    "【点棒收付变动】\n权威点棒明细暂无", "【结算后点棒】: 数据暂无",
                    "和牌者", "终局", "供托", "支付"
                };
                foreach (string value in cases)
                {
                    foreach (char character in value)
                        if (character != '\n' && character != '\r')
                            Assert.IsTrue(font.HasCharacter(character, false, true), value + " missing glyph U+" + ((int)character).ToString("X4"));
                    label.text = value;
                    label.ForceMeshUpdate(true, true);
                    Assert.AreEqual(value.Length, label.textInfo.characterCount, value);
                    for (int i = 0; i < value.Length; i++)
                        Assert.AreEqual(value[i], label.textInfo.characterInfo[i].character, value + " index " + i);
                }
                Assert.IsFalse(font.HasCharacter('\u0378', false, true), "Missing-glyph negative control must fail.");
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        [Test]
        public void WindowsFallback_ProvidesEveryLiteMenuGlyph()
        {
            const string label = "\u6D4B\u8BD5\u5C40\u9762";
            Font font = FontFallbackResolver.CreateWindowsSystemFont(label, 32);
            Assert.IsNotNull(font);
            foreach (char character in label)
                Assert.IsTrue(font.GetCharacterInfo(character, out _, 32, FontStyle.Normal), "Missing glyph U+" + ((int)character).ToString("X4"));
        }

        [Test]
        public void LocalTileFaces_CoverEveryEntityIncludingRedFives()
        {
            System.Type type = typeof(Mahjong.Unity.Table.TileTextHelper).Assembly
                .GetType("Mahjong.Unity.Table.TileFaceSprites")!;
            Assert.IsNotNull(type);
            MethodInfo resourceName = type.GetMethod("ResourceName", BindingFlags.Static | BindingFlags.NonPublic)!;
            MethodInfo get = type.GetMethod("Get", BindingFlags.Static | BindingFlags.NonPublic)!;
            for (uint id = 0; id < 136; id++)
            {
                string name = (string)resourceName.Invoke(null, new object[] { id })!;
                Assert.IsNotNull(Resources.Load<Sprite>("TileFaces/" + name), "Missing image for tile " + id);
                Assert.IsNotNull(get.Invoke(null, new object[] { id }), "Missing sprite for tile " + id);
            }
            Assert.AreEqual("man5r", resourceName.Invoke(null, new object[] { 19u }));
            Assert.AreEqual("sou5r", resourceName.Invoke(null, new object[] { 55u }));
            Assert.AreEqual("pin5r", resourceName.Invoke(null, new object[] { 91u }));
        }

        [Test]
        public void LiteMenuAndSettlementActions_HaveOneReadableLabelWhenOsFontIsUnavailable()
        {
            UiInputLifecycle.ResetForTest();
            FontFallbackResolver.WindowsSystemFontProviderForTest = (_, _) => null;
            var root = new GameObject("LiteLabels");
            try
            {
                Button play = MakeButton(root.transform, "Play", "template");
                Button quit = MakeButton(root.transform, "Quit", "template");
                var titleObject = new GameObject("Title");
                titleObject.transform.SetParent(root.transform, false);
                var title = titleObject.AddComponent<TextMeshProUGUI>();
                var menu = root.AddComponent<MenuPresenter>();
                Set(menu, "_playButton", play);
                Set(menu, "_quitButton", quit);
                Set(menu, "_titleText", title);
                Invoke(menu, "ConfigureLiteMenu");
                AssertVisibleLabel(play.gameObject, "New game");
                AssertVisibleLabel(quit.gameObject, "Exit");
                Button test = root.transform.Find("LocalLiteTestButton")!.GetComponent<Button>();
                AssertVisibleLabel(test.gameObject, "Test cases");
                Button characterMenu = root.transform.Find("LocalLiteCharacterMenuButton")!.GetComponent<Button>();
                AssertVisibleLabel(characterMenu.gameObject, "Character: Player");
                UiInputLifecycle.Instance.NotifySubmit(characterMenu.gameObject);
                characterMenu.onClick.Invoke();
                Button player = root.transform.Find("LocalLiteCharacter-player")!.GetComponent<Button>();
                Button octopus = root.transform.Find("LocalLiteCharacter-octopus")!.GetComponent<Button>();
                AssertVisibleLabel(player.gameObject, "> Player");
                AssertVisibleLabel(octopus.gameObject, "Octopus");

                Button back = MakeButton(root.transform, "SettlementBack", "template");
                var settlement = root.AddComponent<SettlementPresenter>();
                Set(settlement, "_backButton", back);
                Invoke(settlement, "ConfigureLiteActions");
                Button restart = root.transform.Find("LocalLiteRestartButton")!.GetComponent<Button>();
                AssertVisibleLabel(back.gameObject, "Back to menu");
                AssertVisibleLabel(restart.gameObject, "New round");
                Assert.IsNull(root.transform.Find("LocalLiteOpeningShuffleButton"));
            }
            finally
            {
                FontFallbackResolver.WindowsSystemFontProviderForTest = null;
                UiInputLifecycle.ResetForTest();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public void RunContext_ChangesFixtureToRandomAndReportsWriteFailureWithoutLockingCaller()
        {
            LocalLiteRunContext.ResetForTest();
            string root = System.IO.Path.Combine(Application.temporaryCachePath, "lite-run-context-" + System.Guid.NewGuid().ToString("N"));
            LocalLiteRunContext.Initialize(root, "test", "build", "identity");
            LocalLiteRunContext.SetCharacter("octopus");
            StringAssert.Contains("\"characterId\":\"octopus\"", System.IO.File.ReadAllText(System.IO.Path.Combine(root, "run.json")));
            Assert.IsTrue(LocalLiteRunContext.RecordStage("pon", "table"));
            Assert.IsTrue(LocalLiteRunContext.RecordStage(null, "starting"));
            Assert.AreEqual("random", LocalLiteRunContext.CurrentCaseId);
            StringAssert.Contains("\"caseId\":\"random\"", System.IO.File.ReadAllText(System.IO.Path.Combine(root, "current-case.json")));
            StringAssert.Contains("\"characterId\":\"octopus\"", System.IO.File.ReadAllText(System.IO.Path.Combine(root, "current-case.json")));

            string blocker = System.IO.Path.Combine(root, "file-is-not-a-directory");
            System.IO.File.WriteAllText(blocker, "kept");
            LocalLiteRunContext.Initialize(blocker, "test", "build", "identity");
            Assert.IsFalse(LocalLiteRunContext.RecordStage("chi", "starting"));
            Assert.AreEqual("LOCAL_LITE_DIAGNOSTICS_UNAVAILABLE", LocalLiteRunContext.LastFailure);
            LocalLiteRunContext.ResetForTest();
        }

        [Test]
        public async Task LiteMenu_ClickedOctopusFlowsIntoLocalStart()
        {
            UiInputLifecycle.ResetForTest();
            FontFallbackResolver.WindowsSystemFontProviderForTest = (_, _) => null;
            var root = new GameObject("LiteCharacterStart", typeof(RectTransform), typeof(Canvas));
            try
            {
                Button play = MakeButton(root.transform, "Play", "template");
                Button quit = MakeButton(root.transform, "Quit", "template");
                var menu = root.AddComponent<MenuPresenter>();
                var navigation = new LiteNavigationStub();
                menu.Initialize(navigation, true);
                Set(menu, "_playButton", play);
                Set(menu, "_quitButton", quit);
                Invoke(menu, "ConfigureLiteMenu");

                Button characterMenu = root.transform.Find("LocalLiteCharacterMenuButton")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(characterMenu.gameObject);
                characterMenu.onClick.Invoke();
                Button octopus = root.transform.Find("LocalLiteCharacter-octopus")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(octopus.gameObject);
                octopus.onClick.Invoke();
                Assert.AreEqual("octopus", typeof(MenuPresenter).GetField("_selectedCharacterId", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(menu));

                menu.OnPlayClicked();
                Button confirm = root.transform.Find("LocalLiteOpeningPreparationDialog/OpeningChoiceConfirm")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                confirm.onClick.Invoke();
                await Task.Yield();
                Assert.AreEqual("octopus", navigation.StartedCharacterId);
            }
            finally
            {
                FontFallbackResolver.WindowsSystemFontProviderForTest = null;
                UiInputLifecycle.ResetForTest();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [Test]
        public async Task OpeningShuffleChoiceFlowsFromMenuAndSettlementToNextRound()
        {
            UiInputLifecycle.ResetForTest();
            FontFallbackResolver.WindowsSystemFontProviderForTest = (_, _) => null;
            var root = new GameObject("OpeningShuffleChoice", typeof(RectTransform), typeof(Canvas));
            try
            {
                var navigation = new LiteNavigationStub();
                Button play = MakeButton(root.transform, "Play", "template");
                Button quit = MakeButton(root.transform, "Quit", "template");
                var menu = root.AddComponent<MenuPresenter>();
                menu.Initialize(navigation, true);
                Set(menu, "_playButton", play);
                Set(menu, "_quitButton", quit);
                Invoke(menu, "ConfigureLiteMenu");
                UiInputLifecycle.Instance.NotifySubmit(play.gameObject);
                menu.OnPlayClicked();
                Transform dialog = root.transform.Find("LocalLiteOpeningPreparationDialog")!;
                Assert.IsNotNull(dialog);
                Button opening = dialog.Find("OpeningTargetChoice")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(opening.gameObject);
                opening.onClick.Invoke();
                AssertVisibleLabel(opening.gameObject, "Opening shuffle: Kokushi (30)");
                StringAssert.Contains("Estimated 30", dialog.Find("OpeningChoiceStatus")!.GetComponent<Text>().text);
                Button seeThrough = dialog.Find("OpeningSeeThroughChoice")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(seeThrough.gameObject);
                seeThrough.onClick.Invoke();
                StringAssert.Contains("Estimated 40", dialog.Find("OpeningChoiceStatus")!.GetComponent<Text>().text);
                Button confirm = dialog.Find("OpeningChoiceConfirm")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(confirm.gameObject);
                confirm.onClick.Invoke();
                await Task.Yield();
                Assert.AreEqual(ShuffleTarget.Kokushi, navigation.StartedTarget);

                Button back = MakeButton(root.transform, "SettlementBack", "template");
                var settlement = root.AddComponent<SettlementPresenter>();
                settlement.Initialize(navigation);
                Set(settlement, "_backButton", back);
                Invoke(settlement, "ConfigureLiteActions");
                Button restart = root.transform.Find("LocalLiteRestartButton")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(restart.gameObject);
                restart.onClick.Invoke();
                Transform nextDialog = root.transform.Find("LocalLiteOpeningPreparationDialog")!;
                Assert.IsNotNull(nextDialog);
                Button nextOpening = nextDialog.Find("OpeningTargetChoice")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(nextOpening.gameObject);
                nextOpening.onClick.Invoke();
                Button nextConfirm = nextDialog.Find("OpeningChoiceConfirm")!.GetComponent<Button>();
                UiInputLifecycle.Instance.NotifySubmit(nextConfirm.gameObject);
                nextConfirm.onClick.Invoke();
                await Task.Yield();
                Assert.AreEqual(ShuffleTarget.Kokushi, navigation.RestartedTarget);
            }
            finally
            {
                FontFallbackResolver.WindowsSystemFontProviderForTest = null;
                UiInputLifecycle.ResetForTest();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public void LiteMenu_RepeatedCharacterSwitches_ReuseSingleLabelAndUniqueMarker(bool windowsFontAvailable)
        {
            UiInputLifecycle.ResetForTest();
            FontFallbackResolver.WindowsSystemFontProviderForTest = windowsFontAvailable
                ? null
                : ((_, _) => null);
            var root = new GameObject("LiteSwitchLabels");
            try
            {
                Button play = MakeButton(root.transform, "Play", "template");
                Button quit = MakeButton(root.transform, "Quit", "template");
                var menu = root.AddComponent<MenuPresenter>();
                Set(menu, "_playButton", play);
                Set(menu, "_quitButton", quit);
                Invoke(menu, "ConfigureLiteMenu");

                Button player = root.transform.Find("LocalLiteCharacter-player")!.GetComponent<Button>();
                Button octopus = root.transform.Find("LocalLiteCharacter-octopus")!.GetComponent<Button>();
                Button characterMenu = root.transform.Find("LocalLiteCharacterMenuButton")!.GetComponent<Button>();

                string expectedPlayerActive = windowsFontAvailable ? "\u2713 \u724C\u624B" : "> Player";
                string expectedPlayerInactive = windowsFontAvailable ? "\u724C\u624B" : "Player";
                string expectedOctopusActive = windowsFontAvailable ? "\u2713 \u516B\u722A\u9C7C" : "> Octopus";
                string expectedOctopusInactive = windowsFontAvailable ? "\u516B\u722A\u9C7C" : "Octopus";

                characterMenu.onClick.Invoke();
                AssertVisibleLabel(player.gameObject, expectedPlayerActive);
                AssertVisibleLabel(octopus.gameObject, expectedOctopusInactive);

                for (int cycle = 0; cycle < 3; cycle++)
                {
                    octopus.onClick.Invoke();
                    characterMenu.onClick.Invoke();
                    AssertSingleReusableLabel(player.gameObject, expectedPlayerInactive, windowsFontAvailable);
                    AssertSingleReusableLabel(octopus.gameObject, expectedOctopusActive, windowsFontAvailable);

                    player.onClick.Invoke();
                    characterMenu.onClick.Invoke();
                    AssertSingleReusableLabel(player.gameObject, expectedPlayerActive, windowsFontAvailable);
                    AssertSingleReusableLabel(octopus.gameObject, expectedOctopusInactive, windowsFontAvailable);
                }
            }
            finally
            {
                FontFallbackResolver.WindowsSystemFontProviderForTest = null;
                UiInputLifecycle.ResetForTest();
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        private static void AssertSingleReusableLabel(GameObject button, string expected, bool windowsFontAvailable)
        {
            AssertVisibleLabel(button, expected);
            int legacyNodes = 0;
            foreach (Transform child in button.GetComponentsInChildren<Transform>(true))
            {
                if (child.name == "LocalLiteSystemFontLabel")
                {
                    legacyNodes++;
                }
            }

            Assert.LessOrEqual(legacyNodes, 1, button.name + " must reuse at most one LocalLiteSystemFontLabel child");
            if (windowsFontAvailable)
            {
                Assert.AreEqual(1, legacyNodes, button.name + " should reuse its single LocalLiteSystemFontLabel node");
            }
        }

        private sealed class LiteNavigationStub : IAppNavigation, ILocalLiteNavigation,
            ILocalLiteOpeningShuffleNavigation, ILocalLitePreparationNavigation
        {
            private sealed class Choice : ILocalLiteOpeningPreparation
            {
                public long RemainingMilliseconds => 10000;
                public int ReadyCount => CanFinalize ? 4 : 3;
                public bool CanFinalize { get; private set; }
                public ShuffleTarget? Target { get; private set; }
                public bool SubmitOwn(ShuffleTarget? target, bool seeThrough)
                {
                    Target = target;
                    CanFinalize = true;
                    return true;
                }
            }
            public string? StartedCharacterId { get; private set; }
            public ShuffleTarget? StartedTarget { get; private set; }
            public ShuffleTarget? RestartedTarget { get; private set; }
            public bool IsLocalGameStartAvailable => true;
            public ILocalLiteOpeningPreparation BeginOpeningPreparation() => new Choice();
            public Task<LocalGameStartResult> StartPreparedLocalGameAsync(
                string? scenarioId, string characterId, ILocalLiteOpeningPreparation preparation)
            {
                StartedCharacterId = characterId;
                StartedTarget = ((Choice)preparation).Target;
                return Task.FromResult(LocalGameStartResult.Started());
            }
            public Task<LocalGameStartResult> RestartPreparedLocalGameAsync(ILocalLiteOpeningPreparation preparation)
            {
                RestartedTarget = ((Choice)preparation).Target;
                return Task.FromResult(LocalGameStartResult.Started());
            }
            public void OpenLobby() { }
            public void BackToMenu() { }
            public void RequestQuit() { }
            public Task<LocalGameStartResult> StartLocalGameAsync() => Task.FromResult(LocalGameStartResult.Started());
            public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId) => Task.FromResult(LocalGameStartResult.Started());
            public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId, string characterId)
            {
                StartedCharacterId = characterId;
                return Task.FromResult(LocalGameStartResult.Started());
            }
            public Task<LocalGameStartResult> RestartLocalGameAsync() => Task.FromResult(LocalGameStartResult.Started());
            public Task<LocalGameStartResult> StartLocalGameAsync(string? scenarioId, string characterId, ShuffleTarget? target)
            {
                StartedCharacterId = characterId;
                StartedTarget = target;
                return Task.FromResult(LocalGameStartResult.Started());
            }
            public Task<LocalGameStartResult> RestartLocalGameAsync(ShuffleTarget? target)
            {
                RestartedTarget = target;
                return Task.FromResult(LocalGameStartResult.Started());
            }
            public Task<bool> ReturnToMenuLiteAsync() => Task.FromResult(true);
        }

        private static Button MakeButton(Transform parent, string name, string label)
        {
            var buttonObject = new GameObject(name, typeof(RectTransform), typeof(Button));
            buttonObject.transform.SetParent(parent, false);
            var textObject = new GameObject("Label", typeof(RectTransform));
            textObject.transform.SetParent(buttonObject.transform, false);
            textObject.AddComponent<TextMeshProUGUI>().text = label;
            return buttonObject.GetComponent<Button>();
        }

        private static void AssertVisibleLabel(GameObject button, string expected)
        {
            var labels = new System.Collections.Generic.List<string>();
            foreach (TMP_Text text in button.GetComponentsInChildren<TMP_Text>(true))
                if (text.enabled && text.gameObject.activeInHierarchy) labels.Add(text.text);
            foreach (UnityEngine.UI.Text text in button.GetComponentsInChildren<UnityEngine.UI.Text>(true))
                if (text.enabled && text.gameObject.activeInHierarchy) labels.Add(text.text);
            Assert.AreEqual(1, labels.Count, button.name + " must expose exactly one visible text label");
            Assert.AreEqual(expected, labels[0], button.name);
        }

        private static void Set(object target, string field, object value) =>
            typeof(MenuPresenter).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

        private static void Set(object target, string field, Button value) =>
            target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(target, value);

        private static void Invoke(object target, string method) =>
            target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, null);
    }
}
#endif
