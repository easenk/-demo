using System;
using AutoChess.Game;
using FairyGUI;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 策略三选一弹层（4U3 收官，2026-11-29 用户拍板）：绑定 BattlePackage 的 PolicyChoosePanel 组件——
    /// 全屏 1920x1080（自带 bk 全屏底 + n3 大底图，背景吞点击——天然满足「只有点三个按钮之一面板才消失」），
    /// 三个 policy1/2/3 按钮（GButton 420x460）各含 title（策略名）/ content（策略具体内容）两个文本。
    /// 生命周期：HUD 收 PolicyOfferedEvent → Panels.Open(PolicyChoose) → 本类 OnViewCreated 拉会话现势
    /// （OfferPolicies 广播早于面板建立——拉现势补刷，与 HUD「面板晚于事件」同款口径）；
    /// 点按钮 = GameSession.PickPolicy(i)，成功即 Close（拒绝=背包满等边缘态，面板留着等再点）。
    /// 兜底：Bind PolicyPickedEvent → Close（若未来有别的选策略路径，面板也不悬空）。
    /// </summary>
    public sealed class PolicyChoosePanel : FguiPanelBase
    {
        private const int ButtonCount = 3;

        private readonly PanelManager _panels;
        private readonly Func<GameSession> _session;

        private GButton[] _buttons;
        private GTextField[] _titles;
        private GTextField[] _contents;

        public PolicyChoosePanel(UiEventBridge bridge, PanelManager panels, Func<GameSession> session)
            : base(PanelId.PolicyChoose, bridge)
        {
            _panels = panels ?? throw new ArgumentNullException(nameof(panels));
            _session = session ?? throw new ArgumentNullException(nameof(session));
        }

        protected override string PackageName => UiCatalog.PackageName;
        protected override string ComponentName => "PolicyChoosePanel";

        protected override void OnViewCreated()
        {
            // 弹层级：盖过备战 HUD（默认层），低于转场加载遮罩（Loading=100 惯例）
            View.sortingOrder = 90;

            _buttons = new GButton[ButtonCount];
            _titles = new GTextField[ButtonCount];
            _contents = new GTextField[ButtonCount];
            for (int i = 0; i < ButtonCount; i++)
            {
                GButton btn = (GButton)View.GetChild("policy" + (i + 1));
                _buttons[i] = btn;
                if (btn == null) continue;
                _titles[i] = btn.GetChild("title") as GTextField;
                _contents[i] = btn.GetChild("content") as GTextField;

                int index = i;   // 闭包捕获用
                btn.onClick.Add(() => OnPick(index));
            }

            Bind<PolicyPickedEvent>(e => CloseSelf());
            Bind<PolicyOfferedEvent>(e => Refresh());   // 面板已开时又来一弹（重开场景兜底，正常链路不可达）

            Refresh();
        }

        protected override void OnViewClosing()
        {
            _buttons = null;
            _titles = null;
            _contents = null;
        }

        /// <summary>拉会话现势刷三个按钮：候选不足 3 时多余按钮隐藏（池不足 3 有多少给多少——OfferPolicies 语义）。</summary>
        private void Refresh()
        {
            GameSession s = _session();
            if (s == null) return;
            var candidates = s.PolicyCandidates;
            var table = GameTables.Default.Policies;

            for (int i = 0; i < ButtonCount; i++)
            {
                GButton btn = _buttons != null && i < _buttons.Length ? _buttons[i] : null;
                if (btn == null) continue;
                bool has = i < candidates.Count;
                btn.visible = has;
                if (!has) continue;

                PolicyDef def = table.Get(candidates[i]);
                if (_titles[i] != null) _titles[i].text = def.Id != 0 ? def.DisplayName : "";
                if (_contents[i] != null) _contents[i].text = def.Id != 0 ? def.Desc : "";
            }
        }

        private void OnPick(int index)
        {
            GameSession s = _session();
            if (s == null) return;
            if (s.PickPolicy(index))
                CloseSelf();
            else
                UnityEngine.Debug.LogWarning($"[PolicyChoosePanel] 第 {index + 1} 条选择被拒（拒绝矩阵边缘态——面板保持打开）");
        }

        private void CloseSelf()
        {
            _panels.Close(PanelId.PolicyChoose);
        }
    }
}
