using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Graphics.Kernel;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using Win32 = TerraFX.Interop.Windows.Windows;

namespace OmniToolbox.TreePublic;

public sealed partial class LightingAdjustment
{
    internal enum PassState
    {
        Waiting,
        Active,
        ShaderChanged,
        Missing,
        Failed
    }

    internal enum ReplacerHookState
    {
        Ready,
        Retrying,
        Failed
    }

    private readonly record struct ShaderResourceDesc(ushort Slot, ushort Size);

    private sealed class ShaderCodeInfo
    {
        private const int RESOURCE_STRIDE = 16;

        public uint Crc32 { get; private init; }
        public int BytecodeSize { get; private init; }
        public ShaderResourceDesc[] ConstantBuffers { get; private init; } = [];
        public int SamplersAndTextures { get; private init; }

        public static ShaderCodeInfo Parse(ReadOnlySpan<byte> data)
        {
            if (data.Length < 0x2C || !data[..4].SequenceEqual("ShCd"u8) || !data.Slice(8, 4).SequenceEqual("DX11"u8))
                throw new FormatException("Not a DirectX 11 .shcd file.");

            var blobsOffset = BinaryPrimitives.ReadInt32LittleEndian(data[0x10..]);
            var blobOffset = blobsOffset + BinaryPrimitives.ReadInt32LittleEndian(data[0x18..]);
            var blobSize = BinaryPrimitives.ReadInt32LittleEndian(data[0x1C..]);
            var cbCount = BinaryPrimitives.ReadUInt16LittleEndian(data[0x20..]);
            var samplerCount = BinaryPrimitives.ReadUInt16LittleEndian(data[0x22..]);
            var uavCount = BinaryPrimitives.ReadUInt16LittleEndian(data[0x24..]);
            var textureCount = BinaryPrimitives.ReadUInt16LittleEndian(data[0x26..]);

            if (uavCount != 0)
                throw new FormatException("Shaders with UAVs are not supported.");

            if (blobOffset < 0 || blobSize < 32 || blobOffset + blobSize > data.Length)
                throw new FormatException("Shader bytecode out of bounds.");

            var bytecode = data.Slice(blobOffset, blobSize);
            if (!bytecode[..4].SequenceEqual("DXBC"u8) || BinaryPrimitives.ReadInt32LittleEndian(bytecode[24..]) != blobSize)
                throw new FormatException("Invalid DXBC bytecode.");

            var offset = 0x2C;
            var buffers = new ShaderResourceDesc[cbCount];
            for (var i = 0; i < cbCount; i++, offset += RESOURCE_STRIDE)
            {
                if (offset + RESOURCE_STRIDE > data.Length)
                    throw new FormatException("Shader constant buffer table out of bounds.");

                var slot = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 12)..]);
                var size = BinaryPrimitives.ReadUInt16LittleEndian(data[(offset + 14)..]);
                buffers[i] = new ShaderResourceDesc(slot, size);
            }

            return new ShaderCodeInfo
            {
                Crc32               = ComputeCrc32(bytecode),
                BytecodeSize        = blobSize,
                ConstantBuffers     = buffers,
                SamplersAndTextures = samplerCount + textureCount
            };
        }

        private static readonly uint[] CrcTable = BuildCrcTable();

        private static uint ComputeCrc32(ReadOnlySpan<byte> data)
        {
            var crc = 0xFFFFFFFFu;
            foreach (var b in data)
                crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
            return ~crc;
        }

        private static uint[] BuildCrcTable()
        {
            var table = new uint[256];
            for (var i = 0u; i < 256; i++)
            {
                var c = i;
                for (var k = 0; k < 8; k++)
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                table[i] = c;
            }

            return table;
        }
    }

    private sealed unsafe class ShaderPassSlot : IDisposable
    {
        private const long ACTIVE_TIMEOUT_MS = 2000;

        private readonly string name;
        private readonly string hlslSource;
        private readonly Dictionary<nint, bool> verdicts = [];

        private ShaderCodeInfo? info;
        private byte[]? bytecode;
        private ID3D11PixelShader* pixelShader;
        private long lastReplacedTick;
        private bool shaderChanged;
        private bool missing;
        private bool failed;

        public ShaderPassSlot(string name, byte[]? shcdBytes, uint expectedCrc, string hlslSource)
        {
            this.name = name;
            this.hlslSource = hlslSource;

            if (shcdBytes == null)
            {
                missing = true;
                DalamudServices.PluginLog.Warning("[LightingAdjustment] Game shader file missing: {Name}", name);
                return;
            }

            try
            {
                var parsed = ShaderCodeInfo.Parse(shcdBytes);
                if (parsed.Crc32 != expectedCrc)
                {
                    shaderChanged = true;
                    DalamudServices.PluginLog.Warning(
                        "[LightingAdjustment] {Name} CRC mismatch (0x{Actual:X8}, expected 0x{Expected:X8}); pass disabled.",
                        name,
                        parsed.Crc32,
                        expectedCrc);
                    return;
                }

                info = parsed;
            }
            catch (Exception ex)
            {
                failed = true;
                DalamudServices.PluginLog.Error(ex, "[LightingAdjustment] Failed to parse {Name}", name);
            }
        }

        public bool IsUsable => info != null && !shaderChanged && !missing && !failed;

        public PassState State
        {
            get
            {
                if (missing)
                    return PassState.Missing;
                if (shaderChanged)
                    return PassState.ShaderChanged;
                if (failed)
                    return PassState.Failed;

                var last = Volatile.Read(ref lastReplacedTick);
                return last != 0 && Environment.TickCount64 - last < ACTIVE_TIMEOUT_MS
                    ? PassState.Active
                    : PassState.Waiting;
            }
        }

        public void PrepareBytecode()
        {
            if (!IsUsable || bytecode != null)
                return;

            try
            {
                bytecode = LightingShaderReplacer.CompilePixelShader(hlslSource, name);
            }
            catch (Exception ex)
            {
                failed = true;
                DalamudServices.PluginLog.Error(ex, "[LightingAdjustment] Failed to compile replacement shader for {Name}", name);
            }
        }

        public bool Matches(PixelShader* shader)
        {
            if (!IsUsable || shader == null || shader->DxbcBlobSize != info!.BytecodeSize)
                return false;

            lock (verdicts)
            {
                if (!verdicts.TryGetValue((nint)shader, out var matched))
                {
                    matched = Identify(shader);
                    verdicts[(nint)shader] = matched;
                }

                return matched;
            }
        }

        private bool Identify(PixelShader* shader)
        {
            var expected = info!;
            var matches = shader->ConstantBufferCount == expected.ConstantBuffers.Length &&
                          shader->SamplerCount == expected.SamplersAndTextures;

            for (var i = 0; i < shader->ConstantBufferCount && matches; i++)
            {
                var entry = shader->ConstantBuffers[i];
                matches &= Array.Exists(
                    expected.ConstantBuffers,
                    cb => cb.Slot == entry.Slot && cb.Size == entry.Size);
            }

            return matches;
        }

        public ID3D11PixelShader* EnsurePixelShader(ID3D11Device* device)
        {
            if (pixelShader != null)
                return pixelShader;

            if (bytecode == null || failed)
                return null;

            try
            {
                ID3D11PixelShader* created = null;
                HRESULT hr;
                fixed (byte* ptr = bytecode)
                {
                    hr = device->CreatePixelShader(ptr, (nuint)bytecode.Length, null, &created);
                }

                if (Win32.FAILED(hr) || created == null)
                {
                    failed = true;
                    DalamudServices.PluginLog.Error(
                        "[LightingAdjustment] CreatePixelShader({Name}) failed: 0x{Hr:X8}",
                        name,
                        hr.Value);
                    return null;
                }

                pixelShader = created;
                return created;
            }
            catch (Exception ex)
            {
                failed = true;
                DalamudServices.PluginLog.Error(ex, "[LightingAdjustment] Exception creating pixel shader for {Name}", name);
                return null;
            }
        }

        public void MarkReplaced()
        {
            Interlocked.Exchange(ref lastReplacedTick, Environment.TickCount64);
        }

        public void Dispose()
        {
            LightingShaderReplacer.ReleaseCom(ref pixelShader);
        }
    }

    private sealed unsafe class LightingShaderReplacer : IDisposable
    {
        private const uint PARAMS_SLOT = 13;
        private const long FIRST_HOOK_RETRY_MS = 2000;
        private const long MAX_HOOK_RETRY_MS = 30000;

        private delegate void SetPixelShaderDelegate(ImmediateContext* context, PixelShader* shader, void** constantBuffers);

        private readonly ShaderPassSlot toneMapPass;
        private readonly ShaderPassSlot brightPassUpdate;
        private readonly ShaderPassSlot brightPassLegacy;
        private readonly object creationLock = new();

        private Hook<SetPixelShaderDelegate>? setPixelShaderHook;
        private nint hookAddress;
        private int hookFailures;
        private long nextHookTryTick;
        private volatile bool failed;
        private volatile bool disposed;

        private ShaderParams currentParams;
        private ShaderParams[]? pendingParams;

        private ID3D11Buffer* paramsBuffer;
        private bool resourcesTried;

        private ImmediateContext* boundContext;
        private ID3D11Buffer* savedBuffer;
        private int detoursRunning;

        public LightingShaderReplacer
        (
            byte[]?      toneMapBytes,
            byte[]?      brightPassUpdateBytes,
            byte[]?      brightPassLegacyBytes,
            ShaderParams initialParams
        )
        {
            SetParams(initialParams);

            toneMapPass = new ShaderPassSlot("ToneMapping", toneMapBytes, Shaders.TONE_MAPPING_CRC, Shaders.TONE_MAPPING_HLSL);
            brightPassUpdate = new ShaderPassSlot("BrightPassFilterUpdate", brightPassUpdateBytes, Shaders.BRIGHT_PASS_UPDATE_CRC, Shaders.BRIGHT_PASS_UPDATE_HLSL);
            brightPassLegacy = new ShaderPassSlot("BrightPassFilter", brightPassLegacyBytes, Shaders.BRIGHT_PASS_LEGACY_CRC, Shaders.BRIGHT_PASS_LEGACY_HLSL);

            toneMapPass.PrepareBytecode();
            brightPassUpdate.PrepareBytecode();
            brightPassLegacy.PrepareBytecode();

            if (!toneMapPass.IsUsable && !brightPassUpdate.IsUsable && !brightPassLegacy.IsUsable)
            {
                failed = true;
                return;
            }

            try
            {
                hookAddress = (nint)ImmediateContext.MemberFunctionPointers.SetPixelShader;
                if (hookAddress == 0)
                {
                    failed = true;
                    DalamudServices.PluginLog.Error("[LightingAdjustment] ImmediateContext.SetPixelShader address not resolved.");
                    return;
                }

                TryHook();
            }
            catch (Exception ex)
            {
                failed = true;
                DalamudServices.PluginLog.Error(ex, "[LightingAdjustment] Failed to initialize shader hook.");
            }
        }

        public bool Bypass { get; set; }

        public ReplacerHookState HookState
        {
            get
            {
                if (failed)
                    return ReplacerHookState.Failed;
                return setPixelShaderHook != null ? ReplacerHookState.Ready : ReplacerHookState.Retrying;
            }
        }

        public PassState ToneMapState => toneMapPass.State;

        public PassState GlareState
        {
            get
            {
                if (brightPassUpdate.State == PassState.Active || brightPassLegacy.State == PassState.Active)
                    return PassState.Active;
                if (brightPassUpdate.State == PassState.Waiting || brightPassLegacy.State == PassState.Waiting)
                    return PassState.Waiting;
                if (brightPassUpdate.State == PassState.ShaderChanged || brightPassLegacy.State == PassState.ShaderChanged)
                    return PassState.ShaderChanged;
                if (brightPassUpdate.State == PassState.Missing && brightPassLegacy.State == PassState.Missing)
                    return PassState.Missing;
                return PassState.Failed;
            }
        }

        public void SetParams(ShaderParams parameters)
        {
            currentParams = parameters;
            Interlocked.Exchange(ref pendingParams, [parameters]);
        }

        public void RetryHook()
        {
            if (disposed || failed || setPixelShaderHook != null || hookAddress == 0)
                return;

            if (Environment.TickCount64 >= nextHookTryTick)
                TryHook();
        }

        private void TryHook()
        {
            try
            {
                var hook = DalamudServices.Hook.HookFromAddress<SetPixelShaderDelegate>(hookAddress, SetPixelShaderDetour);
                setPixelShaderHook = hook;
                hook.Enable();
            }
            catch (Exception ex)
            {
                setPixelShaderHook?.Dispose();
                setPixelShaderHook = null;
                hookFailures++;
                var delay = Math.Min(FIRST_HOOK_RETRY_MS << Math.Min(hookFailures - 1, 4), MAX_HOOK_RETRY_MS);
                nextHookTryTick = Environment.TickCount64 + delay;
                DalamudServices.PluginLog.Warning(
                    ex,
                    "[LightingAdjustment] Could not hook SetPixelShader (attempt {Attempt}); retrying in {DelaySec} s.",
                    hookFailures,
                    delay / 1000);
            }
        }

        private void SetPixelShaderDetour(ImmediateContext* context, PixelShader* shader, void** constantBuffers)
        {
            Interlocked.Increment(ref detoursRunning);
            try
            {
                if (boundContext == context)
                {
                    try
                    {
                        RestoreSlot(context);
                    }
                    catch (Exception ex)
                    {
                        boundContext = null;
                        Fail(ex, "Restoring constant buffer slot failed");
                    }
                }

                var hook = setPixelShaderHook;
                if (hook == null)
                    return;

                hook.Original(context, shader, constantBuffers);

                if (disposed || Bypass || failed || context == null || shader == null)
                    return;

                ShaderPassSlot? matched = null;
                if (toneMapPass.Matches(shader))
                    matched = toneMapPass;
                else if (brightPassUpdate.Matches(shader))
                    matched = brightPassUpdate;
                else if (brightPassLegacy.Matches(shader))
                    matched = brightPassLegacy;

                if (matched == null)
                    return;

                try
                {
                    ApplyReplacement(context, matched);
                }
                catch (Exception ex)
                {
                    Fail(ex, "Applying replacement pixel shader failed");
                }
            }
            finally
            {
                Interlocked.Decrement(ref detoursRunning);
            }
        }

        private void ApplyReplacement(ImmediateContext* context, ShaderPassSlot pass)
        {
            var d3d = (ID3D11DeviceContext*)context->D3D11DeviceContext_2;
            if (d3d == null)
                return;

            ID3D11Device* device = null;
            d3d->GetDevice(&device);
            if (device == null)
                return;

            try
            {
                if (paramsBuffer == null)
                {
                    lock (creationLock)
                    {
                        if (!resourcesTried)
                        {
                            resourcesTried = true;
                            CreateParamsBuffer(device);
                        }
                    }

                    if (paramsBuffer == null)
                        return;
                }

                var replacement = pass.EnsurePixelShader(device);
                if (replacement == null)
                    return;

                UploadParams(d3d);
                d3d->PSSetShader(replacement, null, 0);

                ID3D11Buffer* previous = null;
                d3d->PSGetConstantBuffers(PARAMS_SLOT, 1, &previous);
                savedBuffer = previous;
                var buffer = paramsBuffer;
                d3d->PSSetConstantBuffers(PARAMS_SLOT, 1, &buffer);
                boundContext = context;
                pass.MarkReplaced();
            }
            finally
            {
                device->Release();
            }
        }

        private void CreateParamsBuffer(ID3D11Device* device)
        {
            var initial = currentParams;
            var desc = new D3D11_BUFFER_DESC
            {
                ByteWidth      = ShaderParams.BYTE_SIZE,
                Usage          = D3D11_USAGE.D3D11_USAGE_DYNAMIC,
                BindFlags      = (uint)D3D11_BIND_FLAG.D3D11_BIND_CONSTANT_BUFFER,
                CPUAccessFlags = (uint)D3D11_CPU_ACCESS_FLAG.D3D11_CPU_ACCESS_WRITE
            };
            var initData = new D3D11_SUBRESOURCE_DATA { pSysMem = &initial };
            ID3D11Buffer* created = null;
            var hr = device->CreateBuffer(&desc, &initData, &created);
            if (Win32.FAILED(hr) || created == null)
                throw new InvalidOperationException($"CreateBuffer(LightingParams) failed: 0x{hr.Value:X8}");

            paramsBuffer = created;
        }

        private void UploadParams(ID3D11DeviceContext* d3d)
        {
            var pending = Interlocked.Exchange(ref pendingParams, null);
            if (pending == null)
                return;

            D3D11_MAPPED_SUBRESOURCE mapped;
            if (Win32.FAILED(d3d->Map((ID3D11Resource*)paramsBuffer, 0, D3D11_MAP.D3D11_MAP_WRITE_DISCARD, 0, &mapped)))
            {
                Interlocked.CompareExchange(ref pendingParams, pending, null);
                return;
            }

            *(ShaderParams*)mapped.pData = pending[0];
            d3d->Unmap((ID3D11Resource*)paramsBuffer, 0);
        }

        private void RestoreSlot(ImmediateContext* context)
        {
            var d3d = (ID3D11DeviceContext*)context->D3D11DeviceContext_2;
            if (d3d != null)
            {
                var previous = savedBuffer;
                d3d->PSSetConstantBuffers(PARAMS_SLOT, 1, &previous);
            }

            ReleaseCom(ref savedBuffer);
            boundContext = null;
        }

        private void Fail(Exception ex, string contextMessage)
        {
            failed = true;
            DalamudServices.PluginLog.Error(ex, "[LightingAdjustment] {Context}; leaving game shaders untouched.", contextMessage);
        }

        public void Dispose()
        {
            disposed = true;
            var hook = setPixelShaderHook;
            hook?.Disable();
            hook?.Dispose();

            // 等待渲染线程上的在途回调退出后再置空钩子引用并释放 COM 资源。
            var stopwatch = Stopwatch.StartNew();
            while (Volatile.Read(ref detoursRunning) > 0 && stopwatch.ElapsedMilliseconds < 500)
                Thread.Sleep(1);

            setPixelShaderHook = null;
            ReleaseCom(ref savedBuffer);
            ReleaseCom(ref paramsBuffer);
            toneMapPass.Dispose();
            brightPassUpdate.Dispose();
            brightPassLegacy.Dispose();
        }

        internal static byte[] CompilePixelShader(string source, string debugName)
        {
            var sourceBytes = Encoding.UTF8.GetBytes(source);
            var entryBytes = "main\0"u8.ToArray();
            var targetBytes = "ps_5_0\0"u8.ToArray();
            var nameBytes = Encoding.ASCII.GetBytes($"{debugName}\0");

            ID3DBlob* code = null;
            ID3DBlob* errors = null;
            try
            {
                HRESULT hr;
                fixed (byte* src = sourceBytes)
                fixed (byte* entry = entryBytes)
                fixed (byte* target = targetBytes)
                fixed (byte* name = nameBytes)
                {
                    hr = DirectX.D3DCompile(
                        src,
                        (nuint)sourceBytes.Length,
                        (sbyte*)name,
                        null,
                        null,
                        (sbyte*)entry,
                        (sbyte*)target,
                        1U << 15,
                        0U,
                        &code,
                        &errors);
                }

                if (Win32.FAILED(hr) || code == null)
                {
                    var message = errors != null
                        ? Encoding.ASCII.GetString((byte*)errors->GetBufferPointer(), (int)errors->GetBufferSize()).TrimEnd('\0')
                        : $"0x{hr.Value:X8}";
                    throw new InvalidOperationException($"D3DCompile({debugName}) failed: {message}");
                }

                var result = new byte[(int)code->GetBufferSize()];
                new ReadOnlySpan<byte>(code->GetBufferPointer(), result.Length).CopyTo(result);
                return result;
            }
            finally
            {
                ReleaseCom(ref code);
                ReleaseCom(ref errors);
            }
        }

        internal static void ReleaseCom<T>(ref T* item) where T : unmanaged
        {
            if (item != null)
            {
                ((IUnknown*)item)->Release();
                item = null;
            }
        }
    }
}
