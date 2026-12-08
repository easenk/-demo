using System;
using FairyGUI;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 常驻转场遮罩（2026-12-08）：跨场景加载与备↔战切换共用的一块全屏遮罩。
    ///
    /// 为什么它不进 PanelManager：它是「系统级遮罩」而不是「游戏内面板」——
    /// ① 要在任何游戏面板存在之前就能用（Bootstrap 开机第一跳）；
    /// ② 要穿过场景回退（离开游戏 → 开始界面）而不被 Panels.Clear 清掉；
    /// ③ 生命周期 = 整局甚至整个进程，与「登记一局、清一局」的面板模型不同。
    ///
    /// 资源从通用包 CommonPackage（归属 YooAsset 的 CorePackage 首包）创建：
    /// 遮罩的用途恰恰是盖住「战斗包首次加载/下载」那段耗时，资源若住在战斗包里就永远来不及。
    ///
    /// 组件：GamePrepSwtichPanel —— n1 全屏遮罩 / n0 右下角转动动画 / ProgressBar 底部进度条。
    /// 计时：注入 Func&lt;float&gt; clock（默认 unscaledTime）——暂停/倍速不影响转场，
    /// 且 EditMode 测试可以喂假时钟。
    /// </summary>
    public sealed class TransitionOverlay
    {
        /// <summary>层级：压在所有游戏面板之上（策略/结算/设置=90、战斗操作条=60、信息卡=50）。</summary>
        public const int SortingOrder = 100;

        /// <summary>最短展示时长（秒）：编辑器模拟加载毫秒级完成，不压一下会「闪一下」看不到。
        /// 只约束「提前关」，不影响真实加载更慢的情况。调用方必须真的等它（用 MinShowRemaining），
        /// 否则这个值只是摆设——2026-12-08 真台实抓：Start→Main 只有 1~2 帧，玩家根本没看到加载界面。</summary>
        public const float MinShowSeconds = 0.8f;

        /// <summary>「假进度」爬升目标：没有真实进度可读（包初始化/编辑器模拟）时，进度条平滑爬到 85%
        /// 等着——否则它一帧从 0 跳到 90，肉眼看就是「完全没动」（2026-12-08 真台反馈）。</summary>
        private const float IdleProgress = 0.85f;

        /// <summary>显示值追赶速度（占总量的比例/秒）：真实进度一帧内可能从 0 跳到 0.9，
        /// 直接赋值等于跳变；按 1.2/s 匀速追 ≈ 0.75 秒走完一整条，肉眼可见。</summary>
        private const float ProgressSpeed = 1.2f;

        private const string ComponentName = "GamePrepSwtichPanel";
        private const string MaskChildName = "n1";
        private const string AnimChildName = "n0";

        /// <summary>进度条子件名（2026-12-08 包结构变更：由 ProgressBar 改名为 n4）。
        /// 旧名保留为兜底——包再发布一次也不会把整块遮罩打废（最多丢进度条）。</summary>
        private const string BarChildName = "n4";
        private const string BarChildNameLegacy = "ProgressBar";

        /// <summary>加载动画距右下角的边距（GRoot 实际大小系）。</summary>
        private const float AnimMargin = 40f;

        private readonly Func<float> _clock;

        private GComponent _view;
        private GObject _mask;
        private GObject _anim;
        private GProgressBar _bar;

        /// <summary>进度条底边距：创建视图时按包内设计坐标实时算（UiRoot.DesignHeight - (y + height)），
        /// 作者在 FGUI 里挪进度条不需要改代码。</summary>
        private float _barBottomInset = 90f;

        private float _shownAt = float.NegativeInfinity;
        private float _progress;        // 真实进度（调用方喂）
        private float _displayed;       // 实际画到进度条上的值（平滑追赶 _progress / 时间曲线）
        private float _lastTickAt;
        private bool _warnedNoPackage;

        public TransitionOverlay(Func<float> clock = null)
        {
            _clock = clock ?? (() => Time.unscaledTime);
        }

        /// <summary>遮罩当前是否可见（视图未创建也算不可见）。</summary>
        public bool IsVisible { get { return _view != null && _view.visible; } }

        /// <summary>当前进度 0~1（诊断/测试读数口）。</summary>
        public float Progress { get { return _progress; } }

        /// <summary>最短展示时长还剩多少秒（0 = 已可以揭幕）。调用方每帧查它决定何时 Hide。</summary>
        public float MinShowRemaining
        {
            get { return Mathf.Max(0f, MinShowSeconds - (_clock() - _shownAt)); }
        }

        /// <summary>显示遮罩并把进度归零。重复调用 = 重新计时（不会重建视图）。
        /// 之后由调用方的每帧 Tick() 推进显示进度——GTween 在编辑器里会瞬间到位，
        /// 看不到过程（2026-12-08 实测），所以这里自己按帧推进。</summary>
        public void Show()
        {
            if (!EnsureView()) return;
            Layout();                 // GRoot 尺寸可能已变（换分辨率/切场景重挂相机）
            _view.visible = true;
            _shownAt = _clock();
            _lastTickAt = _shownAt;
            _progress = 0f;
            _displayed = 0f;
            if (_bar != null) _bar.value = 0;
        }

        /// <summary>每帧推进显示进度（调用方 = SceneFlowDriver.Update，常驻）。
        /// 目标值 = 有真实进度就用真实值，否则用按时间爬升的假曲线（0.8s 走到 95%）；
        /// 显示值按 ProgressSpeed 匀速追赶目标——这样「一帧跳满」会变成肉眼可见的推进。</summary>
        public void Tick()
        {
            if (_view == null || !_view.visible || _bar == null) return;

            float now = _clock();
            float dt = Mathf.Max(0f, now - _lastTickAt);
            _lastTickAt = now;

            float elapsed = now - _shownAt;
            float timeCurve = Mathf.Clamp01(elapsed / MinShowSeconds) * IdleProgress;
            float target = _progress > 0.001f ? _progress : timeCurve;

            _displayed = Mathf.MoveTowards(_displayed, target, ProgressSpeed * Mathf.Min(dt, 0.1f));

            double v = _displayed * _bar.max;
            if (v > _bar.value) _bar.value = v;
        }

        /// <summary>设置真实进度（0~1，自动钳制）。只记录，不直接写进度条——
        /// 统一由 Tick 取「真实与假进度较大者」，避免一帧跳过整段（编辑器模拟下 0→0.9 只隔一两帧）。</summary>
        public void SetProgress(float normalized)
        {
            float clamped = Mathf.Clamp01(normalized);
            if (clamped > _progress) _progress = clamped;
        }

        /// <summary>隐藏遮罩（不销毁视图——常驻复用，避免每次转场重建 FGUI 对象）。</summary>
        public void Hide()
        {
            if (_view == null) return;
            _view.visible = false;
            _progress = 0f;
            _displayed = 0f;
            if (_bar != null) _bar.value = 0;
            _shownAt = float.NegativeInfinity;
            _lastTickAt = 0f;
        }

        /// <summary>懒创建视图：第一次 Show 时创建（此时通用包必然已加载；Bootstrap 期不碰包）。</summary>
        private bool EnsureView()
        {
            if (_view != null) return true;

            UIPackage package = UIPackage.GetByName(UiCatalog.CommonPackageName);
            if (package == null)
            {
                if (!_warnedNoPackage)
                {
                    _warnedNoPackage = true;
                    Debug.LogError($"[TransitionOverlay] 通用 UI 包未加载: {UiCatalog.CommonPackageName}"
                                   + $"——检查 HotUpdateEntry 是否 Load(\"{UiCatalog.CommonPackageLocation}\")");
                }
                return false;
            }

            _view = package.CreateObject(ComponentName) as GComponent;
            if (_view == null)
            {
                Debug.LogError($"[TransitionOverlay] 包内组件创建失败: {ComponentName}（通用包是否重新发布过？）");
                return false;
            }

            _view.sortingOrder = SortingOrder;
            _view.visible = false;
            GRoot.inst.AddChild(_view);

            _mask = _view.GetChild(MaskChildName);
            _anim = _view.GetChild(AnimChildName);

            // 进度条：先按当前包内实名（n4）取，取不到回退旧名（ProgressBar）——纯兜底，不静默
            GObject barObj = _view.GetChild(BarChildName) ?? _view.GetChild(BarChildNameLegacy);
            _bar = barObj as GProgressBar;
            if (_bar == null)
                Debug.LogWarning($"[TransitionOverlay] 通用包里没找到进度条（{BarChildName}/{BarChildNameLegacy}）"
                                 + "——遮罩与转动动画不受影响，仅进度条不显示");
            else
                _barBottomInset = UiRoot.DesignHeight - (_bar.y + _bar.height);   // 按作者摆位实时算，改包不用改码

            Layout();
            GRoot.inst.onSizeChanged.Add(Layout);
            return true;
        }

        /// <summary>全屏铺满 + 进度条/动画重排。
        /// 顺序纪律（本机踩过）：SetSize 会触发包内 relations 重排并覆盖先写的 xy —— 先 SetSize 再 SetXY。</summary>
        private void Layout()
        {
            if (_view == null) return;

            float w = GRoot.inst.width;
            float h = GRoot.inst.height;

            _view.SetSize(w, h);
            _view.SetXY(0f, 0f);

            if (_mask != null)
            {
                _mask.SetSize(w, h);
                _mask.SetXY(0f, 0f);
            }

            // 进度条：水平居中、沿用包内设计的底部间距（不改宽度——GProgressBar 的填充宽度由内部按 value 重算）
            if (_bar != null)
                _bar.SetXY((w - _bar.width) * 0.5f, h - _barBottomInset - _bar.height);

            if (_anim != null)
                _anim.SetXY(w - _anim.width - AnimMargin, h - _anim.height - AnimMargin);
        }
    }
}
