using System;
using AutoChess.Runtime;
using FairyGUI;

namespace AutoChess.Presentation
{
    /// <summary>
    /// FGUI 面板基类（批次4U0）：视图的创建/挂树/销毁收口——生命周期在 PanelBase（纯 C#），
    /// 本类只补「视图长在 FairyGUI 树上」这一层（薄绑定）。
    /// 真面板（4U1 起）：设 PackageName/ComponentName，从 FGUI 编辑器发布的包里 CreateObject
    /// （包先经 UiPackageLoader.Load 入货）；代码拼装面板（DevStub）：覆写 CreateView 自己拼。
    /// 子类钩子：OnViewCreated（绑事件/刷初值）/ OnViewClosing（收尾，此时 View 还活着）。
    /// </summary>
    public abstract class FguiPanelBase : PanelBase
    {
        protected FguiPanelBase(PanelId id, UiEventBridge bridge) : base(id, bridge) { }

        /// <summary>FGUI 编辑器发布的包名（真面板必设；代码拼装面板保持 null）。</summary>
        protected virtual string PackageName => null;

        /// <summary>包内组件名（真面板必设）。</summary>
        protected virtual string ComponentName => null;

        /// <summary>当前视图（面板打开期间非空；关闭即销毁置空）。</summary>
        public GComponent View { get; private set; }

        protected sealed override void OnOpen()
        {
            View = CreateView();
            if (View == null)
                throw new InvalidOperationException($"面板 {Id} 视图创建失败——检查包名/组件名或 CreateView 覆写");
            GRoot.inst.AddChild(View);
            FitViewToRoot();
            GRoot.inst.onSizeChanged.Add(OnRootSizeChanged);

            // 批次4X（2026-12-07）：统一按钮点击音。FGUI 的点击是 Stage 沿显示树冒泡
            // （Stage.BubbleEvent("onClick")），挂在面板根即可收全面板内所有控件点击——
            // 动态生成的卡/商店格/棋盘格自动覆盖，不需要逐个按钮挂（挂了会重复响）。
            View.onClick.Add(PlayClickSfx);

            OnViewCreated();
        }

        protected sealed override void OnClose()
        {
            GRoot.inst.onSizeChanged.Remove(OnRootSizeChanged);
            OnViewClosing();
            if (View != null)
            {
                View.RemoveFromParent();
                View.Dispose();
                View = null;
            }
        }

        /// <summary>所有全屏面板统一跟随 GRoot 实际尺寸：先改尺寸触发包内 relations，再归零坐标。
        /// 运行中切换分辨率时 GRoot 会发 onSizeChanged，已打开的面板也必须重排，不能只在打开时适配一次。</summary>
        private void FitViewToRoot()
        {
            View.SetSize(GRoot.inst.width, GRoot.inst.height);
            View.SetXY(0f, 0f);
        }

        private void OnRootSizeChanged()
        {
            if (View == null) return;
            FitViewToRoot();
            OnViewResized();
        }

        /// <summary>底图、遮罩、角标等需要额外处理的面板在此补充重排；普通子件由包内 relations 自动跟随。</summary>
        protected virtual void OnViewResized() { }

        /// <summary>默认从包创建（真面板路径）；代码拼装面板覆写本方法。</summary>
        protected virtual GComponent CreateView()
        {
            if (PackageName == null || ComponentName == null)
                throw new InvalidOperationException($"面板 {Id} 未设 PackageName/ComponentName，也未覆写 CreateView");
            return UIPackage.CreateObject(PackageName, ComponentName) as GComponent;
        }

        /// <summary>面板根收到冒泡点击 → 播统一 UI 点击音（节流在 AudioService 内）。</summary>
        private static void PlayClickSfx()
        {
            AudioService.PlayUiSfx(AudioService.SfxButtonClick);
        }

        protected virtual void OnViewCreated() { }
        protected virtual void OnViewClosing() { }
    }
}
