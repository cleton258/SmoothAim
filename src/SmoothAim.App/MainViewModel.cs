using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SmoothAim.Core;

namespace SmoothAim.App;

internal static class Palette
{
    public static readonly Brush Green = Make(0x00, 0xE5, 0xA8);
    public static readonly Brush Red = Make(0xFF, 0x54, 0x70);
    public static readonly Brush Amber = Make(0xFF, 0xB5, 0x47);
    public static readonly Brush Grey = Make(0x7D, 0x89, 0xA6);
    public static readonly Brush PillOn = Make(0x0C, 0x3A, 0x30);
    public static readonly Brush PillOff = Make(0x3A, 0x18, 0x22);
    private static Brush Make(byte r, byte g, byte b) { var br = new SolidColorBrush(Color.FromRgb(r, g, b)); br.Freeze(); return br; }
}

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Notify([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Notify(n); return true;
    }
}

public sealed class ButtonRow : Observable
{
    private string _down = "0", _up = "0";
    public string Name { get; }
    public ButtonRow(string name) { Name = name; }
    public string Down { get => _down; set => Set(ref _down, value); }
    public string Up { get => _up; set => Set(ref _up, value); }
}

/// <summary>Estado visual de uma página: etiqueta ATIVO/DESATIVADO e mensagem de estado.</summary>
public sealed class PageState : Observable
{
    private string _pill = "", _status = "";
    private Brush _pillFore = Palette.Grey, _pillBack = Palette.PillOff, _statusBrush = Palette.Green;
    public string Pill { get => _pill; private set => Set(ref _pill, value); }
    public Brush PillFore { get => _pillFore; private set => Set(ref _pillFore, value); }
    public Brush PillBack { get => _pillBack; private set => Set(ref _pillBack, value); }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public Brush StatusBrush { get => _statusBrush; private set => Set(ref _statusBrush, value); }

    public void SetPill(bool on, string text)
    {
        Pill = text;
        PillFore = on ? Palette.Green : Palette.Red;
        PillBack = on ? Palette.PillOn : Palette.PillOff;
    }
    public void Say(string message, bool ok = true) { Status = message; StatusBrush = ok ? Palette.Green : Palette.Amber; }
    public void MarkPending() => Say("Alterações por aplicar", false);
}

public sealed class MainViewModel : Observable, IDisposable
{
    private static readonly string[] AlgoNames = { "Desligado", "EMA", "One Euro", "Adaptive Low-Pass" };

    private readonly IEngine _engine = new NativeEngine();
    private readonly MouseSettingsService _mouse = new(new Win32MouseSettingsApi(), AppPaths.Backups);
    private readonly ProfileStore _profiles = new(AppPaths.Profiles);
    private readonly ProfileStore _state = new(AppPaths.State);
    private readonly IStartupRegistration _startup = new RegistryStartupRegistration();
    private readonly ICursorOutputLayer _cursorLayer = new NoCursorOutputLayer();
    private readonly DispatcherTimer _timer;
    private readonly SaSample[] _buf = new SaSample[4096];   // reutilizado: sem alocações por tick
    private int _tick;
    private bool _loading = true;
    private bool _engineAvailable = true;
    private bool _running;

    // Estado APLICADO (o que o motor está realmente a usar)
    private FilterAlgorithm _algo = FilterAlgorithm.Ema;
    private int _smoothApplied = 1;
    private bool _filterOn, _dpiOn, _clkOn = true;
    private double _sX = 1, _sY = 1;
    private int _hzApplied = PollingRate.DefaultHz;

    public ChartData Chart { get; } = new();
    public ObservableCollection<string> Profiles { get; } = new();
    public ObservableCollection<ButtonRow> ButtonRows { get; } = new()
    {
        new ButtonRow("ESQ"), new ButtonRow("DIR"), new ButtonRow("MEIO"), new ButtonRow("X1"), new ButtonRow("X2"),
    };

    public PageState SmoothPage { get; } = new();
    public PageState DpiPage { get; } = new();
    public PageState ClickPage { get; } = new();
    public PageState SysPage { get; } = new();

    public ICommand ApplySmoothCommand { get; }
    public ICommand DisableSmoothCommand { get; }
    public ICommand ApplyDpiCommand { get; }
    public ICommand DisableDpiCommand { get; }
    public ICommand ApplyClicksCommand { get; }
    public ICommand DisableClicksCommand { get; }
    public ICommand ResetClicksCommand { get; }
    public ICommand ApplyAllCommand { get; }
    public ICommand ToggleEngineCommand { get; }
    public ICommand RestoreCommand { get; }
    public ICommand RestoreDefaultsCommand { get; }
    public ICommand SaveProfileCommand { get; }
    public ICommand LoadProfileCommand { get; }
    public ICommand DeleteProfileCommand { get; }
    public ICommand ToggleFilterCommand { get; }
    public ICommand ApplyGamesCommand { get; }
    public ICommand RemoveGamesCommand { get; }

    // Pasta do Raw Accel; o marcador indica que a configuração deve ser reenviada ao abrir a app.
    private static string GamesDirFile => System.IO.Path.Combine(AppPaths.Root, "rawaccel-dir.txt");
    private static string GamesOnFile => System.IO.Path.Combine(AppPaths.Root, "rawaccel-on");
    private string _rawAccelDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Environment.ProcessPath) ?? "", "RawAccel");
    private double _gameSnap;
    public double GameSnapDegrees { get => _gameSnap; set { if (Set(ref _gameSnap, double.IsFinite(value) ? Math.Round(Math.Clamp(value, 0, RawAccel.MaxSnapDegrees)) : 0)) Notify(nameof(GameSnapText)); } }
    public string GameSnapText => GameSnapDegrees == 0 ? "Angle snapping: desligado" : $"Angle snapping: {GameSnapDegrees:0}° (X e Y)";
    private string GameSnapFile => GamesDirFile + ".snap";
    private double _gameSmoothMs;
    public double GameSmoothMs { get => _gameSmoothMs; set { if (Set(ref _gameSmoothMs, Math.Round(Math.Clamp(value, 0, RawAccel.MaxSmoothMs), 1))) Notify(nameof(GameSmoothText)); } }
    public string GameSmoothText => GameSmoothMs == 0 ? "Suavização em jogos: desligada" : $"Suavização em jogos: {GameSmoothMs:0.0} ms (acrescenta atraso)";
    public ICommand InstallDriverCommand => new RelayCommand(() => Driver(true));
    public ICommand UninstallDriverCommand => new RelayCommand(() => Driver(false));

    private void Driver(bool install)
    {
        try { new RawAccel(RawAccelDir.Trim().Trim('"')).Driver(install); DpiPage.Say("Siga a janela que abriu e depois reinicie o Windows.", false); }
        catch (Exception ex) { DpiPage.Say(ex.Message, false); App.Log(ex.ToString()); }
    }
    public string RawAccelDir { get => _rawAccelDir; set => Set(ref _rawAccelDir, value); }

    // Definições do Windows tal como estavam antes de a app as alterar (usadas ao fechar).
    private static string BeforeFile => System.IO.Path.Combine(AppPaths.Root, "windows-antes.json");

    /// <summary>Retira tudo o que a app aplicou: motor, Raw Accel e definições do rato. Devolve o erro, se houver.</summary>
    public string? RemoveAllFilters()
    {
        var errors = new List<string>();
        _filterOn = false; _dpiOn = false; _sX = _sY = 1;
        PushFilter(); PushScale();
        StopEngine();

        try
        {
            if (System.IO.File.Exists(GamesOnFile))
            {
                new RawAccel(System.IO.File.ReadAllText(GamesDirFile)).Restore();
                System.IO.File.Delete(GamesOnFile);
            }
        }
        catch (Exception ex) { errors.Add("Raw Accel: " + ex.Message); App.Log(ex.ToString()); }

        try
        {
            if (System.IO.File.Exists(BeforeFile))
            {
                var before = System.Text.Json.JsonSerializer.Deserialize<MouseSettings>(System.IO.File.ReadAllText(BeforeFile));
                if (before != null) _mouse.Apply(before);
                System.IO.File.Delete(BeforeFile);
            }
        }
        catch (Exception ex) { errors.Add("Windows: " + ex.Message); App.Log(ex.ToString()); }

        return errors.Count == 0 ? null : string.Join("\n", errors);
    }

    private void Games(Action<RawAccel> action, string done)
    {
        try
        {
            var dir = RawAccelDir.Trim().Trim('"');
            action(new RawAccel(dir));
            System.IO.File.WriteAllText(GamesDirFile, dir);
            // O driver já escala o movimento: o monitor passa a 1:1 para não multiplicar duas vezes.
            _sX = _sY = 1; _dpiOn = false; PushScale(); RefreshPills();
            DpiPage.Say(done);
        }
        catch (Exception ex) { DpiPage.Say(ex.Message, false); App.Log(ex.ToString()); }
    }

    private void ApplyGames() => Games(r =>
    {
        r.Apply(DpiScale.Factor(DpiX, SensorDpi), DpiScale.Factor(DpiY, SensorDpi), GameSmoothMs, GameSnapDegrees);
        System.IO.File.WriteAllText(GameSnapFile, GameSnapDegrees.ToString(System.Globalization.CultureInfo.InvariantCulture));
        System.IO.File.WriteAllText(GamesOnFile, "1");
    }, "Aplicado em jogos e apps ✓ (Raw Accel)");

    private void RemoveGames() => Games(r =>
    {
        if (!r.Restore()) throw new InvalidOperationException("Não há nada para repor.");
        System.IO.File.Delete(GamesOnFile);
        System.IO.File.Delete(GameSnapFile);
        GameSnapDegrees = 0;
    }, "Configuração anterior do Raw Accel reposta ✓");

    public MainViewModel()
    {
        ApplySmoothCommand = new RelayCommand(() => { ApplySmoothCore(); SmoothPage.Say($"Aplicado ✓ — filtro {AlgoNames[(int)_algo]} ativo, nível {_smoothApplied}"); RefreshPills(); });
        DisableSmoothCommand = new RelayCommand(DisableSmooth);
        ApplyDpiCommand = new RelayCommand(ApplyDpi);
        DisableDpiCommand = new RelayCommand(DisableDpi);
        ApplyClicksCommand = new RelayCommand(() => { _clkOn = true; PushClickMonitor(); ClickPage.Say("Monitor de cliques ativo ✓"); RefreshPills(); });
        DisableClicksCommand = new RelayCommand(() => { _clkOn = false; PushClickMonitor(); ClickPage.Say("Monitor de cliques DESATIVADO (os cliques do sistema não são afetados)", false); RefreshPills(); });
        ResetClicksCommand = new RelayCommand(() => { if (_engineAvailable) Try(() => _engine.ResetStats()); ClickPage.Say("Contadores repostos"); });
        ApplyAllCommand = new RelayCommand(ApplyAll);
        ToggleEngineCommand = new RelayCommand(ToggleEngine);
        RestoreCommand = new RelayCommand(RestoreWindows);
        RestoreDefaultsCommand = new RelayCommand(RestoreDefaults);
        SaveProfileCommand = new RelayCommand(SaveProfile);
        LoadProfileCommand = new RelayCommand(() => { if (!string.IsNullOrEmpty(SelectedProfile)) LoadProfileByName(SelectedProfile); });
        DeleteProfileCommand = new RelayCommand(DeleteProfile);
        ToggleFilterCommand = new RelayCommand(ToggleFilter);

        Test = new TestViewModel(() => _running, () => _running ? _engine.GetStats().AvgProcessingUs : 0);

        ApplyGamesCommand = new RelayCommand(ApplyGames);
        RemoveGamesCommand = new RelayCommand(RemoveGames);
        try { if (System.IO.File.Exists(GamesDirFile)) RawAccelDir = System.IO.File.ReadAllText(GamesDirFile); } catch { }
        try { if (System.IO.File.Exists(GameSnapFile)) GameSnapDegrees = double.Parse(System.IO.File.ReadAllText(GameSnapFile), System.Globalization.CultureInfo.InvariantCulture); } catch { }

        var saved = _state.Load("current") ?? new AppSettings();
        ApplyToUi(saved);
        try { StartWithWindows = _startup.IsEnabled(); } catch { }
        RefreshProfiles();
        RefreshWindowsSettings();
        _loading = false;

        // Arranque: só configura o motor (não altera as definições do Windows sem o utilizador carregar em APLICAR).
        _hzApplied = MouseHz;
        ApplySmoothCore();
        _dpiOn = true; _sX = DpiScale.Factor(DpiX, SensorDpi); _sY = DpiScale.Factor(DpiY, SensorDpi);
        StartEngine();
        PushAll();
        RefreshPills();
        SmoothPage.Say("Pronto."); DpiPage.Say("Pronto."); ClickPage.Say("Pronto."); SysPage.Say("Pronto.");

        if (System.IO.File.Exists(GamesOnFile)) Games(r => r.Reapply(), "Raw Accel reativado ✓");

        _timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        _timer.Tick += (_, _) => OnTick();
        _timer.Start();
    }

    // ---------- Navegação ----------
    private int _page;
    public int Page { get => _page; set { if (Set(ref _page, value)) { Notify(nameof(IsPage0)); Notify(nameof(IsPage1)); Notify(nameof(IsPage2)); Notify(nameof(IsPage3)); Notify(nameof(IsPage4)); } } }
    public bool IsPage0 { get => _page == 0; set { if (value) Page = 0; } }
    public bool IsPage1 { get => _page == 1; set { if (value) Page = 1; } }
    public bool IsPage2 { get => _page == 2; set { if (value) Page = 2; } }
    public bool IsPage3 { get => _page == 3; set { if (value) Page = 3; } }
    public bool IsPage4 { get => _page == 4; set { if (value) Page = 4; } }
    public TestViewModel Test { get; }
    public void GoTo(string name) => Page = name switch { "smooth" => 0, "dpi" => 1, "clicks" => 2, _ => 3 };

    // ---------- Valores em edição (pendentes até APLICAR) ----------
    private int _smooth = 1;
    public int Smooth { get => _smooth; set { value = Math.Clamp(value, 1, 100); if (Set(ref _smooth, value)) { Notify(nameof(DelayText)); Pending(SmoothPage); } } }

    private FilterAlgorithm _algorithm = FilterAlgorithm.Ema;
    public FilterAlgorithm Algorithm
    {
        get => _algorithm;
        set { if (Set(ref _algorithm, value)) { Notify(nameof(IsEma)); Notify(nameof(IsOneEuro)); Notify(nameof(IsAdaptive)); Notify(nameof(DelayText)); Pending(SmoothPage); } }
    }
    public bool IsEma { get => Algorithm == FilterAlgorithm.Ema; set { if (value) Algorithm = FilterAlgorithm.Ema; } }
    public bool IsOneEuro { get => Algorithm == FilterAlgorithm.OneEuro; set { if (value) Algorithm = FilterAlgorithm.OneEuro; } }
    public bool IsAdaptive { get => Algorithm == FilterAlgorithm.AdaptiveLowPass; set { if (value) Algorithm = FilterAlgorithm.AdaptiveLowPass; } }
    public string DelayText
    {
        get
        {
            double ms = DelayMs(Algorithm, Smooth);
            return string.Create(CultureInfo.InvariantCulture,
                $"atraso do filtro ≈ {ms:0.0} ms (≈ {PollingRate.EventsIn(ms, MouseHz):0.#} eventos a {MouseHz} Hz, movimento lento)");
        }
    }

    private static double DelayMs(FilterAlgorithm a, int smooth) => FilterMath.DelayMs(a, smooth);

    private int _mouseHz = PollingRate.DefaultHz;
    /// <summary>Taxa de polling do rato (Hz). Usada nos cálculos do motor e dos filtros; aplica-se com APLICAR.</summary>
    public int MouseHz
    {
        get => _mouseHz;
        set
        {
            value = PollingRate.Clamp(value);
            if (!Set(ref _mouseHz, value)) return;
            Notify(nameof(PollingText)); Notify(nameof(DelayText));
            Pending(DpiPage); Pending(SmoothPage);
        }
    }
    public string PollingText => PollingRate.Describe(MouseHz) + (_measuredHz > 0 ? FormattableString.Invariant($" · medido ≈ {_measuredHz:0} Hz") : "");
    private double _measuredHz;
    public IReadOnlyList<int> HzPresets => PollingRate.Presets;
    public void SetHzPreset(int hz) => MouseHz = hz;

    private int _sensorDpi = 800, _dpiX = 800, _dpiY = 800;
    public int SensorDpi { get => _sensorDpi; set { value = Math.Clamp(value, DpiScale.MinDpi, DpiScale.MaxDpi); if (Set(ref _sensorDpi, value)) { Notify(nameof(ScaleText)); Notify(nameof(SpeedText)); Pending(DpiPage); } } }
    public int DpiX { get => _dpiX; set { value = Math.Clamp(value, DpiScale.MinDpi, DpiScale.MaxDpi); if (Set(ref _dpiX, value)) { if (LinkXY) DpiY = value; Notify(nameof(DpiXPos)); Notify(nameof(ScaleText)); Notify(nameof(SpeedText)); Pending(DpiPage); } } }
    public int DpiY { get => _dpiY; set { value = Math.Clamp(value, DpiScale.MinDpi, DpiScale.MaxDpi); if (Set(ref _dpiY, value)) { if (LinkXY && DpiX != value) DpiX = value; Notify(nameof(DpiYPos)); Notify(nameof(ScaleText)); Notify(nameof(SpeedText)); Pending(DpiPage); } } }
    private bool _linkXY;   // por defeito X e Y são independentes
    public bool LinkXY { get => _linkXY; set { if (Set(ref _linkXY, value) && value) DpiY = DpiX; } }
    public string ScaleText => DpiScale.Describe(DpiX, DpiY, SensorDpi);
    public string SpeedText => $"X: {DpiScale.SpeedLabel(DpiScale.Factor(DpiX, SensorDpi))} · Y: {DpiScale.SpeedLabel(DpiScale.Factor(DpiY, SensorDpi))}";
    // Sliders logarítmicos (0..1000): a mesma precisão para reduzir (movimento lento) e para aumentar o DPI.
    public double DpiXPos { get => DpiScale.ToPos(DpiX); set => DpiX = DpiScale.FromPos(value); }
    public double DpiYPos { get => DpiScale.ToPos(DpiY); set => DpiY = DpiScale.FromPos(value); }
    /// <summary>Atalho por eixo: factor sobre o DPI do sensor (0.5 = metade da velocidade, 2 = dobro).</summary>
    public void SetAxisFactor(string axis, double factor)
    {
        int dpi = DpiScale.DpiForFactor(factor, SensorDpi);
        if (axis == "X") DpiX = dpi; else DpiY = dpi;
    }

    private int _pointerPosition = 6;
    public int PointerPosition { get => _pointerPosition; set { value = Math.Clamp(value, 1, 11); if (Set(ref _pointerPosition, value)) { Notify(nameof(PointerText)); Pending(DpiPage); } } }
    public string PointerText => $"{PointerPosition}/11   (Windows: {MouseSettings.PositionToSpi(PointerPosition)}/20)" + (PointerPosition == 6 ? "   · 1:1" : "");
    private bool _disableAcceleration = true;
    public bool DisableAcceleration { get => _disableAcceleration; set { if (Set(ref _disableAcceleration, value)) Pending(DpiPage); } }
    private string _windowsCurrentText = "";
    public string WindowsCurrentText { get => _windowsCurrentText; private set => Set(ref _windowsCurrentText, value); }

    private bool _startWithWindows;
    public bool StartWithWindows { get => _startWithWindows; set { if (Set(ref _startWithWindows, value)) Pending(SysPage); } }
    private string _profileName = "Default";
    public string ProfileName { get => _profileName; set => Set(ref _profileName, value); }
    private string? _selectedProfile;
    public string? SelectedProfile { get => _selectedProfile; set { if (Set(ref _selectedProfile, value) && value != null) ProfileName = value; } }
    private string _currentProfile = "Default";
    public string ProfileButtonText => $"Perfil:  {_currentProfile}  ▾";

    private void Pending(PageState p) { if (!_loading) p.MarkPending(); }

    // ---------- Estado / monitor ----------
    private string _engineState = "PARADO";
    public string EngineState { get => _engineState; private set => Set(ref _engineState, value); }
    private Brush _stateBrush = Palette.Grey;
    public Brush StateBrush { get => _stateBrush; private set => Set(ref _stateBrush, value); }
    public string EngineButtonText => _running ? "DESATIVAR MOTOR" : "ATIVAR MOTOR";
    public string CursorLayerMessage => _cursorLayer.StatusMessage;
    public string FilterToggleText => _filterOn ? "ON" : "OFF";
    public string FilterBadgeText { get; private set; } = "FILTRO OFF";
    public Brush FilterBadgeBrush { get; private set; } = Palette.Grey;
    public string RateText { get; private set; } = "0";
    public string LatencyText { get; private set; } = "0.00 ms";
    public string MoveEventsText { get; private set; } = "0";
    public string ClickEventsText { get; private set; } = "0";
    public string ClickIntegrityText { get; private set; } = "—";
    public Brush ClickIntegrityBrush { get; private set; } = Palette.Grey;
    public string ClickRateText { get; private set; } = "0.0 /s";
    public string ClickLatencyText { get; private set; } = "—";
    public string LabelEsq { get; private set; } = "↓0  ↑0";
    public string LabelDir { get; private set; } = "↓0  ↑0";
    public string LabelMeio { get; private set; } = "↓0  ↑0";
    public string LabelX1 { get; private set; } = "↓0  ↑0";
    public string LabelX2 { get; private set; } = "↓0  ↑0";
    public string LabelDpiX { get; private set; } = "";
    public string LabelDpiY { get; private set; } = "";

    // ---------- Motor ----------
    private static bool IsNativeLoadError(Exception ex) => ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException;

    private void Try(Action a)
    {
        try { a(); }
        catch (Exception ex) when (IsNativeLoadError(ex)) { MarkEngineMissing(ex); }
    }

    private void MarkEngineMissing(Exception ex)
    {
        _engineAvailable = false; _running = false;
        EngineState = "ERRO"; StateBrush = Palette.Red;
        SysPage.Say("Motor nativo (SmoothAimEngine.dll) não encontrado ou inválido. Veja o README.", false);
        App.Log(ex.ToString());
        Notify(nameof(EngineButtonText));
    }

    private void StartEngine()
    {
        if (!_engineAvailable) return;
        try
        {
            PushAll();
            int rc = _engine.Start();
            if (rc < 0) { _running = false; EngineState = "ERRO"; StateBrush = Palette.Red; SysPage.Say($"Falha ao iniciar o Raw Input (código {rc}).", false); }
            else { _running = true; EngineState = "ATIVO"; StateBrush = Palette.Green; SysPage.Say("Motor ativo: a analisar o rato via Raw Input (só leitura)."); }
        }
        catch (Exception ex) when (IsNativeLoadError(ex)) { MarkEngineMissing(ex); }
        Notify(nameof(EngineButtonText));
    }

    private void StopEngine()
    {
        if (_engineAvailable) Try(() => _engine.Stop());
        _running = false; EngineState = "PARADO"; StateBrush = Palette.Grey;
        Notify(nameof(EngineButtonText));
    }

    private void ToggleEngine()
    {
        if (_running) { StopEngine(); SysPage.Say("Motor PARADO", false); }
        else { _engineAvailable = true; StartEngine(); }
        RefreshPills();
    }

    private void PushFilter() { if (_engineAvailable) Try(() => _engine.Configure(_filterOn ? _algo : FilterAlgorithm.Off, _smoothApplied)); }
    private void PushPolling() { if (_engineAvailable) Try(() => _engine.SetPollingRate(_hzApplied)); }
    private void PushScale() { if (_engineAvailable) Try(() => _engine.SetAxisScale(_sX, _sY)); }
    private void PushClickMonitor() { if (_engineAvailable) Try(() => _engine.SetClickMonitor(_clkOn)); }
    private void PushAll() { PushFilter(); PushPolling(); PushScale(); PushClickMonitor(); }

    // ---------- APLICAR / DESATIVAR ----------
    private void ApplySmoothCore() { _algo = Algorithm; _smoothApplied = Smooth; _filterOn = true; _hzApplied = MouseHz; PushPolling(); PushFilter(); }

    private void DisableSmooth()
    {
        _filterOn = false; PushFilter();
        SmoothPage.Say("Filtro DESATIVADO — movimento original", false);
        RefreshPills();
    }

    private void ToggleFilter()
    {
        if (_filterOn) DisableSmooth();
        else { ApplySmoothCore(); SmoothPage.Say("Filtro ATIVO ✓"); RefreshPills(); }
    }

    private void ApplyDpiScaleCore()
    {
        _sX = DpiScale.Factor(DpiX, SensorDpi); _sY = DpiScale.Factor(DpiY, SensorDpi); _dpiOn = true; _hzApplied = MouseHz; PushPolling(); PushScale();
        RefreshLabels();
    }

    private bool ApplyWindowsMouse()
    {
        try
        {
            var current = _mouse.Current();
            var target = DisableAcceleration
                ? MouseSettings.NoAcceleration(PointerPosition)
                : current with { PointerSpeed = MouseSettings.PositionToSpi(PointerPosition) };
            if (!System.IO.File.Exists(BeforeFile))
                System.IO.File.WriteAllText(BeforeFile, System.Text.Json.JsonSerializer.Serialize(current));
            _mouse.Apply(target);   // backup automático antes de escrever; sem reiniciar o Windows
            RefreshWindowsSettings();
            return true;
        }
        catch (Exception ex) { DpiPage.Say("Erro ao aplicar no Windows: " + ex.Message, false); App.Log(ex.ToString()); return false; }
    }

    private void ApplyDpi()
    {
        ApplyDpiScaleCore();
        if (ApplyWindowsMouse())
            DpiPage.Say($"Aplicado ✓ — DPI X {DpiX} · Y {DpiY} · {MouseHz} Hz; Windows {PointerPosition}/11, aceleração {(DisableAcceleration ? "OFF" : "inalterada")} (backup criado)");
        RefreshPills();
    }

    private void DisableDpi()
    {
        _sX = _sY = 1; _dpiOn = false; PushScale();
        DpiPage.Say("DPI por eixo DESATIVADO — movimento 1:1 (as definições do Windows não foram alteradas)", false);
        RefreshLabels(); RefreshPills();
    }

    private void ApplyAll()
    {
        ApplySmoothCore(); ApplyDpiScaleCore(); _clkOn = true; PushClickMonitor();
        bool ok = ApplyWindowsMouse();
        try { _startup.SetEnabled(StartWithWindows, Environment.ProcessPath ?? ""); } catch (Exception ex) { App.Log(ex.ToString()); }
        try { _state.Save(ToSettings("current")); } catch (Exception ex) { App.Log(ex.ToString()); }
        if (!_running && _engineAvailable) StartEngine();
        if (ok) SysPage.Say("Tudo aplicado ✓ (backup das definições do Windows criado)");
        RefreshPills();
    }

    private void RestoreWindows()
    {
        try
        {
            bool restored = _mouse.RestoreLatest();
            SysPage.Say(restored ? "Definições do Windows restauradas a partir do último backup ✓" : "Não existe nenhum backup para restaurar.", restored);
            RefreshWindowsSettings();
        }
        catch (Exception ex) { SysPage.Say("Erro ao restaurar: " + ex.Message, false); App.Log(ex.ToString()); }
    }

    private void RestoreDefaults()
    {
        try
        {
            _mouse.RestoreWindowsDefaults();   // predefinições do Windows (aceleração ON, 6/11), com backup
            System.IO.File.Delete(BeforeFile);   // escolha explícita do utilizador: não repor outra coisa ao fechar
            _loading = true;
            ApplyToUi(new AppSettings { Algorithm = FilterAlgorithm.Ema, Smooth = 1, PointerSpeedPosition = 6, DisableAcceleration = false });
            _loading = false;
            _filterOn = false; _dpiOn = false; _sX = _sY = 1; _smoothApplied = 1; _algo = FilterAlgorithm.Ema;
            PushAll(); RefreshWindowsSettings(); RefreshLabels(); RefreshPills();
            try { _state.Save(ToSettings("current")); } catch { }
            SysPage.Say("Predefinições repostas (filtro OFF, DPI 1:1, Windows 6/11 com aceleração padrão).");
        }
        catch (Exception ex) { SysPage.Say("Erro: " + ex.Message, false); App.Log(ex.ToString()); }
    }

    // ---------- Perfis ----------
    private AppSettings ToSettings(string? name = null) => new()
    {
        Name = name ?? ProfileName, Algorithm = Algorithm, Smooth = Smooth, PointerSpeedPosition = PointerPosition,
        DisableAcceleration = DisableAcceleration, StartWithWindows = StartWithWindows,
        SensorDpi = SensorDpi, MouseHz = MouseHz, DpiX = DpiX, DpiY = DpiY, LinkXY = LinkXY,
    };

    private void ApplyToUi(AppSettings s)
    {
        s = s.Normalized();
        Algorithm = s.Algorithm == FilterAlgorithm.Off ? FilterAlgorithm.Ema : s.Algorithm;
        Smooth = s.Smooth; PointerPosition = s.PointerSpeedPosition; DisableAcceleration = s.DisableAcceleration;
        StartWithWindows = s.StartWithWindows;
        SensorDpi = s.SensorDpi; MouseHz = s.MouseHz; LinkXY = false; DpiX = s.DpiX; DpiY = s.DpiY; LinkXY = s.LinkXY;
    }

    private void SaveProfile()
    {
        try
        {
            var name = ProfileStore.SanitizeName(ProfileName);
            _profiles.Save(ToSettings(name));
            _currentProfile = name; Notify(nameof(ProfileButtonText));
            RefreshProfiles(); SelectedProfile = name;
            SysPage.Say($"Perfil '{name}' guardado (JSON) ✓");
        }
        catch (Exception ex) { SysPage.Say("Erro ao guardar perfil: " + ex.Message, false); }
    }

    public void LoadProfileByName(string name)
    {
        var s = _profiles.Load(name);
        if (s is null) { SysPage.Say("Perfil inválido ou inexistente.", false); return; }
        ApplyToUi(s);
        ProfileName = s.Name; _currentProfile = s.Name; Notify(nameof(ProfileButtonText));
        ApplyAll();
        SysPage.Say($"Perfil '{s.Name}' carregado e aplicado ✓");
    }

    private void DeleteProfile()
    {
        if (SelectedProfile != null && _profiles.Delete(SelectedProfile)) { SysPage.Say($"Perfil '{SelectedProfile}' apagado."); RefreshProfiles(); }
    }

    private void RefreshProfiles()
    {
        Profiles.Clear();
        foreach (var p in _profiles.List()) Profiles.Add(p);
    }

    private void RefreshWindowsSettings()
    {
        try
        {
            var c = _mouse.Current();
            WindowsCurrentText = $"Windows agora: {c.Position}/11 (SPI {c.PointerSpeed}) · aceleração {(c.AccelerationEnabled ? "ON" : "OFF")} · limiares {c.Threshold1}/{c.Threshold2}";
        }
        catch (Exception ex) { WindowsCurrentText = "Não foi possível ler as definições do Windows."; App.Log(ex.ToString()); }
    }

    // ---------- Atualização do ecrã ----------
    private void RefreshPills()
    {
        SmoothPage.SetPill(_filterOn, _filterOn ? $"ATIVO · {AlgoNames[(int)_algo]}" : "DESATIVADO");
        DpiPage.SetPill(_dpiOn, _dpiOn ? $"ATIVO · X ×{_sX.ToString("0.00", CultureInfo.InvariantCulture)} Y ×{_sY.ToString("0.00", CultureInfo.InvariantCulture)}" : "DESATIVADO · 1:1");
        ClickPage.SetPill(_clkOn, _clkOn ? "MONITOR ATIVO" : "MONITOR DESATIVADO");
        SysPage.SetPill(_running, _running ? "MOTOR ATIVO" : "MOTOR PARADO");
        FilterBadgeText = _filterOn ? $"FILTRO ATIVO · {AlgoNames[(int)_algo]}" : "FILTRO OFF";
        FilterBadgeBrush = _filterOn ? Palette.Green : Palette.Grey;
        Notify(nameof(FilterToggleText)); Notify(nameof(FilterBadgeText)); Notify(nameof(FilterBadgeBrush)); Notify(nameof(EngineButtonText));
        RefreshLabels();
    }

    private void RefreshLabels()
    {
        var inv = CultureInfo.InvariantCulture;
        LabelDpiX = _dpiOn ? $"{DpiX} · ×{_sX.ToString("0.00", inv)}" : "— · ×1.00";
        LabelDpiY = _dpiOn ? $"{DpiY} · ×{_sY.ToString("0.00", inv)}" : "— · ×1.00";
        Notify(nameof(LabelDpiX)); Notify(nameof(LabelDpiY));
    }

    private void OnTick()
    {
        if (!_running) return;
        int n = _engine.Drain(_buf);
        double rx = 0, ry = 0, fx = 0, fy = 0;
        for (int i = 0; i < n; i++) { rx += _buf[i].RawDx; ry += _buf[i].RawDy; fx += _buf[i].FiltDx; fy += _buf[i].FiltDy; }
        Test.Feed(_buf, n, _sX, _sY);   // o teste usa as contagens reais do sensor
        Chart.Push(Math.Sqrt(rx * rx + ry * ry), Math.Sqrt(fx * fx + fy * fy));
        if (++_tick % 15 == 0) RefreshStats();
    }

    private void RefreshStats()
    {
        var s = _engine.GetStats();
        var inv = CultureInfo.InvariantCulture;
        RateText = s.MoveRateHz.ToString("0", inv);
        double procMs = s.AvgProcessingUs / 1000.0;
        LatencyText = (procMs + s.EstimatedFilterDelayMs + PollingRate.AverageWaitMs(_hzApplied)).ToString("0.00", inv) + " ms";
        _measuredHz = s.MoveRateHz; Notify(nameof(PollingText));
        MoveEventsText = s.MoveEvents.ToString("N0", inv);
        ClickEventsText = s.ClickTransitions.ToString("N0", inv);
        ClickRateText = s.ClickRateHz.ToString("0.0", inv) + " /s";
        if (s.ButtonDowns != null && s.ButtonUps != null)
        {
            for (int i = 0; i < 5; i++) { ButtonRows[i].Down = s.ButtonDowns[i].ToString(inv); ButtonRows[i].Up = s.ButtonUps[i].ToString(inv); }
            string L(int i) => $"↓{s.ButtonDowns[i]}  ↑{s.ButtonUps[i]}";
            LabelEsq = L(0); LabelDir = L(1); LabelMeio = L(2); LabelX1 = L(3); LabelX2 = L(4);
        }
        if (_clkOn)
        {
            ClickIntegrityText = s.ClickAnomalies == 0 ? "ÍNTEGRA" : $"{s.ClickAnomalies} ANOMALIA(S)";
            ClickIntegrityBrush = s.ClickAnomalies == 0 ? Palette.Green : Palette.Red;
            ClickLatencyText = $"{s.AvgClickLatencyUs:0} µs · {s.MaxClickLatencyUs:0} µs";
        }
        else { ClickIntegrityText = "MONITOR DESATIVADO"; ClickIntegrityBrush = Palette.Amber; ClickLatencyText = "—"; }
        foreach (var p in new[] { nameof(RateText), nameof(LatencyText), nameof(MoveEventsText), nameof(ClickEventsText), nameof(ClickRateText),
                                  nameof(ClickIntegrityText), nameof(ClickIntegrityBrush), nameof(ClickLatencyText),
                                  nameof(LabelEsq), nameof(LabelDir), nameof(LabelMeio), nameof(LabelX1), nameof(LabelX2) })
            Notify(p);
    }

    public void Dispose()
    {
        _timer.Stop();
        try { _state.Save(ToSettings("current")); } catch { }
        _engine.Dispose();
    }
}
