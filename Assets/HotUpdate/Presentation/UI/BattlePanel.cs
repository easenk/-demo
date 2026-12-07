using System;
using FairyGUI;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 战斗期操作条（4U4，用户包内 BattlePanel 组件）：slowBtn=慢放（0.5×）、
    /// stopBtn=暂停（0↔上次速率切换）、fastBtn=快进（2×）——全部经 BattleRoot 注入的动作
    /// 落到 TimelinePlayer.Rate（倍速旋钮语义 #23④：表演速率，播放头域统一）。
    /// 面板无全屏底（只有三键）——根节点 touchable=false，点击穿透到下层，不制造隐形点击黑洞。
    /// </summary>
    public sealed class BattlePanel : FguiPanelBase
    {
        private readonly Action _onSlow, _onPause, _onFast;

        public BattlePanel(UiEventBridge bridge, Action onSlow, Action onPause, Action onFast)
            : base(PanelId.Battle, bridge)
        {
            _onSlow = onSlow ?? throw new ArgumentNullException(nameof(onSlow));
            _onPause = onPause ?? throw new ArgumentNullException(nameof(onPause));
            _onFast = onFast ?? throw new ArgumentNullException(nameof(onFast));
        }

        protected override string PackageName => UiCatalog.PackageName;
        protected override string ComponentName => "BattlePanel";

        protected override void OnViewCreated()
        {
            View.sortingOrder = 60;      // 战斗画面上层（低于信息卡 50？不——60 已在信息卡之上；战斗期信息卡不可达）

            // 「三键之外不吃点击」的正确开关是 opaque，不是 touchable：
            // opaque=false 只让根节点在「子件未命中」时不兜底（空区穿透）；
            // touchable=false 会写进 displayObject.touchable，而 DisplayObject.InternalHitTest 在
            // forTouch 且 !_touchable 时【整棵子树直接返回 null】——三个按钮也会一起失灵。
            View.opaque = false;
            View.touchable = true;

            var slow = (GButton)View.GetChild("slowBtn");
            if (slow != null) slow.onClick.Add(() => _onSlow());
            var stop = (GButton)View.GetChild("stopBtn");
            if (stop != null) stop.onClick.Add(() => _onPause());
            var fast = (GButton)View.GetChild("fastBtn");
            if (fast != null) fast.onClick.Add(() => _onFast());
        }
    }
}
