using System.Diagnostics;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.System.Input;
using FFXIVClientStructs.FFXIV.Client.UI;
using OmenTools.Extensions;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;
using GameCursor = FFXIVClientStructs.FFXIV.Client.System.Input.Cursor;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class CursorHighlight : OmniModuleBase
{
    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.Interface
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "CursorHighlightTitle",
            ["Description"] = "CursorHighlightDescription",
            ["Presets"] = "Feature.CursorHighlight.Presets",
            ["Preset.SoftGlow"] = "Feature.CursorHighlight.Preset.SoftGlow",
            ["Preset.CleanRing"] = "Feature.CursorHighlight.Preset.CleanRing",
            ["Preset.Crosshair"] = "Feature.CursorHighlight.Preset.Crosshair",
            ["Preset.MinimalDot"] = "Feature.CursorHighlight.Preset.MinimalDot",
            ["Style"] = "Feature.CursorHighlight.Style",
            ["Style.Glow"] = "Feature.CursorHighlight.Style.Glow",
            ["Style.Ring"] = "Feature.CursorHighlight.Style.Ring",
            ["Style.Reticle"] = "Feature.CursorHighlight.Style.Reticle",
            ["Style.Crosshair"] = "Feature.CursorHighlight.Style.Crosshair",
            ["Style.Dot"] = "Feature.CursorHighlight.Style.Dot",
            ["Color"] = "Feature.CursorHighlight.Color",
            ["Size"] = "Feature.CursorHighlight.Size",
            ["Thickness"] = "Feature.CursorHighlight.Thickness",
            ["GlowSoftness"] = "Feature.CursorHighlight.GlowSoftness",
            ["ShowOutline"] = "Feature.CursorHighlight.ShowOutline",
            ["ShowCenterDot"] = "Feature.CursorHighlight.ShowCenterDot",
            ["FullScreenCrosshair"] = "Feature.CursorHighlight.FullScreenCrosshair",
            ["CameraDrag"] = "Feature.CursorHighlight.CameraDrag",
            ["CameraDrag.Help"] = "Feature.CursorHighlight.CameraDrag.Help",
            ["CameraDrag.Hide"] = "Feature.CursorHighlight.CameraDrag.Hide",
            ["CameraDrag.AnchorDot"] = "Feature.CursorHighlight.CameraDrag.AnchorDot",
            ["CameraDrag.Keep"] = "Feature.CursorHighlight.CameraDrag.Keep",
            ["OnlyInCombat"] = "Feature.CursorHighlight.OnlyInCombat",
            ["OnlyInDuty"] = "Feature.CursorHighlight.OnlyInDuty",
            ["HideWhenUIHidden"] = "Feature.CursorHighlight.HideWhenUIHidden",
            ["ShakeToReveal"] = "Feature.CursorHighlight.ShakeToReveal",
            ["ShakeToReveal.Help"] = "Feature.CursorHighlight.ShakeToReveal.Help"
        });

    private readonly Settings     config;
    private readonly Stopwatch    clock = new();
    private          ShakeTracker shakeTracker;
    private          Vector2?     lastVisiblePosition;
    private          Vector2      cameraAnchorPosition;
    private          Vector2      revealCenterPosition;
    private          bool         wasCameraRotating;
    private          bool         hasRevealCenter;
    private          float        revealRemainingSeconds;
    private          float        previewRemainingSeconds;
    private          double       lastFrameSeconds;
    private          int          lastSettingsFrame = -10;

    public CursorHighlight(Settings config)
    {
        this.config = config;
        config.Normalize();
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        ResetRuntimeState();
        clock.Restart();
        lastFrameSeconds = 0d;

        activation.OnStopping(() => DalamudServices.UIBuilder.Draw -= OnDraw);
        DalamudServices.UIBuilder.Draw += OnDraw;
    }

    protected override void OnStop()
    {
        clock.Stop();
        ResetRuntimeState();
    }

    public override bool HasSettings => true;

    public override bool ResetSettings()
    {
        var changed = config.ResetToDefaults();
        ResetRuntimeState();
        return changed;
    }

    public static bool SuppressForCapture { get; set; }

    private void OnDraw()
    {
        if (!IsEnabled || Activation.IsStopping || SuppressForCapture)
        {
            return;
        }

        var now = clock.Elapsed.TotalSeconds;
        var deltaSeconds = Math.Clamp((float)(now - lastFrameSeconds), 0f, MAX_DELTA_SECONDS);
        lastFrameSeconds = now;

        if (previewRemainingSeconds > 0f)
        {
            previewRemainingSeconds = ImGui.GetFrameCount() - lastSettingsFrame > 2
                ? 0f
                : MathF.Max(0f, previewRemainingSeconds - deltaSeconds);
        }

        var previewing = previewRemainingSeconds > 0f;
        if (!previewing && config.HideWhenUIHidden && DalamudServices.GameGUI.GameUiHidden)
        {
            ResetRevealState();
            return;
        }

        var io = ImGui.GetIO();
        var viewport = ImGui.GetMainViewport();
        var mousePosition = io.MousePos;
        if (!IsValidCoordinate(mousePosition))
        {
            ResetRevealState();
            return;
        }

        if (!previewing && !IsInsideViewport(mousePosition, viewport.Pos, viewport.Size))
        {
            ResetRevealState();
            return;
        }

        ReadPointerInputState(io, out var anyButtonDown, out var isCameraRotating);
        if (isCameraRotating)
        {
            if (!wasCameraRotating)
            {
                cameraAnchorPosition = lastVisiblePosition ?? mousePosition;
                wasCameraRotating    = true;
            }
        }
        else
        {
            wasCameraRotating   = false;
            lastVisiblePosition = mousePosition;
        }

        var condition = DalamudServices.Condition;
        var globalAllowed = previewing ||
                            (!config.OnlyInCombat || condition[ConditionFlag.InCombat]) &&
                            (!config.OnlyInDuty || condition.IsBoundByDuty);
        if (!globalAllowed)
        {
            revealRemainingSeconds = 0f;
            hasRevealCenter        = false;
            shakeTracker.Reset(mousePosition);
            return;
        }

        if (isCameraRotating && !previewing)
        {
            shakeTracker.Reset(cameraAnchorPosition);
            if (config.CameraDragBehavior == CameraDragMode.AnchorDot)
            {
                DrawAnchorDot(ImGui.GetForegroundDrawList(), cameraAnchorPosition, config.Color);
            }
            else if (config.CameraDragBehavior == CameraDragMode.Keep)
            {
                DrawHighlight(ImGui.GetForegroundDrawList(), cameraAnchorPosition, config.Color, 1f, viewport.Pos, viewport.Size);
            }

            return;
        }

        var revealScale = 1f;
        var drawCenter = mousePosition;
        var shouldDraw = true;

        if (config.ShakeToReveal && !previewing)
        {
            if (revealRemainingSeconds > 0f)
            {
                revealRemainingSeconds = MathF.Max(0f, revealRemainingSeconds - deltaSeconds);
            }

            if (revealRemainingSeconds <= 0f)
            {
                if (anyButtonDown)
                {
                    shakeTracker.Reset(mousePosition);
                }
                else if (shakeTracker.Update(mousePosition, deltaSeconds, out var triggerCenter))
                {
                    revealRemainingSeconds = SHAKE_REVEAL_SECONDS;
                    revealCenterPosition   = triggerCenter;
                    hasRevealCenter        = true;
                }
            }
            else
            {
                shakeTracker.Reset(mousePosition);
            }

            shouldDraw = revealRemainingSeconds > 0f;
            if (shouldDraw)
            {
                if (!hasRevealCenter)
                {
                    revealCenterPosition = mousePosition;
                    hasRevealCenter      = true;
                }

                var catchUp = 1f - MathF.Pow(1e-6f, deltaSeconds);
                revealCenterPosition = Vector2.Lerp(revealCenterPosition, mousePosition, catchUp);
                drawCenter           = revealCenterPosition;

                var remainingRatio = Math.Clamp(revealRemainingSeconds / SHAKE_REVEAL_SECONDS, 0f, 1f);
                revealScale = 1f + 0.65f * SmoothStep(remainingRatio);
            }
        }
        else
        {
            revealRemainingSeconds = 0f;
            hasRevealCenter        = false;
            shakeTracker.Reset(mousePosition);
        }

        if (shouldDraw)
        {
            DrawHighlight(ImGui.GetForegroundDrawList(), drawCenter, config.Color, revealScale, viewport.Pos, viewport.Size);
        }
    }

    private void TriggerEditPreview() => previewRemainingSeconds = EDIT_PREVIEW_SECONDS;

    private void ResetRuntimeState()
    {
        ResetRevealState();
        previewRemainingSeconds = 0f;
        lastVisiblePosition     = null;
        cameraAnchorPosition    = Vector2.Zero;
        wasCameraRotating       = false;
    }

    private void ResetRevealState()
    {
        revealRemainingSeconds = 0f;
        hasRevealCenter        = false;
        shakeTracker.Clear();
    }

    private static void ReadPointerInputState
    (
        ImGuiIOPtr io,
        out bool   anyButtonDown,
        out bool   isCameraRotating
    )
    {
        var input = UIInputData.Instance();
        var cursor = GameCursor.Instance();
        var heldButtons = input != null ? input->CursorInputs.MouseButtonHeldFlags : MouseButtonFlags.None;
        var isLeftOrRightHeld = (heldButtons & (MouseButtonFlags.LBUTTON | MouseButtonFlags.RBUTTON)) != 0;

        anyButtonDown = heldButtons != MouseButtonFlags.None;
        if (!anyButtonDown)
        {
            for (var index = 0; index < 5; index++)
            {
                if (io.MouseDown[index])
                {
                    anyButtonDown = true;
                    break;
                }
            }
        }

        // 游戏转动视角时隐藏指针并按住左右键；拖动 ImGui 滑条时指针仍可见，借此避免误判。
        isCameraRotating = isLeftOrRightHeld && cursor != null && !cursor->IsCursorVisible;
    }

    internal static bool IsValidCoordinate(Vector2 position) =>
        float.IsFinite(position.X) &&
        float.IsFinite(position.Y) &&
        position.X > -1e5f &&
        position.Y > -1e5f;

    internal static bool IsInsideViewport
    (
        Vector2 position,
        Vector2 viewportPosition,
        Vector2 viewportSize
    ) =>
        position.X >= viewportPosition.X &&
        position.Y >= viewportPosition.Y &&
        position.X <= viewportPosition.X + viewportSize.X &&
        position.Y <= viewportPosition.Y + viewportSize.Y;

    internal static float SmoothStep(float value)
    {
        var clamped = Math.Clamp(value, 0f, 1f);
        return clamped * clamped * (3f - 2f * clamped);
    }

    private string Text(string key) => OmniLoc.Get(this, key);

    internal struct ShakeTracker
    {
        private Vector2? lastPosition;
        private Vector2? originPosition;
        private Vector2? lastDirection;
        private float    windowSeconds;
        private float    pathLength;
        private int      directionChanges;
        private int      movementSamples;

        public void Clear()
        {
            lastPosition   = null;
            originPosition = null;
            lastDirection  = null;
            ResetMetrics();
        }

        public void Reset(Vector2 currentPosition)
        {
            lastPosition   = currentPosition;
            originPosition = currentPosition;
            lastDirection  = null;
            ResetMetrics();
        }

        public bool Update
        (
            Vector2     currentPosition,
            float       deltaSeconds,
            out Vector2 triggerCenter
        )
        {
            triggerCenter = currentPosition;
            if (lastPosition is not { } previous || originPosition is not { } origin)
            {
                Reset(currentPosition);
                return false;
            }

            if (deltaSeconds <= 0f)
            {
                return false;
            }

            var delta = currentPosition - previous;
            var distance = delta.Length();
            if (distance < MIN_SHAKE_STEP_DISTANCE)
            {
                windowSeconds += deltaSeconds;
                if (windowSeconds > SHAKE_WINDOW_SECONDS)
                {
                    Reset(currentPosition);
                }

                return false;
            }

            if (distance > MAX_SHAKE_STEP_DISTANCE || Vector2.Distance(currentPosition, origin) > SHAKE_RADIUS)
            {
                Reset(currentPosition);
                return false;
            }

            windowSeconds += deltaSeconds;
            if (windowSeconds > SHAKE_WINDOW_SECONDS)
            {
                Reset(currentPosition);
                return false;
            }

            var direction = delta / distance;
            if (lastDirection is { } previousDirection &&
                Vector2.Dot(direction, previousDirection) < SHAKE_DIRECTION_CHANGE_DOT)
            {
                directionChanges++;
            }

            lastDirection = direction;
            lastPosition  = currentPosition;
            pathLength    += distance;
            movementSamples++;

            var netDistance = Vector2.Distance(currentPosition, origin);
            var pathToNetRatio = pathLength / MathF.Max(netDistance, MIN_SHAKE_NET_DISTANCE);
            var averageSpeed = pathLength / MathF.Max(windowSeconds, 0.001f);

            var triggered = movementSamples >= REQUIRED_SHAKE_MOVEMENTS &&
                            directionChanges >= REQUIRED_SHAKE_DIRECTION_CHANGES &&
                            pathLength >= REQUIRED_SHAKE_PATH_LENGTH &&
                            averageSpeed >= REQUIRED_SHAKE_AVERAGE_SPEED &&
                            pathToNetRatio >= REQUIRED_SHAKE_PATH_TO_NET_RATIO;

            if (!triggered)
            {
                return false;
            }

            triggerCenter = previous;
            Reset(currentPosition);
            return true;
        }

        private void ResetMetrics()
        {
            windowSeconds    = 0f;
            pathLength       = 0f;
            directionChanges = 0;
            movementSamples  = 0;
        }
    }

    #region 常量

    private const float MAX_DELTA_SECONDS                = 0.05f;
    private const float EDIT_PREVIEW_SECONDS             = 1.50f;
    private const float SHAKE_REVEAL_SECONDS             = 1.20f;
    private const float SHAKE_RADIUS                     = 120f;
    private const float MIN_SHAKE_STEP_DISTANCE          = 3f;
    private const float MAX_SHAKE_STEP_DISTANCE          = 56f;
    private const float SHAKE_WINDOW_SECONDS             = 0.85f;
    private const float SHAKE_DIRECTION_CHANGE_DOT       = 0.35f;
    private const float REQUIRED_SHAKE_PATH_LENGTH       = 150f;
    private const float REQUIRED_SHAKE_AVERAGE_SPEED     = 230f;
    private const float REQUIRED_SHAKE_PATH_TO_NET_RATIO = 2.2f;
    private const float MIN_SHAKE_NET_DISTANCE           = 18f;
    private const int   REQUIRED_SHAKE_MOVEMENTS         = 5;
    private const int   REQUIRED_SHAKE_DIRECTION_CHANGES = 2;

    #endregion
}
