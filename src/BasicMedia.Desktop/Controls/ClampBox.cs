using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BasicMedia.Desktop.Controls;

/// <summary>
/// Shows its child up to <see cref="Limit"/> pixels high, faded out at the cut, until <see cref="IsExpanded"/>.
/// <see cref="Overflows"/> tells whether anything is cut, for a "Show more" toggle laid over the faded bottom; when
/// expanded, <see cref="Reserve"/> pixels stay free under the child for that toggle (and when cut, the bottom Reserve pixels
/// are empty: the child fades out above them). With <see cref="MatchBottom"/> the
/// limit follows another element: the box ends level with that element's bottom, less <see cref="BottomInset"/> (the
/// padding and border under the box). <see cref="Active"/> false shows everything, with no cut.
/// </summary>
public sealed class ClampBox : Decorator
{
    public static readonly DependencyProperty LimitProperty = DependencyProperty.Register(nameof(Limit), typeof(double), typeof(ClampBox),
        new FrameworkPropertyMetadata(double.PositiveInfinity, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(nameof(IsExpanded), typeof(bool), typeof(ClampBox),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

    public static readonly DependencyProperty ActiveProperty = DependencyProperty.Register(nameof(Active), typeof(bool), typeof(ClampBox),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ReserveProperty = DependencyProperty.Register(nameof(Reserve), typeof(double), typeof(ClampBox),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty FadeProperty = DependencyProperty.Register(nameof(Fade), typeof(double), typeof(ClampBox),
        new FrameworkPropertyMetadata(40.0, FrameworkPropertyMetadataOptions.AffectsArrange));

    public static readonly DependencyProperty MatchBottomProperty = DependencyProperty.Register(nameof(MatchBottom), typeof(FrameworkElement), typeof(ClampBox),
        new PropertyMetadata(null, (d, _) => ((ClampBox)d).Follow()));

    public static readonly DependencyProperty BottomInsetProperty = DependencyProperty.Register(nameof(BottomInset), typeof(double), typeof(ClampBox),
        new PropertyMetadata(0.0, (d, _) => ((ClampBox)d).Follow()));

    private static readonly DependencyPropertyKey OverflowsKey = DependencyProperty.RegisterReadOnly(nameof(Overflows), typeof(bool), typeof(ClampBox),
        new PropertyMetadata(false));
    public static readonly DependencyProperty OverflowsProperty = OverflowsKey.DependencyProperty;

    /// <summary>The smallest cut: a cover shorter than the About's heading still leaves a few lines.</summary>
    private const double MinLimit = 96;

    public ClampBox()
    {
        ClipToBounds = true;
        // LayoutUpdated comes after every layout pass; the check is a point translation, and Limit only changes when the other element moved
        LayoutUpdated += (_, _) => Follow();
    }

    public double Limit { get => (double)GetValue(LimitProperty); set => SetValue(LimitProperty, value); }
    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool Active { get => (bool)GetValue(ActiveProperty); set => SetValue(ActiveProperty, value); }
    public double Reserve { get => (double)GetValue(ReserveProperty); set => SetValue(ReserveProperty, value); }
    public double Fade { get => (double)GetValue(FadeProperty); set => SetValue(FadeProperty, value); }
    public FrameworkElement? MatchBottom { get => (FrameworkElement?)GetValue(MatchBottomProperty); set => SetValue(MatchBottomProperty, value); }
    public double BottomInset { get => (double)GetValue(BottomInsetProperty); set => SetValue(BottomInsetProperty, value); }
    /// <summary>Is part of the child cut off (or would be, when expanded)?</summary>
    public bool Overflows => (bool)GetValue(OverflowsProperty);

    private void Follow()
    {
        if (MatchBottom is not { IsLoaded: true } m || !IsLoaded || !m.IsVisible || !IsVisible) return;
        Point p;
        try { p = m.TranslatePoint(new Point(0, m.ActualHeight), this); }
        catch (InvalidOperationException) { return; } // not in one tree (yet)
        var limit = Math.Max(MinLimit, Math.Round(p.Y - BottomInset));
        if (Math.Abs(limit - Limit) > 0.5) Limit = limit;
    }

    protected override Size MeasureOverride(Size available)
    {
        if (Child is null) return default;
        Child.Measure(new Size(available.Width, double.PositiveInfinity));
        var full = Child.DesiredSize.Height;
        var over = Active && full > Limit + 1;
        if (Overflows != over) SetValue(OverflowsKey, over);
        var height = !over ? full : IsExpanded ? full + Reserve : Limit;
        return new Size(Child.DesiredSize.Width, height);
    }

    protected override Size ArrangeOverride(Size final)
    {
        Child?.Arrange(new Rect(0, 0, final.Width, Math.Max(final.Height, Child.DesiredSize.Height)));
        var h = final.Height;
        var cut = Overflows && !IsExpanded && h > Fade + Reserve + 8;
        if (!cut) OpacityMask = null;
        else
        {
            // the child fades out above the bottom Reserve pixels, which stay empty for the Show more toggle. In absolute
            // pixels: a relative brush would spread over the whole child, most of which is cut off.
            OpacityMask = new LinearGradientBrush(Colors.Black, Colors.Transparent, new Point(0, Math.Max(0, h - Reserve - Fade)), new Point(0, h - Reserve))
            {
                MappingMode = BrushMappingMode.Absolute,
            };
        }
        return final;
    }
}
