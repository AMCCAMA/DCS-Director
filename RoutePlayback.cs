namespace Director;

// Mission playback advances on the existing window timer. No second timer or
// map reference is needed. Resetting route bounds is not a user seek.
internal sealed class RoutePlayback
{
    static readonly int[] rates = [1, 5, 10, 30, 60, 120, 300, 600];
    readonly Slider timeline;
    readonly ComboBox rate;
    readonly Button play;
    long previousTick;
    bool playing, resetting;

    internal event Action<double>? TimeChanged;
    internal double Time => timeline.Value;

    internal RoutePlayback(Slider timeline, ComboBox rate, Button play)
    {
        this.timeline = timeline;
        this.rate = rate;
        this.play = play;
        rate.ItemsSource = rates.Select(n => n + " ×");
        rate.SelectedIndex = 3;
        play.Click += (_, _) => Toggle();
        timeline.ValueChanged += (_, _) =>
        {
            if (!resetting) TimeChanged?.Invoke(Time);
        };
    }

    internal void Reset(IEnumerable<Flight> routes)
    {
        double start = double.PositiveInfinity, end = double.NegativeInfinity;
        foreach (var flight in routes)
        {
            var plan = flight.Plan();
            if (plan.Length == 0) continue;
            start = Math.Min(start, plan[0].T);
            end = Math.Max(end, plan[^1].T);
        }
        if (double.IsPositiveInfinity(start)) start = 0;
        resetting = true;
        try
        {
            timeline.Minimum = start;
            timeline.Maximum = Math.Max(start + 1, end);
            timeline.Value = start;
        }
        finally { resetting = false; }
        Stop();
    }

    internal void Stop()
    {
        playing = false;
        RefreshLanguage();
    }

    internal void Toggle()
    {
        if (playing) { Stop(); return; }
        previousTick = Environment.TickCount64;
        playing = true;
        if (Time >= timeline.Maximum) timeline.Value = timeline.Minimum;
        RefreshLanguage();
    }

    internal void Tick()
    {
        if (!playing) return;
        long now = Environment.TickCount64;
        int index = rate.SelectedIndex;
        if ((uint)index < rates.Length)
            timeline.Value = Math.Min(timeline.Maximum, Time + (now - previousTick) * rates[index] * .001);
        previousTick = now;
        if (Time >= timeline.Maximum) Stop();
    }

    internal void RefreshLanguage()
    {
        play.Content = playing ? Ui.T("暂停") : Ui.T("回放");
        play.Tag = playing ? "\uE769" : "\uE768";
    }
}
