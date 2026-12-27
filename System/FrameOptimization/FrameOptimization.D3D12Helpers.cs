using TerraFX.Interop.DirectX;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal static unsafe class D3D12UpscalerHelpers
    {
        public static void TransitionResources
        (
            ID3D12GraphicsCommandList* list,
            ID3D12Resource*            color,
            ID3D12Resource*            motionVectors,
            ID3D12Resource*            depth,
            ID3D12Resource*            reactive,
            D3D12_RESOURCE_STATES      inputFrom,
            D3D12_RESOURCE_STATES      inputTo,
            ID3D12Resource*            output,
            D3D12_RESOURCE_STATES      outputFrom,
            D3D12_RESOURCE_STATES      outputTo
        )
        {
            var barriers = stackalloc D3D12_RESOURCE_BARRIER[5]
            {
                D3D12_RESOURCE_BARRIER.InitTransition(color, inputFrom, inputTo),
                D3D12_RESOURCE_BARRIER.InitTransition(motionVectors, inputFrom, inputTo),
                D3D12_RESOURCE_BARRIER.InitTransition(depth, inputFrom, inputTo),
                D3D12_RESOURCE_BARRIER.InitTransition(output, outputFrom, outputTo),
                reactive != null
                    ? D3D12_RESOURCE_BARRIER.InitTransition(reactive, inputFrom, inputTo)
                    : default
            };
            list->ResourceBarrier(reactive != null ? 5U : 4U, barriers);
        }

        public static float NormalizePreExposure(float preExposure) =>
            preExposure > 0f ? preExposure : 1.0f;

        public static float NormalizeMotionVectorScale(float scale) =>
            scale == 0f ? 1.0f : scale;

        public static void LogBackendInitialized
        (
            string  backendName,
            uint    maxRenderWidth,
            uint    maxRenderHeight,
            uint    upscaleWidth,
            uint    upscaleHeight,
            string? leadingDetail  = null,
            string? trailingDetail = null
        )
        {
            if (!IsDebugLogEnabled)
            {
                return;
            }

            var resolution = $"{maxRenderWidth}x{maxRenderHeight} -> {upscaleWidth}x{upscaleHeight}";
            var summary = (leadingDetail, trailingDetail) switch
            {
                ({ Length: > 0 } lead, { Length: > 0 } trail) => $"{lead}, {resolution}, {trail}",
                ({ Length: > 0 } lead, _)                     => $"{lead}, {resolution}",
                (_, { Length: > 0 } trail)                    => $"{resolution}, {trail}",
                _                                             => resolution
            };
            DalamudServices.PluginLog.Information($"[FrameOptimization] {backendName} initialized ({summary}).");
        }
    }
}
