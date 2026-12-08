using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using AutoChess.Game;
using AutoChess.Runtime;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 战台组合根（#23④，批次B2 立骨架、批次4C 接序列帧真视觉、批次4D 接弹道与技能视觉、
    /// 批次4E 接排空闸门、批次4U0 接 FGUI 底座、批次4U1 接真包面板）：运行时串联 会话 → 视觉撮合 → 预演（后台线程）→ 规划 → 播放 →
    /// 排空闸门 → 结算 全链。
    /// 调试驱动形态：整局会话 = L8 满级 + 注资买满阵容（预演基准同款构建，内容随种子）；
    /// 面板逐场点「开战」——预演后台 Task → await 主线程续接（预演期间主线程不碰会话，
    /// #23① 纪律）→ 规划器排时间轴 → TimelinePlayer 播放 →【4E 排空闸门】事件流投完后
    /// 等画面彻底演完（四条件：①投完含终局条/②演绎空=动作在途+存活特效+飘字+未发火条目
    /// 全零/③在途弹清零/④倒地播完）才开闸回调 SettleBattle——结算唯一入口（结算隔离），
    /// 两级保险丝兜底（排空超时 5 表演秒 / 播放绝对熔断 900 墙钟秒，正常流程永不触发）。
    /// 场景零脚本铁律：本组件由 SceneFlowDriver 在 Main 激活后运行时装配。
    /// </summary>
    public sealed class BattleRoot : MonoBehaviour
    {
        // 布阵固定格位（玩家半场 4x6；近战贴中线 X3 列、远程 X0~2 纵向展开——左右分 2026-11-04 拍板，预演基准/平衡压测同款格表）
        private static readonly Pos[] FrontCells =
        {
            new Pos(3, 2), new Pos(3, 3), new Pos(3, 1), new Pos(3, 4), new Pos(3, 0), new Pos(3, 5),
            new Pos(2, 0), new Pos(2, 5),
        };
        private static readonly Pos[] BackCells =
        {
            new Pos(2, 2), new Pos(2, 3), new Pos(1, 2), new Pos(1, 3),
            new Pos(2, 1), new Pos(2, 4), new Pos(1, 1), new Pos(1, 4),
            new Pos(0, 2), new Pos(0, 3),
        };

        private GameSession _session;
        private BattlePreviewer _previewer;
        private TimelinePlayer _player;
        private UnitActorView _view;
        private BoardCardView _boardCards;            // 4U3 制式改版：备战期场上=FGUI 按钮卡（序列帧立牌退役）
        private EquipmentPanel _equipPanel;            // 4U3：升级页（点卡上装备槽/背包装备格弹出）
        private PrepHudPanel _hud;                    // 4U3：备战主 HUD（战斗期视觉切换/判定口注入源）
        private CameraDirector _cameraDirector;       // 4U3：双姿态导演（战斗斜视角记录；备战被全屏底图覆盖）
        private UnitInfoCardHover _infoCard;           // 4U3：场上棋子头顶信息卡（锚在按钮卡上方）
        private uint _seed = 20261104u;
        private bool _busy;
        private bool _lastWon;
        private bool _transitioning;                   // 4U3：转场防重入（遮罩-切姿态-揭幕时序中）
        private readonly List<string> _log = new List<string>(16);

        // ── 排空闸门（批次4E）：null=不在战斗播放期；开闸后 _gateReason 记最近一次原因 ──
        private BattleDrainGate _gate;
        private string _gateReason = "";
        private float _desiredRate = 1f;   // 倍速偏好跨场记忆（Play 重建游标后回放——4E 完整接入）

        // ── 视觉资产缓存（批次4C）：30 个烘焙 SO + 立牌材质，Start 时一次性预载（会话级常驻） ──
        private readonly Dictionary<int, UnitActorClipSet> _clipSets = new Dictionary<int, UnitActorClipSet>(32);
        private Material _billboardMat;

        // ── 视觉资产缓存（批次4D）：弹体/特效预制体模板 + 撮合时的 unitId→棋子id 账本 ──
        private readonly Dictionary<string, GameObject> _effectPrefabs = new Dictionary<string, GameObject>(32);
        private Dictionary<int, int> _charIdByUnit = new Dictionary<int, int>(24);

        // ── 三档晶矿光球（4U3 收官，2026-11-29）：战斗内掉落显示 + 备战晶矿区 GoWrapper 共用同一批模板 ──
        private readonly GameObject[] _oreOrbPrefabs = new GameObject[3];   // 下标 0=T1 白 / 1=T2 蓝 / 2=T3 金

        // ── 4U4：回合结算 / 设置 / 战斗操作条 + 晶矿拾取特效 + 开战前值快照 ──
        private RoundEndPanel _roundEnd;        // 回合结算面板实例（Present 前置注入本回合数据）
        private GameObject _oreBurstPrefab;     // 拾取爆开特效（备战晶矿区 GoWrapper 用）
        private int _preGold, _preXp, _preHp;   // 开战瞬间前值（结算面板「回合前」三行）
        private float _prePauseRate = 1f;       // 暂停前的速率（暂停键还原用）

        // ── 调试观察口（验收脚本只读） ──
        public bool DebugBusy => _busy;
        public int DebugRound => _session != null ? _session.Round : 0;
        public GamePhase DebugPhase => _session != null ? _session.Phase : GamePhase.PreRun;
        public bool DebugRunOver => _session != null && _session.RunOver;
        /// <summary>4E：闸门是否还关着（战斗播放/排空期=关）。</summary>
        public bool DebugGateClosed => _gate != null;
        /// <summary>4E：最近一次开闸原因（未开过=空串；正常=OpenAllClear）。</summary>
        public string DebugGateReason => _gateReason;

        private IEnumerator Start()
        {
            // 2026-12-06 分包：战斗包懒加载——正常链路 SceneFlowDriver 进 Main 前已 EnsurePackage；
            // 直开 Main 的开发流程在此兜底（编辑器模拟模式下也能自足跑起来）。
            if (!AutoChess.Runtime.AssetService.IsPackageReady(AutoChess.Runtime.ScenePackages.Battle))
                yield return AutoChess.Runtime.AssetService.EnsurePackage(AutoChess.Runtime.ScenePackages.Battle);

            var playerGo = new GameObject("TimelinePlayer");
            playerGo.transform.SetParent(transform, false);
            _player = playerGo.AddComponent<TimelinePlayer>();

            var viewGo = new GameObject("UnitActorView");
            viewGo.transform.SetParent(transform, false);
            _view = viewGo.AddComponent<UnitActorView>();

            _player.Finished += OnPlaybackFinished;

            LoadVisualAssets();          // 30 个烘焙 SO + 立牌材质 + 4D 弹体/特效预制体 + 4U3 三档矿光球（缺失=烘焙/搬移没跑，日志点名）
            _view.Bind(_player, _billboardMat, _effectPrefabs);
            _view.SetOreTemplates(_oreOrbPrefabs);   // 4U3 收官：战斗内掉落矿换真视觉（缺档=视图回退小黄钻占位）

            // 4U0：FGUI 底座防御性初始化（正常链路 HotUpdateEntry 已 Init；直开 Main 的开发流程也兜住）
            UiRoot.Init();
            UiRoot.RefreshCameraStack();   // 直开 Main 的开发流程兜底（正常链路 SceneFlowDriver 已在场景激活时挂过）

            // 2026-12-08：主场景每次进入都是新一局 → 登记表必须从干净状态开始。
            // 为什么必须兜底：上一局若不是走「离开游戏」（只有 AbandonRun 会清表），旧面板会留在表里，
            // 新一局 Register 同 PanelId 直接抛「已登记」，把整条装配链炸断（真台实抓：HUD 未开、游戏半死）。
            if (UiRoot.Panels.Count > 0)
            {
                Debug.LogWarning($"[BattleRoot] 装配前发现残留面板 {UiRoot.Panels.Count} 个（上一局未清表）——先清空再装配");
                UiRoot.Panels.Clear();
            }

            // 2026-12-06 分包：FGUI 真包装载从 HotUpdateEntry 移到这里（战斗 UI 属 BattlePackage，
            // 包已就绪才装；漏这步 = CreateObject 拿 null，4U1 首个真面板实抓过的坑）。
            UiPackageLoader.Load(UiCatalog.PackageLocation);

            // 4U1→4U3：会话先立（真面板经 provider 拿会话——重开一局自动跟随新会话），再登记真面板
            //（备战主面板 PrepHudPanel + 商店弹层 ShopPanel + 升级页 EquipmentPanel + 转场加载面板，BattlePackage 真包）；
            // 4U2 装备备战期场上 3D 表示（PrepBoardView）与场景交互控制器（BoardInteractionController）；
            // 4U3 视角双姿态（用户拍板：进入游戏/备战期=棋盘正上方顶视，战斗期=斜视角）+ 头顶信息卡。
            NewRun();
            _equipPanel = new EquipmentPanel(UiRoot.Events, () => _session);
            UiRoot.Panels.Register(_equipPanel);
            Action<int, int> openEquipPanel = (unitId, slot) => _equipPanel.ShowFor(unitId, slot);

            // 4U3：相机双姿态导演——Bind 记录场景初始姿态为战斗姿态（斜视角真源），
            // 随后立刻切备战顶视（用户拍板「进入游戏和备战期时视角=棋盘正上方」）
            var camGo = new GameObject("CameraDirector");
            camGo.transform.SetParent(transform, false);
            _cameraDirector = camGo.AddComponent<CameraDirector>();
            _cameraDirector.Bind(Camera.main);
            _cameraDirector.Apply(CameraDirector.Pose.Prep);

            // 4U3 制式改版（2026-11-21 用户拍板）：场上棋子以 FGUI 按钮卡呈现（备战期不建 3D 序列帧立牌，
            // 场景射线交互状态机退役）——棋盘=PrepPanel 的 board 容器 48 格 loader 制（拖曳=更新装载器 url）。
            // 装配序：HUD 建并【先 Open】（视图建立=GrabChildren 跑完，board 容器才可取）→ 信息卡 →
            // 按钮卡（board 注入）→ 双向后注入（HUD↔按钮卡 的判定口互注）。
            var oreArea = new OreBoxView(() => _session, _oreOrbPrefabs, _oreBurstPrefab);   // 4U3/4U4：晶矿区 3D 光球 + 拾取爆开
            var hud = new PrepHudPanel(UiRoot.Events, UiRoot.Panels, () => _session, PlayNext,
                openEquipPanel, itemIndex => _equipPanel.ShowForInventory(itemIndex), oreArea);
            UiRoot.Panels.Register(hud);
            UiRoot.Panels.Register(new ShopPanel(UiRoot.Events, UiRoot.Panels, () => _session));
            UiRoot.Panels.Register(new PolicyChoosePanel(UiRoot.Events, UiRoot.Panels, () => _session));   // 4U3 收官：策略三选一弹层（HUD 收 PolicyOffered 开它）
            _roundEnd = new RoundEndPanel(UiRoot.Events, UiRoot.Panels);                                  // 4U4：回合结算面板
            UiRoot.Panels.Register(_roundEnd);
            UiRoot.Panels.Register(new SettingPanel(UiRoot.Events, UiRoot.Panels, AbandonRun));            // 4U4：设置面板（离开游戏/返回备战）
            UiRoot.Panels.Register(new BattlePanel(UiRoot.Events, () => SetRate(0.5f), TogglePause, () => SetRate(2f)));   // 4U4：战斗三键
            // 2026-12-08：转场遮罩升为常驻（UiRoot.Overlay，资源在通用包 CommonPackage）——
            // 它必须在战斗包加载之前就能用，所以不再在这里登记；此处只确保它已存在。
            UiRoot.Panels.Open(PanelId.MainHud);   // 先开——HUD 视图建立（board/trash/orebox 子件抓取完成）

            _infoCard = new UnitInfoCardHover(() => _session, id => _boardCards?.CardTopCenter(id),
                openEquipPanel);   // 4U3（2026-11-26）：点选场上棋子弹 Item_eqInfo，点其装备槽开升级页
            _boardCards = new BoardCardView(UiRoot.Events, () => _session, hud.Board, id => _infoCard.ShowFor(id));

            hud.SetBoardRefs(_boardCards.CardAt, _boardCards.DropCell);
            _boardCards.SetProbes(hud.IsPointerOverBench, hud.IsPointerOverTrash, hud.SetTrashVisible);
            _hud = hud;   // 战斗期视觉切换（开战隐藏备战组/转场恢复）用

            // 批次4X（2026-12-07）：进入战台即备战期 → 播「轻松BGM」。
            AudioService.PlayMusic(AudioService.BgmPrep);

            // 2026-12-08：战台 + 全部面板装配完成 → 揭幕。
            // 遮罩由 SceneFlowDriver 在「进入 Main 之前」打开（那一刻战斗包可能还在下载），
            // 只有走到这里才关，玩家才不会看到一瞬空战台。
            //
            // 但必须先等「最短展示时长」：编辑器模拟下这一跳只要 1~2 帧，直接 Hide 等于没加载界面
            //（2026-12-08 真台实抓：进度条没动 + 遮罩没出现，根因都是「太快」）。
            while (UiRoot.Overlay.MinShowRemaining > 0f) yield return null;
            UiRoot.Overlay.Hide();
        }

        /// <summary>当前回合是否 Boss 关（BGM 选曲用；表是唯一真源）。</summary>
        private bool IsBossRound()
        {
            if (_session == null) return false;
            var rounds = GameTables.Default.Rounds;
            if (rounds == null || _session.Round < 1 || _session.Round > rounds.Count) return false;
            return rounds.Get(_session.Round).Type == RoundType.Boss;
        }

        /// <summary>4U2：进备战时清上一场战斗演员（空 BeginBattle——秒胜链同款清台路径）。
        /// PrepBoardView 重建前调用，防两套立牌叠影。</summary>
        private void ClearBattleStage()
        {
            _view.BeginBattle(null, null, ProjectileEffectPlan.Empty, _charIdByUnit);
        }

        // ─────────────────────── 视觉资产（批次4C：烘焙 SO 预载 + 撮合解析） ───────────────────────

        /// <summary>预载全部视觉资产：18 角色 + 12 怪种 SO、立牌材质、4D 弹体/特效预制体
        /// （路径真源 = UnitActorConfig 与 EffectVisualConfig）。</summary>
        private void LoadVisualAssets()
        {
            for (int charId = 1; charId <= 18; charId++) LoadClipSet(charId);
            for (int enemy = 1; enemy <= 12; enemy++) LoadClipSet(UnitActorConfig.EnemyKeyBase + enemy);

            _billboardMat = AssetService.LoadAsset("Assets/Res/Battle/Art/UnitActorClips/M_Billboard") as Material;
            if (_billboardMat == null)
                Log("立牌材质缺失：Res/Art/UnitActorClips/M_Billboard——先跑菜单「工具/表现层序列帧烘焙」（会自动补建）");

            // 4D：弹体/特效预制体（去扩展名换 YooAsset location——M_Billboard 同款口径）
            foreach (string path in EffectVisualConfig.AllPaths())
            {
                var prefab = AssetService.LoadAsset(path.Substring(0, path.Length - ".prefab".Length)) as GameObject;
                if (prefab == null) Log($"特效预制体缺失：{path}");
                else _effectPrefabs[path] = prefab;
            }

            // 4U3 收官（2026-11-29）：三档晶矿光球（T1 白 / T2 蓝 / T3 金——尺寸档位=预制体根缩放，用户已调）
            string[] oreNames = { "OreOrb_T1_White", "OreOrb_T2_Blue", "OreOrb_T3_Gold" };
            for (int i = 0; i < oreNames.Length; i++)
            {
                var prefab = AssetService.LoadAsset("Assets/Res/Battle/Art/Ore/" + oreNames[i]) as GameObject;
                if (prefab == null) Log($"矿预制体缺失：Assets/Res/Battle/Art/Ore/{oreNames[i]}");
                _oreOrbPrefabs[i] = prefab;
            }

            // 4U4：晶矿拾取爆开特效（备战晶矿区 GoWrapper 用；掉落/待机两件已随 AllPaths 入 _effectPrefabs）
            string burstLoc = EffectVisualConfig.OreBurstEffect;
            _oreBurstPrefab = AssetService.LoadAsset(burstLoc.Substring(0, burstLoc.Length - ".prefab".Length)) as GameObject;
            if (_oreBurstPrefab == null) Log($"矿爆开特效缺失：{burstLoc}");
        }

        private void LoadClipSet(int visualKey)
        {
            UnitVisualDef def = UnitActorConfig.Get(visualKey);
            if (def == null) { Log($"视觉键 {visualKey} 无配置——跳过"); return; }
            var set = AssetService.LoadAsset(def.ClipSetPath) as UnitActorClipSet;
            if (set == null) { Log($"烘焙 SO 缺失：{def.ClipSetPath}——先跑菜单「工具/表现层序列帧烘焙」"); return; }
            _clipSets[visualKey] = set;
        }

        /// <summary>开战撮合与解析（主线程、预演启动前——#23① 纪律：后台预演期间主线程不再碰会话）：
        /// 我方从 PlayerBoard 查 CharId；敌方按「EnemyRoster[i] ↔ 编成表 Spawns[i]」顺序契约
        /// （SpawnEncounter 表序生成、无条件入名册）拿怪种名换视觉键。逻辑层零改动、流/快照零改动。</summary>
        private Dictionary<int, ResolvedUnitVisual> BuildVisuals()
        {
            var visuals = new Dictionary<int, ResolvedUnitVisual>(24);
            var chars = GameTables.Default.Characters;
            _charIdByUnit = new Dictionary<int, int>(24);   // 4D：命中反馈分系与弹体映射的账本（敌方怪种无棋子 id）

            foreach (Unit u in _session.PlayerBoard)
            {
                if (u.CharId < 1 || u.CharId > 18) continue;
                _charIdByUnit[u.Id] = u.CharId;
                if (!ResolveOne(visuals, u.Id, u.CharId, chars.Get(u.CharId).BaseStats.AttackInterval,
                        chars.Get(u.CharId).BaseStats.MaxMana))
                    Log($"我方单位 {u.Id}（棋子 {u.CharId}）视觉缺失——该单位不上台");
            }

            Encounter encounter = GameTables.Default.Enemies.Get(_session.Round);
            if (!encounter.IsEmpty)
            {
                var roster = _session.EnemyRoster;
                int count = Math.Min(roster.Count, encounter.Spawns.Length);
                for (int i = 0; i < count; i++)
                {
                    Unit u = roster[i];
                    EnemySpawn spawn = encounter.Spawns[i];   // 顺序契约：Roster[i] ↔ Spawns[i]
                    int key = UnitActorConfig.EnemyKeyFromName(spawn.DisplayName);
                    if (key == 0 || !ResolveOne(visuals, u.Id, key, spawn.Stats.AttackInterval, 0))
                        Log($"敌方单位 {u.Id}「{spawn.DisplayName}」视觉缺失——该单位不上台");
                }
            }
            return visuals;
        }

        private bool ResolveOne(Dictionary<int, ResolvedUnitVisual> visuals, int unitId, int visualKey,
            float attackInterval, int maxMana)
        {
            if (!_clipSets.TryGetValue(visualKey, out UnitActorClipSet set)) return false;
            UnitVisualDef def = UnitActorConfig.Get(visualKey);
            if (def == null) return false;
            visuals[unitId] = UnitVisualResolver.Resolve(set, def, attackInterval, maxMana);
            return true;
        }

        private void OnDestroy()
        {
            if (_player != null) _player.Finished -= OnPlaybackFinished;
            _boardCards?.Unbind(UiRoot.Events);   // 4U3：按钮卡订阅随 BattleRoot 寿命摘除

            // 2026-12-08：拆除期只摘登记表、不关面板——OnDestroy 里碰 FGUI 视图会撞引擎原生拆除
            //（2026-11-12 实抓的 t.GetParent()==nullptr 断言）。视图随 Stage/进程销毁；
            // 早摘记录可避免「Main 被卸载但表里还留着旧面板」导致下一次装配撞 PanelId 冲突。
            UiRoot.Panels?.ClearRegistry();
        }

        // ─────────────────────── 对局与会话构建 ───────────────────────

        private void NewRun()
        {
            var bus = new EventBus();   // 4U0：会话总线留引用——桥挂它（重开一局=新总线重挂）
            _session = new GameSession(bus, _seed, GameTables.Default);
            UiRoot.Events.Attach(bus);
            if (!_session.StartRun()) { Log("StartRun 被拒——调试对局建立失败"); return; }

            // 4U3 用户拍板（2026-11-21）：调试驱动=真玩法形态——开局注资 300 金 + 3 件基础散件
            // （铁剑/魔珠/鳞甲——验证装备穿戴/升级/拆卸链），等级/经验/商店保持初始（StartRun 出厂态），
            // 棋子由玩家自己买。旧「L8 优先买满备战席」口径退役。
            _session.Eco.AddGold(300);
            _session.AddEquipment(1);
            _session.AddEquipment(2);
            _session.AddEquipment(3);
            Log($"调试对局就绪：种子 {_seed} · 注资 300 金 + 3 件散件 · 棋子自购 —— 点「开战」逐场播放");
        }

        // ─────────────────────── 驱动链（面板入口） ───────────────────────

        /// <summary>开战并播放下一场（面板按钮与验收脚本的统一入口）。
        /// 4U3：备→战方向有转场——开战请求先过转场（加载面板盖屏 → 切斜视角 → 揭幕）再开演，
        /// 玩家不会看见相机瞬变。FillBoard 自动摆阵退役（2026-11-21 用户拍板：棋子玩家自己摆）。</summary>
        public void PlayNext()
        {
            if (_busy) { Log("预演/播放中——不可重入"); return; }
            if (UiRoot.Panels.IsOpen(PanelId.Settlement)) { Log("回合结算面板未确认——先点「结算」"); return; }   // 4U4：结算期内禁止抢开下一场
            if (_session == null || _session.RunOver) { Log("对局已结束——点「重开一局」"); return; }
            if (_session.Phase == GamePhase.Settlement)
            {
                if (!_session.StartPrep()) { Log("StartPrep 被拒"); return; }
            }
            if (_session.Phase != GamePhase.Prep) { Log($"当前 {_session.Phase} 不可开战"); return; }

            // 门禁前置到转场之前：拒绝时备战界面原样保留。晶矿不参与门禁，可留到后续备战期再点。
            if (_session.PlayerBoard.Count == 0)
            {
                Log("开战被拒：棋盘上没有玩家棋子——先把至少一名棋子拖上场");
                _hud?.RefreshBeginGate();
                return;
            }
            if (_session.HasPolicyChoice)
            {
                Log("开战被拒：还有待选策略没选——策略面板三选一里点一条");
                _hud?.RefreshBeginGate();
                return;
            }

            TransitionAndPlay();
        }

        /// <summary>4U3 备→战转场时序：遮罩盖稳 → 隐藏备战组（BKClip 底图等）+ 切战斗姿态 → 揭幕 → 开演
        ///（战斗从揭幕后第 0 秒开始播，玩家不漏开头；async void + Unity 同步上下文续接，4U1 同款纪律）。</summary>
        private async void TransitionAndPlay()
        {
            ClosePrepOverlaysForBattle();
            if (_transitioning)
            {
                _cameraDirector?.Apply(CameraDirector.Pose.Battle);   // 转场中降级：无遮罩瞬切
                _hud?.SetPhaseVisual(false);
                RunPreviewAndPlay();
                return;
            }
            _transitioning = true;
            try
            {
                // 2026-12-08：遮罩改常驻实例（UiRoot.Overlay）——这里的等待是纯表演等待
                //（相机姿态切换 + 面板退场），没有任何资源在加载，所以不喂进度。
                UiRoot.Overlay.Show();
                await Task.Delay(350);
                _hud?.SetPhaseVisual(false);   // 整个备战面板退场；战斗期只保留 BattlePanel
                _cameraDirector.Apply(CameraDirector.Pose.Battle);
                await Task.Delay(250);
                UiRoot.Overlay.Hide();
            }
            finally
            {
                _transitioning = false;
            }
            RunPreviewAndPlay();
        }

        /// <summary>战斗期间只允许 BattlePanel 可见：关闭所有备战弹层，并收起独立的信息卡。</summary>
        private void ClosePrepOverlaysForBattle()
        {
            UiRoot.Panels.Close(PanelId.Shop);
            UiRoot.Panels.Close(PanelId.Equipment);
            UiRoot.Panels.Close(PanelId.PolicyChoose);
            UiRoot.Panels.Close(PanelId.Setting);
            _infoCard?.ShowFor(0);
        }

        /// <summary>开战失败回滚（2026-11-27）：此刻转场已把备战组藏了、相机也切到战斗姿态，
        /// 任何一步失败都必须把玩家送回可交互的备战形态——否则就是「空战台、无按钮、点不动」的死局。</summary>

        private void RollbackToPrep(string reason)
        {
            _busy = false;
            _previewer = null;
            UiRoot.Panels.Close(PanelId.Battle);
            Log($"开战失败：{reason}——已回滚到备战");
            _boardCards?.Rebuild();
            _hud?.SetPhaseVisual(true);
            _cameraDirector?.Apply(CameraDirector.Pose.Prep);
        }

        private async void RunPreviewAndPlay()
        {
            _busy = true;
            _previewer = new BattlePreviewer();

            // 4U4：抓开战瞬间前值（回合结算面板「回合前」三行——预演/结算都不碰这三份快照）
            _preGold = _session.Eco.Gold;
            _preXp = _session.Eco.XpTotal;
            _preHp = _session.PlayerHp;

            if (!_previewer.Start(_session))
            {
                RollbackToPrep("门禁拒绝（棋盘无棋子 / 策略未选完 / 非备战期）");
                return;
            }
            _boardCards.Clear();   // 4U3：开战让位——场上按钮卡退场，战斗画面归 UnitActorView（BeginBattle 另建）
            UiRoot.Panels.Open(PanelId.Battle);   // 4U4：战斗操作条（慢放/暂停/快进）——开闸时退场

            // 批次4X（2026-12-07 用户口径）：Boss 关播「Boss战斗BGM」，其余关卡播「普通战斗BGM」。
            AudioService.PlayMusic(IsBossRound() ? AudioService.BgmBoss : AudioService.BgmBattle);

            // 撮合+解析（主线程、预演启动前——#23① 纪律的另一半：之后的预演期间不碰会话）
            Dictionary<int, ResolvedUnitVisual> visuals = BuildVisuals();

            Log($"R{_session.Round} 预演中（后台线程）…");
            BattlePreviewResult result;
            try
            {
                result = await _previewer.RunToEndInBackground();
            }
            catch (Exception e)
            {
                RollbackToPrep($"预演异常 {e.Message}");
                return;
            }

            // 主线程续接（Unity 同步上下文）——预演期间主线程未触碰会话（#23① 纪律）
            PlannedTimeline timeline;
            ProjectileEffectPlan plan;
            try
            {
                timeline = new BattlePlanner().Plan(result.Stream, BuildTimingTable(result, visuals));
                Log($"预演完成：{result.TickCount} 步 · 流 {result.Stream.Count} 条 → 时间轴 {timeline.Count} 节点 · Makespan {timeline.Makespan:F1}s");

                // 4D：把时间轴展开成弹道/特效演出计划（出弹/爆炸/短爆时刻预排，视图到点即播）
                plan = ProjectileEffectPlan.Build(timeline, visuals, _charIdByUnit, GameTables.Default.Skills);
                Log($"演出计划：弹道/特效 {plan.Count} 条");
            }
            catch (Exception e)
            {
                RollbackToPrep($"规划异常 {e.Message}");
                return;
            }

            if (timeline.Count == 0)
            {
                // 秒胜链：战斗根本没发生——空时间轴走同一闸门（首帧即全零开），结算入口唯一
                _view.BeginBattle(null, null, plan, _charIdByUnit);
                _player.Play(timeline);
                _gate = new BattleDrainGate(Time.realtimeSinceStartup);
                Log("秒胜链：空时间轴——闸门直开结算");
                return;
            }

            _view.BeginBattle(result.Snapshots, visuals, plan, _charIdByUnit);   // 开战帧建立演员 + 装演出计划
            _player.Play(timeline);
            _player.Rate = _desiredRate;       // 倍速偏好跨场生效（4E：Play 重建游标后回放）
            _gate = new BattleDrainGate(Time.realtimeSinceStartup);   // 排空闸门起表（保险丝默认 5/900）
            Log($"R{_session.Round} 开始播放（速率旋钮随时可切；投完进排空，画面收尾才开闸结算）");
        }

        private void OnPlaybackFinished()
        {
            // 4E：Finished=闸门条件①信号（投完含终局条），不再直连结算——
            // 结算只从开闸进（结算隔离），排空期等画面收尾由 Update 里的闸门评估推进
            Log("时间轴投完——进入排空期（等特效寿终/收招定格/倒地播完）");
        }

        // ─────────────────────── 排空闸门（批次4E，#23⑧） ───────────────────────

        private void Update()
        {
            _infoCard?.TickFollow();   // 4U3：场上棋子头顶信息卡每帧跟随（非备战期内部自隐藏）

            if (_gate == null) return;
            float t = _player.Time;
            var counts = new DrainCounts
            {
                BusyActors = _view.BusyActionCountAt(t),
                AliveEffects = _view.ActiveEffectCount,
                AliveFloats = _view.ActiveFloatCount,
                PendingVisualFires = _view.PendingVisualFireCount,
                InFlightProjectiles = _view.InFlightCount,
                PendingDeaths = _view.PendingDeathCountAt(t),
            };
            DrainGateResult result = _gate.Evaluate(Time.realtimeSinceStartup, t, _player.IsFinished, counts);
            if (result == DrainGateResult.Waiting) return;
            _gate = null;
            OpenGate(result);
        }

        /// <summary>开闸（4E 唯一结算入口——结算隔离）。正常开闸不冻结画面：备战期
        /// 待机呼吸继续、残余让格淡出按 playhead 自然走完。保险丝一分级处置：
        /// 排空超时=结算放行不冻结（常见根因是超长特效寿命=4F 时长打磨项——时钟继续走、
        /// 残余画面按 playhead 自清）；播放绝对熔断=真 bug 场景，冻结画面停钟停派发
        /// 并大声点名（下一场 Play 重建游标自动恢复）。</summary>
        private void OpenGate(DrainGateResult reason)
        {
            UiRoot.Panels.Close(PanelId.Battle);   // 4U4：战斗操作条随开闸退场（结算面板接管）
            _gateReason = reason.ToString();
            if (reason == DrainGateResult.OpenAbsoluteTimeout)
            {
                Log("【保险丝】OpenAbsoluteTimeout —— 播放绝对熔断（900 墙钟秒），强制开闸并冻结画面（真 bug 才会到这）");
                _player.Rate = 0f;   // 先停粒子（视图随速率变化走 SyncRate 暂停）
                _player.Stop();     // 停钟停派发——画面停在当前姿势
            }
            else if (reason == DrainGateResult.OpenDrainTimeout)
            {
                Log("【保险丝】OpenDrainTimeout —— 排空 5 表演秒未收尾，开闸放行结算"
                    + "（常见根因=超长特效寿命，归 4F 时长打磨；残余画面按 playhead 自清）");
            }
            SettleAfterPlayback();
        }

        /// <summary>开闸后的结算步（4E：只由 OpenGate 调）。预演早已跑完整场（Combat.IsOver
        /// 恒真），此处即排空闸门回调：SettleBattle 归还战斗总线、结算入账、进备战/终局；
        /// 随后释放预演产物（#23② 播完即释放——流与快照容量留给下一场）。
        /// 4U3：结算完成即转场回备战顶视（用户拍板「从战斗期进入备战期有加载面板挡住视角转换」）。</summary>
        private void SettleAfterPlayback()
        {
            int settledRound = _session != null ? _session.Round : 0;
            bool settled = false;
            bool won = false;
            if (_session != null && _session.Phase == GamePhase.Battle && _session.Combat.IsOver)
            {
                _lastWon = _session.Combat.PlayerWon;
                won = _lastWon;
                bool ok = _session.SettleBattle();
                settled = ok;

                // 批次4X（2026-12-07）：胜负音效——结算成立才播（拒绝路径不响）。
                if (ok) AudioService.PlayBattleSfx(won ? AudioService.SfxRoundWin : AudioService.SfxRoundLose);

                Log(ok
                    ? $"R{settledRound} 结算完成（{_gateReason}）：{(won ? "胜" : "败")} → {_session.Phase}"
                    : "结算被拒");
                if (_session.RunOver) Log("对局终局——点「重开一局」换种子再来");
            }

            // 4U3 修复（2026-11-26 用户反馈）：结算即进备战。旧流程相位停在 Settlement、直到玩家再点
            // 「开战」才 StartPrep——备战期操作门禁（拖拽/买卖/穿戴）只认 Prep，表现为「回备战后
            // 全部失效」。转场揭幕前进相位，玩家回备战看到的就是可交互的备战期；终局不推进。
            if (_session != null && !_session.RunOver && _session.Phase == GamePhase.Settlement)
            {
                if (_session.StartPrep()) Log($"R{_session.Round} 备战开启（结算即进备战）");
            }

            _previewer?.Release();   // 播完即释放（#23②）——流与快照容量留给下一场
            _previewer = null;
            _busy = false;

            // 4U4：回合结算面板——开闸后盖在战台上，点「结算」才转场回备战（用户拍板"确认后进下一回合"）。
            // 无结算（异常路径）直通转场，防流程卡死。
            if (settled && _session != null)
            {
                var info = new RoundEndInfo(settledRound, won,
                    _preGold, _session.Eco.Gold - _preGold,
                    _preXp, _session.Eco.XpTotal - _preXp,
                    _preHp, _session.PlayerHp - _preHp);
                _roundEnd.Present(info, TransitionToPrep);
                UiRoot.Panels.Open(PanelId.Settlement);
            }
            else
            {
                TransitionToPrep();   // 战→备转场（fire-and-forget：遮罩盖屏→切顶视→揭幕）
            }
        }

        // ─────────────────────── 4U4：战斗三键 / 离开游戏 ───────────────────────

        /// <summary>速率设定（战斗操作条与调试面板共用）：写播放器旋钮 + 记忆偏好（跨场生效）。</summary>
        private void SetRate(float rate)
        {
            if (_player == null) return;
            _player.Rate = rate;
            _desiredRate = rate;
            if (rate > 0f) _prePauseRate = rate;
        }

        /// <summary>暂停切换（BattlePanel.stopBtn）：非暂停 → 记住当前速率并归零；暂停中 → 还原记住的速率（缺省 1×）。</summary>
        private void TogglePause()
        {
            if (_player == null) return;
            if (Mathf.Approximately(_player.Rate, 0f))
                SetRate(_prePauseRate <= 0f ? 1f : _prePauseRate);
            else
            {
                _prePauseRate = _player.Rate;
                SetRate(0f);
            }
        }

        /// <summary>离开当前游戏（4U4 设置面板「离开游戏」）：放弃本局回开始界面（阶段4 口径）。
        /// 面板必须先清再切场景——FGUI 的 Stage 跨场景存活（DontDestroyOnLoad），
        /// 登记表不清的话新一局登记同 PanelId 会撞「已登记」。</summary>
        private void AbandonRun()
        {
            Debug.Log("[BattleRoot] 离开当前游戏 → 清面板 + 回开始界面（放弃本局）");
            _gate = null;
            _busy = false;
            UiRoot.Panels.CloseAll();
            UiRoot.Panels.Clear();
            SceneFlowDriver.Instance?.BackToStart();
        }

        /// <summary>4U3 战→备转场（fire-and-forget）：遮罩盖稳后【清战斗演员 + 恢复场上按钮卡摆放 +
        /// 恢复备战组显示（BKClip 底图等）】再切顶视揭幕——玩家回备战看到的正是
        /// 「战斗未开始时的按钮棋子」（用户拍板 2026-11-21）。</summary>
        private async void TransitionToPrep()
        {
            if (_transitioning || _cameraDirector == null)
            {
                // 降级：无转场直清直建（正常流程不可达）
                ClearBattleStage();
                _boardCards?.Rebuild();
                _hud?.SetPhaseVisual(true);
                _cameraDirector?.Apply(CameraDirector.Pose.Prep);
                return;
            }
            _transitioning = true;
            try
            {
                UiRoot.Overlay.Show();
                await Task.Delay(350);

                // 批次4X（2026-12-07）：回备战 = 轻松BGM（用户口径：备战期播「轻松BGM」）。
                AudioService.PlayMusic(AudioService.BgmPrep);

                ClearBattleStage();          // 战斗演员退场（空 BeginBattle——秒胜链同款清台路径）
                _boardCards?.Rebuild();      // 按钮卡恢复（结算期即见；进 Prep 事件不会重建——转场是唯一入口）
                _hud?.SetPhaseVisual(true);  // 备战组归来（底图/棋盘/备战席/背包/晶矿区）
                _cameraDirector.Apply(CameraDirector.Pose.Prep);
                await Task.Delay(250);
                UiRoot.Overlay.Hide();
            }
            finally
            {
                _transitioning = false;
            }
        }

        private PlannerTimingTable BuildTimingTable(BattlePreviewResult result, Dictionary<int, ResolvedUnitVisual> visuals)
        {
            // 兜底：缺视觉数据的单位沿用占位时刻（规划全函数——宁可占位慢，不可半路炸）
            var fallback = new UnitTiming
            {
                AttackDuration = 0.45f, AttackHitPercent = 0.5f,
                CastDuration = UnitActorConfig.CastDuration, CastHitPercent = 0.5f,
                MoveDuration = 0.30f, DeathDuration = 0.40f,
            };
            var table = new PlannerTimingTable(fallback);
            if (result.Snapshots == null || result.Snapshots.Count == 0) return table;

            // C-2（2026-11-18 拍板）：流推导实际攻隔——攻速类加成（羁绊/装备/buff）让运行时
            // 攻隔短于按基础攻隔截的动画窗，动画比节拍长则每击把 busy 锁存超支（R14 实测
            // 巨兽每击 0.18s×66 击=12s 漂移）；AttackDuration 取素材窗与观察值中较短者
            var attackIntervals = ObserveAttackIntervals(result.Stream);

            // 真数据逐单位喂（#23⑥ 同一份数据两边各算各的：这里的时长=播放器换帧的同一窗）
            SnapshotUnit[] units = result.Snapshots[0].Units;
            for (int i = 0; i < units.Length; i++)
            {
                int id = units[i].UnitId;
                if (!visuals.TryGetValue(id, out ResolvedUnitVisual v)) continue;
                float atkDur = attackIntervals.TryGetValue(id, out float iv)
                    ? Math.Min(v.AttackDuration, iv)
                    : v.AttackDuration;
                table.Set(id, new UnitTiming
                {
                    AttackDuration = atkDur,
                    AttackHitPercent = v.AttackHitPercent,
                    CastDuration = UnitActorConfig.CastDuration,   // C-1（2026-11-18）：施法独立短窗，不复用攻击窗
                    CastHitPercent = v.AttackHitPercent,
                    MoveDuration = v.MoveDuration,
                    DeathDuration = v.DeathDuration,
                });
            }
            return table;
        }

        /// <summary>流推导实际攻隔（C-2）：单遍扫流，返回 unitId → 全程最小相邻攻击间隔（秒）。
        /// 取最小值的原因：浮点攻击条 tick 化后观察间隔 ≥ 真实攻隔，钳到观察最小值恰好零锁存；
        /// 攻速 buff 战斗内动态变化时最小值自动覆盖最快节拍。攻击不足 2 次的单位不出现
        /// （证据不足，钳制不适用，沿用素材窗）；含施法/首击的长间隔自动被最小值忽略。</summary>
        private static Dictionary<int, float> ObserveAttackIntervals(BattleEventStream stream)
        {
            var prevTick = new Dictionary<int, int>();
            var minGap = new Dictionary<int, float>();
            for (int i = 0; i < stream.Count; i++)
            {
                StreamItem it = stream[i];
                if (it.Kind != StreamEventKind.UnitAttacked) continue;
                if (prevTick.TryGetValue(it.IdA, out int prev))
                {
                    float gap = (it.Tick - prev) * GameConst.TickSeconds;
                    if (!minGap.TryGetValue(it.IdA, out float cur) || gap < cur) minGap[it.IdA] = gap;
                }
                prevTick[it.IdA] = it.Tick;
            }
            return minGap;
        }

        // ─────────────────────── 调试面板 ───────────────────────

        private void OnGUI()
        {
            var panel = new Rect(12f, 12f, 372f, 366f);
            GUI.Box(panel, "自走棋 · 战台调试（批次4U1）");

            float y = panel.y + 26f;
            if (_session == null)
            {
                GUI.Label(new Rect(panel.x + 16f, y, 340f, 22f), "会话未建立");
                return;
            }

            string state = _session.RunOver
                ? $"对局终局（{( _lastWon ? "胜" : "败" )}）"
                : $"R{_session.Round} · {_session.Phase}";
            GUI.Label(new Rect(panel.x + 16f, y, 340f, 22f), $"状态：{state} · 种子 {_seed}");
            y += 24f;

            // 主按钮（与 FGUI 开战键共用 CanStartBattle；Settlement 入口保留给调试推进）
            bool canPlay = !_busy && !_session.RunOver
                && (_session.CanStartBattle || _session.Phase == GamePhase.Settlement);
            GUI.enabled = canPlay;
            if (GUI.Button(new Rect(panel.x + 16f, y, 170f, 30f), "开战（预演+播放）"))
                PlayNext();
            GUI.enabled = true;
            if (_session.RunOver)
            {
                if (GUI.Button(new Rect(panel.x + 196f, y, 160f, 30f), "重开一局（换种子）"))
                {
                    _seed++;
                    _view.BeginBattle(null, null, ProjectileEffectPlan.Empty, _charIdByUnit);
                    _log.Clear();
                    NewRun();
                }
            }
            y += 36f;

            // 速率旋钮（0=暂停 / 0.5 / 1 / 2 同一旋钮）
            GUI.Label(new Rect(panel.x + 16f, y, 120f, 22f), $"速率 ×{_player.Rate:0.0#}");
            y += 22f;
            DrawRateButton(panel.x + 16f, y, "暂停", 0f);
            DrawRateButton(panel.x + 96f, y, "0.5×", 0.5f);
            DrawRateButton(panel.x + 176f, y, "1×", 1f);
            DrawRateButton(panel.x + 256f, y, "2×", 2f);
            y += 30f;

            // 时间轴进度
            float progress = _player.Progress;
            GUI.Box(new Rect(panel.x + 16f, y, 340f, 18f), "");
            GUI.Box(new Rect(panel.x + 16f, y, 340f * progress, 18f), "");
            y += 22f;
            GUI.Label(new Rect(panel.x + 16f, y, 340f, 22f),
                $"播放 {_player.Time:F1}s / {_player.Makespan:F1}s · 节点 {_player.DispatchedCount}/{_player.TotalCount}（封口 {_player.CappedCount}）");
            y += 22f;
            GUI.Label(new Rect(panel.x + 16f, y, 340f, 22f),
                $"场上 {_view.ActorCount} 体（阵亡 {_view.DeadCount}）· 矿 {_view.OreCount} 个");
            y += 22f;
            GUI.Label(new Rect(panel.x + 16f, y, 340f, 22f),
                $"弹体 {_view.ProjectileSpawnCount}（在途 {_view.InFlightCount}）· 特效 {_view.EffectSpawnCount}");
            y += 22f;
            GUI.Label(new Rect(panel.x + 16f, y, 340f, 22f), GateStatusLine());
            y += 26f;

            // 日志尾
            GUI.Label(new Rect(panel.x + 16f, y, 340f, 22f), "—— 运行日志 ——");
            y += 20f;
            int from = Math.Max(0, _log.Count - 7);
            for (int i = from; i < _log.Count; i++)
            {
                GUI.Label(new Rect(panel.x + 16f, y, 340f, 20f), _log[i]);
                y += 19f;
                if (y > panel.yMax - 18f) break;
            }
        }

        /// <summary>闸门状态行（面板观察口：关=播放/排空中，开=已结算，闲=未开战）。</summary>
        private string GateStatusLine()
        {
            if (_gate == null)
                return string.IsNullOrEmpty(_gateReason) ? "闸门：闲（未开战）" : $"闸门：开（{_gateReason}）";
            if (!_player.IsFinished)
                return "闸门：关 · 播放中（事件流未投完）";
            float t = _player.Time;
            return $"闸门：关 · 排空中 · 动作{_view.BusyActionCountAt(t)} 特效{_view.ActiveEffectCount} " +
                   $"飘字{_view.ActiveFloatCount} 待发{_view.PendingVisualFireCount} 在途弹{_view.InFlightCount} 倒地{_view.PendingDeathCountAt(t)}";
        }

        private void DrawRateButton(float x, float y, string label, float rate)
        {
            bool active = Mathf.Approximately(_player.Rate, rate);
            GUI.enabled = !active;
            if (GUI.Button(new Rect(x, y, 72f, 26f), active ? $"[{label}]" : label))
            {
                _player.Rate = rate;
                _desiredRate = rate;   // 4E：倍速偏好跨场记忆
            }
            GUI.enabled = true;
        }

        private void Log(string line)
        {
            _log.Add(line);
            Debug.Log($"[BattleRoot] {line}");
        }
    }
}
