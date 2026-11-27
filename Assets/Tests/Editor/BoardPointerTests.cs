using AutoChess.Presentation;
using AutoChess.Game;
using NUnit.Framework;
using UnityEngine;

namespace AutoChess.Tests
{
    /// <summary>坐标桥纯函数测试（2026-11-21 拖卡上场坐标系 bug 后补——纪律：坐标桥正反换算必须往返闭环自测）。
    /// 背景：旧 StageToScreen 走 UI 相机投影把 stage 的 y 向下坐标当 y 向上世界点用，y 被镜像、
    /// 拖卡上场永远射不中格子（真台实锤）。新口径=纯 y 翻转，这两条锁死互逆关系不再漂移。</summary>
    public class BoardPointerTests
    {
        [Test]
        public void StageScreen_RoundTrip_PreservesPoint()
        {
            // 任意点 Stage→Screen→Stage 往返后应回到原点（EditMode 下 Screen.height=编辑器窗口高，有值可用）
            float h = Screen.height;
            Assume.That(h, Is.GreaterThan(0f));
            var samples = new[]
            {
                new Vector2(0f, 0f),
                new Vector2(100f, h * 0.5f),
                new Vector2(317f, 924f),
                new Vector2(1920f, h - 1f),
            };
            foreach (var p in samples)
            {
                Vector2 roundTrip = BoardPointer.ScreenToStage(BoardPointer.StageToScreen(p));
                Assert.AreEqual(p.x, roundTrip.x, 0.001f, "往返 x 漂移: " + p);
                Assert.AreEqual(p.y, roundTrip.y, 0.001f, "往返 y 漂移: " + p);
            }
        }

        [Test]
        public void StageToScreen_FlipsY_OriginTopLeft()
        {
            // stage 左上原点 y 向下 → Unity 屏幕左下原点 y 向上：
            // stage 的 (0,0)（左上角）应映射到屏幕 (0, height)（同左上角位置）
            float h = Screen.height;
            Assume.That(h, Is.GreaterThan(0f));
            Vector2 topLeftStage = new Vector2(0f, 0f);
            Vector2 screen = BoardPointer.StageToScreen(topLeftStage);
            Assert.AreEqual(0f, screen.x, 0.001f);
            Assert.AreEqual(h, screen.y, 0.001f, "stage 左上原点应翻到屏幕顶部——y 翻转缺失即坐标系回退");
        }

        [Test]
        public void CellFromColliderName_ParsesAndRejects()
        {
            // 4U2 既有纯函数顺手补锁（此前无直测）：合法名解析 / 父级名不在职责内、越界拒 null
            Assert.AreEqual(new Pos(7, 5), BoardPointer.CellFromColliderName("Cell_5_7"));
            Assert.AreEqual(new Pos(0, 0), BoardPointer.CellFromColliderName("Cell_0_0"));
            Assert.IsNull(BoardPointer.CellFromColliderName("Cell_6_0"));    // 行越界
            Assert.IsNull(BoardPointer.CellFromColliderName("Cell_0_8"));    // 列越界
            Assert.IsNull(BoardPointer.CellFromColliderName("BoardBase"));
            Assert.IsNull(BoardPointer.CellFromColliderName(null));
        }
    }
}
