using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BasicMedia.Desktop.Views;

/// <summary>
/// A zoom control for picture pages: smaller, a slider over the zoom steps, larger. <see cref="Level"/> is the step
/// (0 … <see cref="Max"/>), bound two-way to the page. Pages also zoom with Ctrl + wheel and Ctrl + plus / minus / 0
/// (see <see cref="Wheel"/> and <see cref="KeyStep"/>).
/// </summary>
public partial class ZoomBar : UserControl
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(nameof(Level), typeof(int), typeof(ZoomBar),
        new FrameworkPropertyMetadata(0, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((ZoomBar)d).Sync()));

    public static readonly DependencyProperty MaxProperty = DependencyProperty.Register(nameof(Max), typeof(int), typeof(ZoomBar),
        new PropertyMetadata(9, (d, _) => ((ZoomBar)d).Sync()));

    public int Level { get => (int)GetValue(LevelProperty); set => SetValue(LevelProperty, value); }
    public int Max { get => (int)GetValue(MaxProperty); set => SetValue(MaxProperty, value); }

    private bool _syncing;

    public ZoomBar()
    {
        InitializeComponent();
        S.ValueChanged += (_, e) =>
        {
            if (_syncing) return;
            var v = (int)Math.Round(e.NewValue);
            if (v != Level) Level = v;
        };
        Sync();
    }

    private void Sync()
    {
        _syncing = true;
        S.Maximum = Max;
        S.Value = Math.Clamp(Level, 0, Max);
        OutBtn.IsEnabled = Level > 0;
        InBtn.IsEnabled = Level < Max;
        _syncing = false;
    }

    private void Out_Click(object sender, RoutedEventArgs e) => Level = Math.Max(0, Level - 1);
    private void In_Click(object sender, RoutedEventArgs e) => Level = Math.Min(Max, Level + 1);

    /// <summary>Ctrl + wheel: one step per notch. Returns the new level, or null when the wheel is not for zooming.</summary>
    public static int? Wheel(MouseWheelEventArgs e, int level, int max)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control || e.Delta == 0) return null;
        e.Handled = true;
        return Math.Clamp(level + Math.Sign(e.Delta), 0, max);
    }

    /// <summary>Ctrl + plus / minus, and Ctrl + 0 for <paramref name="reset"/>. Returns the new level, or null for other keys.</summary>
    public static int? KeyStep(KeyEventArgs e, int level, int max, int reset)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return null;
        int? next = e.Key switch
        {
            Key.OemPlus or Key.Add => Math.Min(max, level + 1),
            Key.OemMinus or Key.Subtract => Math.Max(0, level - 1),
            Key.D0 or Key.NumPad0 => reset,
            _ => null,
        };
        if (next is not null) e.Handled = true;
        return next;
    }
}
