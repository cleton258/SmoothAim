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
        _vm.Dispose();   // pára o motor e guarda o estado
        base.OnClosing(e);
    }
}
