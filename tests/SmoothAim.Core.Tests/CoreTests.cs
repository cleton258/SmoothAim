using System.Runtime.InteropServices;
using SmoothAim.Core;
using Xunit;

namespace SmoothAim.Core.Tests;

public sealed class FakeMouseApi : IMouseSettingsApi
{
    public MouseSettings State { get; set; } = new(1, 6, 10, 12);
    public List<string> Log { get; } = new();
    public bool FailWrite { get; set; }
    public MouseSettings Read() { Log.Add("read"); return State; }
    public void Write(MouseSettings s) { if (FailWrite) throw new InvalidOperationException("falha"); Log.Add("write"); State = s; }
}

public class MouseSettingsTests
{
    [Fact]
    public void PointerSpeedPosition6Of11IsWindowsDefault10()
    {
        Assert.Equal(10, MouseSettings.PositionToSpi(6));
        Assert.Equal(6, MouseSettings.SpiToPosition(10));
        Assert.Equal(1, MouseSettings.PositionToSpi(1));
        Assert.Equal(20, MouseSettings.PositionToSpi(11));
        Assert.Equal(20, MouseSettings.PositionToSpi(99));   // clamp
        Assert.Equal(1, MouseSettings.PositionToSpi(-3));
    }

    [Fact]
    public void NoAccelerationSetsAllThreeParametersToZero()
    {
        var s = MouseSettings.NoAcceleration(6);
        Assert.Equal(0, s.MouseSpeedAccel);
        Assert.Equal(0, s.Threshold1);
        Assert.Equal(0, s.Threshold2);
        Assert.Equal(10, s.PointerSpeed);
        Assert.False(s.AccelerationEnabled);
    }

    [Fact]
    public void ApplyCreatesBackupBeforeWriting()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid());
        var api = new FakeMouseApi();
        var svc = new MouseSettingsService(api, dir);
        var before = api.State;
        svc.Apply(MouseSettings.NoAcceleration(6));
        Assert.Equal(new[] { "read", "write" }, api.Log.ToArray());   // leu (backup) antes de escrever
        Assert.Equal(MouseSettings.NoAcceleration(6), api.State);
        Assert.Single(svc.ListBackups());
        Assert.True(File.Exists(Path.Combine(dir, "original.json")));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void RestoreLatestReturnsExactPreviousState()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid());
        var api = new FakeMouseApi();
        var svc = new MouseSettingsService(api, dir);
        var original = api.State;
        svc.Apply(MouseSettings.NoAcceleration(6));
        Assert.True(svc.RestoreLatest());
        Assert.Equal(original, api.State);
        Assert.False(svc.RestoreLatest());   // backup consumido
        Directory.Delete(dir, true);
    }

    [Fact]
    public void RestoreOriginalSurvivesMultipleApplies()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid());
        var api = new FakeMouseApi();
        var svc = new MouseSettingsService(api, dir);
        var original = api.State;
        svc.Apply(MouseSettings.NoAcceleration(3));
        svc.Apply(MouseSettings.NoAcceleration(9));
        Assert.True(svc.RestoreOriginal());
        Assert.Equal(original, api.State);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void FailedWriteDoesNotLoseBackup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid());
        var api = new FakeMouseApi { FailWrite = true };
        var svc = new MouseSettingsService(api, dir);
        Assert.Throws<InvalidOperationException>(() => svc.Apply(MouseSettings.NoAcceleration(6)));
        Assert.Single(svc.ListBackups());
        Directory.Delete(dir, true);
    }

    [Fact]
    public void RestoreWindowsDefaultsAppliesDefaultWithBackup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sa-" + Guid.NewGuid());
        var api = new FakeMouseApi { State = MouseSettings.NoAcceleration(11) };
        var svc = new MouseSettingsService(api, dir);
        svc.RestoreWindowsDefaults();
        Assert.Equal(MouseSettings.WindowsDefault, api.State);
        Assert.Single(svc.ListBackups());
        Directory.Delete(dir, true);
    }
}

public class ProfileStoreTests
{
    private static string TempDir() => Path.Combine(Path.GetTempPath(), "sp-" + Guid.NewGuid());

    [Fact]
    public void SaveLoadRoundTrip()
    {
        var dir = TempDir(); var store = new ProfileStore(dir);
        store.Save(new AppSettings { Name = "FPS", Algorithm = FilterAlgorithm.OneEuro, Smooth = 42, PointerSpeedPosition = 7, DisableAcceleration = true });
        var l = store.Load("FPS");
        Assert.NotNull(l);
        Assert.Equal(FilterAlgorithm.OneEuro, l!.Algorithm);
        Assert.Equal(42, l.Smooth);
        Assert.Equal(7, l.PointerSpeedPosition);
        Assert.Contains("OneEuro", File.ReadAllText(Path.Combine(dir, "FPS.json")));   // JSON legível
        Directory.Delete(dir, true);
    }

    [Fact]
    public void LoadClampsOutOfRangeValues()
    {
        var dir = TempDir(); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "x.json"), "{\"Name\":\"x\",\"Smooth\":500,\"PointerSpeedPosition\":-4,\"Algorithm\":\"Ema\"}");
        var l = new ProfileStore(dir).Load("x")!;
        Assert.Equal(100, l.Smooth);
        Assert.Equal(1, l.PointerSpeedPosition);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void CorruptJsonReturnsNullInsteadOfThrowing()
    {
        var dir = TempDir(); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "bad.json"), "{ nao e json");
        Assert.Null(new ProfileStore(dir).Load("bad"));
        Assert.Null(new ProfileStore(dir).Load("inexistente"));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void NamesCannotEscapeTheProfileDirectory()
    {
        var dir = TempDir(); var store = new ProfileStore(dir);
        store.Save(new AppSettings { Name = "..\\..\\evil/../x" });
        Assert.All(Directory.GetFiles(dir), f => Assert.Equal(Path.GetFullPath(dir), Path.GetDirectoryName(Path.GetFullPath(f))));
        Assert.Equal("Default", ProfileStore.SanitizeName("   "));
        Assert.DoesNotContain("..", ProfileStore.SanitizeName("a..b"));
        Directory.Delete(dir, true);
    }

    [Fact]
    public void ListAndDelete()
    {
        var dir = TempDir(); var store = new ProfileStore(dir);
        store.Save(new AppSettings { Name = "B" }); store.Save(new AppSettings { Name = "a" });
        Assert.Equal(new[] { "a", "B" }, store.List().ToArray());
        Assert.True(store.Delete("a"));
        Assert.False(store.Delete("a"));
        Assert.Single(store.List());
        Directory.Delete(dir, true);
    }
}

public class DpiTests
{
    [Fact]
    public void FactorIsTargetOverSensorAndClamped()
    {
        Assert.Equal(1.0, DpiScale.Factor(800, 800));
        Assert.Equal(2.0, DpiScale.Factor(1600, 800));
        Assert.Equal(0.5, DpiScale.Factor(400, 800));
        Assert.Equal(1.0, DpiScale.Factor(0, 800));
        Assert.Equal(1.0, DpiScale.Factor(800, -5));
        Assert.Equal(40.0, DpiScale.Factor(32000, 100));
        Assert.Equal(0.05, DpiScale.Factor(100, 32000));
    }

    [Fact]
    public void AxesAreIndependent()
    {
        Assert.Equal("X ×2.00 · Y ×0.50", DpiScale.Describe(1600, 400, 800));
    }

    [Fact]
    public void SettingsClampDpiAndKeepOldProfilesValid()
    {
        var s = new AppSettings { SensorDpi = 5, DpiX = 99999, DpiY = -1 }.Normalized();
        Assert.Equal(100, s.SensorDpi);
        Assert.Equal(32000, s.DpiX);
        Assert.Equal(100, s.DpiY);
        var dir = Path.Combine(Path.GetTempPath(), "sd-" + Guid.NewGuid()); Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "old.json"), "{\"Name\":\"old\",\"Smooth\":10}");   // perfil sem campos de DPI
        var l = new ProfileStore(dir).Load("old")!;
        Assert.Equal(800, l.DpiX); Assert.Equal(800, l.DpiY); Assert.False(l.LinkXY);   // independentes por defeito
        Directory.Delete(dir, true);
    }

    [Fact]
    public void XAndYCanBeSetIndependentlyAndExactly()
    {
        var s = new AppSettings { SensorDpi = 800, DpiX = 1234, DpiY = 3000 }.Normalized();
        Assert.False(s.LinkXY);
        Assert.Equal(1234, s.DpiX); Assert.Equal(3000, s.DpiY);
        Assert.True(DpiScale.Factor(s.DpiX, s.SensorDpi) != DpiScale.Factor(s.DpiY, s.SensorDpi));
    }

    [Fact]
    public void DpiXAndYRoundTripInProfile()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sd-" + Guid.NewGuid()); var st = new ProfileStore(dir);
        st.Save(new AppSettings { Name = "p", SensorDpi = 1600, DpiX = 3200, DpiY = 800, LinkXY = false });
        var l = st.Load("p")!;
        Assert.Equal(1600, l.SensorDpi); Assert.Equal(3200, l.DpiX); Assert.Equal(800, l.DpiY); Assert.False(l.LinkXY);
        Directory.Delete(dir, true);
    }
}

public class DpiSlowMovementTests
{
    [Fact]
    public void LogSliderRoundTripsAndCoversBothDirections()
    {
        Assert.Equal(0, DpiScale.ToPos(DpiScale.MinDpi), 6);
        Assert.Equal(1000, DpiScale.ToPos(DpiScale.MaxDpi), 6);
        foreach (var d in new[] { 100, 200, 400, 800, 1600, 3200, 12800, 32000 })
            Assert.Equal(d, DpiScale.FromPos(DpiScale.ToPos(d)));
        // metade do slider fica entre os extremos, não em 16 000 (escala linear)
        Assert.InRange(DpiScale.FromPos(500), 1500, 2000);
    }

    [Fact]
    public void ReducingDpiSlowsMovement()
    {
        Assert.Equal(400, DpiScale.DpiForFactor(0.5, 800));
        Assert.Equal(200, DpiScale.DpiForFactor(0.25, 800));
        Assert.Equal(0.5, DpiScale.Factor(DpiScale.DpiForFactor(0.5, 800), 800));
        Assert.Equal("50% mais lento", DpiScale.SpeedLabel(0.5));
        Assert.Equal("100% mais rápido", DpiScale.SpeedLabel(2));
        Assert.Equal("1:1", DpiScale.SpeedLabel(1));
    }
}

public class FilterMathTests
{
    // Valores calculados pelo motor nativo (EstimatedDelayMs em filters.hpp): a interface tem de mostrar o mesmo.
    [Theory]
    [InlineData(FilterAlgorithm.Off, 50, 0.0)]
    [InlineData(FilterAlgorithm.Ema, 1, 0.0)]
    [InlineData(FilterAlgorithm.Ema, 50, 17.410503567)]
    [InlineData(FilterAlgorithm.Ema, 100, 50.0)]
    [InlineData(FilterAlgorithm.OneEuro, 1, 0.031830989)]
    [InlineData(FilterAlgorithm.OneEuro, 50, 1.763994323)]
    [InlineData(FilterAlgorithm.OneEuro, 100, 106.103295395)]
    [InlineData(FilterAlgorithm.AdaptiveLowPass, 1, 0.0)]
    [InlineData(FilterAlgorithm.AdaptiveLowPass, 50, 29.696969697)]
    [InlineData(FilterAlgorithm.AdaptiveLowPass, 100, 60.0)]
    public void DelayMatchesNativeEngine(FilterAlgorithm algorithm, int smooth, double expectedMs)
    {
        Assert.Equal(expectedMs, FilterMath.DelayMs(algorithm, smooth), 6);
    }

    [Fact]
    public void DelayClampsOutOfRangeSlider()
    {
        Assert.Equal(FilterMath.DelayMs(FilterAlgorithm.Ema, 100), FilterMath.DelayMs(FilterAlgorithm.Ema, 5000), 9);
        Assert.Equal(FilterMath.DelayMs(FilterAlgorithm.Ema, 1), FilterMath.DelayMs(FilterAlgorithm.Ema, -7), 9);
    }
}

public class PollingRateTests
{
    [Fact]
    public void IntervalAndEventsFollowHz()
    {
        Assert.Equal(1.0, PollingRate.IntervalMs(1000), 9);
        Assert.Equal(8.0, PollingRate.IntervalMs(125), 9);
        Assert.Equal(0.125, PollingRate.IntervalMs(8000), 9);
        Assert.Equal(0.5, PollingRate.AverageWaitMs(1000), 9);
        Assert.Equal(10.0, PollingRate.EventsIn(10.0, 1000), 9);
        Assert.Equal(80.0, PollingRate.EventsIn(10.0, 8000), 9);
    }

    [Fact]
    public void InvalidHzIsClampedOrDefaulted()
    {
        Assert.Equal(PollingRate.MinHz, PollingRate.Clamp(-5));
        Assert.Equal(PollingRate.MaxHz, PollingRate.Clamp(10_000_000));
        Assert.Equal(1.0, PollingRate.IntervalMs(double.NaN), 9);
    }

    [Fact]
    public void HzIsNormalizedAndRoundTripsInProfile()
    {
        Assert.Equal(1000, new AppSettings().Normalized().MouseHz);
        Assert.Equal(PollingRate.MaxHz, new AppSettings { MouseHz = 99999 }.Normalized().MouseHz);
        var dir = Path.Combine(Path.GetTempPath(), "sd-" + Guid.NewGuid()); var st = new ProfileStore(dir);
        st.Save(new AppSettings { Name = "hz", MouseHz = 4000 });
        Assert.Equal(4000, st.Load("hz")!.MouseHz);
        File.WriteAllText(Path.Combine(dir, "old.json"), "{\"Name\":\"old\"}");   // perfil antigo sem MouseHz
        Assert.Equal(1000, st.Load("old")!.MouseHz);
        Directory.Delete(dir, true);
    }
}

public class InteropLayoutTests
{
    [Fact]
    public void StructSizesMatchNativeHeader()
    {
        Assert.Equal(24, Marshal.SizeOf<SaSample>());
        Assert.Equal(176, Marshal.SizeOf<SaStats>());
    }

    [Fact]
    public void CursorLayerIsReportedAsUnavailable()
    {
        ICursorOutputLayer l = new NoCursorOutputLayer();
        Assert.False(l.IsAvailable);
        Assert.Contains("NÃO DISPONÍVEL", l.StatusMessage);
    }
}
