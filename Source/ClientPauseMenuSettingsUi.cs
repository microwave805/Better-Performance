#if CLIENT
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using Barotrauma;
using HarmonyLib;
using Microsoft.Xna.Framework;

namespace BaroTurbo;

internal static class ClientPauseMenuSettingsUi
{
    private const string PauseButtonTag = "BetterPerformancePauseButton";
    private const string SettingsOverlayTag = "BetterPerformanceSettingsOverlay";
    private const string DefaultHintText = "Changes apply immediately and save automatically. Console: betterperf help";
    private const int CustomFrameLimitTag = -2;
    private const int DefaultCustomFps = 125;

    private static readonly int[] FrameLimitPresets = { 60, 120, 144, 165, 240, 300, ClientFrameLimitOpt.RecommendedMaxFps };

    private static bool patched;
    private static PauseMenuSession? activeSession;

    internal static void Apply(Harmony harmony)
    {
        if (patched) { return; }

        MethodInfo? mTogglePauseMenu = typeof(GUI).GetMethod(
            nameof(GUI.TogglePauseMenu),
            BindingFlags.Static | BindingFlags.Public,
            null,
            Type.EmptyTypes,
            null);
        if (mTogglePauseMenu == null) { return; }

        try
        {
            harmony.Patch(
                mTogglePauseMenu,
                postfix: new HarmonyMethod(typeof(ClientPauseMenuSettingsUi), nameof(Post_GUI_TogglePauseMenu))
                {
                    priority = Priority.Low
                });
            patched = true;
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"Failed patching GUI.TogglePauseMenu: {ex.Message}");
        }
    }

    internal static void OnTick()
    {
        if (activeSession == null) { return; }

        if (!GUI.PauseMenuOpen || !ReferenceEquals(activeSession.PauseMenu, GUI.PauseMenu))
        {
            ReleaseSession(removeInjectedButton: false);
            return;
        }

        activeSession.OnTick();
    }

    internal static void OnRoundBoundary()
    {
        if (activeSession == null) { return; }

        if (GUI.PauseMenuOpen && ReferenceEquals(activeSession.PauseMenu, GUI.PauseMenu))
        {
            activeSession.RefreshIfOpen();
            return;
        }

        ReleaseSession(removeInjectedButton: false);
    }

    internal static void OnUnpatched()
    {
        ReleaseSession(removeInjectedButton: true);
        if (GUI.PauseMenu is { } pauseMenu)
        {
            CleanupLeftoverComponents(pauseMenu);
        }
        patched = false;
    }

    private static void CleanupLeftoverComponents(GUIFrame pauseMenu)
    {
        List<GUIComponent>? toDetach = null;
        foreach (GUIComponent? child in pauseMenu.GetAllChildren())
        {
            if (child?.UserData is string tag &&
                (string.Equals(tag, SettingsOverlayTag, StringComparison.Ordinal) ||
                 string.Equals(tag, PauseButtonTag, StringComparison.Ordinal)))
            {
                toDetach ??= new List<GUIComponent>();
                toDetach.Add(child);
            }
        }

        if (toDetach == null) { return; }

        for (int i = 0; i < toDetach.Count; i++)
        {
            GUIComponent comp = toDetach[i];
            ClearCallbacksRecursive(comp);
            GUIComponent? parent = comp.Parent;
            comp.RectTransform.Parent = null;
            if (parent is GUILayoutGroup layoutGroup)
            {
                layoutGroup.Recalculate();
            }
        }
    }

    private static void ClearCallbacksRecursive(GUIComponent root)
    {
        ClearComponentCallbacks(root);
        foreach (GUIComponent child in root.GetAllChildren())
        {
            ClearComponentCallbacks(child);
        }
    }

    private static void ClearComponentCallbacks(GUIComponent comp)
    {
        switch (comp)
        {
            case GUIButton btn:
                btn.OnClicked = null;
                break;
            case GUITickBox tb:
                tb.OnSelected = null;
                break;
            case GUIDropDown dd:
                dd.AfterSelected = null;
                break;
            case GUINumberInput ni:
                ni.OnValueEntered = null;
                ni.OnValueChanged = null;
                break;
        }
    }

    internal static bool HandleEscapeKey()
    {
        if (activeSession == null) { return false; }

        if (!GUI.PauseMenuOpen || !ReferenceEquals(activeSession.PauseMenu, GUI.PauseMenu))
        {
            ReleaseSession(removeInjectedButton: false);
            return false;
        }

        return activeSession.HandleEscapeKey();
    }

    internal static bool TryOpenFromConsole(out string failureReason)
    {
        if (Screen.Selected == GameMain.MainMenuScreen)
        {
            failureReason = "Pause menu is unavailable on the main menu. Join a lobby, round, or editor and press ESC.";
            return false;
        }

        if (GUI.PreventPauseMenuToggle)
        {
            failureReason = "Pause menu is currently blocked by another screen or prompt.";
            return false;
        }

        if (!GUI.PauseMenuOpen)
        {
            GUI.TogglePauseMenu();
        }

        if (!GUI.PauseMenuOpen || GUI.PauseMenu == null)
        {
            failureReason = "Could not open pause menu on the current screen.";
            return false;
        }

        if (activeSession == null || !ReferenceEquals(activeSession.PauseMenu, GUI.PauseMenu))
        {
            AttachToPauseMenu(GUI.PauseMenu);
        }

        if (activeSession == null)
        {
            failureReason = "Could not attach settings panel to the pause menu.";
            return false;
        }

        activeSession.OpenPanel();
        failureReason = string.Empty;
        return true;
    }

    private static void Post_GUI_TogglePauseMenu()
    {
        if (!GUI.PauseMenuOpen || GUI.PauseMenu == null)
        {
            ReleaseSession(removeInjectedButton: false);
            return;
        }

        try
        {
            AttachToPauseMenu(GUI.PauseMenu);
        }
        catch (Exception ex)
        {
            BaroTurboPlugin.LogWarning($"Failed to add pause menu settings button: {ex.Message}");
        }
    }

    private static void AttachToPauseMenu(GUIFrame pauseMenu)
    {
        if (activeSession != null)
        {
            if (ReferenceEquals(activeSession.PauseMenu, pauseMenu)) { return; }
            ReleaseSession(removeInjectedButton: false);
        }

        if (!TryFindPauseMenuContainers(pauseMenu, out GUIFrame? pauseMenuInner, out GUILayoutGroup? buttonContainer) ||
            pauseMenuInner == null ||
            buttonContainer == null)
        {
            return;
        }

        activeSession = new PauseMenuSession(pauseMenu, pauseMenuInner, buttonContainer);
    }

    private static void ReleaseSession(bool removeInjectedButton)
    {
        PauseMenuSession? prev = activeSession;
        activeSession = null;
        prev?.Dispose(removeInjectedButton);
    }

    private static bool TryFindPauseMenuContainers(
        GUIFrame pauseMenu,
        out GUIFrame? pauseMenuInner,
        out GUILayoutGroup? buttonContainer)
    {
        pauseMenuInner = null;
        buttonContainer = null;

        string resumeLabel = TextManager.Get("PauseMenuResume").Value;
        string settingsLabel = TextManager.Get("PauseMenuSettings").Value;

        foreach (GUIComponent child in pauseMenu.Children)
        {
            if (child is not GUIFrame frame) { continue; }
            if (string.Equals(frame.UserData as string, SettingsOverlayTag, StringComparison.Ordinal)) { continue; }

            foreach (GUIComponent subChild in frame.Children)
            {
                if (subChild is not GUILayoutGroup layoutGroup) { continue; }
                if (!ContainsPauseButton(layoutGroup, resumeLabel, settingsLabel)) { continue; }

                pauseMenuInner = frame;
                buttonContainer = layoutGroup;
                return true;
            }
        }

        return false;
    }

    private static bool ContainsPauseButton(GUILayoutGroup group, string resumeLabel, string settingsLabel)
    {
        foreach (GUIComponent child in group.Children)
        {
            if (child is not GUIButton btn) { continue; }
            string text = btn.Text.Value;
            if ((!string.IsNullOrEmpty(resumeLabel) && string.Equals(text, resumeLabel, StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrEmpty(settingsLabel) && string.Equals(text, settingsLabel, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool IsPresetMode(int mode)
    {
        return Array.IndexOf(FrameLimitPresets, mode) >= 0;
    }

    private sealed class PauseMenuSession
    {
        public readonly GUIFrame PauseMenu;
        private readonly GUIFrame pauseMenuInner;
        private readonly GUILayoutGroup buttonContainer;
        private readonly GUIButton pauseButton;

        private PanelWidgets? panel;
        private bool customFpsMode;
        private int lastCustomFps = DefaultCustomFps;
        private bool? lastShowForce;
        private bool syncingControls;
        private bool suppressSettingsChange;
        private bool dropDownWasSubscribed;
        private bool disposed;

        public PauseMenuSession(GUIFrame pauseMenu, GUIFrame pauseMenuInner, GUILayoutGroup buttonContainer)
        {
            PauseMenu = pauseMenu;
            this.pauseMenuInner = pauseMenuInner;
            this.buttonContainer = buttonContainer;

            pauseButton = InjectPauseMenuButton(pauseMenuInner, buttonContainer);
            BetterPerformanceSettings.Changed += OnSettingsChanged;
        }

        public void OpenPanel()
        {
            if (disposed) { return; }
            panel ??= BuildPanel();

            int mode = ClientFrameLimitOpt.FrameLimitOverrideMode;
            bool isNonPresetCustom = mode >= ClientFrameLimitOpt.MinCustomFps && !IsPresetMode(mode);
            customFpsMode = isNonPresetCustom;
            if (isNonPresetCustom)
            {
                lastCustomFps = mode;
            }

            pauseMenuInner.Visible = false;
            panel.Overlay.Visible = true;
            RefreshControls();
        }

        public void ClosePanel()
        {
            if (panel == null) { return; }
            ClearOwnedFocusAndPopup();
            panel.Overlay.Visible = false;
            pauseMenuInner.Visible = true;
        }

        public bool HandleEscapeKey()
        {
            if (panel == null || !panel.Overlay.Visible) { return false; }
            ClosePanel();
            return true;
        }

        public void OnTick()
        {
            if (panel == null || !panel.Overlay.Visible) { return; }

            GUIDropDown dropDown = panel.Controls.FrameLimitDropDown;
            bool isSub = ReferenceEquals(GUI.KeyboardDispatcher.Subscriber, dropDown);
            if (dropDownWasSubscribed && !isSub && dropDown.Dropped)
            {
                dropDown.Dropped = false;
            }
            dropDownWasSubscribed = isSub && dropDown.Dropped;
        }

        public void RefreshIfOpen()
        {
            if (panel is { Overlay.Visible: true })
            {
                RefreshControls();
            }
        }

        public void Dispose(bool removeInjectedButton)
        {
            if (disposed) { return; }
            disposed = true;

            BetterPerformanceSettings.Changed -= OnSettingsChanged;
            ClearOwnedFocusAndPopup();

            if (panel != null)
            {
                ControlsWidgets controls = panel.Controls;
                StatusWidgets status = panel.Status;
                controls.OptimizationsTickBox.OnSelected = null;
                controls.ThirdPartyModsTickBox.OnSelected = null;
                controls.HudCacheTickBox.OnSelected = null;
                controls.FrameLimitDropDown.AfterSelected = null;
                controls.CustomFpsInput.OnValueEntered = null;
                controls.CustomFpsInput.OnValueChanged = null;
                status.RunProfileButton.OnClicked = null;
                status.PrintStatusButton.OnClicked = null;
                status.ResetDefaultsButton.OnClicked = null;
                status.ForceEnableButton.OnClicked = null;
                panel.CloseButton.OnClicked = null;

                panel.Overlay.Visible = false;
                if (panel.Overlay.Parent != null)
                {
                    panel.Overlay.RectTransform.Parent = null;
                }
                panel = null;
            }
            lastShowForce = null;

            pauseMenuInner.Visible = true;
            pauseButton.OnClicked = null;

            if (removeInjectedButton && pauseButton.Parent != null)
            {
                pauseButton.RectTransform.Parent = null;
                buttonContainer.Recalculate();
            }
        }

        private void OnSettingsChanged()
        {
            if (syncingControls || suppressSettingsChange) { return; }
            customFpsMode = false;
            RefreshIfOpen();
        }

        private void ApplyFromUi(Action mutation)
        {
            suppressSettingsChange = true;
            try
            {
                mutation();
            }
            finally
            {
                suppressSettingsChange = false;
            }
            RefreshControls();
        }

        private void ClearOwnedFocusAndPopup()
        {
            dropDownWasSubscribed = false;
            if (panel == null) { return; }

            ControlsWidgets controls = panel.Controls;
            controls.FrameLimitDropDown.Dropped = false;
            if (ReferenceEquals(GUI.KeyboardDispatcher.Subscriber, controls.CustomFpsInput.TextBox))
            {
                controls.CustomFpsInput.TextBox.Deselect();
                GUI.KeyboardDispatcher.Subscriber = null;
            }
            else if (ReferenceEquals(GUI.KeyboardDispatcher.Subscriber, controls.FrameLimitDropDown))
            {
                GUI.KeyboardDispatcher.Subscriber = null;
            }
        }

        private GUIButton InjectPauseMenuButton(GUIFrame inner, GUILayoutGroup container)
        {
            if (container.FindChild(PauseButtonTag) is GUIButton existing)
            {
                existing.OnClicked = (_, _) =>
                {
                    OpenPanel();
                    return true;
                };
                return existing;
            }

            var button = new GUIButton(
                new RectTransform(new Vector2(1.0f, 0.1f), container.RectTransform),
                BaroTurboPlugin.DisplayName,
                style: "GUIButtonSmall")
            {
                UserData = PauseButtonTag,
                ToolTip = "Open Better Performance settings, frame rate limit, and profiler tools.",
                OnClicked = (_, _) =>
                {
                    OpenPanel();
                    return true;
                }
            };

            container.Recalculate();

            int totalButtonsHeight = 0;
            foreach (GUIComponent child in container.Children)
            {
                totalButtonsHeight += child.Rect.Height + container.AbsoluteSpacing;
            }

            float containerRelY = MathF.Max(0.1f, container.RectTransform.RelativeSize.Y);
            int neededMinHeight = (int)(totalButtonsHeight / containerRelY);
            inner.RectTransform.MinSize = new Point(
                inner.RectTransform.MinSize.X,
                Math.Max(inner.RectTransform.MinSize.Y, Math.Max(neededMinHeight, inner.RectTransform.MinSize.X)));
            container.Recalculate();

            if (button.TextBlock != null)
            {
                button.TextBlock.AutoScaleHorizontal = true;
            }

            return button;
        }

        private PanelWidgets BuildPanel()
        {
            int maxW = Math.Max(460, GameMain.GraphicsWidth - 40);
            int maxH = Math.Max(460, GameMain.GraphicsHeight - 40);
            var minSize = new Point(Math.Min(maxW, GUI.IntScale(580)), Math.Min(maxH, GUI.IntScale(560)));
            var maxSize = new Point(Math.Min(maxW, GUI.IntScale(860)), Math.Min(maxH, GUI.IntScale(840)));

            var overlay = new GUIFrame(
                new RectTransform(new Vector2(0.46f, 0.72f), PauseMenu.RectTransform, Anchor.Center)
                {
                    MinSize = minSize,
                    MaxSize = maxSize
                })
            {
                UserData = SettingsOverlayTag,
                Visible = false
            };

            var rootLayout = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.94f), overlay.RectTransform, Anchor.Center))
            {
                RelativeSpacing = 0.02f,
                Stretch = true
            };

            BuildHeader(rootLayout);
            ControlsWidgets controls = BuildControlsCard(rootLayout);
            StatusWidgets status = BuildStatusCard(rootLayout);
            GUIButton closeButton = BuildFooter(rootLayout);

            return new PanelWidgets(overlay, controls, status, closeButton);
        }

        private static void BuildHeader(GUILayoutGroup rootLayout)
        {
            _ = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.08f), rootLayout.RectTransform),
                BaroTurboPlugin.DisplayName,
                font: GUIStyle.LargeFont,
                textAlignment: Alignment.CenterLeft);
        }

        private ControlsWidgets BuildControlsCard(GUILayoutGroup rootLayout)
        {
            var card = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.45f), rootLayout.RectTransform),
                style: "InnerFrame");

            var layout = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.92f), card.RectTransform, Anchor.Center))
            {
                RelativeSpacing = 0.025f,
                Stretch = true
            };

            _ = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.12f), layout.RectTransform),
                "Optimization Settings",
                font: GUIStyle.SubHeadingFont);

            var optTick = new GUITickBox(
                new RectTransform(new Vector2(1.0f, 0.14f), layout.RectTransform),
                "Enable Performance Optimizations")
            {
                OnSelected = tb =>
                {
                    if (syncingControls) { return true; }
                    ApplyFromUi(() => BetterPerformanceSettings.SetOptimizationsEnabled(tb.Selected));
                    return true;
                }
            };

            var thirdPartyTick = new GUITickBox(
                new RectTransform(new Vector2(1.0f, 0.14f), layout.RectTransform),
                "Third-Party Mod Optimizations")
            {
                ToolTip = "Speeds up supported third-party mods and Home & Harbor DLC. Disable this if you believe you are having issues.",
                OnSelected = tb =>
                {
                    if (syncingControls) { return true; }
                    ApplyFromUi(() => BetterPerformanceSettings.SetThirdPartyModOptimizationsEnabled(tb.Selected));
                    return true;
                }
            };

            var hudTick = new GUITickBox(
                new RectTransform(new Vector2(1.0f, 0.14f), layout.RectTransform),
                "HUD Draw Cache")
            {
                ToolTip = "Caches character HUD drawing between simulation ticks.",
                OnSelected = tb =>
                {
                    if (syncingControls) { return true; }
                    ApplyFromUi(() => BetterPerformanceSettings.SetHudCacheEnabled(tb.Selected));
                    return true;
                }
            };

            var fpsRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.20f), layout.RectTransform),
                isHorizontal: true,
                childAnchor: Anchor.CenterLeft)
            {
                RelativeSpacing = 0.02f
            };

            _ = new GUITextBlock(
                new RectTransform(new Vector2(0.28f, 1.0f), fpsRow.RectTransform),
                "Frame Rate Limit",
                textAlignment: Alignment.CenterLeft)
            {
                ToolTip = $"Controls the client FPS limiter. Auto caps gameplay at {ClientFrameLimitOpt.RecommendedMaxFps} FPS and menus at 300 FPS."
            };

            var fpsDrop = new GUIDropDown(
                new RectTransform(new Vector2(0.68f, 0.90f), fpsRow.RectTransform),
                elementCount: 8);
            fpsDrop.AddItem($"Auto ({ClientFrameLimitOpt.RecommendedMaxFps} game / 300 menu)", ClientFrameLimitOpt.AutoMode);
            fpsDrop.AddItem("Uncapped", ClientFrameLimitOpt.UncappedMode);
            for (int i = 0; i < FrameLimitPresets.Length; i++)
            {
                int preset = FrameLimitPresets[i];
                fpsDrop.AddItem($"{preset} FPS", preset);
            }
            fpsDrop.AddItem("Custom FPS...", CustomFrameLimitTag);
            fpsDrop.AfterSelected = (_, userData) =>
            {
                if (syncingControls || userData is not int selectedMode) { return true; }
                ApplyFromUi(() =>
                {
                    if (selectedMode == CustomFrameLimitTag)
                    {
                        customFpsMode = true;
                        int targetFps = Math.Clamp(lastCustomFps, ClientFrameLimitOpt.MinCustomFps, ClientFrameLimitOpt.MaxCustomFps);
                        BetterPerformanceSettings.TrySetFrameLimitMode(targetFps);
                    }
                    else
                    {
                        customFpsMode = false;
                        BetterPerformanceSettings.TrySetFrameLimitMode(selectedMode);
                    }
                });
                return true;
            };

            var customInput = new GUINumberInput(
                new RectTransform(new Vector2(0.20f, 0.90f), fpsRow.RectTransform),
                NumberType.Int)
            {
                MinValueInt = ClientFrameLimitOpt.MinCustomFps,
                MaxValueInt = ClientFrameLimitOpt.MaxCustomFps,
                ToolTip = $"Custom FPS cap ({ClientFrameLimitOpt.MinCustomFps} to {ClientFrameLimitOpt.MaxCustomFps}). Press Enter to apply.",
                OnValueEntered = ApplyCustomFpsInput,
                OnValueChanged = input =>
                {
                    if (!input.TextBox.Selected)
                    {
                        ApplyCustomFpsInput(input);
                    }
                }
            };

            var hintText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.135f), layout.RectTransform),
                DefaultHintText,
                textColor: Color.LightGray,
                font: GUIStyle.SmallFont,
                wrap: true);

            return new ControlsWidgets(optTick, thirdPartyTick, hudTick, fpsRow, fpsDrop, customInput, hintText);
        }

        private StatusWidgets BuildStatusCard(GUILayoutGroup rootLayout)
        {
            var card = new GUIFrame(
                new RectTransform(new Vector2(1.0f, 0.33f), rootLayout.RectTransform),
                style: "InnerFrame");

            var layout = new GUILayoutGroup(
                new RectTransform(new Vector2(0.94f, 0.90f), card.RectTransform, Anchor.Center))
            {
                RelativeSpacing = 0.04f,
                Stretch = true
            };

            _ = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.14f), layout.RectTransform),
                "Status & Tools",
                font: GUIStyle.SubHeadingFont);

            var statusText = new GUITextBlock(
                new RectTransform(new Vector2(1.0f, 0.56f), layout.RectTransform),
                string.Empty,
                font: GUIStyle.SmallFont,
                textAlignment: Alignment.TopLeft,
                wrap: true)
            {
                OverflowClip = true
            };

            var toolsRow = new GUILayoutGroup(
                new RectTransform(new Vector2(1.0f, 0.22f), layout.RectTransform),
                isHorizontal: true)
            {
                RelativeSpacing = 0.02f
            };

            var runProfileBtn = new GUIButton(
                new RectTransform(new Vector2(0.32f, 1.0f), toolsRow.RectTransform),
                "Run 5s Profile")
            {
                OnClicked = (_, _) =>
                {
                    if (Screen.Selected != GameMain.GameScreen) { return false; }
                    ClosePanel();
                    if (GUI.PauseMenuOpen) { GUI.TogglePauseMenu(); }
                    PerfProfiler.HandleCommand(new[] { "5" });
                    return true;
                }
            };

            var printStatusBtn = new GUIButton(
                new RectTransform(new Vector2(0.32f, 1.0f), toolsRow.RectTransform),
                "Print Status")
            {
                ToolTip = "Print detailed module status and hit counters to the F3 console.",
                OnClicked = (_, _) =>
                {
                    BetterPerformanceCommands.PrintStatusToConsole();
                    return true;
                }
            };

            var resetBtn = new GUIButton(
                new RectTransform(new Vector2(0.32f, 1.0f), toolsRow.RectTransform),
                "Reset Defaults")
            {
                ToolTip = "Restore default settings (Optimizations ON, Third-Party Mod Opts ON, HUD Cache ON, Frame Limit Auto).",
                OnClicked = (_, _) =>
                {
                    ApplyFromUi(() =>
                    {
                        customFpsMode = false;
                        BetterPerformanceSettings.ResetDefaults();
                    });
                    return true;
                }
            };

            var forceBtn = new GUIButton(
                new RectTransform(new Vector2(0.23f, 1.0f), toolsRow.RectTransform),
                "Force Enable",
                color: GUIStyle.Orange)
            {
                ToolTip = "Bypass automatic IL and mod hash mismatch skips after a game or mod update.",
                Visible = false,
                IgnoreLayoutGroups = true,
                OnClicked = (_, _) =>
                {
                    ApplyFromUi(() => BetterPerformanceSettings.SetOptimizationsEnabled(true, forceIgnoreFingerprints: true));
                    return true;
                }
            };

            return new StatusWidgets(statusText, toolsRow, runProfileBtn, printStatusBtn, resetBtn, forceBtn);
        }

        private GUIButton BuildFooter(GUILayoutGroup rootLayout)
        {
            var closeBtn = new GUIButton(
                new RectTransform(new Vector2(1.0f, 0.08f), rootLayout.RectTransform),
                "Close")
            {
                OnClicked = (_, _) =>
                {
                    ClosePanel();
                    if (GUI.PauseMenuOpen) { GUI.TogglePauseMenu(); }
                    return true;
                }
            };

            if (closeBtn.TextBlock != null)
            {
                closeBtn.TextBlock.AutoScaleHorizontal = true;
            }

            return closeBtn;
        }

        private void ApplyCustomFpsInput(GUINumberInput input)
        {
            if (syncingControls) { return; }
            int fps = Math.Clamp(input.IntValue, ClientFrameLimitOpt.MinCustomFps, ClientFrameLimitOpt.MaxCustomFps);
            ApplyFromUi(() =>
            {
                customFpsMode = true;
                lastCustomFps = fps;
                BetterPerformanceSettings.TrySetFrameLimitMode(fps);
            });
        }

        private void RefreshControls()
        {
            if (panel == null) { return; }

            syncingControls = true;
            try
            {
                RuntimeStatusSnapshot snap = BaroTurboPlugin.GetRuntimeStatusSnapshot();
                bool turboOn = snap.TurboEnabled;
                ControlsWidgets controls = panel.Controls;
                StatusWidgets status = panel.Status;

                controls.OptimizationsTickBox.SetSelected(turboOn, callOnSelected: false);
                controls.ThirdPartyModsTickBox.SetSelected(snap.ThirdPartyModOptimizationsEnabled, callOnSelected: false);
                controls.ThirdPartyModsTickBox.Enabled = turboOn;
                controls.HudCacheTickBox.SetSelected(ClientDrawMapAndHudCacheOpt.HudCacheEnabled, callOnSelected: false);
                controls.HudCacheTickBox.Enabled = turboOn;

                int mode = ClientFrameLimitOpt.FrameLimitOverrideMode;
                bool isNonPresetCustom = mode >= ClientFrameLimitOpt.MinCustomFps && !IsPresetMode(mode);
                if (isNonPresetCustom)
                {
                    lastCustomFps = mode;
                }
                else if (mode <= ClientFrameLimitOpt.UncappedMode)
                {
                    customFpsMode = false;
                }

                bool showCustom = customFpsMode || isNonPresetCustom;
                controls.FrameLimitDropDown.Enabled = turboOn;
                controls.FrameLimitDropDown.ButtonEnabled = turboOn;
                if (!turboOn)
                {
                    controls.FrameLimitDropDown.Dropped = false;
                }
                controls.FrameLimitDropDown.SelectItem(showCustom ? CustomFrameLimitTag : mode);

                controls.CustomFpsInput.Visible = showCustom;
                controls.CustomFpsInput.IgnoreLayoutGroups = !showCustom;
                controls.CustomFpsInput.Enabled = turboOn && showCustom;
                if (!controls.CustomFpsInput.TextBox.Selected)
                {
                    controls.CustomFpsInput.IntValue = Math.Clamp(
                        isNonPresetCustom ? mode : lastCustomFps,
                        ClientFrameLimitOpt.MinCustomFps,
                        ClientFrameLimitOpt.MaxCustomFps);
                }

                controls.FrameLimitDropDown.RectTransform.RelativeSize = new Vector2(showCustom ? 0.48f : 0.70f, 0.90f);
                controls.CustomFpsInput.RectTransform.RelativeSize = new Vector2(0.20f, 0.90f);
                controls.FpsRow.Recalculate();

                bool highFpsWarning = mode == ClientFrameLimitOpt.UncappedMode || mode > ClientFrameLimitOpt.RecommendedMaxFps;
                controls.HintText.Text = highFpsWarning
                    ? $"Warning: Above {ClientFrameLimitOpt.RecommendedMaxFps} FPS or Uncapped may cause frame pacing stalls on some GPUs."
                    : DefaultHintText;
                controls.HintText.TextColor = highFpsWarning ? GUIStyle.Orange : Color.LightGray;

                bool inRound = Screen.Selected == GameMain.GameScreen;
                status.RunProfileButton.Enabled = inRound;
                status.RunProfileButton.ToolTip = inRound
                    ? "Close the pause menu and run a 1s baseline plus 5s detailed performance capture."
                    : "Available while in a round.";

                bool showForce = snap.IlSkippedCount > 0 || snap.ThirdPartySkippedCount > 0;
                status.ForceEnableButton.Visible = showForce;
                status.ForceEnableButton.IgnoreLayoutGroups = !showForce;
                float toolWidth = showForce ? 0.235f : 0.32f;
                status.RunProfileButton.RectTransform.RelativeSize = new Vector2(toolWidth, 1.0f);
                status.PrintStatusButton.RectTransform.RelativeSize = new Vector2(toolWidth, 1.0f);
                status.ResetDefaultsButton.RectTransform.RelativeSize = new Vector2(toolWidth, 1.0f);
                status.ForceEnableButton.RectTransform.RelativeSize = new Vector2(toolWidth, 1.0f);
                status.ToolsRow.Recalculate();

                if (lastShowForce != showForce)
                {
                    GUITextBlock[] visibleToolBlocks = showForce
                        ? new[]
                        {
                            status.RunProfileButton.TextBlock,
                            status.PrintStatusButton.TextBlock,
                            status.ResetDefaultsButton.TextBlock,
                            status.ForceEnableButton.TextBlock
                        }
                        : new[]
                        {
                            status.RunProfileButton.TextBlock,
                            status.PrintStatusButton.TextBlock,
                            status.ResetDefaultsButton.TextBlock
                        };
                    for (int i = 0; i < visibleToolBlocks.Length; i++)
                    {
                        visibleToolBlocks[i].TextScale = 1.0f;
                    }
                    GUITextBlock.AutoScaleAndNormalize(visibleToolBlocks);
                    lastShowForce = showForce;
                }

                status.StatusBodyText.Text = FormatUiStatus(snap);
            }
            finally
            {
                syncingControls = false;
            }
        }

        private static string FormatFeatureState(bool active, bool settingEnabled)
        {
            string state = settingEnabled ? "ON" : "OFF";
            return active ? state : $"{state} (inactive)";
        }

        private static string FormatGuardText(in RuntimeStatusSnapshot snap)
        {
            if (snap.IlSkippedCount == 0 && snap.ThirdPartySkippedCount == 0)
            {
                return $"OK (Barotrauma {snap.RunningGameVersion})";
            }
            if (snap.IlSkippedCount > 0 && snap.ThirdPartySkippedCount > 0)
            {
                return $"{snap.IlSkippedCount} vanilla / {snap.ThirdPartySkippedCount} mod guard(s) auto-skipped";
            }
            if (snap.IlSkippedCount > 0)
            {
                return $"{snap.IlSkippedCount} module(s) auto-skipped on Barotrauma {snap.RunningGameVersion}";
            }
            return $"{snap.ThirdPartySkippedCount} mod guard(s) auto-skipped after mod update";
        }

        private static string FormatUiStatus(in RuntimeStatusSnapshot snap)
        {
            int totalPatches = snap.VanillaPatchedCount + snap.ModulePatchedCount;
            string hhText = !snap.TurboEnabled
                ? "Inactive"
                : !snap.ThirdPartyModOptimizationsEnabled
                    ? "Disabled (Mod Opts OFF)"
                    : snap.HomeAndHarborBound
                        ? $"Bound ({snap.HomeAndHarborPatchCount} patches)"
                        : "Not loaded";

            string modOptText = FormatFeatureState(snap.TurboEnabled, snap.ThirdPartyModOptimizationsEnabled);
            string hudText = FormatFeatureState(snap.TurboEnabled, ClientDrawMapAndHudCacheOpt.HudCacheEnabled);
            string fpsText = snap.TurboEnabled
                ? ClientFrameLimitOpt.GetFrameLimitBrief()
                : $"{ClientFrameLimitOpt.GetFrameLimitBrief()} (inactive)";

            var sb = new StringBuilder(256);
            sb.Append($"Patches: {totalPatches} active (Vanilla={snap.VanillaPatchedCount}, Modules={snap.ModulePatchedCount})\n");
            sb.Append($"LuaCs FastPath: {LuaCsFastPath.CompactBindStatus}\n");
            sb.Append($"Home & Harbor: {hhText} | Mod Opts: {modOptText}\n");
            sb.Append($"HUD Cache: {hudText} | {fpsText}\n");
            sb.Append($"Update Guard: {FormatGuardText(snap)}");
            return sb.ToString();
        }

        private sealed record ControlsWidgets(
            GUITickBox OptimizationsTickBox,
            GUITickBox ThirdPartyModsTickBox,
            GUITickBox HudCacheTickBox,
            GUILayoutGroup FpsRow,
            GUIDropDown FrameLimitDropDown,
            GUINumberInput CustomFpsInput,
            GUITextBlock HintText);

        private sealed record StatusWidgets(
            GUITextBlock StatusBodyText,
            GUILayoutGroup ToolsRow,
            GUIButton RunProfileButton,
            GUIButton PrintStatusButton,
            GUIButton ResetDefaultsButton,
            GUIButton ForceEnableButton);

        private sealed record PanelWidgets(
            GUIFrame Overlay,
            ControlsWidgets Controls,
            StatusWidgets Status,
            GUIButton CloseButton);
    }
}
#endif
