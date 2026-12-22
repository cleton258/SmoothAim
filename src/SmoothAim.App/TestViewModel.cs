using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Input;
using System.Windows.Threading;
using SmoothAim.Core;

namespace SmoothAim.App;

/// <summary>Página "Teste e buffer".</summary>
public sealed class TestViewModel : Observable
{
    public const int Targets = 15;
    private const int MoveSeconds = 8;

    private readonly MouseBuffer _bufferStore = new(AppPaths.Backups);
    private readonly TestHistory _history = new(Path.Combine(AppPaths.Root, "tests.json"));
    private readonly Func<bool> _engineRunning;
    private readonly Func<double> _processingUs;
    private readonly List<(long, double, double)> _samples = new();
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private readonly Stopwatch _moveWatch = new(), _shotWatch = new();
    private readonly List<double> _errors = new(), _times = new();
    private int _hits;

    public TestViewModel(Func<bool> engineRunning, Func<double> processingUs)
    {
        _engineRunning = engineRunning;
        _processingUs = processingUs;
        ApplyBufferCommand = new RelayCommand(ApplyBuffer);
        RestoreBufferCommand = new RelayCommand(() => ChangeBuffer(() => _bufferStore.RestoreOriginal()));
        StartMoveCommand = new RelayCommand(StartMove);
        _clock.Tick += (_, _) => Tick();
        RefreshBuffer();
        RefreshHistory();
    }

    public ICommand ApplyBufferCommand { get; }
    public ICommand RestoreBufferCommand { get; }
    public ICommand StartMoveCommand { get; }
    public IReadOnlyList<int> BufferPresets => MouseBuffer.Presets;
    public ObservableCollection<string> History { get; } = new();

    private string _bufferInput = "100", _bufferState = "", _bufferMessage = "";
    public string BufferInput { get => _bufferInput; set => Set(ref _bufferInput, value); }
    public string BufferState { get => _bufferState; private set => Set(ref _bufferState, value); }
    public string BufferMessage { get => _bufferMessage; private set => Set(ref _bufferMessage, value); }

    private string _moveText = "Carregue em Iniciar e mova o rato em círculos, sem parar, durante 8 segundos.";
    public string MoveText { get => _moveText; private set => Set(ref _moveText, value); }
    private string _aimText = "Clique em Começar no quadro e acerte nos 15 alvos, o mais ao centro possível.";
    public string AimText { get => _aimText; private set => Set(ref _aimText, value); }

    // ---------- Buffer ----------
    private void ApplyBuffer()
    {
        if (!int.TryParse(BufferInput, out int v) || v < MouseBuffer.Min || v > MouseBuffer.Max)
        { BufferMessage = $"Escreva um número entre {MouseBuffer.Min} e {MouseBuffer.Max}."; return; }
        ChangeBuffer(() => _bufferStore.Write(v));
    }

    private void ChangeBuffer(Func<bool> change)
    {
        try
        {
            if (!change()) BufferMessage = "Cancelado: sem permissão de administrador nada foi alterado.";
            else BufferMessage = _bufferStore.Pending
                ? "Gravado. Reinicie o Windows (Reiniciar, não Encerrar) e depois repita os testes."
                : "O valor pedido já é o que está ativo.";
        }
        catch (Exception ex) { BufferMessage = "Erro: " + ex.Message; App.Log(ex.ToString()); }
        RefreshBuffer();
    }

    private void RefreshBuffer()
    {
        try
        {
            var saved = _bufferStore.Read();
            BufferInput = (saved ?? MouseBuffer.WindowsDefault).ToString();
            BufferState = $"Ativo agora: {_bufferStore.ActiveValue()}" +
                (_bufferStore.Pending ? $"  |  após reiniciar: {saved ?? MouseBuffer.WindowsDefault}" : saved is null ? " (predefinição do Windows)" : "");
        }
        catch (Exception ex) { BufferState = "Não foi possível ler o valor."; App.Log(ex.ToString()); }
    }

    // ---------- Teste de movimento (sensor e input lag) ----------
    private void StartMove()
    {
        if (!_engineRunning()) { MoveText = "O motor está parado. Ative-o na página Sistema e perfis."; return; }
        _samples.Clear();
        _moveWatch.Restart();
        _clock.Start();
        Tick();
    }

    public void Feed(SaSample[] buffer, int count, double scaleX, double scaleY)
    {
        if (!_moveWatch.IsRunning) return;
        for (int i = 0; i < count; i++)
            if (buffer[i].RawDx != 0 || buffer[i].RawDy != 0)   // ignora a cauda do filtro
                _samples.Add((buffer[i].TimestampUs, buffer[i].RawDx / scaleX, buffer[i].RawDy / scaleY));
    }

    private void Tick()
    {
        double left = MoveSeconds - _moveWatch.Elapsed.TotalSeconds;
        if (left > 0) { MoveText = $"A medir... continue a mover ({Math.Ceiling(left)} s)"; return; }
        _clock.Stop(); _moveWatch.Stop();
        var r = MovementAnalysis.Analyze(_samples);
        if (r is null) { MoveText = "Movimento insuficiente. Repita e mova o rato sem parar."; return; }
        var inv = CultureInfo.InvariantCulture;
        MoveText = string.Create(inv,
            $"Taxa real: {r.Hz:0} Hz ({r.Reports} relatórios)\n" +
            $"Intervalo: {r.IntervalMs:0.00} ms típico, {r.P99Ms:0.00} ms no pior 1%\n" +
            $"Jitter: {r.JitterMs:0.00} ms  |  atrasados: {r.LatePercent:0.0}%\n" +
            $"Picos suspeitos do sensor: {r.Spikes}\n" +
            $"Processamento no programa: {_processingUs():0} µs");
        Record(string.Create(inv, $"Movimento: {r.Hz:0} Hz, pior 1% {r.P99Ms:0.00} ms, jitter {r.JitterMs:0.00} ms, picos {r.Spikes}"));
    }

    // ---------- Teste de precisão ----------
    public void StartAim()
    {
        _errors.Clear(); _times.Clear(); _hits = 0;
        _shotWatch.Restart();
        AimText = $"Alvo 1 de {Targets}";
    }

    /// <summary>Regista um clique. Devolve true quando o teste termina.</summary>
    public bool Shot(double distance, bool hit)
    {
        _errors.Add(distance); _times.Add(_shotWatch.Elapsed.TotalMilliseconds);
        if (hit) _hits++;
        _shotWatch.Restart();
        if (_errors.Count < Targets) { AimText = $"Alvo {_errors.Count + 1} de {Targets}"; return false; }
        var text = string.Create(CultureInfo.InvariantCulture,
            $"Precisão: {100.0 * _hits / Targets:0}% ({_hits}/{Targets}), desvio ao centro {_errors.Average():0.0} px, {_times.Average():0} ms por alvo");
        AimText = text;
        Record(text);
        return true;
    }

    // ---------- Histórico ----------
    private void Record(string text)
    {
        try { _history.Add(new TestEntry(DateTime.Now, _bufferStore.ActiveValue(), text)); RefreshHistory(); }
        catch (Exception ex) { App.Log(ex.ToString()); }
    }

    private void RefreshHistory()
    {
        History.Clear();
        foreach (var e in _history.Load()) History.Add($"{e.When:dd/MM HH:mm}  |  buffer {e.Buffer}  |  {e.Text}");
    }
}
