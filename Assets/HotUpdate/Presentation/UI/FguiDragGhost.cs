using FairyGUI;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>FGUI 拖拽提层（2026-11-26 用户反馈：拖拽中的图标要显示在最上层）。
    /// FGUI 内建拖拽只改 xy 不改层级——被拖对象仍在原父容器里，绘制序低于后画的兄弟件
    /// （拖棋盘格上的卡会被后续 47 个格压住、拖备战卡会被棋盘区压住）。本助手在 onDragStart
    /// 把对象【借调】到 GRoot 顶层（保屏幕位置、sortingOrder=200——头顶信息卡 50、加载面板
    /// 100 之上），onDragEnd 放回原父容器原下标并恢复 xy。FGUI 拖拽逐帧用
    /// parent.GlobalToLocal 换算落点（GObject 源码实证），借调期间父=GRoot 照常跟手。
    /// 全局单拖（FGUI draggingObject 本就是单例语义）→ 单条静态记录即可。</summary>
    internal static class FguiDragGhost
    {
        private const int GhostSortingOrder = 200;   // 拖拽浮影层：信息卡 50、加载面板 100 之上

        private static GObject _lifted;
        private static GComponent _origParent;
        private static int _origIndex;
        private static int _origSortingOrder;

        /// <summary>onDragStart 调：对象借调到 GRoot 顶层（已在 GRoot=幂等直过；
        /// 上一条异常残留先自愈归位）。originXY 由调用方自己记拖拽起点。</summary>
        public static void Lift(GObject obj)
        {
            if (obj == null || obj.parent == null || obj.parent == GRoot.inst) return;
            DropInternal(null);   // 上一次没正常放回（异常路径）——先归位再借新的

            Vector2 globalTopLeft = obj.LocalToGlobal(Vector2.zero);
            _lifted = obj;
            _origParent = obj.parent;
            _origIndex = _origParent.GetChildIndex(obj);
            _origSortingOrder = obj.sortingOrder;

            GRoot.inst.AddChild(obj);   // 借调：从原父容器摘下、追加到 GRoot 顶层
            obj.sortingOrder = GhostSortingOrder;
            obj.xy = GRoot.inst.GlobalToLocal(globalTopLeft);   // 保屏幕位置——拖拽跟手零跳变
        }

        /// <summary>onDragEnd 调：先放回原父容器恢复层级、再恢复 xy（xy 是父容器坐标，
        /// 顺序反了会落到错误位置）。非借调对象（普通路径）只归位 xy。
        /// 原父容器已销毁（视图关闭竞态）→ 拖影就地销毁防 GRoot 孤儿。</summary>
        public static void Drop(GObject obj, Vector2 originXY)
        {
            if (obj == null) return;
            if (obj != _lifted)
            {
                obj.xy = originXY;   // 没经过 Lift 的调用点（防御）：直接归位
                return;
            }
            _lifted = null;
            RestoreToOriginalParent(obj);
            obj.xy = originXY;
        }

        private static void DropInternal(Vector2? originXY)
        {
            if (_lifted == null) return;
            GObject obj = _lifted;
            _lifted = null;
            RestoreToOriginalParent(obj);
            if (originXY.HasValue) obj.xy = originXY.Value;
        }

        private static void RestoreToOriginalParent(GObject obj)
        {
            if (_origParent == null || _origParent.isDisposed)
            {
                obj.Dispose();   // 原容器已销毁：拖影就地销毁（防 GRoot 孤儿）
                _origParent = null;
                return;
            }
            _origParent.AddChild(obj);
            int index = Mathf.Min(_origIndex, _origParent.numChildren - 1);   // 借调期间兄弟增删会挪下标——钳到合法范围
            if (index != _origParent.GetChildIndex(obj)) _origParent.AddChildAt(obj, index);
            obj.sortingOrder = _origSortingOrder;
        }
    }
}
