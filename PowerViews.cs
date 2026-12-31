using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

/// <summary>Battery health: how much of its original capacity is left, how fast it is wearing, and its history.</summary>
public class BatteryView : ManiaPage
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(0, 4, 0, 0) };

    public BatteryView()
    {
        Content = Ui.Scroll(_panel);
        _panel.Children.Add(Ui.Muted("Reading the battery…"));
        Ui.OnFirstShow(this, () => _ = LoadAsync());
    }

    private async Task LoadAsync()
    {
        var battery = await Task.Run(() => Battery.Read(true));
        _panel.Children.Clear();
        if (!battery.Present)
        {
            _panel.Children.Add(Ui.Card(Ui.Text("This PC has no battery.", 15, true)));
            return;
        }

        var top = new StackPanel();
        top.Children.Add(Ui.Heading("Battery health"));
        string healthColour = battery.HealthPercent is not double h ? "Ink" : h >= 80 ? "Good" : h >= 60 ? "Warn" : "Bad";
        top.Children.Add(Ui.Text(battery.HealthPercent is double health ? $"{health:0}% of its original capacity" : "Capacity not reported", 22, true, healthColour));
        if (battery.HealthPercent is double fraction)
        {
            var bar = Ui.Bar(fraction / 100, healthColour, 420, 12);
            bar.Margin = new Thickness(0, 8, 0, 10);
            top.Children.Add(bar);
        }
        var facts = new WrapPanel();
        void Fact(string label, string value) { var f = Ui.Fact(label, value); f.Margin = new Thickness(0, 0, 28, 5); facts.Children.Add(f); }
        if (battery.DesignMWh > 0) Fact("When new", $"{battery.DesignMWh / 1000.0:0.0} Wh");
        if (battery.FullMWh > 0) Fact("Full charge now", $"{battery.FullMWh / 1000.0:0.0} Wh");
        if (battery.Cycles is int cycles) Fact("Charge cycles", cycles.ToString("N0"));
        Fact("Charge", $"{battery.Percent}%" + (battery.OnMains ? ", on mains" : ", on battery"));
        if (battery.Watts is double watts && Math.Abs(watts) >= 0.5) Fact(watts > 0 ? "Charging at" : "Drawing", $"{Math.Abs(watts):0.0} W");
        if (!battery.OnMains && battery.Watts is double drain && drain < -0.5 && battery.RemainingMWh > 0)
            Fact("At this rate, lasts", $"{battery.RemainingMWh / 1000.0 / -drain:0.0} hours");
        if (battery.Maker.Length + battery.Name.Length > 0) Fact("Battery", $"{battery.Maker} {battery.Name} {battery.Chemistry}".Trim());
        top.Children.Add(facts);
        _panel.Children.Add(Ui.Card(top));

        var advice = new StackPanel();
        advice.Children.Add(Ui.Heading("What it means"));
        foreach (var finding in Battery.Advice(battery))
            advice.Children.Add(Ui.Status(finding.Weight, finding.Title, finding.Detail));
        _panel.Children.Add(Ui.Card(advice));

        if (battery.History.Count >= 2)
        {
            var history = new StackPanel();
            history.Children.Add(Ui.Heading("Full-charge capacity over time (Wh)"));
            var series = new ChartSeries { Name = "Full charge", Color = LineChart.Green };
            series.Values.AddRange(battery.History.Select(p => p.FullMWh / 1000.0));
            var chart = Ui.Chart(170, series);
            chart.ZeroBased = false;
            chart.XStart = battery.History[0].Day.ToString("d MMM yyyy");
            chart.XEnd = battery.History[^1].Day.ToString("d MMM yyyy");
            history.Children.Add(chart);
            history.Children.Add(Ui.Muted($"From Windows' own battery report: {battery.History.Count} readings since {battery.History[0].Day:d MMMM yyyy}.", 12));
            _panel.Children.Add(Ui.Card(history));
        }
    }
}

/// <summary>The power plan advisor: what Windows' power settings are costing in speed, with one-click fixes.</summary>
public class PowerPlanView : ManiaPage
{
    private readonly StackPanel _panel = new() { Margin = new Thickness(0, 4, 0, 0) };

    public PowerPlanView()
    {
        Content = Ui.Scroll(_panel);
        Ui.OnFirstShow(this, () => _ = LoadAsync());
        ShowingChanged += showing => { if (showing && _loaded) _ = LoadAsync(); };
    }

    private bool _loaded;

    private async Task LoadAsync(string? message = null)
    {
        var advice = await Task.Run(PowerPlans.Advise);
        var plans = await Task.Run(PowerPlans.List);
        _loaded = true;
        _panel.Children.Clear();

        var card = new StackPanel();
        card.Children.Add(Ui.Heading("Power settings that affect speed"));
        if (message != null)
        {
            var note = Ui.Text(message, 13, true, "Warn");
            note.Margin = new Thickness(0, 0, 0, 8);
            card.Children.Add(note);
        }
        foreach (var item in advice)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
            if (item.Fix != null)
            {
                var fix = Ui.Button(item.FixText ?? "Fix", async () =>
                {
                    string? problem = await Task.Run(item.Fix);
                    await LoadAsync(problem ?? "Done. It can be undone under Change history.");
                }, primary: true);
                fix.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(fix, Dock.Right);
                row.Children.Add(fix);
            }
            row.Children.Add(Ui.Status(item.Level, item.Title, item.Detail));
            card.Children.Add(row);
        }
        if (advice.Count == 0) card.Children.Add(Ui.Muted("Windows did not report its power settings."));
        _panel.Children.Add(Ui.Card(card));

        var list = new StackPanel();
        list.Children.Add(Ui.Heading("Power plans on this PC"));
        foreach (var plan in plans)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            if (!plan.Active)
            {
                var use = Ui.Button("Use this plan", async () =>
                {
                    var before = PowerPlans.ActiveId;
                    string? problem = PowerPlans.SetPlan(plan.Id);
                    if (problem == null && before != null)
                        ChangeLog.Add(new ChangeEntry { Area = "Power", Title = $"Switched the power plan to {plan.Name}", Undo = { PowerPlans.Remember("plan", before.Value.ToString()) } });
                    await LoadAsync(problem ?? $"Now using “{plan.Name}”. It can be undone under Change history.");
                });
                DockPanel.SetDock(use, Dock.Right);
                row.Children.Add(use);
            }
            row.Children.Add(Ui.Status(plan.Active ? 0 : 1, plan.Name, plan.Active ? "In use now" : ""));
            list.Children.Add(row);
        }
        var settings = Ui.Button("Open Windows' power settings", () => Ui.Open("ms-settings:powersleep"));
        settings.HorizontalAlignment = HorizontalAlignment.Left;
        list.Children.Add(settings);
        _panel.Children.Add(Ui.Card(list));
    }
}
