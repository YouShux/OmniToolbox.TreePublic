using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using Microsoft.Win32;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    public enum GPUVendor : uint
    {
        Unknown = 0U,
        Nvidia  = 0x10DEU,
        Amd     = 0x1002U,
        Intel   = 0x8086U
    }

    internal readonly record struct GPUDetectionResult
    (
        string    GPUName,
        GPUVendor Vendor,
        bool      IsNvidiaRTX,
        bool      IsIntelArc,
        bool      IsAntiLag2Supported,
        string    DLSSFileVersion
    )
    {
        public UpscaleBackend RecommendedBackend =>
            IsNvidiaRTX ? UpscaleBackend.NvidiaDLSS
            : IsIntelArc ? UpscaleBackend.IntelXeSS
            : UpscaleBackend.AmdFSR;

        public bool SupportsBackend(UpscaleBackend backend) => backend switch
        {
            UpscaleBackend.NvidiaDLSS => IsNvidiaRTX,
            UpscaleBackend.IntelXeSS  => Vendor == GPUVendor.Intel,
            _                         => true
        };
    }

    internal static bool IsIntelArcName
    (
        GPUVendor vendor,
        string    gpuName
    ) => vendor == GPUVendor.Intel && gpuName.Contains("Arc", StringComparison.OrdinalIgnoreCase);

    internal static GPUVendor ClassifyVendor(uint vendorID) => vendorID switch
    {
        0x10DEU => GPUVendor.Nvidia,
        0x1002U => GPUVendor.Amd,
        0x8086U => GPUVendor.Intel,
        _       => GPUVendor.Unknown
    };

    internal static unsafe GPUDetectionResult DetectHardware()
    {
        var gpuName = string.Empty;
        var vendor = GPUVendor.Unknown;
        var isNvidiaRTX = false;
        nuint bestVRAM = 0;

        try
        {
            IDXGIFactory1* factory = null;
            var iidFactory = IID.IID_IDXGIFactory1;
            if (DirectX.CreateDXGIFactory1(&iidFactory, (void**)&factory) >= 0 && factory != null)
            {
                try
                {
                    IDXGIAdapter1* adapter = null;
                    DXGI_ADAPTER_DESC1 desc = default;
                    for (var index = 0U; factory->EnumAdapters1(index, &adapter) >= 0; index++)
                    {
                        if (adapter == null)
                        {
                            continue;
                        }

                        try
                        {
                            if (adapter->GetDesc1(&desc) >= 0 &&
                                (desc.Flags & (uint)DXGI_ADAPTER_FLAG.DXGI_ADAPTER_FLAG_SOFTWARE) == 0U)
                            {
                                var name = new string((char*)&desc.Description).Trim();
                                var curVendor = ClassifyVendor(desc.VendorId);
                                var curRTX = curVendor == GPUVendor.Nvidia &&
                                    name.Contains("RTX", StringComparison.OrdinalIgnoreCase);

                                if (curRTX && !isNvidiaRTX ||
                                    curRTX == isNvidiaRTX && (gpuName.Length == 0 || desc.DedicatedVideoMemory > bestVRAM))
                                {
                                    gpuName     = name;
                                    vendor      = curVendor;
                                    isNvidiaRTX = curRTX;
                                    bestVRAM    = desc.DedicatedVideoMemory;
                                }
                            }
                        }
                        finally
                        {
                            adapter->Release();
                            adapter = null;
                        }
                    }
                }
                finally
                {
                    factory->Release();
                }
            }
        }
        catch
        {
            // 硬件枚举失败时保持默认未知状态，不阻塞模块启动。
        }

        var dlssVersion = ReadInstalledDLSSVersion();
        var isIntelArc = IsIntelArcName(vendor, gpuName);
        return new(gpuName, vendor, isNvidiaRTX, isIntelArc, AmdAntiLag2Session.IsDriverEntryPresent(), dlssVersion);
    }

    internal static unsafe GPUDetectionResult RefineHardwareFromLiveDevice(GPUDetectionResult baseline)
    {
        var device = Device.Instance();
        if (device == null || device->D3D11Forwarder == null)
        {
            return baseline;
        }

        var activeVendor = ClassifyVendor(device->VendorId);
        var activeName = baseline.GPUName;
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
                                var name = new string((char*)&desc.Description).Trim();
                                if (name.Length > 0)
                                {
                                    activeName = name;
                                }

                                if (desc.VendorId != 0U)
                                {
                                    activeVendor = ClassifyVendor(desc.VendorId);
                                }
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
            // 忽略活动 DXGI 适配器名称查询异常，保留基线检测信息。
        }

        var isRTX = activeVendor == GPUVendor.Nvidia &&
            (device->IsDlssSupported || activeName.Contains("RTX", StringComparison.OrdinalIgnoreCase));
        var isIntelArc = IsIntelArcName(activeVendor, activeName);
        var antiLagSupported = activeVendor == GPUVendor.Amd && AmdAntiLag2Session.IsDriverEntryPresent();
        return new(activeName, activeVendor, isRTX, isIntelArc, antiLagSupported, baseline.DLSSFileVersion);
    }

    internal static string ReadInstalledDLSSVersion()
    {
        try
        {
            var exePath = Process.GetCurrentProcess().MainModule?.FileName;
            var gameDir = exePath is not null ? Path.GetDirectoryName(exePath) : null;
            if (string.IsNullOrEmpty(gameDir))
            {
                return string.Empty;
            }

            var dllPath = Path.Combine(gameDir, "nvngx_dlss.dll");
            if (!File.Exists(dllPath))
            {
                return string.Empty;
            }

            var info = FileVersionInfo.GetVersionInfo(dllPath);
            return $"{info.FileMajorPart}.{info.FileMinorPart}.{info.FileBuildPart}";
        }
        catch
        {
            return string.Empty;
        }
    }

    internal sealed unsafe class AmdAntiLag2Session : IDisposable
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct APIDataV1
        {
            public uint  Size;
            public uint  Version;
            public uint  Mode;
            public uint  Reserved;
            public byte* ControlStr;
            public uint  ControlStrLength;
            public uint  MaxFPS;
        }

        private const string DRIVER_DLL        = "amdxx64.dll";
        private const string CREATE_EXPORT     = "AmdDxExtCreate11";
        private const ulong  REQUEST_MAGIC     = 0xBF380EBC5AB4D0A6UL;
        private const uint   MODE_ENABLED      = 1U;
        private const uint   MODE_DISABLED     = 2U;
        private const int    VTBL_SLOT_RELEASE = 1;
        private const int    VTBL_SLOT_UPDATE  = 3;

        private static readonly byte[] ControlBytes = "delag_next_osd_supported_in_dxxp = 1\0"u8.ToArray();

        private nint apiInterface;
        private bool appliedEnabled;
        private uint appliedMaxFPS;

        private AmdAntiLag2Session(nint apiInterface) =>
            this.apiInterface = apiInterface;

        public static bool IsDriverEntryPresent()
        {
            var mod = GetLoadedModuleHandleW(DRIVER_DLL);
            return mod != nint.Zero && NativeLibrary.TryGetExport(mod, CREATE_EXPORT, out _);
        }

        public static AmdAntiLag2Session? TryCreate(out string error)
        {
            error = string.Empty;
            var mod = GetLoadedModuleHandleW(DRIVER_DLL);
            if (mod == nint.Zero)
            {
                error = "amdxx64.dll not loaded";
                return null;
            }

            if (!NativeLibrary.TryGetExport(mod, CREATE_EXPORT, out var export) || export == nint.Zero)
            {
                error = "AmdDxExtCreate11 missing";
                return null;
            }

            var createExt = (delegate* unmanaged[Cdecl]<nint, nint*, int>)export;
            var api = unchecked((nint)REQUEST_MAGIC);
            var hr = createExt(nint.Zero, &api);
            if (hr != 0 || api == nint.Zero || api == unchecked((nint)REQUEST_MAGIC))
            {
                error = $"AmdDxExtCreate11 returned 0x{hr:X8}";
                return null;
            }

            var initData = new APIDataV1
            {
                Size    = (uint)sizeof(APIDataV1),
                Version = 1U,
                Mode    = MODE_DISABLED
            };

            var initHr = InvokeUpdate(api, &initData);
            if (initHr != 0)
            {
                InvokeRelease(api);
                error = $"UpdateAntiLagStateDx11 init returned 0x{initHr:X8}";
                return null;
            }

            return new(api);
        }

        public bool Update
        (
            bool enabled,
            uint maxFPS
        )
        {
            var api = apiInterface;
            if (api == nint.Zero)
            {
                return false;
            }

            if (appliedEnabled != enabled || appliedMaxFPS != maxFPS)
            {
                fixed (byte* ctrlPtr = ControlBytes)
                {
                    var stateData = new APIDataV1
                    {
                        Size             = (uint)sizeof(APIDataV1),
                        Version          = 1U,
                        Mode             = enabled ? MODE_ENABLED : MODE_DISABLED,
                        ControlStr       = ctrlPtr,
                        ControlStrLength = (uint)(ControlBytes.Length - 1),
                        MaxFPS           = maxFPS
                    };
                    var stateHr = InvokeUpdate(api, &stateData);
                    if (stateHr < 0)
                    {
                        return false;
                    }
                }

                appliedEnabled = enabled;
                appliedMaxFPS  = maxFPS;
            }

            if (!enabled && maxFPS == 0U)
            {
                return true;
            }

            var delayHr = InvokeUpdate(api, null);
            return delayHr is 0 or 1;
        }

        public void ResetToDisabled()
        {
            var api = apiInterface;
            if (api == nint.Zero || (!appliedEnabled && appliedMaxFPS == 0U))
            {
                return;
            }

            var resetData = new APIDataV1
            {
                Size    = (uint)sizeof(APIDataV1),
                Version = 1U,
                Mode    = MODE_DISABLED
            };
            _              = InvokeUpdate(api, &resetData);
            appliedEnabled = false;
            appliedMaxFPS  = 0U;
        }

        public void Dispose()
        {
            var api = Interlocked.Exchange(ref apiInterface, nint.Zero);
            if (api == nint.Zero)
            {
                return;
            }

            try
            {
                var resetData = new APIDataV1
                {
                    Size    = (uint)sizeof(APIDataV1),
                    Version = 1U,
                    Mode    = MODE_DISABLED
                };
                _ = InvokeUpdate(api, &resetData);
                InvokeRelease(api);
            }
            catch
            {
                // 停用阶段忽略驱动扩展释放异常。
            }
        }

        // IAmdDxExtInterface 含虚析构函数，MSVC x64 虚表槽位：[0]=AddRef, [1]=Release, [2]=~IAmdDxExtInterface, [3]=UpdateAntiLagStateDx11。
        private static int InvokeUpdate
        (
            nint       api,
            APIDataV1* data
        )
        {
            var vtable = *(nint**)api;
            var fn = (delegate* unmanaged<nint, APIDataV1*, int>)vtable[VTBL_SLOT_UPDATE];
            return fn(api, data);
        }

        private static void InvokeRelease(nint api)
        {
            var vtable = *(nint**)api;
            var fn = (delegate* unmanaged<nint, uint>)vtable[VTBL_SLOT_RELEASE];
            _ = fn(api);
        }

        [DllImport("kernel32.dll", EntryPoint = "GetModuleHandleW", ExactSpelling = true, CharSet = CharSet.Unicode)]
        private static extern nint GetLoadedModuleHandleW(string moduleName);
    }

    internal static unsafe class AmdDriverInspector
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate nint ADLMainMemoryAllocDelegate(int size);

        private const string ADL_DLL                          = "atiadlxx.dll";
        private const int    ADL_ADAPTER_INFO_SIZE            = 1572;
        private const int    ADL_ADAPTER_INDEX_OFFSET         = 4;
        private const int    ADL_ADAPTER_DISPLAY_NAME_OFFSET  = 536;
        private const int    ADL_DISPLAY_INFO_SIZE            = 552;
        private const int    ADL_DISPLAY_INFO_VALUE_OFFSET    = 548;
        private const int    ADL_DISPLAY_CONNECTED_AND_MAPPED = 0x3;
        private const int    ADL_FREESYNC_USECASE_GAMING      = 0x4;
        private const uint   DXGI_FEATURE_ALLOW_TEARING       = 0U;

        private static readonly Guid                       IIDDXGIFactory5 = new("7632e1f5-ee65-4dca-87fd-84cd75f8838d");
        private static readonly ADLMainMemoryAllocDelegate AllocCallback   = static size => Marshal.AllocHGlobal(Math.Max(1, size));
        private static readonly nint                       AllocFuncPtr    = Marshal.GetFunctionPointerForDelegate(AllocCallback);
        private static readonly object                     Gate            = new();

        private static bool triedADL;
        private static delegate* unmanaged<nint, int, nint*, int>              createControl;
        private static delegate* unmanaged<nint, int>                          destroyControl;
        private static delegate* unmanaged<nint, int*, int>                    getNumAdapters;
        private static delegate* unmanaged<nint, byte*, int, int>              getAdapterInfo;
        private static delegate* unmanaged<nint, int, int*, byte**, int, int>  getDisplayInfo;
        private static delegate* unmanaged<nint, int, int, int*, int*, int*, int*, int> getFreeSyncState;

        private static bool EnsureADL()
        {
            lock (Gate)
            {
                if (triedADL)
                {
                    return createControl != null;
                }

                triedADL = true;
                if (!NativeLibrary.TryLoad(ADL_DLL, out var handle))
                {
                    return false;
                }

                if (!NativeLibrary.TryGetExport(handle, "ADL2_Main_Control_Create", out var pCreate) ||
                    !NativeLibrary.TryGetExport(handle, "ADL2_Main_Control_Destroy", out var pDestroy) ||
                    !NativeLibrary.TryGetExport(handle, "ADL2_Adapter_NumberOfAdapters_Get", out var pNum) ||
                    !NativeLibrary.TryGetExport(handle, "ADL2_Adapter_AdapterInfo_Get", out var pInfo) ||
                    !NativeLibrary.TryGetExport(handle, "ADL2_Display_DisplayInfo_Get", out var pDisp) ||
                    !NativeLibrary.TryGetExport(handle, "ADL2_Display_FreeSyncState_Get", out var pFs))
                {
                    return false;
                }

                createControl    = (delegate* unmanaged<nint, int, nint*, int>)pCreate;
                destroyControl   = (delegate* unmanaged<nint, int>)pDestroy;
                getNumAdapters   = (delegate* unmanaged<nint, int*, int>)pNum;
                getAdapterInfo   = (delegate* unmanaged<nint, byte*, int, int>)pInfo;
                getDisplayInfo   = (delegate* unmanaged<nint, int, int*, byte**, int, int>)pDisp;
                getFreeSyncState = (delegate* unmanaged<nint, int, int, int*, int*, int*, int*, int>)pFs;
                return true;
            }
        }

        public static bool? GetFreeSyncOrWindowsVRR
        (
            string gdiName,
            bool   queryAmdDriver = true
        )
        {
            if (queryAmdDriver && !string.IsNullOrEmpty(gdiName) && TryQueryADLFreeSync(gdiName, out var adlActive))
            {
                return adlActive;
            }

            return TryQueryWindowsOSVRR();
        }

        private static bool TryQueryADLFreeSync
        (
            string   gdiName,
            out bool active
        )
        {
            active = false;
            if (!EnsureADL())
            {
                return false;
            }

            lock (Gate)
            {
                var context = nint.Zero;
                if (createControl(AllocFuncPtr, 1, &context) != 0 || context == nint.Zero)
                {
                    return false;
                }

                byte* adaptersBuf = null;
                try
                {
                    var count = 0;
                    if (getNumAdapters(context, &count) != 0 || count <= 0 || count > 250)
                    {
                        return false;
                    }

                    var totalBytes = count * ADL_ADAPTER_INFO_SIZE;
                    adaptersBuf = (byte*)NativeMemory.AllocZeroed((nuint)totalBytes);
                    for (var i = 0; i < count; i++)
                    {
                        *(int*)(adaptersBuf + i * ADL_ADAPTER_INFO_SIZE) = ADL_ADAPTER_INFO_SIZE;
                    }

                    if (getAdapterInfo(context, adaptersBuf, totalBytes) != 0)
                    {
                        return false;
                    }

                    for (var i = 0; i < count; i++)
                    {
                        var entry = adaptersBuf + i * ADL_ADAPTER_INFO_SIZE;
                        var dispName = Marshal.PtrToStringAnsi((nint)(entry + ADL_ADAPTER_DISPLAY_NAME_OFFSET)) ?? string.Empty;
                        if (!string.Equals(dispName, gdiName, StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        var adapterIdx = *(int*)(entry + ADL_ADAPTER_INDEX_OFFSET);
                        var numDisplays = 0;
                        byte* displayList = null;
                        if (getDisplayInfo(context, adapterIdx, &numDisplays, &displayList, 0) != 0 || displayList == null)
                        {
                            continue;
                        }

                        try
                        {
                            for (var d = 0; d < numDisplays; d++)
                            {
                                var dispEntry = displayList + d * ADL_DISPLAY_INFO_SIZE;
                                var infoVal = *(int*)(dispEntry + ADL_DISPLAY_INFO_VALUE_OFFSET);
                                if ((infoVal & ADL_DISPLAY_CONNECTED_AND_MAPPED) != ADL_DISPLAY_CONNECTED_AND_MAPPED)
                                {
                                    continue;
                                }

                                var logicalDisplayIndex = *(int*)dispEntry;
                                int current = 0, def = 0, minUHz = 0, maxUHz = 0;
                                if (getFreeSyncState(context, adapterIdx, logicalDisplayIndex, &current, &def, &minUHz, &maxUHz) == 0)
                                {
                                    active = (current & ADL_FREESYNC_USECASE_GAMING) != 0;
                                    return true;
                                }
                            }
                        }
                        finally
                        {
                            Marshal.FreeHGlobal((nint)displayList);
                        }
                    }

                    return false;
                }
                catch
                {
                    return false;
                }
                finally
                {
                    if (adaptersBuf != null)
                    {
                        NativeMemory.Free(adaptersBuf);
                    }

                    _ = destroyControl(context);
                }
            }
        }

        private static bool? TryQueryWindowsOSVRR()
        {
            try
            {
                IDXGIFactory1* factory1 = null;
                var iid1 = IID.IID_IDXGIFactory1;
                if (DirectX.CreateDXGIFactory1(&iid1, (void**)&factory1) < 0 || factory1 == null)
                {
                    return null;
                }

                var tearingSupported = false;
                try
                {
                    var iid5 = IIDDXGIFactory5;
                    void* factory5 = null;
                    if (factory1->QueryInterface(&iid5, &factory5) >= 0 && factory5 != null)
                    {
                        try
                        {
                            var allowTearing = 0;
                            var checkFn = (delegate* unmanaged[Stdcall]<void*, uint, void*, uint, int>)(*(void***)factory5)[29];
                            if (checkFn(factory5, DXGI_FEATURE_ALLOW_TEARING, &allowTearing, sizeof(int)) >= 0)
                            {
                                tearingSupported = allowTearing != 0;
                            }
                        }
                        finally
                        {
                            ((IUnknown*)factory5)->Release();
                        }
                    }
                }
                finally
                {
                    factory1->Release();
                }

                if (!tearingSupported)
                {
                    return false;
                }

                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
                if (key?.GetValue("DirectXUserGlobalSettings") is string settings)
                {
                    if (settings.Contains("VRROptimizeEnable=1", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    if (settings.Contains("VRROptimizeEnable=0", StringComparison.OrdinalIgnoreCase))
                    {
                        return false;
                    }
                }

                return null;
            }
            catch
            {
                return null;
            }
        }
    }

    internal sealed unsafe class NvReflexSession : IDisposable
    {
        public readonly record struct SleepStatus
        (
            int  Result,
            uint SleepIntervalUS,
            byte FGMultiplier
        );

        public const int MARKER_SIMULATION_START    = 0;
        public const int MARKER_SIMULATION_END      = 1;
        public const int MARKER_RENDER_SUBMIT_START = 2;
        public const int MARKER_RENDER_SUBMIT_END   = 3;
        public const int MARKER_PRESENT_START       = 4;
        public const int MARKER_PRESENT_END         = 5;

        private const uint ID_INITIALIZE       = 0x0150E828U;
        private const uint ID_SET_SLEEP_MODE   = 0xAC1CA9E0U;
        private const uint ID_GET_SLEEP_STATUS = 0xAEF96CA1U;
        private const uint ID_SLEEP            = 0x852CD1D2U;
        private const uint ID_SET_LATENCY_MARK = 0xD9984C05U;

        private const int SLEEP_MODE_SIZE   = 44;
        private const int SLEEP_STATUS_SIZE = 136;
        private const int MARKER_SIZE       = 88;

        private readonly delegate* unmanaged<nint, byte*, int> setSleepMode;
        private readonly delegate* unmanaged<nint, byte*, int> getSleepStatus;
        private readonly delegate* unmanaged<nint, int>        sleep;
        private readonly delegate* unmanaged<nint, byte*, int> setMarker;
        private nint                                           device;

        private NvReflexSession
        (
            nint                            d3d11Device,
            delegate* unmanaged<uint, nint> queryInterface
        )
        {
            device         = d3d11Device;
            setSleepMode   = (delegate* unmanaged<nint, byte*, int>)queryInterface(ID_SET_SLEEP_MODE);
            getSleepStatus = (delegate* unmanaged<nint, byte*, int>)queryInterface(ID_GET_SLEEP_STATUS);
            sleep          = (delegate* unmanaged<nint, int>)queryInterface(ID_SLEEP);
            setMarker      = (delegate* unmanaged<nint, byte*, int>)queryInterface(ID_SET_LATENCY_MARK);
        }

        public static NvReflexSession? TryCreate
        (
            nint       d3d11Device,
            out string error
        )
        {
            error = string.Empty;
            if (d3d11Device == nint.Zero)
            {
                error = "no D3D11 device";
                return null;
            }

            if (!NativeLibrary.TryLoad("nvapi64.dll", out var handle))
            {
                error = "nvapi64.dll unavailable";
                return null;
            }

            if (!NativeLibrary.TryGetExport(handle, "nvapi_QueryInterface", out var export))
            {
                error = "nvapi_QueryInterface missing";
                return null;
            }

            var qi = (delegate* unmanaged<uint, nint>)export;
            var init = (delegate* unmanaged<int>)qi(ID_INITIALIZE);
            if (init == null)
            {
                error = "NvAPI_Initialize missing";
                return null;
            }

            var initStatus = init();
            if (initStatus != 0)
            {
                error = $"NvAPI_Initialize returned {initStatus}";
                return null;
            }

            ReadOnlySpan<uint> required = [ID_SET_SLEEP_MODE, ID_GET_SLEEP_STATUS, ID_SLEEP, ID_SET_LATENCY_MARK];
            foreach (var id in required)
            {
                if (qi(id) == nint.Zero)
                {
                    error = $"NVAPI 0x{id:X8} missing";
                    return null;
                }
            }

            return new(d3d11Device, qi);
        }

        public int SetSleepMode
        (
            bool lowLatency,
            bool boost,
            uint minimumIntervalUS
        )
        {
            var dev = device;
            if (dev == nint.Zero)
            {
                return -1;
            }

            var buffer = stackalloc byte[SLEEP_MODE_SIZE];
            new Span<byte>(buffer, SLEEP_MODE_SIZE).Clear();
            *(int*)buffer      = (1 << 16) | SLEEP_MODE_SIZE;
            buffer[4]          = lowLatency ? (byte)1 : (byte)0;
            buffer[5]          = boost ? (byte)1 : (byte)0;
            ((uint*)buffer)[2] = minimumIntervalUS;
            return setSleepMode(dev, buffer);
        }

        public int Sleep()
        {
            var dev = device;
            return dev != nint.Zero ? sleep(dev) : -1;
        }

        public void Marker
        (
            ulong frameID,
            int   markerType
        )
        {
            var dev = device;
            if (dev == nint.Zero)
            {
                return;
            }

            var buffer = stackalloc byte[MARKER_SIZE];
            new Span<byte>(buffer, MARKER_SIZE).Clear();
            *(int*)buffer       = (1 << 16) | MARKER_SIZE;
            ((ulong*)buffer)[1] = frameID;
            ((int*)buffer)[4]   = markerType;
            setMarker(dev, buffer);
        }

        public SleepStatus GetSleepStatus()
        {
            var dev = device;
            if (dev == nint.Zero)
            {
                return new(-1, 0U, 0);
            }

            var buffer = stackalloc byte[SLEEP_STATUS_SIZE];
            new Span<byte>(buffer, SLEEP_STATUS_SIZE).Clear();
            *(int*)buffer = (1 << 16) | SLEEP_STATUS_SIZE;
            var status = getSleepStatus(dev, buffer);
            return new(
                Result: status,
                SleepIntervalUS: ((uint*)buffer)[2],
                FGMultiplier: buffer[14]);
        }

        public void Dispose()
        {
            var dev = Interlocked.Exchange(ref device, nint.Zero);
            if (dev == nint.Zero)
            {
                return;
            }

            try
            {
                var buffer = stackalloc byte[SLEEP_MODE_SIZE];
                new Span<byte>(buffer, SLEEP_MODE_SIZE).Clear();
                *(int*)buffer = (1 << 16) | SLEEP_MODE_SIZE;
                setSleepMode(dev, buffer);
            }
            catch
            {
                // 卸载阶段忽略驱动状态复位异常。
            }

            Marshal.Release(dev);
        }
    }

    internal static unsafe class NvDriverInspector
    {
        public readonly record struct VRRInfo
        (
            int  Status,
            bool Active
        );

        public readonly record struct DRSSetting
        (
            int  Status,
            uint Value,
            int  Location
        )
        {
            public bool Found => Status == 0;
            public bool InProfile => Found && Location == 0;
        }

        public sealed record DriverProfile
        (
            int        Status,
            DRSSetting AppOverride,
            DRSSetting AppMode,
            DRSSetting AppRequested,
            DRSSetting GlobalMode,
            DRSSetting GlobalRequested,
            DRSSetting AppPreferredPState,
            DRSSetting GlobalPreferredPState
        );

        public const uint PREFERRED_PSTATE_PREFER_MAX = 0x00000001U;

        private const uint ID_INITIALIZE             = 0x0150E828U;
        private const uint ID_GET_DISPLAY_ID_BY_NAME = 0xAE457190U;
        private const uint ID_GET_VRR_INFO           = 0xDF8FDA57U;
        private const uint ID_DRS_CREATE_SESSION     = 0x0694D52EU;
        private const uint ID_DRS_DESTROY_SESSION    = 0xDAD9CFF8U;
        private const uint ID_DRS_LOAD_SETTINGS      = 0x375DBD6BU;
        private const uint ID_DRS_FIND_APP_BY_NAME   = 0xEEE566B2U;
        private const uint ID_DRS_GET_SETTING        = 0x73BF8338U;
        private const uint ID_DRS_GET_GLOBAL_PROFILE = 0x617BFF9FU;

        private const uint VRR_APP_OVERRIDE    = 0x10A879CFU;
        private const uint VRR_MODE            = 0x1194F158U;
        private const uint VRR_REQUEST_STATE   = 0x1094F1F7U;
        private const uint PREFERRED_PSTATE_ID = 0x1057EB71U;

        private const int SETTING_SIZE     = 12320;
        private const int APPLICATION_SIZE = 20492;

        private static readonly object                   Gate       = new();
        private static readonly Dictionary<string, uint> DisplayIDs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly DRSSetting               NotSet     = new(-160, 0U, -1);
        private static bool                              tried;
        private static delegate* unmanaged<uint, nint>   query;

        private static bool Ready()
        {
            lock (Gate)
            {
                if (tried)
                {
                    return query != null;
                }

                tried = true;
                if (!NativeLibrary.TryLoad("nvapi64.dll", out var handle) ||
                    !NativeLibrary.TryGetExport(handle, "nvapi_QueryInterface", out var export))
                {
                    return false;
                }

                var qi = (delegate* unmanaged<uint, nint>)export;
                var init = (delegate* unmanaged<int>)qi(ID_INITIALIZE);
                if (init == null || init() != 0)
                {
                    return false;
                }

                query = qi;
                return true;
            }
        }

        public static VRRInfo? GetVRR(string gdiName)
        {
            if (string.IsNullOrEmpty(gdiName) || !Ready())
            {
                return null;
            }

            var getVrr = (delegate* unmanaged<uint, byte*, int>)query(ID_GET_VRR_INFO);
            if (getVrr == null)
            {
                return null;
            }

            uint displayID;
            lock (Gate)
            {
                if (!DisplayIDs.TryGetValue(gdiName, out displayID))
                {
                    var getDisplay = (delegate* unmanaged<byte*, uint*, int>)query(ID_GET_DISPLAY_ID_BY_NAME);
                    if (getDisplay == null)
                    {
                        return null;
                    }

                    int lookupStatus;
                    fixed (byte* nameBytes = Encoding.ASCII.GetBytes(gdiName + "\0"))
                    {
                        lookupStatus = getDisplay(nameBytes, &displayID);
                    }

                    if (lookupStatus != 0)
                    {
                        return new(lookupStatus, false);
                    }

                    DisplayIDs[gdiName] = displayID;
                }
            }

            var buffer = stackalloc byte[24];
            new Span<byte>(buffer, 24).Clear();
            *(int*)buffer = (1 << 16) | 24;
            var status = getVrr(displayID, buffer);
            if (status != 0)
            {
                lock (Gate)
                {
                    DisplayIDs.Remove(gdiName);
                }

                return new(status, false);
            }

            var flags = ((uint*)buffer)[1];
            return new(0, (flags & 1U) != 0);
        }

        public static DriverProfile? ReadProfile(string exeName)
        {
            if (string.IsNullOrEmpty(exeName) || !Ready())
            {
                return null;
            }

            var createSession = (delegate* unmanaged<nint*, int>)query(ID_DRS_CREATE_SESSION);
            var destroySession = (delegate* unmanaged<nint, int>)query(ID_DRS_DESTROY_SESSION);
            var loadSettings = (delegate* unmanaged<nint, int>)query(ID_DRS_LOAD_SETTINGS);
            var findApp = (delegate* unmanaged<nint, char*, nint*, byte*, int>)query(ID_DRS_FIND_APP_BY_NAME);
            var getSetting = (delegate* unmanaged<nint, nint, uint, byte*, int>)query(ID_DRS_GET_SETTING);
            var getGlobal = (delegate* unmanaged<nint, nint*, int>)query(ID_DRS_GET_GLOBAL_PROFILE);
            if (createSession == null || destroySession == null || loadSettings == null ||
                findApp == null || getSetting == null || getGlobal == null)
            {
                return null;
            }

            var session = nint.Zero;
            var status = createSession(&session);
            if (status != 0 || session == nint.Zero)
            {
                return new(status, NotSet, NotSet, NotSet, NotSet, NotSet, NotSet, NotSet);
            }

            var buffer = (byte*)NativeMemory.AllocZeroed(SETTING_SIZE + APPLICATION_SIZE);
            try
            {
                status = loadSettings(session);
                if (status != 0)
                {
                    return new(status, NotSet, NotSet, NotSet, NotSet, NotSet, NotSet, NotSet);
                }

                var globalMode = NotSet;
                var globalRequested = NotSet;
                var globalPreferredPState = NotSet;
                var globalProfile = nint.Zero;
                if (getGlobal(session, &globalProfile) == 0 && globalProfile != nint.Zero)
                {
                    globalMode            = ReadSetting(session, globalProfile, VRR_MODE, buffer, getSetting);
                    globalRequested       = ReadSetting(session, globalProfile, VRR_REQUEST_STATE, buffer, getSetting);
                    globalPreferredPState = ReadSetting(session, globalProfile, PREFERRED_PSTATE_ID, buffer, getSetting);
                }

                var appBuffer = buffer + SETTING_SIZE;
                *(int*)appBuffer = (4 << 16) | APPLICATION_SIZE;
                var appProfile = nint.Zero;
                fixed (char* exePtr = exeName + "\0")
                {
                    status = findApp(session, exePtr, &appProfile, appBuffer);
                }

                if (status != 0 || appProfile == nint.Zero)
                {
                    return new(status, NotSet, NotSet, NotSet, globalMode, globalRequested, NotSet, globalPreferredPState);
                }

                return new(
                    Status: 0,
                    AppOverride: ReadSetting(session, appProfile, VRR_APP_OVERRIDE, buffer, getSetting),
                    AppMode: ReadSetting(session, appProfile, VRR_MODE, buffer, getSetting),
                    AppRequested: ReadSetting(session, appProfile, VRR_REQUEST_STATE, buffer, getSetting),
                    GlobalMode: globalMode,
                    GlobalRequested: globalRequested,
                    AppPreferredPState: ReadSetting(session, appProfile, PREFERRED_PSTATE_ID, buffer, getSetting),
                    GlobalPreferredPState: globalPreferredPState);
            }
            finally
            {
                NativeMemory.Free(buffer);
                destroySession(session);
            }
        }

        private static DRSSetting ReadSetting
        (
            nint                                              session,
            nint                                              profile,
            uint                                              settingID,
            byte*                                             buffer,
            delegate* unmanaged<nint, nint, uint, byte*, int> getSetting
        )
        {
            new Span<byte>(buffer, SETTING_SIZE).Clear();
            *(int*)buffer = (1 << 16) | SETTING_SIZE;
            var status = getSetting(session, profile, settingID, buffer);
            return status == 0
                ? new(0, ((uint*)buffer)[2055], ((int*)buffer)[1027])
                : new(status, 0U, -1);
        }
    }
}
