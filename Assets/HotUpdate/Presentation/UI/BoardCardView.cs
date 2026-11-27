using System;
using System.Collections.Generic;
using AutoChess.Game;
using FairyGUI;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>备战期棋盘上的棋子显示（2026-11-21 用户 loader 制拍板）：PrepPanel 的 board 容器
    /// 里有 48 个格子组件（board1~board48），每格含 roleBox 装载器——装载 Item_MainRole 组件
    /// 即为该格棋子（卡含立绘/名字），【拖曳 = 更新装载器的 url】。
    ///
    /// 格序映射（dump 实测 48 格坐标钉死；2026-11-27 修正行序）：board1~8 = 视觉底行（y=499）
    /// = 逻辑行 0；board41~48 = 视觉顶行（y=0）= 逻辑行 5。即 board_k → Pos(col=(k-1)%8, row=(k-1)/8)。
    /// 为什么行 0 在底：3D 战台的 Cell_0_x 在 z=-5、Cell_5_x 在 z=+5，主相机在 z=-15.5 ——
    /// 逻辑行 0 离相机最近 = 屏幕最下。旧版按「行 5 在底」映射，备战 2D 盘与战斗 3D 盘上下镜像
    /// （用户 2026-11-27 实抓：备战 (1,2) 的角色进了战斗站在 (1,4) 那一排）。
    /// 落点判定不做网格数学（行起点 499/399/…非整百，手算易错）——48 格矩形逐格 GlobalToLocal
    /// （微秒级），与 CardAt 同款零假设。
    ///
    /// 交互（全 FGUI——场景射线退役）：
    ///  · 拖拽：拖的是格上的 roleBox（loader 本体）——卡跟手走、格框留原地；拖拽钩子挂固定 loader
    ///    （loader 不随 url 重建，只有 content 重建），onDragStart 动态读「当时格上是谁」；
    ///    空格 loader 关 draggable（拖不动）。
    ///  · 落点判定：卖出区（=Sell）/ 备战区（=TakeOffBoard）/ 玩家半场空格（=MoveOnBoard）/ 其余=弹回。
    ///  · 点选卡 = 选中（selectUnit→头顶信息卡）；场上卡无装备槽——场上棋子装备升级入口暂缺（报告已点名）。
    /// 刷新制：名册事件全量重建（RoundStarted/Placed/Moved/Removed/Merged/BenchChanged/UnitSold）+
    /// 战→备转场显式 Rebuild（结算期事件不满足 Phase 条件——转场是唯一恢复入口）。
    /// UnitSold 必须订阅（2026-11-27 修复「场上卖掉后卡还留着」）：BoardData.Remove 是在
    /// _playerBoard 摘人【之前】发 UnitRemovedEvent 的中途事件，此刻按名册重建会把卖掉的人画回去；
    /// Sell 末尾的 UnitSoldEvent 才是名册终值（同 BenchChanged 的会话级事实口径）。</summary>
    public sealed class BoardCardView
    {
        private const int BoardCols = GameConst.BoardWidth;     // 8
        private const int BoardRows = GameConst.BoardHeight;    // 6
        private const int CellCount = BoardCols * BoardRows;    // 48
        private const float CellSize = 100f;                    // dump 实测格 100x100

        private readonly Func<GameSession> _session;
        private readonly Action<int> _selectUnit;
        private Func<Vector2, bool> _isPointerOverBench;        // 后注入（SetProbes）
        private Func<Vector2, bool> _isPointerOverTrash;
        private Action<bool> _setTrashVisible;
        private readonly GComponent _board;                     // PrepPanel 的 board 容器
        private readonly GLoader[] _cells = new GLoader[CellCount];

        // 事件处理器字段（挂摘同源——4U2 纪律）
        private Action<RoundStartedEvent> _onRoundStarted;
        private Action<UnitPlacedEvent> _onPlaced;
        private Action<UnitMovedEvent> _onMoved;
        private Action<UnitRemovedEvent> _onRemoved;
        private Action<UnitMergedEvent> _onMerged;
        private Action<BenchChangedEvent> _onBench;
        private Action<UnitSoldEvent> _onSold;

        /// <summary>装配（BattleRoot 调）：board 容器从 PrepHudPanel 视图注入（PrepPanel 的子件）。</summary>
        public BoardCardView(UiEventBridge bridge, Func<GameSession> session, GComponent board,
            Action<int> selectUnit)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _board = board ?? throw new ArgumentNullException(nameof(board));
            _selectUnit = selectUnit ?? throw new ArgumentNullException(nameof(selectUnit));

            GrabCells();

            _onRoundStarted = e => Rebuild();
            _onPlaced = e => Rebuild();
            _onMoved = e => Rebuild();
            _onRemoved = e => Rebuild();
            _onMerged = e => Rebuild();
            _onBench = e => Rebuild();
            _onSold = e => Rebuild();
            bridge.Subscribe(_onRoundStarted);
            bridge.Subscribe(_onPlaced);
            bridge.Subscribe(_onMoved);
            bridge.Subscribe(_onRemoved);
            bridge.Subscribe(_onMerged);
            bridge.Subscribe(_onBench);
            bridge.Subscribe(_onSold);

            Rebuild();   // 装配即建（Bind 晚于 StartRun 的既有事件——按现势主动补建）
        }

        /// <summary>订阅摘除（BattleRoot 销毁时调）。</summary>
        public void Unbind(UiEventBridge bridge)
        {
            bridge.Unsubscribe(_onRoundStarted);
            bridge.Unsubscribe(_onPlaced);
            bridge.Unsubscribe(_onMoved);
            bridge.Unsubscribe(_onRemoved);
            bridge.Unsubscribe(_onMerged);
            bridge.Unsubscribe(_onBench);
            bridge.Unsubscribe(_onSold);
        }

        /// <summary>后注入备战区/卖出区判定口与卖出区显隐口（HUD 装配晚于本类——BattleRoot 补挂）。</summary>
        public void SetProbes(Func<Vector2, bool> benchProbe, Func<Vector2, bool> trashProbe, Action<bool> trashVisible)
        {
            _isPointerOverBench = benchProbe;
            _isPointerOverTrash = trashProbe;
            _setTrashVisible = trashVisible;
        }

        /// <summary>开战让位：全部格 loader 清空（url=null 即卸载卡+关拖拽）。</summary>
        public void Clear()
        {
            for (int i = 0; i < CellCount; i++)
            {
                GLoader loader = _cells[i];
                if (loader == null) continue;
                loader.url = null;
                loader.draggable = false;
            }
        }

        /// <summary>战→备转场期间调：恢复按钮卡摆放（结算期事件流不满足进备战条件——转场是恢复入口）。</summary>
        public void Rebuild()
        {
            Clear();

            GameSession s = _session();
            if (s == null) return;

            foreach (Unit u in s.PlayerBoard)
            {
                int index = CellIndexOf(u.Pos);
                if (index < 0) continue;
                GLoader loader = _cells[index];
                if (loader == null) continue;
                loader.url = UiCatalog.MainRoleUrl;
                loader.draggable = true;    // 有棋子的格可拖（钩子在 GrabCells 已挂——动态读当时格上是谁）
                FillCardContent(loader.component, u);
            }
        }

        /// <summary>拖拽落点找场上棋子（背包装备/拆卸器拖到场上棋子=拖到卡上）——返回该单位，无=null。
        /// 判定框比格放宽 25px（Item_MainRole 150x170 溢出 100x100 格的显示区）。</summary>
        public Unit CardAt(Vector2 stagePos)
        {
            GameSession s = _session();
            if (s == null) return null;
            foreach (Unit u in s.PlayerBoard)
            {
                int index = CellIndexOf(u.Pos);
                if (index < 0) continue;
                GLoader loader = _cells[index];
                if (loader == null || string.IsNullOrEmpty(loader.url)) continue;
                Vector2 local = loader.GlobalToLocal(stagePos);
                if (local.x >= -25f && local.y >= -25f && local.x <= CellSize + 25f && local.y <= CellSize + 25f)
                    return u;
            }
            return null;
        }

        /// <summary>场上卡顶缘中点（GRoot 本地坐标）——UnitInfoCardHover 的锚点；无卡=null。</summary>
        public Vector2? CardTopCenter(int unitId)
        {
            GameSession s = _session();
            if (s == null) return null;
            foreach (Unit u in s.PlayerBoard)
            {
                if (u.Id != unitId) continue;
                int index = CellIndexOf(u.Pos);
                if (index < 0) return null;
                GLoader loader = _cells[index];
                if (loader == null || string.IsNullOrEmpty(loader.url)) return null;
                Vector2 top = loader.LocalToGlobal(new Vector2(CellSize * 0.5f, 0f));
                return GRoot.inst.GlobalToLocal(top);
            }
            return null;
        }

        // ─────────────────────── 内部 ───────────────────────

        private void GrabCells()
        {
            for (int i = 0; i < CellCount; i++)
            {
                GComponent cell = _board.GetChild("board" + (i + 1)) as GComponent;
                GLoader loader = cell != null ? cell.GetChild("roleBox") as GLoader : null;
                _cells[i] = loader;
                if (loader == null) continue;

                // 拖拽钩子挂固定 loader（loader 不随 url 重建）；空格 draggable=false（Rebuild 控制）
                // 点选：点格上棋子=选中（空格忽略——loader 无内容仍会收到点击，动态判格子上有谁）
                int cellIndex = i;
                Vector2 origin = default;
                loader.onClick.Add(() =>
                {
                    int uid = UnitAtCell(cellIndex);
                    if (uid > 0) _selectUnit(uid);
                });
                loader.onDragStart.Add(ctx =>
                {
                    int uid = UnitAtCell(cellIndex);
                    if (uid <= 0) return;
                    origin = loader.xy;
                    FguiDragGhost.Lift(loader);   // 拖拽图标借调到 GRoot 顶层（显示在最上层——2026-11-26 用户反馈）
                    _setTrashVisible?.Invoke(true);   // 拖住棋子=卖出区浮现（用户拍板）
                    _selectUnit(uid);
                });
                loader.onDragEnd.Add(ctx =>
                {
                    _setTrashVisible?.Invoke(false);
                    OnCardDragEnd(ctx, loader, UnitAtCell(cellIndex), origin, cellIndex);
                });
            }
        }

        private static void FillCardContent(GComponent card, Unit u)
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

        /// <summary>Pos → 格序下标（board_k → Pos(col=(k-1)%8, row=(k-1)/8) 的反查；越界=-1）。
        /// 行 0 = 视觉底行 = 3D 相机最近侧（见类注释的行序说明）。</summary>
        private static int CellIndexOf(Pos cell)
        {
            if (cell.X < 0 || cell.X >= BoardCols || cell.Y < 0 || cell.Y >= BoardRows) return -1;
            return cell.X + cell.Y * BoardCols;
        }

        /// <summary>指针落点 → 格（48 格矩形逐格判定——零网格数学假设）。
        /// 公开口：PrepHudPanel 拖备战卡上场的落格判定（SetBoardRefs 注入）。</summary>
        public Pos? DropCell(Vector2 stagePos)
        {
            for (int i = 0; i < CellCount; i++)
            {
                GLoader loader = _cells[i];
                if (loader == null) continue;
                Vector2 local = loader.GlobalToLocal(stagePos);
                if (local.x >= 0f && local.y >= 0f && local.x < CellSize && local.y < CellSize)
                {
                    int row = i / BoardCols;     // 行 0 = 视觉底行（与 CellIndexOf 互逆）
                    int col = i % BoardCols;
                    return new Pos(col, row);
                }
            }
            return null;
        }

        private int UnitAtCell(int cellIndex)
        {
            GameSession s = _session();
            if (s == null) return 0;
            foreach (Unit u in s.PlayerBoard)
                if (CellIndexOf(u.Pos) == cellIndex) return u.Id;
            return 0;
        }

        private void OnCardDragEnd(EventContext ctx, GLoader loader, int unitId, Vector2 origin, int cellIndex)
        {
            // 先统一归位放回原层（4U3 修复：此前成功路径不还 loader.xy——旧格 loader 拖到哪就停在哪，
            // 该格下次被占用时卡会渲染在错位坐标上；Drop 同时完成提层归还，成功路径内容随后由事件重刷）
            FguiDragGhost.Drop(loader, origin);

            GameSession s = _session();
            if (s == null || unitId <= 0) return;
            Unit u = null;
            foreach (Unit c in s.PlayerBoard) if (c.Id == unitId) { u = c; break; }
            if (u == null) return;

            Vector2 p = ctx.inputEvent.position;

            // ① 卖出区 = 售卖（Sell 名册全找——场上/备战棋子同口）
            if (_isPointerOverTrash != null && _isPointerOverTrash(p))
            {
                s.Sell(unitId);
                return;   // 成败都由名册事件重建
            }

            // ② 备战区 = 下场
            if (_isPointerOverBench != null && _isPointerOverBench(p))
            {
                s.TakeOffBoard(unitId);
                return;
            }

            // ③ 玩家半场空格（≠原格）= 挪位
            Pos? cell = DropCell(p);
            if (cell != null && cell.Value.X < GameConst.BoardWidth / 2 && cell.Value != u.Pos)
            {
                bool empty = true;
                foreach (Unit c in s.PlayerBoard)
                    if (c.Id != unitId && c.Pos == cell.Value) { empty = false; break; }
                if (empty && s.MoveOnBoard(unitId, cell.Value)) return;
            }

            // ④ 其余（敌方半场/占格/画布外）= 拒绝——顶部已统一归位弹回
        }
    }
}
