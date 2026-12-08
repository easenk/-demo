using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using YooAsset;

namespace AutoChess.Runtime
{
    /// <summary>
    /// YooAsset 加载门面（AOT 侧）——**多包版**（2026-12-06 用户拍板按使用场景与生命周期分三包：
    /// CorePackage 首包内置 / StartPackage 开始界面 / BattlePackage 战斗）。
    /// 为什么需要它：YooAsset 取货 API 是泛型的（LoadAssetAsync&lt;T&gt;）。热更代码直接调
    /// AOT 泛型方法会踩 HybridCLR 的"AOT 泛型补充元数据"坑（真机上缺实例化直接崩）。
    /// 门面把包/版本/清单的复杂度封死在 AOT 内，热更区只见简单签名。
    /// 多包口径：每个包独立清单、独立初始化；location 只在"自己的包"里解析。
    /// 不带包名的重载 = 按 location 在各就绪包里探测（首次探测后缓存归属）——迁移期兜底，
    /// 新代码一律显式传包名（见 ScenePackages）。
    /// </summary>
    public static class AssetService
    {
        private static readonly Dictionary<string, ResourcePackage> Packages =
            new Dictionary<string, ResourcePackage>(4);

        /// <summary>location → 所属包名（无包名重载的探测结果缓存）。</summary>
        private static readonly Dictionary<string, string> LocationOwner =
            new Dictionary<string, string>(512);

        private static SceneHandle _sceneHandle;   // 句柄必须长期持有：否则场景可能被误判闲置而卸载
        private static bool _sceneLoadRequested;   // 本次请求已发出（失败路径下句柄可能为 null）
        private static string _sceneLoadLocation;

        /// <summary>至少一个包就绪（旧单包时代的兼容判据）。</summary>
        public static bool IsReady { get { return Packages.Count > 0; } }

        public static bool IsPackageReady(string packageName)
        {
            return !string.IsNullOrEmpty(packageName) && Packages.ContainsKey(packageName);
        }

        /// <summary>幂等确保某包就绪（未就绪则完整初始化）。热更侧在"用之前"调它。</summary>
        public static IEnumerator EnsurePackage(string packageName)
        {
            if (IsPackageReady(packageName)) yield break;
            yield return InitializePackage(packageName);
        }

        /// <summary>五步初始化链（编辑器=EditorSimulate 彩排：内存里模拟构建，不落盘）。
        /// 每个包各跑一遍；同一个包重复调用 = 直接返回（幂等）。</summary>
        public static IEnumerator InitializePackage(string packageName)
        {
            if (IsPackageReady(packageName)) yield break;
            if (string.IsNullOrEmpty(packageName))
            { Debug.LogError("[AssetService] 包名不能为空"); yield break; }

            if (YooAssets.IsInitialized == false)                      // ① 全局开关，全工程只开一次
                YooAssets.Initialize();

            ResourcePackage package = YooAssets.CreatePackage(packageName);

            var buildResult = EditorSimulateBuildInvoker.Build(       // ② 彩排：按本包的收集器配置模拟构建
                packageName,
                (int)(ScenePackages.IsRawPackage(packageName)
                    ? EBundleType.VirtualRawBundle      // 原生文件包（音频 bank，PackRawFile）
                    : EBundleType.VirtualAssetBundle)); // 普通资源包
            var options = new EditorSimulateModeOptions();
            options.EditorFileSystemParameters =
                FileSystemParameters.CreateDefaultEditorFileSystemParameters(buildResult.PackageRootDirectory);
            var initOp = package.InitializePackageAsync(options);
            yield return initOp;
            if (initOp.Status != EOperationStatus.Succeeded)
            { Debug.LogError($"[AssetService] 包初始化失败[{packageName}]: {initOp.Error}"); yield break; }

            var versionOp = package.RequestPackageVersionAsync();     // ③ 问"当前该用哪个版本"
            yield return versionOp;
            if (versionOp.Status != EOperationStatus.Succeeded)
            { Debug.LogError($"[AssetService] 请求包版本失败[{packageName}]: {versionOp.Error}"); yield break; }

            var manifestOp = package.LoadPackageManifestAsync(       // ④ 装载清单——装完才有"货架"
                new LoadPackageManifestOptions(versionOp.PackageVersion, 60));
            yield return manifestOp;
            if (manifestOp.Status != EOperationStatus.Succeeded)
            { Debug.LogError($"[AssetService] 装载清单失败[{packageName}]: {manifestOp.Error}"); yield break; }

            Packages[packageName] = package;                          // ⑤ 登记（此后 IsPackageReady 为真）
            Debug.Log($"[AssetService] 资源包就绪: {packageName} v{versionOp.PackageVersion}（EditorSimulate）");
        }

        /// <summary>加载场景（Single：替换当前活动场景）。不带包名版 = 探测归属（迁移期兜底）。</summary>
        public static void LoadScene(string location)
        {
            LoadScene(null, location);
        }

        /// <summary>加载场景（指定包）。location = 资产路径去扩展名（SupportExtensionless=1）。
        /// 为什么必须指定包：location 只在该包的清单里解析，拿错包直接 Location is invalid。
        /// 2026-12-08：改为「发出请求 + 记录句柄」，完成/进度/失败由下方只读属性查询——
        /// 热更侧不需要引用 YooAsset 的类型也能驱动加载遮罩（门面封死泛型与句柄的既有哲学）。</summary>
        public static void LoadScene(string packageName, string location)
        {
            ResetSceneLoad();

            ResourcePackage package = ResolvePackage(packageName, location);
            if (package == null)
            {
                Debug.LogError($"[AssetService] 没有可用的资源包承载场景: {location}");
                _sceneLoadRequested = true;   // 请求已发出但失败——调用方按 SceneLoadFailed 处理
                return;
            }

            _sceneLoadLocation = location;
            _sceneHandle = package.LoadSceneAsync(location);
            _sceneLoadRequested = true;
            Debug.Log($"[AssetService] 场景加载请求已发出: {location}（包={package.PackageName}）");
        }

        /// <summary>场景加载请求已发出且尚未完成（含场景激活帧）。</summary>
        public static bool IsSceneLoading
        {
            get { return _sceneLoadRequested && (_sceneHandle == null || !_sceneHandle.IsDone); }
        }

        /// <summary>场景加载已完成且成功（句柄完成 + 状态 Succeeded）。</summary>
        public static bool IsSceneLoadDone
        {
            get
            {
                return _sceneLoadRequested && _sceneHandle != null && _sceneHandle.IsDone
                       && _sceneHandle.Status == EOperationStatus.Succeeded;
            }
        }

        /// <summary>场景加载失败（请求发出却没有句柄 = 包不可用；或句柄完成但状态 Failed）。
        /// 为什么必须可查：加载遮罩期间失败若只打日志，玩家就永远卡在遮罩后面。</summary>
        public static bool SceneLoadFailed
        {
            get
            {
                if (!_sceneLoadRequested) return false;
                if (_sceneHandle == null) return true;
                return _sceneHandle.IsDone && _sceneHandle.Status == EOperationStatus.Failed;
            }
        }

        /// <summary>场景加载进度 0~1（未开始或失败 = 0；完成 = 1）。</summary>
        public static float SceneLoadProgress
        {
            get
            {
                if (!_sceneLoadRequested || _sceneHandle == null) return 0f;
                return _sceneHandle.IsDone ? 1f : Mathf.Clamp01(_sceneHandle.Progress);
            }
        }

        /// <summary>场景加载失败原因（无失败时为空串）。</summary>
        public static string SceneLoadError
        {
            get { return _sceneHandle != null ? _sceneHandle.Error : "包不可用（见前一条错误日志）"; }
        }

        /// <summary>最近一次请求加载的场景 location（诊断用；空 = 没发过请求）。</summary>
        public static string SceneLoadLocation
        {
            get { return _sceneLoadLocation ?? string.Empty; }
        }

        /// <summary>清空场景加载状态（下一次 LoadScene 会自动清，手工调只用于异常收尾）。</summary>
        public static void ResetSceneLoad()
        {
            _sceneHandle = null;
            _sceneLoadRequested = false;
            _sceneLoadLocation = null;
        }

        /// <summary>同步加载单个资产（角色 SO / 材质 / 特效预制体 / FGUI 包资源）。
        /// 为什么是非泛型签名：热更代码直接调 YooAsset 泛型方法会踩 AOT 泛型补充元数据坑——
        /// 门面封死泛型、热更侧拿到 UnityEngine.Object 后自行 cast（cast 在热更程序集内完成，无坑）。
        /// 句柄不释放=资产常驻（会话级缓存语义）。</summary>
        public static Object LoadAsset(string location)
        {
            return LoadAsset(null, location);
        }

        /// <summary>同步加载单个资产（指定包）。</summary>
        public static Object LoadAsset(string packageName, string location)
        {
            ResourcePackage package = ResolvePackage(packageName, location);
            if (package == null)
            { Debug.LogError($"[AssetService] 没有可用的资源包承载资产: {location}"); return null; }

            AssetHandle handle = package.LoadAssetSync(location);
            if (handle == null || handle.AssetObject == null)
            {
                Debug.LogError($"[AssetService] 资产加载失败: {location}（包={package.PackageName}）");
                return null;
            }
            return handle.AssetObject;
        }

        /// <summary>定位承载该 location 的包：显式包名优先；否则按清单探测并缓存归属。</summary>
        private static ResourcePackage ResolvePackage(string packageName, string location)
        {
            if (!string.IsNullOrEmpty(packageName))
            {
                ResourcePackage named;
                if (Packages.TryGetValue(packageName, out named)) return named;
                Debug.LogError($"[AssetService] 包未初始化: {packageName}（调用方须先 EnsurePackage）");
                return null;
            }

            string owner;
            ResourcePackage cached;
            if (LocationOwner.TryGetValue(location, out owner) && Packages.TryGetValue(owner, out cached))
                return cached;

            foreach (var pair in Packages)
            {
                // 注意：GetAssetInfo 对"查无此址"也返回非 null 对象（带 Error），
                // 必须用 IsLocationValid 判定，否则永远命中第一个包（2026-12-06 实抓）。
                if (pair.Value.IsLocationValid(location))
                {
                    LocationOwner[location] = pair.Key;
                    return pair.Value;
                }
            }
            return null;
        }
    }
}
