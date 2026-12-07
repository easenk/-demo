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
    /// 首包 CorePackage 之外的两包按生命周期懒加载——场景只在"自己的包"清单里能解析。</summary>
    public sealed class SceneFlowDriver : MonoBehaviour
    {
        private const string StartScenePath = ScenePackages.StartSceneLocation + ".scene";
        private const string MainScenePath = ScenePackages.MainSceneLocation + ".scene";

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

            // 第一跳：Bootstrap → Start（开始界面场景）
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

        /// <summary>第二跳：确保战斗包就绪 → Start → Main（战台）。</summary>
        private IEnumerator EnterBattleFlow()
        {
            yield return AssetService.EnsurePackage(ScenePackages.Battle);
            if (!AssetService.IsPackageReady(ScenePackages.Battle))
            {
                Debug.LogError("[SceneFlow] 战斗包初始化失败，取消进入战台");
                _mainRequested = false;
                yield break;
            }

            Debug.Log("[SceneFlow] 开始游戏 → 请求加载 Main（战台）");

            // 批次4X（2026-12-07）：战斗音效 bank 随战斗包装好（Battle/Flow/BattleMusic）——
            // 必须在进战台前装完，否则开战第一声（挥砍/命中）会因为 bank 没就位而静默。
            AudioService.LoadBattleBanks();

            AssetService.LoadScene(ScenePackages.Battle, ScenePackages.MainSceneLocation);   // 第二跳：Start → Main
        }

        private void Update()
        {
            var path = SceneManager.GetActiveScene().path;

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

            // 使命完成检测：Main 已成为活动场景 → 装配战台组合根（4B2 BattleRoot）。
            // 4U4：驱动器不再自毁——本跳标记消费（_mainRequested 归零）后常驻，回开始界面可再开一局。
            if (_mainRequested && path == MainScenePath)
            {
                var rootGo = new GameObject("BattleRoot");
                rootGo.AddComponent<BattleRoot>();
                _mainRequested = false;
                Debug.Log("[SceneFlow] Main 战台已就位 → 装配 BattleRoot 组合根");
            }
        }

        /// <summary>离开当前游戏（4U4 设置面板「离开游戏」）：放弃本局、回开始界面重选（阶段4 口径）。
        /// 面板清理归调用方（FGUI 的 Stage 跨场景存活，登记表必须先清再切场景）。</summary>
        public void BackToStart()
        {
            _mainRequested = false;
            StartCoroutine(BackToStartFlow());
        }

        private IEnumerator BackToStartFlow()
        {
            yield return AssetService.EnsurePackage(ScenePackages.Start);
            if (!AssetService.IsPackageReady(ScenePackages.Start))
            {
                Debug.LogError("[SceneFlow] 开始包不可用，无法返回开始界面");
                yield break;
            }
            Debug.Log("[SceneFlow] 离开当前游戏 → 请求加载 Start（开始界面）");

            // 批次4X（用户 2026-12-07 明确要求）：从战斗场景回开始界面时，重新播放「开始加载BGM」。
            AudioService.PlayMusic(AudioService.BgmStart);

            AssetService.LoadScene(ScenePackages.Start, ScenePackages.StartSceneLocation);
        }
    }
}
