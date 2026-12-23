using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace KeyStrokes.Helpers;

/// <summary>
/// Keeps the accent gradients slowly flowing. The brushes are shared resources, so
/// animating each one once moves every control painted with it.
/// </summary>
public static class GradientMotion
{
    private const int FrameRate = 30;
    private static readonly List<ClockController> Controllers = new();
    private static bool _active = true;

    public static void Start(Application app)
    {
        // Respect the Windows "show animations" setting.
        if (!SystemParameters.ClientAreaAnimation) return;

        // A reflected gradient repeats every two lengths of its vector: that is a
        // shift of 2 across for the horizontal sweep and 4 for the diagonal one.
        Replace<LinearGradientBrush>(app, "AccentGradientHBrush", b => Flow(b, 2, seconds: 6));
        Replace<LinearGradientBrush>(app, "AccentGradientBrush", b => Flow(b, 4, seconds: 9));
        Replace<LinearGradientBrush>(app, "BarBrush", b => Flow(b, 2, seconds: 5));
        Replace<LinearGradientBrush>(app, "BarPeakBrush", b => Flow(b, 2, seconds: 5));
        Replace<RadialGradientBrush>(app, "HeroGlowBrush", Drift);
    }

    /// <summary>
    /// WPF freezes brushes declared in XAML, so animate a copy and put that in front.
    /// The animation has to start first: the app's resources freeze anything they can.
    /// Controls find the copy because they refer to these keys with DynamicResource.
    /// </summary>
    private static void Replace<T>(Application app, string key, Action<T> animate) where T : Brush
    {
        if (app.TryFindResource(key) is not T original) return;
        var copy = (T)original.Clone();
        animate(copy);
        app.Resources[key] = copy;
    }

    /// <summary>Flow a gradient along its own direction.</summary>
    private static void Flow(LinearGradientBrush brush, double distance, double seconds)
    {
        brush.SpreadMethod = GradientSpreadMethod.Reflect;
        var shift = new TranslateTransform();
        brush.RelativeTransform = shift;

        bool vertical = brush.StartPoint.X == brush.EndPoint.X;
        var property = vertical ? TranslateTransform.YProperty : TranslateTransform.XProperty;

        Run(new DoubleAnimation(0, distance, TimeSpan.FromSeconds(seconds)),
            clock => shift.ApplyAnimationClock(property, clock));
    }

    private static void Drift(RadialGradientBrush glow)
    {
        var sweep = new PointAnimation(new Point(0.15, 0.05), new Point(0.85, 0.35), TimeSpan.FromSeconds(14))
        {
            AutoReverse = true,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        Run(sweep, clock =>
        {
            glow.ApplyAnimationClock(RadialGradientBrush.CenterProperty, clock);
            glow.ApplyAnimationClock(RadialGradientBrush.GradientOriginProperty, clock);
        });
    }

    /// <summary>Stop the motion while the window is out of sight, so the tray costs nothing.</summary>
    public static void SetActive(bool active)
    {
        _active = active;
        foreach (var controller in Controllers)
        {
            if (active) controller.Resume();
            else controller.Pause();
        }
    }

    private static void Run(AnimationTimeline animation, Action<AnimationClock> apply)
    {
        animation.RepeatBehavior = RepeatBehavior.Forever;
        Timeline.SetDesiredFrameRate(animation, FrameRate);
        var clock = animation.CreateClock();
        apply(clock);
        if (clock.Controller is { } controller)
        {
            Controllers.Add(controller);
            if (!_active) controller.Pause();
        }
    }
}
