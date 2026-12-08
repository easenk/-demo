using UnityEngine;

namespace AutoChess.Runtime
{
    /// <summary>
    /// 帧率档位（2026-12-08 新增，配合设置面板 frameRadio 控制器三页 30/60/120）。
    /// 枚举值本身就是目标帧率，避免"页序→帧率"的换算表散落到各处。
    /// </summary>
    public enum FrameRateOption
    {
        Fps30 = 30,
        Fps60 = 60,
        Fps120 = 120,
    }

    /// <summary>
    /// 玩家偏好（AOT 侧稳定门面，与 AudioService 同层）。
    ///
    /// 为什么放 AOT 而不是热更面板里：①应用时机最早——RuntimeInitializeOnLoadMethod 在首个场景加载前就跑，
    /// 开机第一秒就按玩家偏好跑；②热更 dll 重载（HybridCLR）不清静态字段里这份值，也不依赖热更程序集是否在域里。
    ///
    /// 帧率只影响"画面顺滑度 / 耗电"，不影响战斗结果：逻辑层固定步长 1/30 秒（GameConst.TicksPerSecond），
    /// 表现层 TimelineCursor 按 unscaledDeltaTime×速率 推 playhead、按 (Start,Seq) 全序追平派发。
    ///
    /// 持久化现在走 PlayerPrefs（阶段5 存档系统落地后迁进存档）。
    /// </summary>
    public static class AppSettings
    {
        private const string KeyFrameRate = "AutoChess.FrameRate";

        /// <summary>玩家选择的档位（原始选择，不因设备屏刷被改写——UI 上要显示玩家选的那一档）。</summary>
        public static FrameRateOption FrameRate { get; private set; } = FrameRateOption.Fps60;

        /// <summary>实际写进 Application.targetFrameRate 的值（被屏刷率钳过，真机读数用）。</summary>
        public static int AppliedFrameRate { get; private set; }

        public static bool IsLoaded { get; private set; }

        /// <summary>进程启动即加载并应用（早于任何场景的脚本）。</summary>
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void AutoLoad() => Load();

        /// <summary>读偏好并应用。幂等（重复调用只是重读一次 PlayerPrefs）。</summary>
        public static void Load()
        {
            int saved = PlayerPrefs.GetInt(KeyFrameRate, (int)FrameRateOption.Fps60);
            FrameRate = Normalize(saved);
            IsLoaded = true;
            Apply();
        }

        /// <summary>设置帧率档位（越界值钳到最近的合法档）+ 立即应用 + 落盘。</summary>
        public static void SetFrameRate(int fps)
        {
            FrameRate = Normalize(fps);

            PlayerPrefs.SetInt(KeyFrameRate, (int)FrameRate);
            PlayerPrefs.Save();

            Apply();
        }

        /// <summary>把任意帧率值收敛到三档之一（存档/旧版本读到的脏值兜底）。</summary>
        public static FrameRateOption Normalize(int fps)
        {
            if (fps >= (int)FrameRateOption.Fps120) return FrameRateOption.Fps120;
            if (fps >= (int)FrameRateOption.Fps60) return FrameRateOption.Fps60;
            return FrameRateOption.Fps30;
        }

        private static void Apply()
        {
            int target = ClampToDisplay((int)FrameRate);

            // 垂直同步必须先关：开着时 targetFrameRate 会被屏幕刷新率接管（60Hz 屏选 120 等于还是 60）
            QualitySettings.vSyncCount = 0;
            Application.targetFrameRate = target;
            AppliedFrameRate = target;

            Debug.Log($"[AppSettings] 帧率档={(int)FrameRate} → targetFrameRate={target}"
                      + $"（屏刷 {DisplayRefreshRate:0.##}Hz）"
                      + (Application.isEditor ? "；编辑器内 targetFrameRate 不生效，需打包后验收" : string.Empty));
        }

        /// <summary>显示器刷新率（Hz）。用 refreshRateRatio 而非已过时的 refreshRate：
        /// 后者是取整值，59.94Hz 面板会读成 59。</summary>
        private static double DisplayRefreshRate => Screen.currentResolution.refreshRateRatio.value;

        /// <summary>超过屏刷率没有意义（PC 60Hz 屏选 120 实际只能跑 60），向下钳到屏刷率。
        /// 留 1Hz 容差：59.94Hz 的面板不该把 60 档砍到 59。</summary>
        private static int ClampToDisplay(int fps)
        {
            double refresh = DisplayRefreshRate;
            if (refresh <= 0) return fps;
            return fps > refresh + 1 ? (int)System.Math.Round(refresh) : fps;
        }
    }
}
