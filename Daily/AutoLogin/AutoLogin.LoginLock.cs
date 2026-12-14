using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Client.Sound;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using InteropGenerator.Runtime;
using OmenTools;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Models;

namespace OmniToolbox.TreePublic;

public sealed unsafe partial class AutoLogin
{
    // 仅覆写 30000ms 立即数，保留指令中的字段偏移。
    private static readonly CompSig LoginFallbackSig = new("48 81 BE ?? ?? ?? ?? 30 75 00 00 76");

    // 取消登录排队提示 SelectOk 的模态遮罩标记。
    private static readonly CompSig QueueSelectOkNoFilterSig = new(
        "C6 44 24 48 01 4C 8B CE 44 88 64 24 40 4C 8B C3 44 88 64 24 38 48 8B D0 C7 44 24 30 0A 00 00 00 48 8B CF 66 44 89 64 24 28 48 C7 44 24 20 1E 00 00 00 E8 ?? ?? ?? ?? 4C 8B BC 24");

    private delegate byte LoginTimerDelegate
    (
        void* timer,
        int   intervalSecond,
        int   retryCount
    );
    private static readonly CompSig                   LoginTimer0Sig = new("40 57 41 57 48 83 EC ?? 48 8B 05 ?? ?? ?? ?? 45 8B F8");
    private                 Hook<LoginTimerDelegate>? LoginTimer0Hook;
    private static readonly CompSig                   LoginTimer1Sig = new("40 53 57 48 83 EC ?? 48 8B F9 41 8B D8");
    private                 Hook<LoginTimerDelegate>? LoginTimer1Hook;

    private Hook<AgentLobby.Delegates.Update>?              AgentLobbyUpdateHook;
    private Hook<AgentLobby.Delegates.OpenLoginWaitDialog>? OpenLoginWaitDialogHook;
    private Hook<SoundManager.Delegates.PlaySystemSound>?   PlaySystemSoundHook;

    private long suppressLoginWaitSoundUntil;

    private void StartLoginLockBypass(FeatureLifetime activation)
    {
        Volatile.Write(ref suppressLoginWaitSoundUntil, 0);

        TryEnablePatch(activation, LoginFallbackSig, [0xE8, 0x03, 0x00, 0x00], 7, nameof(LoginFallbackSig));
        TryEnablePatch(activation, QueueSelectOkNoFilterSig, [0x00], 4, nameof(QueueSelectOkNoFilterSig));

        var agentLobby = AgentLobby.Instance();
        if (agentLobby != null)
        {
            AgentLobbyUpdateHook = EnableHook(
                activation,
                agentLobby->VirtualTable->HookVFuncFromName(
                    nameof(AgentLobby.Update),
                    (AgentLobby.Delegates.Update)AgentLobbyUpdateDetour));
        }
        else
        {
            DalamudServices.PluginLog.Warning("[AutoLogin] 跳过登录锁 Hook: AgentLobby 不可用");
        }

        if (AgentLobby.MemberFunctionPointers.OpenLoginWaitDialog != null &&
            SoundManager.MemberFunctionPointers.PlaySystemSound != null)
        {
            OpenLoginWaitDialogHook = EnableHook(
                activation,
                DalamudServices.Hook.HookFromMemberFunction(
                    typeof(AgentLobby.MemberFunctionPointers),
                    nameof(AgentLobby.OpenLoginWaitDialog),
                    (AgentLobby.Delegates.OpenLoginWaitDialog)OpenLoginWaitDialogDetour));

            PlaySystemSoundHook = EnableHook(
                activation,
                DalamudServices.Hook.HookFromMemberFunction(
                    typeof(SoundManager.MemberFunctionPointers),
                    nameof(SoundManager.PlaySystemSound),
                    (SoundManager.Delegates.PlaySystemSound)PlaySystemSoundDetour));
        }
        else
        {
            DalamudServices.PluginLog.Warning("[AutoLogin] 跳过登录排队音效节流 Hook: 原生函数入口不可用");
        }

        LoginTimer0Hook = TryEnableHook<LoginTimerDelegate>(activation, LoginTimer0Sig, LoginTimer0Detour, nameof(LoginTimer0Sig));
        LoginTimer1Hook = TryEnableHook<LoginTimerDelegate>(activation, LoginTimer1Sig, LoginTimer1Detour, nameof(LoginTimer1Sig));
    }

    private void StopLoginLockBypass()
    {
        Volatile.Write(ref suppressLoginWaitSoundUntil, 0);
        AgentLobbyUpdateHook    = null;
        OpenLoginWaitDialogHook = null;
        PlaySystemSoundHook     = null;
        LoginTimer0Hook         = null;
        LoginTimer1Hook         = null;
    }

    private void AgentLobbyUpdateDetour
    (
        AgentLobby* agent,
        uint        frameCount
    )
    {
        agent->TemporaryLocked = false;
        AgentLobbyUpdateHook!.Original(agent, frameCount);
        agent->TemporaryLocked = false;
    }

    private void OpenLoginWaitDialogDetour
    (
        AgentLobby* agent,
        int         position
    )
    {
        Volatile.Write(ref suppressLoginWaitSoundUntil, Environment.TickCount64 + LOGIN_WAIT_SOUND_SUPPRESS_MS);
        OpenLoginWaitDialogHook!.Original(agent, position);
    }

    private SoundData* PlaySystemSoundDetour
    (
        SoundManager*       soundManager,
        CStringPointer      path,
        float               volume,
        uint                soundNumber,
        uint                fadeInDuration,
        bool                autoRelease,
        SoundVolumeCategory volumeCategory
    )
    {
        var suppressUntil = Volatile.Read(ref suppressLoginWaitSoundUntil);
        return suppressUntil != 0 && Environment.TickCount64 <= suppressUntil
            ? null
            : PlaySystemSoundHook!.Original(soundManager, path, volume, soundNumber, fadeInDuration, autoRelease, volumeCategory);
    }

    private byte LoginTimer0Detour
    (
        void* timer,
        int   intervalSecond,
        int   retryCount
    ) => LoginTimer0Hook!.Original(timer, 1, retryCount);

    private byte LoginTimer1Detour
    (
        void* timer,
        int   intervalSecond,
        int   retryCount
    ) => LoginTimer1Hook!.Original(timer, 1, retryCount);

    private static void TryEnablePatch
    (
        FeatureLifetime     activation,
        CompSig             signature,
        ReadOnlySpan<byte?> bytes,
        nint                offset,
        string              name
    )
    {
        var patch = signature.GetMemoryPatch(bytes, offset);
        if (!patch.IsValid)
        {
            patch.Dispose();
            DalamudServices.PluginLog.Warning("[AutoLogin] 跳过未命中的登录锁内存补丁: {Name}", name);
            return;
        }

        activation.Add(patch);
        activation.OnStopping(patch.Disable);
        patch.Enable();
    }

    private static Hook<T>? TryEnableHook<T>
    (
        FeatureLifetime activation,
        CompSig         signature,
        T               detour,
        string          name
    ) where T : Delegate
    {
        if (signature.ScanText() == 0)
        {
            DalamudServices.PluginLog.Warning("[AutoLogin] 跳过未命中的登录锁 Hook: {Name}", name);
            return null;
        }

        return EnableHook(activation, signature.GetHook(detour));
    }

    private static Hook<T> EnableHook<T>
    (
        FeatureLifetime activation,
        Hook<T>         hook
    ) where T : Delegate
    {
        activation.Add(hook);
        activation.OnStopping(hook.Disable);
        hook.Enable();
        return hook;
    }

    #region 常量

    private const long LOGIN_WAIT_SOUND_SUPPRESS_MS = 1_500;

    #endregion
}
