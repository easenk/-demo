using AutoChess.Runtime;
using NUnit.Framework;
using UnityEngine;

namespace AutoChess.Tests
{
    /// <summary>
    /// AppSettings 契约锁（4Z 补测，2026-12-08）：帧率三档收敛/落盘/加载/应用。
    /// 音量双滑条走 FMOD VCA——EditMode 无 bank 装载，运行时行为已由作者真台验证，不在此锁。
    /// 纪律：测试会写 PlayerPrefs 与 Application.targetFrameRate——SetUp 记原值、TearDown 还原，
    /// 不许把作者的真实偏好洗掉。
    /// </summary>
    [TestFixture]
    public class AppSettingsTests
    {
        /// <summary>与 AppSettings.KeyFrameRate 对齐（私有常量的测试侧镜像）。</summary>
        private const string Key = "AutoChess.FrameRate";

        private int _savedRaw;          // -1 = 原本无键
        private int _savedVSync;

        [SetUp]
        public void SetUp()
        {
            _savedRaw = PlayerPrefs.HasKey(Key) ? PlayerPrefs.GetInt(Key) : -1;
            _savedVSync = QualitySettings.vSyncCount;
        }

        [TearDown]
        public void TearDown()
        {
            if (_savedRaw < 0) PlayerPrefs.DeleteKey(Key);
            else PlayerPrefs.SetInt(Key, _savedRaw);
            PlayerPrefs.Save();
            AppSettings.Load();   // 按还原后的偏好重新应用
            QualitySettings.vSyncCount = _savedVSync;
        }

        // ── Normalize：任意值收敛到三档（边界含端点）──

        [Test]
        public void Normalize_Boundaries_MapToThreeTiers()
        {
            Assert.AreEqual(FrameRateOption.Fps30, AppSettings.Normalize(0));
            Assert.AreEqual(FrameRateOption.Fps30, AppSettings.Normalize(29));
            Assert.AreEqual(FrameRateOption.Fps30, AppSettings.Normalize(30));
            Assert.AreEqual(FrameRateOption.Fps30, AppSettings.Normalize(59));   // 59 < 60 → 30 档（收敛规则，不是四舍五入）
            Assert.AreEqual(FrameRateOption.Fps60, AppSettings.Normalize(60));
            Assert.AreEqual(FrameRateOption.Fps60, AppSettings.Normalize(119));
            Assert.AreEqual(FrameRateOption.Fps120, AppSettings.Normalize(120));
            Assert.AreEqual(FrameRateOption.Fps120, AppSettings.Normalize(240));
            Assert.AreEqual(FrameRateOption.Fps120, AppSettings.Normalize(int.MaxValue));
        }

        [Test]
        public void Normalize_Negative_FallsTo30()
        {
            Assert.AreEqual(FrameRateOption.Fps30, AppSettings.Normalize(-5));
        }

        // ── SetFrameRate：钳制 + 落盘 + 立即应用──

        [Test]
        public void SetFrameRate_OffTierValue_ClampsAndPersists()
        {
            AppSettings.SetFrameRate(45);
            Assert.AreEqual(FrameRateOption.Fps30, AppSettings.FrameRate);
            Assert.AreEqual(30, PlayerPrefs.GetInt(Key));
        }

        [Test]
        public void SetFrameRate_AppliesTargetAndDisablesVSync()
        {
            AppSettings.SetFrameRate(60);
            Assert.AreEqual(AppSettings.AppliedFrameRate, Application.targetFrameRate);
            Assert.AreEqual(0, QualitySettings.vSyncCount);   // 垂直同步必须关，否则 targetFrameRate 被屏刷接管
            Assert.Greater(AppSettings.AppliedFrameRate, 0);
        }

        [Test]
        public void SetFrameRate120_ClampedToDisplayRefresh()
        {
            AppSettings.SetFrameRate(120);
            Assert.AreEqual(FrameRateOption.Fps120, AppSettings.FrameRate);   // 原始选择不被改写（UI 显示玩家选的那档）
            double refresh = Screen.currentResolution.refreshRateRatio.value;
            int expected = refresh > 0 && 120 > refresh + 1 ? (int)System.Math.Round(refresh) : 120;
            Assert.AreEqual(expected, AppSettings.AppliedFrameRate);   // 实际应用值被屏刷钳过（60Hz 屏选 120 实际 60）
        }

        // ── Load：读档 / 脏值兜底 / 缺键默认 / 幂等──

        [Test]
        public void Load_SavedValue_RoundTrips()
        {
            PlayerPrefs.SetInt(Key, 120);
            AppSettings.Load();
            Assert.IsTrue(AppSettings.IsLoaded);
            Assert.AreEqual(FrameRateOption.Fps120, AppSettings.FrameRate);
        }

        [Test]
        public void Load_DirtyValue_Normalizes()
        {
            PlayerPrefs.SetInt(Key, 77);   // 旧版本/手改存档的脏值
            AppSettings.Load();
            Assert.AreEqual(FrameRateOption.Fps60, AppSettings.FrameRate);
        }

        [Test]
        public void Load_MissingKey_Defaults60()
        {
            PlayerPrefs.DeleteKey(Key);
            AppSettings.Load();
            Assert.AreEqual(FrameRateOption.Fps60, AppSettings.FrameRate);
        }

        [Test]
        public void Load_Twice_Idempotent()
        {
            PlayerPrefs.SetInt(Key, 30);
            AppSettings.Load();
            int first = AppSettings.AppliedFrameRate;
            AppSettings.Load();
            Assert.AreEqual(FrameRateOption.Fps30, AppSettings.FrameRate);
            Assert.AreEqual(first, AppSettings.AppliedFrameRate);
        }
    }
}
