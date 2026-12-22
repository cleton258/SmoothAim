// Teste de interface no Windows REAL (corre no CI com -p:WithUiTest=true; NÃO faz parte do exe publicado).
// Abre a janela de verdade (XAML, estilos, bindings), percorre as páginas, exerce os comandos e a matemática
// do DPI por eixo e, se o ambiente permitir, injeta movimento/cliques reais (SendInput) para confirmar a cadeia
// Raw Input -> motor nativo -> estatísticas -> interface.
// Erros de interface/lógica = falha (exit 1). Limitações do ambiente (sem Raw Input, sem SPI) = aviso.
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using SmoothAim.Core;

namespace SmoothAim.App;

internal static class UiSelfTest
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint type;
        public MouseInput mi;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, Input[] pInputs, int cbSize);

    private const uint EventMove = 0x0001, EventXDown = 0x0080, EventXUp = 0x0100;

    private static void Send(uint flags, int dx, int dy, uint data)
    {
        var inputs = new Input[1];
        inputs[0].type = 0;   // INPUT_MOUSE
        inputs[0].mi.dx = dx;
        inputs[0].mi.dy = dy;
        inputs[0].mi.dwFlags = flags;
        inputs[0].mi.mouseData = data;
        SendInput(1, inputs, Marshal.SizeOf<Input>());
    }

    // Deixa o WPF processar layout, bindings e timers pendentes (equivalente a um "DoEvents").
    private static void Pump() => Application.Current.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    public static int Run(string? outFile)
    {
        var log = new StringBuilder();
        int errors = 0, warnings = 0;
        void Ok(string m) => log.AppendLine("OK     " + m);
        void Fail(string m) { errors++; log.AppendLine("ERRO   " + m); }
        void Warn(string m) { warnings++; log.AppendLine("AVISO  " + m); }
        void Check(bool cond, string m) { if (cond) Ok(m); else Fail(m); }
        void Step(string name, Action action, bool fatal = true)
        {
            try { action(); }
            catch (Exception ex)
            {
                if (fatal) Fail(name + ": " + ex);
                else Warn(name + ": " + ex.GetType().Name + " " + ex.Message);
            }
        }

        MainWindow? win = null;
        MainViewModel? vm = null;
        Step("abrir a janela (XAML, estilos, bindings)", () =>
        {
            win = new MainWindow();
            win.Show();
            Pump();
            vm = win.DataContext as MainViewModel;
        });
        if (win == null || vm == null)
        {
            Fail("a janela não abriu ou o DataContext não é o MainViewModel");
            return Finish(log, errors, warnings, outFile);
        }
        var w = win;
        var v = vm;
        Check(w.IsVisible && w.ActualWidth > 300 && w.ActualHeight > 300, $"janela visível ({w.ActualWidth:0} x {w.ActualHeight:0})");

        Step("navegar pelas 4 páginas", () =>
        {
            foreach (var p in new[] { "smooth", "dpi", "clicks", "system" }) { v.GoTo(p); Pump(); }
            Check(v.Page == 3, "navegação chegou à página Sistema e perfis");
        });

        Step("página Teste e buffer", () =>
        {
            v.Page = 4; Pump();
            Check(v.IsPage4 && v.Test.BufferState.StartsWith("Ativo agora"), "buffer lido -> " + v.Test.BufferState);
        });

        Step("suavização: APLICAR e DESATIVAR", () =>
        {
            v.GoTo("smooth");
            v.Algorithm = FilterAlgorithm.OneEuro;
            v.Smooth = 70;
            Pump();
            Check(v.DelayText.Length > 0, "texto de atraso do filtro: " + v.DelayText);
            v.ApplySmoothCommand.Execute(null);
            Pump();
            Check(v.SmoothPage.Status.StartsWith("Aplicado"), "APLICAR suavização -> " + v.SmoothPage.Status);
            v.DisableSmoothCommand.Execute(null);
            Pump();
            Check(!v.SmoothPage.Status.StartsWith("Aplicado"), "DESATIVAR suavização -> " + v.SmoothPage.Status);
            v.Algorithm = FilterAlgorithm.AdaptiveLowPass;
            v.Smooth = 1;
            v.Algorithm = FilterAlgorithm.Ema;
            Pump();
        });

        Step("DPI por eixo: reduzir (movimento lento) e aumentar", () =>
        {
            v.GoTo("dpi");
            v.LinkXY = false;
            v.SensorDpi = 800;
            v.DpiX = 400;
            v.DpiY = 1600;
            Pump();
            Check(v.ScaleText == "X ×0.50 · Y ×2.00", "fatores por eixo: " + v.ScaleText);
            Check(v.SpeedText == "X: 50% mais lento · Y: 100% mais rápido", "legenda de velocidade: " + v.SpeedText);
            v.SetAxisFactor("X", 0.25);
            Pump();
            Check(v.DpiX == 200, "atalho ÷4 no eixo X -> DPI " + v.DpiX);
            v.DpiXPos = DpiScale.ToPos(3200);
            Pump();
            Check(v.DpiX == 3200, "slider logarítmico -> DPI " + v.DpiX);
            v.LinkXY = true;
            v.DpiX = 1000;
            Pump();
            Check(v.DpiY == 1000, "ligar X e Y copia o valor para o outro eixo");
            v.LinkXY = false;
            v.DpiX = 800;
            v.DpiY = 800;
            Pump();
        });

        Step("perfis: guardar, listar, carregar, apagar", () =>
        {
            v.GoTo("system");
            v.ProfileName = "uitest-perfil";
            v.SaveProfileCommand.Execute(null);
            Pump();
            Check(v.Profiles.Contains("uitest-perfil"), "perfil guardado aparece na lista");
            v.LoadProfileByName("uitest-perfil");
            Pump();
            Check(v.SysPage.Status.Contains("uitest-perfil"), "perfil carregado -> " + v.SysPage.Status);
            v.DeleteProfileCommand.Execute(null);
            Pump();
        });

        Step("Windows: ler, escrever e restaurar o rato (SystemParametersInfo)", () =>
        {
            var api = new Win32MouseSettingsApi();
            var before = api.Read();
            try
            {
                var target = MouseSettings.NoAcceleration(7);
                api.Write(target);
                var after = api.Read();
                if (after == target) Ok("definições escritas e lidas de volta: " + after);
                else Warn($"o Windows devolveu valores diferentes. Escrito {target}; lido {after}");
            }
            finally { api.Write(before); }
            var restored = api.Read();
            if (restored == before) Ok("definições originais restauradas exatamente");
            else Warn($"restauro difere. Antes {before}; depois {restored}");
        }, false);

        Step("comando APLICAR (DPI) e RESTORE", () =>
        {
            v.ApplyDpiCommand.Execute(null);
            Pump();
            if (v.DpiPage.Status.StartsWith("Aplicado")) Ok("APLICAR (DPI) -> " + v.DpiPage.Status);
            else Warn("APLICAR (DPI) -> " + v.DpiPage.Status);
            v.RestoreCommand.Execute(null);
            Pump();
            Ok("RESTORE -> " + v.SysPage.Status);
        }, false);

        Step("motor Raw Input: movimento e clique REAIS (SendInput)", () =>
        {
            using var probe = new NativeEngine();   // só lê estatísticas: o motor a correr é o do MainViewModel
            var s0 = probe.GetStats();
            if (s0.Running != 1)
            {
                Warn("o motor não está a correr (estado '" + v.EngineState + "'): Raw Input não registou neste ambiente");
                return;
            }
            Ok("motor a correr com Raw Input registado");
            for (int i = 0; i < 100; i++) { Send(EventMove, 5, 0, 0); Thread.Sleep(2); }
            Send(EventXDown, 0, 0, 1);   // botão lateral X1 (inofensivo na interface)
            Thread.Sleep(20);
            Send(EventXUp, 0, 0, 1);
            for (int i = 0; i < 25; i++) { Thread.Sleep(20); Pump(); }
            var s1 = probe.GetStats();
            if (s1.MoveEvents > s0.MoveEvents) Ok($"movimento recebido: +{s1.MoveEvents - s0.MoveEvents} eventos");
            else Warn("o Raw Input não recebeu o movimento injetado (limitação do ambiente de CI?)");
            if (s1.ButtonDowns[3] > s0.ButtonDowns[3] && s1.ButtonUps[3] > s0.ButtonUps[3]) Ok("clique X1 contabilizado (premido e libertado)");
            else Warn("o clique X1 injetado não foi contabilizado");
            if (s1.ButtonDowns[3] > s0.ButtonDowns[3]) Check(v.ButtonRows[3].Down != "0", "a interface mostra o clique X1: " + v.ButtonRows[3].Down);
            Check(s1.DroppedSamples == 0, "nenhuma amostra descartada");
        }, false);

        Step("fechar a janela (guarda o estado e pára o motor)", () => { w.Close(); Pump(); });

        foreach (var e in App.TestErrors) Fail("exceção não tratada na interface: " + e);
        return Finish(log, errors, warnings, outFile);
    }

    private static int Finish(StringBuilder log, int errors, int warnings, string? outFile)
    {
        log.AppendLine($"== {errors} erro(s), {warnings} aviso(s) ==");
        if (outFile != null) File.WriteAllText(outFile, log.ToString());
        return errors == 0 ? 0 : 1;
    }
}
