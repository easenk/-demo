using AutoChess.Game;
using FairyGUI;

namespace AutoChess.Presentation
{
    /// <summary>转场加载面板（PanelId.Loading，2026-11-21 用户拍板：备↔战切换时遮住相机视角转换）。
    /// 绑定包组件 GamePrepSwtichPanel（用户 2026-11-21 发布，dump 实名）：
    /// n1 = 全屏遮罩（GGraph 画的矩形）；n0 = 右下角加载动画（GMovieClip 自播）。
    /// 开关节奏由 BattleRoot 转场时序控制（Open/Close 走 PanelManager 幂等协议）。
    ///
    /// 全屏自适应（2026-11-21 用户报「未全覆盖」实测根因）：Game 视图宽高比非 16:9 时
    /// （实测 1249x637≈1.96:1），UIContentScaler 的 MatchWidthOrHeight 把 GRoot 拉到
    /// 2118x1080——固定 1920x1080 的遮罩右侧露 198px。遮罩的本分就是盖满：
    /// 每次开面板把 View 与 n1 拉到 GRoot 实际大小，加载动画按新右下角重定位。</summary>
    public sealed class LoadingPanel : FguiPanelBase
    {
        /// <summary>加载动画距右下角的边距（GRoot 实际大小系）。</summary>
        private const float AnimMargin = 40f;

        public LoadingPanel(UiEventBridge bridge) : base(PanelId.Loading, bridge)
        {
        }

        protected override string PackageName => UiCatalog.PackageName;
        protected override string ComponentName => "GamePrepSwtichPanel";

        protected override void OnViewCreated()
        {
            // 遮罩必须盖在所有面板之上：策略三选一/结算/设置 = 90、战斗操作条 = 60、信息卡 = 50。
            // 漏这一行时本面板停在默认层级 0——奖励关胜后「弹策略 → 点结算 → 转场」的遮罩
            // 被策略层压在最底下（真台抓回）。层级由遮罩自己声明，不靠调用方记得。
            View.sortingOrder = 100;
            ApplyLayout();
        }

        protected override void OnViewResized()
        {
            ApplyLayout();
        }

        private void ApplyLayout()
        {
            // 遮罩必须盖满：View/n1 拉到 GRoot 实际大小；n0 重新贴右下角。
            View.SetSize(GRoot.inst.width, GRoot.inst.height);
            View.SetXY(0f, 0f);

            GObject mask = View.GetChild("n1");
            if (mask != null)
            {
                mask.SetSize(GRoot.inst.width, GRoot.inst.height);
                mask.SetXY(0f, 0f);
            }

            GObject anim = View.GetChild("n0");
            if (anim != null)
                anim.SetXY(GRoot.inst.width - anim.width - AnimMargin,
                    GRoot.inst.height - anim.height - AnimMargin);
        }
    }
}
