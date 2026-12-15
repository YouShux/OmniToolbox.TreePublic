using System.IO;
using System.Security.Cryptography;
using System.Text;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.LayoutEngine;
using FFXIVClientStructs.FFXIV.Client.System.File;
using Lumina.Data.Files;
using Lumina.Data.Parsing.Layer;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Models;
using OmniToolbox.IO;
using NativeFileMode = FFXIVClientStructs.FFXIV.Client.System.File.FileMode;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AetheryteModelReplacement
{
    private static readonly CompSig ReadUnpackedFileSig = new("48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 55 41 56 41 57 48 81 EC ?? ?? ?? ?? 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 48 63 42");
    private delegate byte ReadUnpackedFileDelegate(FileThread* thread, FileDescriptor* descriptor, int priority, byte isSync);
    private ReadUnpackedFileDelegate ReadUnpackedFile = null!;
    private Hook<FileThread.Delegates.DoFileJob>? DoFileJobHook;
    private FileThread.Delegates.DoFileJob DoFileJobOriginal = null!;
    private string tempestResourcePath = string.Empty;

    private void InitializeTempestResource(FeatureLifetime lifetime)
    {
        var source = DalamudServices.DataManager.GetFile<SgbFile>(TEMPEST_SHARED_GROUP_PATH)
                     ?? throw new FileNotFoundException($"无法读取黑风海以太之光场景资源：{TEMPEST_SHARED_GROUP_PATH}");
        var modelFile = DalamudServices.DataManager.GetFile<MdlFile>(TEMPEST_MODEL_PATH)
                        ?? throw new FileNotFoundException($"无法读取黑风海以太之光模型：{TEMPEST_MODEL_PATH}");
        var data = BuildTempestResource(source, modelFile.ModelBoundingBoxes.Min[1]);
        var fileName = $"sgbg_w_aet_999_omni_tempest_{Convert.ToHexString(SHA256.HashData(data), 0, 8).ToLowerInvariant()}.sgb";
        var directory = OmniStoragePaths.GetCacheDirectory(
            DalamudServices.PluginInterface.GetPluginConfigDirectory(),
            nameof(AetheryteModelReplacement));
        var filePath = Path.Combine(directory, fileName);
        if (filePath.Length >= 260 || Encoding.UTF8.GetByteCount(filePath) >= 256)
        {
            throw new PathTooLongException("以太之光组合资源的缓存路径过长，请缩短插件配置目录路径。");
        }

        Directory.CreateDirectory(directory);
        File.WriteAllBytes(filePath, data);
        PruneStaleTempestResources(directory, filePath);
        tempestResourcePath = filePath.Replace('\\', '/').ToLowerInvariant();
        ReadUnpackedFile = ReadUnpackedFileSig.GetDelegate<ReadUnpackedFileDelegate>();
        DoFileJobHook = DalamudServices.Hook.HookFromMemberFunction(
            typeof(FileThread.MemberFunctionPointers),
            "DoFileJob",
            (FileThread.Delegates.DoFileJob)DoFileJobDetour);
        DoFileJobOriginal = DoFileJobHook.Original;
        lifetime.OnStopping(DoFileJobHook.Disable);
        DoFileJobHook.Enable();
    }

    private static void PruneStaleTempestResources
    (
        string directory,
        string currentFilePath
    )
    {
        try
        {
            foreach (var candidate in Directory.EnumerateFiles(directory, "sgbg_w_aet_999_omni_tempest_*.sgb"))
            {
                if (string.Equals(candidate, currentFilePath, StringComparison.OrdinalIgnoreCase))
                    continue;
                try
                {
                    File.Delete(candidate);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private byte DoFileJobDetour(FileThread* thread, FileDescriptor* descriptor, int priority, bool isSync)
    {
        if (descriptor->ResourceHandle != null &&
            descriptor->ResourceHandle->FileName.AsSpan().EndsWith(".sgb"u8) &&
            descriptor->ResourceHandle->FileName.ToString().Equals(tempestResourcePath, StringComparison.OrdinalIgnoreCase))
        {
            var path = tempestResourcePath;
            var localDescriptor = stackalloc char[0x11 + path.Length + 1];
            new Span<char>(localDescriptor, 0x11 + path.Length + 1).Clear();
            path.AsSpan().CopyTo(new Span<char>(localDescriptor + 0x11, path.Length));
            // 仅将栈上辅助描述符对应的本地磁盘读取同步完成；资源请求仍保留原有同步/异步语义。
            descriptor->FileMode = NativeFileMode.LoadUnpackedResource;
            descriptor->FilePathString = path;
            descriptor->FileInterface = (FileInterface*)((byte*)localDescriptor + 1);
            return ReadUnpackedFile(thread, descriptor, priority, 1);
        }

        return DoFileJobOriginal(thread, descriptor, priority, isSync);
    }

    private static byte[] BuildTempestResource(SgbFile source, float modelMinimumY)
    {
        if (source.LayerGroups is not [{ Layers: [{ InstanceObjects: var instances }] }] ||
            instances.Length != 9 ||
            instances[0].Object is not LayerCommon.BGInstanceObject model ||
            model.AssetPath != TEMPEST_MODEL_PATH ||
            instances[0].InstanceId != 1 ||
            instances[1].Object is not LayerCommon.SharedGroupInstanceObject { OverriddenMembersCount: 0 } sharedGroup ||
            sharedGroup.AssetPath != TEMPEST_SHARED_GROUP_PATH.Replace("1a.sgb", "1c.sgb", StringComparison.Ordinal))
        {
            throw new InvalidDataException("黑风海以太之光资源结构已变化，无法生成组合模型。请更新插件适配当前游戏版本。");
        }

        using var stream = new MemoryStream();
        stream.Write(source.Data);
        using var reader = new BinaryReader(stream, Encoding.UTF8, true);
        using var writer = new BinaryWriter(stream, Encoding.UTF8, true);
        var groupOffset = 20 + ReadInt32(20);
        var layerTableOffset = groupOffset + ReadInt32(groupOffset + 8);
        var layerOffset = layerTableOffset + ReadInt32(layerTableOffset);
        var instanceTableOffset = layerOffset + ReadInt32(layerOffset + 8);
        var offsets = Enumerable.Range(0, instances.Length)
            .Select(index => instanceTableOffset + ReadInt32(instanceTableOffset + (index * 4)))
            .ToArray();
        var sharedGroupSize = sizeof(FileLayerGroupInstanceSharedGroup);
        if (offsets[2] - offsets[1] != sharedGroupSize || ReadInt32(offsets[1] + 76) != 92)
        {
            throw new InvalidDataException("黑风海以太之光的移动设置布局已变化，无法安全补入模型组件。");
        }

        // 黑风海主体跨越地面上下约 112 米；按 1:10 缩放，并把主体底部对齐地面。
        const float SCALE = 0.1f;
        var height = -(modelMinimumY + instances[0].Transform.Translation.Y) * SCALE;
        for (var index = 0; index < instances.Length; index++)
        {
            if (instances[index].AssetType is not (LayerEntryType.BG or LayerEntryType.SharedGroup or LayerEntryType.Sound))
            {
                continue;
            }

            var offset = offsets[index];
            for (var axis = 0; axis < 3; axis++)
            {
                stream.Position = offset + 12 + (axis * 4);
                var translation = reader.ReadSingle();
                stream.Position -= 4;
                writer.Write((translation * SCALE) + (axis == 1 ? height : 0));
                stream.Position = offset + 36 + (axis * 4);
                var originalScale = reader.ReadSingle();
                stream.Position -= 4;
                writer.Write(originalScale * SCALE);
            }
        }

        // aet1b 在原地图是独立实例，不在以太之光绑定的 aet1a 内。
        var normalizedData = stream.ToArray();
        stream.Position = (stream.Length + 3) & ~3L;
        var newTableOffset = checked((int)stream.Position);
        var instanceDataOffset = newTableOffset + ((instances.Length + 1) * 4);
        var addedOffset = (instanceDataOffset + normalizedData.Length + 3) & ~3;
        foreach (var offset in offsets)
        {
            writer.Write(instanceDataOffset + offset - newTableOffset);
        }

        writer.Write(addedOffset - newTableOffset);
        // 连同相对引用一起搬移实例数据，所有实例表偏移保持为正。
        writer.Write(normalizedData);
        stream.Position = addedOffset;
        writer.Write(source.Data.AsSpan(offsets[1], sharedGroupSize));
        stream.Position = addedOffset + 4;
        writer.Write(instances.Max(static instance => instance.InstanceId) + 1);
        var componentPath = Encoding.UTF8.GetBytes(
            TEMPEST_SHARED_GROUP_PATH.Replace("1a.sgb", "1b.sgb", StringComparison.Ordinal));
        stream.Position = addedOffset + 8;
        writer.Write(sharedGroupSize + componentPath.Length);

        stream.Position = addedOffset + 12;
        writer.Write(0f);
        writer.Write(height + (2.4596863f * SCALE));
        writer.Write(0f);
        stream.Position = addedOffset + 36;
        writer.Write(SCALE);
        writer.Write(SCALE);
        writer.Write(SCALE);
        writer.Write(sharedGroupSize);
        stream.Position = addedOffset + sharedGroupSize;
        writer.Write(componentPath);
        writer.Write((byte)0);
        var length = checked((int)stream.Length);
        stream.Position = layerOffset + 8;
        writer.Write(newTableOffset - layerOffset);
        writer.Write(instances.Length + 1);
        stream.Position = 4;
        writer.Write(length);
        return stream.ToArray();

        int ReadInt32(int offset)
        {
            stream.Position = offset;
            return reader.ReadInt32();
        }
    }

    #region 常量

    private const string TEMPEST_SHARED_GROUP_PATH = "bg/ex3/01_nvt_n4/shared/for_bg/sgbg_n4f6_a2_aet1a.sgb";
    private const string TEMPEST_MODEL_PATH = "bg/ex3/01_nvt_n4/fld/n4f6/bgparts/n4f6_a2_aet1a.mdl";

    #endregion
}
