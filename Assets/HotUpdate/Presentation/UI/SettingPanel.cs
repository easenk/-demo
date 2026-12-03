using System;
using FairyGUI;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 设置面板（4U4，用户包内 SettingPanel 组件）：leaveBtn=离开游戏（放弃本局回开始界面）、
    /// backPreBtn=返回备战（叉掉本面板）；全屏 bk 吞点击（只有两按钮生效——用户拍板）。
    /// 离开动作由 BattleRoot 注入（面板清理 + 场景回退的完整语义在组合根，面板只管转发）。
    /// </summary>
    public sealed class SettingPanel : FguiPanelBase
    {
        private readonly PanelManager _panels;
        private readonly Action _leaveToStart;

        public SettingPanel(UiEventBridge bridge, PanelManager panels, Action leaveToStart)
            : base(PanelId.Setting, bridge)
        {
            _panels = panels ?? throw new ArgumentNullException(nameof(panels));
            _leaveToStart = leaveToStart ?? throw new ArgumentNullException(nameof(leaveToStart));
        }

        protected override string PackageName => UiCatalog.PackageName;
        protected override string ComponentName => "SettingPanel";

        protected override void OnViewCreated()
        {
            View.sortingOrder = 90;

            var leave = (GButton)View.GetChild("leaveBtn");
            if (leave != null)
                leave.onClick.Add(() =>
                {
                    _panels.Close(PanelId.Setting);   // 先摘自己，再做离场动作（注销/清表/切场景）
                    _leaveToStart();
                });

            var back = (GButton)View.GetChild("backPreBtn");
            if (back != null)
                back.onClick.Add(() => _panels.Close(PanelId.Setting));
        }
    }
}
