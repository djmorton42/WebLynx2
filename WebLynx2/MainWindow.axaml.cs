using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Avalonia;
using Microsoft.Extensions.Logging;
using WebLynx2.Api;
using WebLynx2.Models;
using WebLynx2.Utilities;
using WebLynx2.People;
using WebLynx2.UnofficialResults;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace WebLynx2;

public partial class MainWindow : Window
{
    private const string AllViewsFilterItem = "All";

    private static readonly TimeSpan ExitStopTimeout = TimeSpan.FromSeconds(5);

    private bool _closeInProgress;
    private bool _readyToClose;
    private bool _portFieldSync;
    private bool _pollingIntervalSync;
    private bool _delayedDisplaySync;
    private FinishLynxTcpServer? _tcpServer;
    private RaceHttpServer? _httpServer;
    private UnofficialResultsPoller? _unofficialResultsPoller;
    private RaceStateManager? _raceStateManager;
    private ILoggerFactory? _raceLogFactory;
    private readonly DispatcherTimer _raceStateRefreshTimer;

    private readonly KeyValueStoreService _keyValueStore = new();
    private readonly AnnouncementOverrideService _announcementOverride = new();
    private readonly ObservableCollection<string> _announcementFavourites = new();
    private bool _announcementFavouritesComboSync;

    private string? _viewsRootPath;
    private Dictionary<string, List<string>> _propertyLoadSnapshot = new(StringComparer.Ordinal);
    private readonly List<ViewPropertyRow> _allViewPropertyRows = new();

    public ObservableCollection<string> LoadedViews { get; } = new();

    public ObservableCollection<ViewPropertyRow> ViewProperties { get; } = new();

    public ObservableCollection<string> NetworkAddresses { get; } = new();

    public ObservableCollection<RaceRacerDisplayRow> RaceRacers { get; } = new();

    /// <summary>Configuration values merged from <c>view.properties</c> and the properties grid (after Save).</summary>
    public KeyValueStoreService KeyValueStore => _keyValueStore;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        AttachTcpPortField(ResultsPortTextBox);
        AttachTcpPortField(ClockPortTextBox);
        AttachTcpPortField(HttpPortTextBox);

        ApplyAppSettings(AppConfiguration.Load());
        RefreshNetworkAddresses();

        EventTitleTextBox.TextChanged += EventIdentity_TextChanged;
        EventSubtitleTextBox.TextChanged += EventIdentity_TextChanged;

        ResultsPollingIntervalNumericUpDown.Loaded += (_, _) => AttachPollingIntervalInnerTextBox();
        DelayedDisplaySecondsNumericUpDown.Loaded += (_, _) => AttachDelayedDisplayInnerTextBox();

        _raceStateRefreshTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _raceStateRefreshTimer.Tick += (_, _) =>
        {
            _raceStateManager?.RefreshRelayRosters();
            RefreshRaceStateDisplay();
        };
        _raceStateRefreshTimer.Start();

        ClearRaceStateDisplay();
        UpdateForcedAnnouncementStatus();
        UpdateAnnouncementRemoveFavouriteVisibility();

        Closing += MainWindow_OnClosing;
    }

    private void RefreshNetworkAddresses()
    {
        NetworkAddresses.Clear();
        foreach (var entry in NetworkAddressHelper.GetLocalIPv4Addresses())
            NetworkAddresses.Add(entry);

        NoNetworkAddressesTextBlock.IsVisible = NetworkAddresses.Count == 0;
    }

    private void ApplyAppSettings(AppSettings settings)
    {
        var ev = settings.Event;
        EventTitleTextBox.Text = ev.Title;
        EventSubtitleTextBox.Text = ev.Subtitle;
        UnofficialResultsPathTextBox.Text = ev.UnofficialResultsPath;
        OfficialResultsPathTextBox.Text = ev.OfficialResultsPath;
        PeopleFilePathTextBox.Text = ev.PeopleFilePath;
        SelectFileEncodingComboItem(FileEncodingComboBox, ev.FileEncoding);
        ResultsPollingIntervalNumericUpDown.Value = Math.Clamp(ev.PollingIntervalSeconds, 1, 3600);
        DelayedDisplaySecondsNumericUpDown.Value = Math.Clamp(ev.DelayedDisplaySeconds, 0, 60);

        var srv = settings.Server;
        ResultsPortTextBox.Text = srv.ResultsPort.ToString();
        ClockPortTextBox.Text = srv.ClockPort.ToString();
        HttpPortTextBox.Text = srv.HttpPort.ToString();

        LoadAnnouncementFavourites(settings.Announcements.Favourites);
        RefreshDiscoveredViews(srv);
    }

    private void RefreshDiscoveredViews(ServerSettings server)
    {
        var root = ViewDiscoveryService.ResolveViewsRoot(server.ViewsDirectory);
        _viewsRootPath = root;

        var discovery = new ViewDiscoveryService(root, keyValueStore: _keyValueStore);
        discovery.DiscoverViews();

        var previousSelection = LoadedViewsListBox.SelectedItem as string;

        LoadedViews.Clear();
        LoadedViews.Add(AllViewsFilterItem);
        foreach (var v in discovery.DiscoveredViews
                     .Where(x => x.IsValid)
                     .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase))
            LoadedViews.Add(v.Name);

        _propertyLoadSnapshot = discovery.LastPropertyCatalog.ToDictionary(
            e => e.Key,
            e => e.Sources
                .Select(s => s.PropertiesFilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            StringComparer.Ordinal);

        ApplyViewPropertiesFromCatalog(discovery.LastPropertyCatalog);

        if (previousSelection is not null && LoadedViews.Contains(previousSelection))
            LoadedViewsListBox.SelectedItem = previousSelection;
        else
            LoadedViewsListBox.SelectedItem = AllViewsFilterItem;

        ApplyViewPropertyFilter();
        SyncEventIdentityToKeyValueStore();
    }

    private void EventIdentity_TextChanged(object? sender, TextChangedEventArgs e) =>
        SyncEventIdentityToKeyValueStore();

    /// <summary>
    /// Publishes Event Title / Subtitle into the key-value store so race-data
    /// <c>keyValues</c> / <c>viewConfig</c> include <c>meetTitle</c> and <c>eventSubtitle</c>.
    /// </summary>
    private void SyncEventIdentityToKeyValueStore() =>
        EventIdentityConfig.ApplyTo(_keyValueStore, EventTitleTextBox.Text, EventSubtitleTextBox.Text);

    private void ApplyViewPropertiesFromCatalog(IReadOnlyList<DiscoveredViewProperty> catalog)
    {
        _allViewPropertyRows.Clear();
        foreach (var entry in catalog.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
            _allViewPropertyRows.Add(new ViewPropertyRow(entry.Key, entry.Value, entry.Type, entry.Sources, entry.Options, entry.Help));
    }

    private void LoadedViewsListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ApplyViewPropertyFilter();

    private void ApplyViewPropertyFilter()
    {
        var selected = LoadedViewsListBox.SelectedItem as string;
        IEnumerable<ViewPropertyRow> rows = _allViewPropertyRows;

        if (!string.IsNullOrEmpty(selected) &&
            !string.Equals(selected, AllViewsFilterItem, StringComparison.Ordinal))
        {
            rows = _allViewPropertyRows.Where(r => PropertyBelongsToView(r, selected));
        }

        ViewProperties.Clear();
        foreach (var row in rows)
            ViewProperties.Add(row);
    }

    private bool PropertyBelongsToView(ViewPropertyRow row, string viewName)
    {
        if (string.IsNullOrEmpty(_viewsRootPath))
            return false;

        var viewPropertiesPath = Path.GetFullPath(Path.Combine(_viewsRootPath, viewName, ViewPropertiesFiles.FileName));
        return row.InitialSources.Any(s =>
            string.Equals(s.PropertiesFilePath, viewPropertiesPath, StringComparison.OrdinalIgnoreCase));
    }

    private async void SaveChanges_OnClick(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(_viewsRootPath))
        {
            await ShowErrorDialogAsync("Views directory is not set.");
            return;
        }

        try
        {
            AppConfiguration.Save(BuildAppSettingsFromUi());

            IReadOnlyDictionary<string, IReadOnlyList<string>> snapshot = _propertyLoadSnapshot.ToDictionary(
                kv => kv.Key,
                kv => (IReadOnlyList<string>)kv.Value,
                StringComparer.Ordinal);

            ViewPropertiesSaveService.Save(_viewsRootPath, _allViewPropertyRows, snapshot);

            _keyValueStore.Clear();
            foreach (var row in _allViewPropertyRows)
            {
                if (string.IsNullOrWhiteSpace(row.Key))
                    continue;
                _keyValueStore.SetValue(row.Key.Trim(), row.Value);
            }

            SyncEventIdentityToKeyValueStore();
            RefreshDiscoveredViews(AppConfiguration.Load().Server);
        }
        catch (Exception ex)
        {
            await ShowErrorDialogAsync($"Could not save changes: {ex.Message}");
        }
    }

    /// <summary>
    /// Builds appsettings from the Event / Server UI so paths and other fields persist across restarts.
    /// </summary>
    private AppSettings BuildAppSettingsFromUi()
    {
        var existing = AppConfiguration.Load();

        return new AppSettings
        {
            Event = new EventSettings
            {
                Title = EventTitleTextBox.Text ?? "",
                Subtitle = EventSubtitleTextBox.Text ?? "",
                UnofficialResultsPath = (UnofficialResultsPathTextBox.Text ?? "").Trim(),
                OfficialResultsPath = (OfficialResultsPathTextBox.Text ?? "").Trim(),
                PeopleFilePath = (PeopleFilePathTextBox.Text ?? "").Trim(),
                FileEncoding = (FileEncodingComboBox.SelectedItem as ComboBoxItem)?.Content as string
                    ?? FileEncodingComboBox.SelectedItem?.ToString()
                    ?? existing.Event.FileEncoding,
                PollingIntervalSeconds = GetResultsPollingIntervalSeconds(),
                DelayedDisplaySeconds = GetDelayedDisplaySeconds()
            },
            Server = new ServerSettings
            {
                ResultsPort = TryParsePort(ResultsPortTextBox.Text, out var resultsPort)
                    ? resultsPort
                    : existing.Server.ResultsPort,
                ClockPort = TryParsePort(ClockPortTextBox.Text, out var clockPort)
                    ? clockPort
                    : existing.Server.ClockPort,
                HttpPort = TryParsePort(HttpPortTextBox.Text, out var httpPort)
                    ? httpPort
                    : existing.Server.HttpPort,
                ViewsDirectory = existing.Server.ViewsDirectory
            },
            Announcements = new AnnouncementsSettings
            {
                Favourites = _announcementFavourites.ToList()
            }
        };
    }

    private static void SelectFileEncodingComboItem(ComboBox combo, string encodingName)
    {
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem { Content: string s } && string.Equals(s, encodingName, StringComparison.Ordinal))
            {
                combo.SelectedItem = item;
                return;
            }
        }
    }

    private void AttachPollingIntervalInnerTextBox()
    {
        var inner = ResultsPollingIntervalNumericUpDown
            .GetVisualDescendants()
            .OfType<TextBox>()
            .FirstOrDefault();
        if (inner is null)
            return;

        inner.TextInput += PortField_TextInput;
        inner.TextChanged += PollingInterval_TextChanged;
    }

    private void AttachDelayedDisplayInnerTextBox()
    {
        var inner = DelayedDisplaySecondsNumericUpDown
            .GetVisualDescendants()
            .OfType<TextBox>()
            .FirstOrDefault();
        if (inner is null)
            return;

        inner.TextInput += PortField_TextInput;
        inner.TextChanged += DelayedDisplay_TextChanged;
    }

    private void AttachTcpPortField(TextBox box)
    {
        box.TextInput += PortField_TextInput;
        box.TextChanged += PortField_TextChanged;
    }

    private static void PortField_TextInput(object? sender, TextInputEventArgs e)
    {
        if (e.Text is null || e.Text.Length == 0)
            return;

        if (!e.Text.All(c => c is >= '0' and <= '9'))
            e.Handled = true;
    }

    private void PortField_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_portFieldSync || sender is not TextBox box)
            return;

        var before = box.Text ?? "";
        var normalized = NormalizeDigitsCapped(before, 65535);
        if (normalized == before)
            return;

        var caret = box.CaretIndex;
        _portFieldSync = true;
        try
        {
            box.Text = normalized;
            box.CaretIndex = caret <= normalized.Length ? caret : normalized.Length;
        }
        finally
        {
            _portFieldSync = false;
        }
    }

    /// <summary>
    /// Keeps only ASCII digits and caps the numeric value at <paramref name="max"/>.
    /// </summary>
    private static string NormalizeDigitsCapped(string raw, int max)
    {
        var digits = new string((raw ?? "").Where(c => c is >= '0' and <= '9').ToArray());
        if (digits.Length == 0)
            return "";

        var v = 0;
        foreach (var c in digits)
        {
            v = v * 10 + (c - '0');
            if (v > max)
                return max.ToString();
        }

        return digits;
    }

    private void PollingInterval_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_pollingIntervalSync || sender is not TextBox box)
            return;

        var before = box.Text ?? "";
        var normalized = NormalizeDigitsCapped(before, 3600);
        if (normalized == before)
            return;

        var caret = box.CaretIndex;
        _pollingIntervalSync = true;
        try
        {
            box.Text = normalized;
            box.CaretIndex = caret <= normalized.Length ? caret : normalized.Length;
        }
        finally
        {
            _pollingIntervalSync = false;
        }
    }

    private void DelayedDisplay_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_delayedDisplaySync || sender is not TextBox box)
            return;

        var before = box.Text ?? "";
        var normalized = NormalizeDigitsCapped(before, 60);
        if (normalized == before)
            return;

        var caret = box.CaretIndex;
        _delayedDisplaySync = true;
        try
        {
            box.Text = normalized;
            box.CaretIndex = caret <= normalized.Length ? caret : normalized.Length;
        }
        finally
        {
            _delayedDisplaySync = false;
        }
    }

    private async void UnofficialResultsPathBrowse_OnClick(object? sender, RoutedEventArgs e) =>
        await PickFolderIntoTextBoxAsync(UnofficialResultsPathTextBox, "Unofficial results folder");

    private async void OfficialResultsPathBrowse_OnClick(object? sender, RoutedEventArgs e) =>
        await PickFolderIntoTextBoxAsync(OfficialResultsPathTextBox, "Official results folder");

    private async void PeopleFilePathBrowse_OnClick(object? sender, RoutedEventArgs e)
    {
        var top = TopLevel.GetTopLevel(this);
        var storage = top?.StorageProvider;
        if (storage is null || !storage.CanOpen)
            return;

        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Lynx people file",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("FinishLynx people")
                {
                    Patterns = ["*.ppl"]
                }
            ]
        });

        if (files.Count < 1)
            return;

        var path = files[0].TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
            PeopleFilePathTextBox.Text = path;
    }

    private void ForcedAnnouncementApply_OnClick(object? sender, RoutedEventArgs e)
    {
        _announcementOverride.Apply(ForcedAnnouncementTextBox.Text);
        UpdateForcedAnnouncementStatus();
    }

    private void ForcedAnnouncementClear_OnClick(object? sender, RoutedEventArgs e)
    {
        _announcementOverride.Clear();
        ForcedAnnouncementTextBox.Text = string.Empty;
        UpdateForcedAnnouncementStatus();
    }

    private void ForcedAnnouncementTextBox_OnTextChanged(object? sender, TextChangedEventArgs e) =>
        UpdateAnnouncementRemoveFavouriteVisibility();

    private void AnnouncementAddFavourite_OnClick(object? sender, RoutedEventArgs e)
    {
        var text = ForcedAnnouncementTextBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (_announcementFavourites.Any(f => string.Equals(f, text, StringComparison.Ordinal)))
        {
            UpdateAnnouncementRemoveFavouriteVisibility();
            return;
        }

        _announcementFavourites.Add(text);
        PersistAnnouncementFavourites();
        RefreshAnnouncementFavouritesComboBox();
        UpdateAnnouncementRemoveFavouriteVisibility();
    }

    private void AnnouncementRemoveFavourite_OnClick(object? sender, RoutedEventArgs e)
    {
        var text = ForcedAnnouncementTextBox.Text ?? string.Empty;
        var match = _announcementFavourites.FirstOrDefault(f => string.Equals(f, text, StringComparison.Ordinal));
        if (match is null)
            return;

        _announcementFavourites.Remove(match);
        PersistAnnouncementFavourites();
        RefreshAnnouncementFavouritesComboBox();
        UpdateAnnouncementRemoveFavouriteVisibility();
    }

    private void AnnouncementFavouritesComboBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_announcementFavouritesComboSync)
            return;

        if (AnnouncementFavouritesComboBox.SelectedItem is not string selected)
            return;

        ForcedAnnouncementTextBox.Text = selected;

        _announcementFavouritesComboSync = true;
        try
        {
            AnnouncementFavouritesComboBox.SelectedItem = null;
        }
        finally
        {
            _announcementFavouritesComboSync = false;
        }

        UpdateAnnouncementRemoveFavouriteVisibility();
    }

    private void LoadAnnouncementFavourites(IEnumerable<string>? favourites)
    {
        _announcementFavourites.Clear();
        if (favourites is not null)
        {
            foreach (var favourite in favourites.Where(f => !string.IsNullOrWhiteSpace(f)))
            {
                if (_announcementFavourites.Any(f => string.Equals(f, favourite, StringComparison.Ordinal)))
                    continue;
                _announcementFavourites.Add(favourite);
            }
        }

        RefreshAnnouncementFavouritesComboBox();
        UpdateAnnouncementRemoveFavouriteVisibility();
    }

    private void RefreshAnnouncementFavouritesComboBox()
    {
        _announcementFavouritesComboSync = true;
        try
        {
            AnnouncementFavouritesComboBox.ItemsSource = null;
            AnnouncementFavouritesComboBox.ItemsSource = _announcementFavourites.ToList();
            AnnouncementFavouritesComboBox.SelectedItem = null;
        }
        finally
        {
            _announcementFavouritesComboSync = false;
        }
    }

    private void PersistAnnouncementFavourites()
    {
        var settings = AppConfiguration.Load();
        settings.Announcements.Favourites = _announcementFavourites.ToList();
        AppConfiguration.Save(settings);
    }

    private void UpdateAnnouncementRemoveFavouriteVisibility()
    {
        var text = ForcedAnnouncementTextBox.Text ?? string.Empty;
        AnnouncementRemoveFavouriteButton.IsVisible =
            _announcementFavourites.Any(f => string.Equals(f, text, StringComparison.Ordinal));
    }

    private void UpdateForcedAnnouncementStatus()
    {
        ForcedAnnouncementStatusTextBlock.Text = _announcementOverride.IsActive
            ? "Override active"
            : "Using FinishLynx announcements";
    }

    private async Task PickFolderIntoTextBoxAsync(TextBox target, string dialogTitle)
    {
        var top = TopLevel.GetTopLevel(this);
        var storage = top?.StorageProvider;
        if (storage is null || !storage.CanPickFolder)
            return;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = dialogTitle,
            AllowMultiple = false
        });

        if (folders.Count < 1)
            return;

        var path = folders[0].TryGetLocalPath();
        if (!string.IsNullOrEmpty(path))
            target.Text = path;
    }

    private void ExitButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    private async void MainWindow_OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // Nothing to stop, already stopped, or the OS is shutting down and must not be held up.
        if (_readyToClose || _tcpServer is null || e.CloseReason == WindowCloseReason.OSShutdown)
        {
            _raceStateRefreshTimer.Stop();
            return;
        }

        // Keep the window open while we ask and then stop the servers without blocking the UI
        // thread. Close() is called again once they are down.
        e.Cancel = true;
        if (_closeInProgress)
            return;

        _closeInProgress = true;
        try
        {
            // A dialog owned by a minimized window is hidden along with it (e.g. Close from the taskbar).
            if (WindowState == WindowState.Minimized)
                WindowState = WindowState.Normal;
            Activate();

            if (!await ShowConfirmDialogAsync(
                    "The server is running. Exiting will disconnect FinishLynx and stop serving race data to overlays.\n\nExit anyway?",
                    "Exit"))
            {
                return;
            }

            IsEnabled = false;
            Title = "WebLynx2 – Shutting down…";
            _raceStateRefreshTimer.Stop();
            await StopServicesForExitAsync();
            _readyToClose = true;
        }
        finally
        {
            _closeInProgress = false;
        }

        Close();
    }

    /// <summary>Stops all services off the UI thread, giving up after <see cref="ExitStopTimeout"/>.</summary>
    private async Task StopServicesForExitAsync()
    {
        var tcpServer = _tcpServer;
        var httpServer = _httpServer;
        var poller = _unofficialResultsPoller;

        try
        {
            await Task.WhenAll(
                    Task.Run(() => poller?.StopAsync() ?? Task.CompletedTask),
                    Task.Run(() => httpServer?.StopAsync() ?? Task.CompletedTask),
                    Task.Run(() => tcpServer?.StopAsync() ?? Task.CompletedTask))
                .WaitAsync(ExitStopTimeout);
        }
        catch (Exception ex)
        {
            // A failed or slow stop must not prevent the app from exiting.
            _raceLogFactory?.CreateLogger<MainWindow>().LogWarning(ex, "Services did not stop cleanly on exit");
        }
    }

    private async void StartServerButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!TryParsePort(ResultsPortTextBox.Text, out var resultsPort) ||
            !TryParsePort(ClockPortTextBox.Text, out var clockPort) ||
            !TryParsePort(HttpPortTextBox.Text, out var httpPort))
        {
            await ShowErrorDialogAsync("Enter valid port numbers from 1 to 65535 for all three fields.");
            return;
        }

        if (resultsPort == clockPort)
        {
            await ShowErrorDialogAsync("FinishLynx results and clock ports must be different.");
            return;
        }

        DisposeRaceFeed();

        var raceLogFactory = LoggerFactory.Create(b => b.AddDebug());
        var raceState = RaceFeedComposition.CreateRaceStateManager(raceLogFactory);

        var logger = new ReceivedDataFileLogger();
        var server = new FinishLynxTcpServer(logger, raceState, OnTcpChannelStatusFromBackground);
        try
        {
            server.Start(clockPort, resultsPort);
        }
        catch (Exception ex)
        {
            raceLogFactory.Dispose();
            await ShowErrorDialogAsync($"Could not start TCP servers: {ex.Message}");
            return;
        }

        var peoplePath = (PeopleFilePathTextBox.Text ?? "").Trim();
        LynxPeopleFile? people = null;
        if (!string.IsNullOrEmpty(peoplePath))
        {
            people = new LynxPeopleFile
            {
                FilePath = peoplePath
            };
        }

        raceState.People = people;
        var unofficialCatalog = new UnofficialResultsCatalog(
            raceLogFactory.CreateLogger("UnofficialResultsCatalog"))
        {
            FileEncoding = ResolveFileEncoding(),
            People = people
        };
        var unofficialPoller = new UnofficialResultsPoller(
            unofficialCatalog,
            raceLogFactory.CreateLogger("UnofficialResultsPoller"))
        {
            AfterRefresh = () => raceState.RefreshRelayRosters()
        };

        var httpServer = new RaceHttpServer(
            raceLogFactory.CreateLogger<RaceHttpServer>(),
            raceState,
            _keyValueStore,
            GetDelayedDisplaySeconds(),
            viewsRootPath: _viewsRootPath,
            unofficialResults: unofficialCatalog,
            announcementOverride: _announcementOverride);

        try
        {
            await httpServer.StartAsync(httpPort);
        }
        catch (Exception ex)
        {
            await server.StopAsync();
            raceLogFactory.Dispose();
            await ShowErrorDialogAsync($"Could not start HTTP server: {ex.Message}");
            return;
        }

        var unofficialPath = (UnofficialResultsPathTextBox.Text ?? "").Trim();
        if (!string.IsNullOrEmpty(unofficialPath))
        {
            unofficialPoller.Start(unofficialPath, TimeSpan.FromSeconds(GetResultsPollingIntervalSeconds()));
        }

        _raceStateManager = raceState;
        _raceLogFactory = raceLogFactory;
        _tcpServer = server;
        _httpServer = httpServer;
        _unofficialResultsPoller = unofficialPoller;
        SetServerChromeRunning(true);
        ApplyHttpStatus(listening: true);
    }

    private async void StopServerButton_OnClick(object? sender, RoutedEventArgs e)
    {
        if (_tcpServer is null)
            return;

        StopServerButton.IsEnabled = false;
        try
        {
            if (_unofficialResultsPoller is not null)
                await _unofficialResultsPoller.StopAsync();

            if (_httpServer is not null)
                await _httpServer.StopAsync();

            await _tcpServer.StopAsync();
        }
        finally
        {
            _unofficialResultsPoller = null;
            _httpServer = null;
            _tcpServer = null;
            SetServerChromeRunning(false);
            ApplyHttpStatus(listening: false);
            DisposeRaceFeed();
        }
    }

    private void DisposeRaceFeed()
    {
        _raceStateManager = null;
        _raceLogFactory?.Dispose();
        _raceLogFactory = null;
        ClearRaceStateDisplay();
    }

    private void RefreshRaceStateDisplay()
    {
        if (_raceStateManager is null)
        {
            ClearRaceStateDisplay();
            return;
        }

        var race = _raceStateManager.GetCurrentRaceState();
        var delaySeconds = GetDelayedDisplaySeconds();

        RaceStatusTextBlock.Text = race.Status.ToString();
        RaceClockTextBlock.Text = RaceTimeFormatter.Format(race.CurrentTime);
        RaceEventTextBlock.Text = FormatEventSummary(race.Event);
        RaceFeedStatusTextBlock.Text = "Receiving FinishLynx feed";
        RaceAnnouncementTextBlock.Text = string.IsNullOrWhiteSpace(race.AnnouncementMessage)
            ? "—"
            : race.AnnouncementMessage;

        // Update rows in place — Clear()+Add every 100ms was thrashing Avalonia bindings
        // while the HTTP server also served 100ms race-data polls (original WebLynx has no UI grid).
        var ordered = race.Racers.OrderBy(r => r.Lane).ToList();
        while (RaceRacers.Count > ordered.Count)
            RaceRacers.RemoveAt(RaceRacers.Count - 1);

        for (var i = 0; i < ordered.Count; i++)
        {
            var racer = ordered[i];
            var lane = racer.Lane.ToString(CultureInfo.InvariantCulture);
            var name = racer.Name;
            var affiliation = racer.Affiliation;
            var place = racer.Place.PlaceText;
            var lapsRemaining = FormatLapsRemaining(racer.LapsRemaining);
            var delayedLapsRemaining = FormatLapsRemaining(racer.GetDelayedLapsRemaining(delaySeconds));
            var split = RaceTimeFormatter.Format(racer.CumulativeSplitTime);
            var finalTime = RaceTimeFormatter.Format(racer.FinalTime);
            var finished = racer.HasFinished ? "Yes" : string.Empty;

            if (i < RaceRacers.Count)
            {
                RaceRacers[i].Apply(
                    lane, name, affiliation, place,
                    lapsRemaining, delayedLapsRemaining, split, finalTime, finished);
            }
            else
            {
                var row = new RaceRacerDisplayRow();
                row.Apply(
                    lane, name, affiliation, place,
                    lapsRemaining, delayedLapsRemaining, split, finalTime, finished);
                RaceRacers.Add(row);
            }
        }
    }

    private int GetDelayedDisplaySeconds()
    {
        var value = DelayedDisplaySecondsNumericUpDown.Value;
        if (value is null)
            return 5;

        return (int)Math.Clamp(value.Value, 0, 60);
    }

    private int GetResultsPollingIntervalSeconds()
    {
        var value = ResultsPollingIntervalNumericUpDown.Value;
        if (value is null)
            return 1;

        return (int)Math.Clamp(value.Value, 1, 3600);
    }

    private Encoding ResolveFileEncoding()
    {
        var name = (FileEncodingComboBox.SelectedItem as ComboBoxItem)?.Content as string
                   ?? FileEncodingComboBox.SelectedItem?.ToString()
                   ?? "ISO-8859-1";
        try
        {
            return Encoding.GetEncoding(name);
        }
        catch (ArgumentException)
        {
            return Encoding.Latin1;
        }
    }

    private void ClearRaceStateDisplay()
    {
        RaceStatusTextBlock.Text = "—";
        RaceClockTextBlock.Text = "—";
        RaceEventTextBlock.Text = "—";
        RaceFeedStatusTextBlock.Text = _tcpServer is null
            ? "Start the server to receive race data"
            : "Waiting for race data";
        RaceAnnouncementTextBlock.Text = "—";
        RaceRacers.Clear();
    }

    private static string FormatEventSummary(RaceEvent? ev)
    {
        if (ev is null)
            return "—";

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(ev.EventName))
            parts.Add(ev.EventName);
        if (!string.IsNullOrWhiteSpace(ev.EventNumber))
            parts.Add($"#{ev.EventNumber}");
        if (ev.HeatNumber > 0)
            parts.Add($"Heat {ev.HeatNumber.ToString(CultureInfo.InvariantCulture)}");
        if (ev.RoundNumber > 0)
            parts.Add($"Round {ev.RoundNumber.ToString(CultureInfo.InvariantCulture)}");

        return parts.Count > 0 ? string.Join(" · ", parts) : "—";
    }

    private static string FormatLapsRemaining(decimal lapsRemaining) =>
        lapsRemaining == 0 ? string.Empty : lapsRemaining.ToString("0.##", CultureInfo.InvariantCulture);

    private void OnTcpChannelStatusFromBackground(TcpChannelKind kind, TcpChannelUiStatus status)
    {
        if (Dispatcher.UIThread.CheckAccess())
            ApplyTcpChannelStatus(kind, status);
        else
            Dispatcher.UIThread.Post(() => ApplyTcpChannelStatus(kind, status));
    }

    private void ApplyTcpChannelStatus(TcpChannelKind kind, TcpChannelUiStatus status)
    {
        var border = kind == TcpChannelKind.Clock ? ClockStatusBadge : ResultsStatusBadge;
        var text = kind == TcpChannelKind.Clock ? ClockStatusTextBlock : ResultsStatusTextBlock;

        text.Text = status switch
        {
            TcpChannelUiStatus.NotListening => "Not Listening",
            TcpChannelUiStatus.Listening => "Listening",
            TcpChannelUiStatus.Connected => "Connected",
            _ => text.Text
        };

        var key = status switch
        {
            TcpChannelUiStatus.NotListening => "StatusNotListeningBrush",
            TcpChannelUiStatus.Listening => "StatusListeningBrush",
            TcpChannelUiStatus.Connected => "StatusConnectedBrush",
            _ => "StatusNotListeningBrush"
        };

        if (this.TryFindResource(key, out var res) && res is IBrush brush)
            border.Background = brush;
    }

    private void SetServerChromeRunning(bool running)
    {
        StartServerButton.IsEnabled = !running;
        StopServerButton.IsEnabled = running;
        ResultsPortTextBox.IsEnabled = !running;
        ClockPortTextBox.IsEnabled = !running;
        HttpPortTextBox.IsEnabled = !running;
    }

    private void ApplyHttpStatus(bool listening)
    {
        HttpStatusTextBlock.Text = listening ? "Listening" : "Not Listening";
        ApplyStatusBadgeBrush(HttpStatusBadge, listening ? "StatusListeningBrush" : "StatusNotListeningBrush");
    }

    private static void ApplyStatusBadgeBrush(Border border, string resourceKey)
    {
        if (border.TryFindResource(resourceKey, out var res) && res is IBrush brush)
            border.Background = brush;
    }

    private static bool TryParsePort(string? text, out int port)
    {
        port = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port)
               && port is >= 1 and <= 65535;
    }

    private async Task<bool> ShowConfirmDialogAsync(string message, string confirmText)
    {
        var confirm = new Button { Content = confirmText, MinWidth = 80 };
        var cancel = new Button { Content = "Cancel", MinWidth = 80, IsCancel = true, IsDefault = true };

        var dialog = new Window
        {
            Title = "WebLynx2",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 14,
                Children =
                {
                    new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 400
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { confirm, cancel }
                    }
                }
            }
        };

        confirm.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);

        // Closing the dialog from its title bar yields default(bool), i.e. not confirmed.
        return await dialog.ShowDialog<bool>(this);
    }

    private async Task ShowErrorDialogAsync(string message)
    {
        var ok = new Button
        {
            Content = "OK",
            HorizontalAlignment = HorizontalAlignment.Right,
            MinWidth = 80
        };

        var dialog = new Window
        {
            Title = "WebLynx2",
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 14,
                Children =
                {
                    new TextBlock
                    {
                        Text = message,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 400
                    },
                    ok
                }
            }
        };

        ok.Click += (_, _) => dialog.Close();

        await dialog.ShowDialog(this);
    }
}
