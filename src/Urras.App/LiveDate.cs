using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Urras.Core.Settings;

namespace Urras.App;

// A commit's date in History: "3 hours ago" kept current, or the chosen format; hovering shows the exact moment
public sealed class LiveDate : TextBlock
{
    public static readonly StyledProperty<DateTimeOffset> DateProperty =
        AvaloniaProperty.Register<LiveDate, DateTimeOffset>(nameof(Date));

    // Often enough for "42 seconds ago" to move on while it's being read
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(15);
    private const int PRUNE_EVERY = 500;

    private static readonly List<WeakReference<LiveDate>> Shown = new List<WeakReference<LiveDate>>();
    private static DispatcherTimer? _timer;
    private readonly ToolTip _tip;

    public DateTimeOffset Date
    {
        get => GetValue(DateProperty);
        set => SetValue(DateProperty, value);
    }

    public LiveDate()
    {
        // One tip for good, its text worked out as it opens, so "12 hours ago" in it is current too
        _tip = new ToolTip();
        ToolTip.SetTip(this, _tip);
        ToolTip.AddToolTipOpeningHandler(this, (_, _) => ShowTip());
        Shown.Add(new WeakReference<LiveDate>(this));
        if (Shown.Count % PRUNE_EVERY == 0)
            Shown.RemoveAll(reference => !reference.TryGetTarget(out _));
        if (_timer == null)
        {
            _timer = new DispatcherTimer { Interval = Tick };
            _timer.Tick += (_, _) =>
            {
                if (DisplayFormats.Relative)
                    RefreshAll();
            };
            _timer.Start();
        }
    }

    // After the formats change in Options, and on each tick while dates are relative
    public static void RefreshAll()
    {
        Shown.RemoveAll(reference => !reference.TryGetTarget(out _));
        foreach (WeakReference<LiveDate> reference in Shown)
        {
            if (reference.TryGetTarget(out LiveDate? date) && date.IsEffectivelyVisible)
                date.Show();
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == DateProperty)
        {
            Show();
            ShowTip();
        }
    }

    private void ShowTip()
    {
        _tip.Content = DisplayFormats.Full(Date, DateTimeOffset.Now);
    }

    // Only the text changes on a tick: replacing the tip while it's open would close it
    private void Show()
    {
        Text = DisplayFormats.When(Date, DateTimeOffset.Now);
    }
}
