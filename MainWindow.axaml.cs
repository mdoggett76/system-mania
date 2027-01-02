using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Data;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace SystemMania;

public partial class MainWindow : ManiaWindow
{
    private readonly ObservableCollection<InventoryItem> _inventory = new();
    private readonly ObservableCollection<AvailableUpdate> _updates = new();
    private readonly ObservableCollection<DriverHistoryItem> _history = new();
    private readonly UpdateService _updateService = new();
    private readonly DataGridCollectionView _inventoryView, _updatesView, _historyView;
    private readonly bool _autoScan;
    private bool _busy;
    private bool _scanned;

    /// <param name="autoScan">Scan for updates as soon as the window opens.</param>
    /// <param name="machine">Inventory already read by the splash screen, if any.</param>
    public MainWindow(bool autoScan, MachineInfo? machine = null, List<InventoryItem>? items = null)
    {
        InitializeComponent();
        _autoScan = autoScan;
        VersionText.Text = AppUpdater.VersionLabel;

        _inventoryView = new DataGridCollectionView(_inventory) { Filter = InventoryFilter };
        _updatesView = new DataGridCollectionView(_updates) { Filter = UpdatesFilter };
        _historyView = new DataGridCollectionView(_history) { Filter = HistoryFilter };
        InventoryGrid.ItemsSource = _inventoryView;
        UpdatesGrid.ItemsSource = _updatesView;
        HistoryGrid.ItemsSource = _historyView;
        ApplyDefaultSort();

        Title = $"System Mania {AppUpdater.VersionLabel}" + (UpdateService.IsElevated ? " (Administrator)" : "");
        SetUpNav();

        // The throttling watch keeps an eye on the PC for as long as the app is open.
        Opened += (_, _) => MonitorHub.Start();
        // Alerts arrive as Windows notifications; clicking one opens Monitor Mania's list of them.
        Tray.Start(this, _ =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            Sections.SelectedItem = MonitorSection;
            MonitorTabs.SelectedItem = AlertsTab;
        });
        Opened += (_, _) => { if (AppSettings.Current.MiniMonitor) MiniMonitorWindow.Toggle(true); };
        Closed += (_, _) => { if (MiniMonitorWindow.IsOpen) { bool keep = AppSettings.Current.MiniMonitor; MiniMonitorWindow.Toggle(false); AppSettings.Current.MiniMonitor = keep; AppSettings.Save(); } };
        Home.Navigate += name =>
        {
            var section = Sections.Items.OfType<TabItem>().FirstOrDefault(t => (string?)t.Header == name);
            if (section != null) Sections.SelectedItem = section;
        };
        ShowDriverChrome();
        Opened += (_, _) => Dispatcher.UIThread.Post(SetUpBackgroundService,
            DispatcherPriority.ApplicationIdle);
        Loaded += async (_, _) =>
        {
            if (machine != null && items != null) ShowInventory(machine, items);
            else await RefreshInventoryAsync();
            _ = LoadHistoryAsync();
            if (_autoScan) await ScanAsync();
        };
    }

    private void Theme_Click(object? sender, RoutedEventArgs e) => _ = new ThemeWindow().ShowOver(this);

    // ---------- System Mania's own updates ----------

    private void Updates_Click(object? sender, RoutedEventArgs e)
    {
        var window = new UpdatesWindow(AppUpdater.Updates);
        window.Install += InstallUpdate;
        _ = window.ShowOver(this);
    }

    /// <summary>The schedule downloaded an update while the window is open: a button in the status bar offers to install it.</summary>
    public void OfferUpdate(string version)
    {
        UpdateReady.Content = Mania.Common.Updates.UpdateWords.Offer(version);
        UpdateReady.IsVisible = true;
    }

    private void UpdateReady_Click(object? sender, RoutedEventArgs e) => InstallUpdate();

    /// <summary>Closes, updates and opens System Mania again. While it is busy with drivers, that waits until it has finished.</summary>
    private void InstallUpdate()
    {
        UpdateReady.IsVisible = false;
        _ = AppUpdater.InstallAsync(() => !_busy && OwnedWindows.Count == 0, () => StatusText.Text = Mania.Common.Updates.UpdateWords.Waiting(
            AppUpdater.Updates.ReadyVersion, _busy ? "System Mania has finished with your drivers" : "you close the window that is open in System Mania"));
    }

    /// <summary>The header's buttons and the status bar belong to Driver Mania.</summary>
    // ---------- Background service ----------

    private void Schedule_Click(object? sender, RoutedEventArgs e) => _ = new ScheduleWindow(firstRun: false).ShowOver(this);

    /// <summary>
    /// Once the window is up: the first time, ask how often to work in the background; after an
    /// update of the app, bring the background service up to the same version.
    /// </summary>
    private void SetUpBackgroundService()
    {
        if (!UpdateService.IsElevated) return;
        if (!BackgroundSettings.Exists) _ = new ScheduleWindow(firstRun: true).ShowOver(this);
        else _ = Task.Run(ServiceInstaller.KeepCurrent);
    }

    private void Sections_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, Sections)) return; // not a list or inner tab
        ShowSectionInNav();
        ShowDriverChrome();
    }

    private void ShowDriverChrome()
    {
        bool drivers = ReferenceEquals(Sections.SelectedItem, DriverSection);
        HeaderButtons.IsVisible = drivers;
        DriverStatus.IsVisible = drivers;
    }

    private void Mini_Click(object? sender, RoutedEventArgs e) => MiniMonitorWindow.Toggle();

    // ---------- Inventory ----------

    private async void Refresh_Click(object? sender, RoutedEventArgs e) => await RefreshInventoryAsync();

    private async Task RefreshInventoryAsync()
    {
        if (!BeginWork("Building the inventory of drivers and firmware on this PC…")) return;
        try
        {
            var (machine, items) = await Task.Run(() =>
                (InventoryService.GetMachineInfo(), InventoryService.Collect()));
            EndWork(ShowInventory(machine, items));
        }
        catch (Exception ex)
        {
            EndWork("Could not read the inventory: " + ex.Message);
        }
    }

    /// <summary>Puts an inventory on screen and returns a one-line summary of it.</summary>
    private string ShowInventory(MachineInfo machine, List<InventoryItem> items)
    {
        {
            MachineText.Text = string.Join("   ·   ", new[]
            {
                $"{machine.Manufacturer} {machine.Model}".Trim(),
                machine.OsCaption,
                machine.OsBuild.Length > 0 ? "Build " + machine.OsBuild : "",
            }.Where(s => s.Length > 0));

            _inventory.Clear();
            foreach (var item in items) _inventory.Add(item);
            if (_scanned)
            {
                ManufacturerSources.Check(items);
                UpdateService.Match(_inventory, _updates);
            }

            InventoryTab.Header = $"Installed ({_inventory.Count})";
            int firmware = _inventory.Count(i => i.Kind == ItemKind.Firmware);
            var summary = $"Found {_inventory.Count - firmware} drivers and {firmware} firmware components.";
            StatusText.Text = summary;
            return summary;
        }
    }

    /// <summary>
    /// The default order, applied on first load and after every scan:
    /// Installed by Device and Available updates by Update, both A to Z.
    /// </summary>
    private void ApplyDefaultSort()
    {
        SortAscending(_inventoryView, nameof(InventoryItem.DisplayName));
        SortAscending(_updatesView, nameof(AvailableUpdate.Title));
        SortAscending(_historyView, nameof(DriverHistoryItem.DeviceName));
    }

    /// <summary>Sorts a list by one property; the heading's arrow follows.</summary>
    private static void SortAscending(DataGridCollectionView view, string property)
    {
        view.SortDescriptions.Clear();
        view.SortDescriptions.Add(DataGridSortDescription.FromPath(property));
    }

    private bool InventoryFilter(object obj)
    {
        var item = (InventoryItem)obj;
        if (HideMicrosoft.IsChecked == true && item.IsMicrosoft && item.Kind == ItemKind.Driver) return false;

        switch (KindFilter.SelectedIndex)
        {
            case 1 when item.Kind != ItemKind.Driver:
            case 2 when item.Kind != ItemKind.Firmware:
            case 3 when item.Status != "Update available":
                return false;
        }

        var search = (SearchBox.Text ?? "").Trim();
        return search.Length == 0
            || item.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || item.Category.Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || item.Provider.Contains(search, StringComparison.CurrentCultureIgnoreCase)
            || item.Version.Contains(search, StringComparison.CurrentCultureIgnoreCase);
    }

    private void Filter_Changed(object? sender, RoutedEventArgs e) => _inventoryView?.Refresh();

    // ---------- Scan ----------

    private async void Scan_Click(object? sender, RoutedEventArgs e) => await ScanAsync();

    private async Task ScanAsync()
    {
        if (!BeginWork("Scanning Windows Update and manufacturer sources for driver and firmware updates… this can take a minute.")) return;
        try
        {
            var inventory = _inventory.ToList();
            var manufacturerTask = Task.Run(() =>
            {
                try { return (Updates: ManufacturerSources.Scan(inventory), Error: (string?)null); }
                catch (Exception ex) { return (Updates: new List<AvailableUpdate>(), Error: ex.Message); }
            });
            var updates = await Task.Run(() => _updateService.Search());
            var manufacturer = await manufacturerTask;
            _scanned = true;

            _updates.Clear();
            foreach (var update in manufacturer.Updates.Concat(updates)) _updates.Add(update);
            Health.PendingDriverUpdates = _updates.Count(UpdatesFilter);
            UpdateService.Match(_inventory, _updates);
            ApplyDefaultSort();
            _inventoryView.Refresh();

            ShowUpdatesSummary();
            ShowUpdatesEmptyText();
            ShowDetails(null);
            Tabs.SelectedItem = UpdatesTab;
            if (_updates.Count > 0) UpdatesGrid.SelectedIndex = 0;

            int offered = _updates.Count(u => !u.IsHidden), hidden = _updates.Count - offered;
            EndWork((offered == 0
                ? "Scan complete. No updates available."
                : $"Scan complete. {offered} update(s) available.") +
                (hidden > 0 ? $"  {hidden} hidden." : "") +
                (manufacturer.Error != null
                    ? "  Manufacturer sources could not be reached: " + manufacturer.Error
                    : ""));
        }
        catch (Exception ex)
        {
            EndWork("Scan failed: " + UpdateService.Describe(ex));
            await MessageBox.ShowAsync(this,
                "The scan could not be completed. Check your internet connection and that the Windows Update " +
                "service is enabled.\n\n" + UpdateService.Describe(ex),
                "System Mania", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------- Details / release notes ----------

    private void UpdatesGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ShowDetails(UpdatesGrid.SelectedItem as AvailableUpdate);

    private void ShowDetails(AvailableUpdate? update)
    {
        DetailFacts.Inlines!.Clear();
        DetailLinks.Children.Clear();
        DetailNotes.Text = "";
        DetailWarning.IsVisible = false;
        HideUpdateButton.IsVisible = false;

        if (update == null)
        {
            DetailTitle.Text = "Select an update to see its details.";
            return;
        }

        if (update.InstalledBefore is DateTime before)
        {
            DetailWarning.IsVisible = true;
            DetailWarning.Text =
                $"Windows installed this update successfully on {before:d MMMM yyyy} at {before:HH:mm}, but is offering " +
                "it again, so it did not stay installed. This usually happens when the PC already has a newer " +
                "version of the same driver and the older one is removed again straight after. Installing it " +
                "again is unlikely to change anything; you can hide it so it is no longer listed.";
        }
        if (update.UpdateId.Length > 0)
        {
            HideUpdateButton.IsVisible = true;
            HideUpdateButton.Content = update.IsHidden ? "Show this update again" : "Hide this update";
        }

        DetailTitle.Text = update.Title;
        AddFact("Source", update.Source);
        AddFact("New version", update.NewVersion);
        AddFact("Applies to", update.MatchedDevice.Length > 0 ? update.MatchedDevice : update.Model);
        AddFact("Installed version", update.InstalledVersion);
        AddFact("Update date", update.DriverDateText);
        AddFact("Provider", update.Provider.Length > 0 ? update.Provider : update.Manufacturer);
        AddFact("Class", update.DriverClass);
        AddFact("Download size", update.SizeText);
        AddFact("Restart", update.MayRequireReboot ? "May be required" : "");
        AddFact("Hardware ID", update.HardwareId);

        var notes = string.Join("\n\n", new[] { update.Description, update.ReleaseNotes }
            .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct());
        if (notes.Length == 0) notes = "The publisher did not include release notes with this update.";
        if (update.IsManufacturer)
            notes += "\n\nPublished by the manufacturer on LVFS (fwupd.org). System Mania downloads this package " +
                     "and verifies its checksum, but does not flash it: apply it with the manufacturer's " +
                     "update tool or their instructions.";
        DetailNotes.Text = notes;

        foreach (var url in update.MoreInfoUrls) AddLink("More information", url);
        if (update.SupportUrl.Length > 0) AddLink("Publisher support", update.SupportUrl);
        if (update.IsManufacturer) AddLink("View on LVFS", update.DetailsUrl);
        else AddLink("View in Microsoft Update Catalog", update.CatalogUrl);
    }

    // ---------- Inventory row details / manufacturer link ----------

    private void InventoryGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var item = InventoryGrid.SelectedItem as InventoryItem;
        SupportButton.IsVisible = false;
        if (item == null)
        {
            InventoryHint.Text = "Select a row to see where its updates come from.";
            return;
        }

        if (item.ManufacturerStatus.Length > 0)
        {
            InventoryHint.Text = $"{item.Name}: checked against the manufacturer's published firmware (LVFS) – " +
                                 item.ManufacturerStatus.ToLowerInvariant() + ".";
        }
        else if (item.SupportUrl.Length > 0)
        {
            InventoryHint.Text = item.SupportNote;
        }
        else
        {
            InventoryHint.Text = $"{item.Name}: updates come from Windows Update" +
                (item.Kind == ItemKind.Firmware ? " and, where the maker publishes there, LVFS." : ".") +
                (item.InfName.Length > 0 ? $"  Driver package: {item.InfName}." : "");
        }

        if (item.SupportUrl.Length > 0)
        {
            SupportButton.Content = item.SupportLabel;
            ToolTip.SetTip(SupportButton, item.SupportUrl);
            SupportButton.Tag = item.SupportUrl;
            SupportButton.IsVisible = true;
        }
    }

    private void Support_Click(object? sender, RoutedEventArgs e)
    {
        if (SupportButton.Tag is not string url ||
            !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps) return;
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
        catch (Exception ex) { StatusText.Text = "Could not open the page: " + ex.Message; }
    }

    private async Task DownloadManufacturerPackagesAsync(List<AvailableUpdate> packages)
    {
        if (!BeginWork("Downloading manufacturer firmware packages…")) return;
        int ok = 0;
        var problems = new List<string>();
        foreach (var package in packages)
        {
            try
            {
                package.State = "Downloading…";
                StatusText.Text = "Downloading " + package.Title;
                await ManufacturerSources.DownloadAsync(package);
                package.State = "Downloaded and verified";
                package.IsSelected = false;
                ok++;
            }
            catch (Exception ex)
            {
                package.State = "Failed";
                problems.Add($"{package.Title}: {ex.Message}");
            }
        }
        EndWork($"Manufacturer packages: {ok} downloaded, {problems.Count} failed.");

        var message = ok > 0
            ? $"{ok} manufacturer firmware package(s) were downloaded and verified to:\n{ManufacturerSources.DownloadFolder}\n\n" +
              "System Mania does not flash these itself. Apply them with the manufacturer's update tool or instructions."
            : "No manufacturer packages could be downloaded.";
        if (problems.Count > 0) message += "\n\n" + string.Join("\n", problems);
        await MessageBox.ShowAsync(this, message, "System Mania", MessageBoxButton.OK,
            problems.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

        if (ok > 0)
        {
            try { Process.Start(new ProcessStartInfo(ManufacturerSources.DownloadFolder) { UseShellExecute = true }); }
            catch (Exception) { }
        }
    }

    private void AddFact(string label, string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        if (DetailFacts.Inlines!.Count > 0) DetailFacts.Inlines!.Add(new LineBreak());
        var caption = new Run(label + ":  ");
        caption.UseResource(TextElement.ForegroundProperty, "Muted"); // follows light/dark switches
        DetailFacts.Inlines!.Add(caption);
        DetailFacts.Inlines!.Add(new Run(value));
    }

    private void AddLink(string label, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)) return;

        var link = new Button { Content = new TextBlock { Text = label }, Classes = { "link" }, Margin = new Thickness(0, 0, 0, 6), [ToolTip.TipProperty] = url };
        link.Click += (_, _) =>
        {
            try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true }); }
            catch (Exception ex) { StatusText.Text = "Could not open the link: " + ex.Message; }
        };
        DetailLinks.Children.Add(link);
    }

    // ---------- Install ----------

    private void SelectAll_Click(object? sender, RoutedEventArgs e)
    {
        // Only what is on screen: items hidden by the filter are left alone.
        foreach (AvailableUpdate update in _updatesView)
            update.IsSelected = !update.State.StartsWith("Installed");
    }

    private void SelectNone_Click(object? sender, RoutedEventArgs e)
    {
        foreach (var update in _updates) update.IsSelected = false;
    }

    private async void Install_Click(object? sender, RoutedEventArgs e)
    {
        var selected = _updates.Where(u => u.IsSelected).ToList();
        if (selected.Count == 0)
        {
            await MessageBox.ShowAsync(this, "Tick the updates you want to install first.", "System Mania",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        // Manufacturer packages are downloaded and verified; Windows Update items are installed.
        var packages = selected.Where(u => u.IsManufacturer).ToList();
        if (packages.Count > 0) await DownloadManufacturerPackagesAsync(packages);
        selected = selected.Where(u => !u.IsManufacturer).ToList();
        if (selected.Count == 0) return;

        if (!UpdateService.IsElevated)
        {
            var answer = await MessageBox.ShowAsync(this,
                "Installing drivers and firmware needs administrator rights.\n\n" +
                "Restart System Mania as administrator now? It will scan again and you can then choose your updates.",
                "System Mania", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Yes) RelaunchElevated();
            return;
        }

        bool anyFirmware = selected.Any(u => u.IsFirmware);
        var confirm = await MessageBox.ShowAsync(this,
            $"Download and install {selected.Count} update(s)?\n\n" +
            string.Join("\n", selected.Take(8).Select(u => "  •  " + u.Title)) +
            (selected.Count > 8 ? $"\n  …and {selected.Count - 8} more" : "") +
            "\n\nAny licence terms attached to these updates will be accepted on your behalf." +
            (anyFirmware
                ? "\n\nFirmware is included: keep the PC plugged in and do not turn it off until it has finished and restarted."
                : ""),
            "System Mania", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes) return;

        if (!BeginWork("Preparing…")) return;
        bool wantRestorePoint = RestorePointCheck.IsChecked == true;
        var progress = new Progress<string>(text => StatusText.Text = text);

        var (outcome, restorePointOk) = await Task.Run(() =>
        {
            bool restoreOk = true;
            if (wantRestorePoint)
            {
                ((IProgress<string>)progress).Report("Creating a system restore point…");
                restoreOk = InventoryService.TryCreateRestorePoint("System Mania – before driver updates");
            }
            return (_updateService.DownloadAndInstall(selected, progress), restoreOk);
        });

        EndWork($"Finished: {outcome.Succeeded} installed, {outcome.Failed} failed.");

        var summary = $"{outcome.Succeeded} update(s) installed, {outcome.Failed} failed.";
        if (outcome.Messages.Count > 0) summary += "\n\n" + string.Join("\n", outcome.Messages);
        if (wantRestorePoint && !restorePointOk)
            summary += "\n\nNote: Windows did not create a restore point (System Protection may be turned off).";
        if (outcome.RebootRequired)
            summary += "\n\nRestart your PC to finish applying the updates.";
        await MessageBox.ShowAsync(this, summary, "System Mania", MessageBoxButton.OK,
            outcome.Failed > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

        await RefreshInventoryAsync();
        _ = LoadHistoryAsync(); // the installs just made are now in Windows' log
    }

    private void RelaunchElevated()
    {
        try
        {
            Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = "--scan",
            });
            App.Quit();
        }
        catch (Win32Exception)
        {
            StatusText.Text = "Administrator rights were not granted, so nothing was installed.";
        }
    }

    // ---------- Available updates filter ----------

    private bool UpdatesFilter(object obj)
    {
        var update = (AvailableUpdate)obj;
        if (update.IsHidden && ShowHiddenUpdates.IsChecked != true) return false;
        return HideWindowsUpdate.IsChecked != true || update.IsManufacturer;
    }

    /// <summary>The tab's count leaves out hidden updates; the "show hidden" box appears only when there are some.</summary>
    private void ShowUpdatesSummary()
    {
        int hidden = _updates.Count(u => u.IsHidden);
        UpdatesTab.Header = $"Available updates ({_updates.Count - hidden})";
        ShowHiddenUpdates.Content = $"Show updates I have hidden ({hidden})";
        ShowHiddenUpdates.IsVisible = hidden > 0;
        if (hidden == 0) ShowHiddenUpdates.IsChecked = false;
    }

    private void HideUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (UpdatesGrid.SelectedItem is not AvailableUpdate update) return;
        bool hide = !update.IsHidden;
        HiddenUpdates.Set(update.UpdateId, hide);
        if (hide) update.IsSelected = false; // a hidden update must not be installed by accident
        ShowUpdatesSummary();
        _updatesView.Refresh();
        if (UpdatesGrid.SelectedItem == null) ShowDetails(null); else ShowDetails(update);
        ShowUpdatesEmptyText();
        StatusText.Text = hide
            ? $"“{update.Title}” is hidden. Tick “Show updates I have hidden” to see it again."
            : $"“{update.Title}” is listed again.";
    }

    private void UpdatesFilter_Changed(object? sender, RoutedEventArgs e)
    {
        _updatesView.Refresh();
        // Hidden items must not be installed by accident.
        if (HideWindowsUpdate.IsChecked == true)
            foreach (var update in _updates.Where(u => !u.IsManufacturer)) update.IsSelected = false;
        if (UpdatesGrid.SelectedItem == null) ShowDetails(null);
        ShowUpdatesEmptyText();
    }

    /// <summary>Explains an empty updates list: not scanned yet, nothing found, or all filtered out.</summary>
    private void ShowUpdatesEmptyText()
    {
        int shown = _updatesView.Cast<object>().Count();
        UpdatesEmptyText.IsVisible = shown == 0;
        UpdatesEmptyText.Text =
            !_scanned ? "Select “Scan for updates” to check for newer drivers and firmware."
            : _updates.Count == 0 ? "No driver or firmware updates were found for this PC."
            : _updates.All(u => u.IsHidden) ? "The only updates found are ones you have hidden."
            : "All available updates come from Windows Update and are hidden by the filter.";
    }

    // ---------- Update history ----------

    private async Task LoadHistoryAsync()
    {
        try
        {
            DateTime? earliest = null;
            var items = await Task.Run(() => DriverHistory.Load(out earliest));
            _history.Clear();
            foreach (var item in items) _history.Add(item);
            HistoryRangeText.Text = earliest is DateTime since
                ? $"Records go back to {since:d MMMM yyyy}."
                : "";
        }
        catch (Exception ex)
        {
            HistoryRangeText.Text = "Could not read the update history: " + ex.Message;
        }
        UpdateHistorySummary();
    }

    private bool HistoryFilter(object obj) =>
        HistoryShowAll.IsChecked == true || ((DriverHistoryItem)obj).HasUpdates;

    private void HistoryFilter_Changed(object? sender, RoutedEventArgs e)
    {
        _historyView.Refresh();
        UpdateHistorySummary();
    }

    private void UpdateHistorySummary()
    {
        int shown = _historyView.Cast<object>().Count();
        HistoryTab.Header = $"Update history ({_history.Count(h => h.HasUpdates)})";
        HistoryEmptyText.IsVisible = shown == 0;
        HistoryEmptyText.Text = _history.Count == 0
            ? "No driver installations have been recorded yet."
            : "No driver updates have been recorded yet. Windows keeps only a short log of driver " +
              "changes; System Mania saves what it finds each time it runs, so history builds up from now on.";
        if (HistoryGrid.SelectedItem == null) ShowHistory(null);
    }

    private void HistoryGrid_SelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ShowHistory(HistoryGrid.SelectedItem as DriverHistoryItem);

    private void ShowHistory(DriverHistoryItem? item)
    {
        HistorySteps.Children.Clear();
        if (item == null)
        {
            HistoryTitle.Text = "Select a driver to see its update history.";
            HistorySubtitle.Text = "";
            return;
        }

        HistoryTitle.Text = item.DeviceName;
        HistorySubtitle.Text = string.Join("   ·   ", new[]
        {
            item.Category,
            item.Package,
            item.UpdateCount == 1 ? "1 update" : $"{item.UpdateCount} updates",
        }.Where(t => t.Length > 0));

        foreach (var step in item.Steps) HistorySteps.Children.Add(BuildHistoryStep(item, step));
    }

    /// <summary>Puts an earlier version of a driver back, from the copy Windows still holds.</summary>
    private async Task InstallEarlierVersionAsync(DriverHistoryItem item, HistoryStep step)
    {
        if (_busy) return;

        var hardwareIds = await Task.Run(() => DriverRollback.HardwareIdsOf(item.DeviceIds));
        if (hardwareIds.Count == 0)
        {
            await MessageBox.ShowAsync(this, $"{item.DeviceName} is not connected at the moment, so its driver cannot be changed.",
                "System Mania", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var confirm = await MessageBox.ShowAsync(this,
            $"Install version {step.Version} of the driver for:\n\n    {item.DeviceName}\n\n" +
            $"It replaces version {item.CurrentVersion}. The device stops for a moment while its driver is " +
            "changed – the screen may go blank, or a connection may drop – and a restart may be needed.\n\n" +
            "A restore point is created first. Windows Update may offer the newer version again later." +
            (UpdateService.IsElevated ? "" : "\n\nWindows will ask you to allow System Mania to make the change.") +
            "\n\nContinue?",
            "System Mania", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (confirm != MessageBoxResult.Yes) return;

        if (!BeginWork($"Installing version {step.Version} for {item.DeviceName}…")) return;
        var startedUtc = DateTime.UtcNow;
        RollbackResult result;
        try
        {
            result = await DriverRollback.InstallAsync(step.StoredInf, hardwareIds, restorePoint: true);
        }
        catch (Exception ex)
        {
            result = new RollbackResult { Error = ex.Message };
        }

        if (!result.Succeeded)
        {
            EndWork("The driver was not changed.");
            await MessageBox.ShowAsync(this, $"Version {step.Version} could not be installed.\n\n{result.Error}",
                "System Mania", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        DriverHistory.RecordAppInstall(DriverHistory.RollbackTitle + step.Version, "", item.DeviceName,
            startedUtc, DateTime.UtcNow);
        EndWork($"Version {step.Version} installed for {item.DeviceName}.");
        await MessageBox.ShowAsync(this,
            $"Version {step.Version} is now installed for {item.DeviceName}." +
            (result.RestartNeeded ? "\n\nRestart the PC to finish the change." : "") +
            (result.RestorePointMade ? "" : "\n\nWindows did not create a restore point (it limits how often one can be made)."),
            "System Mania", MessageBoxButton.OK, MessageBoxImage.Information);

        await RefreshInventoryAsync();
        await LoadHistoryAsync();
    }

    /// <summary>One entry in the history pane: when, what changed, and which driver package.</summary>
    private Control BuildHistoryStep(DriverHistoryItem item, HistoryStep step)
    {
        var panel = new StackPanel();

        var heading = new TextBlock { FontWeight = FontWeight.SemiBold };
        heading.UseResource(TextBlock.ForegroundProperty, "Ink");
        heading.Inlines!.Add(new Run(step.When.ToString("d MMM yyyy, HH:mm") + "    "));
        var kind = new Run(!step.Succeeded ? "Failed" : step.IsRollback ? "Rolled back"
            : step.IsUpdate ? "Updated" : "Installed");
        kind.UseResource(TextElement.ForegroundProperty,
            !step.Succeeded ? "Warn" : step.IsUpdate ? "Good" : "Muted");
        heading.Inlines!.Add(kind);
        panel.Children.Add(heading);

        var change = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        change.UseResource(TextBlock.ForegroundProperty, "Ink");
        change.Text = !step.Succeeded ? $"Version {step.Version} could not be installed ({step.Status})"
            : step.IsUpdate && step.PreviousVersion == step.Version ? $"Version {step.Version} reinstalled"
            : step.IsUpdate ? $"{step.PreviousVersion}  →  {step.Version}"
            : $"Version {step.Version}";
        panel.Children.Add(change);

        if (step.ViaSystemMania)
        {
            var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
            note.UseResource(TextBlock.ForegroundProperty, "Link");
            note.Text = step.IsRollback ? "Earlier version installed using System Mania"
                : "Updated using System Mania" + (step.UpdateTitle.Length > 0 ? $" – {step.UpdateTitle}" : "");
            panel.Children.Add(note);
        }

        var facts = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        facts.UseResource(TextBlock.ForegroundProperty, "Muted");
        facts.Text = string.Join("   ·   ", new[]
        {
            step.Provider,
            step.DriverDate.Length > 0 ? "driver dated " + step.DriverDate : "",
            step.Inf,
            step.Inbox ? "included with Windows" : "",
        }.Where(t => t.Length > 0));
        panel.Children.Add(facts);

        if (step.CanInstall)
        {
            var button = new Button
            {
                Content = $"Install version {step.Version}",
                Classes = { "flat" },
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                [ToolTip.TipProperty] = "Windows still holds this version, so it can be put back in place of the current one.",
            };
            button.Click += async (_, _) => await InstallEarlierVersionAsync(item, step);
            panel.Children.Add(button);
        }

        var card = new Border
        {
            Child = panel,
            Padding = new Thickness(0, 0, 0, 12),
            Margin = new Thickness(0, 0, 0, 12),
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        card.UseResource(Border.BorderBrushProperty, "Line");
        return card;
    }

    // ---------- Busy state ----------

    private bool BeginWork(string status)
    {
        if (_busy) return false;
        _busy = true;
        HeaderButtons.IsEnabled = false;
        InstallBar.IsEnabled = false;
        Progress.IsVisible = true;
        StatusText.Text = status;
        return true;
    }

    private void EndWork(string status)
    {
        _busy = false;
        HeaderButtons.IsEnabled = true;
        InstallBar.IsEnabled = true;
        Progress.IsVisible = false;
        StatusText.Text = status;
    }
}
