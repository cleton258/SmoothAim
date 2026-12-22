using System.IO;
using System.Windows;
using SmoothAim.Core;

namespace SmoothAim.App;

public partial class App : Application
{
    private Mutex? _single;
    private EventWaitHandle? _showSignal;
    internal static bool SessionIsEnding { get; private set; }
    private static bool _testMode = false;
    internal static readonly List<string> TestErrors = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Directory.CreateDirectory(AppPaths.Root);
        DispatcherUnhandledException += (_, a) =>
        {
            Log(a.Exception.ToString());
            if (_testMode) { TestErrors.Add(a.Exception.ToString()); a.Handled = true; return; }   // nos testes não há caixas de diálogo
            MessageBox.Show(a.Exception.Message, "GODΛL AIM", MessageBoxButton.OK, MessageBoxImage.Error);
            a.Handled = true;
        };

        // Teste de carregamento (usado no CI): confirma que o motor nativo embebido carrega no exe self-contained.
        int idx = Array.IndexOf(e.Args, "--selftest");
        if (idx >= 0) { Shutdown(SelfTest(idx + 1 < e.Args.Length ? e.Args[idx + 1] : null)); return; }

#if UITEST
        int ui = Array.IndexOf(e.Args, "--uitest");
        if (ui >= 0)
        {
            _testMode = true;
            ShutdownMode = ShutdownMode.OnExplicitShutdown;
            Shutdown(UiSelfTest.Run(ui + 1 < e.Args.Length ? e.Args[ui + 1] : null));
            return;
        }
#endif

        _single = new Mutex(true, "SmoothAim.SingleInstance", out bool created);
        if (!created)
        {
            // Já está a correr (talvez oculto): pede à primeira instância para mostrar a janela.
            if (EventWaitHandle.TryOpenExisting("SmoothAim.Show", out var signal)) { signal.Set(); signal.Dispose(); }
            Shutdown();
            return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, "SmoothAim.Show");

        _ = CheckUpdateAsync();
        var window = new MainWindow();
        ThreadPool.RegisterWaitForSingleObject(_showSignal, (_, _) => Dispatcher.BeginInvoke(window.ShowFromHidden), null, Timeout.Infinite, false);
        SessionEnding += (_, _) => SessionIsEnding = true;
        if (e.Args.Contains("--hidden")) return;   // arranca sem janela nem ícone na barra de tarefas
        window.Show();
        if (e.Args.Contains("--minimized")) window.WindowState = WindowState.Minimized;
    }

    protected override void OnExit(ExitEventArgs e) { _single?.Dispose(); base.OnExit(e); }

    private async Task CheckUpdateAsync()
    {
        var asm = System.Reflection.Assembly.GetExecutingAssembly();
        var repo = asm.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "UpdateRepo")?.Value;
        var exe = Environment.ProcessPath;
        if (string.IsNullOrEmpty(repo) || exe is null) return;
        try { File.Delete(exe + ".old"); } catch { }
        if (await Updater.TryUpdateAsync(repo, asm.GetName().Version!, exe))
            MessageBox.Show("Nova versão instalada. Feche e volte a abrir o GODΛL AIM.", "GODΛL AIM");
    }

    private static int SelfTest(string? outFile)
    {
        string msg; int code;
        try
        {
            // Exercita TODAS as entradas nativas (apanha DLL em falta, EntryPoint errado, estrutura mal alinhada).
            using var engine = new NativeEngine();
            engine.Configure(FilterAlgorithm.Ema, 50);
            engine.SetAxisScale(0.5, 2.0);
            engine.SetPollingRate(1000);
            engine.SetClickMonitor(true);
            int rc = engine.Start();          // <0: Raw Input indisponível neste ambiente (informativo)
            var s = engine.GetStats();
            var samples = new SaSample[16];
            int drained = engine.Drain(samples);
            engine.ResetStats();
            engine.Stop();
            msg = $"OK engine loaded; start rc={rc}; running={s.Running}; drained={drained}"; code = 0;
        }
        catch (Exception ex) { msg = "FAIL " + ex; code = 1; }
        if (outFile != null) File.WriteAllText(outFile, msg);
        return code;
    }

    internal static void Log(string text)
    {
        try { File.AppendAllText(AppPaths.Log, $"{DateTime.Now:s} {text}{Environment.NewLine}"); } catch { }
    }
}
