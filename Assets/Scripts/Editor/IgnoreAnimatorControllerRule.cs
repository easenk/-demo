using System;
using YooAsset.Editor;

namespace AutoChess.EditorTools
{
    /// <summary>
    /// 本工程的包级忽略规则（包级 IgnoreRuleName 引用它）：在 NormalIgnoreRule 基础上做两处定制。
    ///
    /// ① 额外忽略动画控制器（.controller / .overrideController）：
    ///    素材包自带的 Xxx.controller 与同目录同名的 Xxx.png / Xxx.anim 在 SupportExtensionless
    ///    （路径剥扩展名寻址）下地址相同，触发 YooAsset「Location already exists」刷屏 22 条；
    ///    本工程表现层为序列帧 + 公告板，运行时从不经 YooAsset 加载 AnimatorController，
    ///    烘焙器走 AssetDatabase，也不依赖清单条目，故可安全排除。
    ///
    /// ② 额外放行 .bank（FMOD 音频包）：
    ///    .bank 是 Unity 不认识的扩展名，导入类型 = DefaultAsset，NormalIgnoreRule 会以
    ///    「Default asset cannot be packed」整体拒收（实测刷屏 6 条，音频根本没进包）。
    ///    这里放行后由专门的收集器用 PackRawFile（打包原生文件）收进包，运行时用
    ///    ResourcePackage.LoadBundleFileSync(location).GetRawFileData() 取原始字节喂 FMOD。
    /// </summary>
    public class IgnoreAnimatorControllerRule : IAssetIgnoreRule
    {
        // 除扩展名白名单外，其余判断与 NormalIgnoreRule 逐条保持一致（组合而非复制）
        private readonly NormalIgnoreRule _normal = new NormalIgnoreRule();

        public bool IsIgnoreAsset(EditorAssetInfo assetInfo)
        {
            string ext = assetInfo.FileExtension;
            if (ext.Equals(".controller", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".overrideController", StringComparison.OrdinalIgnoreCase))
                return true;

            // FMOD bank：放行（交给 PackRawFile 收集器的组）
            if (ext.Equals(".bank", StringComparison.OrdinalIgnoreCase))
                return false;

            return _normal.IsIgnoreAsset(assetInfo);
        }
    }
}
