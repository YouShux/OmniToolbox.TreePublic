using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static TerraFX.Interop.DirectX.D3D12_RESOURCE_STATES;
using static TerraFX.Interop.DirectX.DXGI_FORMAT;
using static TerraFX.Interop.DirectX.DXGI_SWAP_CHAIN_FLAG;
using static TerraFX.Interop.DirectX.DXGI_SWAP_EFFECT;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal sealed unsafe class IndependentFlipPresenter : IDisposable
    {
        private const int  SLOT_COUNT                 = 2;
        private const int  SWAPCHAIN_BUFFER_COUNT     = 3;
        private const uint TIMER_ALL_ACCESS           = 0x001F0003U;
        private const uint WS_POPUP                   = 0x80000000U;
        private const uint WS_CAPTION                 = 0x00C00000U;
        private const int  GWL_STYLE                  = -16;
        private const uint MONITOR_DEFAULTTOPRIMARY   = 1U;
        private const uint WS_EX_TRANSPARENT          = 0x00000020U;
        private const uint WS_EX_TOOLWINDOW           = 0x00000080U;
        private const uint WS_EX_NOACTIVATE           = 0x08000000U;
        private const int  SW_HIDE                    = 0;
        private const int  SW_SHOWNOACTIVATE          = 4;
        private const uint SWP_NOSIZE                 = 0x0001U;
        private const uint SWP_NOZORDER               = 0x0004U;
        private const uint SWP_NOACTIVATE             = 0x0010U;
        private const uint SWP_NOOWNERZORDER          = 0x0200U;
        private const uint DXGI_PRESENT_ALLOW_TEARING = 0x00000200U;
        private const uint PM_REMOVE                  = 0x0001U;
        private const uint QS_ALLINPUT                = 0x04FFU;
        private const uint DXGI_USAGE_RENDER_TARGET   = 0x00000020U;

        private const string UI_COMPOSITE_HLSL = """
            cbuffer Params : register(b0)
            {
                uint Width;
                uint Height;
                uint HasUI;
                uint PassthroughReal;
            };

            Texture2D<float4> SceneTex    : register(t0);
            Texture2D<float4> RealBackTex : register(t1);
            Texture2D<float4> GameUITex   : register(t2);
            Texture2D<float4> GenInTex    : register(t3);
            RWTexture2D<float4> OutTex    : register(u0);

            [numthreads(8, 8, 1)]
            void main(uint3 id : SV_DispatchThreadID)
            {
                if (id.x >= Width || id.y >= Height)
                {
                    return;
                }

                int3 p = int3(id.xy, 0);
                float3 realRgb  = RealBackTex.Load(p).rgb;
                if (PassthroughReal != 0)
                {
                    OutTex[id.xy] = float4(saturate(realRgb), 1.0);
                    return;
                }

                float3 baseRgb  = GenInTex.Load(p).rgb;
                float3 sceneRgb = SceneTex.Load(p).rgb;

                if (HasUI != 0)
                {
                    float4 ui = GameUITex.Load(p);
                    if (ui.a > (1.0 / 255.0))
                    {
                        baseRgb = ui.rgb + baseRgb * saturate(1.0 - ui.a);
                    }

                    // 若最终 BackBuffer 与“场景 + 游戏 UI”仍有明显差异，说明此处有 Dalamud 等后置 Overlay，直接覆写。
                    float3 expectedWithUI = ui.rgb + sceneRgb * saturate(1.0 - ui.a);
                    float3 overlayDiff = abs(realRgb - expectedWithUI);
                    if (max(overlayDiff.r, max(overlayDiff.g, overlayDiff.b)) > (3.0 / 255.0))
                    {
                        baseRgb = realRgb;
                    }
                }
                else
                {
                    float3 diff = abs(realRgb - sceneRgb);
                    if (max(diff.r, max(diff.g, diff.b)) > (2.0 / 255.0))
                    {
                        baseRgb = realRgb;
                    }
                }

                OutTex[id.xy] = float4(saturate(baseRgb), 1.0);
            }
            """;

        private static readonly object UIShaderGate = new();
        private static byte[]?         cachedUIShaderBytecode;

        private sealed class FlipSlot
        {
            public D3D12Twin?          SceneTwin;
            public D3D12Twin?          UITwin;
            public D3D12Twin?          DepthTwin;
            public D3D12Twin?          MotionTwin;
            public D3D12Twin?          RealBackTwin;
            public FrameGenFrameInputs Inputs;
            public bool                HasUI;
            public int                 DesiredGeneratedCount;
            public float               ShownCapFPS;
            public bool                VrrActive;
            public ulong               InputFenceValue;
        }

        private readonly IFrameGenBackend                      backend;
        private readonly D3D12InteropBridge                    bridge;
        private readonly nint                                  ownerHwnd;
        private readonly uint                                  width;
        private readonly uint                                  height;
        private readonly Action<long, long, bool>?             presentSampleSink;
        private readonly FlipSlot[]                            slots            = [new(), new()];
        private readonly D3D12TextureInput[]                   generatedScratch = new D3D12TextureInput[FrameGenController.MAX_GENERATED_FRAMES];
        private readonly D3D12TextureInput[]                   compositedScratch = new D3D12TextureInput[FrameGenController.MAX_GENERATED_FRAMES];
        private readonly AutoResetEvent                        wakeEvent        = new(false);
        private readonly Thread                                workerThread;

        private volatile bool  stopping;
        private volatile bool  faulted;
        private volatile bool  initialized;
        private volatile bool  hidden = true;
        private int            pendingSlotIndex = -1;
        private int            activeSlotIndex  = -1;
        private int            stagedSlotIndex  = -1;
        private int            producerSlotIndex;
        private int            completedInputs;
        private int            busyDrops;
        private int            activeGeneratedCount;
        private int            successfulPresents;
        private ulong          lastPassthroughFence;
        private bool           allowTearing;
        private nint           popupHwnd;
        private IDXGISwapChain4*     swapChain;
        private ID3D12RootSignature* uiCompositeRootSig;
        private ID3D12PipelineState* uiCompositePSO;
        private ID3D12DescriptorHeap* uiCompositeHeap;
        private uint                 cbvSrvUavDescriptorSize;
        private SafeWaitHandle?      paceTimer;
        private RECT             lastBounds;
        private long             lastRealPresentQPC;
        private long             lastSlotArrivalQPC;
        private double           smoothedArrivalTicks;

        public bool IsActive => initialized && !faulted && !stopping && !hidden && popupHwnd != nint.Zero && swapChain != null;

        public bool IsFaulted => faulted;

        public int ActiveGeneratedCount => activeGeneratedCount;

        public uint Width => width;

        public uint Height => height;

        public nint OwnerHwnd => ownerHwnd;

        public IndependentFlipPresenter
        (
            IFrameGenBackend          backend,
            nint                      ownerHwnd,
            uint                      width,
            uint                      height,
            Action<long, long, bool>? presentSampleSink
        )
        {
            this.backend           = backend;
            bridge                 = backend.Bridge;
            this.ownerHwnd         = ownerHwnd;
            this.width             = width;
            this.height            = height;
            this.presentSampleSink = presentSampleSink;

            workerThread = new Thread(WorkerMain)
            {
                IsBackground = true,
                Name         = "OmniToolbox.FrameGen.Flip",
                Priority     = ThreadPriority.AboveNormal
            };
            workerThread.Start();
        }

        public static bool CanUseForWindow
        (
            nint ownerHwnd,
            uint backBufferWidth,
            uint backBufferHeight,
            bool isFullscreen
        )
        {
            if (isFullscreen || ownerHwnd == nint.Zero || backBufferWidth == 0U || backBufferHeight == 0U)
            {
                return false;
            }

            if (GetForegroundWindow() != ownerHwnd || IsIconic(ownerHwnd))
            {
                return false;
            }

            if (!TryGetClientScreenRect(ownerHwnd, out var rect))
            {
                return false;
            }

            // 仅在无边框窗口覆盖整块显示器时启用；普通带标题栏窗口模式自动走原交换链。
            var style = (uint)GetWindowLongPtrW(ownerHwnd, GWL_STYLE);
            if ((style & WS_CAPTION) == WS_CAPTION)
            {
                return false;
            }

            var monitor = MonitorFromWindow(ownerHwnd, MONITOR_DEFAULTTOPRIMARY);
            if (monitor == nint.Zero)
            {
                return false;
            }

            var monitorInfo = new MONITORINFO { cbSize = (uint)sizeof(MONITORINFO) };
            if (!GetMonitorInfoW(monitor, ref monitorInfo))
            {
                return false;
            }

            if (rect.left != monitorInfo.rcMonitor.left ||
                rect.top != monitorInfo.rcMonitor.top ||
                rect.right != monitorInfo.rcMonitor.right ||
                rect.bottom != monitorInfo.rcMonitor.bottom)
            {
                return false;
            }

            var w = rect.right - rect.left;
            var h = rect.bottom - rect.top;
            return w == (int)backBufferWidth && h == (int)backBufferHeight;
        }

        public void SetVisible(bool visible)
        {
            hidden = !visible;
            if (!visible)
            {
                lastRealPresentQPC   = 0L;
                lastSlotArrivalQPC   = 0L;
                smoothedArrivalTicks = 0.0;
                Interlocked.Exchange(ref successfulPresents, 0);
            }

            wakeEvent.Set();
        }

        public (int Completed, int BusyDrops) TakeCounters() =>
            (Interlocked.Exchange(ref completedInputs, 0), Interlocked.Exchange(ref busyDrops, 0));

        // 阶段 1（Regenerate）：在渲染线程将 scene / ui / depth / mv 单向拷入空闲槽，不等待工作线程。
        public bool TryStageInputs
        (
            ID3D11DeviceContext*   d3d11,
            in FrameGenFrameInputs inputs,
            ID3D11Texture2D*       scene,
            ID3D11Texture2D*       uiLayer,
            int                    desiredGenCount
        )
        {
            stagedSlotIndex = -1;
            if (!initialized || faulted || stopping || scene == null ||
                inputs.Depth == null || inputs.MotionVectors == null)
            {
                return false;
            }

            if (Volatile.Read(ref pendingSlotIndex) >= 0)
            {
                Interlocked.Increment(ref busyDrops);
                return false;
            }

            var slotIdx = producerSlotIndex;
            if (slotIdx == Volatile.Read(ref activeSlotIndex))
            {
                slotIdx = (slotIdx + 1) % SLOT_COUNT;
                if (slotIdx == Volatile.Read(ref activeSlotIndex))
                {
                    Interlocked.Increment(ref busyDrops);
                    return false;
                }
            }

            producerSlotIndex = (slotIdx + 1) % SLOT_COUNT;
            var slot = slots[slotIdx];

            try
            {
                var sceneDesc = FSRD3D11.GetDesc(scene);
                var depthDesc = FSRD3D11.GetDesc(inputs.Depth);
                var mvDesc = FSRD3D11.GetDesc(inputs.MotionVectors);

                var sceneTwin = bridge.EnsureTwin(ref slot.SceneTwin, sceneDesc.Format, width, height);
                var depthTwin = bridge.EnsureTwin(ref slot.DepthTwin, DXGI_FORMAT_R32_FLOAT, depthDesc.Width, depthDesc.Height);
                var mvTwin = bridge.EnsureTwin(ref slot.MotionTwin, mvDesc.Format, mvDesc.Width, mvDesc.Height);

                D3D12InteropBridge.CopyTexture(d3d11, sceneTwin.Texture11, scene, sceneTwin.Input);
                D3D12InteropBridge.CopyTexture(d3d11, mvTwin.Texture11, inputs.MotionVectors, mvTwin.Input);

                var renderW = Math.Clamp(inputs.RenderWidth, 1U, depthDesc.Width);
                var renderH = Math.Clamp(inputs.RenderHeight, 1U, depthDesc.Height);
                bridge.CopyDepthToR32Float(d3d11, inputs.Depth, depthTwin, renderW, renderH);

                if (uiLayer != null)
                {
                    var uiDesc = FSRD3D11.GetDesc(uiLayer);
                    var uiTwin = bridge.EnsureTwin(ref slot.UITwin, uiDesc.Format, width, height);
                    D3D12InteropBridge.CopyTexture(d3d11, uiTwin.Texture11, uiLayer, uiTwin.Input);
                    slot.HasUI = true;
                }
                else
                {
                    slot.HasUI = false;
                }

                slot.Inputs                = inputs;
                slot.DesiredGeneratedCount = Math.Clamp(desiredGenCount, 1, backend.MaxGeneratedFrames);
                stagedSlotIndex            = slotIdx;
                return true;
            }
            catch
            {
                faulted         = true;
                stagedSlotIndex = -1;
                return false;
            }
        }

        // 阶段 2（Present）：补拷最终 BackBuffer 并 Signal Fence 唤醒独立工作线程。
        public bool CommitRealFrame
        (
            ID3D11DeviceContext* d3d11,
            ID3D11Texture2D*     realBackBuffer,
            float                shownCapFPS,
            bool                 vrrActive
        )
        {
            var slotIdx = stagedSlotIndex;
            stagedSlotIndex = -1;
            if (slotIdx < 0 || !initialized || faulted || stopping || realBackBuffer == null)
            {
                return false;
            }

            var slot = slots[slotIdx];
            try
            {
                var realDesc = FSRD3D11.GetDesc(realBackBuffer);
                var realTwin = bridge.EnsureTwin(ref slot.RealBackTwin, realDesc.Format, width, height);
                D3D12InteropBridge.CopyTexture(d3d11, realTwin.Texture11, realBackBuffer, realTwin.Input);
                slot.ShownCapFPS     = shownCapFPS;
                slot.VrrActive       = vrrActive;
                slot.InputFenceValue = bridge.SignalFromD3D11(d3d11);

                Volatile.Write(ref pendingSlotIndex, slotIdx);
                wakeEvent.Set();
                return true;
            }
            catch
            {
                faulted = true;
                return false;
            }
        }

        private void WorkerMain()
        {
            try
            {
                if (!InitializeFlipOutput())
                {
                    faulted = true;
                    return;
                }

                initialized = true;
            }
            catch (Exception exception)
            {
                faulted = true;
                DalamudServices.PluginLog.Warning(exception, "[FrameOptimization] Independent Flip presenter initialization failed; falling back to native swapchain.");
                return;
            }

            try
            {
                var wakeHandle = wakeEvent.SafeWaitHandle.DangerousGetHandle();
                while (!stopping && !faulted)
                {
                    SyncPopupWindowState();

                    var slotIdx = Interlocked.Exchange(ref pendingSlotIndex, -1);
                    if (slotIdx >= 0)
                    {
                        Volatile.Write(ref activeSlotIndex, slotIdx);
                        try
                        {
                            if (!hidden)
                            {
                                ProcessSlot(slots[slotIdx]);
                            }
                        }
                        catch (Exception exception)
                        {
                            faulted = true;
                            DalamudServices.PluginLog.Warning(exception, "[FrameOptimization] Independent Flip presenter faulted; falling back to native swapchain.");
                            break;
                        }
                        finally
                        {
                            Volatile.Write(ref activeSlotIndex, -1);
                        }

                        continue;
                    }

                    _ = MsgWaitForMultipleObjects(1U, ref wakeHandle, false, 16U, QS_ALLINPUT);
                    PumpMessages();
                }
            }
            finally
            {
                CleanupWorkerResources();
            }
        }

        private bool InitializeFlipOutput()
        {
            if (!TryGetClientScreenRect(ownerHwnd, out var bounds))
            {
                return false;
            }

            lastBounds = bounds;
            var w = bounds.right - bounds.left;
            var h = bounds.bottom - bounds.top;
            if (w != (int)width || h != (int)height)
            {
                return false;
            }

            // 不设 WS_EX_LAYERED，确保 DWM 将覆盖窗提升为 Independent Flip 以便 VRR 追踪。
            popupHwnd = CreateWindowExW(
                WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_TRANSPARENT,
                "STATIC",
                string.Empty,
                WS_POPUP,
                bounds.left,
                bounds.top,
                w,
                h,
                ownerHwnd,
                nint.Zero,
                GetModuleHandleW(null),
                nint.Zero);
            if (popupHwnd == nint.Zero)
            {
                return false;
            }

            IDXGIFactory4* factory4 = null;
            if (Win32.FAILED(DirectX.CreateDXGIFactory1(Win32.__uuidof<IDXGIFactory4>(), (void**)&factory4)) || factory4 == null)
            {
                return false;
            }

            try
            {
                IDXGIFactory5* factory5 = null;
                if (Win32.SUCCEEDED(((IUnknown*)factory4)->QueryInterface(Win32.__uuidof<IDXGIFactory5>(), (void**)&factory5)) &&
                    factory5 != null)
                {
                    try
                    {
                        int tearing = 0;
                        if (Win32.SUCCEEDED(factory5->CheckFeatureSupport(DXGI_FEATURE.DXGI_FEATURE_PRESENT_ALLOW_TEARING, &tearing, sizeof(int))))
                        {
                            allowTearing = tearing != 0;
                        }
                    }
                    finally
                    {
                        factory5->Release();
                    }
                }

                var desc = new DXGI_SWAP_CHAIN_DESC1
                {
                    Width       = width,
                    Height      = height,
                    Format      = DXGI_FORMAT_R8G8B8A8_UNORM,
                    SampleDesc  = new DXGI_SAMPLE_DESC { Count = 1U, Quality = 0U },
                    BufferUsage = DXGI_USAGE_RENDER_TARGET,
                    BufferCount = SWAPCHAIN_BUFFER_COUNT,
                    SwapEffect  = DXGI_SWAP_EFFECT_FLIP_DISCARD,
                    Flags       = allowTearing ? (uint)DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING : 0U
                };

                IDXGISwapChain1* chain1 = null;
                var hr = factory4->CreateSwapChainForHwnd(
                    (IUnknown*)bridge.CommandQueue,
                    (HWND)popupHwnd,
                    &desc,
                    null,
                    null,
                    &chain1);
                if (Win32.FAILED(hr) || chain1 == null)
                {
                    return false;
                }

                try
                {
                    IDXGISwapChain4* chain4 = null;
                    if (Win32.FAILED(((IUnknown*)chain1)->QueryInterface(Win32.__uuidof<IDXGISwapChain4>(), (void**)&chain4)) || chain4 == null)
                    {
                        return false;
                    }

                    swapChain = chain4;
                }
                finally
                {
                    chain1->Release();
                }

                for (var i = 0; i < backend.MaxGeneratedFrames; i++)
                {
                    generatedScratch[i]  = bridge.CreateD3D12Scratch(DXGI_FORMAT_B8G8R8A8_UNORM, width, height, D3D12_RESOURCE_STATE_COMMON);
                    compositedScratch[i] = bridge.CreateD3D12Scratch(DXGI_FORMAT_R8G8B8A8_UNORM, width, height, D3D12_RESOURCE_STATE_COMMON);
                }

                if (!InitializeUICompositePipeline())
                {
                    DalamudServices.PluginLog.Warning("[FrameOptimization] Independent Flip UI composite pipeline init failed; falling back to native swapchain.");
                    return false;
                }

                if (IsDebugLogEnabled)
                {
                    DalamudServices.PluginLog.Information(
                        $"[FrameOptimization] Independent Flip presenter initialized ({width}x{height}, tearing={allowTearing}).");
                }
                return true;
            }
            finally
            {
                factory4->Release();
            }
        }

        private void ProcessSlot(FlipSlot slot)
        {
            if (swapChain == null || slot.SceneTwin is null || slot.RealBackTwin is null ||
                slot.DepthTwin is null || slot.MotionTwin is null)
            {
                return;
            }

            var genCount = Math.Clamp(slot.DesiredGeneratedCount, 1, backend.MaxGeneratedFrames);
            D3D12TextureInput? uiInput = slot.HasUI && slot.UITwin is not null ? slot.UITwin.Input : null;

            if (lastPassthroughFence != 0UL)
            {
                _ = bridge.WaitForFence(lastPassthroughFence, 250U);
                lastPassthroughFence = 0UL;
            }

            var produced = 0;
            var doneFence = bridge.ExecuteAsyncOnD3D12(
                slot.InputFenceValue,
                list =>
                {
                    produced = backend.RecordDirectD3D12(
                        list,
                        in slot.Inputs,
                        slot.SceneTwin.Input,
                        uiInput,
                        slot.DepthTwin.Input,
                        slot.MotionTwin.Input,
                        generatedScratch.AsSpan(0, genCount));

                    if (produced > 0)
                    {
                        RecordUIComposite(
                            list,
                            slot.SceneTwin.Input,
                            slot.RealBackTwin.Input,
                            uiInput,
                            produced,
                            passthroughReal: false);
                    }
                },
                collectTimestamps: false);

            if (produced <= 0)
            {
                PresentRealBack(slot);
                Interlocked.Increment(ref completedInputs);
                SyncPopupWindowState();
                return;
            }

            // 等待 GPU 完成补帧后再呈送，超时则继续等待释放共享 scratch 缓冲，防止下一帧覆写。
            if (!bridge.WaitForFence(doneFence, 25U))
            {
                if (!bridge.WaitForFence(doneFence, 250U))
                {
                    faulted = true;
                    DalamudServices.PluginLog.Warning("[FrameOptimization] Independent Flip GPU fence timed out; falling back to native swapchain.");
                }

                return;
            }

            var arrivalQPC = Stopwatch.GetTimestamp();
            if (lastSlotArrivalQPC != 0L && arrivalQPC > lastSlotArrivalQPC)
            {
                var delta = arrivalQPC - lastSlotArrivalQPC;
                if (delta < Stopwatch.Frequency / 10L)
                {
                    smoothedArrivalTicks = smoothedArrivalTicks <= 0.0
                        ? delta
                        : smoothedArrivalTicks + (delta - smoothedArrivalTicks) * 0.2;
                }
            }

            lastSlotArrivalQPC = arrivalQPC;

            activeGeneratedCount = produced;
            var freq = Stopwatch.Frequency;
            var minStepTicks = slot.ShownCapFPS > 0f
                ? (long)Math.Round(freq / Math.Clamp(slot.ShownCapFPS, 40f, 1000f))
                : 0L;
            var evenTicks = smoothedArrivalTicks > 0.0
                ? (long)Math.Round(smoothedArrivalTicks / (produced + 1))
                : minStepTicks;
            var stepTicks = evenTicks > 0L
                ? Math.Clamp(Math.Max(minStepTicks, evenTicks), minStepTicks, freq / 24L)
                : minStepTicks;
            var now = Stopwatch.GetTimestamp();
            var baseQPC = lastRealPresentQPC != 0L && now < lastRealPresentQPC + stepTicks && now > lastRealPresentQPC - stepTicks * 2L
                ? lastRealPresentQPC + stepTicks
                : now;

            for (var index = 0; index < produced; index++)
            {
                if (hidden || stopping || faulted)
                {
                    SyncPopupWindowState();
                    return;
                }

                var target = baseQPC + stepTicks * index;
                WaitUntilQPC(target);
                if (hidden || stopping || faulted)
                {
                    SyncPopupWindowState();
                    return;
                }

                PresentResource(compositedScratch[index].Resource, isGenerated: true);
            }

            if (hidden || stopping || faulted)
            {
                SyncPopupWindowState();
                return;
            }

            var realTarget = baseQPC + stepTicks * produced;
            WaitUntilQPC(realTarget);
            if (hidden || stopping || faulted)
            {
                SyncPopupWindowState();
                return;
            }

            lastRealPresentQPC = Stopwatch.GetTimestamp();
            PresentRealBack(slot);

            Interlocked.Increment(ref completedInputs);
            SyncPopupWindowState();
        }

        private void PresentRealBack(FlipSlot slot)
        {
            if (slot.RealBackTwin is null)
            {
                return;
            }

            if (slot.RealBackTwin.Input.Format == DXGI_FORMAT_R8G8B8A8_UNORM)
            {
                PresentResource(slot.RealBackTwin.Input.Resource, isGenerated: false);
                return;
            }

            if (slot.SceneTwin is null)
            {
                return;
            }

            // 非 RGBA8 后备缓冲经计算着色器直通拷入 RGBA8 缓冲再呈送，避免错用补帧图冒充真帧。
            lastPassthroughFence = bridge.ExecuteAsyncOnD3D12(
                0UL,
                list => RecordUIComposite(
                    list,
                    slot.SceneTwin.Input,
                    slot.RealBackTwin.Input,
                    null,
                    1,
                    passthroughReal: true),
                collectTimestamps: false);
            PresentResource(compositedScratch[0].Resource, isGenerated: false);
        }

        private void PresentResource
        (
            ID3D12Resource* source,
            bool            isGenerated
        )
        {
            if (swapChain == null || source == null)
            {
                return;
            }

            var backIndex = swapChain->GetCurrentBackBufferIndex();
            ID3D12Resource* backBuffer = null;
            if (Win32.FAILED(swapChain->GetBuffer(backIndex, Win32.__uuidof<ID3D12Resource>(), (void**)&backBuffer)) || backBuffer == null)
            {
                return;
            }

            try
            {
                var capturedBack = backBuffer;
                var capturedSource = source;
                var copyFence = bridge.ExecuteAsyncOnD3D12(
                    0UL,
                    list =>
                    {
                        var pre = stackalloc D3D12_RESOURCE_BARRIER[2];
                        pre[0] = D3D12_RESOURCE_BARRIER.InitTransition(capturedBack, D3D12_RESOURCE_STATE_PRESENT, D3D12_RESOURCE_STATE_COPY_DEST);
                        pre[1] = D3D12_RESOURCE_BARRIER.InitTransition(capturedSource, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_COPY_SOURCE);
                        list->ResourceBarrier(2U, pre);

                        list->CopyResource(capturedBack, capturedSource);

                        var post = stackalloc D3D12_RESOURCE_BARRIER[2];
                        post[0] = D3D12_RESOURCE_BARRIER.InitTransition(capturedBack, D3D12_RESOURCE_STATE_COPY_DEST, D3D12_RESOURCE_STATE_PRESENT);
                        post[1] = D3D12_RESOURCE_BARRIER.InitTransition(capturedSource, D3D12_RESOURCE_STATE_COPY_SOURCE, D3D12_RESOURCE_STATE_COMMON);
                        list->ResourceBarrier(2U, post);
                    },
                    collectTimestamps: false);

                _ = copyFence;
                var presentFlags = allowTearing ? DXGI_PRESENT_ALLOW_TEARING : 0U;
                var startQPC = Stopwatch.GetTimestamp();
                var hr = swapChain->Present(0U, presentFlags);
                var endQPC = Stopwatch.GetTimestamp();
                if (Win32.FAILED(hr))
                {
                    faulted = true;
                    DalamudServices.PluginLog.Warning($"[FrameOptimization] Independent Flip Present failed: 0x{hr.Value:X8}; falling back to native swapchain.");
                    return;
                }

                Interlocked.Increment(ref successfulPresents);
                presentSampleSink?.Invoke(startQPC, endQPC, isGenerated);
            }
            finally
            {
                backBuffer->Release();
            }
        }

        private void SyncPopupWindowState()
        {
            if (popupHwnd == nint.Zero)
            {
                return;
            }

            var shouldShow = !hidden &&
                !faulted &&
                Volatile.Read(ref successfulPresents) >= 2 &&
                GetForegroundWindow() == ownerHwnd &&
                !IsIconic(ownerHwnd) &&
                TryGetClientScreenRect(ownerHwnd, out var bounds) &&
                bounds.right - bounds.left == (int)width &&
                bounds.bottom - bounds.top == (int)height;

            if (!shouldShow)
            {
                if (IsWindowVisible(popupHwnd))
                {
                    ShowWindow(popupHwnd, SW_HIDE);
                }

                return;
            }

            if (TryGetClientScreenRect(ownerHwnd, out var current) &&
                (current.left != lastBounds.left || current.top != lastBounds.top))
            {
                lastBounds = current;
                SetWindowPos(popupHwnd, nint.Zero, current.left, current.top, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE | SWP_NOOWNERZORDER);
            }

            if (!IsWindowVisible(popupHwnd))
            {
                ShowWindow(popupHwnd, SW_SHOWNOACTIVATE);
            }
        }

        private void WaitUntilQPC(long targetQPC)
        {
            var freq = Stopwatch.Frequency;
            var remaining = targetQPC - Stopwatch.GetTimestamp();
            if (remaining <= 0L)
            {
                return;
            }

            if (remaining > freq * 3L / 4000L)
            {
                paceTimer ??= Win32Interop.CreateWaitableTimerExW(
                    nint.Zero,
                    nint.Zero,
                    Win32Interop.CREATE_WAITABLE_TIMER_HIGH_RESOLUTION,
                    TIMER_ALL_ACCESS);
                if (!paceTimer.IsInvalid)
                {
                    var halfMsTicks = freq / 2000L;
                    var dueTime = -(long)((remaining - halfMsTicks) * 10_000_000.0 / freq);
                    if (Win32Interop.SetWaitableTimer(paceTimer, in dueTime, 0, nint.Zero, nint.Zero, false))
                    {
                        Win32Interop.WaitForSingleObject(paceTimer, 50U);
                    }
                }
            }

            while (Stopwatch.GetTimestamp() < targetQPC)
            {
                Thread.SpinWait(20);
            }
        }

        private void PumpMessages()
        {
            while (PeekMessageW(out var msg, nint.Zero, 0U, 0U, PM_REMOVE))
            {
                TranslateMessage(ref msg);
                DispatchMessageW(ref msg);
            }
        }

        private void CleanupWorkerResources()
        {
            bridge.WaitIdle();
            for (var i = 0; i < generatedScratch.Length; i++)
            {
                D3D12InteropBridge.ReleaseScratch(ref generatedScratch[i]);
                D3D12InteropBridge.ReleaseScratch(ref compositedScratch[i]);
            }

            if (uiCompositeHeap != null)
            {
                uiCompositeHeap->Release();
                uiCompositeHeap = null;
            }

            if (uiCompositePSO != null)
            {
                uiCompositePSO->Release();
                uiCompositePSO = null;
            }

            if (uiCompositeRootSig != null)
            {
                uiCompositeRootSig->Release();
                uiCompositeRootSig = null;
            }

            if (swapChain != null)
            {
                swapChain->Release();
                swapChain = null;
            }

            if (popupHwnd != nint.Zero)
            {
                DestroyWindow(popupHwnd);
                popupHwnd = nint.Zero;
            }

            paceTimer?.Dispose();
            paceTimer = null;
        }

        private bool InitializeUICompositePipeline()
        {
            var dev = bridge.Device12;
            if (dev == null)
            {
                return false;
            }

            var bytecode = GetUIShaderBytecode();
            var sharedSrvRange = new D3D12_DESCRIPTOR_RANGE(D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 3U, 0U);
            var genSrvRange = new D3D12_DESCRIPTOR_RANGE(D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, 1U, 3U);
            var uavRange = new D3D12_DESCRIPTOR_RANGE(D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV, 1U, 0U);

            var rootParams = stackalloc D3D12_ROOT_PARAMETER[4];
            rootParams[0].InitAsDescriptorTable(1U, &sharedSrvRange);
            rootParams[1].InitAsDescriptorTable(1U, &genSrvRange);
            rootParams[2].InitAsDescriptorTable(1U, &uavRange);
            rootParams[3].InitAsConstants(4U, 0U);

            var rsDesc = new D3D12_ROOT_SIGNATURE_DESC(4U, rootParams);
            ID3DBlob* sigBlob = null;
            ID3DBlob* errBlob = null;
            try
            {
                var hr = DirectX.D3D12SerializeRootSignature(&rsDesc, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1_0, &sigBlob, &errBlob);
                if (Win32.FAILED(hr) || sigBlob == null)
                {
                    return false;
                }

                ID3D12RootSignature* createdRS = null;
                if (Win32.FAILED(dev->CreateRootSignature(0U, sigBlob->GetBufferPointer(), sigBlob->GetBufferSize(), Win32.__uuidof<ID3D12RootSignature>(), (void**)&createdRS)) ||
                    createdRS == null)
                {
                    return false;
                }

                uiCompositeRootSig = createdRS;
            }
            finally
            {
                if (errBlob != null)
                {
                    errBlob->Release();
                }

                if (sigBlob != null)
                {
                    sigBlob->Release();
                }
            }

            fixed (byte* pCode = bytecode)
            {
                var psoDesc = new D3D12_COMPUTE_PIPELINE_STATE_DESC
                {
                    pRootSignature = uiCompositeRootSig,
                    CS             = new D3D12_SHADER_BYTECODE(pCode, (nuint)bytecode.Length)
                };

                ID3D12PipelineState* createdPSO = null;
                if (Win32.FAILED(dev->CreateComputePipelineState(&psoDesc, Win32.__uuidof<ID3D12PipelineState>(), (void**)&createdPSO)) ||
                    createdPSO == null)
                {
                    return false;
                }

                uiCompositePSO = createdPSO;
            }

            // 布局：0..2 = shared SRV (scene, realBack, gameUI)，3..(3+M-1) = gen SRV，(3+M)..(3+2M-1) = out UAV。
            var heapDesc = new D3D12_DESCRIPTOR_HEAP_DESC
            {
                Type           = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                NumDescriptors = (uint)(3 + FrameGenController.MAX_GENERATED_FRAMES * 2),
                Flags          = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE
            };

            ID3D12DescriptorHeap* createdHeap = null;
            if (Win32.FAILED(dev->CreateDescriptorHeap(&heapDesc, Win32.__uuidof<ID3D12DescriptorHeap>(), (void**)&createdHeap)) ||
                createdHeap == null)
            {
                return false;
            }

            uiCompositeHeap         = createdHeap;
            cbvSrvUavDescriptorSize = dev->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            return true;
        }

        private void RecordUIComposite
        (
            ID3D12GraphicsCommandList* list,
            in D3D12TextureInput       sceneInput,
            in D3D12TextureInput       realBackInput,
            D3D12TextureInput?         gameUIInput,
            int                        outputCount,
            bool                       passthroughReal
        )
        {
            var dev = bridge.Device12;
            var scene = sceneInput.Resource;
            var realBack = realBackInput.Resource;
            var gameUI = gameUIInput is { Resource: not null } ui ? ui.Resource : null;
            if (dev == null || uiCompositeRootSig == null || uiCompositePSO == null || uiCompositeHeap == null ||
                scene == null || realBack == null || outputCount <= 0)
            {
                return;
            }

            var cpuStart = uiCompositeHeap->GetCPUDescriptorHandleForHeapStart();
            var gpuStart = uiCompositeHeap->GetGPUDescriptorHandleForHeapStart();

            static D3D12_SHADER_RESOURCE_VIEW_DESC MakeSRVDesc(DXGI_FORMAT fmt) => new()
            {
                Format                  = fmt,
                ViewDimension           = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = D3D12.D3D12_DEFAULT_SHADER_4_COMPONENT_MAPPING,
                Anonymous               = new D3D12_SHADER_RESOURCE_VIEW_DESC._Anonymous_e__Union
                {
                    Texture2D = new D3D12_TEX2D_SRV { MipLevels = 1U }
                }
            };

            var sceneSrvDesc = MakeSRVDesc(sceneInput.Format);
            var realSrvDesc  = MakeSRVDesc(realBackInput.Format);
            var uiSrvDesc    = MakeSRVDesc(gameUIInput is { Resource: not null } g ? g.Format : sceneInput.Format);
            var genSrvDesc   = MakeSRVDesc(DXGI_FORMAT_B8G8R8A8_UNORM);

            var h0 = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = cpuStart.ptr };
            var h1 = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = cpuStart.ptr + cbvSrvUavDescriptorSize };
            var h2 = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = cpuStart.ptr + cbvSrvUavDescriptorSize * 2U };
            dev->CreateShaderResourceView(scene, &sceneSrvDesc, h0);
            dev->CreateShaderResourceView(realBack, &realSrvDesc, h1);
            dev->CreateShaderResourceView(gameUI != null ? gameUI : scene, &uiSrvDesc, h2);

            var uavDesc = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format        = DXGI_FORMAT_R8G8B8A8_UNORM,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D
            };

            const int UAV_BASE = 3 + FrameGenController.MAX_GENERATED_FRAMES;
            for (var i = 0; i < outputCount; i++)
            {
                var genSrvHandle = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = cpuStart.ptr + cbvSrvUavDescriptorSize * (uint)(3 + i) };
                var outUavHandle = new D3D12_CPU_DESCRIPTOR_HANDLE { ptr = cpuStart.ptr + cbvSrvUavDescriptorSize * (uint)(UAV_BASE + i) };
                dev->CreateShaderResourceView(generatedScratch[i].Resource, &genSrvDesc, genSrvHandle);
                dev->CreateUnorderedAccessView(compositedScratch[i].Resource, null, &uavDesc, outUavHandle);
            }

            var pre = stackalloc D3D12_RESOURCE_BARRIER[3 + FrameGenController.MAX_GENERATED_FRAMES * 2];
            var preCount = 0;
            pre[preCount++] = D3D12_RESOURCE_BARRIER.InitTransition(scene, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            pre[preCount++] = D3D12_RESOURCE_BARRIER.InitTransition(realBack, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            if (gameUI != null)
            {
                pre[preCount++] = D3D12_RESOURCE_BARRIER.InitTransition(gameUI, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            }

            for (var i = 0; i < outputCount; i++)
            {
                pre[preCount++] = D3D12_RESOURCE_BARRIER.InitTransition(generatedScratch[i].Resource, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
                pre[preCount++] = D3D12_RESOURCE_BARRIER.InitTransition(compositedScratch[i].Resource, D3D12_RESOURCE_STATE_COMMON, D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            }

            list->ResourceBarrier((uint)preCount, pre);

            var heap = uiCompositeHeap;
            list->SetDescriptorHeaps(1U, &heap);
            list->SetComputeRootSignature(uiCompositeRootSig);
            list->SetPipelineState(uiCompositePSO);
            list->SetComputeRootDescriptorTable(0U, gpuStart);

            var constants = stackalloc uint[4] { width, height, gameUI != null ? 1U : 0U, passthroughReal ? 1U : 0U };
            list->SetComputeRoot32BitConstants(3U, 4U, constants, 0U);

            var groupsX = (width + 7U) / 8U;
            var groupsY = (height + 7U) / 8U;
            for (var i = 0; i < outputCount; i++)
            {
                var genSrvGpu = new D3D12_GPU_DESCRIPTOR_HANDLE { ptr = gpuStart.ptr + cbvSrvUavDescriptorSize * (uint)(3 + i) };
                var outUavGpu = new D3D12_GPU_DESCRIPTOR_HANDLE { ptr = gpuStart.ptr + cbvSrvUavDescriptorSize * (uint)(UAV_BASE + i) };
                list->SetComputeRootDescriptorTable(1U, genSrvGpu);
                list->SetComputeRootDescriptorTable(2U, outUavGpu);
                list->Dispatch(groupsX, groupsY, 1U);
            }

            var post = stackalloc D3D12_RESOURCE_BARRIER[3 + FrameGenController.MAX_GENERATED_FRAMES * 2];
            var postCount = 0;
            post[postCount++] = D3D12_RESOURCE_BARRIER.InitTransition(scene, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COMMON);
            post[postCount++] = D3D12_RESOURCE_BARRIER.InitTransition(realBack, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COMMON);
            if (gameUI != null)
            {
                post[postCount++] = D3D12_RESOURCE_BARRIER.InitTransition(gameUI, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COMMON);
            }

            for (var i = 0; i < outputCount; i++)
            {
                post[postCount++] = D3D12_RESOURCE_BARRIER.InitTransition(generatedScratch[i].Resource, D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATE_COMMON);
                post[postCount++] = D3D12_RESOURCE_BARRIER.InitTransition(compositedScratch[i].Resource, D3D12_RESOURCE_STATE_UNORDERED_ACCESS, D3D12_RESOURCE_STATE_COMMON);
            }

            list->ResourceBarrier((uint)postCount, post);
        }

        private static byte[] GetUIShaderBytecode()
        {
            lock (UIShaderGate)
            {
                if (cachedUIShaderBytecode is { Length: > 0 })
                {
                    return cachedUIShaderBytecode;
                }

                ID3DBlob* code = null;
                ID3DBlob* errors = null;
                var sourceBytes = Encoding.UTF8.GetBytes(UI_COMPOSITE_HLSL);
                var entryBytes = "main\0"u8;
                var targetBytes = "cs_5_0\0"u8;

                try
                {
                    fixed (byte* pSrc = sourceBytes)
                    fixed (byte* pEntry = entryBytes)
                    fixed (byte* pTarget = targetBytes)
                    {
                        var hr = DirectX.D3DCompile(
                            pSrc,
                            (nuint)sourceBytes.Length,
                            null,
                            null,
                            null,
                            (sbyte*)pEntry,
                            (sbyte*)pTarget,
                            0U,
                            0U,
                            &code,
                            &errors);
                        if (Win32.FAILED(hr) || code == null)
                        {
                            throw new InvalidOperationException($"D3DCompile(FlipUIComposite) failed: 0x{hr.Value:X8}");
                        }
                    }

                    var length = (int)code->GetBufferSize();
                    var bytes = new byte[length];
                    Marshal.Copy((nint)code->GetBufferPointer(), bytes, 0, length);
                    cachedUIShaderBytecode = bytes;
                    return bytes;
                }
                finally
                {
                    if (errors != null)
                    {
                        errors->Release();
                    }

                    if (code != null)
                    {
                        code->Release();
                    }
                }
            }
        }

        private static bool TryGetClientScreenRect
        (
            nint     hwnd,
            out RECT rect
        )
        {
            rect = default;
            if (!GetClientRect(hwnd, out var client))
            {
                return false;
            }

            var topLeft = new POINT { x = client.left, y = client.top };
            var bottomRight = new POINT { x = client.right, y = client.bottom };
            if (!ClientToScreen(hwnd, ref topLeft) || !ClientToScreen(hwnd, ref bottomRight))
            {
                return false;
            }

            rect = new RECT
            {
                left   = topLeft.x,
                top    = topLeft.y,
                right  = bottomRight.x,
                bottom = bottomRight.y
            };
            return rect.right > rect.left && rect.bottom > rect.top;
        }

        public void Dispose()
        {
            stopping = true;
            hidden   = true;
            wakeEvent.Set();
            if (workerThread.IsAlive)
            {
                workerThread.Join(2000);
            }

            foreach (var slot in slots)
            {
                D3D12InteropBridge.ReleaseTwin(slot.SceneTwin);
                D3D12InteropBridge.ReleaseTwin(slot.UITwin);
                D3D12InteropBridge.ReleaseTwin(slot.DepthTwin);
                D3D12InteropBridge.ReleaseTwin(slot.MotionTwin);
                D3D12InteropBridge.ReleaseTwin(slot.RealBackTwin);
                slot.SceneTwin    = null;
                slot.UITwin       = null;
                slot.DepthTwin    = null;
                slot.MotionTwin   = null;
                slot.RealBackTwin = null;
            }

            wakeEvent.Dispose();
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MSG
        {
            public nint  hwnd;
            public uint  message;
            public nuint wParam;
            public nint  lParam;
            public uint  time;
            public POINT pt;
        }

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern nint CreateWindowExW(
            uint dwExStyle, string lpClassName, string lpWindowName, uint dwStyle,
            int x, int y, int nWidth, int nHeight, nint hWndParent, nint hMenu, nint hInstance, nint lpParam);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(nint hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ShowWindow(nint hWnd, int nCmdShow);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(nint hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint GetForegroundWindow();

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(nint hWnd);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(nint hWnd, out RECT lpRect);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool ClientToScreen(nint hWnd, ref POINT lpPoint);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern uint MsgWaitForMultipleObjects(uint nCount, ref nint pHandles, [MarshalAs(UnmanagedType.Bool)] bool bWaitAll, uint dwMilliseconds, uint dwWakeMask);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PeekMessageW(out MSG lpMsg, nint hWnd, uint wMsgFilterMin, uint wMsgFilterMax, uint wRemoveMsg);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref MSG lpMsg);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern nint DispatchMessageW(ref MSG lpMsg);

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public uint cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint GetWindowLongPtrW(nint hWnd, int nIndex);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern nint MonitorFromWindow(nint hwnd, uint dwFlags);

        [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetMonitorInfoW(nint hMonitor, ref MONITORINFO lpmi);

        [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern nint GetModuleHandleW(string? lpModuleName);
    }
}
