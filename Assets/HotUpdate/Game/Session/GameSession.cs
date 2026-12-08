using System;
using System.Collections.Generic;

namespace AutoChess.Game
{
    /// <summary>一局游戏的流程相位——状态机的全部状态。非法转移一律纯拒绝（返回 false、四不动）。</summary>
    public enum GamePhase
    {
        /// <summary>构造后、StartRun 前：一切玩法操作拒绝。</summary>
        PreRun,
        /// <summary>备战期：买/卖/刷/买经验/上下场/摆位/捡矿/选策略开放（阶段2 玩法入口全量）。</summary>
        Prep,
        /// <summary>战斗中：全部备战期操作拒绝；结算等表现层排空闸门回调（#23）。</summary>
        Battle,
        /// <summary>战斗已分晓、结算已入账，等 StartPrep 进下一回合（终局时被 RunOver 直接跳过）。</summary>
        Settlement,
        /// <summary>终局：血尽或赢下 R14；一切推进与操作拒绝。</summary>
        RunOver,
    }

    /// <summary>终局评级（9.3：胜 ≥50 血 S / ≥25 A / 其余 B / 未通关 C，纯函数 RateRun 判定）。</summary>
    public enum RunRating
    {
        /// <summary>未通关（血尽，含 Boss 败清零）。</summary>
        C,
        /// <summary>通关但血量 &lt; 25。</summary>
        B,
        /// <summary>通关且血量 25~49。</summary>
        A,
        /// <summary>通关且血量 ≥ 50。</summary>
        S,
    }

    /// <summary>
    /// GameSession：一局自走棋的组合根（回合状态机 + 全系统接线）。
    /// 名册分三份：Bench（备战席）/ PlayerBoard（我方战场人员）/ EnemyRoster（敌方名册）。
    /// BoardData 仍是格子占用的唯一权威；三份名单只负责成员归属，不另立占位规则。
    ///
    /// 状态机（9.2）：
    ///   PreRun --StartRun--> Prep(R1) --StartBattle--> Battle --SettleBattle--> Settlement --StartPrep--> Prep(R+1)
    ///   Settle 终局判定（血尽 / 赢下 R14）→ RunOver（终态）
    ///
    /// #23（2026-10-19 决策，批次5 落实）：结算触发点不是"订阅 BattleEndedEvent"——
    /// 预演器一口气跑完整场、结果压住不放，结算/进备战不许早于画面见玩家。
    /// SettleBattle() 就是那个"排空闸门回调"：阶段4 表现层排空后调它；批次5 由测试/驱动器调。
    /// 战斗结果不另记账——结算瞬间直接读 Combat.PlayerWon / TickCount（查棋盘现算，无隐藏状态）。
    ///
    /// 拒绝矩阵纪律：每个公开方法先枚举全部拒绝条件再动手；失败 = 纯拒绝
    /// （状态不动、钱不扣、池不动、事件不发）。驱动与实现分离的"失败必须沉默"在这里兑现。
    /// </summary>
    public sealed class GameSession
    {
        // ── 常量（9.2；数值锚点全部引用各系统的单一真源）──

        /// <summary>回合总数（#20：14 回合闭环；R15 隐藏 Boss 仅设计预留不进排期）。</summary>
        public const int TotalRounds = 14;

        /// <summary>开局金币 = 3（#21④；单一真源在 Economy）。</summary>
        public const int StartGold = Economy.DefaultStartGold;

        /// <summary>开局血量 = 100（也是血量上限：Boss 限时回血封顶 100）。</summary>
        public const int StartHp = 100;

        /// <summary>备战席容量（D2-8，2026-10-27 拍板 9，金铲铲口径；满员买入纯拒绝、先于扣钱）。</summary>
        public const int BenchCapacity = 9;

        /// <summary>Boss 限时击杀线（#21⑨：90 秒 × 30 步 = 2700 步，超时获胜只回 10 血）。</summary>
        public const int BossTimeLimitTicks = 90 * GameConst.TicksPerSecond;

        /// <summary>Boss 限时击杀的回血量（#21⑨）。</summary>
        public const int BossHealFast = 35;
        public const int BossHealSlow = 10;

        /// <summary>惨胜扣血系数（4Z-2 方案B，2026-12-08 用户拍板 A+B 叠加）：胜利也按我方阵亡棋子数扣血，
        /// 每阵亡 1 个扣 N 血——让"血量"承载战损、造出 S/A/B 评级梯度（方案A 纯敌人数值只能造 S/C 两极）。
        /// 奖励关豁免（福利谷底）；保底 1 血（惨胜不直接致死）；免死金牌只挡战败惩罚不挡战损。
        /// 系数=压测校准项（X=2 全 S、X=4 出 A 档但 S 仍 83~94%，上调使血量分布充分跨过 S/A/B 线）。</summary>
        public const int PyrrhicHpPerDeath = 6;

        /// <summary>开局拆卸器数（2026-10-29 拍板：送 2 个；掉落来源 = 晶矿/策略，批次6 接入）。</summary>
        public const int StartUnsmithTools = 2;

        private readonly EventBus _bus;
        private readonly GameRandom _random;      // 会话级随机源（商店/战斗种子/晶矿/策略共用一条流）
        private readonly GameTables _tables;
        private readonly BoardData _board;
        private readonly Economy _eco;
        private readonly ShopPool _pool;
        private readonly ShopSystem _shop;
        private readonly SynergySystem _synergy;
        private readonly IdAllocator _ids;
        private EventBus _battleBus;   // 非空 = 本场战斗事件走独立总线（#23① 预演隔离，批次A）；SettleBattle 归还时清空

        // ── 三份名册（2026-10-27 拍板：不再混存双方单位）──
        private readonly List<Unit> _bench = new List<Unit>();         // 备战席：玩家侧且不在场
        private readonly List<Unit> _playerBoard = new List<Unit>();   // 我方战场人员
        private readonly List<Unit> _enemyRoster = new List<Unit>();   // 敌方名册：每场生成、EnterPrep 整体退场

        // 羁绊重算的临时输入（PlayerBoard + Bench）：只用于"按源摘账"，不是第四份名册；
        // SynergySystem 挂账时只取棋盘上的玩家单位（备战席不享受，2026-10-27 拍板）。
        private readonly List<Unit> _synergyInput = new List<Unit>();

        private List<Unit> _lastBattleUnits;                       // 上一场参战者快照（EnterPrep 按摆位回放他们）
        private readonly Dictionary<int, Pos> _lastBattlePrepPos = new Dictionary<int, Pos>();   // 上一场开战瞬间的备战摆位（EnterPrep 回放用——战斗走位是战时位移，不改玩家的布阵意图；2026-11-26 用户拍板）
        private CombatSystem _combat;                             // 每场一个（StartBattle 重建；Settlement 后仍可读，供战绩/断言）

        private int _eliteClears;                                  // 已通关精英关数（#21① 段位：0~2）
        private bool _policyDue;                                   // 奖励关胜利记账（批次7 策略弹选消费）

        // ── 晶矿（批次6）：掉落记账 + 场上掉落物 ──
        private readonly Dictionary<int, int> _oreTierByUnitId = new Dictionary<int, int>(); // 本场记账：敌方 unitId → 挡位（只记 OreTier>0 的怪；档位=开战时会话随机抽 1~3，2026-11-06 拍板；每场 SpawnEncounter 重建。注意：阶段5 战前快照必须含本账本——档位已不来自编成表，重演/续玩恢复离不开它）
        private readonly List<OreDrop> _oresOnGround = new List<OreDrop>();   // 场上掉落物：只增不减，唯一出口 PickOre（战败已掉的矿照样留，#17⑧）

        // ── 策略（批次7）：候选 / 已选 / 实例留存（2026-10-27 拍板：修饰器只挂场上，重算制） ──
        private readonly List<int> _policyCandidates = new List<int>();   // 待选候选（弹选后存在、选定即消费清空——门禁逼玩家选完）
        private readonly List<int> _ownedPolicyIds = new List<int>();     // 已选策略 Id（已选不再进候选，#18⑤；战绩页"已选策略"数据源）
        private int _policyInstanceSeq;                                    // 实例序号：每次 PickPolicy 递增 → SourceId = StrategyBase + 序号（一条策略一个章）
        private readonly List<(int SourceId, StatModifier[] Mods)> _activePolicyMods = new List<(int, StatModifier[])>();      // 已选策略的修饰器实例（重算制的重挂数据源）
        private readonly List<(int SourceId, int HpLoss)> _activePolicyHpCosts = new List<(int, int)>();                        // 已选策略的战后扣血（Settle 每场消费：胜也扣，2026-10-27 拍板 A 案）
        private readonly List<(int SourceId, Func<IReadOnlyList<Unit>, IBattleHook> Factory)> _activePolicyHooks = new List<(int, Func<IReadOnlyList<Unit>, IBattleHook>)>();  // 已选策略的钩子工厂（每场 StartBattle 新造一只注册）

        // ── 装备（批次3，决策 #12）：背包（穿戴中的实例在 Unit 的装备槽里，引用唯一归属） ──
        private readonly Inventory _inventory = new Inventory();

        // ── 7c-1 策略 v2 的规则修正状态（占卜师/军械商/军械师·防/免死金牌的会话侧账本） ──
        private int _shopRefreshCount;                                // 占卜师：累计成功刷新次数（失败不占周期）
        private int _shopAffinityPeriod;                              // 占卜师：定向周期（0 = 未启用；每第 N 刷触发）
        private int _upgradeDiscountAll;                              // 军械商：全局升级折扣（叠加）
        private readonly int[] _upgradeDiscountByKind = new int[4];   // 军械师·防：按系别折扣（下标 = 散件 id 1/2/3）
        private int _lossShields;                                     // 免死金牌：非 Boss 败免扣血剩余次数

        // ── 状态（private set：只有本类能改）──

        public GamePhase Phase { get; private set; }
        public int Round { get; private set; }
        public int PlayerHp { get; private set; } = StartHp;

        /// <summary>终局评级（null = 未终局；Settle 终局判定时写入，RunOver 的副产物）。</summary>
        public RunRating? FinalRating { get; private set; }

        /// <summary>本局是否已终局。</summary>
        public bool RunOver => Phase == GamePhase.RunOver;

        /// <summary>最近一场战斗的种子（D2-6：会话随机开战瞬间抽 [1, int.MaxValue)，每场一个）。
        /// 阶段5 快照重演存"战前快照 + 原种子"——这个种子就是那把钥匙的出口。</summary>
        public uint LastBattleSeed { get; private set; }

        // ── 只读透传（表现层拿系统句柄做只读访问；写操作全部经本类的门禁方法）──

        public BoardData Board => _board;
        public Economy Eco => _eco;
        public ShopSystem Shop => _shop;
        public IReadOnlyList<Unit> Bench => _bench;
        public IReadOnlyList<Unit> PlayerBoard => _playerBoard;
        public IReadOnlyList<Unit> EnemyRoster => _enemyRoster;
        public CombatSystem Combat => _combat;                                  // 未开过战为 null
        public IReadOnlyList<SynergyInfo> Synergies => _synergy.LastSnapshot;   // 未重算过为 null
        public IReadOnlyList<OreDrop> OresOnGround => _oresOnGround;           // 批次6：场上晶矿（可留到后续备战期拾取，不再拦截开战）
        public bool HasPolicyChoice => _policyCandidates.Count > 0;           // 批次7：有待选策略（StartBattle 门禁源）
        /// <summary>当前是否允许开战：备战期 + 至少一名场上玩家棋子 + 无待选策略。晶矿不参与门禁。</summary>
        public bool CanStartBattle => Phase == GamePhase.Prep && _playerBoard.Count > 0 && _policyCandidates.Count == 0;
        public IReadOnlyList<int> PolicyCandidates => _policyCandidates;       // 批次7：候选策略 Id（弹窗渲染用）
        public int LossShields => _lossShields;                                // 7c-1 免死金牌剩余次数（非 Boss 败免扣血）
        public IReadOnlyList<int> OwnedPolicyIds => _ownedPolicyIds;           // 批次7：已选策略 Id（战绩页画像字段之一，#19③）
        public Inventory Inventory => _inventory;                               // 批次3：背包（写操作经本类门禁方法）
        public int UnsmithToolCount => _inventory.ConsumableCount(ConsumableIds.UnsmithTool);   // 批次3：拆卸器持有数

        public GameSession(EventBus bus, uint seed = 0u, GameTables tables = null)
        {
            _bus = bus ?? throw new ArgumentNullException(nameof(bus));
            _random = new GameRandom(seed);
            _tables = tables ?? GameTables.Default;
            _board = new BoardData(bus);
            _eco = new Economy(bus, StartGold);
            _pool = new ShopPool(_random, _tables.Characters, _tables.Odds);
            _shop = new ShopSystem(_pool, _eco, bus);
            _synergy = new SynergySystem(_tables.Characters, _tables.Synergies, bus);
            _ids = new IdAllocator();
            _bus.Subscribe<UnitDiedEvent>(OnUnitDied);   // 晶矿掉落记账（批次6）：纯事件驱动——CombatSystem 不知道晶矿存在
            Phase = GamePhase.PreRun;
        }

        // ─────────────────────── 回合推进（非法转移一律纯拒绝） ───────────────────────

        /// <summary>开局：PreRun → R1 备战（走 EnterPrep 六步；第 1~3 步对 R1 是天然空操作）。</summary>
        public bool StartRun()
        {
            if (Phase != GamePhase.PreRun) return false;
            _inventory.AddConsumable(ConsumableIds.UnsmithTool, StartUnsmithTools);   // 开局送拆卸器（2026-10-29 拍板）
            PublishInventoryChanged();
            Round = 1;
            EnterPrep();
            return true;
        }

        /// <summary>进下一回合备战：Settlement → Prep(Round+1)。R14 打完已 RunOver，到不了这里。</summary>
        public bool StartPrep()
        {
            if (Phase != GamePhase.Settlement) return false;
            if (Round >= TotalRounds) return false;   // 理论不可达（R14 的 Settle 必判 RunOver），防御性双保险
            Round++;
            EnterPrep();
            return true;
        }

        /// <summary>
        /// 开战：Prep → Battle（9.2 七步时间线）。门禁 = 非备战期 + 棋盘无玩家棋子
        /// + 有待选策略（#18⑥）——全部纯拒绝四不动；未拾取晶矿可留到后续备战期，不再拦截开战。
        /// 批次A（#23① 预演隔离）：battleBus 非空 = 战斗事件全走该独立总线、会话总线战斗期静默
        /// （防结果提前泄露 + 防跨线程污染）；null = 现状直传会话总线（既有调用点零改动）。
        /// </summary>
        public bool StartBattle(EventBus battleBus = null)
        {
            // 1. 门禁与按钮置灰共用 CanStartBattle 唯一真源，避免表现层与逻辑层口径漂移。
            if (!CanStartBattle) return false;

            // 1.5 预演隔离接线（#23①，批次A）：battleBus 非空时晶矿记账改听战斗总线——
            //     战斗期死亡只发往战斗总线（null 路径下记账仍在会话总线上听，零改动）；
            //     OnUnitDied 的掉落广播随死亡同走战斗总线（进事件流，4U3 掉落动画随播放出现）。
            //     放在门禁之后：失败纯拒绝时订阅与重定向都不发生。
            _battleBus = battleBus;
            if (battleBus != null) battleBus.Subscribe<UnitDiedEvent>(OnUnitDied);

            // 2. 遭遇生成：按编成表生成敌方（charId=0、IsPlayerSide=false、star=1），摆敌方半场
            //    （敌方摆位事件仍走会话总线——战前布置，与玩家侧摆位同构，不属战斗事件）
            SpawnEncounter();

            // 3. 参战者快照：我方战场名单 + 备战摆位——EnterPrep 按摆位回放并复活/恢复他们；
            //    连同备战摆位一并记账（战前摆位回放的输入——见 EnterPrep 第 2 步）
            _lastBattleUnits = new List<Unit>(_playerBoard);
            _lastBattlePrepPos.Clear();
            for (int i = 0; i < _playerBoard.Count; i++)
                _lastBattlePrepPos[_playerBoard[i].Id] = _playerBoard[i].Pos;

            // 4. 战斗种子：会话随机源开战瞬间抽 [1, int.MaxValue)（D2-6——战斗随机与会话随机分家）
            LastBattleSeed = (uint)_random.NextInt(1, int.MaxValue);

            // 4.5 总线重定向（预演隔离的另一半接线，批次A）：参战单位（我方战场 + 敌方名册）与棋盘
            //     的事件广播改道战斗总线——战斗 tick 里 Unit 发的 Damaged/Died/Healed/Mana/MaxHpChanged
            //     与 BoardData 发的 Moved/Removed 全部只进战斗总线，不漏会话总线。
            //     备战席不参战、战斗期零事件，不在改道之列；SettleBattle 顶部的归还块写回会话总线。
            if (_battleBus != null)
            {
                for (int i = 0; i < _playerBoard.Count; i++) _playerBoard[i].Bus = _battleBus;
                for (int i = 0; i < _enemyRoster.Count; i++) _enemyRoster[i].Bus = _battleBus;
                _board.Bus = _battleBus;
            }

            // 5. 每场一个新 CombatSystem（目标锁定/进度条账本随构造新生，绝不跨场残留）
            //    批次2：技能表注入（null = 全场不施法）；7c-2：Buff 表注入——合并 null 到 Default
            //    是有意为之（生产兜底：技能在场则战斗内 Buff 管线就该在场；旧注入包未设 Buffs 字段零改动）
            _combat = new CombatSystem(_board, _battleBus ?? _bus, LastBattleSeed, skills: _tables.Skills, buffs: _tables.Buffs ?? BuffTable.Default);

            // 6. 羁绊钩子开战注册（#22④ 唯一入口；快照激活档 + 开战瞬间冻结的成员名单）
            _synergy.RegisterBattleHooks(_combat, _board);

            // 6.5 策略钩子注册（批次7）：已选策略留存的工厂每场新造一只（与羁绊同款纪律——
            //     钩子不吃跨场状态；传开战瞬间冻结的场上玩家名单）
            if (_activePolicyHooks.Count > 0)
            {
                var boardPlayers = new List<Unit>();
                _board.CollectUnitsOnBoard(true, boardPlayers);
                for (int i = 0; i < _activePolicyHooks.Count; i++)
                    _combat.AddHook(_activePolicyHooks[i].Factory(boardPlayers));
            }

            // 6.7 装备钩子注册（7c-1 大件 v2）：场上玩家单位穿的大件带被动（HookFactory）→
            //     每场按穿戴者新造一只注册（穿戴者制；备战席穿着的不注册——效果只挂场上，P3-2 同构）
            for (int i = 0; i < _playerBoard.Count; i++)
            {
                Unit u = _playerBoard[i];
                for (int s = 0; s < Unit.EquipmentSlotCount; s++)
                {
                    EquipmentInstance item = u.EquipmentSlotsInternal[s];
                    if (item == null) continue;
                    var factory = _tables.Equipment.Get(item.DefId).HookFactory;
                    if (factory != null) _combat.AddHook(factory(u));
                }
            }

            // 7. 构造即终局（一方空场）→ 战斗根本没发生，直接结算（钩子永不触发）
            Phase = GamePhase.Battle;
            if (_combat.IsOver)
                SettleBattle();
            return true;
        }

        /// <summary>
        /// 结算（9.3 时间线；#23 排空闸门回调的落点——表现层整场预演+演绎排空后调它，
        /// 结算/进备战不许早于画面见玩家）。校验：Phase=Battle 且战斗已见分晓（IsOver 查棋盘现算）。
        /// 结算瞬间直接读 Combat 的胜负与步数，不订阅事件、不另记账——无隐藏状态。
        /// </summary>
        public bool SettleBattle()
        {
            if (Phase != GamePhase.Battle || _combat == null || !_combat.IsOver) return false;

            // 0. 总线归还（预演隔离的收尾，批次A）：参战单位与棋盘的事件写回会话总线、
            //    退订战斗总线上的晶矿记账——此后结算与备战事件全部回到会话总线（UI 正常订阅）。
            //    SettleBattle 是排空闸门回调（#23）：战斗期结束的唯一出口；秒胜链（构造即终局的
            //    内联结算）也经过这里，归还逻辑天然全覆盖。
            if (_battleBus != null)
            {
                for (int i = 0; i < _playerBoard.Count; i++) _playerBoard[i].Bus = _bus;
                for (int i = 0; i < _enemyRoster.Count; i++) _enemyRoster[i].Bus = _bus;
                _board.Bus = _bus;
                _battleBus.Unsubscribe<UnitDiedEvent>(OnUnitDied);
                _battleBus = null;
            }

            RoundDef roundDef = _tables.Rounds.Get(Round);
            bool won = _combat.PlayerWon;
            int enemySurvivors = _board.CountOnBoard(false);   // 战败扣血的"存活敌人数"（战斗结束、敌尸已清，现算即真值）

            // 1. Phase=Settlement（先占位：后续步骤全部属于"战后结算"这一段）
            Phase = GamePhase.Settlement;

            // 2. 战败扣血（2026-10-27 拍板：败 = DamageBase + 存活敌人数 × 1，败得越惨扣越多；
            //    奖励关豁免恒 0——"奖励关败不掉血"；Boss 败 = 血量清零判负，不走数值公式）
            int damageTaken = 0;
            if (!won)
            {
                if (roundDef.Type == RoundType.Boss)
                    damageTaken = PlayerHp;
                else if (roundDef.Type != RoundType.Reward)
                {
                    // 7c-1 免死金牌：非 Boss 战败免扣血（次数制，消耗一次、血不动；
                    // 奖励关豁免与 Boss 清零判负都不适用——Boss 败就是败，护盾拦不住终局）
                    if (_lossShields > 0)
                        _lossShields--;
                    else
                        damageTaken = roundDef.DamageBase + enemySurvivors;
                }
                if (damageTaken > 0) ApplyHpChange(-damageTaken);
            }

            // 2.5 已选策略的战后扣血（批次7，2026-10-27 拍板 A 案：每场战斗结束都扣，胜也扣；
            //     全场覆灭照样生效——作用对象是玩家血量不是棋子。只发 HpChangedEvent 不进
            //     DamageTaken：DamageTaken 保持"战败惩罚"原义（胜恒 0），策略代价是另一类账——
            //     表现层从 HpChangedEvent 区分"挨打演出"与"抽成演出"）
            for (int i = 0; i < _activePolicyHpCosts.Count; i++)
                ApplyHpChange(-_activePolicyHpCosts[i].HpLoss);

            // 2.7 惨胜扣血（4Z-2 方案B，2026-12-08 用户拍板 A+B 叠加）：胜利也按我方阵亡数扣血。
            //     死者仍留在 _playerBoard（死亡只清棋盘占用、EnterPrep 回放才复活），故现算 IsAlive 即真值；
            //     开战时全员满血，结算时 !IsAlive 必为本场阵亡。奖励关豁免（福利谷底）；败局已在第 2 步
            //     惩罚不重复扣；保底 1 血（惨胜不直接致死，战败仍是唯一致死因）；免死金牌只挡战败不挡战损。
            //     只发 HpChangedEvent 不进 DamageTaken（保持"战败惩罚"原义，与策略代价同类账）。
            if (won && roundDef.Type != RoundType.Reward)
            {
                int deaths = 0;
                for (int i = 0; i < _playerBoard.Count; i++) if (!_playerBoard[i].IsAlive) deaths++;
                int pyrrhic = deaths * PyrrhicHpPerDeath;
                int capped = Math.Min(pyrrhic, PlayerHp - 1);   // 保底 1 血
                if (capped > 0) ApplyHpChange(-capped);
            }

            // 3. 结算收入（#21①⑤）：先按"本场之前已通关精英数"入账（R6 场本身还是 5 金段位），
            //    精英胜才涨段（下一场起 +1；精英败档位不涨）
            IncomeBill bill = _eco.SettleBattleIncome(won, _eliteClears);
            if (won && roundDef.Type == RoundType.Elite) _eliteClears++;

            // 4. Boss 战胜利限时回血（#21⑨：≤2700 步 +35、超时只 +10；封顶 100 在 ApplyHpChange 统一钳）
            if (won && roundDef.Type == RoundType.Boss)
            {
                int heal = _combat.TickCount <= BossTimeLimitTicks ? BossHealFast : BossHealSlow;
                if (heal > 0) ApplyHpChange(heal);
            }

            // 5. 奖励关胜利 → 策略记账（EnterPrep 第 5 步弹选消费此旗标，#18②）
            if (won && roundDef.Type == RoundType.Reward) _policyDue = true;

            // 6. 广播回合结束的事实快照
            _bus.Publish(new RoundEndedEvent(Round, won, damageTaken, bill.TotalGold));

            // 7. 终局判定：血尽 或 赢下 R14
            if (PlayerHp <= 0 || (won && Round == TotalRounds))
            {
                bool runWon = PlayerHp > 0;
                FinalRating = RateRun(runWon, PlayerHp);
                _bus.Publish(new RunFinishedEvent(FinalRating.Value,
                    runWon ? TotalRounds : Round - 1, PlayerHp));
                Phase = GamePhase.RunOver;
            }
            return true;
        }

        // ─────────────────────── 备战期操作（全部仅 Prep，非法相位纯拒绝） ───────────────────────

        /// <summary>买经验（#21⑤：4 金 = 4 经验，不限购；满级/没钱由 Economy 内部纯拒绝）。
        /// 2026-10-27 拍板补的 Session 入口——"备战期操作全部仅 Prep"的拒绝矩阵不留缺口。</summary>
        public bool BuyXp()
        {
            if (Phase != GamePhase.Prep) return false;
            return _eco.BuyXp();
        }

        /// <summary>手动刷新商店（2 金/次；钱不够由 ShopSystem 内部纯拒绝）。</summary>
        public bool RefreshShop()
        {
            if (Phase != GamePhase.Prep) return false;
            // 7c-1 占卜师：定向刷——本次若是"第 N 次"成功刷新且备战席有人 → 5 格全出 Bench[0] 的费用档。
            // 档位在扣钱之前算好（失败纯拒绝不占周期：计数只在成功后递增）。
            int affinityTier = 0;
            if (_shopAffinityPeriod > 0 && _bench.Count > 0
                && (_shopRefreshCount + 1) % _shopAffinityPeriod == 0)
                affinityTier = _tables.Characters.Get(_bench[0].CharId).Cost;
            if (!_shop.Refresh(affinityTier)) return false;
            _shopRefreshCount++;
            return true;
        }

        /// <summary>
        /// 买一格（9.4）：备战席余位检查先于扣钱（满员纯拒绝）→ 商店结算（内部扣钱+ShopBoughtEvent）
        /// → 建单位入备战席 → 名册事实广播 → 合成检查。
        /// 购买本身不重算羁绊（2026-10-27 拍板）；只有合成改变了场上成员，才在连锁结束后统一重算一次。
        /// "角色落地"全链路归 Session——商店只返回 CharacterDef（职责边界，批次2 定案）。
        /// </summary>
        public bool Buy(int slotIndex)
        {
            if (Phase != GamePhase.Prep) return false;
            if (_bench.Count >= BenchCapacity) return false;   // 满员：先于扣钱纯拒绝

            CharacterDef def = _shop.Buy(slotIndex);
            if (def.Id == 0) return false;                     // 格号越界/空格/钱不够：商店已纯拒绝

            var u = new Unit(_ids.Next(), def.Id, true, def.StatsForStar(1), _bus, 1, def.SkillId);
            _bench.Add(u);
            _bus.Publish(new UnitAcquiredEvent(u.Id, u.CharId, u.Star));

            bool boardChanged = TryMerge(u.CharId);
            if (boardChanged) RecalculateBoardEffects();   // 场上成员变了：羁绊 + 策略修饰器同点位捆绑重算
            return true;
        }

        /// <summary>
        /// 卖出（9.4）：退金 = SellPrice(star)（总投入 - (星级-1)）；按 CopiesForStar 折份数回池
        /// （1星回 1 份 / 2星回 3 份 / 3星回 9 份——回池份数恒 ≤ 当初买入份数，永不超池封顶）；
        /// 场上卖先移除；表外单位（charId 查无）不可卖。
        /// 备战席卖出不改变场上成员，不重算；场上卖出才重算。
        /// </summary>
        public bool Sell(int unitId)
        {
            if (Phase != GamePhase.Prep) return false;
            Unit u = FindPlayerUnit(unitId);
            if (u == null) return false;

            CharacterDef def = _tables.Characters.Get(u.CharId);
            if (def.Id == 0) return false;                     // 表外单位不可卖

            bool boardUnit = _playerBoard.Contains(u);
            if (boardUnit)
            {
                if (!_board.Remove(u)) return false;            // 理论不可达（占用账本只在三个出口内变更）
                _playerBoard.Remove(u);
            }
            else
            {
                _bench.Remove(u);
            }

            int copies = CharacterDef.CopiesForStar(u.Star);
            for (int i = 0; i < copies; i++) _pool.Return(u.CharId);

            // 装备全额返还背包（#12⑥）：身上 3 槽的实例全部回包（含已升级的大件）；
            // 升级费不退——钱在升级时已花，卖价只按棋子算（防"升级→卖出"刷钱，#12⑥）
            bool returnedGear = false;
            for (int i = 0; i < Unit.EquipmentSlotCount; i++)
            {
                EquipmentInstance gear = u.EquipmentSlotsInternal[i];
                if (gear == null) continue;
                u.EquipmentSlotsInternal[i] = null;
                _inventory.Add(gear);
                returnedGear = true;
            }
            if (returnedGear) PublishInventoryChanged();

            int gold = def.SellPrice(u.Star);
            _eco.AddGold(gold);
            _bus.Publish(new UnitSoldEvent(u.Id, u.CharId, u.Star, gold));
            if (boardUnit) RecalculateBoardEffects();   // 场上卖：羁绊 + 策略修饰器捆绑重算（备战席卖出不重算）
            return true;
        }

        /// <summary>上场：板位 = 等级（我方战场人数 &lt; Level 才放行）；格子合法性（己方半场/未占用）由棋盘拒。
        /// 上场后重算羁绊——场上成员变了，新上场单位才会获得加成（备战席不享受）。</summary>
        public bool PlaceOnBoard(int unitId, Pos cell)
        {
            if (Phase != GamePhase.Prep) return false;
            Unit u = FindBenchUnit(unitId);
            if (u == null) return false;                        // 不在备战席：未知 id / 已在场上 / 敌方
            if (_playerBoard.Count >= _eco.Level) return false; // 板位=等级（等级=上场位，#21⑤）
            if (!_board.TryPlace(u, cell)) return false;

            _bench.Remove(u);
            _playerBoard.Add(u);
            RecalculateBoardEffects();   // 上场：羁绊 + 策略修饰器捆绑重算（新上场者补挂）
            _bus.Publish(new BenchChangedEvent(_bench.Count));   // 会话级名册事实（4U1）：名册就位后发布，见事件注释
            return true;
        }

        /// <summary>板上挪位（备战拖拽；只能己方半场内挪）。移动不改变场上成员集——不触发羁绊重算。</summary>
        public bool MoveOnBoard(int unitId, Pos to)
        {
            if (Phase != GamePhase.Prep) return false;
            Unit u = FindBoardUnit(unitId);
            if (u == null) return false;
            return _board.TryMove(u, to, mustStayInOwnHalf: true);
        }

        /// <summary>下场：回备战席。板位腾出；重算时下场单位会被按源摘干净（备战席只摘不挂）。</summary>
        public bool TakeOffBoard(int unitId)
        {
            if (Phase != GamePhase.Prep) return false;
            Unit u = FindBoardUnit(unitId);
            if (u == null) return false;
            if (!_board.Remove(u)) return false;

            _playerBoard.Remove(u);
            _bench.Add(u);
            RecalculateBoardEffects();   // 下场：羁绊 + 策略修饰器捆绑重算（下场者被摘干净——"只有上战场的棋子才算"）
            _bus.Publish(new BenchChangedEvent(_bench.Count));   // 会话级名册事实（4U1）：名册就位后发布，见事件注释
            return true;
        }

        /// <summary>备战席互拖换位（批次4U1，2026-11-19 用户拍板"交换里面的角色不交换容器"）。
        /// 拒绝矩阵：非备战期 / 同格 / 源格没人（空卡拖不动）/ 格号越界（源 0~人数、目标 0~8），纯拒绝。
        /// 双方都有人 = 交换；目标格在名单之外（空卡）= 重排到紧排位（列表无洞，超出尾部自动对齐）。
        /// 备战席顺序即玩家的排序权：占卜师定向刷取 Bench[0] 费用档、4U2 上场次序都随重排变化。
        /// 成功必发 BenchChangedEvent（本路径唯一的名册事实——拖拽方据此刷新，纯拒绝静默零广播）。</summary>
        public bool SwapBenchSlots(int slotA, int slotB)
        {
            if (Phase != GamePhase.Prep) return false;
            if (slotA == slotB) return false;
            if (slotA < 0 || slotA >= _bench.Count) return false;              // 源必须有人
            if (slotB < 0 || slotB >= BenchCapacity) return false;             // 目标可以是空位

            Unit u = _bench[slotA];
            if (slotB < _bench.Count)
            {
                _bench[slotA] = _bench[slotB];
                _bench[slotB] = u;
            }
            else
            {
                _bench.RemoveAt(slotA);
                _bench.Insert(Math.Min(slotB, _bench.Count), u);
            }
            _bus.Publish(new BenchChangedEvent(_bench.Count));   // 本路径唯一的名册事实（4U1）：拖拽方靠它刷新，无需自带刷新
            return true;
        }

        // ─────────────────────── 装备操作（批次3，决策 #12；全部仅 Prep） ───────────────────────

        /// <summary>
        /// 加一件装备进背包（发全局唯一实例号；失败返回 0 哨兵）。
        /// 消费者 = 批次6 的晶矿/策略装备发放（#12⑧ 只给散件——发放侧编表纪律）；测试直接调。
        /// 拒绝：无装备表（注入包未设）/ 表外 id / 背包满（25 格，2026-11-19 拍板——矿/策略发放侧据此纯拒绝）。
        /// </summary>
        public int AddEquipment(int defId)
        {
            if (_tables.Equipment == null) return 0;          // 无装备表：纯拒绝
            EquipmentDef def = _tables.Equipment.Get(defId);
            if (def.Id == 0) return 0;                         // 表外 id
            if (_inventory.EquipmentCount >= Inventory.Capacity) return 0;   // 背包满：纯拒绝（矿留场/策略候选不消费）

            var item = new EquipmentInstance(_ids.Next(), defId);
            _inventory.Add(item);
            PublishInventoryChanged();
            return item.InstanceId;
        }

        /// <summary>加拆卸器（发放口：批次6 的掉落来源接入；测试直接调）。非正数纯拒绝。</summary>
        public bool AddUnsmithTools(int count)
        {
            if (count <= 0) return false;
            _inventory.AddConsumable(ConsumableIds.UnsmithTool, count);
            PublishInventoryChanged();
            return true;
        }

        /// <summary>
        /// 穿戴：背包实例 → 指定单位的指定空槽。拒绝矩阵（#12⑨ 纯拒绝四不动）：
        /// 非备战期 / 无装备表 / 未知单位 / 槽号越界 / 背包无此实例 / 槽已占。
        /// 目标可以是备战席单位（P3-2：穿着待命合法，但加成只挂场上——上场瞬间才生效）。
        /// </summary>
        public bool Equip(int unitId, int slotIndex, int instanceId)
        {
            if (Phase != GamePhase.Prep) return false;
            if (_tables.Equipment == null) return false;
            Unit u = FindPlayerUnit(unitId);
            if (u == null) return false;
            if (slotIndex < 0 || slotIndex >= Unit.EquipmentSlotCount) return false;
            if (u.EquipmentSlotsInternal[slotIndex] != null) return false;   // 槽已占
            EquipmentInstance item = _inventory.Find(instanceId);
            if (item == null) return false;                                  // 不在背包（未知 id / 已穿在身上）

            _inventory.Remove(instanceId);
            u.EquipmentSlotsInternal[slotIndex] = item;
            RecalculateBoardEffects();   // 装备变了：三合一重算（备战席目标穿了不挂，上场才挂）
            _bus.Publish(new EquipmentEquippedEvent(u.Id, item.InstanceId, item.DefId, slotIndex));
            PublishInventoryChanged();
            return true;
        }

        /// <summary>
        /// 卸下：槽内实例回背包，消耗 1 个拆卸器（#12⑦ 消耗品——可换人、不可重铸分支）。
        /// 拒绝矩阵：非备战期 / 未知单位 / 槽号越界 / 空槽 / 背包满（回流无处安放——2026-11-19 拍板 25 格，
        /// 检查在消耗拆卸器之前）/ 拆卸器不足（检查在消耗之前，纯拒绝四不动）。
        /// </summary>
        public bool Unequip(int unitId, int slotIndex)
        {
            if (Phase != GamePhase.Prep) return false;
            Unit u = FindPlayerUnit(unitId);
            if (u == null) return false;
            if (slotIndex < 0 || slotIndex >= Unit.EquipmentSlotCount) return false;
            EquipmentInstance item = u.EquipmentSlotsInternal[slotIndex];
            if (item == null) return false;                                  // 空槽
            if (_inventory.EquipmentCount >= Inventory.Capacity) return false;   // 背包满：拆卸器不消耗、装备留槽
            if (!_inventory.TryConsume(ConsumableIds.UnsmithTool, 1)) return false;   // 拆卸器不足

            u.EquipmentSlotsInternal[slotIndex] = null;
            _inventory.Add(item);
            RecalculateBoardEffects();
            _bus.Publish(new EquipmentUnequippedEvent(u.Id, item.InstanceId, item.DefId, slotIndex));
            PublishInventoryChanged();
            return true;
        }

        /// <summary>
        /// 升级：槽内散件原地升成 UpgradeOptions[branchIndex] 指向的大件（#12③）。
        /// 仅备战期 + 花金币（Economy.TrySpend 严格扣款，不够纯拒绝一分不扣）；
        /// 原地 = 槽位与实例号都不变（只改写 DefId）；一次定型 = 大件不可再升、不可换分支。
        /// 拒绝矩阵：非备战期 / 无装备表 / 未知单位 / 槽号越界 / 空槽 / 已是大件 / 分支号越界 / 钱不够。
        /// </summary>
        public bool UpgradeEquipment(int unitId, int slotIndex, int branchIndex)
        {
            if (Phase != GamePhase.Prep) return false;
            if (_tables.Equipment == null) return false;
            Unit u = FindPlayerUnit(unitId);
            if (u == null) return false;
            if (slotIndex < 0 || slotIndex >= Unit.EquipmentSlotCount) return false;
            EquipmentInstance item = u.EquipmentSlotsInternal[slotIndex];
            if (item == null) return false;
            EquipmentDef current = _tables.Equipment.Get(item.DefId);
            if (current.Id == 0 || current.Kind != EquipmentKind.Component) return false;   // 已定型（大件）
            if (branchIndex < 0 || branchIndex >= current.UpgradeOptions.Length) return false;
            EquipmentDef target = _tables.Equipment.Get(current.UpgradeOptions[branchIndex]);
            if (target.Id == 0) return false;                 // 理论不可达（表构造校验保证分支存在）

            // 7c-1 升级折扣（军械商全局 / 军械师·防按系别——散件 id 即系别 1/2/3，可叠加）：
            // 折到 0 = 免费升级（TrySpend 拒绝非正数，0 元走免扣分支）
            int cost = DiscountedUpgradeCost(current, target);
            if (cost > 0 && !_eco.TrySpend(cost)) return false;   // 钱不够：纯拒绝（一分不扣）

            int oldDefId = item.DefId;
            item.DefId = target.Id;                           // 原地升级：只改定义指向
            RecalculateBoardEffects();                        // 修饰器换新（散件效果 → 大件效果）
            _bus.Publish(new EquipmentUpgradedEvent(u.Id, item.InstanceId, oldDefId, target.Id, slotIndex, cost));
            return true;
        }

        /// <summary>
        /// 折扣后升级费用（4U2 升级面板显示用，只读口）：UpgradeEquipment 的同一计算源——
        /// 军械商全局折扣 + 军械师·防系别折扣（散件 id 即系别），封 0 = 免费升级。
        /// 抽出共用防止「显示价」与「实扣价」两处漂移。
        /// </summary>
        public int EffectiveUpgradeCost(int unitId, int slotIndex, int branchIndex)
        {
            if (Phase != GamePhase.Prep) return -1;
            if (_tables.Equipment == null) return -1;
            Unit u = FindPlayerUnit(unitId);
            if (u == null) return -1;
            if (slotIndex < 0 || slotIndex >= Unit.EquipmentSlotCount) return -1;
            EquipmentInstance item = u.EquipmentSlotsInternal[slotIndex];
            if (item == null) return -1;
            EquipmentDef current = _tables.Equipment.Get(item.DefId);
            if (current.Id == 0 || current.Kind != EquipmentKind.Component) return -1;
            if (branchIndex < 0 || branchIndex >= current.UpgradeOptions.Length) return -1;
            EquipmentDef target = _tables.Equipment.Get(current.UpgradeOptions[branchIndex]);
            if (target.Id == 0) return -1;
            return DiscountedUpgradeCost(current, target);
        }

        /// <summary>折扣计算私有真源（UpgradeEquipment / EffectiveUpgradeCost 共用）。</summary>
        private int DiscountedUpgradeCost(EquipmentDef current, EquipmentDef target)
        {
            int cost = target.UpgradeCost - _upgradeDiscountAll - _upgradeDiscountByKind[current.Id];
            return cost < 0 ? 0 : cost;
        }

        /// <summary>背包快照事件（批次3）：装备件数 + 拆卸器数——UI 刷新背包用（事实先于刷新）。</summary>
        private void PublishInventoryChanged()
            => _bus.Publish(new InventoryChangedEvent(_inventory.EquipmentCount, UnsmithToolCount));

        /// <summary>
        /// 背包内散件原地升级（4U3 用户拍板 2026-11-21：eq_View 背包格可直接开升级页——升级后大件留在背包原格）。
        /// 拒绝矩阵与 UpgradeEquipment 同构：非备战期 / 无装备表 / 下标越界 / 非散件（大件不可再升）/
        /// 分支越界 / 钱不够（一分不扣）。折扣同一真源（军械商全局 + 军械师·防系别）。
        /// 与棋子槽升级的差异：背包件无佩戴者——修饰器不受影响（散件/大件效果只在穿戴时挂），
        /// 故不触发 RecalculateBoardEffects；事件用 unitId=0 区分来源（消费者按实例号刷新）。
        /// </summary>
        public bool UpgradeInventoryEquipment(int itemIndex, int branchIndex)
        {
            if (Phase != GamePhase.Prep) return false;
            if (_tables.Equipment == null) return false;
            if (itemIndex < 0 || itemIndex >= _inventory.Items.Count) return false;
            EquipmentInstance item = _inventory.Items[itemIndex];
            EquipmentDef current = _tables.Equipment.Get(item.DefId);
            if (current.Id == 0 || current.Kind != EquipmentKind.Component) return false;   // 已定型（大件）
            if (branchIndex < 0 || branchIndex >= current.UpgradeOptions.Length) return false;
            EquipmentDef target = _tables.Equipment.Get(current.UpgradeOptions[branchIndex]);
            if (target.Id == 0) return false;

            int cost = DiscountedUpgradeCost(current, target);
            if (cost > 0 && !_eco.TrySpend(cost)) return false;

            int oldDefId = item.DefId;
            item.DefId = target.Id;                           // 原地升级：只改定义指向（背包原格不变）
            _bus.Publish(new EquipmentUpgradedEvent(0, item.InstanceId, oldDefId, target.Id, -1, cost));
            PublishInventoryChanged();
            return true;
        }

        /// <summary>背包件折扣后升级费用（4U3 升级页背包模式显示用，只读口）——与实扣同一计算源。</summary>
        public int EffectiveInventoryUpgradeCost(int itemIndex, int branchIndex)
        {
            if (Phase != GamePhase.Prep) return -1;
            if (_tables.Equipment == null) return -1;
            if (itemIndex < 0 || itemIndex >= _inventory.Items.Count) return -1;
            EquipmentInstance item = _inventory.Items[itemIndex];
            EquipmentDef current = _tables.Equipment.Get(item.DefId);
            if (current.Id == 0 || current.Kind != EquipmentKind.Component) return -1;
            if (branchIndex < 0 || branchIndex >= current.UpgradeOptions.Length) return -1;
            EquipmentDef target = _tables.Equipment.Get(current.UpgradeOptions[branchIndex]);
            if (target.Id == 0) return -1;
            return DiscountedUpgradeCost(current, target);
        }

        // ─────────────────────── EnterPrep 六步（9.3；StartRun/StartPrep 共用） ───────────────────────

        private void EnterPrep()
        {
            // 0. Phase=Prep → 广播回合开始
            Phase = GamePhase.Prep;
            RoundDef roundDef = _tables.Rounds.Get(Round);
            _bus.Publish(new RoundStartedEvent(Round, roundDef.Type));

            // 1. 敌方退场：上一场敌方移出棋盘 + 敌方名册（每场按编成表重新生成——精英/Boss 轮换因此成立）
            for (int i = 0; i < _enemyRoster.Count; i++)
            {
                Unit u = _enemyRoster[i];
                if (u.IsOnBoard) _board.Remove(u);
            }
            _enemyRoster.Clear();

            if (_lastBattleUnits != null)
            {
                // 2+3. 战前摆位回放 + 满血归位（2026-11-26 用户拍板：备战布阵跨场保留——战斗走位是
                //      战时位移，回备战必须回到玩家开战前摆的格子；旧「幸存者拉回半场/死者原位复活」退役）。
                //      做法 = 全数下板再逐一回放：直接按记录格挪会被「互换成环」卡死（A 的记录格是 B 的
                //      现位、B 的记录格是 A 的现位时谁也动不了），先清后放无环必成；记录格来自备战摆位，
                //      天然互异且全在玩家半场（PlaceOnBoard/MoveOnBoard 门禁保证）。回放失败（理论不可达，
                //      防御保留）让位最近己方空格。死者（含 DoT 致死滞留原格的尸体）随回放一并复活归位，
                //      RestoreFullHp 含清蓝——蓝不跨战斗。
                for (int i = 0; i < _lastBattleUnits.Count; i++)
                {
                    Unit u = _lastBattleUnits[i];
                    if (u.IsOnBoard) _board.Remove(u);
                }
                for (int i = 0; i < _lastBattleUnits.Count; i++)
                {
                    Unit u = _lastBattleUnits[i];
                    Pos home = _lastBattlePrepPos.TryGetValue(u.Id, out Pos recorded) && _board.IsPlayerHalf(recorded)
                        ? recorded
                        : NearestFreePlayerCell(u.Pos);   // 无记录（理论不可达）：沿用就近找格兜底
                    if (home.X < 0) continue;             // 半场全满：理论不可达（上场数恒 < 24 格），跳过防御
                    if (!_board.TryPlace(u, home))
                    {
                        Pos alt = NearestFreePlayerCell(home);
                        if (alt.X < 0 || !_board.TryPlace(u, alt)) continue;
                    }
                    u.RestoreFullHp();
                }
            }

            // 4. 商店免费上架（收入与被动经验已改在上一场结算发放——#21①⑤；R1 首备无结算，钱包=起始 3 金）
            _shop.RollOffer();

            // 5. 策略弹选（#18②）：奖励关胜利的旗标 → 池 = 全表 - 已选 → 部分Fisher-Yates 抽 3
            //    → 存候选 → 广播（空池静默；候选存在则 StartBattle 被门禁拒，逼玩家选完）
            if (_policyDue)
            {
                _policyDue = false;
                OfferPolicies();
            }

            // 6. 羁绊+策略修饰器兜底自愈重算（清战斗内动态修饰器；复活归位后阵容应与冻结时一致，不一致 = 有遗漏路径）
            RecalculateBoardEffects();
        }

        /// <summary>玩家半场内找"离 from 切比雪夫最近"的空格；列主序扫描（X 0→3、每列 Y 0→5）+ 严格小于才替换 → 并列取扫描序先到。</summary>
        private Pos NearestFreePlayerCell(Pos from)
        {
            Pos best = new Pos(-1, -1);
            int bestDist = int.MaxValue;
            for (int x = 0; x < BoardData.PlayerHalfColumns; x++)
            {
                for (int y = 0; y < BoardData.Height; y++)
                {
                    var c = new Pos(x, y);
                    if (_board.GetOccupant(c) != null) continue;
                    int d = from.ChebyshevTo(c);
                    if (d < bestDist) { bestDist = d; best = c; }
                }
            }
            return best;
        }

        // ─────────────────────── 遭遇生成（9.2 第 2 步） ───────────────────────

        /// <summary>
        /// 按编成表生成敌方并摆敌方半场。摆位冲突（同格编成/残留占位）由"敌方半场首个空格"兜底接住
        /// （表构造期不校验半场归属——半场规则属 Battle 层，阶段2-接口设计 3.2）。
        /// 敌方单位不入卡池、不可买/卖——每场生成、EnterPrep 整体退场。
        /// </summary>
        private void SpawnEncounter()
        {
            _oreTierByUnitId.Clear();   // 每场重建：上一场未死怪的账目随退场作废（没死就没事件，#17⑧）

            Encounter encounter = _tables.Enemies.Get(Round);
            if (encounter.IsEmpty) return;   // 未配置回合：空编成（构造即终局 → 玩家胜）

            foreach (EnemySpawn spawn in encounter.Spawns)
            {
                var u = new Unit(_ids.Next(), 0, false, spawn.Stats, _bus, 1, spawn.SkillId);
                if (_board.TryPlace(u, spawn.Cell))
                {
                    _enemyRoster.Add(u);
                }
                else
                {
                    Pos fallback = FirstFreeEnemyCell();
                    if (fallback.X < 0 || !_board.TryPlace(u, fallback))
                        throw new InvalidOperationException(
                            $"回合 {Round}「{spawn.DisplayName}」摆位失败且敌方半场无空格——编成表数据事故");
                    _enemyRoster.Add(u);
                }
                // 掉落记账（批次6）：只看编成表掉矿旗标、不查回合类型（#17③——非奖励关不掉靠填表纪律实现）；
                // 档位=会话随机抽 1~3（2026-11-06 拍板：不再按怪定档，宝箱怪=唯一掉矿怪）——
                // 抽骰发生在 StartBattle 主线程（SpawnEncounter 内），抽完入账后预演战斗线程只读本账本（#23① 线程安全）
                if (spawn.OreTier > 0) _oreTierByUnitId[u.Id] = _random.NextInt(1, 4);
            }
        }

        /// <summary>敌方半场（列 X 4~7）列主序扫到的首个空格（X 4→7、每列 Y 0→5——前沿列优先）。</summary>
        private Pos FirstFreeEnemyCell()
        {
            for (int x = BoardData.Width - BoardData.PlayerHalfColumns; x < BoardData.Width; x++)
            {
                for (int y = 0; y < BoardData.Height; y++)
                {
                    var c = new Pos(x, y);
                    if (_board.GetOccupant(c) == null) return c;
                }
            }
            return new Pos(-1, -1);
        }

        // ─────────────────────── 合成（9.4） ───────────────────────

        /// <summary>
        /// 合成检查（买入后触发；连锁到 3 星）：同 CharId 同星单位每凑满 3 → 合 1 升星。
        /// 升星锚点优先"场上名单中的第一个同星单位"，没有场上同星才取备战席最早者；
        /// 两张材料优先从备战席消耗，不足才消耗其他场上同星单位（2026-10-27 拍板）。
        /// 高星单位在锚点格位/名单原位置替换（Unit 的星级与出厂面板只读，故新建高星 Unit）。
        /// 返回值 = 是否有任何一次合成改变了场上成员；调用方据此决定要不要全量重算（仅备战席合成为 false）。
        /// </summary>
        private bool TryMerge(int charId)
        {
            CharacterDef def = _tables.Characters.Get(charId);
            if (def.Id == 0) return false;

            bool boardChanged = false;
            bool gearReturned = false;   // 材料装备是否有回背包（有才发 InventoryChanged，批次3）
            int star = 1;
            while (star <= 2)   // 合出 star+1：1→2、2→3；3 星不再合（CopiesForStar 封顶）
            {
                var boardCandidates = new List<Unit>();
                for (int i = 0; i < _playerBoard.Count; i++)
                {
                    Unit u = _playerBoard[i];
                    if (u.CharId == charId && u.Star == star) boardCandidates.Add(u);
                }
                var benchCandidates = new List<Unit>();
                for (int i = 0; i < _bench.Count; i++)
                {
                    Unit u = _bench[i];
                    if (u.CharId == charId && u.Star == star) benchCandidates.Add(u);
                }
                if (boardCandidates.Count + benchCandidates.Count < 3) { star++; continue; }

                // 1) 升星锚点：优先场上同星；没有才取备战席最早者
                Unit anchor = boardCandidates.Count > 0 ? boardCandidates[0] : benchCandidates[0];
                bool anchorOnBoard = anchor.IsOnBoard;
                Pos anchorCell = anchor.Pos;

                // 2) 材料：备战席优先（锚点除外），不足再从其他场上同星补
                var materials = new List<Unit>(2);
                for (int i = 0; i < benchCandidates.Count && materials.Count < 2; i++)
                {
                    Unit u = benchCandidates[i];
                    if (ReferenceEquals(u, anchor)) continue;
                    materials.Add(u);
                }
                for (int i = 0; i < boardCandidates.Count && materials.Count < 2; i++)
                {
                    Unit u = boardCandidates[i];
                    if (ReferenceEquals(u, anchor)) continue;
                    materials.Add(u);
                }
                if (materials.Count < 2)
                    throw new InvalidOperationException("合成候选已满三张但材料不足——名册账本自相矛盾");

                // 3) 先消耗材料（涉及场上的材料同时腾格），记录本次合成是否改变场上成员
                bool mergeChangesBoard = anchorOnBoard;
                for (int i = 0; i < materials.Count; i++)
                {
                    Unit material = materials[i];
                    if (material.IsOnBoard)
                    {
                        mergeChangesBoard = true;
                        if (!_board.Remove(material))
                            throw new InvalidOperationException("合成材料腾格失败——在架者账本自相矛盾");
                        _playerBoard.Remove(material);
                    }
                    else
                    {
                        _bench.Remove(material);
                    }

                    // 材料装备退回背包（2026-10-29 拍板：锚点装备保留、材料资产退包待再分配）
                    for (int s = 0; s < Unit.EquipmentSlotCount; s++)
                    {
                        EquipmentInstance gear = material.EquipmentSlotsInternal[s];
                        if (gear == null) continue;
                        material.EquipmentSlotsInternal[s] = null;
                        _inventory.Add(gear);
                        gearReturned = true;
                    }
                }

                // 4) 高星单位在锚点格位/名单原位置替换；合成体满血出厂、新星面板
                int newStar = star + 1;
                var merged = new Unit(_ids.Next(), charId, true, def.StatsForStar(newStar), _bus, newStar, def.SkillId);
                // 锚点装备继承给合成体（2026-10-29 拍板：合成体 = 锚点的延续，格位与装备同款继承；
                // 锚点随即被替换出名单，实例引用唯一归属转移到合成体）
                for (int s = 0; s < Unit.EquipmentSlotCount; s++)
                    merged.EquipmentSlotsInternal[s] = anchor.EquipmentSlotsInternal[s];
                if (anchorOnBoard)
                {
                    if (!_board.Remove(anchor))
                        throw new InvalidOperationException("升星锚点腾格失败——在架者账本自相矛盾");
                    int index = _playerBoard.IndexOf(anchor);
                    if (index < 0) throw new InvalidOperationException("升星锚点不在我方战场名册中");
                    if (!_board.TryPlace(merged, anchorCell))
                        throw new InvalidOperationException("合成体继承格位失败——刚腾出的格不可能被占");
                    _playerBoard[index] = merged;
                }
                else
                {
                    int index = _bench.IndexOf(anchor);
                    if (index < 0) throw new InvalidOperationException("升星锚点不在备战席名册中");
                    _bench[index] = merged;
                }

                _bus.Publish(new UnitMergedEvent(merged.Id, charId, newStar,
                    new[] { anchor.Id, materials[0].Id, materials[1].Id }));
                boardChanged |= mergeChangesBoard;
                // 不升星、继续查当前星：当前星凑不齐 3 时才 star++ 看下一星（连锁合成）
            }
            if (gearReturned) PublishInventoryChanged();
            return boardChanged;
        }

        // ─────────────────────── 晶矿拾取（批次6） ───────────────────────

        /// <summary>
        /// 捡矿（7.2）：拒绝矩阵 = 非备战期 / 未知掉落物 id，纯拒绝（四不动）。
        /// 通过后挡位查池 → 会话随机源抽 1 条 → 立即发放 → 移出列表 → 广播 OreOpenedEvent
        /// （终值事件：广播时列表已不含该矿——订阅者拉现势刷 UI 才能看到矿消失）。
        /// 发放路径（P3-8 四类，批次6 起背包消费者接线）：
        /// 金币 → Eco.AddGold；经验 → Eco.AddXp；装备散件 → AddEquipment 入背包（#12⑧ 只给散件）；
        /// 拆卸器 → AddUnsmithTools 入背包（Amount = 数量）。装备类入包失败（无装备表/表外 id）= 纯拒绝——
        /// 矿留场、不广播；事件序沿用"先到账后陈述"（InventoryChanged 在前、OreOpenedEvent 在后）。
        /// 注意：拒绝发生在抽取之后（该次随机抽取已消耗——仅缺表注入的测试场景可触发，
        /// 生产 GameTables 恒含装备表；重试会再抽一次，不承诺同一条）。
        /// </summary>
        public bool PickOre(int oreId)
        {
            if (Phase != GamePhase.Prep) return false;

            int index = -1;
            OreDrop drop = default;
            for (int i = 0; i < _oresOnGround.Count; i++)
            {
                if (_oresOnGround[i].Id != oreId) continue;
                index = i;
                drop = _oresOnGround[i];
                break;
            }
            if (index < 0) return false;   // 未知 id（含已捡过的——成功即移出列表，再捡自然落空）

            OreDef def = DrawOre(drop.Tier);
            switch (def.Type)
            {
                case OreRewardType.Gold: _eco.AddGold(def.Amount); break;
                case OreRewardType.Xp: _eco.AddXp(def.Amount); break;
                case OreRewardType.Equipment:
                    if (AddEquipment(def.EquipmentId) == 0) return false;   // 无装备表/表外 id/背包满：纯拒绝，矿留场
                    break;
                case OreRewardType.UnsmithTool: AddUnsmithTools(def.Amount); break;   // 表校验 Amount>0，必成功
            }

            // 先移出列表、后广播——OreOpenedEvent 是【终值事件】：订阅者收到即拉会话现势
            // （OresOnGround）刷 UI，必须看到"矿已消失"的名单。顺序反了的话 UI 按旧名单重建，
            // 捡掉的那颗会一直留在画面上、直到下一次刷新才消失（4U3 真台实抓；
            // 与 BenchChangedEvent 同款名册终值口径——事件发布前先把状态改完）。
            _oresOnGround.RemoveAt(index);   // 唯一出口（7.2 留存纪律）
            _bus.Publish(new OreOpenedEvent(drop.Id, drop.Tier, drop.Cell,
                def.Id, def.Type, def.Amount, def.EquipmentId));
            return true;
        }

        /// <summary>挡位查池抽 1 条（7.2）：会话随机源吃一次整数抽取——
        /// 同种子同操作序列 = 同奖励（确定性测试焊死，也是阶段5 回放重演的地基之一）。</summary>
        private OreDef DrawOre(int tier)
        {
            OreTierDef pool = _tables.Ores.GetTier(tier);
            int pick = _random.NextInt(pool.OreIds.Length);
            return _tables.Ores.GetOre(pool.OreIds[pick]);
        }

        /// <summary>战斗死亡事件的掉落记账（批次6）：死者在本场账本里 → 生成掉落物
        /// （Id 用 IdAllocator 发、Cell = 死亡格）→ 出账本 → 广播 OreDroppedEvent。
        /// 纯事件驱动：CombatSystem 零改动、不知道晶矿存在；
        /// 玩家单位不在账本里永不掉矿；未死的怪随退场自然不掉（没死就没事件，#17⑧）。</summary>
        private void OnUnitDied(UnitDiedEvent e)
        {
            if (!_oreTierByUnitId.TryGetValue(e.UnitId, out int tier)) return;
            _oreTierByUnitId.Remove(e.UnitId);
            var drop = new OreDrop(_ids.Next(), tier, e.Cell);
            _oresOnGround.Add(drop);
            // 掉落广播随死亡走当前战斗总线（#23①，批次A）：null 路径 = 会话总线（现状零改动）；
            // 预演路径 = 战斗总线（进事件流，4U3 掉落动画随播放出现；会话总线战斗期保持静默）
            (_battleBus ?? _bus).Publish(new OreDroppedEvent(drop.Id, drop.Tier, drop.Cell));
        }

        // ─────────────────────── 策略三选一（批次7） ───────────────────────

        /// <summary>
        /// 弹选（8.2；EnterPrep 第 5 步消费 _policyDue）：池 = 全表 - 已选（已选不再进候选，#18⑤）
        /// → 部分Fisher-Yates 抽 3（池不足 3 有多少给多少，空池静默不广播）→ 存候选 → 广播。
        /// 会话随机源在此吃最多 3 次抽取——同种子同操作序列 = 同候选（确定性测试焊死）。
        /// </summary>
        private void OfferPolicies()
        {
            var pool = new List<int>();
            for (int i = 0; i < _tables.Policies.All.Count; i++)
            {
                int id = _tables.Policies.All[i].Id;
                if (!_ownedPolicyIds.Contains(id)) pool.Add(id);
            }

            int take = pool.Count < 3 ? pool.Count : 3;
            for (int i = 0; i < take; i++)
            {
                int j = _random.NextInt(i, pool.Count);   // 部分Fisher-Yates：[i, n) 抽一位换到 i 位
                (pool[i], pool[j]) = (pool[j], pool[i]);
            }

            _policyCandidates.Clear();
            for (int i = 0; i < take; i++) _policyCandidates.Add(pool[i]);
            if (take > 0) _bus.Publish(new PolicyOfferedEvent(_policyCandidates.ToArray()));
        }

        /// <summary>
        /// 选策略（8.2）：拒绝矩阵 = 非备战期 / 无待选 / 格号越界，纯拒绝（四不动）。
        /// 通过后逐条目发放：修饰器盖 StrategyBase + 实例序号章入留存账（重算制的重挂数据源）；
        /// 金币正入账、负 SpendClamped（D2-5：扣到 0 为止不产生负债）；经验入账；
        /// 装备散件入背包（批次6 接线，#12⑧ 只给散件）；拆卸器入背包（P3-8：第二个来源）；
        /// 战后扣血入留存账（Settle 每场消费）；钩子工厂当场留存（每场 StartBattle 新造一只注册，与羁绊同款纪律）。
        /// 最后：记已选 → 消费候选（解锁开战）→ 按当前场上名单挂修饰器（重算制）→ 广播。
        /// </summary>
        public bool PickPolicy(int index)
        {
            if (Phase != GamePhase.Prep) return false;
            if (_policyCandidates.Count == 0) return false;                    // 无待选
            if (index < 0 || index >= _policyCandidates.Count) return false;   // 格号越界

            int policyId = _policyCandidates[index];
            PolicyDef def = _tables.Policies.Get(policyId);
            if (def.Id == 0) return false;   // 理论不可达（候选来自全表）——防御性兜底

            // 装备条目预检（批次6；4U1 扩容）：无装备表 / 表外 id / 背包满（25 格，2026-11-19 拍板）→ 纯拒绝——
            // 发生在任何状态改变之前（实例章序号、金币、经验、候选、已选清单都不动；PickPolicy 无随机，重试无损）。
            for (int e = 0; e < def.Effects.Length; e++)
            {
                PolicyEffect effect = def.Effects[e];
                if (effect.Type != PolicyEffectType.Equipment && effect.Type != PolicyEffectType.RandomEquipment) continue;
                if (_inventory.EquipmentCount >= Inventory.Capacity) return false;   // 满包：装备类入包必失败
                if (_tables.Equipment == null) return false;                        // 无装备表：同上
                if (effect.Type == PolicyEffectType.RandomEquipment) continue;       // 随机散件池 = 1~3 散件（Default 恒有），无需查 id
                if (_tables.Equipment.Get(effect.EquipmentId).Id == 0) return false; // 表外 id
            }

            int instanceSourceId = ModSourceId.StrategyBase + ++_policyInstanceSeq;   // 一条策略一个章
            for (int e = 0; e < def.Effects.Length; e++)
            {
                PolicyEffect effect = def.Effects[e];
                switch (effect.Type)
                {
                    case PolicyEffectType.TeamModifier:
                        var stamped = new StatModifier[effect.Modifiers.Length];
                        for (int m = 0; m < effect.Modifiers.Length; m++)
                            stamped[m] = Stamp(effect.Modifiers[m], instanceSourceId);
                        _activePolicyMods.Add((instanceSourceId, stamped));
                        break;
                    case PolicyEffectType.Gold:
                        if (effect.Amount > 0) _eco.AddGold(effect.Amount);
                        else _eco.SpendClamped(-effect.Amount);   // 负金币=代价：扣到 0 为止（D2-5）
                        break;
                    case PolicyEffectType.Xp:
                        _eco.AddXp(effect.Amount);
                        break;
                    case PolicyEffectType.Equipment:
                        AddEquipment(effect.EquipmentId);   // 预检已过必成功；发 InventoryChanged（事实在前、PolicyPicked 在后）
                        break;
                    case PolicyEffectType.UnsmithTool:
                        AddUnsmithTools(effect.Amount);     // 表校验 Amount>0，必成功（P3-8：第二个拆卸器来源）
                        break;
                    case PolicyEffectType.PostBattleHpLoss:
                        _activePolicyHpCosts.Add((instanceSourceId, effect.Amount));
                        break;
                    // ── 7c-1 规则修正类：发放 = 写入会话/系统参数（即时生效、永久持续）──
                    case PolicyEffectType.InterestCapUp:
                        _eco.AddInterestCap(effect.Amount);
                        break;
                    case PolicyEffectType.XpCostDown:
                        _eco.ApplyXpCostDown(effect.Amount);
                        break;
                    case PolicyEffectType.ShopAffinity:
                        _shopAffinityPeriod = effect.Amount;
                        break;
                    case PolicyEffectType.UpgradeDiscount:
                        if (effect.EquipmentId == 0) _upgradeDiscountAll += effect.Amount;
                        else _upgradeDiscountByKind[effect.EquipmentId] += effect.Amount;
                        break;
                    case PolicyEffectType.LossShield:
                        _lossShields += effect.Amount;
                        break;
                    case PolicyEffectType.RandomEquipment:
                        // 随机基础装备：池 = 三种散件（filter 0）或仅防御散件（filter 3）；
                        // 会话随机源抽取——同种子同结果（确定性纪律）
                        for (int g = 0; g < effect.Amount; g++)
                        {
                            int defId = effect.EquipmentId == 0 ? 1 + _random.NextInt(3) : effect.EquipmentId;
                            AddEquipment(defId);
                        }
                        break;
                }
                if (effect.HookFactory != null)   // 钩子与效果类型正交：条目可"既发效果又带钩子"
                    _activePolicyHooks.Add((instanceSourceId, effect.HookFactory));
            }

            _ownedPolicyIds.Add(policyId);
            _policyCandidates.Clear();        // 消费候选——解锁开战（门禁的另一半）
            RecalculatePolicyModifiers();     // 选定即按当前场上名单挂上；后续跟捆绑重算走
            _bus.Publish(new PolicyPickedEvent(index, policyId, instanceSourceId));
            return true;
        }

        /// <summary>
        /// 策略修饰器重算（2026-10-27 拍板：正负统一只挂场上玩家单位——"只有上战场的棋子才算"）。
        /// 幂等全量重算，与 SynergySystem 同构：摘账扫场上 + 备战席（刚下场者必须被摘到），
        /// 重挂只挂棋盘上的玩家单位（备战席不享受）。触发点 = 场上成员变化 / 升星 / EnterPrep 兜底，
        /// 与羁绊重算同点位捆绑（RecalculateBoardEffects）。
        /// </summary>
        private void RecalculatePolicyModifiers()
        {
            if (_activePolicyMods.Count == 0) return;

            for (int i = 0; i < _playerBoard.Count; i++)
                for (int m = 0; m < _activePolicyMods.Count; m++)
                    _playerBoard[i].RemoveModifiersBySource(_activePolicyMods[m].SourceId);
            for (int i = 0; i < _bench.Count; i++)
                for (int m = 0; m < _activePolicyMods.Count; m++)
                    _bench[i].RemoveModifiersBySource(_activePolicyMods[m].SourceId);

            for (int i = 0; i < _playerBoard.Count; i++)
                for (int m = 0; m < _activePolicyMods.Count; m++)
                {
                    var mods = _activePolicyMods[m].Mods;
                    for (int k = 0; k < mods.Length; k++)
                        _playerBoard[i].AddModifier(mods[k]);
                }
        }

        /// <summary>
        /// 装备修饰器重算（P3-2 拍板：只挂场上玩家单位——与羁绊/策略完全同构）。
        /// 幂等全量重算：摘账扫场上 + 备战席（刚下场/穿着装备的都要摘干净），重挂只挂棋盘上的玩家单位。
        /// 盖章 = 装备号段 1000 + 槽位号（槽 0/1/2 = 1000/1001/1002，三个章互不干扰）。
        /// 无装备表（null）时仍执行摘账（防御性——无表则无装备实例存在，摘账零命中）。
        /// </summary>
        private void RecalculateEquipmentModifiers()
        {
            for (int i = 0; i < _playerBoard.Count; i++)
                for (int s = 0; s < Unit.EquipmentSlotCount; s++)
                    _playerBoard[i].RemoveModifiersBySource(ModSourceId.EquipmentBase + s);
            for (int i = 0; i < _bench.Count; i++)
                for (int s = 0; s < Unit.EquipmentSlotCount; s++)
                    _bench[i].RemoveModifiersBySource(ModSourceId.EquipmentBase + s);

            if (_tables.Equipment == null) return;
            for (int i = 0; i < _playerBoard.Count; i++)
            {
                Unit u = _playerBoard[i];
                for (int s = 0; s < Unit.EquipmentSlotCount; s++)
                {
                    EquipmentInstance item = u.EquipmentSlotsInternal[s];
                    if (item == null) continue;
                    EquipmentDef def = _tables.Equipment.Get(item.DefId);
                    if (def.Id == 0) continue;                 // 理论不可达（实例只能来自表内发放/升级）
                    foreach (var tmpl in def.Modifiers)
                        u.AddModifier(Stamp(tmpl, ModSourceId.EquipmentBase + s));
                }
            }
        }

        /// <summary>表内模板盖实例章（模板 SourceId 恒 0；同 SynergySystem.Stamp 纪律）。</summary>
        private static StatModifier Stamp(StatModifier tmpl, int sourceId)
            => new StatModifier(tmpl.Kind, tmpl.Op, tmpl.Value, sourceId);

        // ─────────────────────── 内部 ───────────────────────

        /// <summary>场上成员变化/装备变化的统一重算入口（批次7 起：羁绊与策略修饰器同点位捆绑；批次3 起三合一加装备）。
        /// 触发点：上场/下场/场上卖出/涉及场上的合成/EnterPrep 兜底 + 装备穿戴/卸下/升级——
        /// 仅购买、备战席合成、备战席卖出不触发（场上成员没变且无场上装备状态可变）。</summary>
        private void RecalculateBoardEffects()
        {
            RecalculateSynergies();
            RecalculatePolicyModifiers();
            RecalculateEquipmentModifiers();
        }

        /// <summary>羁绊重算的唯一入口。临时输入 = 我方战场 + 备战席（刚下场者也要能摘到旧加成）；
        /// SynergySystem 内部只给棋盘上的玩家单位挂账——备战席只摘不挂。</summary>
        private void RecalculateSynergies()
        {
            _synergyInput.Clear();
            _synergyInput.AddRange(_playerBoard);
            _synergyInput.AddRange(_bench);
            _synergy.Recalculate(_synergyInput, _board);
        }

        /// <summary>血量唯一写入口：回复封顶 100、扣血钳 ≥ 0；实变才广播（只陈述真发生的事实）。</summary>
        private void ApplyHpChange(int delta)
        {
            int target = PlayerHp + delta;
            if (target > StartHp) target = StartHp;
            if (target < 0) target = 0;
            int applied = target - PlayerHp;
            if (applied == 0) return;
            PlayerHp = target;
            _bus.Publish(new HpChangedEvent(PlayerHp, applied));
        }

        /// <summary>评级纯函数（9.3）：未通关 C；通关按剩余血量 S(≥50)/A(≥25)/B。测试直调。</summary>
        public static RunRating RateRun(bool runWon, int finalHp)
        {
            if (!runWon) return RunRating.C;
            if (finalHp >= 50) return RunRating.S;
            if (finalHp >= 25) return RunRating.A;
            return RunRating.B;
        }

        private Unit FindPlayerUnit(int unitId)
        {
            return FindBoardUnit(unitId) ?? FindBenchUnit(unitId);
        }

        private Unit FindBoardUnit(int unitId)
        {
            for (int i = 0; i < _playerBoard.Count; i++)
            {
                if (_playerBoard[i].Id == unitId) return _playerBoard[i];
            }
            return null;
        }

        private Unit FindBenchUnit(int unitId)
        {
            for (int i = 0; i < _bench.Count; i++)
            {
                if (_bench[i].Id == unitId) return _bench[i];
            }
            return null;
        }
    }
}
