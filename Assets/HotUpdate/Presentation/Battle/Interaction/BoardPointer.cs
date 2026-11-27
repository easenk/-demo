using AutoChess.Game;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>
    /// FGUI 屏幕 ↔ 场景棋盘格的坐标桥（批次4U2 建、2026-11-21 坐标系重写）。
    ///
    /// 三条换算链：
    ///  1. FGUI Stage 坐标 ↔ 屏幕像素：纯 y 翻转（Stage 坐标=屏幕像素、左上原点 y 向下；
    ///     Unity 屏幕坐标=左下原点 y 向上）——不经过 UI 相机投影。旧版走 StageCamera
    ///     WorldToScreenPoint 把 y 镜像、拖卡上场永远射不中格子（2026-11-21 真台实锤修复）。
    ///  2. 屏幕像素 → 棋盘格：主相机 ScreenPointToRay + 物理射线，命中名带 Cell_{行}_{列} 的
    ///     格子碰撞体后按名解析格号——战台每格 Tile 自带 BoxCollider（4S 留给本批的基建）。
    ///     按名直读优于命中点反算公式：零几何漂移风险，战台怎么摆都跟得上。
    ///     只命中 BoardBase/装饰而无 Cell = 格外（null）。
    ///  3. ScreenToBoardPoint：拖拽自由跟手用——射线打到 BoardBase 大板（或格面数学平面兜底）
    ///     取世界命中点；玩家只关心棋子贴着指针走，格号由悬停格高亮另行表达。
    ///  4. WorldToStage：3D 世界点 → Stage 坐标（场上棋子头顶跟随 UI 用）。
    ///
    /// CellFromColliderName 是纯函数（EditMode 直测）；其余依赖运行时相机/物理，真台验收实证。
    /// </summary>
    public static class BoardPointer
    {
        /// <summary>射线最大距离（战台对角全覆盖的宽松值）。</summary>
        private const float MaxRayDistance = 100f;

        /// <summary>格面世界高度（Cell 贴片实测 y=0.12——UnitActorView 回退公式同款口径）。</summary>
        private const float CellSurfaceY = 0.12f;

        /// <summary>BoardBase 大板的游戏对象名（战台用户自制场景实名）。</summary>
        private const string BoardBaseName = "BoardBase";

        /// <summary>
        /// 碰撞体游戏对象名 → 格号。名格式 = Cell_{行}_{列}（战台实名约定，行 0~5、列 0~7）。
        /// 非 Cell 名 / 段数不对 / 解析失败 / 越界 = null。
        /// </summary>
        public static Pos? CellFromColliderName(string name)
        {
            if (name == null || name.Length < 6 || !name.StartsWith("Cell_")) return null;
            string[] parts = name.Substring(5).Split('_');
            if (parts.Length != 2) return null;
            if (!int.TryParse(parts[0], out int row) || !int.TryParse(parts[1], out int col)) return null;
            if (row < 0 || row >= GameConst.BoardHeight || col < 0 || col >= GameConst.BoardWidth) return null;
            return new Pos(col, row);
        }

        /// <summary>屏幕像素 → 悬停格（射线全程按距离取最近的 Cell 命中——装饰挡不住选格）。
        /// 无 Cell 命中（画布外/板外/只打中 BoardBase）= null。
        /// 战台实况（2026-11-21 实测）：格碰撞体挂在 Cell_{行}_{列} 的【子级】（Tile 贴地块）上，
        /// Cell 本体是空物体——名字解析走「自身名 → 父名」两级。</summary>
        public static Pos? ScreenToCell(Vector2 screenPos)
        {
            Camera cam = Camera.main;
            if (cam == null) return null;
            RaycastHit[] hits = Physics.RaycastAll(
                cam.ScreenPointToRay(new Vector3(screenPos.x, screenPos.y, 0f)), MaxRayDistance);

            Pos? best = null;
            float bestDist = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                Pos? cell = CellFromColliderName(hits[i].collider.gameObject.name);
                if (cell == null && hits[i].collider.transform.parent != null)
                    cell = CellFromColliderName(hits[i].collider.transform.parent.name);
                if (cell == null || hits[i].distance >= bestDist) continue;
                bestDist = hits[i].distance;
                best = cell;
            }
            return best;
        }

        /// <summary>屏幕像素 → 棋盘面世界点（拖拽跟手）：优先 BoardBase 大板命中；
        /// 无命中（板 collider 缺失/指针出板）退到格面数学平面求交。都失败 = null（跟手停住）。</summary>
        public static Vector3? ScreenToBoardPoint(Vector2 screenPos)
        {
            Camera cam = Camera.main;
            if (cam == null) return null;
            Ray ray = cam.ScreenPointToRay(new Vector3(screenPos.x, screenPos.y, 0f));

            RaycastHit[] hits = Physics.RaycastAll(ray, MaxRayDistance);
            float bestDist = float.MaxValue;
            for (int i = 0; i < hits.Length; i++)
            {
                if (hits[i].collider.gameObject.name != BoardBaseName) continue;
                if (hits[i].distance < bestDist) bestDist = hits[i].distance;
            }
            if (bestDist < float.MaxValue) return ray.GetPoint(bestDist);

            // 数学平面兜底：格面高度的水平面（相机俯视战台，dir.y 恒负、不会除零）
            if (Mathf.Approximately(ray.direction.y, 0f)) return null;
            float t = (CellSurfaceY - ray.origin.y) / ray.direction.y;
            return t > 0f && t < MaxRayDistance ? ray.GetPoint(t) : null;
        }

        /// <summary>FGUI Stage 坐标 → 屏幕像素（FGUI 拖拽落点转场景射线的入口）。
        /// 坐标系口径（2026-11-21 拖卡上场 bug 实锤后重写）：FGUI 事件携带的坐标
        /// （EventContext.inputEvent.position）是 Stage 坐标——原点在【左上】、y 向【下】、
        /// 单位=屏幕像素（Stage 尺寸就是 Screen 尺寸，GRoot 的设计分辨率缩放只影响面板内部布局、
        /// 不影响 Stage 系）；Unity 屏幕像素坐标原点在【左下】、y 向【上】。两套坐标只差一个 y 翻转，
        /// 与 FairyGUI 内部触摸换算互逆（Stage.cs 的 pos.y = height - pos.y）——
        /// 【不需要经过 UI 相机投影】。旧实现把 Stage 坐标塞给 StageCamera.WorldToScreenPoint
        /// 当 y 向上的世界点用，y 被镜像、射线永远打在屏幕垂直对称位置上——拖卡上场
        /// 「拖不过去」的根因即此。</summary>
        public static Vector2 StageToScreen(Vector2 stagePos)
        {
            return new Vector2(stagePos.x, Screen.height - stagePos.y);
        }

        /// <summary>屏幕像素 → FGUI Stage 坐标（场景指针落进 FGUI 区域判定的入口，
        /// 如"场上棋子拖回备战席"的落点界内检查）。与 StageToScreen 互逆（同为纯 y 翻转）。</summary>
        public static Vector2 ScreenToStage(Vector2 screenPos)
        {
            return new Vector2(screenPos.x, Screen.height - screenPos.y);
        }

        /// <summary>3D 世界点 → FGUI Stage 坐标（场上棋子头顶跟随 UI 的入口：
        /// 主相机 WorldToScreenPoint 后接同款 y 翻转）。消费者如需 GRoot 本地坐标
        /// （设计分辨率系），用 GRoot.inst.GlobalToLocal(stagePos) 再转一跳。</summary>
        public static Vector2 WorldToStage(Vector3 worldPos)
        {
            Camera cam = Camera.main;
            if (cam == null) return Vector2.zero;
            Vector3 sp = cam.WorldToScreenPoint(worldPos);
            return new Vector2(sp.x, Screen.height - sp.y);
        }
    }
}
