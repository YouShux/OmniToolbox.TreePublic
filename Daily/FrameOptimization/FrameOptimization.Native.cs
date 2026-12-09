using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace OmniToolbox.TreePublic;

public sealed partial class FrameOptimization
{
    internal readonly record struct GPUDetectionResult
    (
        string GPUName,
        bool   IsNvidiaRTX,
        string DLSSFileVersion
    );

    internal static unsafe GPUDetectionResult DetectHardware()
    {
        var gpuName = string.Empty;
        var isNvidiaRTX = false;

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
                        if (adapter != null)
                        {
                            if (adapter->GetDesc1(&desc) >= 0)
                            {
                                var name = new string((char*)&desc.Description).Trim();
                                if (desc.VendorId == 0x10DE)
                                {
                                    if (name.Contains("RTX", StringComparison.OrdinalIgnoreCase))
                                    {
                                        gpuName     = name;
                                        isNvidiaRTX = true;
                                    }
                                    else if (gpuName.Length == 0)
                                    {
                                        gpuName = name;
                                    }
                                }
                                else if (gpuName.Length == 0 && (desc.Flags & (uint)DXGI_ADAPTER_FLAG.DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
                                {
                                    gpuName = name;
                                }
                            }

                            adapter->Release();
                            adapter = null;
                            if (isNvidiaRTX)
                            {
                                break;
                            }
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
        return new(gpuName, isNvidiaRTX, dlssVersion);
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

        private const uint ID_INITIALIZE        = 0x0150E828U;
        private const uint ID_SET_SLEEP_MODE    = 0xAC1CA9E0U;
        private const uint ID_GET_SLEEP_STATUS  = 0xAEF96CA1U;
        private const uint ID_SLEEP             = 0x852CD1D2U;
        private const uint ID_SET_LATENCY_MARK  = 0xD9984C05U;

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
            nint                           d3d11Device,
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
            *(int*)buffer        = (1 << 16) | SLEEP_MODE_SIZE;
            buffer[4]            = lowLatency ? (byte)1 : (byte)0;
            buffer[5]            = boost ? (byte)1 : (byte)0;
            ((uint*)buffer)[2]   = minimumIntervalUS;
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
            *(int*)buffer      = (1 << 16) | MARKER_SIZE;
            ((ulong*)buffer)[1] = frameID;
            ((int*)buffer)[4]  = markerType;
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

        private const uint ID_INITIALIZE                  = 0x0150E828U;
        private const uint ID_GET_DISPLAY_ID_BY_NAME      = 0xAE457190U;
        private const uint ID_GET_VRR_INFO                = 0xDF8FDA57U;
        private const uint ID_DRS_CREATE_SESSION          = 0x0694D52EU;
        private const uint ID_DRS_DESTROY_SESSION         = 0xDAD9CFF8U;
        private const uint ID_DRS_LOAD_SETTINGS           = 0x375DBD6BU;
        private const uint ID_DRS_FIND_APP_BY_NAME        = 0xEEE566B2U;
        private const uint ID_DRS_GET_SETTING             = 0x73BF8338U;
        private const uint ID_DRS_GET_GLOBAL_PROFILE      = 0x617BFF9FU;

        private const uint VRR_APP_OVERRIDE    = 0x10A879CFU;
        private const uint VRR_MODE            = 0x1194F158U;
        private const uint VRR_REQUEST_STATE   = 0x1094F1F7U;
        private const uint PREFERRED_PSTATE_ID = 0x1057EB71U;

        private const int SETTING_SIZE     = 12320;
        private const int APPLICATION_SIZE = 20492;

        private static readonly object                    Gate       = new();
        private static readonly Dictionary<string, uint>  DisplayIDs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly DRSSetting                NotSet     = new(-160, 0U, -1);
        private static bool                               tried;
        private static delegate* unmanaged<uint, nint>    query;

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

            nint session = nint.Zero;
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
                nint globalProfile = nint.Zero;
                if (getGlobal(session, &globalProfile) == 0 && globalProfile != nint.Zero)
                {
                    globalMode            = ReadSetting(session, globalProfile, VRR_MODE, buffer, getSetting);
                    globalRequested       = ReadSetting(session, globalProfile, VRR_REQUEST_STATE, buffer, getSetting);
                    globalPreferredPState = ReadSetting(session, globalProfile, PREFERRED_PSTATE_ID, buffer, getSetting);
                }

                var appBuffer = buffer + SETTING_SIZE;
                *(int*)appBuffer = (4 << 16) | APPLICATION_SIZE;
                nint appProfile = nint.Zero;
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
            nint                                               session,
            nint                                               profile,
            uint                                               settingID,
            byte*                                              buffer,
            delegate* unmanaged<nint, nint, uint, byte*, int>  getSetting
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
