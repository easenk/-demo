namespace AutoChess.Runtime
{
    /// <summary>
    /// 分包名与包内定位的单一真源（2026-12-06 用户拍板：按使用场景与生命周期分包，三包）。
    ///
    ///   Core   = 常驻包：Master / Master.strings / UI / CoreMusic 四个 bank（启动即加载，首包）；
    ///   Start  = 开始界面（场景 + 素材）；
    ///   Battle = 战斗（战台场景、美术、战斗 UI、战斗音效 bank）。
    ///
    /// 包名由用户在 BundleCollectorSetting 里维护，本类只做单一真源，改配置时同步这里。
    /// AOT 与热更两侧都引用本类——包名字面量禁止在别处重复写。
    /// </summary>
    public static class ScenePackages
    {
        public const string Core = "CorePackage";
        public const string Start = "StartPackage";
        public const string Battle = "BattlePackage";

        /// <summary>开始界面场景（StartPackage 内，YooAsset 路径制去扩展名）。</summary>
        public const string StartSceneLocation = "Assets/Res/Start/Scenes/Start";

        /// <summary>战台场景（BattlePackage 内）。</summary>
        public const string MainSceneLocation = "Assets/Res/Battle/Scenes/Main";

        /// <summary>该包是否走原生文件管线（EBundleType.VirtualRawBundle）。
        /// 2026-12-07 方案A 落地：音频 bank 已改名 .bytes（TextAsset），三包全部走普通 AssetBundle 管线，
        /// 运行时用 RuntimeManager.LoadBank(TextAsset) 装载——不再有 raw 包。</summary>
        public static bool IsRawPackage(string packageName)
        {
            return false;
        }
    }
}
