using System;
using FairyGUI;

namespace AutoChess.Presentation
{
    /// <summary>回合结算数据（4U4）：开战瞬间的前值与结算后的变动值——BattleRoot 在
    /// 预演启动前抓前值、开闸结算后算差值，一次性喂给面板（面板自身不碰会话）。</summary>
    public readonly struct RoundEndInfo
    {
        public readonly int Round;          // 刚结算的回合号（StartPrep 进下一回合前抓）
        public readonly bool Won;
        public readonly int GoldBefore, GoldChange;
        public readonly int ExpBefore, ExpChange;
        public readonly int HpBefore, HpChange;

        public RoundEndInfo(int round, bool won,
            int goldBefore, int goldChange, int expBefore, int expChange, int hpBefore, int hpChange)
        {
            Round = round;
            Won = won;
            GoldBefore = goldBefore;
            GoldChange = goldChange;
            ExpBefore = expBefore;
            ExpChange = expChange;
            HpBefore = hpBefore;
            HpChange = hpChange;
        }
    }

    /// <summary>
    /// 回合结算面板（4U4，用户包内 RoundEndPanel 组件）：result=胜利/失败；
    /// 三组「回合前 / 变动」文本（金币 / 经验 / hp）；roundEndBtn=结算确认。
    /// 面板盖在战台上（全屏 bk 吞点击）——点结算才转场回备战（确认回调由 BattleRoot 注入）。
    /// 数据走 Present 前置注入（Open 无参——FguiPanelBase 口径）。
    /// </summary>
    public sealed class RoundEndPanel : FguiPanelBase
    {
        private readonly PanelManager _panels;
        private RoundEndInfo _info;
        private Action _onConfirm;

        public RoundEndPanel(UiEventBridge bridge, PanelManager panels)
            : base(PanelId.Settlement, bridge)
        {
            _panels = panels ?? throw new ArgumentNullException(nameof(panels));
        }

        protected override string PackageName => UiCatalog.PackageName;
        protected override string ComponentName => "RoundEndPanel";

        /// <summary>开面板前注入本回合数据与确认回调（Open 不传参——先 Present 再 Open）。</summary>
        public void Present(RoundEndInfo info, Action onConfirm)
        {
            _info = info;
            _onConfirm = onConfirm;
        }

        protected override void OnViewCreated()
        {
            View.sortingOrder = 90;   // 盖过战台与战斗操作条，低于转场加载遮罩（100）

            SetText("result", _info.Won ? "胜利" : "失败");
            SetText("roundNow", "当前回合：R" + _info.Round);
            SetText("goldBefore", "回合前金币：" + _info.GoldBefore);
            SetText("expBefore", "回合前经验：" + _info.ExpBefore);
            SetText("hpBefore", "回合前hp：" + _info.HpBefore);
            SetText("goldChange", "金币变动：" + Signed(_info.GoldChange));
            SetText("expChange", "经验变动：" + Signed(_info.ExpChange));
            SetText("hpChange", "hp变动：" + Signed(_info.HpChange));

            var btn = (GButton)View.GetChild("roundEndBtn");
            if (btn != null)
                btn.onClick.Add(() =>
                {
                    Action cb = _onConfirm;
                    _onConfirm = null;
                    _panels.Close(PanelId.Settlement);   // 先关面板再回备战（转场遮罩随后盖上）
                    cb?.Invoke();
                });
        }

        private void SetText(string childName, string text)
        {
            GTextField txt = (GTextField)View.GetChild(childName);
            if (txt != null) txt.text = text;
        }

        private static string Signed(int v) => v >= 0 ? "+" + v : v.ToString();
    }
}
