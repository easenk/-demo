using System;
using AutoChess.Runtime;
using FairyGUI;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 设置面板（4U4，用户包内 SettingPanel 组件）：leaveBtn=离开游戏（放弃本局回开始界面）、
    /// backPreBtn=返回备战（叉掉本面板）；全屏 bk 吞点击（只有控件生效——用户拍板）。
    /// 2026-12-08 扩容：MusicSlider=背景音量（vca:/BGM）/ SoundSlider=音效音量（战斗 + UI 两路 VCA 同值）、
    /// 30frameBtn/60frameBtn/120frameBtn 三选一（包内 Radio 组 + frameRadio 控制器 → AppSettings 落帧率）。
    /// 注意：音量是 FMOD 进程级状态（面板关掉/切场景都在），帧率经 AppSettings 走 PlayerPrefs（重启保留）。
    /// 离开动作由 BattleRoot 注入（面板清理 + 场景回退的完整语义在组合根，面板只管转发）。
    /// </summary>
    public sealed class SettingPanel : FguiPanelBase
    {
        /// <summary>滑条量程（包内 MusicSlider/SoundSlider 都是 min=0 / max=100）。</summary>
        private const float SliderMax = 100f;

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

            // 背景音量：一个滑条 ↔ 一路 VCA
            BindVolumeSlider("MusicSlider",
                AudioService.VcaMusic,
                AudioService.SetMusicVolume);

            // 音效音量：玩家眼里"音效"是一件事，战斗音与 UI 音一起调（两路 VCA 写同一个增益）
            BindVolumeSlider("SoundSlider",
                AudioService.VcaBattleSfx,
                gain =>
                {
                    AudioService.SetBattleSfxVolume(gain);
                    AudioService.SetUiSfxVolume(gain);
                });

            BindFrameRateRadio();
        }

        /// <summary>
        /// 帧率三选一（30frameBtn / 60frameBtn / 120frameBtn 是包内 Radio 按钮，彼此互斥，
        /// 点击时 FGUI 自己翻 frameRadio 控制器的页——所以这里只监听控制器，不挂三个按钮的 onClick：
        /// 挂按钮就得自己维护互斥状态，模型会与包的页序脱钩）。
        /// 包内三页的页名都是空串，页序按作者排布：0=30帧 / 1=60帧 / 2=120帧。
        /// </summary>
        private void BindFrameRateRadio()
        {
            var frameRadio = View.GetController("frameRadio");
            if (frameRadio == null || frameRadio.pageCount < 3)
            {
                Debug.LogWarning("[SettingPanel] 包内没有 frameRadio 控制器（三页 30/60/120）——帧率选择不生效");
                return;
            }

            // 初值用 SetSelectedIndex（不派发 onChanged）——否则打开面板就等于"又替玩家选了一次"
            frameRadio.SetSelectedIndex(FrameRateToPage(AppSettings.FrameRate));
            frameRadio.onChanged.Add(() => AppSettings.SetFrameRate(PageToFrameRate(frameRadio.selectedIndex)));
        }

        private static int FrameRateToPage(FrameRateOption option)
        {
            switch (option)
            {
                case FrameRateOption.Fps30: return 0;
                case FrameRateOption.Fps120: return 2;
                default: return 1;   // Fps60
            }
        }

        private static int PageToFrameRate(int page)
        {
            switch (page)
            {
                case 0: return (int)FrameRateOption.Fps30;
                case 2: return (int)FrameRateOption.Fps120;
                default: return (int)FrameRateOption.Fps60;
            }
        }

        /// <summary>
        /// 绑定一条音量滑条。
        /// 初值取 VCA 现势而不是包里的设计值：音量是 FMOD 的进程级状态（关掉面板/切场景都不丢），
        /// 面板每次打开都必须显示"现在真实的音量"，否则下次打开会把玩家调过的值显示回设计值。
        /// onChanged 只在玩家手动改值时派发（GSlider 内部 `UpdateWithPercent(percent, true)` 才回调，
        /// 代码写 value 走的都是 manual=false）——所以这里先写初值再订阅，不会自己触发一次写入。
        /// </summary>
        private void BindVolumeSlider(string name, string vcaPath, Action<float> applyGain)
        {
            var slider = View.GetChild(name) as GSlider;
            if (slider == null)
            {
                Debug.LogWarning($"[SettingPanel] 包内找不到滑条 {name}（包是否已重新发布？）——该滑条不生效");
                return;
            }

            float current = AudioService.GetVcaVolume(vcaPath);
            if (current < 0f)
            {
                // VCA 查不到（bank 没装/名字对不上）就别绑：否则拖动时每次 onChanged 都会刷一条警告
                Debug.LogWarning($"[SettingPanel] VCA 不可用 {vcaPath}——滑条 {name} 不绑定");
                return;
            }

            slider.value = GainToSlider(current);
            slider.onChanged.Add(() => applyGain(SliderToGain((float)slider.value)));
        }

        /// <summary>
        /// 滑条 0~100 → VCA 线性增益，取平方做"听感等步"：
        /// FMOD 的 VCA 音量是线性幅度，0.5 = -6dB，听上去只小一点点；平方后 50% → 0.25 = -12dB，
        /// 更接近人耳对"一半响"的直觉。想要严格遵守线性（拖到 50% 就是 0.5 增益），把两处平方改直传即可。
        /// </summary>
        private static float SliderToGain(float sliderValue)
        {
            float normalized = Mathf.Clamp01(sliderValue / SliderMax);
            return normalized * normalized;
        }

        /// <summary>SliderToGain 的反函数（把 VCA 现势换算回滑条位置）。</summary>
        private static float GainToSlider(float gain)
        {
            return Mathf.Sqrt(Mathf.Clamp01(gain)) * SliderMax;
        }
    }
}
