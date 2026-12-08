using System.Collections;
using AutoChess.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace AutoChess.Presentation
{
    /// <summary>三段场景流驱动器（批次4S 骨架，P4-4）。
    /// Bootstrap → Start → Main 的推进、Start 侧临时开始按钮都由它承担。
    /// 为什么跨场景存活：它生于 Bootstrap（移交瞬间），Single 模式加载会卸掉
    /// Bootstrap 的全部内容——不挂 DontDestroyOnLoad 就会在第一跳时陪葬。
    /// 4U1：FGUI 开始界面替换临时按钮（ClickStartGame 保留为统一入口）；
    /// 4B2：Main 侧战台组合根 BattleRoot 接管；
    /// 4U4：驱动器改为常驻（不再自毁）——支持「离开当前游戏 → 回开始界面 → 再开一局」闭环。
    /// 2026-12-06 分包：每次跳转前先 EnsurePackage 目标包（StartPackage / BattlePackage），
    /// 首包 CorePackage 之外的两包按生命周期懒加载——场景只在"自己的包"清单里能解析。
    /// 2026-12-08 转场升级（用户拍板）：两跳全部改成「句柄驱动 + 常驻遮罩」——
    /// 遮罩在 EnsurePackage 之前就打开（真机首次下载战斗包的耗时正是要盖住的窗口），
    /// 进度取自 YooAsset 场景句柄（AssetService 门面暴露，热更侧不引用 YooAsset 类型），
    /// 失败有可见出口（不再只打日志让玩家卡在遮罩后面）。</summary>
    public sealed class SceneFlowDriver : MonoBehaviour
    {
        private const string StartScenePath = ScenePackages.StartSceneLocation + ".scene";
        private const string MainScenePath = ScenePackages.MainSceneLocation + ".scene";

        /// <summary>场景加载等待上限（秒）：超过按失败处理，避免内存吃紧时加载卡死把遮罩永远盖着。</summary>
        private const float SceneLoadTimeoutSeconds = 30f;

        /// <summary>常驻单例（4U4：BattleRoot 的「离开游戏」经它回开始界面）。</summary>
        public static SceneFlowDriver Instance { get; private set; }

        private bool _mainRequested;
        private string _envProbedPath;   // 已按天空盒重算过环境光探针的场景路径（见 Update 内注释）

        private void Awake()
        {
            Instance = this;
        }

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
        }

        private IEnumerator Start()
        {
            _envProbedPath = SceneManager.GetActiveScene().path;   // 当前=Bootstrap，编辑器已算好探针，跳过

            // 第一跳前确保开始包就绪（首包只含常驻资源；开始界面资源到这一跳才装）
            yield return AssetService.EnsurePackage(ScenePackages.Start);
            if (!AssetService.IsPackageReady(ScenePackages.Start))
            {
                Debug.LogError("[SceneFlow] 开始包初始化失败，场景流停在 Bootstrap");
                yield break;
            }

            // 第一跳：Bootstrap → Start（开始界面场景）。
            // 2026-12-08 用户澄清：开屏（点游戏图标）→ 开始界面【不用】这块加载遮罩，另做加载表现；
            // 遮罩只服务游戏内两跳「开始→备战」与「离开→开始」。
            AssetService.LoadScene(ScenePackages.Start, ScenePackages.StartSceneLocation);
            Debug.Log($"[SceneFlow] 场景流启动 → 请求加载 Start: {ScenePackages.StartSceneLocation}（包={ScenePackages.Start}）");
        }

        private void OnGUI()
        {
            if (_mainRequested) return;
            if (SceneManager.GetActiveScene().path != StartScenePath) return;   // Start 未就位前不亮按钮

            // 临时开始按钮（IMGUI 占位，4U1 由 FGUI 开始界面替换）
            var rect = new Rect(Screen.width * 0.5f - 110f, Screen.height * 0.62f, 220f, 64f);
            if (GUI.Button(rect, "开始游戏"))
                ClickStartGame();
        }

        /// <summary>点击"开始游戏"的统一入口（4U1 的 FGUI 按钮与验收脚本都走这里）。</summary>
        public void ClickStartGame()
        {
            if (_mainRequested) return;
            _mainRequested = true;
            StartCoroutine(EnterBattleFlow());
        }

        /// <summary>第二跳：Start → Main（战台）。
        /// 揭幕不在这里：交给 BattleRoot（战台与 UI 都装配完才 Hide）——否则玩家会看到一瞬空战台。</summary>
        private IEnumerator EnterBattleFlow()
        {
            UiRoot.Overlay.Show();

            // 批次4X（2026-12-07）：战斗音效 bank 随战斗包装好（Battle/Flow/BattleMusic）——
            // 必须在进战台前装完，否则开战第一声（挥砍/命中）会因为 bank 没就位而静默。
            // 顺序纪律：bank 资产住在 BattlePackage 里 → 必须等包就绪之后才能取（onPackageReady 回调）。
            yield return LoadSceneWithProgress(ScenePackages.Battle, ScenePackages.MainSceneLocation,
                () => AudioService.LoadBattleBanks());

            // 失败复位：让玩家能再点一次「开始游戏」（遮罩已由 LoadSceneWithProgress 收起）；
            // 成功则保持 true 直到 Update 消费本跳（装配 BattleRoot 后归零）。
            if (!AssetService.IsSceneLoadDone) _mainRequested = false;
        }

        private void Update()
        {
            var path = SceneManager.GetActiveScene().path;

            // 2026-12-08：转场遮罩的显示进度按帧推进（假进度爬升 + 真实进度取大）。
            // 为什么由这里驱动：本驱动器常驻且每帧都在；GTween 在编辑器里会瞬间到位，看不到过程。
            UiRoot.Overlay?.Tick();

            // 场景激活后按本场景的天空盒重算环境光探针。
            // 为什么必须补：Unity 只在"编辑器打开场景"时自动按天空盒算环境光探针，
            // 运行时 LoadScene 切场景不重算——不补这刀，链路进入的场景探针全零、
            // 天空盒环境光整段缺失，画面比直接打开明显发暗（2026-11-04 实测抓回）。
            if (path != _envProbedPath)
            {
                DynamicGI.UpdateEnvironment();
                _envProbedPath = path;
                UiRoot.RefreshCameraStack();   // 4U0：Single 加载换了主相机——FGUI 的 Stage 相机重挂进新主相机渲染栈
                Debug.Log($"[SceneFlow] 场景激活，环境光探针按本场景天空盒重算: {path}");
            }

            // ── 自愈式装配（2026-12-08 重构，取代「消费 _mainRequested」的旧做法）──
            // 旧做法的坑（对抗测试实抓）：装配靠一个"会被消费掉的 bool"，在「离开后立刻再开始」这类
            // 场景重载竞态下，bool 会在旧 Main 上被提前消费，等场景真正重载后没有请求再触发装配
            // → 空战台 + 遮罩卡死。改成状态驱动：**只要 Main 激活且没有 BattleRoot 就补建**，
            // 与请求标记解耦，任何时序下都能自愈；BattleRoot 存在则天然不重复（防二次装配）。
            if (path == MainScenePath && GameObject.Find("BattleRoot") == null)
            {
                var rootGo = new GameObject("BattleRoot");
                rootGo.AddComponent<BattleRoot>();
                _mainRequested = false;   // 请求已兑现（仅用于按钮门禁/遮罩判定，不再决定装配）
                Debug.Log("[SceneFlow] Main 战台已就位 → 装配 BattleRoot 组合根");
            }

            // 2026-12-08 口径修正（用户澄清）：遮罩服务「Start→Main」与「Main→Start」两跳，
            // 只有「Bootstrap→Start」（点图标进游戏到开始界面）不用、另做加载表现。
            // 旧「在 Start 且无进战斗请求就收遮罩」的兜底已退役——它会误杀回程遮罩的最短展示尾巴。
            // 揭幕责任闭环在两条流程协程各自尾部（EnterBattleFlow 交 BattleRoot / BackToStartFlow 自收），
            // 失败/超时路径也各自 Hide，不再有"没人揭幕"的悬空窗口。
        }

        /// <summary>离开当前游戏（4U4 设置面板「离开游戏」）：放弃本局、回开始界面重选（阶段4 口径）。
        /// 面板清理在本方法内做（FGUI 的 Stage 跨场景存活，登记表必须先清再切场景）。
        /// 2026-12-08 口径修正：回程同样盖加载遮罩（用户澄清「不用」仅指 Bootstrap→Start 开屏那一跳）。</summary>
        public void BackToStart()
        {
            _mainRequested = false;
            StartCoroutine(BackToStartFlow());
        }

        private IEnumerator BackToStartFlow()
        {
            // 回程遮罩：与进战斗同规格（句柄进度 + 最短展示）。Show 会重置计时，
            // 即便此刻遮罩正挂着（例如进战斗加载中途被离开打断）也是重新起算，无害。
            UiRoot.Overlay.Show();
            Debug.Log("[SceneFlow] 离开当前游戏 → 请求加载 Start（开始界面）");

            // 批次4X（用户 2026-12-07 明确要求）：回开始界面重播「开始加载BGM」。
            // 挂 onPackageReady：开始包就绪后才播（与进战斗挂 bank 同一个插入点语义）。
            yield return LoadSceneWithProgress(ScenePackages.Start, ScenePackages.StartSceneLocation,
                () => AudioService.PlayMusic(AudioService.BgmStart));

            // 最短展示尾巴：编辑器模拟回程只要 1~2 帧，不压一下玩家看不到加载界面。
            // 失败/超时路径 LoadSceneWithProgress 已 Hide（MinShowRemaining 归 0），这里自然跳过。
            while (UiRoot.Overlay.MinShowRemaining > 0f) yield return null;

            //  guarded 揭幕：若最短展示期间玩家已点「开始游戏」重新进战斗（_mainRequested=true），
            // 遮罩所有权已移交 EnterBattleFlow/BattleRoot，这里不能再 Hide（否则会提前揭掉新一跳的遮罩）。
            if (!_mainRequested) UiRoot.Overlay.Hide();
        }

        /// <summary>确保包就绪 → 请求加载 → 按句柄轮询进度；失败自动收起遮罩并复位。
        /// 服务「Start→Main」与「Main→Start」两跳（2026-12-08 口径修正）；Bootstrap→Start 开屏不用。
        /// onPackageReady：包就绪、场景加载之前的插入点（战斗音效 bank / 开始 BGM 挂这里）。</summary>
        private IEnumerator LoadSceneWithProgress(string packageName, string location,
            System.Action onPackageReady = null)
        {
            // 包初始化（真机 = 下载）阶段没有细粒度进度可读：遮罩靠转动动画表达"在动"。
            yield return AssetService.EnsurePackage(packageName);
            if (!AssetService.IsPackageReady(packageName))
            {
                Debug.LogError($"[SceneFlow] 包不可用，取消跳转: {packageName}");
                UiRoot.Overlay.Hide();
                yield break;
            }

            onPackageReady?.Invoke();

            AssetService.LoadScene(packageName, location);
            // 失败也要出循环：LoadScene 解析不到包时句柄为 null，IsSceneLoading 恒 true——
            // 不带失败判据会在这里死循环，遮罩永远盖着（2026-12-08 排查发现的隐患）。
            // 再加超时保险：内存吃紧时加载可能偶发卡死，超时按失败处理（收遮罩、恢复按钮）；
            // 即便加载迟到完成，Update 的自愈装配仍会把 BattleRoot 补上，不会留空战台。
            float loadStart = Time.unscaledTime;
            while (AssetService.IsSceneLoading && !AssetService.SceneLoadFailed)
            {
                if (Time.unscaledTime - loadStart > SceneLoadTimeoutSeconds)
                {
                    Debug.LogError($"[SceneFlow] 场景加载超时（{SceneLoadTimeoutSeconds}s）: {location}");
                    UiRoot.Overlay.Hide();
                    yield break;
                }
                UiRoot.Overlay.SetProgress(AssetService.SceneLoadProgress);
                yield return null;
            }

            if (AssetService.SceneLoadFailed)
            {
                Debug.LogError($"[SceneFlow] 场景加载失败: {location} —— {AssetService.SceneLoadError}");
                UiRoot.Overlay.Hide();
                yield break;
            }

            UiRoot.Overlay.SetProgress(1f);
            yield return null;   // 让新场景的 Awake/Start 先跑一帧，再交给 Update 装配 / 调用方揭幕
        }
    }
}
