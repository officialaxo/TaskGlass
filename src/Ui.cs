using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TaskGlass;

static class Ui
{
    static readonly FontFamily Icons = new("Segoe MDL2 Assets");

    public static TextBlock Text(string s = "", double size = 12.5, bool bold = false, string ink = "Ink")
    {
        var t = new TextBlock { Text = s, FontSize = size, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (bold) t.FontWeight = FontWeights.SemiBold;
        t.SetResourceReference(TextBlock.ForegroundProperty, ink);
        t.SetResourceReference(UIElement.EffectProperty, "Shade");
        return t;
    }

    public static TextBlock Glyph(string s, double size)
    {
        var t = Text(s, size);
        t.FontFamily = Icons; t.HorizontalAlignment = HorizontalAlignment.Center;
        return t;
    }

    public static Border Button(UIElement content, Action click, Action? right = null, string? tip = null)
    {
        var b = new Border { Child = content, CornerRadius = new CornerRadius(11), Background = Brushes.Transparent, ToolTip = tip };
        b.MouseEnter += (_, _) => b.SetResourceReference(Border.BackgroundProperty, "Hover");
        b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
        b.MouseLeftButtonUp += (_, e) => { e.Handled = true; click(); };
        if (right != null) b.MouseRightButtonUp += (_, e) => { e.Handled = true; right(); };
        return b;
    }

    /// <summary>Black or white, whichever reads better on this colour.</summary>
    public static Brush On(Color c) => c.R * 77 + c.G * 150 + c.B * 29 > 150 * 256 ? Brushes.Black : Brushes.White;

    public static Border Switch(bool on, Action<bool> changed)
    {
        var knob = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Brushes.White, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left };
        var b = new Border { Child = knob, Width = 44, Height = 24, CornerRadius = new CornerRadius(12), VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
        void Show()
        {
            if (on) b.Background = new SolidColorBrush(Settings.WindowsAccent()); else b.SetResourceReference(Border.BackgroundProperty, "InkFaint");
            knob.Margin = new Thickness(on ? 23 : 3, 0, 0, 0);
        }
        b.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true; on = !on; Show(); changed(on);
            if (Settings.Current.Animations) knob.BeginAnimation(FrameworkElement.MarginProperty, new System.Windows.Media.Animation.ThicknessAnimation(new Thickness(on ? 3 : 23, 0, 0, 0), knob.Margin, TimeSpan.FromMilliseconds(120)) { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop });
        };
        Show();
        return b;
    }

    public static Border Picture(double size, double radius)
    {
        var b = new Border { Width = size, Height = size, CornerRadius = new CornerRadius(radius), VerticalAlignment = VerticalAlignment.Center };
        b.SetResourceReference(Border.BackgroundProperty, "InkFaint");
        RenderOptions.SetBitmapScalingMode(b, BitmapScalingMode.HighQuality);
        b.Child = Glyph("\uE8D6", size * 0.42);
        return b;
    }
    public static void SetPicture(Border b, ImageSource? src)
    {
        if (src != null) { var i = new ImageBrush(src) { Stretch = Stretch.UniformToFill }; RenderOptions.SetBitmapScalingMode(i, BitmapScalingMode.HighQuality); b.Background = i; }
        else b.SetResourceReference(Border.BackgroundProperty, "InkFaint");
        b.Child!.Visibility = src == null ? Visibility.Visible : Visibility.Hidden;
    }

    public static UIElement WindowsLogo(double size)
    {
        double g = size * 0.07, s = (size - g) / 2;
        var geo = new GeometryGroup();
        foreach (var (x, y) in new[] { (0d, 0d), (s + g, 0d), (0d, s + g), (s + g, s + g) }) geo.Children.Add(new RectangleGeometry(new Rect(x, y, s, s), 1.5, 1.5));
        var p = new Path { Data = geo, Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        p.SetResourceReference(Shape.FillProperty, "Ink");
        return p;
    }

    public static StackPanel Row(params UIElement[] items)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }
    public static StackPanel Column(params UIElement[] items)
    {
        var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        foreach (var i in items) p.Children.Add(i);
        return p;
    }
    public static T Margin<T>(this T e, double l, double t = 0, double r = 0, double b = 0) where T : FrameworkElement
    { e.Margin = new Thickness(l, t, r, b); return e; }
}

/// <summary>A thin glass progress track. Draggable when a seek handler is given.</summary>
sealed class Track : Grid
{
    readonly Border fill = new() { HorizontalAlignment = HorizontalAlignment.Left, Height = 4, CornerRadius = new CornerRadius(2) };
    double value;
    public bool Dragging { get; private set; }
    public event Action<double>? Seek, Preview;
    public Func<bool> Enabled = () => true;

    public Track(double thickness = 4)
    {
        Background = Brushes.Transparent;
        var back = new Border { Height = thickness, CornerRadius = new CornerRadius(thickness / 2) };
        fill.Height = thickness; fill.CornerRadius = back.CornerRadius;
        back.SetResourceReference(Border.BackgroundProperty, "InkFaint");
        fill.SetResourceReference(Border.BackgroundProperty, "Ink");
        Children.Add(back); Children.Add(fill);
        SizeChanged += (_, _) => Value = value;
    }
    public double Value { get => value; set { this.value = Math.Clamp(double.IsFinite(value) ? value : 0, 0, 1); fill.Width = ActualWidth * this.value; } }

    double At(MouseEventArgs e) => Math.Clamp(e.GetPosition(this).X / Math.Max(ActualWidth, 1), 0, 1);
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        if (Seek == null || !Enabled()) return;
        Dragging = true; CaptureMouse(); Value = At(e); Preview?.Invoke(Value); e.Handled = true;
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (Dragging) { Value = At(e); Preview?.Invoke(Value); } }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        if (!Dragging) return;
        Dragging = false; ReleaseMouseCapture(); Seek?.Invoke(Value); e.Handled = true;
    }
}
