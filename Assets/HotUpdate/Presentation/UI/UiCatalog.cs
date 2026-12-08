using System.Collections.Generic;
using AutoChess.Game;
using FairyGUI;

namespace AutoChess.Presentation
{
    /// <summary>
    /// FGUI 包资源目录（批次4U1）：包名与"棋子 id → 立绘资源名"映射的单一真源。
    /// 立绘命名 = 用户 FGUI 包内 role0~role17，与 Res/Art/MainRole 文件夹 0 基映射同款
    /// （roleN ↔ 文件夹 N ↔ CharId N+1，UnitActorConfig 同源约定：角色键 = CharId，素材文件夹 = CharId-1）。
    /// 族名从 SynergyTable 查 DisplayName（表是唯一真源，不在这里复抄中文名）。
    /// </summary>
    public static class UiCatalog
    {
        public const string PackageName = "BattlePackage";

        /// <summary>包的 YooAsset 定位（描述符 = 本定位 + "_fui.bytes" = Assets/Res/Battle/UI/BattlePackage_fui.bytes；
        /// 图集等资源按裸名拼回同目录）。战斗包就绪后由 BattleRoot 装配时 Load——包常驻整局。</summary>
        public const string PackageLocation = "Assets/Res/Battle/UI/" + PackageName;

        /// <summary>通用 UI 包（2026-12-08 用户拍板分包）：转场加载遮罩等「跨场景要用的件」。
        /// 为什么必须独立于战斗包：遮罩的用途恰恰是盖住「战斗包首次加载/下载」那段耗时——
        /// 资源住在战斗包里就成了鸡生蛋（遮罩要等自己的包加载完才敢出现）。
        /// 归属 YooAsset 的 CorePackage（首包内置），开机即装、全程不卸。</summary>
        public const string CommonPackageName = "CommonPackage";

        /// <summary>通用包的 YooAsset 定位（描述符 = 本定位 + "_fui.bytes" = Assets/Res/Core/UI/CommonPackage_fui.bytes）。</summary>
        public const string CommonPackageLocation = "Assets/Res/Core/UI/" + CommonPackageName;

        private static readonly Dictionary<int, string> PortraitUrls = new Dictionary<int, string>(18);
        private static readonly Dictionary<int, string> EquipmentIconUrls = new Dictionary<int, string>(16);
        private static string _mainRoleUrl;

        /// <summary>棋子信息卡组件（Item_MainRole）的包内 url——棋盘格/备战卡 roleBox 装载器装它
        ///（4U3 loader 制：格上棋子 = roleBox.url = 本值 + component 内刷立绘/名字）。
        /// 双姿势取值：GetItemURL 查无时按包内 item 手拼标准 url（同构兜底——dump 实证
        /// GetItemURL 对该组件偶发空返回，手拼 "ui://包id+组件id" 与其实现一致）。</summary>
        public static string MainRoleUrl
        {
            get
            {
                if (_mainRoleUrl != null) return _mainRoleUrl;
                _mainRoleUrl = UIPackage.GetItemURL(PackageName, "Item_MainRole");
                if (string.IsNullOrEmpty(_mainRoleUrl))
                {
                    UIPackage pkg = UIPackage.GetByName(PackageName);
                    PackageItem item = pkg?.GetItemByName("Item_MainRole");
                    if (item != null) _mainRoleUrl = "ui://" + pkg.id + item.id;
                }
                return _mainRoleUrl;
            }
        }

        /// <summary>棋子立绘的包内 url（null = 越界 id；url 为 null/空 = 包内缺资源——调用方置空槽显示）。</summary>
        public static string PortraitUrl(int charId)
        {
            if (charId < 1 || charId > 18) return null;
            if (!PortraitUrls.TryGetValue(charId, out string url))
            {
                url = UIPackage.GetItemURL(PackageName, "role" + (charId - 1));
                PortraitUrls[charId] = url;
            }
            return url;
        }

        /// <summary>羁绊族显示名（查 SynergyTable；未知族返回空串）。</summary>
        public static string FactionName(SynergyId id)
        {
            foreach (SynergyDef def in GameTables.Default.Synergies.All)
                if (def.Id == id) return def.DisplayName;
            return string.Empty;
        }

        /// <summary>装备图标的包内 url（批次4U2）。资源名约定 = 装备显示名（用户 2026-11-21 发布包内
        /// 11 张图标以「铁剑/魔珠/鳞甲/饮血剑/处刑之刃/疾风连弩/蓝晶坠/秘法典/巨人腰带/荆棘之甲/禁魔斗篷」
        /// 中文实名入包）——查 EquipmentTable 拿 DisplayName 再换 url，显示名与资源名单一真源。
        /// 越界 id / 表外 id / 包内缺资源 = null（调用方置空槽显示）。</summary>
        public static string EquipmentIconUrl(int defId)
        {
            if (defId <= 0) return null;
            if (EquipmentIconUrls.TryGetValue(defId, out string url)) return url;

            EquipmentTable table = GameTables.Default.Equipment;
            if (table == null) return null;
            EquipmentDef def = table.Get(defId);
            if (def.Id == 0) return null;

            url = UIPackage.GetItemURL(PackageName, def.DisplayName);
            EquipmentIconUrls[defId] = url;   // 缺资源也缓存（null=GetItemURL 查无时返回 null）——包更新后重开一局即重新解析
            return url;
        }
    }
}
