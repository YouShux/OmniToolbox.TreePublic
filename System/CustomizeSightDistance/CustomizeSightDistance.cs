using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using OmenTools.Interop.Game;
using OmenTools.Interop.Game.Models;
using OmniToolbox.Common.Module.Abstractions;
using OmniToolbox.Common.Module.Enums;
using OmniToolbox.Common.Module.Models;

namespace OmniToolbox.TreePublic;

[ModuleApiVersion(1)]
public sealed unsafe partial class CustomizeSightDistance(CustomizeSightDistance.Settings config) : OmniModuleBase
{
    internal const float DEFAULT_MAX_DISTANCE = 20f;
    internal const float DEFAULT_MIN_DISTANCE = 1.5f;
    internal const float DEFAULT_MAX_ROTATION = 0.785398f;
    internal const float DEFAULT_MIN_ROTATION = -1.483530f;
    internal const float DEFAULT_MAX_FOV = 0.78f;
    internal const float DEFAULT_MIN_FOV = 0.69f;
    internal const float DEFAULT_FOV = 0.78f;
    internal const float MIN_ALLOWED_DISTANCE = 0f;
    internal const float MAX_ALLOWED_DISTANCE = 80f;
    internal const float MIN_ALLOWED_ROTATION = -1.569f;
    internal const float MAX_ALLOWED_ROTATION = 1.569f;
    internal const float MIN_ALLOWED_FOV = 0.01f;
    internal const float MAX_ALLOWED_FOV = 3f;

    // 签名尚未在运行中客户端实测校验。
    private static readonly CompSig SetActiveCameraSig = new("40 57 41 54 41 57 48 83 EC ?? 4C 63 FA");
    private delegate void SetActiveCameraDelegate(CameraManager* manager, int cameraIndex, void* a3);
    private Hook<SetActiveCameraDelegate>? setActiveCameraHook;

    private static readonly CompSig CameraCurrentSightDistanceSig = new("40 53 48 83 EC ?? 48 8B 15 ?? ?? ?? ?? 48 8B D9 0F 29 74 24");
    private delegate float CameraCurrentSightDistanceDelegate(nint a1, float minValue, float maxValue, float upperBound, float lowerBound, int mode, float currentValue, float targetValue);
    private Hook<CameraCurrentSightDistanceDelegate>? cameraCurrentSightDistanceHook;

    private static readonly CompSig SetCameraDistanceLimitSig = new("48 8D 81 2C 01 00 00 F3 0F 11 4C 24 10 0F 2F D9");
    private delegate void SetCameraDistanceLimitDelegate(Camera* camera, float distance, float minDistance, float maxDistance);
    private Hook<SetCameraDistanceLimitDelegate>? setCameraDistanceLimitHook;

    // 将 84 C0 0F 84 rel32 改为保留原跳转偏移的 84 C0 90 E9 rel32，避免硬编码位移随版本失效。
    private static readonly CompSig CameraCollisionBaseSig = new("84 C0 0F 84 ?? ?? ?? ?? F3 0F 10 44 24 ?? 41 B7");
    private MemoryPatch? cameraCollisionPatch;

    private readonly Settings config = Prepare(config);
    private CameraValues? originalCameraValues;
    private bool collisionPatchAvailable;
    private bool hooksPartiallyUnavailable;

    public override ModuleInfo Info { get; } = new()
    {
        Category = ModuleCategory.System,
        RequiresPrivateProvider = true
    };

    public override ModuleLocalization Localization { get; } = ModuleLocalization.FromResources(
        new Dictionary<string, string>
        {
            ["Title"] = "CustomizeSightDistanceTitle",
            ["Description"] = "CustomizeSightDistanceDescription",
            ["Feature.CustomizeSightDistance.DistanceRange"] = "Feature.CustomizeSightDistance.DistanceRange",
            ["Feature.CustomizeSightDistance.PitchRange"] = "Feature.CustomizeSightDistance.PitchRange",
            ["Feature.CustomizeSightDistance.FoVRange"] = "Feature.CustomizeSightDistance.FoVRange",
            ["Feature.CustomizeSightDistance.IgnoreCollision"] = "Feature.CustomizeSightDistance.IgnoreCollision",
            ["Feature.CustomizeSightDistance.IgnoreCollision.Help"] = "Feature.CustomizeSightDistance.IgnoreCollision.Help",
            ["Feature.CustomizeSightDistance.CollisionUnavailable"] = "Feature.CustomizeSightDistance.CollisionUnavailable",
            ["Feature.CustomizeSightDistance.PartialHooksWarning"] = "Feature.CustomizeSightDistance.PartialHooksWarning",
            ["Feature.CustomizeSightDistance.PresetDefault"] = "Feature.CustomizeSightDistance.PresetDefault",
            ["Feature.CustomizeSightDistance.PresetWide"] = "Feature.CustomizeSightDistance.PresetWide"
        });

    public override bool HasSettings => true;

    public override bool DrawSettings() => Panel.Draw(this, config);

    public override bool ResetSettings()
    {
        if (config.IsDefault)
            return false;

        config.ResetToDefaults();
        if (IsEnabled)
            ApplyConfigToCamera();
        return true;
    }

    protected override void OnStart(FeatureLifetime activation)
    {
        hooksPartiallyUnavailable = false;
        collisionPatchAvailable = false;

        var camera = GetMainCamera();
        if (camera != null)
            originalCameraValues = CameraValues.FromCamera(camera);

        var patch = CameraCollisionBaseSig.GetMemoryPatch([null, null, 0x90, 0xE9]);
        if (patch.IsValid)
        {
            cameraCollisionPatch = patch;
            collisionPatchAvailable = true;
            activation.Add(() =>
            {
                patch.Disable();
                patch.Dispose();
                cameraCollisionPatch = null;
                collisionPatchAvailable = false;
            });

            if (config.IgnoreCollision)
                patch.Enable();
        }
        else
        {
            patch.Dispose();
            hooksPartiallyUnavailable = true;
            DalamudServices.PluginLog.Warning("CustomizeSightDistance collision patch signature could not be resolved.");
        }

        setActiveCameraHook = TryCreateHook(
            SetActiveCameraSig,
            (SetActiveCameraDelegate)SetActiveCameraDetour,
            "SetActiveCamera",
            activation);

        cameraCurrentSightDistanceHook = TryCreateHook(
            CameraCurrentSightDistanceSig,
            (CameraCurrentSightDistanceDelegate)CameraCurrentSightDistanceDetour,
            "CameraCurrentSightDistance",
            activation);

        setCameraDistanceLimitHook = TryCreateHook(
            SetCameraDistanceLimitSig,
            (SetCameraDistanceLimitDelegate)SetCameraDistanceLimitDetour,
            "SetCameraDistanceLimit",
            activation);

        activation.OnStopping(RestoreCamera);
        ApplyConfigToCamera();
    }

    protected override void OnStop()
    {
        setActiveCameraHook = null;
        cameraCurrentSightDistanceHook = null;
        setCameraDistanceLimitHook = null;
        originalCameraValues = null;
        collisionPatchAvailable = false;
        hooksPartiallyUnavailable = false;
    }

    private Hook<T>? TryCreateHook<T>
    (
        CompSig         signature,
        T               detour,
        string          name,
        FeatureLifetime activation
    ) where T : Delegate
    {
        try
        {
            var hook = signature.GetHook(detour);
            activation.Add(() =>
            {
                hook.Disable();
                hook.Dispose();
            });
            hook.Enable();
            return hook;
        }
        catch (KeyNotFoundException ex)
        {
            hooksPartiallyUnavailable = true;
            DalamudServices.PluginLog.Warning(ex, "CustomizeSightDistance hook signature unresolved: {HookName}", name);
            return null;
        }
    }

    private void SetCameraDistanceLimitDetour
    (
        Camera* camera,
        float   distance,
        float   minDistance,
        float   maxDistance
    )
    {
        if (setCameraDistanceLimitHook is null)
            return;

        if (camera == null || !IsEnabled || Activation.IsStopping)
        {
            setCameraDistanceLimitHook.Original(camera, distance, minDistance, maxDistance);
            return;
        }

        setCameraDistanceLimitHook.Original(camera, camera->Distance, config.MinDistance, config.MaxDistance);
    }

    private void SetActiveCameraDetour
    (
        CameraManager* manager,
        int            cameraIndex,
        void*          a3
    )
    {
        if (setActiveCameraHook is null)
            return;

        setActiveCameraHook.Original(manager, cameraIndex, a3);

        if (!IsEnabled || Activation.IsStopping || manager == null || manager->Camera == null)
            return;

        WriteCamera(manager->Camera, config.ToCameraValues());
    }

    private float CameraCurrentSightDistanceDetour
    (
        nint  a1,
        float minValue,
        float maxValue,
        float upperBound,
        float lowerBound,
        int   mode,
        float currentValue,
        float targetValue
    )
    {
        if (cameraCurrentSightDistanceHook is null)
            return currentValue;

        if (!IsEnabled || Activation.IsStopping)
            return cameraCurrentSightDistanceHook.Original(
                a1, minValue, maxValue, upperBound, lowerBound, mode, currentValue, targetValue);

        var framework = Framework.Instance();
        if (framework == null)
            return cameraCurrentSightDistanceHook.Original(
                a1, minValue, maxValue, upperBound, lowerBound, mode, currentValue, targetValue);

        const float EPSILON = 0.001f;
        var adjustedUpperBound = Math.Min(upperBound - EPSILON, maxValue);
        var adjustedLowerBound = Math.Min(lowerBound - EPSILON, maxValue);

        var newValue = mode switch
        {
            1 => Math.Min(adjustedUpperBound, Interpolate(adjustedLowerBound, 0.3f)),
            2 => Interpolate(adjustedUpperBound, 0.3f),
            3 => adjustedUpperBound,
            0 or 4 or 5 => Interpolate(adjustedUpperBound, 0.07f),
            _ => currentValue
        };

        return Math.Max(Math.Min(targetValue, newValue), config.MinDistance);

        float Interpolate(float target, float multiplier)
        {
            if (Math.Abs(target - currentValue) < EPSILON)
                return target;

            var delta = Math.Min(framework->FrameDeltaTime * 60.0f * multiplier, 1.0f);
            if (currentValue < target && target > targetValue)
                return Math.Min(currentValue + (delta * (target - currentValue)), targetValue);

            return currentValue + (delta * (target - currentValue));
        }
    }

    internal void ApplyConfigToCamera()
    {
        var camera = GetMainCamera();
        if (camera == null)
            return;

        config.Normalize();
        WriteCamera(camera, config.ToCameraValues());
    }

    internal void ApplyCollisionPatch()
    {
        if (cameraCollisionPatch is not { IsValid: true })
            return;

        if (config.IgnoreCollision)
            cameraCollisionPatch.Enable();
        else
            cameraCollisionPatch.Disable();
    }

    private void RestoreCamera()
    {
        var camera = GetMainCamera();
        if (camera == null)
            return;

        WriteCamera(camera, originalCameraValues ?? CameraValues.GameDefault);
    }

    private static Camera* GetMainCamera()
    {
        var manager = CameraManager.Instance();
        return manager == null ? null : manager->Camera;
    }

    private static void WriteCamera
    (
        Camera*      camera,
        CameraValues values
    )
    {
        if (camera == null)
            return;

        camera->MinDistance = values.MinDistance;
        camera->MaxDistance = values.MaxDistance;
        camera->DirVMin = values.MinRotation;
        camera->DirVMax = values.MaxRotation;
        camera->MinFoV = values.MinFoV;
        camera->MaxFoV = values.MaxFoV;
        camera->FoV = values.FoV;
    }

    private static Settings Prepare(Settings value)
    {
        value.Normalize();
        return value;
    }

    internal readonly record struct CameraValues
    (
        float MaxDistance,
        float MinDistance,
        float MaxRotation,
        float MinRotation,
        float MaxFoV,
        float MinFoV,
        float FoV
    )
    {
        public static CameraValues GameDefault { get; } = new(
            DEFAULT_MAX_DISTANCE,
            DEFAULT_MIN_DISTANCE,
            DEFAULT_MAX_ROTATION,
            DEFAULT_MIN_ROTATION,
            DEFAULT_MAX_FOV,
            DEFAULT_MIN_FOV,
            DEFAULT_FOV);

        public static CameraValues FromCamera(Camera* camera) => new(
            Sanitize(camera->MaxDistance, MIN_ALLOWED_DISTANCE, MAX_ALLOWED_DISTANCE, DEFAULT_MAX_DISTANCE),
            Sanitize(camera->MinDistance, MIN_ALLOWED_DISTANCE, MAX_ALLOWED_DISTANCE, DEFAULT_MIN_DISTANCE),
            Sanitize(camera->DirVMax, MIN_ALLOWED_ROTATION, MAX_ALLOWED_ROTATION, DEFAULT_MAX_ROTATION),
            Sanitize(camera->DirVMin, MIN_ALLOWED_ROTATION, MAX_ALLOWED_ROTATION, DEFAULT_MIN_ROTATION),
            Sanitize(camera->MaxFoV, MIN_ALLOWED_FOV, MAX_ALLOWED_FOV, DEFAULT_MAX_FOV),
            Sanitize(camera->MinFoV, MIN_ALLOWED_FOV, MAX_ALLOWED_FOV, DEFAULT_MIN_FOV),
            Sanitize(camera->FoV, MIN_ALLOWED_FOV, MAX_ALLOWED_FOV, DEFAULT_FOV));
    }

    private static float Sanitize
    (
        float value,
        float min,
        float max,
        float fallback
    ) => !float.IsFinite(value) ? fallback : Math.Clamp(value, min, max);

    public sealed class Settings
    {
        public float MaxDistance = 30f;
        public float MinDistance = 0.1f;
        public float MaxRotation = DEFAULT_MAX_ROTATION;
        public float MinRotation = DEFAULT_MIN_ROTATION;
        public float MaxFoV = DEFAULT_MAX_FOV;
        public float MinFoV = DEFAULT_MIN_FOV;
        public bool IgnoreCollision;

        internal bool IsDefault =>
            MathF.Abs(MaxDistance - 30f) < 0.001f &&
            MathF.Abs(MinDistance - 0.1f) < 0.001f &&
            MathF.Abs(MaxRotation - DEFAULT_MAX_ROTATION) < 0.001f &&
            MathF.Abs(MinRotation - DEFAULT_MIN_ROTATION) < 0.001f &&
            MathF.Abs(MaxFoV - DEFAULT_MAX_FOV) < 0.001f &&
            MathF.Abs(MinFoV - DEFAULT_MIN_FOV) < 0.001f &&
            !IgnoreCollision;

        internal void Normalize()
        {
            MinDistance = Sanitize(MinDistance, MIN_ALLOWED_DISTANCE, MAX_ALLOWED_DISTANCE, 0.1f);
            MaxDistance = Sanitize(MaxDistance, MathF.Max(1f, MinDistance), MAX_ALLOWED_DISTANCE, 30f);
            if (MinDistance > MaxDistance)
                MinDistance = MaxDistance;

            MinRotation = Sanitize(MinRotation, MIN_ALLOWED_ROTATION, MAX_ALLOWED_ROTATION, DEFAULT_MIN_ROTATION);
            MaxRotation = Sanitize(MaxRotation, MinRotation, MAX_ALLOWED_ROTATION, DEFAULT_MAX_ROTATION);

            MinFoV = Sanitize(MinFoV, MIN_ALLOWED_FOV, MAX_ALLOWED_FOV, DEFAULT_MIN_FOV);
            MaxFoV = Sanitize(MaxFoV, MinFoV, MAX_ALLOWED_FOV, DEFAULT_MAX_FOV);
        }

        internal void ApplyGameDefaults()
        {
            MaxDistance = DEFAULT_MAX_DISTANCE;
            MinDistance = DEFAULT_MIN_DISTANCE;
            MaxRotation = DEFAULT_MAX_ROTATION;
            MinRotation = DEFAULT_MIN_ROTATION;
            MaxFoV = DEFAULT_MAX_FOV;
            MinFoV = DEFAULT_MIN_FOV;
            IgnoreCollision = false;
        }

        internal void ApplyWidePreset()
        {
            MaxDistance = 30f;
            MinDistance = 0.1f;
            MaxRotation = DEFAULT_MAX_ROTATION;
            MinRotation = DEFAULT_MIN_ROTATION;
            MaxFoV = DEFAULT_MAX_FOV;
            MinFoV = DEFAULT_MIN_FOV;
            IgnoreCollision = false;
        }

        internal void ResetToDefaults() => ApplyWidePreset();

        internal CameraValues ToCameraValues() => new(
            MaxDistance,
            MinDistance,
            MaxRotation,
            MinRotation,
            MaxFoV,
            MinFoV,
            MaxFoV);
    }
}
