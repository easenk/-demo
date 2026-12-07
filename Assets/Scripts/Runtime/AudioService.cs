using System.Collections.Generic;
using FMOD.Studio;
using FMODUnity;
using UnityEngine;

namespace AutoChess.Runtime
{
    /// <summary>
    /// 音频门面（AOT 侧，批次4X，2026-12-07）。
    ///
    /// 职责：bank 装载 + BGM 播放/切换 + 一次性音效（含节流）+ VCA 音量。
    /// 为什么放 AOT：与 AssetService 同款"稳定门面"——热更 dll 重载不影响它，
    /// BGM 的 EventInstance 由静态字段持有 → 跨场景、跨局天然不断（场景切换不 stop 任何东西）。
    ///
    /// 分包口径（2026-12-07 方案A）：bank 已改名 .bytes（TextAsset），随普通收集器进包；
    /// 装载走 RuntimeManager.LoadBank(TextAsset)（内部 GetData&lt;byte&gt;() → loadBankMemory）。
    ///   CorePackage   → Master.strings / Master / UI / CoreMusic（启动即装，首包）
    ///   BattlePackage → Battle / Flow / BattleMusic（进战斗前装）
    /// Master.strings 必须最先装：事件字符串路径全靠它解析（缺了只能按 GUID 找）。
    /// </summary>
    public static class AudioService
    {
        // ── bank 定位（Res 路径制，去扩展名）──
        private const string LocMasterStrings = "Assets/Res/AudioCore/Master.strings";
        private const string LocMaster = "Assets/Res/AudioCore/Master";
        private const string LocUi = "Assets/Res/AudioCore/UI";
        private const string LocCoreMusic = "Assets/Res/AudioCore/CoreMusic";
        private const string LocBattle = "Assets/Res/AudioBattle/Battle";
        private const string LocFlow = "Assets/Res/AudioBattle/Flow";
        private const string LocBattleMusic = "Assets/Res/AudioBattle/BattleMusic";

        // ── BGM 事件（用户 2026-12-07 定：轻松=备战期 / 普通=除 Boss 外关卡 / Boss=Boss 关）──
        public const string BgmStart = "event:/CoreMusic/开始加载BGM";
        public const string BgmPrep = "event:/BattleMusic/轻松BGM";
        public const string BgmBattle = "event:/BattleMusic/普通战斗BGM";
        public const string BgmBoss = "event:/BattleMusic/Boss战斗BGM";

        // ── 一次性音效 ──
        public const string SfxButtonClick = "event:/UI/按钮点击";
        public const string SfxOreClick = "event:/UI/晶矿点击";
        public const string SfxSwing = "event:/Battle/Swing";
        public const string SfxHitPhysical = "event:/Battle/Hit/Physical";
        public const string SfxHitMagic = "event:/Battle/Hit/Magic";
        public const string SfxHitTrue = "event:/Battle/Hit/True";
        public const string SfxSkillCast = "event:/Battle/Skill/雷击";
        public const string SfxDeathRole = "event:/Battle/Death/RoleDeath";
        public const string SfxDeathMonster = "event:/Battle/Death/MosterDeath";
        public const string SfxRoundWin = "event:/Flow/回合胜利";
        public const string SfxRoundLose = "event:/Flow/回合失败";

        // ── VCA（用户 2026-12-07 新增的三个）──
        public const string VcaMusic = "vca:/BGM";
        public const string VcaBattleSfx = "vca:/BattleSFX";
        public const string VcaUiSfx = "vca:/UISFX";

        /// <summary>同一事件的最小播放间隔（秒）——群攻一次命中多人时不糊成噪音。
        /// 注意：FMOD 侧每个事件另有 Max Instances（用户已配，实测 1~3），这层是表现侧的第二道闸。</summary>
        private const float SfxMinInterval = 0.04f;

        private static readonly HashSet<string> LoadedBanks = new HashSet<string>();
        private static readonly Dictionary<string, float> SfxLastTime = new Dictionary<string, float>(24);

        private static EventInstance _music;
        private static bool _musicActive;
        private static string _musicPath;
        private static bool _warnedNoCoreBanks;
        private static bool _warnedNoBattleBanks;

        public static bool CoreBanksReady { get; private set; }
        public static bool BattleBanksReady { get; private set; }

        /// <summary>当前 BGM 事件路径（空=没在播）。</summary>
        public static string CurrentMusic => _musicPath;

        // ─────────────────────── bank 装载 ───────────────────────

        /// <summary>装载常驻 bank（启动时调，CorePackage 就绪之后）。幂等。</summary>
        public static bool LoadCoreBanks()
        {
            if (CoreBanksReady) return true;

            // 顺序不可换：strings 是事件路径表，必须先于其它 bank
            bool ok = LoadBank(LocMasterStrings, ScenePackages.Core)
                      & LoadBank(LocMaster, ScenePackages.Core)
                      & LoadBank(LocUi, ScenePackages.Core)
                      & LoadBank(LocCoreMusic, ScenePackages.Core);

            CoreBanksReady = ok;
            if (ok) Debug.Log("[AudioService] 常驻 bank 就绪：Master.strings / Master / UI / CoreMusic");
            else Debug.LogError("[AudioService] 常驻 bank 装载失败——检查 .bytes 是否已导入为 TextAsset、收集器是否 PackDirectory");
            return ok;
        }

        /// <summary>装载战斗 bank（进战斗前调，BattlePackage 就绪之后）。幂等。</summary>
        public static bool LoadBattleBanks()
        {
            if (BattleBanksReady) return true;
            if (!CoreBanksReady)
            {
                Debug.LogError("[AudioService] 常驻 bank 未加载，战斗 bank 也无法解析事件路径");
                return false;
            }

            bool ok = LoadBank(LocBattle, ScenePackages.Battle)
                      & LoadBank(LocFlow, ScenePackages.Battle)
                      & LoadBank(LocBattleMusic, ScenePackages.Battle);

            BattleBanksReady = ok;
            if (ok) Debug.Log("[AudioService] 战斗 bank 就绪：Battle / Flow / BattleMusic");
            else Debug.LogError("[AudioService] 战斗 bank 装载失败（检查 BattlePackage 是否就绪）");
            return ok;
        }

        private static bool LoadBank(string location, string packageName)
        {
            if (LoadedBanks.Contains(location)) return true;

            TextAsset bankAsset = AssetService.LoadAsset(packageName, location) as TextAsset;
            if (bankAsset == null)
            {
                Debug.LogError($"[AudioService] bank 资产取不到：{location}（包={packageName}）");
                return false;
            }

            try
            {
                RuntimeManager.LoadBank(bankAsset);   // 内部 GetData<byte>() → loadBankMemory
                LoadedBanks.Add(location);
                return true;
            }
            catch (System.Exception ex)
            {
                Debug.LogError($"[AudioService] bank 装载异常 {bankAsset.name}：{ex.Message}");
                return false;
            }
        }

        // ─────────────────────── BGM ───────────────────────

        /// <summary>播放/切换 BGM（同一路径重复调用=无操作）。切换是硬切——
        /// 调用点全在转场遮罩后（开始界面/进战斗/回开始），听感上不会突兀。</summary>
        public static void PlayMusic(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            if (_musicPath == path && _musicActive) return;

            StopMusic();

            if (!EventAvailable(path))
            {
                Debug.LogWarning($"[AudioService] BGM 不可用（对应 bank 未加载？）：{path}");
                return;
            }

            _music = RuntimeManager.CreateInstance(path);
            _music.start();
            _musicActive = true;
            _musicPath = path;
        }

        /// <summary>停 BGM（允许淡出，避免咔哒声）。</summary>
        public static void StopMusic()
        {
            if (_musicActive)
            {
                _music.stop(FMOD.Studio.STOP_MODE.ALLOWFADEOUT);
                _music.release();
            }
            _music = default;
            _musicActive = false;
            _musicPath = null;
        }

        /// <summary>BGM 是否在播（验收/面板用）。</summary>
        public static bool IsMusicPlaying()
        {
            if (!_musicActive) return false;
            var r = _music.getPlaybackState(out var state);
            return r == FMOD.RESULT.OK && (state == PLAYBACK_STATE.PLAYING || state == PLAYBACK_STATE.STARTING);
        }

        // ─────────────────────── 一次性音效 ───────────────────────

        /// <summary>常驻类音效（UI 点击等）——需要 Core bank。</summary>
        public static void PlayUiSfx(string path)
        {
            if (!CoreBanksReady)
            {
                if (!_warnedNoCoreBanks) { _warnedNoCoreBanks = true; Debug.LogWarning("[AudioService] 常驻 bank 未就绪，UI 音效静默"); }
                return;
            }
            PlayThrottled(path);
        }

        /// <summary>战斗类音效（挥砍/命中/施法/倒地/胜负）——需要 Battle bank。</summary>
        public static void PlayBattleSfx(string path)
        {
            if (!BattleBanksReady)
            {
                if (!_warnedNoBattleBanks) { _warnedNoBattleBanks = true; Debug.LogWarning("[AudioService] 战斗 bank 未就绪，战斗音效静默"); }
                return;
            }
            PlayThrottled(path);
        }

        private static void PlayThrottled(string path)
        {
            if (string.IsNullOrEmpty(path)) return;

            float now = Time.unscaledTime;
            if (SfxLastTime.TryGetValue(path, out float last) && now - last < SfxMinInterval) return;
            SfxLastTime[path] = now;

            try { RuntimeManager.PlayOneShot(path); }
            catch (System.Exception ex) { Debug.LogWarning($"[AudioService] 音效播放失败 {path}：{ex.Message}"); }
        }

        // ─────────────────────── 音量（VCA）───────────────────────

        public static void SetMusicVolume(float volume) => SetVcaVolume(VcaMusic, volume);
        public static void SetBattleSfxVolume(float volume) => SetVcaVolume(VcaBattleSfx, volume);
        public static void SetUiSfxVolume(float volume) => SetVcaVolume(VcaUiSfx, volume);

        public static float GetVcaVolume(string vcaPath)
        {
            var vca = RuntimeManager.GetVCA(vcaPath);
            // VCA 结构体没有 isValid：用 getVolume 的返回码判活（无效句柄 = ERR_INVALID_HANDLE）
            if (vca.getVolume(out float volume, out _) != FMOD.RESULT.OK) return -1f;
            return volume;
        }

        private static void SetVcaVolume(string vcaPath, float volume)
        {
            var vca = RuntimeManager.GetVCA(vcaPath);
            if (vca.getVolume(out _, out _) != FMOD.RESULT.OK)
            {
                Debug.LogWarning($"[AudioService] VCA 不存在：{vcaPath}");
                return;
            }
            vca.setVolume(Mathf.Clamp01(volume));
        }

        // ─────────────────────── 内部 ───────────────────────

        /// <summary>该事件所需 bank 是否已装（BGM 用；不触发任何加载）。</summary>
        private static bool EventAvailable(string path)
        {
            if (path != null && path.StartsWith("event:/BattleMusic/", System.StringComparison.Ordinal))
                return BattleBanksReady;
            return CoreBanksReady;
        }
    }
}
