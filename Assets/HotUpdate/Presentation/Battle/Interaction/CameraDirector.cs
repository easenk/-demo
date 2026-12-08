using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>主相机双姿态导演（2026-11-21 用户拍板：进入游戏/备战期=棋盘正上方顶视，
    /// 战斗期=场景初始斜视角（HD-2D 配方）；备↔战切换由加载面板遮住瞬变）。
    ///
    /// 一台相机两套姿态（不引第二台相机的渲染栈/音频监听麻烦）：Bind 时把主相机
    /// 【场景初始 transform 记录为战斗姿态】（斜视角跟用户战台走、零硬编码），
    /// 备战顶视姿态由棋盘中心推导（战台几何：列 0~7 → x=-7..7、行 0~5 → z=-5..5，
    /// 中心=原点；正上方俯视、垂直向下）。
    /// Apply=瞬改 transform——突兀感由常驻转场遮罩吸收（UiRoot.Overlay，BattleRoot 接线；2026-12-08 起）。
    /// 顶视高度 PrepHeight：覆盖 BoardBase（17.2x13.2）+四周可视余量，真台可调。</summary>
    public sealed class CameraDirector : MonoBehaviour
    {
        public enum Pose { Prep, Battle }

        /// <summary>顶视高度（世界单位）：透视 FOV60 下垂直覆盖 2*H*tan(30)≈1.155H，
        /// 覆盖 13.2 跨度需 H≥11.4；取 16 留边缘余量。</summary>
        private const float PrepHeight = 16f;

        private Camera _cam;
        private Vector3 _battlePos;
        private Quaternion _battleRot;

        /// <summary>装配（BattleRoot 调）：主相机 + 场景初始姿态记录为战斗姿态。
        /// 必须在第一次 Apply(Prep) 之前调（战斗姿态以此为真源）。</summary>
        public void Bind(Camera cam)
        {
            _cam = cam;
            if (cam == null) return;
            _battlePos = cam.transform.position;
            _battleRot = cam.transform.rotation;
        }

        /// <summary>瞬切姿态（转场面板盖住时调用；幂等——重复 Apply 同姿态无副作用）。</summary>
        public void Apply(Pose pose)
        {
            if (_cam == null) return;
            if (pose == Pose.Battle)
            {
                _cam.transform.position = _battlePos;
                _cam.transform.rotation = _battleRot;
            }
            else
            {
                // 棋盘中心 (0,0,0) 正上方、垂直向下（旋转 90° 绕 X = 朝 -Y 看）
                _cam.transform.position = new Vector3(0f, PrepHeight, 0f);
                _cam.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            }
        }
    }
}
