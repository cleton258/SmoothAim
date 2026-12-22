using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SmoothAim.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _vm;

    public MainWindow()
    {
        InitializeComponent();
        _vm = new MainViewModel();
        DataContext = _vm;

        // Nunca maior que o ecrã: senão a barra de título fica fora da vista (ecrãs pequenos ou escala 125/150%).
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width);
        Height = Math.Min(Height, area.Height);
        StateChanged += (_, _) => OnWindowStateChanged();
    }

    private void OnWindowStateChanged()
    {
        bool max = WindowState == WindowState.Maximized;
        var b = SystemParameters.WindowResizeBorderThickness;
        // Com WindowChrome, a janela maximizada sai uns pixéis para fora do ecrã: compensar.
        RootPanel.Margin = max ? new Thickness(b.Left + 4, b.Top + 4, b.Right + 4, b.Bottom + 4) : new Thickness(0);
        MaxButton.Content = max ? "\uE923" : "\uE922";
    }

    private void OnHide(object sender, RoutedEventArgs e) => Hide();   // sai da barra de tarefas; o processo continua
    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    public void ShowFromHidden()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private void OnLabelClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string tag) _vm.GoTo(tag);
    }

    private void OnHzPreset(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is int hz) _vm.SetHzPreset(hz);
    }

    private void OnScalePreset(object sender, RoutedEventArgs e)
    {
        // Tag = "X:0.5" ou "Y:2"
        if (sender is not FrameworkElement { Tag: string tag }) return;
        var parts = tag.Split(':');
        if (parts.Length == 2 && double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f))
            _vm.SetAxisFactor(parts[0], f);
    }

    private void OnTopProfileChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ListBox lb || lb.SelectedItem is not string name) return;
        ProfPopupToggle.IsChecked = false;
        lb.SelectedItem = null;
        _vm.LoadProfileByName(name);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Ao desligar o Windows mantém-se tudo; ao fechar pelo utilizador retiram-se os filtros.
        if (!App.SessionIsEnding && _vm.RemoveAllFilters() is string error)
            MessageBox.Show("Não foi possível retirar todos os filtros:\n" + error, "GODΛL AIM", MessageBoxButton.OK, MessageBoxImage.Warning);
        _vm.Dispose();   // pára o motor e guarda o estado
        base.OnClosing(e);
    }
}
