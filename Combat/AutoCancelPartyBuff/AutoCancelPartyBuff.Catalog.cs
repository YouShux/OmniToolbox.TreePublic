namespace OmniToolbox.TreePublic;

public sealed partial class AutoCancelPartyBuff
{
    internal readonly record struct PresetBuff
    (
        uint StatusID,
        uint ClassJobID
    );

    // 所有 StatusID 与 ClassJobID 均已从本地客户端 sqpack（2026.11.25.0000.0000）EXDViewer 核对。
    internal static readonly PresetBuff[] PresetBuffs =
    [
        new(1185, 20), // 武僧 - 义结金兰：攻击
        new(1182, 20), // 武僧 - 义结金兰：斗气
        new(786, 22),  // 龙骑士 - 战斗连祷
        new(2599, 39), // 钐镰客 - 神秘环
        new(141, 23),  // 吟游诗人 - 战斗之声
        new(2964, 23), // 吟游诗人 - 光明神的最终乐章
        new(2217, 23), // 吟游诗人 - 贤者的叙事谣
        new(2218, 23), // 吟游诗人 - 军神的赞美歌
        new(2216, 23), // 吟游诗人 - 放浪神的小步舞曲
        new(1821, 38), // 舞者 - 标准舞步结束（自身/舞伴）
        new(2105, 38), // 舞者 - 标准舞步结束（舞伴变体）
        new(1822, 38), // 舞者 - 技巧舞步结束
        new(1847, 38), // 舞者 - 伶俐（舞伴）
        new(1848, 38), // 舞者 - 伶俐（技巧）
        new(2703, 27), // 召唤师 - 灼热之光
        new(1297, 35), // 赤魔法师 - 鼓励（队友获得）
        new(3685, 42), // 绘灵法师 - 星空构想
        new(1878, 33), // 占星术士 - 占卜
        new(3887, 33), // 占星术士 - 太阳神之衡
        new(3889, 33)  // 占星术士 - 战争神之枪
    ];
}
