using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using TreeTools.Lifecycle;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class BackgroundPowerSaver
{
    internal readonly record struct FrameStatsSnapshot
    (
        float NativeFPS,
        float PresentedFPS,
        float GeneratedPerSecond,
        int   FrameMultiplier,
        float AverageFrameTimeMS,
        float FrameTimeP50MS,
        float FrameTimeP99MS,
        bool  HasLows,
        float OnePercentLowFPS,
        float OnePercentLowMS,
        float PointOnePercentLowFPS,
        float PointOnePercentLowMS,
        float LongestFPS,
        float LongestMS,
        float GraphMedianMS,
        float GraphMaxMS,
        int   GraphSampleCount
    );

    internal readonly record struct HardwareTelemetrySnapshot
    (
        string GPUName,
        bool   HasGPUUtilization,
        float  GPUUtilizationPercent,
        bool   HasGPUTemperature,
        int    GPUTemperatureC,
        bool   HasCPU,
        float  ProcessCPUPercent,
        float  TotalCPUPercent,
        bool   HasBusiestThread,
        float  BusiestThreadPercent,
        bool   HasRAM,
        ulong  ProcessWorkingSetBytes,
        ulong  ManagedHeapBytes,
        bool   HasVRAM,
        ulong  LocalVRAMUsageBytes,
        ulong  LocalVRAMBudgetBytes,
        ulong  SharedVRAMUsageBytes,
        ulong  SharedVRAMBudgetBytes,
        uint   OutputWidth,
        uint   OutputHeight
    );

    internal static FrameStatsSnapshot ComputeFrameStats
    (
        ReadOnlySpan<float> minuteSamplesChronological,
        ReadOnlySpan<float> graphSamplesChronological,
        Span<float>         sortScratch,
        int                 frameMultiplier
    )
    {
        var safeMultiplier = Math.Max(1, frameMultiplier);
        var minuteCount = minuteSamplesChronological.Length;
        var graphCount = graphSamplesChronological.Length;

        if (minuteCount == 0 && graphCount == 0)
        {
            return new(
                0f, 0f, 0f, safeMultiplier, 0f, 0f, 0f,
                false, 0f, 0f, 0f, 0f, 0f, 0f, 0f, GRAPH_MIN_TOP_MS, 0);
        }

        var rateFrames = 0;
        var rateSumMS = 0f;
        for (var i = minuteCount - 1; i >= 0; i--)
        {
            var ms = minuteSamplesChronological[i];
            if (!float.IsFinite(ms) || ms <= 0f)
            {
                continue;
            }

            if (rateSumMS >= RATE_WINDOW_MS && rateFrames > 0)
            {
                break;
            }

            rateSumMS += ms;
            rateFrames++;
        }

        var avgMS = rateFrames > 0 ? rateSumMS / rateFrames : 0f;
        var nativeFPS = avgMS > 0.001f ? 1000f / avgMS : 0f;
        var presentedFPS = nativeFPS * safeMultiplier;
        var generatedPerSec = safeMultiplier > 1 ? MathF.Max(0f, presentedFPS - nativeFPS) : 0f;

        var graphMax = 0f;
        var graphMedian = avgMS;
        if (graphCount > 0)
        {
            var copyLen = Math.Min(graphCount, sortScratch.Length);
            var validGraph = 0;
            for (var i = 0; i < copyLen; i++)
            {
                var ms = graphSamplesChronological[i];
                if (!float.IsFinite(ms) || ms <= 0f)
                {
                    continue;
                }

                sortScratch[validGraph++] = ms;
                if (ms > graphMax)
                {
                    graphMax = ms;
                }
            }

            if (validGraph > 0)
            {
                sortScratch[..validGraph].Sort();
                graphMedian = sortScratch[validGraph / 2];
            }
        }

        graphMax = ComputeOscilloscopeTargetTopMS(graphMedian, graphMax);

        var hasLows = false;
        var p50MS = avgMS;
        var p99MS = 0f;
        var oneLowMS = 0f;
        var oneLowFPS = 0f;
        var tenthLowMS = 0f;
        var tenthLowFPS = 0f;
        var longestMS = 0f;
        var longestFPS = 0f;

        var sampleCopy = Math.Min(minuteCount, sortScratch.Length);
        var validCount = 0;
        var startIdx = minuteCount - sampleCopy;
        for (var i = 0; i < sampleCopy; i++)
        {
            var ms = minuteSamplesChronological[startIdx + i];
            if (float.IsFinite(ms) && ms > 0f)
            {
                sortScratch[validCount++] = ms;
            }
        }

        if (validCount >= MIN_PERCENTILE_SAMPLES)
        {
            var sorted = sortScratch[..validCount];
            sorted.Sort();

            p50MS = sorted[validCount / 2];
            p99MS = sorted[Math.Clamp((int)(validCount * 0.99), 0, validCount - 1)];

            var oneCount = (validCount + 99) / 100;
            var tenthCount = (validCount + 999) / 1000;

            var oneSum = 0d;
            for (var i = validCount - oneCount; i < validCount; i++)
            {
                oneSum += sorted[i];
            }

            var tenthSum = 0d;
            for (var i = validCount - tenthCount; i < validCount; i++)
            {
                tenthSum += sorted[i];
            }

            oneLowMS    = (float)(oneSum / oneCount);
            tenthLowMS  = (float)(tenthSum / tenthCount);
            longestMS   = sorted[validCount - 1];
            oneLowFPS   = oneLowMS > 0.001f ? 1000f / oneLowMS : 0f;
            tenthLowFPS = tenthLowMS > 0.001f ? 1000f / tenthLowMS : 0f;
            longestFPS  = longestMS > 0.001f ? 1000f / longestMS : 0f;
            hasLows     = true;
        }

        return new(
            nativeFPS,
            presentedFPS,
            generatedPerSec,
            safeMultiplier,
            avgMS,
            p50MS,
            p99MS,
            hasLows,
            oneLowFPS,
            oneLowMS,
            tenthLowFPS,
            tenthLowMS,
            longestFPS,
            longestMS,
            graphMedian,
            graphMax,
            graphCount);
    }

    internal static void AdvanceGraphBuckets
    (
        float[]   ring,
        ref int   head,
        ref int   count,
        ref float bucketElapsedMS,
        ref float bucketMaxMS,
        float     dtMS
    )
    {
        if (!float.IsFinite(dtMS) || dtMS <= 0f || ring.Length == 0)
        {
            return;
        }

        var capacity = ring.Length;
        bucketElapsedMS += dtMS;
        if (dtMS > bucketMaxMS)
        {
            bucketMaxMS = dtMS;
        }

        if (bucketElapsedMS < GRAPH_BUCKET_MS)
        {
            return;
        }

        var steps = (int)(bucketElapsedMS / GRAPH_BUCKET_MS);
        bucketElapsedMS -= steps * GRAPH_BUCKET_MS;
        var emitCount = Math.Min(steps, capacity);
        var emittedValue = bucketMaxMS;
        for (var i = 0; i < emitCount; i++)
        {
            ring[head] = emittedValue;
            head       = (head + 1) % capacity;
            if (count < capacity)
            {
                count++;
            }
        }

        bucketMaxMS = 0f;
    }

    internal static float ComputeOscilloscopeTargetTopMS
    (
        float medianMS,
        float peakMS
    )
    {
        var validMedian = float.IsFinite(medianMS) && medianMS > 0.1f ? medianMS : 0f;
        var validPeak = float.IsFinite(peakMS) && peakMS > 0f ? peakMS : 0f;
        var baselineTop = MathF.Max(GRAPH_MIN_TOP_MS, validMedian * GRAPH_BASELINE_MULTIPLIER);
        var peakCap = MathF.Max(baselineTop * GRAPH_PEAK_CAP_MULTIPLIER, GRAPH_PEAK_CAP_FLOOR_MS);
        var desiredPeakTop = MathF.Min(validPeak * GRAPH_PEAK_HEADROOM, peakCap);
        return MathF.Max(baselineTop, desiredPeakTop);
    }

    internal static float StepSmoothOscilloscopeTopMS
    (
        float currentTopMS,
        float targetTopMS,
        float deltaSeconds
    )
    {
        if (!float.IsFinite(targetTopMS) || targetTopMS <= 0f)
        {
            return GRAPH_MIN_TOP_MS;
        }

        if (!float.IsFinite(currentTopMS) || currentTopMS <= 0f || !float.IsFinite(deltaSeconds) || deltaSeconds <= 0f)
        {
            return targetTopMS;
        }

        var clampedDt = Math.Clamp(deltaSeconds, 0.001f, 0.25f);
        var tau = targetTopMS > currentTopMS ? GRAPH_SCALE_RISE_TAU_SEC : GRAPH_SCALE_FALL_TAU_SEC;
        var alpha = 1f - MathF.Exp(-clampedDt / tau);
        var next = currentTopMS + (targetTopMS - currentTopMS) * alpha;
        return MathF.Abs(next - targetTopMS) < 0.05f ? targetTopMS : next;
    }

    internal static void ParseProcessThreadTimes
    (
        ReadOnlySpan<byte>       systemProcessBuffer,
        uint                     processID,
        Dictionary<uint, ulong>  destination
    )
    {
        destination.Clear();
        const int HEADER_SIZE = 0x100;
        const int THREAD_SIZE = 0x50;

        var offset = 0;
        var totalLength = systemProcessBuffer.Length;
        while (offset + HEADER_SIZE <= totalLength)
        {
            var nextEntryOffset = MemoryMarshal.Read<uint>(systemProcessBuffer.Slice(offset, 4));
            var end = nextEntryOffset == 0U ? totalLength : offset + (int)nextEntryOffset;
            if (end < offset + HEADER_SIZE || end > totalLength)
            {
                break;
            }

            var pid = MemoryMarshal.Read<ulong>(systemProcessBuffer.Slice(offset + 0x50, 8));
            if (pid == processID)
            {
                var threadCount = (int)MemoryMarshal.Read<uint>(systemProcessBuffer.Slice(offset + 4, 4));
                var maxFit = (end - (offset + HEADER_SIZE)) / THREAD_SIZE;
                var count = Math.Min(threadCount, maxFit);
                for (var i = 0; i < count; i++)
                {
                    var threadOffset = offset + HEADER_SIZE + i * THREAD_SIZE;
                    var tid = (uint)MemoryMarshal.Read<ulong>(systemProcessBuffer.Slice(threadOffset + 0x30, 8));
                    if (tid == 0U)
                    {
                        continue;
                    }

                    var kernel = Math.Max(0L, MemoryMarshal.Read<long>(systemProcessBuffer.Slice(threadOffset, 8)));
                    var user = Math.Max(0L, MemoryMarshal.Read<long>(systemProcessBuffer.Slice(threadOffset + 8, 8)));
                    destination[tid] = (ulong)kernel + (ulong)user;
                }

                return;
            }

            if (nextEntryOffset == 0U)
            {
                break;
            }

            offset = end;
        }
    }

    internal static string FormatShortGPUName(string fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
        {
            return string.Empty;
        }

        var trimmed = fullName.Trim();
        ReadOnlySpan<string> prefixes =
        [
            "NVIDIA GeForce ",
            "NVIDIA ",
            "AMD Radeon(TM) ",
            "AMD Radeon ",
            "Intel(R) Arc(TM) ",
            "Intel(R) "
        ];
        foreach (var prefix in prefixes)
        {
            if (trimmed.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                trimmed = trimmed[prefix.Length..].Trim();
                break;
            }
        }

        if (trimmed.EndsWith(" SUPER", StringComparison.OrdinalIgnoreCase))
        {
            trimmed = $"{trimmed[..^6]} S";
        }

        return trimmed.Length > 20 ? trimmed[..20].TrimEnd() : trimmed;
    }

    internal static string FormatCompactOutputResolution
    (
        uint width,
        uint height
    )
    {
        if (width == 3840U && height == 2160U)
        {
            return "4K";
        }

        if (width == 2560U && height == 1440U)
        {
            return "2K";
        }

        if (width == 1920U && height == 1080U)
        {
            return "1080p";
        }

        return $"{width}×{height}";
    }

    internal static string FormatGB(ulong bytes) =>
        $"{bytes / BYTES_PER_GIB:0.0} GB";

    internal static string FormatCompactGB(ulong bytes) =>
        $"{bytes / BYTES_PER_GIB:0.0}G";

    private sealed unsafe class TelemetrySampler : IDisposable
    {
        private readonly object frameGate  = new();
        private readonly object nativeGate = new();

        private readonly float[] graphRing    = new float[GRAPH_CAPACITY];
        private readonly float[] graphLinear  = new float[GRAPH_CAPACITY];
        private readonly float[] minuteRing   = new float[MINUTE_CAPACITY];
        private readonly float[] minuteLinear = new float[MINUTE_CAPACITY];
        private readonly float[] sortScratch  = new float[MINUTE_CAPACITY];

        private int    graphHead;
        private int    graphCount;
        private float  graphBucketElapsedMS;
        private float  graphBucketMaxMS;
        private int    minuteHead;
        private int    minuteCount;
        private double minuteSumMS;
        private long   lastFrameQPC;
        private long   nextFrameStatsRefreshTick;
        private long   nextHardwarePollTick;
        private int    hardwarePollInFlight;
        private bool   disposed;

        // 主线程同步的活动图形设备元数据
        private bool   adapterMetaCaptured;
        private uint   adapterLuidLow;
        private int    adapterLuidHigh;
        private uint   adapterVendorID;
        private string adapterGPUName = string.Empty;
        private uint   liveOutputWidth;
        private uint   liveOutputHeight;

        // 后台线程独享的原生采样句柄与缓存
        private IDXGIAdapter3*                  dxgiAdapter3;
        private bool                            dxgiTried;
        private nint                            pdhQuery;
        private nint                            pdhCounter;
        private bool                            pdhTried;
        private bool                            pdhPrimed;
        private nint                            nvmlModule;
        private nint                            nvmlDevice;
        private delegate* unmanaged[Cdecl]<int> nvmlShutdownFn;
        private delegate* unmanaged[Cdecl]<nint, uint, uint*, int>            nvmlGetTempFn;
        private delegate* unmanaged[Cdecl]<nint, NvmlUtilization*, int>       nvmlGetUtilFn;
        private bool                            nvmlTried;
        private byte[]                          sysInfoBuffer   = new byte[256 * 1024];
        private Dictionary<uint, ulong>         prevThreadTimes = new(128);
        private Dictionary<uint, ulong>         currThreadTimes = new(128);
        private bool                            hasCPUBaseline;
        private long                            prevCPUQPC;
        private ulong                           prevProcessCPUTicks;
        private ulong                           prevSystemIdleTicks;
        private ulong                           prevSystemTotalTicks;

        public FrameStatsSnapshot LatestFrameStats { get; private set; }

        public HardwareTelemetrySnapshot LatestHardware { get; private set; }

        public int CopyLiveGraph
        (
            Span<float> destination,
            long        nowQPC,
            out float   subBucketProgress,
            out float   liveTipMS,
            out float   livePeakMS
        )
        {
            lock (frameGate)
            {
                var count = Math.Min(graphCount, destination.Length);
                var start = (graphHead - count + GRAPH_CAPACITY) % GRAPH_CAPACITY;
                var peak = 0f;
                for (var i = 0; i < count; i++)
                {
                    var ms = graphRing[(start + i) % GRAPH_CAPACITY];
                    destination[i] = ms;
                    if (float.IsFinite(ms) && ms > peak)
                    {
                        peak = ms;
                    }
                }

                var extraMS = lastFrameQPC != 0L && nowQPC > lastFrameQPC
                    ? Math.Clamp((float)((nowQPC - lastFrameQPC) * 1000.0 / Stopwatch.Frequency), 0f, GRAPH_BUCKET_MS)
                    : 0f;
                subBucketProgress = Math.Clamp((graphBucketElapsedMS + extraMS) / GRAPH_BUCKET_MS, 0f, 1f);
                liveTipMS = graphBucketMaxMS > 0f
                    ? graphBucketMaxMS
                    : count > 0 ? destination[count - 1] : 0f;
                if (float.IsFinite(liveTipMS) && liveTipMS > peak)
                {
                    peak = liveTipMS;
                }

                livePeakMS = peak;
                return count;
            }
        }

        public void RecordFrame(long nowQPC)
        {
            lock (frameGate)
            {
                if (lastFrameQPC != 0L && nowQPC > lastFrameQPC)
                {
                    var dtMS = (float)((nowQPC - lastFrameQPC) * 1000.0 / Stopwatch.Frequency);
                    if (dtMS is >= 0.1f and <= 2000f)
                    {
                        AdvanceGraphBuckets(
                            graphRing,
                            ref graphHead,
                            ref graphCount,
                            ref graphBucketElapsedMS,
                            ref graphBucketMaxMS,
                            dtMS);

                        if (minuteCount == MINUTE_CAPACITY)
                        {
                            minuteSumMS -= minuteRing[minuteHead];
                            minuteHead = (minuteHead + 1) % MINUTE_CAPACITY;
                            minuteCount--;
                        }

                        var tail = (minuteHead + minuteCount) % MINUTE_CAPACITY;
                        minuteRing[tail] = dtMS;
                        minuteCount++;
                        minuteSumMS += dtMS;

                        while (minuteCount > 1 && minuteSumMS - minuteRing[minuteHead] >= MINUTE_WINDOW_MS)
                        {
                            minuteSumMS -= minuteRing[minuteHead];
                            minuteHead = (minuteHead + 1) % MINUTE_CAPACITY;
                            minuteCount--;
                        }
                    }
                }

                lastFrameQPC = nowQPC;
            }
        }

        public void ResetFrameHistory()
        {
            lock (frameGate)
            {
                graphHead                 = 0;
                graphCount                = 0;
                graphBucketElapsedMS      = 0f;
                graphBucketMaxMS          = 0f;
                minuteHead                = 0;
                minuteCount               = 0;
                minuteSumMS               = 0d;
                lastFrameQPC              = 0L;
                nextFrameStatsRefreshTick = 0L;
                LatestFrameStats          = default;
            }
        }

        public void RefreshIfNeeded
        (
            long            nowTick,
            bool            telemetryVisible,
            int             frameMultiplier,
            FeatureLifetime lifetime
        )
        {
            if (!telemetryVisible)
            {
                return;
            }

            SyncLiveDeviceMetadata();

            if (nowTick >= nextFrameStatsRefreshTick)
            {
                nextFrameStatsRefreshTick = nowTick + FRAME_STATS_REFRESH_MS;
                ComputePublishedFrameStats(frameMultiplier);
            }

            if (nowTick >= nextHardwarePollTick &&
                !lifetime.IsStopping &&
                Interlocked.CompareExchange(ref hardwarePollInFlight, 1, 0) == 0)
            {
                nextHardwarePollTick = nowTick + HARDWARE_POLL_INTERVAL_MS;
                try
                {
                    var task = Task.Run(SampleHardwareWorker);
                    lifetime.Track(task);
                }
                catch (ObjectDisposedException)
                {
                    Volatile.Write(ref hardwarePollInFlight, 0);
                }
            }
        }

        public int ReadQuickNativeFPS()
        {
            lock (frameGate)
            {
                if (minuteCount == 0)
                {
                    return 0;
                }

                var frames = 0;
                var sumMS = 0f;
                for (var i = minuteCount - 1; i >= 0; i--)
                {
                    var idx = (minuteHead + i) % MINUTE_CAPACITY;
                    var ms = minuteRing[idx];
                    if (sumMS >= RATE_WINDOW_MS && frames > 0)
                    {
                        break;
                    }

                    sumMS += ms;
                    frames++;
                }

                return sumMS > 0.001f ? (int)MathF.Round(frames * 1000f / sumMS) : 0;
            }
        }

        private void ComputePublishedFrameStats(int frameMultiplier)
        {
            int gCount;
            int mCount;
            lock (frameGate)
            {
                gCount = graphCount;
                var gStart = (graphHead - gCount + GRAPH_CAPACITY) % GRAPH_CAPACITY;
                for (var i = 0; i < gCount; i++)
                {
                    graphLinear[i] = graphRing[(gStart + i) % GRAPH_CAPACITY];
                }

                mCount = minuteCount;
                for (var i = 0; i < mCount; i++)
                {
                    minuteLinear[i] = minuteRing[(minuteHead + i) % MINUTE_CAPACITY];
                }
            }

            var stats = ComputeFrameStats(
                minuteLinear.AsSpan(0, mCount),
                graphLinear.AsSpan(0, gCount),
                sortScratch,
                frameMultiplier);

            lock (frameGate)
            {
                LatestFrameStats = stats;
            }
        }

        private void SyncLiveDeviceMetadata()
        {
            var device = Device.Instance();
            if (device == null)
            {
                return;
            }

            if (device->Width is > 0U and <= 16384U && device->Height is > 0U and <= 16384U)
            {
                liveOutputWidth  = device->Width;
                liveOutputHeight = device->Height;
            }

            if (adapterMetaCaptured || device->D3D11Forwarder == null)
            {
                return;
            }

            adapterVendorID = device->VendorId;
            try
            {
                IDXGIDevice* dxgiDevice = null;
                var forwarder = (IUnknown*)device->D3D11Forwarder;
                if (Win32.SUCCEEDED(forwarder->QueryInterface(Win32.__uuidof<IDXGIDevice>(), (void**)&dxgiDevice)) &&
                    dxgiDevice != null)
                {
                    try
                    {
                        IDXGIAdapter* adapter = null;
                        if (Win32.SUCCEEDED(dxgiDevice->GetAdapter(&adapter)) && adapter != null)
                        {
                            try
                            {
                                DXGI_ADAPTER_DESC desc = default;
                                if (Win32.SUCCEEDED(adapter->GetDesc(&desc)))
                                {
                                    adapterLuidLow      = desc.AdapterLuid.LowPart;
                                    adapterLuidHigh     = desc.AdapterLuid.HighPart;
                                    adapterVendorID     = desc.VendorId;
                                    adapterGPUName      = new string((char*)&desc.Description).Trim();
                                    adapterMetaCaptured = true;
                                }
                            }
                            finally
                            {
                                adapter->Release();
                            }
                        }
                    }
                    finally
                    {
                        dxgiDevice->Release();
                    }
                }
            }
            catch
            {
                // 忽略设备元数据查询异常，后续周期自动重试。
            }
        }

        private void SampleHardwareWorker()
        {
            try
            {
                lock (nativeGate)
                {
                    if (disposed)
                    {
                        return;
                    }

                    var prev = LatestHardware;

                    var (hasCpu, procCpu, totalCpu, hasBusiest, busiest) = SampleCPU(prev);
                    var (hasRam, workingSet, managedHeap) = SampleRAM();
                    var (hasVram, localUse, localBudget, sharedUse, sharedBudget) = SampleVRAM();
                    var (hasGpuUtil, gpuUtil, hasGpuTemp, gpuTemp) = SampleGPU(prev);

                    var gpuName = adapterGPUName.Length > 0 ? adapterGPUName : prev.GPUName;
                    LatestHardware = new(
                        gpuName,
                        hasGpuUtil,
                        gpuUtil,
                        hasGpuTemp,
                        gpuTemp,
                        hasCpu,
                        procCpu,
                        totalCpu,
                        hasBusiest,
                        busiest,
                        hasRam,
                        workingSet,
                        managedHeap,
                        hasVram,
                        localUse,
                        localBudget,
                        sharedUse,
                        sharedBudget,
                        liveOutputWidth,
                        liveOutputHeight);
                }
            }
            catch
            {
                // 后台遥测采集异常不向上冒泡。
            }
            finally
            {
                Volatile.Write(ref hardwarePollInFlight, 0);
            }
        }

        private (bool HasCpu, float ProcCpu, float TotalCpu, bool HasBusiest, float Busiest) SampleCPU(in HardwareTelemetrySnapshot prev)
        {
            var proc = GetCurrentProcess();
            if (!GetProcessTimes(proc, out _, out _, out var pKernel, out var pUser) ||
                !GetSystemTimes(out var sIdle, out var sKernel, out var sUser))
            {
                return (prev.HasCPU, prev.ProcessCPUPercent, prev.TotalCPUPercent, prev.HasBusiestThread, prev.BusiestThreadPercent);
            }

            var nowQPC = Stopwatch.GetTimestamp();
            var procTicks = pKernel + pUser;
            var totalTicks = sKernel + sUser;
            var idleTicks = sIdle;

            QueryCurrentProcessThreads(currThreadTimes);

            if (!hasCPUBaseline)
            {
                hasCPUBaseline       = true;
                prevCPUQPC           = nowQPC;
                prevProcessCPUTicks  = procTicks;
                prevSystemIdleTicks  = idleTicks;
                prevSystemTotalTicks = totalTicks;
                (prevThreadTimes, currThreadTimes) = (currThreadTimes, prevThreadTimes);
                return (prev.HasCPU, prev.ProcessCPUPercent, prev.TotalCPUPercent, prev.HasBusiestThread, prev.BusiestThreadPercent);
            }

            var wallSeconds = (nowQPC - prevCPUQPC) / (double)Stopwatch.Frequency;
            var deltaTotal = totalTicks >= prevSystemTotalTicks ? totalTicks - prevSystemTotalTicks : 0UL;
            if (wallSeconds < 0.25 || deltaTotal == 0UL)
            {
                return (prev.HasCPU, prev.ProcessCPUPercent, prev.TotalCPUPercent, prev.HasBusiestThread, prev.BusiestThreadPercent);
            }

            var deltaIdle = idleTicks >= prevSystemIdleTicks ? idleTicks - prevSystemIdleTicks : 0UL;
            var deltaBusy = deltaTotal > deltaIdle ? deltaTotal - deltaIdle : 0UL;
            var deltaProc = procTicks >= prevProcessCPUTicks ? procTicks - prevProcessCPUTicks : 0UL;

            var procPct = (float)Math.Clamp(deltaProc * 100.0 / deltaTotal, 0.0, 100.0);
            var totalPct = (float)Math.Clamp(deltaBusy * 100.0 / deltaTotal, 0.0, 100.0);

            var hasBusiest = false;
            ulong maxThreadDelta = 0UL;
            foreach (var (tid, currentTime) in currThreadTimes)
            {
                if (prevThreadTimes.TryGetValue(tid, out var previousTime) && currentTime >= previousTime)
                {
                    var delta = currentTime - previousTime;
                    if (!hasBusiest || delta > maxThreadDelta)
                    {
                        maxThreadDelta = delta;
                        hasBusiest     = true;
                    }
                }
            }

            var busiestPct = hasBusiest
                ? (float)Math.Clamp(maxThreadDelta * 100.0 / (wallSeconds * 10_000_000.0), 0.0, 100.0)
                : prev.BusiestThreadPercent;

            prevCPUQPC           = nowQPC;
            prevProcessCPUTicks  = procTicks;
            prevSystemIdleTicks  = idleTicks;
            prevSystemTotalTicks = totalTicks;
            (prevThreadTimes, currThreadTimes) = (currThreadTimes, prevThreadTimes);

            return (true, procPct, totalPct, hasBusiest || prev.HasBusiestThread, busiestPct);
        }

        private void QueryCurrentProcessThreads(Dictionary<uint, ulong> destination)
        {
            destination.Clear();
            uint retLen = 0U;
            for (var attempt = 0; attempt < 4; attempt++)
            {
                int status;
                fixed (byte* ptr = sysInfoBuffer)
                {
                    status = NtQuerySystemInformation(SYSTEM_PROCESS_INFORMATION_CLASS, ptr, (uint)sysInfoBuffer.Length, out retLen);
                }

                if (status >= 0)
                {
                    var validLen = Math.Min((int)retLen, sysInfoBuffer.Length);
                    ParseProcessThreadTimes(sysInfoBuffer.AsSpan(0, validLen), CurrentProcessID, destination);
                    return;
                }

                if (status == STATUS_INFO_LENGTH_MISMATCH)
                {
                    var nextSize = Math.Min(Math.Max((int)retLen, sysInfoBuffer.Length * 2), MAX_SYS_INFO_BUFFER_BYTES);
                    if (nextSize <= sysInfoBuffer.Length)
                    {
                        return;
                    }

                    sysInfoBuffer = new byte[nextSize];
                }
                else
                {
                    return;
                }
            }
        }

        private static (bool HasRam, ulong WorkingSet, ulong ManagedHeap) SampleRAM()
        {
            var counters = new ProcessMemoryCountersEx
            {
                Size = (uint)sizeof(ProcessMemoryCountersEx)
            };
            if (!K32GetProcessMemoryInfo(GetCurrentProcess(), &counters, counters.Size))
            {
                return (false, 0UL, 0UL);
            }

            var managed = GC.GetTotalMemory(false);
            return (true, counters.WorkingSetSize, managed > 0L ? (ulong)managed : 0UL);
        }

        private (bool HasVram, ulong LocalUse, ulong LocalBudget, ulong SharedUse, ulong SharedBudget) SampleVRAM()
        {
            EnsureDXGIAdapter3();
            if (dxgiAdapter3 == null)
            {
                return (false, 0UL, 0UL, 0UL, 0UL);
            }

            DXGI_QUERY_VIDEO_MEMORY_INFO localInfo = default;
            DXGI_QUERY_VIDEO_MEMORY_INFO sharedInfo = default;
            var hrLocal = dxgiAdapter3->QueryVideoMemoryInfo(0U, DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &localInfo);
            if (!Win32.SUCCEEDED(hrLocal))
            {
                return (false, 0UL, 0UL, 0UL, 0UL);
            }

            var hrShared = dxgiAdapter3->QueryVideoMemoryInfo(0U, DXGI_MEMORY_SEGMENT_GROUP.DXGI_MEMORY_SEGMENT_GROUP_NON_LOCAL, &sharedInfo);
            return (
                true,
                localInfo.CurrentUsage,
                localInfo.Budget,
                Win32.SUCCEEDED(hrShared) ? sharedInfo.CurrentUsage : 0UL,
                Win32.SUCCEEDED(hrShared) ? sharedInfo.Budget : 0UL);
        }

        private void EnsureDXGIAdapter3()
        {
            if (dxgiAdapter3 != null || dxgiTried)
            {
                return;
            }

            if (!adapterMetaCaptured)
            {
                return;
            }

            dxgiTried = true;
            IDXGIFactory1* factory = null;
            var iidFactory = IID.IID_IDXGIFactory1;
            if (!Win32.SUCCEEDED(DirectX.CreateDXGIFactory1(&iidFactory, (void**)&factory)) || factory == null)
            {
                return;
            }

            try
            {
                IDXGIAdapter1* fallback = null;
                IDXGIAdapter1* candidate = null;
                for (var idx = 0U; Win32.SUCCEEDED(factory->EnumAdapters1(idx, &candidate)); idx++)
                {
                    if (candidate == null)
                    {
                        continue;
                    }

                    DXGI_ADAPTER_DESC1 desc = default;
                    var gotDesc = Win32.SUCCEEDED(candidate->GetDesc1(&desc));
                    var matched = gotDesc &&
                        desc.AdapterLuid.LowPart == adapterLuidLow &&
                        desc.AdapterLuid.HighPart == adapterLuidHigh;
                    if (matched)
                    {
                        IDXGIAdapter3* adapter3 = null;
                        if (Win32.SUCCEEDED(candidate->QueryInterface(Win32.__uuidof<IDXGIAdapter3>(), (void**)&adapter3)) &&
                            adapter3 != null)
                        {
                            dxgiAdapter3 = adapter3;
                        }

                        candidate->Release();
                        candidate = null;
                        break;
                    }

                    if (fallback == null && gotDesc && (desc.Flags & (uint)DXGI_ADAPTER_FLAG.DXGI_ADAPTER_FLAG_SOFTWARE) == 0U)
                    {
                        fallback  = candidate;
                        candidate = null;
                    }
                    else
                    {
                        candidate->Release();
                        candidate = null;
                    }
                }

                if (dxgiAdapter3 == null && fallback != null)
                {
                    IDXGIAdapter3* adapter3 = null;
                    if (Win32.SUCCEEDED(fallback->QueryInterface(Win32.__uuidof<IDXGIAdapter3>(), (void**)&adapter3)) &&
                        adapter3 != null)
                    {
                        dxgiAdapter3 = adapter3;
                    }
                }

                if (fallback != null)
                {
                    fallback->Release();
                }
            }
            finally
            {
                factory->Release();
            }
        }

        private (bool HasUtil, float Util, bool HasTemp, int TempC) SampleGPU(in HardwareTelemetrySnapshot prev)
        {
            if (adapterVendorID == NVIDIA_VENDOR_ID && TrySampleNVML(out var nvUtil, out var hasTemp, out var tempC))
            {
                return (true, nvUtil, hasTemp, tempC);
            }

            if (TrySamplePDHGPU(out var pdhUtil))
            {
                return (true, pdhUtil, false, 0);
            }

            return (prev.HasGPUUtilization, prev.GPUUtilizationPercent, prev.HasGPUTemperature, prev.GPUTemperatureC);
        }

        private bool TrySampleNVML
        (
            out float utilPercent,
            out bool  hasTemp,
            out int   tempC
        )
        {
            utilPercent = 0f;
            hasTemp     = false;
            tempC       = 0;

            EnsureNVML();
            if (nvmlDevice == nint.Zero || nvmlGetUtilFn == null)
            {
                return false;
            }

            NvmlUtilization util = default;
            if (nvmlGetUtilFn(nvmlDevice, &util) != 0)
            {
                return false;
            }

            utilPercent = Math.Clamp(util.Gpu, 0U, 100U);
            if (nvmlGetTempFn != null)
            {
                uint rawTemp = 0U;
                if (nvmlGetTempFn(nvmlDevice, NVML_TEMPERATURE_GPU, &rawTemp) == 0 && rawTemp is > 0U and < 150U)
                {
                    hasTemp = true;
                    tempC   = (int)rawTemp;
                }
            }

            return true;
        }

        private void EnsureNVML()
        {
            if (nvmlTried)
            {
                return;
            }

            nvmlTried = true;
            if (!NativeLibrary.TryLoad("nvml.dll", out var module))
            {
                return;
            }

            if (!NativeLibrary.TryGetExport(module, "nvmlInit_v2", out var pInit) ||
                !NativeLibrary.TryGetExport(module, "nvmlShutdown", out var pShut) ||
                !NativeLibrary.TryGetExport(module, "nvmlDeviceGetCount_v2", out var pCount) ||
                !NativeLibrary.TryGetExport(module, "nvmlDeviceGetHandleByIndex_v2", out var pGetHandle) ||
                !NativeLibrary.TryGetExport(module, "nvmlDeviceGetName", out var pGetName) ||
                !NativeLibrary.TryGetExport(module, "nvmlDeviceGetUtilizationRates", out var pGetUtil))
            {
                NativeLibrary.Free(module);
                return;
            }

            var initFn = (delegate* unmanaged[Cdecl]<int>)pInit;
            var shutFn = (delegate* unmanaged[Cdecl]<int>)pShut;
            if (initFn() != 0)
            {
                NativeLibrary.Free(module);
                return;
            }

            var getCount = (delegate* unmanaged[Cdecl]<uint*, int>)pCount;
            var getHandle = (delegate* unmanaged[Cdecl]<uint, nint*, int>)pGetHandle;
            var getName = (delegate* unmanaged[Cdecl]<nint, byte*, uint, int>)pGetName;
            NativeLibrary.TryGetExport(module, "nvmlDeviceGetTemperature", out var pGetTemp);

            uint count = 0U;
            if (getCount(&count) != 0 || count == 0U)
            {
                shutFn();
                NativeLibrary.Free(module);
                return;
            }

            var selected = nint.Zero;
            var nameBuf = stackalloc byte[96];
            for (var i = 0U; i < count; i++)
            {
                var dev = nint.Zero;
                if (getHandle(i, &dev) != 0 || dev == nint.Zero)
                {
                    continue;
                }

                selected = selected == nint.Zero ? dev : selected;
                if (adapterGPUName.Length > 0 && getName(dev, nameBuf, 96U) == 0)
                {
                    var nvName = Marshal.PtrToStringAnsi((nint)nameBuf);
                    if (!string.IsNullOrEmpty(nvName) &&
                        (adapterGPUName.Contains(nvName, StringComparison.OrdinalIgnoreCase) ||
                         nvName.Contains(adapterGPUName, StringComparison.OrdinalIgnoreCase)))
                    {
                        selected = dev;
                        break;
                    }
                }
            }

            if (selected == nint.Zero)
            {
                shutFn();
                NativeLibrary.Free(module);
                return;
            }

            nvmlModule     = module;
            nvmlDevice     = selected;
            nvmlShutdownFn = shutFn;
            nvmlGetUtilFn  = (delegate* unmanaged[Cdecl]<nint, NvmlUtilization*, int>)pGetUtil;
            nvmlGetTempFn  = pGetTemp != nint.Zero
                ? (delegate* unmanaged[Cdecl]<nint, uint, uint*, int>)pGetTemp
                : null;
        }

        private bool TrySamplePDHGPU(out float utilPercent)
        {
            utilPercent = 0f;
            EnsurePDH();
            if (pdhQuery == nint.Zero || pdhCounter == nint.Zero)
            {
                return false;
            }

            if (PdhCollectQueryData(pdhQuery) != 0U)
            {
                return false;
            }

            if (!pdhPrimed)
            {
                pdhPrimed = true;
                return false;
            }

            uint bufSize = 0U;
            uint itemCount = 0U;
            var rc = PdhGetFormattedCounterArrayW(pdhCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, nint.Zero);
            if ((rc != 0U && rc != PDH_MORE_DATA) || bufSize == 0U || itemCount == 0U || bufSize > 4U * 1024U * 1024U)
            {
                return false;
            }

            var mem = Marshal.AllocHGlobal((int)bufSize);
            try
            {
                if (PdhGetFormattedCounterArrayW(pdhCounter, PDH_FMT_DOUBLE, ref bufSize, ref itemCount, mem) != 0U)
                {
                    return false;
                }

                var items = (PdhFmtCounterValueItemW*)mem;
                var total = 0.0;
                for (var i = 0U; i < itemCount; i++)
                {
                    var val = items[i].FmtValue;
                    if (val.CStatus == 0U && double.IsFinite(val.DoubleValue) && val.DoubleValue > 0.0)
                    {
                        total += val.DoubleValue;
                    }
                }

                utilPercent = (float)Math.Clamp(total, 0.0, 100.0);
                return true;
            }
            finally
            {
                Marshal.FreeHGlobal(mem);
            }
        }

        private void EnsurePDH()
        {
            if (pdhTried || !adapterMetaCaptured)
            {
                return;
            }

            pdhTried = true;
            if (PdhOpenQueryW(null, nint.Zero, out var query) != 0U || query == nint.Zero)
            {
                return;
            }

            var counterPath = $@"\GPU Engine(*luid_0x{(uint)adapterLuidHigh:X8}_0x{adapterLuidLow:X8}_*engtype_3D)\Utilization Percentage";
            if (PdhAddEnglishCounterW(query, counterPath, nint.Zero, out var counter) != 0U || counter == nint.Zero)
            {
                PdhCloseQuery(query);
                return;
            }

            pdhQuery   = query;
            pdhCounter = counter;
        }

        public void Dispose()
        {
            lock (nativeGate)
            {
                if (disposed)
                {
                    return;
                }

                disposed = true;

                if (dxgiAdapter3 != null)
                {
                    dxgiAdapter3->Release();
                    dxgiAdapter3 = null;
                }

                if (pdhQuery != nint.Zero)
                {
                    PdhCloseQuery(pdhQuery);
                    pdhQuery   = nint.Zero;
                    pdhCounter = nint.Zero;
                }

                if (nvmlShutdownFn != null)
                {
                    try
                    {
                        nvmlShutdownFn();
                    }
                    catch
                    {
                        // 卸载阶段忽略 NVML 关闭异常。
                    }

                    nvmlShutdownFn = null;
                }

                nvmlDevice    = nint.Zero;
                nvmlGetUtilFn = null;
                nvmlGetTempFn = null;

                if (nvmlModule != nint.Zero)
                {
                    NativeLibrary.Free(nvmlModule);
                    nvmlModule = nint.Zero;
                }
            }
        }

        private const uint NVIDIA_VENDOR_ID                 = 0x10DEU;
        private const uint SYSTEM_PROCESS_INFORMATION_CLASS = 5U;
        private const int  STATUS_INFO_LENGTH_MISMATCH      = unchecked((int)0xC0000004);
        private const int  MAX_SYS_INFO_BUFFER_BYTES        = 32 * 1024 * 1024;
        private const uint NVML_TEMPERATURE_GPU             = 0U;
        private const uint PDH_FMT_DOUBLE                   = 0x00000200U;
        private const uint PDH_MORE_DATA                    = 0x800007D2U;

        [StructLayout(LayoutKind.Sequential)]
        private struct NvmlUtilization
        {
            public uint Gpu;
            public uint Memory;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ProcessMemoryCountersEx
        {
            public uint  Size;
            public uint  PageFaultCount;
            public nuint PeakWorkingSetSize;
            public nuint WorkingSetSize;
            public nuint QuotaPeakPagedPoolUsage;
            public nuint QuotaPagedPoolUsage;
            public nuint QuotaPeakNonPagedPoolUsage;
            public nuint QuotaNonPagedPoolUsage;
            public nuint PagefileUsage;
            public nuint PeakPagefileUsage;
            public nuint PrivateUsage;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PdhFmtCounterValue
        {
            public uint   CStatus;
            public double DoubleValue;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PdhFmtCounterValueItemW
        {
            public nint               SzName;
            public PdhFmtCounterValue FmtValue;
        }

        [DllImport("kernel32.dll", ExactSpelling = true)]
        private static extern nint GetCurrentProcess();

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetProcessTimes
        (
            nint      hProcess,
            out ulong creationTime,
            out ulong exitTime,
            out ulong kernelTime,
            out ulong userTime
        );

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetSystemTimes
        (
            out ulong idleTime,
            out ulong kernelTime,
            out ulong userTime
        );

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool K32GetProcessMemoryInfo
        (
            nint                     process,
            ProcessMemoryCountersEx* counters,
            uint                     size
        );

        [DllImport("ntdll.dll", ExactSpelling = true)]
        private static extern int NtQuerySystemInformation
        (
            uint     systemInformationClass,
            void*    systemInformation,
            uint     systemInformationLength,
            out uint returnLength
        );

        [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint PdhOpenQueryW
        (
            string?  dataSource,
            nint     userData,
            out nint query
        );

        [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint PdhAddEnglishCounterW
        (
            nint     query,
            string   fullCounterPath,
            nint     userData,
            out nint counter
        );

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCollectQueryData(nint query);

        [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern uint PdhGetFormattedCounterArrayW
        (
            nint     counter,
            uint     format,
            ref uint bufferSize,
            ref uint itemCount,
            nint     itemBuffer
        );

        [DllImport("pdh.dll", ExactSpelling = true)]
        private static extern uint PdhCloseQuery(nint query);
    }

    #region 遥测常量

    internal const int    GRAPH_CAPACITY             = 240;
    internal const float  GRAPH_BUCKET_MS            = 50f;
    private const int     MINUTE_CAPACITY            = 16384;
    private const float   RATE_WINDOW_MS             = 1000f;
    private const double  MINUTE_WINDOW_MS           = 60_000d;
    internal const float  GRAPH_MIN_TOP_MS           = 16.67f;
    private const float   GRAPH_BASELINE_MULTIPLIER  = 2.4f;
    private const float   GRAPH_PEAK_HEADROOM        = 1.12f;
    private const float   GRAPH_PEAK_CAP_MULTIPLIER  = 3.0f;
    private const float   GRAPH_PEAK_CAP_FLOOR_MS    = 66.7f;
    private const float   GRAPH_SCALE_RISE_TAU_SEC   = 0.08f;
    private const float   GRAPH_SCALE_FALL_TAU_SEC   = 0.65f;
    private const int     MIN_PERCENTILE_SAMPLES     = 30;
    private const long    FRAME_STATS_REFRESH_MS     = 500L;
    private const long    HARDWARE_POLL_INTERVAL_MS  = 1000L;
    private const double  BYTES_PER_GIB              = 1024d * 1024d * 1024d;
    private const float   HITCH_MEDIAN_MULTIPLIER    = 1.5f;
    private const float   HITCH_MIN_EXCESS_MS        = 4.0f;
    private const float   BUSIEST_THREAD_WARN_PCT    = 90f;

    #endregion
}
