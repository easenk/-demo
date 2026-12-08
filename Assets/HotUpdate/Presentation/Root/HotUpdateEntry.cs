using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>热更区组合根。Run 的每一行都是三件事的证据：
    /// 热更代码在跑 + 热更能调 AOT 服务 + YooAsset 管线能取真货。
    /// 批次4S 起 Run 只做装配：场景流（Bootstrap→Start→Main 的推进与临时开始按钮）
    /// 整体交给 SceneFlowDriver——它挂 DontDestroyOnLoad 跨场景存活，
    /// 先去 Start 装开始界面骨架，点击开始后才进 Main（不再直跳战台）。</summary>
    public static class HotUpdateEntry
    {
        public static void Run(string message)
        {
            Debug.Log($"[HotUpdateEntry] 控制权移交成功: {message} | " +
                      $"棋盘={AutoChess.Game.GameConst.BoardWidth}x{AutoChess.Game.GameConst.BoardHeight} | " +
                      $"tick={AutoChess.Game.GameConst.TickSeconds}s");

            // 批次4U0：FGUI 底座（面板管理器+事件桥+Stage）与场景流同期装配——
            // Stage 自带 DontDestroyOnLoad，UI 穿过三段场景全程存活
            UiRoot.Init();

            // 2026-12-06 分包：FGUI 真包（BattlePackage）改由 BattleRoot 在战斗包就绪后装载——
            // 启动阶段只初始化首包 CorePackage（常驻资源），开始界面/战斗资源按生命周期懒加载。
            //（真包加载漏了会让 CreateObject 拿 null，4U1 首个真面板实抓；落点见 BattleRoot.Start。）

            // 2026-12-08（用户拍板分包）：通用 UI 包 = 转场遮罩，归属首包 CorePackage——
            // 开机即装、全程不卸。为什么必须在这里：Bootstrap→Start→Main 两跳都要盖遮罩，
            // 而 BattlePackage 到 Main 才装；遮罩资源必须比「它要盖住的那次加载」更早到位。
            var commonPackage = UiPackageLoader.Load(UiCatalog.CommonPackageLocation);
            if (commonPackage == null)
                Debug.LogError($"[HotUpdateEntry] 通用 UI 包加载失败: {UiCatalog.CommonPackageLocation}"
                               + "（转场遮罩将不可用——检查收集器 CoreUI 组与包发布）");

            // 三段场景流（P4-4）：Bootstrap 已卸任，驱动器接管后续两跳
            var flowGo = new GameObject("SceneFlow");
            Object.DontDestroyOnLoad(flowGo);   // Single 加载会卸掉 Bootstrap，驱动器必须跨场景存活
            flowGo.AddComponent<SceneFlowDriver>();
        }
    }
}