using System;
using AutoChess.Game;
using FairyGUI;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 装备升级面板（批次4U2 建；2026-11-27 按用户口径改正）。
    ///
    /// 面板语义（用户拍板）：点开某个【散件】才弹本面板——
    ///  · eq1Btn~eq3Btn 三格装的是「该散件可升级方向的大件」（两分支散件只用两格，第三格隐藏）；
    ///    每格配一枚金币图标（n7/n13/n15）+ 价格文本（eq1Txt/eq2Txt/eq3Txt）；
    ///  · 点某格 = 花该格价格把散件【原地升级】成那一格的大件（一次定型，升完面板退场）；
    ///  · 大件（已定型）点击不弹本面板——入口统一在 ShowFor / ShowForInventory 拦（大件不可再升）。
    /// 入口三处：备战卡装备槽、背包装备格、场上棋子信息卡装备槽。
    ///
    /// 绑定包组件 eq_UpView（用户 2026-11-27 版，dump 实名）：
    ///  · n1 = 全屏空白命中区（点空白关闭；包内 n6 文案「点击空白处离开」）；n4 = 面板底图；
    ///  · eq1Btn~eq3Btn：升级方向格子（各含 n0 框 + eqLoader 图标装载器）；
    ///  · eq1Txt/eq2Txt/eq3Txt：三格价格；n7/n13/n15：三格金币图标。
    ///
    /// 数据流：槽内容从会话现势拉（只读视图）；价格显示走 GameSession.EffectiveUpgradeCost /
    /// EffectiveInventoryUpgradeCost（与实扣同一计算源，折扣永不漂移）；升级主动调
    /// UpgradeEquipment / UpgradeInventoryEquipment，成败都由 EquipmentUpgradedEvent 兜底刷新。
    /// </summary>
    public sealed class EquipmentPanel : FguiPanelBase
    {
        /// <summary>包内升级方向格数（散件最多三分支；两分支散件第三格隐藏）。</summary>
        private const int OptionCount = 3;

        private readonly Func<GameSession> _session;

        private GButton[] _optionBtns;        // eq1Btn~eq3Btn
        private GLoader[] _optionIcons;       // 各格 eqLoader
        private GTextField[] _optionCosts;    // eq1Txt~eq3Txt
        private GObject[] _optionCoins;       // n7/n13/n15

        private int _unitId;                  // 棋子模式：源散件所在棋子（0 = 背包模式）
        private int _selectedSlot = -1;       // 棋子模式：源散件所在槽位
        private int _inventoryIndex = -1;     // 背包模式：源散件所在背包下标

        public EquipmentPanel(UiEventBridge bridge, Func<GameSession> session) : base(PanelId.Equipment, bridge)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
        }

        protected override string PackageName => UiCatalog.PackageName;
        protected override string ComponentName => "eq_UpView";

        /// <summary>为某棋子某槽位的【散件】打开升级面板（大件/空槽/非法槽位 = 不弹，
        /// 用户 2026-11-27 拍板「点装备栏的大件不会跳出来这个升级面板」）。</summary>
        public void ShowFor(int unitId, int slotIndex)
        {
            if (!IsUpgradableUnitSlot(unitId, slotIndex)) return;
            _unitId = unitId;
            _selectedSlot = slotIndex;
            _inventoryIndex = -1;
            Open();        // 幂等：开着不重建，View 不动
            RefreshAll();
        }

        /// <summary>为背包某格的【散件】打开升级面板（4U3 用户拍板：背包格可直接升级，升级后大件留在原格）。
        /// 大件/空格 = 不弹（同上）。</summary>
        public void ShowForInventory(int itemIndex)
        {
            if (!IsUpgradableInventoryItem(itemIndex)) return;
            _unitId = 0;
            _inventoryIndex = itemIndex;
            _selectedSlot = -1;
            Open();
            RefreshAll();
        }

        protected override void OnViewCreated()
        {
            ApplyBlankLayout();
            GComponent blank = (GComponent)View.GetChild("n1");
            if (blank != null) blank.onClick.Add(() => Close());

            _optionBtns = new GButton[OptionCount];
            _optionIcons = new GLoader[OptionCount];
            _optionCosts = new GTextField[OptionCount];
            _optionCoins = new GObject[OptionCount];
            string[] coinNames = { "n7", "n13", "n15" };
            for (int i = 0; i < OptionCount; i++)
            {
                GButton btn = (GButton)View.GetChild("eq" + (i + 1) + "Btn");
                _optionBtns[i] = btn;
                _optionIcons[i] = btn != null ? (GLoader)btn.GetChild("eqLoader") : null;
                _optionCosts[i] = (GTextField)View.GetChild("eq" + (i + 1) + "Txt");
                _optionCoins[i] = View.GetChild(coinNames[i]);
                int index = i;   // 闭包捕获循环变量
                if (btn != null) btn.onClick.Add(() => OnOptionClicked(index));
            }

            // 装备三事件 + 金币（灰显联动）+ 名册事件（棋子被卖/被合成 -> 面板自动退场）
            Bind<EquipmentEquippedEvent>(e => RefreshAll());
            Bind<EquipmentUnequippedEvent>(e => RefreshAll());
            Bind<EquipmentUpgradedEvent>(e => RefreshAll());
            Bind<GoldChangedEvent>(e => RefreshAll());
            Bind<UnitSoldEvent>(e => RefreshAll());
            Bind<UnitMergedEvent>(e => RefreshAll());
            RefreshAll();
        }

        protected override void OnViewClosing()
        {
            _optionBtns = null;
            _optionIcons = null;
            _optionCosts = null;
            _optionCoins = null;
            _selectedSlot = -1;
            _inventoryIndex = -1;
        }

        protected override void OnViewResized()
        {
            ApplyBlankLayout();
        }

        private void ApplyBlankLayout()
        {
            // 空白命中区按 GRoot 实际大小重铺；先尺寸后坐标，防 relations 覆盖刚写的 xy。
            GComponent blank = (GComponent)View.GetChild("n1");
            if (blank == null) return;
            blank.SetSize(GRoot.inst.width + 200f, GRoot.inst.height + 200f);
            blank.SetXY(-100f, -100f);
        }

        // ─────────────────────── 入口门禁（大件不弹面板的唯一真源） ───────────────────────

        private bool IsUpgradableUnitSlot(int unitId, int slotIndex)
        {
            GameSession s = _session();
            if (s == null) return false;
            if (slotIndex < 0 || slotIndex >= Unit.EquipmentSlotCount) return false;
            Unit u = FindUnit(s, unitId);
            if (u == null) return false;
            return IsComponent(u.EquipmentSlots[slotIndex]);
        }

        private bool IsUpgradableInventoryItem(int itemIndex)
        {
            GameSession s = _session();
            if (s == null) return false;
            if (itemIndex < 0 || itemIndex >= s.Inventory.Items.Count) return false;
            return IsComponent(s.Inventory.Items[itemIndex]);
        }

        /// <summary>只有散件可升（大件 = 升级终点，一次定型不可再升）。</summary>
        private static bool IsComponent(EquipmentInstance item)
        {
            if (item == null) return false;
            EquipmentTable table = GameTables.Default.Equipment;
            if (table == null) return false;
            EquipmentDef def = table.Get(item.DefId);
            return def.Id != 0 && def.Kind == EquipmentKind.Component;
        }

        // ─────────────────────── 选项格点击 = 升级 ───────────────────────

        private void OnOptionClicked(int branchIndex)
        {
            GameSession s = _session();
            if (s == null) return;
            if (_inventoryIndex >= 0)
            {
                if (s.UpgradeInventoryEquipment(_inventoryIndex, branchIndex)) RefreshAll();
                return;
            }
            if (s.UpgradeEquipment(_unitId, _selectedSlot, branchIndex)) RefreshAll();
            // 失败（钱不够等）走会话纯拒绝——按钮已 grayed，点击不扣钱，界面原地不动
        }

        // ─────────────────────── 刷新（从会话现势拉） ───────────────────────

        private void RefreshAll()
        {
            if (_inventoryIndex >= 0) { RefreshInventoryMode(); return; }
            RefreshUnitMode();
        }

        /// <summary>棋子模式：源 = 该棋子该槽位的散件，价格口走 EffectiveUpgradeCost。</summary>
        private void RefreshUnitMode()
        {
            GameSession s = _session();
            Unit u = s != null ? FindUnit(s, _unitId) : null;
            EquipmentInstance item = u != null && _selectedSlot >= 0 && _selectedSlot < Unit.EquipmentSlotCount
                ? u.EquipmentSlots[_selectedSlot] : null;

            if (!IsComponent(item))
            {
                // 棋子/散件不在了，或已升成大件（升完即退场）：面板关闭
                if (IsOpen) Close();
                return;
            }

            FillOptions(s, item.DefId, branch => s.EffectiveUpgradeCost(u.Id, _selectedSlot, branch));
        }

        /// <summary>背包模式：源 = 背包该格散件，价格口走 EffectiveInventoryUpgradeCost。</summary>
        private void RefreshInventoryMode()
        {
            GameSession s = _session();
            EquipmentInstance item = s != null && _inventoryIndex < s.Inventory.Items.Count
                ? s.Inventory.Items[_inventoryIndex] : null;

            if (!IsComponent(item))
            {
                if (IsOpen) Close();   // 件不在了（被拖走穿戴/已升级/换局）：退场
                return;
            }

            FillOptions(s, item.DefId, branch => s.EffectiveInventoryUpgradeCost(_inventoryIndex, branch));
        }

        /// <summary>把源散件的升级方向铺到三格：图标 = 目标大件、价格 = eqxTxt、金币图标同显隐；
        /// 多余格连同价格/金币一起隐藏（两分支散件只亮两格）。买不起置灰但仍可点（会话纯拒绝）。</summary>
        private void FillOptions(GameSession s, int componentDefId, Func<int, int> costOf)
        {
            EquipmentTable table = GameTables.Default.Equipment;
            EquipmentDef current = table != null ? table.Get(componentDefId) : default;
            int gold = s != null ? s.Eco.Gold : 0;

            for (int i = 0; i < OptionCount; i++)
            {
                bool used = current.Id != 0 && i < current.UpgradeOptions.Length;
                EquipmentDef target = used ? table.Get(current.UpgradeOptions[i]) : default;
                if (used && target.Id == 0) used = false;

                int cost = used ? costOf(i) : -1;
                if (used && cost < 0) used = false;   // 非备战期等异常：不显示该格

                if (_optionBtns[i] != null)
                {
                    _optionBtns[i].visible = used;
                    _optionBtns[i].grayed = used && cost > gold;
                }
                if (_optionIcons[i] != null)
                    _optionIcons[i].url = used ? UiCatalog.EquipmentIconUrl(target.Id) : null;
                if (_optionCosts[i] != null)
                {
                    _optionCosts[i].visible = used;
                    if (used) _optionCosts[i].text = "X" + cost;
                }
                if (_optionCoins[i] != null) _optionCoins[i].visible = used;
            }
        }

        // ─────────────────────── 工具 ───────────────────────

        private static Unit FindUnit(GameSession s, int unitId)
        {
            foreach (Unit u in s.PlayerBoard)
                if (u.Id == unitId) return u;
            foreach (Unit u in s.Bench)
                if (u.Id == unitId) return u;
            return null;
        }
    }
}
