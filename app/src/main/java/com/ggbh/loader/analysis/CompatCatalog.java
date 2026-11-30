package com.ggbh.loader.analysis;

/**
 * 兼容登记表：游戏侧“稳定接口”和“易漂移接口”的白名单/灰名单。
 *
 * 这些名字不是猜的，是从本仓库 runtime/Compat/*.cs 实际引用到的游戏类型里提取的：
 *   ModMgr / ModLoadData / ETypeData / EventsMgr / ConfMgr / ConfBaseItem /
 *   ModABMgr / ModImportTool / ModExportData.Data / MapCreateTool / WorldMgr /
 *   PortraitModel / PortraitModelData / ResMgr / SceneGame / Sprite /
 *   UILoadingBig / UILoadingCreateGame / WorldSpecialModNpcAddWorld。
 *
 * 体检脚本只做**静态引用扫描**：Mod DLL 的 #Strings 堆里出现这些名字，
 * 说明它可能直接摸了游戏接口；出现得越多，换游戏版本时越可能崩。
 * 它不能证明“运行时一定可用”，所以报告的措辞要留余地。
 */
public final class CompatCatalog {
    private CompatCatalog() {}

    /** 当前目标游戏引擎版本（来自 libunity.so 里的字符串）。 */
    public static final String ENGINE_VERSION = "2020.3.49f1c1";

    /** 管理器自己依赖、且厂商 interop 里一定存在的类型：缺了 loader 直接崩。 */
    public static final String[] LOADER_CRITICAL = {
            "ModMgr", "ModLoadData", "ModExportData", "ETypeData", "EventsMgr",
    };

    /** 游戏侧“常用但可能改名”的接口：体检时按命中个数提示风险。 */
    public static final String[] GAME_API = {
            "ModMgr", "ModLoadData", "ModExportData", "ETypeData", "EventsMgr",
            "ConfMgr", "ConfBaseItem", "ConfRoleCreateFeature", "ConfRoleDressEx",
            "ModABMgr", "ModImportTool", "MapCreateTool", "WorldMgr", "WorldStageProbe",
            "PortraitModel", "PortraitModelData", "ResMgr", "SceneGame", "Sprite",
            "UILoadingBig", "UILoadingCreateGame", "WorldSpecialModNpcAddWorld",
            "GameConfPack", "UnitSetChar", "UnitSetValue",
    };

    /** 资源包签名：UnityFS 头 + 版本串（mod 侧常见 2020.3.9f1；引擎 2020.3.49 同小版本）。 */
    public static final String[] BUNDLE_SIGNATURES = {"UnityFS"};

    /** assert*.bin 的两套 AES 配置（与 CryptoEngine 保持一致）。 */
    public static final String ASSERT1_KEY = "b8a339419719b8c3131181be54f8220b78c862e051c677379b3f789c45317e6b";
    public static final String ASSERT1_IV = "0777852b4df4ff19d8b2d88ca9fd312f";
    public static final String ASSERT2_KEY = "30313233343536373839616263646566";
    public static final String ASSERT2_IV = "61626364656639383736353433323130";

    /**
     * 风险等级（0 低 / 1 中 / 2 高），按“引用到的游戏接口数量”粗判。
     * 只用于给用户一个"换版本时先看哪个"的排序提示。
     */
    public static int riskLevel(int gameApiHits, boolean usesHarmony, boolean decryptFailed) {
        int score = 0;
        if (gameApiHits >= 8) score += 2;
        else if (gameApiHits >= 3) score += 1;
        if (usesHarmony) score += 1;
        if (decryptFailed) score += 1;
        return Math.min(2, score);
    }

    public static String riskText(int level) {
        switch (level) {
            case 0: return "低";
            case 1: return "中";
            default: return "高";
        }
    }
}
