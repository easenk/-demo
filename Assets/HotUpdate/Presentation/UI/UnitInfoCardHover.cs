using System;
using AutoChess.Game;
using FairyGUI;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>场上棋子信息卡（2026-11-26 用户拍板：点选场上棋子弹「Item_eqInfo」组件）：
    /// role = 当前角色立绘+名字（包内 role 按钮的 n1/nameTxt）；eq1/eq2/eq3 = 该角色三个装备槽
    /// 当前穿的装备（各槽 eqLoader 装备图标，空槽空 url）。点装备槽 = 开该棋子升级页并定位该槽
    /// （场上棋子的装备升级入口由此补齐——4U3 交付报告点名的缺口）。
    /// 平时隐藏；无选中 / 非备战期 / 棋子不在场上 = 隐藏。
    ///
    /// 锚点制式：锚在按钮卡（BoardCardView）顶缘中点之上——纯 FGUI 坐标。实例化协议：Item_eqInfo
    /// 裸组件一次 CreateObject 常驻 GRoot（visible 切换），sortingOrder=50（按钮卡之上、加载面板 100、
    /// 拖拽浮影 200 之下）；Play 结束随编辑器全清。
    /// 包内实况（dump 2026-11-27）：Item_eqInfo 子件 = mask（GComponent 1920x1080，含 n0 全屏装载器）
    /// + n0/n1 框图 + eq1/eq2/eq3（GButton，各含 eqLoader）+ role（GButton，含 n1 立绘装载器 + nameTxt）。
    ///
    /// 关闭协议（2026-11-27 用户拍板）：包内 mask 是遮罩层——点遮罩 = 关闭信息卡。
    /// mask 是组件子件（坐标随卡走），所以 TickFollow 每帧把它按「卡本地坐标」重铺到 GRoot 全屏，
    /// 保证不管卡跟随哪个棋子，遮罩都盖满整屏（否则卡挪位后屏幕边缘会露出点不动的死区）。
    /// 关闭 = 清选中（_unitId=0）——否则 Next TickFollow 会把它又拉起来。</summary>
    public sealed class UnitInfoCardHover
    {
        /// <summary>信息卡与按钮卡顶缘的间距（GRoot 单位）。</summary>
        private const float TopMargin = 8f;

        private const string ComponentName = "Item_eqInfo";

        private readonly Func<GameSession> _session;
        private readonly Func<int, Vector2?> _anchorOfUnit;   // 按钮卡顶缘中点（GRoot 本地）
        private readonly Action<int, int> _openEquipPanel;    // 点装备槽 → 升级页（unitId, slotIndex）
        private GComponent _card;
        private GComponent _mask;                             // 全屏遮罩（点它 = 关闭信息卡）
        private GButton _roleBtn;
        private GLoader _portrait;
        private GTextField _nameTxt;
        private readonly GButton[] _eqSlots = new GButton[Unit.EquipmentSlotCount];
        private readonly GLoader[] _eqLoaders = new GLoader[Unit.EquipmentSlotCount];
        private int _unitId;

        /// <summary>构造即实例化（包已由 UiPackageLoader 在链路装配期加载）。
        /// anchorOfUnit=BoardCardView.CardTopCenter；openEquipPanel=点装备槽开升级页。</summary>
        public UnitInfoCardHover(Func<GameSession> session, Func<int, Vector2?> anchorOfUnit,
            Action<int, int> openEquipPanel)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _anchorOfUnit = anchorOfUnit ?? throw new ArgumentNullException(nameof(anchorOfUnit));
            _openEquipPanel = openEquipPanel;

            // 实例方法创建（UIPackage.CreateObject(pkgName, resName) 静态双参版按包 id 找包——
            // 传包名找不到（真台实锤 resource not found）；包实例的 CreateObject(resName) 可靠）
            UIPackage pkg = UIPackage.GetByName(UiCatalog.PackageName);
            GObject obj = pkg != null ? pkg.CreateObject(ComponentName) : null;
            if (obj == null)
            {
                Debug.LogWarning("[UnitInfoCardHover] Item_eqInfo 实例化失败——包未加载或组件名不符");
                return;
            }
            _card = obj.asCom;
            if (_card == null) return;
            _card.visible = false;
            _card.sortingOrder = 50;
            GRoot.inst.AddChild(_card);

            // 遮罩：点它 = 关闭信息卡（包内 2026-11-27 用户新增，名 = mask）
            _mask = _card.GetChild("mask") as GComponent;
            if (_mask != null) _mask.onClick.Add(OnMaskClicked);

            _roleBtn = (GButton)_card.GetChild("role");
            if (_roleBtn != null)
            {
                _portrait = (GLoader)_roleBtn.GetChild("n1");
                _nameTxt = (GTextField)_roleBtn.GetChild("nameTxt");
            }
            for (int i = 0; i < Unit.EquipmentSlotCount; i++)
            {
                GButton slot = (GButton)_card.GetChild("eq" + (i + 1));
                _eqSlots[i] = slot;
                if (slot != null)
                {
                    _eqLoaders[i] = (GLoader)slot.GetChild("eqLoader");
                    int index = i;   // 闭包捕获循环变量
                    slot.onClick.Add(() =>
                    {
                        if (_unitId <= 0) return;
                        GameSession s = _session();
                        Unit u = null;
                        if (s != null)
                            foreach (Unit c in s.PlayerBoard)
                                if (c.Id == _unitId) { u = c; break; }
                        if (u == null || u.EquipmentSlots[index] == null) return;   // 空槽不开页
                        _openEquipPanel(_unitId, index);
                    });
                }
            }
        }

        /// <summary>选中场上棋子（unitId<=0 或棋子不在场上 = 隐藏）。</summary>
        public void ShowFor(int unitId)
        {
            _unitId = unitId;
            if (unitId <= 0 || _card == null) { SetVisible(false); return; }
            Refresh();
        }

        /// <summary>位置刷新（BattleRoot.Update 驱动）：备战期+有选中+锚点在（棋子在场上、非拖拽中）才显示。</summary>
        public void TickFollow()
        {
            if (_card == null) return;
            GameSession s = _session();
            if (s == null || s.Phase != GamePhase.Prep || _unitId <= 0) { SetVisible(false); return; }

            Vector2? anchor = _anchorOfUnit(_unitId);
            if (anchor == null) { SetVisible(false); return; }   // 棋子不在场上（下场/卖出/合成/拖拽中）

            if (!_card.visible) { SetVisible(true); Refresh(); }
            _card.SetXY(anchor.Value.x - _card.width * 0.5f, anchor.Value.y - _card.height - TopMargin);
            FitMaskToScreen();
        }

        /// <summary>遮罩铺满 GRoot：mask 是卡的子件，卡本地原点 = 屏幕 (card.x, card.y)，
        /// 所以铺到全屏 = 本地坐标 (-card.x, -card.y) + GRoot 实际大小。尺寸变化才写（防每帧触发关系重排）。</summary>
        private void FitMaskToScreen()
        {
            if (_mask == null) return;
            // 顺序铁律：先改尺寸再改坐标——SetSize 会触发 mask 自身关系重排（包内含居中类关系），
            // 关系会把刚写的 xy 覆盖掉；反过来写首帧就会错位（实测首帧差 90px，下一帧才自愈）
            float w = GRoot.inst.width, h = GRoot.inst.height;
            if (_mask.width != w || _mask.height != h) _mask.SetSize(w, h);
            _mask.SetXY(-_card.x, -_card.y);
        }

        /// <summary>点遮罩 = 关闭信息卡：清选中（否则 TickFollow 下一帧又拉起来）+ 隐藏。</summary>
        private void OnMaskClicked(EventContext ctx)
        {
            ctx?.StopPropagation();
            _unitId = 0;
            SetVisible(false);
        }

        private void SetVisible(bool visible)
        {
            if (_card != null) _card.visible = visible;
        }

        private void Refresh()
        {
            GameSession s = _session();
            Unit u = null;
            if (s != null)
                foreach (Unit candidate in s.PlayerBoard)
                    if (candidate.Id == _unitId) { u = candidate; break; }

            if (u == null) { SetVisible(false); return; }

            if (_portrait != null) _portrait.url = UiCatalog.PortraitUrl(u.CharId);
            if (_nameTxt != null)
            {
                CharacterDef def = GameTables.Default.Characters.Get(u.CharId);
                _nameTxt.text = def.Id != 0 ? def.DisplayName : "";
            }
            for (int i = 0; i < Unit.EquipmentSlotCount; i++)
            {
                if (_eqLoaders[i] == null) continue;
                EquipmentInstance gear = u.EquipmentSlots[i];
                _eqLoaders[i].url = gear != null ? UiCatalog.EquipmentIconUrl(gear.DefId) : null;
            }
        }
    }
}
