using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace SaveDrop;

// One timing curve for the state changes in the component library.
public static class Motion
{
    static DependencyProperty Paint(string name, DependencyProperty target) =>
        DependencyProperty.RegisterAttached(name, typeof(Brush), typeof(Motion),
            new PropertyMetadata(null, (obj, e) => Transition((FrameworkElement)obj, target, (Brush?)e.NewValue)));

    public static readonly DependencyProperty FillProperty = Paint("Fill", Border.BackgroundProperty);
    public static readonly DependencyProperty EdgeProperty = Paint("Edge", Border.BorderBrushProperty);
    public static readonly DependencyProperty InkProperty = Paint("Ink", TextElement.ForegroundProperty);
    public static readonly DependencyProperty FadeProperty = DependencyProperty.RegisterAttached(
        "Fade", typeof(double), typeof(Motion), new PropertyMetadata(1d, FadeChanged));

    public static Brush GetFill(DependencyObject d) => (Brush)d.GetValue(FillProperty);
    public static void SetFill(DependencyObject d, Brush b) => d.SetValue(FillProperty, b);
    public static Brush GetEdge(DependencyObject d) => (Brush)d.GetValue(EdgeProperty);
    public static void SetEdge(DependencyObject d, Brush b) => d.SetValue(EdgeProperty, b);
    public static Brush GetInk(DependencyObject d) => (Brush)d.GetValue(InkProperty);
    public static void SetInk(DependencyObject d, Brush b) => d.SetValue(InkProperty, b);
    public static double GetFade(DependencyObject d) => (double)d.GetValue(FadeProperty);
    public static void SetFade(DependencyObject d, double v) => d.SetValue(FadeProperty, v);

    private static TimeSpan Duration => TimeSpan.FromMilliseconds(
        Mouse.LeftButton == MouseButtonState.Pressed || Keyboard.IsKeyDown(Key.Space) ? 75 : 150);

    private static bool Animate(FrameworkElement element) =>
        element.IsLoaded && element.IsVisible && SystemParameters.ClientAreaAnimation;

    private static void FadeChanged(DependencyObject obj, DependencyPropertyChangedEventArgs e)
    {
        var element = (FrameworkElement)obj;
        double from = element.Opacity;
        double to = (double)e.NewValue;
        element.Opacity = to;
        if (!Animate(element))
        {
            element.BeginAnimation(UIElement.OpacityProperty, null);
            return;
        }
        var animation = new DoubleAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
        animation.KeyFrames.Add(new DiscreteDoubleKeyFrame(from, TimeSpan.Zero));
        animation.KeyFrames.Add(new SplineDoubleKeyFrame(to, Duration, new KeySpline(0, 0, .58, 1)));
        element.BeginAnimation(UIElement.OpacityProperty, animation);
    }

    private static void Transition(FrameworkElement element, DependencyProperty target, Brush? next)
    {
        if (next == null) { element.ClearValue(target); return; }
        if (!Animate(element) || element.GetValue(target) is not Brush old)
        {
            element.SetValue(target, next);
            return;
        }

        // Sample the current colours when the pointer reverses direction mid-transition.
        Color Stop(Brush b, int i) => b is LinearGradientBrush gradient
            ? gradient.GradientStops[i].Color : ((SolidColorBrush)b).Color;
        var result = new LinearGradientBrush(Stop(next, 0), Stop(next, 1), 90);
        for (int i = 0; i < 2; i++)
        {
            var animation = new ColorAnimationUsingKeyFrames { FillBehavior = FillBehavior.Stop };
            animation.KeyFrames.Add(new DiscreteColorKeyFrame(Stop(old, i), TimeSpan.Zero));
            animation.KeyFrames.Add(new SplineColorKeyFrame(Stop(next, i), Duration, new KeySpline(0, 0, .58, 1)));
            result.GradientStops[i].BeginAnimation(GradientStop.ColorProperty, animation);
        }
        element.SetValue(target, result);
    }
}
