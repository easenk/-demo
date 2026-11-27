using System;
using System.Collections.Generic;
using AutoChess.Game;
using FairyGUI;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 备战主面板（批次4U1 建、4U3 loader 制大改）：绑定 FGUI 包 Package1 的 PrepPanel 组件——
    /// 金币（shopBtn 内 titile 文本）/ 血量（n30 = Health 组件实例）/ 等级·经验·买经验价格（expBtn）/
    /// 经验填充条（expBar 垂直填充）/ 回合节点条（nodeScroll 内 Node1~Node14 装载器）/
    /// 羁绊侧栏（syScroll 六行：计数 + 档位变色）/ 备战席 9 卡（preBench 内 role1~role9）/
    /// 背包 25 格（eqView 内 eq1~eq25 = Item_eq 组件实例，各含 eqLoader 装载器——空 url 即不显示）/
    /// 拆卸器按钮数量（n31 = Disassembler 组件实例）。
    ///
    /// 4U3 制式（用户 2026-11-21 重制包）：
    ///  · 备战卡 role x = 容器（卡底 n15 + roleBox 装载器 + eq1box/eq2box/eq3box 装备槽 + star 控制器）——
    ///    roleBox 装载 Item_MainRole 组件（卡含立绘/名字），【拖曳 = 更新装载器 url】；
    ///  · 卖出区 trashLeftBox/trashRightBox（包内默认可见——本类覆写为初始隐藏；拖住棋子时浮现，
    ///    拖入即 Sell；判定口 IsPointerOverTrash / 显隐口 SetTrashVisible 供 BoardCardView 用）；
    ///  · 晶矿区 orebox：战斗掉落的矿在此显示（占位色块三档色——矿 3D 素材待用户给），
    ///    点击 = PickOre 捡矿；
    ///  · 备战底图 BKClip 全屏（用户拍板：备战期看不到 3D 战台）——战斗期由 BattleRoot 调
    ///    SetPhaseVisual(false) 隐藏备战组（BKClip/board/preBench/eqView/orebox/trashBox/
    ///    beginBtn/expBtn/shopBtn/n31），常驻组=回合节点/羁绊/血量/n29。
    /// 交互：beginBtn 开战、expBtn 买经验、shopBtn 开商店；备战卡互拖换位/拖到棋盘格上场/拖入卖出区售卖；
    /// 背包装备格点击=背包升级页（openInventoryEquip）、拖到棋子=穿戴；拆卸器拖到棋子=拆全部。
    /// 坐标口径：ctx.inputEvent.position = Stage 坐标（左上原点 y 向下）——卡界内判定用 GlobalToLocal，
    /// 棋盘格判定走注入的 DropCell（BoardCardView 的 48 格矩形判定）。
    /// </summary>
    public sealed class PrepHudPanel : FguiPanelBase
    {
        private const int NodeCount = GameSession.TotalRounds;   // 14 节点 = RoundTable 14 回合
        private const int BenchSlots = GameSession.BenchCapacity; // 9 卡 = D2-8 备战席容量

        // 羁绊档位三色（2026-11-19 用户拍板：2 档灰 / 4 档银 / 6 档金；未激活未指定 → 暗灰弱化）
        private static readonly Color SynergyColorInactive = new Color(0.45f, 0.45f, 0.45f);
        private static readonly Color SynergyColorTier0 = new Color(0.62f, 0.62f, 0.62f);
        private static readonly Color SynergyColorTier1 = new Color(0.80f, 0.80f, 0.86f);
        private static readonly Color SynergyColorTier2 = new Color(1f, 0.84f, 0f);

        // 晶矿占位三档色（T1 灰 / T2 蓝 / T3 金——矿 3D 素材到位后替换）
        private static readonly Color OreTier1 = new Color(0.55f, 0.55f, 0.60f);
        private static readonly Color OreTier2 = new Color(0.30f, 0.55f, 0.95f);
        private static readonly Color OreTier3 = new Color(1f, 0.80f, 0.20f);

        private readonly PanelManager _panels;
        private readonly Func<GameSession> _session;
        private readonly Action _beginBattle;
        private readonly Action<int, int> _openEquipPanel;    // 点卡上装备槽 → 升级页（unitId, slotIndex）
        private readonly Action<int> _openInventoryEquip;     // 点背包装备格 → 升级页·背包模式（itemIndex）
        private Func<Vector2, Unit> _boardCardAt;             // 后注入（SetBoardRefs）：场上卡界内找棋子
        private Func<Vector2, Pos?> _boardDropCell;           // 后注入：拖卡上场落格判定（48 格矩形）

        // 子件引用（OnViewCreated 一次抓取；视图销毁即置空——防读已销毁对象）
        private GButton _beginBtn;
        private GButton _expBtn;
        private GButton _shopBtn;
        private GTextField _levelTxt;
        private GTextField _expTxt;
        private GTextField _priceTxt;
        private GImage _expBar;
        private GTextField _goldTxt;
        private GLoader[] _nodes;
        private GTextField[] _syTxts;      // 下标 0~5 对应 SynergyId 1~6
        private GComponent[] _benchCards;   // role1~role9 容器
        private GLoader[] _benchRoleBoxes;  // 各卡 roleBox 装载器（装 Item_MainRole）
        private GButton[][] _benchEqSlots;  // 各卡 eq1box/eq2box/eq3box 装备槽
        private GLoader[][] _benchEqLoaders;
        private Controller[] _benchStarCtrls; // 卡根 star 控制器（页序 none/one/two/three）
        private GComponent _preBench;
        private GTextField _hpTxt;
        private GTextField _unsmithTxt;
        private GButton _unsmithBtn;
        private GComponent[] _eqSlots;     // 背包 eq1~eq25（Item_eq 实例）
        private GLoader[] _eqLoaders;
        private GComponent _trashLeft;
        private GComponent _trashRight;
        private GComponent _orebox;
        private readonly List<GObject> _oreNodes = new List<GObject>(4);   // 晶矿占位元件（RefreshOres 清了重摆）

        // 拖拽瞬时状态（单指针单拖拽；松手即清）
        private Vector2 _dragOrigin;
        private int _dragIndex = -1;

        public PrepHudPanel(UiEventBridge bridge, PanelManager panels, Func<GameSession> session,
            Action beginBattle, Action<int, int> openEquipPanel, Action<int> openInventoryEquip)
            : base(PanelId.MainHud, bridge)
        {
            _panels = panels ?? throw new ArgumentNullException(nameof(panels));
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _beginBattle = beginBattle ?? throw new ArgumentNullException(nameof(beginBattle));
            _openEquipPanel = openEquipPanel ?? throw new ArgumentNullException(nameof(openEquipPanel));
            _openInventoryEquip = openInventoryEquip ?? throw new ArgumentNullException(nameof(openInventoryEquip));
        }

        protected override string PackageName => UiCatalog.PackageName;
        protected override string ComponentName => "PrepPanel";

        /// <summary>棋盘容器（PrepPanel 的 board 子件）——BattleRoot 传给 BoardCardView 装配。</summary>
        public GComponent Board => _boardRef;
        private GComponent _boardRef;

        /// <summary>后注入场上卡判定口（BoardCardView 装配完成后由 BattleRoot 补挂）。</summary>
        public void SetBoardRefs(Func<Vector2, Unit> cardAt, Func<Vector2, Pos?> dropCell)
        {
            _boardCardAt = cardAt;
            _boardDropCell = dropCell;
        }

        protected override void OnViewCreated()
        {
            GrabChildren();
            ApplyFullscreenBackdrop();   // 底图先铺满再刷内容（4U3 修复：右侧露 3D 战台）
            BindEvents();
            HookInteractions();
            RefreshAll();   // 初值：面板晚于 NewRun 打开——已发生过的事件靠拉会话现势补
        }

        protected override void OnViewClosing()
        {
            _beginBtn = null; _expBtn = null; _shopBtn = null;
            _levelTxt = null; _expTxt = null; _priceTxt = null; _expBar = null; _goldTxt = null;
            _nodes = null; _syTxts = null; _benchCards = null;
            _hpTxt = null; _unsmithTxt = null;
            _benchRoleBoxes = null;
            _benchEqSlots = null; _benchEqLoaders = null; _benchStarCtrls = null;
            _eqSlots = null; _eqLoaders = null;
            _trashLeft = null; _trashRight = null; _orebox = null; _boardRef = null;
            _preBench = null; _unsmithBtn = null;
            _oreNodes.Clear();
        }

        // ─────────────────────── 子件抓取（名字 = FGUI 包内实名） ───────────────────────

        private void GrabChildren()
        {
            _beginBtn = (GButton)View.GetChild("beginBtn");
            _expBtn = (GButton)View.GetChild("expBtn");
            _shopBtn = (GButton)View.GetChild("shopBtn");
            _levelTxt = (GTextField)_expBtn.GetChild("levelTxt");
            _expTxt = (GTextField)_expBtn.GetChild("expTxt");
            _priceTxt = (GTextField)_expBtn.GetChild("n4");
            _expBar = (GImage)_expBtn.GetChild("expBar");
            _goldTxt = (GTextField)_shopBtn.GetChild("titile");   // 包内元件名即此拼写（用户手写）

            GComponent nodeScroll = (GComponent)View.GetChild("nodeScroll");
            _nodes = new GLoader[NodeCount];
            for (int i = 0; i < NodeCount; i++)
                _nodes[i] = (GLoader)nodeScroll.GetChild("Node" + (i + 1));

            GComponent syScroll = (GComponent)View.GetChild("syScroll");
            _syTxts = new GTextField[6];
            string[] rowNames = { "bruteTxt", "bulwarkTxt", "arcaneTxt", "rangerTxt", "shadowTxt", "crownTxt" };
            for (int i = 0; i < 6; i++)
                _syTxts[i] = (GTextField)syScroll.GetChild(rowNames[i]);

            _preBench = (GComponent)View.GetChild("preBench");
            // 4U3 备战卡新形态（dump 实名）：role x = 容器（卡底 n15 + roleBox 装载器 +
            // eq1box/eq2box/eq3box 装备槽 + star 控制器[none one two three] + n9~n14 族图）
            _benchCards = new GComponent[BenchSlots];
            _benchRoleBoxes = new GLoader[BenchSlots];
            _benchEqSlots = new GButton[BenchSlots][];
            _benchEqLoaders = new GLoader[BenchSlots][];
            _benchStarCtrls = new Controller[BenchSlots];
            string[] eqSlotNames = { "eq1box", "eq2box", "eq3box" };
            for (int i = 0; i < BenchSlots; i++)
            {
                GComponent card = (GComponent)_preBench.GetChild("role" + (i + 1));
                _benchCards[i] = card;
                _benchRoleBoxes[i] = card != null ? card.GetChild("roleBox") as GLoader : null;
                _benchStarCtrls[i] = card != null ? card.GetController("star") : null;

                _benchEqSlots[i] = new GButton[Unit.EquipmentSlotCount];
                _benchEqLoaders[i] = new GLoader[Unit.EquipmentSlotCount];
                for (int j = 0; j < Unit.EquipmentSlotCount; j++)
                {
                    GButton eqSlot = card != null ? card.GetChild(eqSlotNames[j]) as GButton : null;
                    _benchEqSlots[i][j] = eqSlot;
                    if (eqSlot != null) _benchEqLoaders[i][j] = eqSlot.GetChild("eqLoader") as GLoader;
                }
            }

            // 背包 25 格（eq_View 下 eq1~eq25 = Item_eq 组件实例，各含 eqLoader）
            GComponent eqView = (GComponent)View.GetChild("eqView");
            _eqSlots = new GComponent[Inventory.Capacity];
            _eqLoaders = new GLoader[Inventory.Capacity];
            for (int i = 0; i < Inventory.Capacity; i++)
            {
                _eqSlots[i] = eqView != null ? eqView.GetChild("eq" + (i + 1)) as GComponent : null;
                _eqLoaders[i] = _eqSlots[i] != null ? _eqSlots[i].GetChild("eqLoader") as GLoader : null;
            }

            _hpTxt = (GTextField)((GComponent)View.GetChild("n30")).GetChild("n1");          // Health 组件实例
            _unsmithBtn = (GButton)View.GetChild("n31");                                    // Disassembler 组件实例
            _unsmithTxt = (GTextField)_unsmithBtn.GetChild("count");

            _trashLeft = View.GetChild("trashLeftBox") as GComponent;
            _trashRight = View.GetChild("trashRightBox") as GComponent;
            if (_trashLeft != null) _trashLeft.visible = false;    // 包内默认可见——覆写为初始隐藏（拖拽期才浮现）
            if (_trashRight != null) _trashRight.visible = false;

            _orebox = View.GetChild("orebox") as GComponent;
            _boardRef = View.GetChild("board") as GComponent;
        }

        // ─────────────────────── 事件接线（Bind 关面板自动摘） ───────────────────────

        private void BindEvents()
        {
            Bind<GoldChangedEvent>(e => { if (_goldTxt != null) _goldTxt.text = "X" + e.Gold; });
            Bind<XpChangedEvent>(e => RefreshEconomy());
            Bind<HpChangedEvent>(e => { if (_hpTxt != null) _hpTxt.text = e.Hp.ToString(); });
            Bind<SynergiesChangedEvent>(e => RefreshSynergies());
            Bind<InventoryChangedEvent>(e => RefreshInventory());
            Bind<RoundStartedEvent>(e => RefreshAll());
            Bind<PolicyPickedEvent>(e => RefreshEconomy());
            Bind<UnitAcquiredEvent>(e => RefreshBench());
            Bind<UnitSoldEvent>(e => RefreshBench());
            Bind<UnitMergedEvent>(e => RefreshBench());
            Bind<BenchChangedEvent>(e => RefreshBench());
            Bind<OreDroppedEvent>(e => RefreshOres());       // 战斗掉落入账（战→备转场后现势刷新）
            Bind<OreOpenedEvent>(e => RefreshOres());        // 捡走即刷新（占位矿移除）
        }

        private void HookInteractions()
        {
            _beginBtn.onClick.Add(() => _beginBattle());
            _expBtn.onClick.Add(() => _session()?.BuyXp());
            _shopBtn.onClick.Add(() => _panels.Open(PanelId.Shop));

            for (int i = 0; i < _benchCards.Length; i++)
            {
                int index = i;
                GComponent card = _benchCards[i];
                if (card == null) continue;

                // 拖拽挂 roleBox 装载器（拖的是卡内容——卡跟手走、容器留原地）；钩子挂固定 loader；
                // Lift 把卡借调到 GRoot 顶层（拖拽图标显示在最上层，松手 Drop 放回）
                GLoader roleBox = _benchRoleBoxes[i];
                if (roleBox != null)
                {
                    roleBox.onDragStart.Add(ctx =>
                    {
                        _dragOrigin = roleBox.xy;
                        _dragIndex = index;
                        FguiDragGhost.Lift(roleBox);
                        SetTrashVisible(true);   // 拖住棋子=卖出区浮现（用户拍板）
                    });
                    roleBox.onDragEnd.Add(ctx => OnBenchDragEnd(ctx, index, roleBox));
                }

                // 点装备槽 → 升级页（空槽隐藏，有装备才亮——不可达双保险）
                for (int j = 0; j < _benchEqSlots[i].Length; j++)
                {
                    int slot = j;
                    GButton eqSlot = _benchEqSlots[i][j];
                    if (eqSlot == null) continue;
                    eqSlot.onClick.Add(ctx => OnEquipSlotClicked(ctx, index, slot));
                }
            }

            // 背包装备格：点击=升级页（背包模式）；拖拽=穿戴（提层同款——图标浮到最上层）
            for (int i = 0; i < _eqSlots.Length; i++)
            {
                int index = i;
                GComponent slot = _eqSlots[i];
                if (slot == null) continue;
                slot.onClick.Add(ctx => OnInventorySlotClicked(index));
                slot.draggable = true;
                slot.onDragStart.Add(ctx => { _dragOrigin = slot.xy; _dragIndex = index; FguiDragGhost.Lift(slot); });
                slot.onDragEnd.Add(ctx => OnEquipmentDragEnd(ctx, index));
            }

            // 拆卸器拖到棋子身上 = 拆全部
            if (_unsmithBtn != null)
            {
                _unsmithBtn.draggable = true;
                _unsmithBtn.onDragStart.Add(ctx => { _dragOrigin = _unsmithBtn.xy; _dragIndex = -1; FguiDragGhost.Lift(_unsmithBtn); });
                _unsmithBtn.onDragEnd.Add(OnUnsmithDragEnd);
            }
        }

        /// <summary>点卡上装备槽：开该棋子的升级页并定位到该槽（StopPropagation 防冒泡到卡拖拽/点击）。</summary>
        private void OnEquipSlotClicked(EventContext ctx, int index, int slotIndex)
        {
            ctx.StopPropagation();
            GameSession s = _session();
            if (s == null || index >= s.Bench.Count) return;
            Unit u = s.Bench[index];
            if (u == null || slotIndex < 0 || slotIndex >= Unit.EquipmentSlotCount) return;
            if (u.EquipmentSlots[slotIndex] == null) return;
            _openEquipPanel(u.Id, slotIndex);
        }

        /// <summary>点背包装备格：开升级页·背包模式（4U3 用户拍板——eq_View 的 Item_eq 可直接升级）。</summary>
        private void OnInventorySlotClicked(int index)
        {
            GameSession s = _session();
            if (s == null || index >= s.Inventory.Items.Count) return;
            if (s.Inventory.Items[index] == null) return;
            _openInventoryEquip(index);
        }

        /// <summary>备战卡拖拽松手：卡内容归位 → 落点判定（卖出区=Sell / 互拖卡=SwapBenchSlots /
        /// 棋盘玩家半场空格=PlaceOnBoard / 其余=拒绝）。坐标口径：Stage 坐标（左上原点 y 向下），
        /// 卡界内判定 GlobalToLocal；棋盘格判定走注入的 DropCell（48 格矩形——零数学假设）。</summary>
        private void OnBenchDragEnd(EventContext ctx, int index, GLoader roleBox)
        {
            FguiDragGhost.Drop(roleBox, _dragOrigin);   // 先放回原层归位（成功路径由事件重刷）
            _dragIndex = -1;
            SetTrashVisible(false);

            GameSession s = _session();
            if (s == null) return;
            var bench = s.Bench;
            if (index >= bench.Count) return;   // 空卡拖不动（SwapBenchSlots 也会拒，双保险）

            Vector2 p = ctx.inputEvent.position;

            // ① 卖出区
            if (IsPointerOverTrash(p))
            {
                s.Sell(bench[index].Id);
                return;
            }

            // ② 互拖换位（命中另一张卡容器）
            for (int j = 0; j < _benchCards.Length; j++)
            {
                if (j == index) continue;
                GComponent other = _benchCards[j];
                if (other == null) continue;
                Vector2 local = other.GlobalToLocal(p);
                if (local.x < 0f || local.y < 0f || local.x > other.width || local.y > other.height) continue;
                s.SwapBenchSlots(index, j);
                return;
            }

            // ③ 拖到棋盘玩家半场空格 = 上场（BoardCardView 的 48 格矩形判定）
            if (_boardDropCell != null)
            {
                Pos? cell = _boardDropCell(p);
                if (cell != null && cell.Value.X < GameConst.BoardWidth / 2)
                    s.PlaceOnBoard(bench[index].Id, cell.Value);
            }
        }

        /// <summary>背包装备格拖拽松手：找落点棋子（先备战卡、后场上卡）→ 穿进第一空槽。</summary>
        private void OnEquipmentDragEnd(EventContext ctx, int slotIndex)
        {
            GComponent slot = slotIndex >= 0 && slotIndex < _eqSlots.Length ? _eqSlots[slotIndex] : null;
            FguiDragGhost.Drop(slot, _dragOrigin);   // 格子归位（穿戴成功后图标由事件刷新移除）
            _dragIndex = -1;

            GameSession s = _session();
            if (s == null) return;
            if (slotIndex < 0 || slotIndex >= s.Inventory.Items.Count) return;   // 空格拖不动

            Unit target = DropTargetUnit(ctx.inputEvent.position);
            if (target == null) return;
            EquipmentInstance item = s.Inventory.Items[slotIndex];
            int firstEmpty = FirstEmptySlot(target);
            if (firstEmpty < 0) return;
            s.Equip(target.Id, firstEmpty, item.InstanceId);
        }

        /// <summary>拆卸器拖拽松手：找落点棋子 → 拆【全部】装备（每件耗 1 拆卸器，不足/背包满时停）。</summary>
        private void OnUnsmithDragEnd(EventContext ctx)
        {
            FguiDragGhost.Drop(_unsmithBtn, _dragOrigin);
            _dragIndex = -1;

            GameSession s = _session();
            if (s == null) return;

            Unit target = DropTargetUnit(ctx.inputEvent.position);
            if (target == null) return;
            while (true)
            {
                int occupied = FirstOccupiedSlot(target);
                if (occupied < 0 || !s.Unequip(target.Id, occupied)) break;
            }
        }

        /// <summary>拖拽落点找棋子：先扫备战卡界内（卡有人才算），后扫场上卡（注入的 CardAt）。</summary>
        private Unit DropTargetUnit(Vector2 stagePos)
        {
            GameSession s = _session();
            if (s == null) return null;

            for (int j = 0; j < _benchCards.Length; j++)
            {
                GComponent other = _benchCards[j];
                if (other == null) continue;
                Vector2 local = other.GlobalToLocal(stagePos);
                if (local.x < 0f || local.y < 0f || local.x > other.width || local.y > other.height) continue;
                return j < s.Bench.Count ? s.Bench[j] : null;   // 空卡不算目标
            }

            return _boardCardAt != null ? _boardCardAt(stagePos) : null;
        }

        // ─────────────────────── 卖出区 / 备战区 / 显隐协议（BoardCardView 经 BattleRoot 注入使用） ───────────────────────

        /// <summary>卖出区界内判定（Stage 坐标；两个 trashBox 任一命中即真）。</summary>
        public bool IsPointerOverTrash(Vector2 stagePos)
        {
            return IsInside(_trashLeft, stagePos) || IsInside(_trashRight, stagePos);
        }

        /// <summary>备战区界内判定（场上卡拖回备战席=下场的落点检查）。</summary>
        public bool IsPointerOverBench(Vector2 stagePos)
        {
            return IsInside(_preBench, stagePos);
        }

        /// <summary>卖出区显隐（拖住棋子时浮现；松手隐藏。空引用静默——包未提供时卖出功能自然缺席）。
        /// 包内实况（dump 2026-11-26）：trash 盒 =「外层容器 + 同名内层 GGraph（真正的图）」双层结构，
        /// 内层默认 v=False——只翻外层时内层仍隐着（用户实测「拖住棋子卖出区不浮现」的根因）——两层一起翻。</summary>
        public void SetTrashVisible(bool visible)
        {
            ApplyTrashVisibility(_trashLeft, visible);
            ApplyTrashVisibility(_trashRight, visible);
        }

        private static void ApplyTrashVisibility(GComponent box, bool visible)
        {
            if (box == null) return;
            box.visible = visible;
            GObject inner = box.GetChild(box.name);   // 内层图与外层容器同名（包内 dump 实名）
            if (inner != null) inner.visible = visible;
        }

        private static bool IsInside(GComponent comp, Vector2 stagePos)
        {
            if (comp == null) return false;
            Vector2 local = comp.GlobalToLocal(stagePos);
            return local.x >= 0f && local.y >= 0f && local.x <= comp.width && local.y <= comp.height;
        }

        /// <summary>战斗期视觉切换（BattleRoot 驱动：开战隐藏备战组、战→备转场恢复）。
        /// 备战组=BKClip/board/preBench/eqView/orebox/trashBox/beginBtn/expBtn/shopBtn/n31；
        /// 常驻组=回合节点/羁绊/血量/n29（战斗期信息展示保留）。</summary>
        public void SetPhaseVisual(bool prepVisible)
        {
            if (prepVisible) ApplyFullscreenBackdrop();   // 战→备揭幕前重铺（窗口尺寸变化的兜底）
            void Set(GObject g, bool v) { if (g != null) g.visible = v; }
            Set(View.GetChild("BKClip"), prepVisible);
            Set(View.GetChild("board"), prepVisible);
            Set(_preBench, prepVisible);
            Set(View.GetChild("eqView"), prepVisible);
            Set(_orebox, prepVisible);
            Set(_trashLeft, false);   // trashBox 只在拖拽期显示——相位切换一律收起
            Set(_trashRight, false);
            Set(_beginBtn, prepVisible);
            Set(_expBtn, prepVisible);
            Set(_shopBtn, prepVisible);
            Set(_unsmithBtn, prepVisible);
        }

        /// <summary>备战底图铺满（4U3 修复 2026-11-26 用户反馈「没适应屏幕分辨率，右边看见场景」）：
        /// BKClip 是包内 1920x1080 定尺寸 GMovieClip，Game 视图宽高比非 16:9 时 UIContentScaler 的
        /// MatchWidthOrHeight 会把 GRoot 拉到 2118x1080 一类——固定尺寸底图右侧露 198px 的 3D 战台。
        /// LoadingPanel 同款口径：View + BKClip 拉到 GRoot 实际大小；子件坐标一律不动（玩家版式保持
        /// 设计态，露出的只是拉伸的底图边缘）。</summary>
        private void ApplyFullscreenBackdrop()
        {
            if (View == null) return;
            View.SetXY(0f, 0f);
            View.SetSize(GRoot.inst.width, GRoot.inst.height);
            GObject bk = View.GetChild("BKClip");
            if (bk != null) bk.SetSize(GRoot.inst.width, GRoot.inst.height);
        }

        // ─────────────────────── 刷新（全部从会话现势拉——事件只当"该刷了"的信号） ───────────────────────

        private void RefreshAll()
        {
            RefreshEconomy();
            RefreshHp();
            RefreshNodes();
            RefreshSynergies();
            RefreshBench();
            RefreshInventory();
            RefreshOres();
        }

        private void RefreshEconomy()
        {
            GameSession s = _session();
            if (s == null) return;
            Economy eco = s.Eco;
            if (_goldTxt != null) _goldTxt.text = "X" + eco.Gold;
            if (_levelTxt != null) _levelTxt.text = "LV : " + eco.Level + "\n";   // 保留包内文本的行尾换行（版式）
            if (_priceTxt != null) _priceTxt.text = "-" + eco.CurrentXpCost;
            if (_expTxt != null && _expBar != null)
            {
                if (eco.Level >= Economy.MaxLevel)
                {
                    _expTxt.text = "MAX";         // 满级：经验丢弃静默（Economy 语义），显示钉满
                    _expBar.fillAmount = 1f;
                }
                else
                {
                    int span = eco.XpProgress + eco.XpToNextLevel;   // 级内跨度 = 已攒 + 距下一级
                    _expTxt.text = eco.XpProgress + " / " + span;
                    _expBar.fillAmount = span > 0 ? (float)eco.XpProgress / span : 0f;
                }
            }
        }

        private void RefreshHp()
        {
            GameSession s = _session();
            if (s != null && _hpTxt != null) _hpTxt.text = s.PlayerHp.ToString();
        }

        private void RefreshNodes()
        {
            GameSession s = _session();
            if (s == null) return;
            int round = s.Round;
            for (int i = 0; i < _nodes.Length; i++)
                if (_nodes[i] != null)
                    _nodes[i].visible = (i + 1) == round;
        }

        private void RefreshSynergies()
        {
            GameSession s = _session();
            if (s == null) return;
            var snapshot = s.Synergies;
            for (int i = 0; i < _syTxts.Length; i++)
            {
                GTextField txt = _syTxts[i];
                if (txt == null) continue;
                int count = 0, tier = -1;
                if (snapshot != null)
                {
                    foreach (SynergyInfo info in snapshot)
                        if ((int)info.SynergyId == i + 1) { count = info.Count; tier = info.TierIndex; break; }
                }
                txt.text = UiCatalog.FactionName((SynergyId)(i + 1)) + "X" + count;
                txt.color = tier < 0 ? SynergyColorInactive
                    : tier == 0 ? SynergyColorTier0
                    : tier == 1 ? SynergyColorTier1
                    : SynergyColorTier2;
            }
        }

        private void RefreshBench()
        {
            GameSession s = _session();
            if (s == null) return;
            var bench = s.Bench;
            for (int i = 0; i < _benchCards.Length; i++)
            {
                GComponent card = _benchCards[i];
                if (card == null) continue;
                Unit u = i < bench.Count ? bench[i] : null;

                // 卡内容：roleBox 装载 Item_MainRole（url 制——拖曳即更新 url）；装上后刷内容
                GLoader roleBox = _benchRoleBoxes[i];
                if (roleBox != null)
                {
                    roleBox.url = u != null ? UiCatalog.MainRoleUrl : null;
                    roleBox.draggable = u != null;   // 有棋子的卡可拖（钩子挂固定 loader）
                    if (u != null) FillRoleCardContent(roleBox.component, u);
                }

                // 星级：卡根 star 控制器翻页（页序 none/one/two/three——selectedIndex=星数，无棋子=0）
                if (_benchStarCtrls[i] != null)
                    _benchStarCtrls[i].selectedIndex = u != null ? u.Star : 0;

                // 装备槽（eq1box/eq2box/eq3box）：有装备才显示
                for (int j = 0; j < _benchEqSlots[i].Length; j++)
                {
                    GButton eqSlot = _benchEqSlots[i][j];
                    if (eqSlot == null) continue;
                    EquipmentInstance gear = u != null ? u.EquipmentSlots[j] : null;
                    eqSlot.visible = gear != null;
                    if (_benchEqLoaders[i][j] != null)
                        _benchEqLoaders[i][j].url = gear != null ? UiCatalog.EquipmentIconUrl(gear.DefId) : null;
                }
            }
        }

        private static void FillRoleCardContent(GComponent card, Unit u)
        {
            if (card == null) return;
            GLoader portrait = card.GetChild("n1") as GLoader;
            if (portrait != null) portrait.url = UiCatalog.PortraitUrl(u.CharId);
            GTextField nameTxt = card.GetChild("nameTxt") as GTextField;
            if (nameTxt != null)
            {
                CharacterDef def = GameTables.Default.Characters.Get(u.CharId);
                nameTxt.text = def.Id != 0 ? def.DisplayName : "";
            }
        }

        private void RefreshInventory()
        {
            GameSession s = _session();
            if (s == null) return;
            if (_unsmithTxt != null) _unsmithTxt.text = s.UnsmithToolCount.ToString();

            // 背包 25 格（4U3 修复 2026-11-26 用户反馈「开局没给我装备」根因：包内格默认 v=False
            // ——空格隐藏制，与备战卡装备槽同口径；此前代码只设 url 不翻显隐，背包永远全隐）。
            // 有件=格+图标都亮；无件=格隐藏（eqLoader 空 url 兜底）。
            var items = s.Inventory.Items;
            for (int i = 0; i < _eqSlots.Length; i++)
            {
                EquipmentInstance item = i < items.Count ? items[i] : null;
                if (_eqSlots[i] != null) _eqSlots[i].visible = item != null;
                if (_eqLoaders[i] != null)
                    _eqLoaders[i].url = item != null ? UiCatalog.EquipmentIconUrl(item.DefId) : null;
            }
        }

        /// <summary>晶矿区刷新：OresOnGround 现势 → 占位色块（三档色）横排；点击=PickOre。
        /// 矿 3D 素材（"冒出"动画）待用户给——本批占位先行（数据链+点击链全通）。</summary>
        private void RefreshOres()
        {
            for (int i = 0; i < _oreNodes.Count; i++) _oreNodes[i].Dispose();
            _oreNodes.Clear();

            GameSession s = _session();
            if (s == null || _orebox == null) return;

            int n = 0;
            foreach (OreDrop ore in s.OresOnGround)
            {
                var block = new GComponent();
                block.SetSize(100f, 80f);
                _orebox.AddChild(block);
                block.SetXY(12f + (n % 4) * 115f, 20f + (n / 4) * 95f);

                Color c = ore.Tier <= 1 ? OreTier1 : ore.Tier == 2 ? OreTier2 : OreTier3;
                var bg = new GGraph();
                bg.SetSize(100f, 80f);
                bg.DrawRect(100f, 80f, 2, c, new Color(0.1f, 0.1f, 0.12f, 0.9f));
                block.AddChild(bg);

                var label = new GTextField();
                label.SetSize(100f, 30f);
                label.SetXY(0f, 25f);
                TextFormat fmt = label.textFormat;
                fmt.size = 22;
                fmt.color = Color.white;
                label.textFormat = fmt;
                label.text = "矿 T" + ore.Tier;
                block.AddChild(label);

                int oreId = ore.Id;
                block.onClick.Add(() => _session()?.PickOre(oreId));
                _oreNodes.Add(block);
                n++;
            }
        }

        /// <summary>第一空槽（穿戴目标槽）；无空槽 = -1。</summary>
        private static int FirstEmptySlot(Unit u)
        {
            for (int i = 0; i < Unit.EquipmentSlotCount; i++)
                if (u.EquipmentSlots[i] == null) return i;
            return -1;
        }

        /// <summary>第一占用槽（拆卸器卸下目标槽）；无装备 = -1。</summary>
        private static int FirstOccupiedSlot(Unit u)
        {
            for (int i = 0; i < Unit.EquipmentSlotCount; i++)
                if (u.EquipmentSlots[i] != null) return i;
            return -1;
        }
    }
}
