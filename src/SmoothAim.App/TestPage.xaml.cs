using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SmoothAim.App;

public partial class TestPage : UserControl
{
    private readonly Random _random = new();
    private Point _center;
    private bool _active;

    public TestPage()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => { if (!IsVisible) Stop(); };
    }

    private TestViewModel? Vm => DataContext as TestViewModel;

    private void OnBufferPreset(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: int v } && Vm != null) Vm.BufferInput = v.ToString();
    }

    private void OnStartAim(object sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        _active = true;
        Vm.StartAim();
        NextTarget();
    }

    private void OnArenaClick(object sender, MouseButtonEventArgs e)
    {
        if (!_active || Vm is null) return;
        double distance = (e.GetPosition(Arena) - _center).Length;
        bool hit = distance <= Target.Width / 2;
        Target.Fill = (System.Windows.Media.Brush)FindResource(hit ? "Danger" : "Warn");   // laranja = falhou o anterior
        if (Vm.Shot(distance, hit)) Stop(); else NextTarget();
    }

    private void NextTarget()
    {
        double m = Target.Width;
        _center = new Point(m + _random.NextDouble() * Math.Max(1, Arena.ActualWidth - 2 * m),
                            m + _random.NextDouble() * Math.Max(1, Arena.ActualHeight - 2 * m));
        Place(Target);
        Place(Dot);
    }

    private void Place(FrameworkElement el)
    {
        Canvas.SetLeft(el, _center.X - el.Width / 2);
        Canvas.SetTop(el, _center.Y - el.Height / 2);
        el.Visibility = Visibility.Visible;
    }

    private void Stop()
    {
        _active = false;
        Target.Visibility = Dot.Visibility = Visibility.Collapsed;
    }
}
