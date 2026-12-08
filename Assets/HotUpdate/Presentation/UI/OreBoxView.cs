using System;
using System.Collections.Generic;
using AutoChess.Game;
using FairyGUI;
using UnityEngine;

namespace AutoChess.Presentation
{
    /// <summary>
    /// 晶矿区 3D 视图（4U3 收官，2026-11-29 用户拍板）：备战期晶矿 = OreOrb 3D 光球预制体经
    /// FairyGUI GoWrapper 包进 FGUI 显示树；点击区 = 按矿体显示尺寸生成的全透明 GGraph
    /// （矿三档大小不一，点击区逐颗跟随——FGUI 命中只看矩形不看透明度，透明图是标准热区做法）。
    /// 【Unity 侧管理】本类全权负责矿的实例化/缩放换算/流式摆放/冒出动画/点击/清理——
    /// FGUI 包内只提供 orebox 容器壳（用户拍板「晶矿区的管理是 Unity 侧代码，不是 FGUI 里加容器这么简单」）。
    ///
    /// 换算口径（源码实证）：FGUI 显示树本地单位=显示单位（GGraph 宽 100 即本地 100），GoWrapper
    /// 的包裹物与 GGraphics 同挂一棵变换树、祖先缩放两边抵消——球体 localScale = 目标显示直径 ÷ 球体直径。
    /// 三档显示比例自动跟随预制体根缩放（用户改 T2/T3 尺寸=改预制体，本类零改动跟随）。
    ///
    /// 材质纪律（GoWrapper 源码实证）：SetWrapTarget(go, cloneMaterial:true)——GoWrapper 对
    /// 非透明队列（≠3000）的材质强改渲染队列，若直用共享材质会污染战斗侧（内核球 2999 是
    /// 「先内核后外壳」的排序依据）；克隆路径只在克隆体上强改，customCloneMaterials 回调里
    /// 把克隆队列还原回原件口径，并代 GoWrapper 把克隆材质派发给渲染器（设了该回调后
    /// GoWrapper 不再代劳这一步）。Dispose 连带销毁包裹物与克隆材质。
    /// </summary>
    public sealed class OreBoxView
    {
        private const float T1DisplayDiameter = 80f;   // T1 档显示直径（显示单位）；T2/T3 按预制体根缩放等比放大
        private const float Gap = 10f;                 // 矿体横排间距
        private const float Margin = 14f;              // 晶矿区内边距
        private const float PopDuration = 0.25f;       // 冒出动画时长（墙钟——备战期 UI 动画不随战斗倍速）
        private const float BurstScaleMult = 40f;      // 拾取爆开特效缩放（≈0.4 世界单位≈40 显示单位——比 T1 矿半圈，用户口径"不要太大"）

        private readonly Func<GameSession> _session;
        private readonly GameObject[] _templates;      // 下标 0=T1（BattleRoot 从 YooAsset 预载注入）
        private readonly GameObject _burstTemplate;    // 4U4：拾取爆开特效预制体（光元素爆炸特效）
        private GComponent _orebox;
        private bool _warnedMissingTemplate;

        private sealed class Entry
        {
            public GoWrapper Wrapper;   // Dispose 连带销毁包裹的 GameObject 与克隆材质
            public GGraph Hit;          // 全透明点击区
        }
        private readonly List<Entry> _entries = new List<Entry>(8);

        /// <summary>4U4：拾取爆开（一次性特效——不进条目表，onUpdate 到点自毁）。</summary>
        private sealed class Burst
        {
            public GoWrapper Wrapper;
            public float SpawnedAt, Duration;
        }
        private readonly List<Burst> _bursts = new List<Burst>(4);

        /// <summary>构造：session 现势源 + 三档预制体模板（下标 0=T1；缺档=跳过该矿并告警一次）+ 拾取爆开特效模板。</summary>
        public OreBoxView(Func<GameSession> session, GameObject[] templates, GameObject burstTemplate)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            _templates = templates ?? throw new ArgumentNullException(nameof(templates));
            _burstTemplate = burstTemplate;
        }

        /// <summary>调试观察口：当前晶矿区条目数。</summary>
        public int EntryCount => _entries.Count;

        /// <summary>挂上晶矿区容器（HUD OnViewCreated 调）；挂上即按会话现势刷一轮。</summary>
        public void Attach(GComponent orebox)
        {
            Detach();
            _orebox = orebox;
            Refresh();
        }

        /// <summary>摘下（HUD OnViewClosing 调）：清光全部条目与在途爆开特效（3D 物体与克隆材质一并销毁）。</summary>
        public void Detach()
        {
            ClearEntries();
            ClearBursts();
            _orebox = null;
        }

        /// <summary>按会话现势重建晶矿区（OresOnGround 只增不减，唯一出口 PickOre——清了重摆与占位时代同口径）。</summary>
        public void Refresh()
        {
            ClearEntries();
            GameSession s = _session();
            if (s == null || _orebox == null) return;

            // 流式摆放：左上角起横排，放不下换行（三档直径不一——不做固定网格）
            float x = Margin, y = Margin, rowHeight = 0f;
            foreach (OreDrop ore in s.OresOnGround)
            {
                int tier = Mathf.Clamp(ore.Tier, 1, 3);
                GameObject template = _templates[tier - 1];
                if (template == null)
                {
                    if (!_warnedMissingTemplate)
                    {
                        _warnedMissingTemplate = true;
                        Debug.LogWarning($"[OreBoxView] T{tier} 矿预制体缺失（BattleRoot 预载失败？）——该档矿不显示");
                    }
                    continue;
                }

                float diameter = DisplayDiameter(tier, template);
                if (x + diameter > _orebox.width - Margin && x > Margin)
                {
                    x = Margin;
                    y += rowHeight + Gap;
                    rowHeight = 0f;
                }

                SpawnOne(ore, tier, template, diameter, x, y);
                rowHeight = Mathf.Max(rowHeight, diameter);
                x += diameter + Gap;
            }
        }

        // ─────────────────────── 内部 ───────────────────────

        /// <summary>球体直径（预制体序列化值——对资产对象读取安全）：壳子局部直径 × 档位根缩放。</summary>
        private static float WorldDiameter(GameObject template)
        {
            Transform shell = template.transform.Find("Shell");
            float shellDia = shell != null ? Mathf.Abs(shell.localScale.x) : 0.8f;
            return shellDia * Mathf.Abs(template.transform.localScale.x);
        }

        /// <summary>该档显示直径：T1 基准 × 档位世界直径比例（用户改预制体尺寸自动跟随）。</summary>
        private float DisplayDiameter(int tier, GameObject template)
        {
            float t1 = WorldDiameter(_templates[0]);
            if (t1 <= 0.0001f) return T1DisplayDiameter;
            return T1DisplayDiameter * WorldDiameter(template) / t1;
        }

        private void SpawnOne(OreDrop ore, int tier, GameObject template, float diameter, float x, float y)
        {
            GameObject go = UnityEngine.Object.Instantiate(template);
            go.name = $"Ore_T{tier}_{ore.Id}";

            // 缩放换算：localScale × (T1显示直径 ÷ T1世界直径) ——三档乘同一系数，档间比例保持预制体现状
            float scaleMult = T1DisplayDiameter / Mathf.Max(WorldDiameter(_templates[0]), 0.0001f);
            Vector3 targetScale = go.transform.localScale * scaleMult;

            var renderers = go.GetComponentsInChildren<MeshRenderer>();

            var wrapper = new GoWrapper();
            wrapper.customCloneMaterials = backup => ApplyClonedMaterials(backup, renderers);
            wrapper.SetWrapTarget(go, true);          // 克隆材质（防污染战斗侧共享材质——类注释材质纪律）
            (_orebox.displayObject as Container).AddChild(wrapper);   // 原生 DisplayObject 挂容器显示树（非 GObject 通道）

            // 球心落在格子中心：GoWrapper 的包裹物原点=球心（z=0 与 FGUI 图形同层）
            wrapper.SetPosition(x + diameter * 0.5f, y + diameter * 0.5f, 0f);

            // 全透明点击热区（逐颗按显示直径生成——矿大小不一、热区跟着不一）
            var hit = new GGraph();
            hit.SetSize(diameter, diameter);
            hit.DrawRect(diameter, diameter, 0, Color.clear, Color.clear);
            hit.SetXY(x, y);
            int oreId = ore.Id;
            float burstX = x + diameter * 0.5f, burstY = y + diameter * 0.5f;
            hit.onClick.Add(() =>
            {
                // 批次4X：晶矿点击音（先响后判——点到就响，与手感一致）
                AutoChess.Runtime.AudioService.PlayUiSfx(AutoChess.Runtime.AudioService.SfxOreClick);

                // 4U4：捡矿成功即在原位播放爆开特效（矿被刷新清掉——爆开是独立展示对象，不受影响）
                if (_session()?.PickOre(oreId) == true) SpawnBurst(burstX, burstY);
            });
            _orebox.AddChild(hit);   // 后加=GObject 通道的顶层层级（点击判定在 3D 球之上）

            // 冒出动画（4U3 设计口径：进备战期从晶矿区冒出）：easeOutBack 弹一下——墙钟驱动
            float born = Time.realtimeSinceStartup;
            go.transform.localScale = Vector3.zero;
            wrapper.onUpdate += ctx =>
            {
                float a = (Time.realtimeSinceStartup - born) / PopDuration;
                if (a >= 1f) { go.transform.localScale = targetScale; return; }
                go.transform.localScale = targetScale * PopEaseOutBack(a);
            };

            _entries.Add(new Entry { Wrapper = wrapper, Hit = hit });
        }

        /// <summary>克隆材质善后（GoWrapper 设了 customCloneMaterials 后把「派发克隆」责任转给本回调——源码实证）：
        /// ① 还原渲染队列（GoWrapper 强改非 3000 队列的克隆为 3000；内核 2999 = 先内核后外壳的排序依据，必须还原）；
        /// ② 把克隆材质派发到渲染器（回调逐渲染器触发，前几轮字典不全时未命中原件保持——幂等无害）。</summary>
        private static void ApplyClonedMaterials(Dictionary<Material, Material> backup, MeshRenderer[] renderers)
        {
            foreach (var kv in backup)
                kv.Value.renderQueue = kv.Key.renderQueue;

            for (int i = 0; i < renderers.Length; i++)
            {
                MeshRenderer r = renderers[i];
                if (r == null) continue;   // 矿已被 Dispose（防御——正常链路先摘 onUpdate 再无本回调）
                Material[] mats = r.sharedMaterials;
                bool changed = false;
                for (int j = 0; j < mats.Length; j++)
                {
                    Material m = mats[j];
                    if (m != null && backup.TryGetValue(m, out Material clone)) { mats[j] = clone; changed = true; }
                }
                if (changed) r.sharedMaterials = mats;
            }
        }

        private static float PopEaseOutBack(float a)
        {
            const float c1 = 1.70158f;
            const float c3 = c1 + 1f;
            float t = a - 1f;
            return 1f + c3 * t * t * t + c1 * t * t;
        }

        // ─────────────────── 4U4：拾取爆开特效（GoWrapper 入 FGUI，一次性自毁） ───────────────────

        /// <summary>在晶矿区指定显示坐标播放拾取爆开特效：克隆材质（防污染战斗侧共享材质，粒子队列 3000 正是 UI 需要的，
        /// 不还原队列）→ GoWrapper 入容器 → 按 BurstScaleMult 定显示尺寸 → onUpdate 计时到点隐藏，
        /// Dispose 延到 UpdateContext.OnEnd（整棵显示树本帧 Update 结束后）——在自身 Update 内 Dispose 会空引用。</summary>
        private void SpawnBurst(float displayX, float displayY)
        {
            if (_burstTemplate == null || _orebox == null) return;

            GameObject go = UnityEngine.Object.Instantiate(_burstTemplate);
            go.name = "Ore_Burst";
            var renderers = go.GetComponentsInChildren<Renderer>(true);

            var wrapper = new GoWrapper();
            wrapper.customCloneMaterials = backup => AssignClones(backup, renderers);
            wrapper.SetWrapTarget(go, true);
            (_orebox.displayObject as Container).AddChild(wrapper);
            wrapper.SetPosition(displayX, displayY, 0f);
            go.transform.localScale = Vector3.one * BurstScaleMult;

            var burst = new Burst
            {
                Wrapper = wrapper,
                SpawnedAt = Time.realtimeSinceStartup,
                Duration = MeasureDuration(_burstTemplate),
            };
            _bursts.Add(burst);
            bool expired = false;
            wrapper.onUpdate += ctx =>
            {
                if (expired) return;
                if (Time.realtimeSinceStartup - burst.SpawnedAt < burst.Duration + 0.15f) return;
                expired = true;
                _bursts.Remove(burst);
                wrapper.visible = false;   // 先隐藏；本帧 ApplyClipping 照常走（_renderers 还活着）
                // Dispose 延到整棵显示树本帧 Update 结束后（UpdateContext.OnEnd）——
                // 在 onUpdate 里直接 Dispose 会把 _renderers 置 null，同一 Update 后续的
                // ApplyClipping 立即空引用（GoWrapper.cs:337，2026-12-08 真台实抓）
                UpdateContext.OnEnd += () => wrapper.Dispose();
            };
        }

        private static void AssignClones(Dictionary<Material, Material> backup, Renderer[] renderers)
        {
            for (int i = 0; i < renderers.Length; i++)
            {
                Renderer r = renderers[i];
                if (r == null) continue;
                Material[] mats = r.sharedMaterials;
                bool changed = false;
                for (int j = 0; j < mats.Length; j++)
                {
                    Material m = mats[j];
                    if (m != null && backup.TryGetValue(m, out Material clone)) { mats[j] = clone; changed = true; }
                }
                if (changed) r.sharedMaterials = mats;
            }
        }

        /// <summary>特效时长（=池口径同款：发射时长+首尾粒子寿命，封顶 4.5 秒）。</summary>
        private static float MeasureDuration(GameObject template)
        {
            float max = 0.4f;
            var systems = template.GetComponentsInChildren<ParticleSystem>(true);
            for (int i = 0; i < systems.Length; i++)
            {
                var ps = systems[i];
                if (!ps.gameObject.activeSelf) continue;
                var main = ps.main;
                float d = Mathf.Max(main.startDelay.constantMax, main.startDelay.constant)
                          + main.duration
                          + Mathf.Max(main.startLifetime.constantMax, main.startLifetime.constant);
                if (d > max) max = d;
            }
            return Mathf.Min(max + 0.25f, 4.5f);
        }

        private void ClearBursts()
        {
            for (int i = 0; i < _bursts.Count; i++) _bursts[i].Wrapper?.Dispose();
            _bursts.Clear();
        }

        private void ClearEntries()
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                Entry e = _entries[i];
                e.Wrapper?.Dispose();   // 连带 Destroy 包裹的 GameObject + 克隆材质（GoWrapper.Dispose 源码）
                e.Hit?.Dispose();
            }
            _entries.Clear();
        }
    }
}
