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
using Ellipse = Avalonia.Controls.Shapes.Ellipse;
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
    private static readonly TimeSpan ExitStopTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Below this band width the channel cards drop their status words and keep the dot and name.</summary>
    private const double ChannelLabelMinBandWidth = 1150;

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
    private readonly DispatcherTimer _raceClockTimer;
    private readonly DispatcherTimer _copiedResetTimer;

    private readonly KeyValueStoreService _keyValueStore = new();
    private readonly AnnouncementOverrideService _announcementOverride = new();
    private readonly List<string> _announcementFavourites = new();

    private string? _viewsRootPath;
    private Dictionary<string, List<string>> _propertyLoadSnapshot = new(StringComparer.Ordinal);
    private readonly List<ViewPropertyRow> _allViewPropertyRows = new();

    /// <summary>True while settings are being loaded into the fields.</summary>
    private bool _loadingSettings;

    /// <summary>The settings fields and view property values as last loaded or saved, to tell whether anything has changed since.</summary>
    private string _loadedFieldsFingerprint = string.Empty;
    private readonly Dictionary<ViewPropertyRow, string> _loadedPropertyValues = new();

    public ObservableCollection<ViewListItem> LoadedViews { get; } = new();

    public ObservableCollection<ViewPropertyRow> ViewProperties { get; } = new();

    public ObservableCollection<NetworkAddressEntry> NetworkAddresses { get; } = new();

    public ObservableCollection<RaceRacerDisplayRow> RaceRacers { get; } = new();

    public ObservableCollection<AnnouncementFavouriteItem> AnnouncementFavourites { get; } = new();

    /// <summary>Configuration values merged from <c>view.properties</c> and the properties grid (after Save).</summary>
    public KeyValueStoreService KeyValueStore => _keyValueStore;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = this;

        AttachTcpPortField(ResultsPortTextBox);
        AttachTcpPortField(ClockPortTextBox);
        AttachTcpPortField(HttpPortTextBox);

        LoadSettingsIntoFields(AppConfiguration.Load());
        RefreshNetworkAddresses();

        EventTitleTextBox.TextChanged += EventIdentity_TextChanged;
        EventSubtitleTextBox.TextChanged += EventIdentity_TextChanged;
        HttpPortTextBox.TextChanged += (_, _) => RefreshViewUrls();
        AttachUnsavedChangeTracking();

        ResultsPollingIntervalNumericUpDown.Loaded += (_, _) => AttachPollingIntervalInnerTextBox();
        DelayedDisplaySecondsNumericUpDown.Loaded += (_, _) => AttachDelayedDisplayInnerTextBox();

        BandGrid.SizeChanged += (_, e) => ApplyChannelLabelVisibility(e.NewSize.Width);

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

        // The clock on the band runs faster than the rest of the race display, which is refreshed once a second.
        _raceClockTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(100)
        };
        _raceClockTimer.Tick += (_, _) => RefreshRaceClock();
        _raceClockTimer.Start();

        _copiedResetTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1.6)
        };
        _copiedResetTimer.Tick += (_, _) =>
        {
            _copiedResetTimer.Stop();
            CopyUrlButtonText.Text = "Copy URL";
        };

        SetServerChromeRunning(false);
        ClearRaceStateDisplay();
        UpdateAnnouncementDisplays();

        Closing += MainWindow_OnClosing;
        KeyDown += MainWindow_OnKeyDown;
        ToolTip.SetTip(ExitButton, OperatingSystem.IsMacOS() ? "Exit WebLynx2 (⌘Q)" : "Exit WebLynx2 (Ctrl+Q)");
    }

    // ===== Navigation =====

    private void Nav_OnIsCheckedChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is not RadioButton { IsChecked: true } selected)
            return;

        SettingsScreen.IsVisible = selected == NavSettings;
        LiveScreen.IsVisible = selected == NavLive;
        ViewsScreen.IsVisible = selected == NavViews;
        AnnouncementsScreen.IsVisible = selected == NavAnnouncements;
    }

    // ===== Settings =====

    private void LoadSettingsIntoFields(AppSettings settings)
    {
        _loadingSettings = true;
        try
        {
            ApplyAppSettings(settings);
        }
        finally
        {
            _loadingSettings = false;
        }

        _loadedFieldsFingerprint = GetFieldsFingerprint();
        SetHasUnsavedChanges(false);
    }

    private void RefreshNetworkAddresses()
    {
        NetworkAddresses.Clear();
        foreach (var entry in NetworkAddressHelper.GetLocalIPv4Entries())
            NetworkAddresses.Add(entry);

        NoNetworkAddressesTextBlock.IsVisible = NetworkAddresses.Count == 0;
        RefreshViewUrls();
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
        UpdateMeetIdentity();
    }

    private void AttachUnsavedChangeTracking()
    {
        foreach (var box in new[]
                 {
                     EventTitleTextBox, EventSubtitleTextBox, PeopleFilePathTextBox, UnofficialResultsPathTextBox,
                     OfficialResultsPathTextBox, ResultsPortTextBox, ClockPortTextBox, HttpPortTextBox
                 })
        {
            box.TextChanged += (_, _) => UpdateUnsavedChanges();
        }

        DelayedDisplaySecondsNumericUpDown.ValueChanged += (_, _) => UpdateUnsavedChanges();
        ResultsPollingIntervalNumericUpDown.ValueChanged += (_, _) => UpdateUnsavedChanges();
        FileEncodingComboBox.SelectionChanged += (_, _) => UpdateUnsavedChanges();
    }

    /// <summary>
    /// Shows the unsaved-changes bar when a field or view property differs from what was loaded or saved.
    /// Compares values instead of counting change events: Avalonia raises TextChanged after the fact,
    /// so loading the fields would otherwise look like an edit.
    /// </summary>
    private void UpdateUnsavedChanges()
    {
        if (_loadingSettings)
            return;

        var changed = GetFieldsFingerprint() != _loadedFieldsFingerprint
                      || _allViewPropertyRows.Any(r =>
                          !_loadedPropertyValues.TryGetValue(r, out var loaded) || r.Value != loaded);
        SetHasUnsavedChanges(changed);
    }

    private string GetFieldsFingerprint() => string.Join('\u001f',
        EventTitleTextBox.Text, EventSubtitleTextBox.Text, PeopleFilePathTextBox.Text,
        UnofficialResultsPathTextBox.Text, OfficialResultsPathTextBox.Text,
        ResultsPortTextBox.Text, ClockPortTextBox.Text, HttpPortTextBox.Text,
        FileEncodingComboBox.SelectedIndex.ToString(CultureInfo.InvariantCulture),
        DelayedDisplaySecondsNumericUpDown.Value?.ToString(CultureInfo.InvariantCulture),
        ResultsPollingIntervalNumericUpDown.Value?.ToString(CultureInfo.InvariantCulture));

    private void SetHasUnsavedChanges(bool value) => SaveBar.IsVisible = value;

    private void DiscardChanges_OnClick(object? sender, RoutedEventArgs e)
    {
        LoadSettingsIntoFields(AppConfiguration.Load());
        SyncEventIdentityToKeyValueStore();
    }

    private void RefreshDiscoveredViews(ServerSettings server)
    {
        var root = ViewDiscoveryService.ResolveViewsRoot(server.ViewsDirectory);
        _viewsRootPath = root;

        var discovery = new ViewDiscoveryService(root, keyValueStore: _keyValueStore);
        discovery.DiscoverViews();

        var previousSelection = (LoadedViewsListBox.SelectedItem as ViewListItem)?.Name;

        var views = discovery.DiscoveredViews
            .Where(x => x.IsValid)
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        LoadedViews.Clear();
        LoadedViews.Add(ViewListItem.ForAll(views.Count));
        foreach (var v in views)
            LoadedViews.Add(ViewListItem.ForView(v.Name, v.DisplayName, v.Description));
        ViewCountText.Text = $"{views.Count} loaded";

        _propertyLoadSnapshot = discovery.LastPropertyCatalog.ToDictionary(
            e => e.Key,
            e => e.Sources
                .Select(s => s.PropertiesFilePath)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            StringComparer.Ordinal);

        ApplyViewPropertiesFromCatalog(discovery.LastPropertyCatalog);

        LoadedViewsListBox.SelectedItem =
            LoadedViews.FirstOrDefault(v => previousSelection is not null && v.Name == previousSelection)
            ?? LoadedViews[0];

        ApplyViewPropertyFilter();
        SyncEventIdentityToKeyValueStore();
    }

    private void EventIdentity_TextChanged(object? sender, TextChangedEventArgs e)
    {
        SyncEventIdentityToKeyValueStore();
        UpdateMeetIdentity();
    }

    /// <summary>
    /// Publishes Event Title / Subtitle into the key-value store so race-data
    /// <c>keyValues</c> / <c>viewConfig</c> include <c>meetTitle</c> and <c>eventSubtitle</c>.
    /// </summary>
    private void SyncEventIdentityToKeyValueStore() =>
        EventIdentityConfig.ApplyTo(_keyValueStore, EventTitleTextBox.Text, EventSubtitleTextBox.Text);

    /// <summary>Shows the meet's title and subtitle at the top of the navigation rail.</summary>
    private void UpdateMeetIdentity()
    {
        var title = (EventTitleTextBox.Text ?? string.Empty).Trim();
        var subtitle = (EventSubtitleTextBox.Text ?? string.Empty).Trim();
        MeetTitleTextBlock.Text = title.Length > 0 ? title : "Untitled meet";
        MeetSubtitleTextBlock.Text = subtitle;
        MeetSubtitleTextBlock.IsVisible = subtitle.Length > 0;
    }

    private void ApplyViewPropertiesFromCatalog(IReadOnlyList<DiscoveredViewProperty> catalog)
    {
        foreach (var row in _allViewPropertyRows)
            row.PropertyChanged -= ViewPropertyRow_OnPropertyChanged;

        _allViewPropertyRows.Clear();
        _loadedPropertyValues.Clear();
        foreach (var entry in catalog.OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase))
        {
            var row = new ViewPropertyRow(entry.Key, entry.Value, entry.Type, entry.Sources, entry.Options, entry.Help);
            row.PropertyChanged += ViewPropertyRow_OnPropertyChanged;
            _allViewPropertyRows.Add(row);
            _loadedPropertyValues[row] = row.Value;
        }
    }

    private void ViewPropertyRow_OnPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) =>
        UpdateUnsavedChanges();

    // ===== Views =====

    private void LoadedViewsListBox_OnSelectionChanged(object? sender, SelectionChangedEventArgs e) =>
        ApplyViewPropertyFilter();

    private void ApplyViewPropertyFilter()
    {
        var selected = LoadedViewsListBox.SelectedItem as ViewListItem;
        IEnumerable<ViewPropertyRow> rows = _allViewPropertyRows;

        if (selected is { IsAll: false })
            rows = _allViewPropertyRows.Where(r => PropertyBelongsToView(r, selected.Name));

        ViewProperties.Clear();
        foreach (var row in rows)
            ViewProperties.Add(row);

        PropertiesEmptyText.IsVisible = ViewProperties.Count == 0;
        PropertiesEmptyText.Text = selected is { IsAll: false }
            ? "This view has no properties of its own."
            : "No view properties were found.";

        SelectedViewTitleText.Text = selected?.DisplayName ?? string.Empty;
        SelectedViewDescriptionText.Text = selected?.Description ?? string.Empty;
        SelectedViewDescriptionText.IsVisible = !string.IsNullOrWhiteSpace(selected?.Description);
        RefreshViewUrls();
    }

    private bool PropertyBelongsToView(ViewPropertyRow row, string viewName)
    {
        if (string.IsNullOrEmpty(_viewsRootPath))
            return false;

        var viewPropertiesPath = Path.GetFullPath(Path.Combine(_viewsRootPath, viewName, ViewPropertiesFiles.FileName));
        return row.InitialSources.Any(s =>
            string.Equals(s.PropertiesFilePath, viewPropertiesPath, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The address other computers use to reach this one: the first network address, else localhost.</summary>
    private string GetViewsHost() =>
        NetworkAddresses.FirstOrDefault(a => !a.IsLoopback)?.Address ?? "localhost";

    private string GetViewsPageUrl()
    {
        var port = TryParsePort(HttpPortTextBox.Text, out var p) ? p : AppConfiguration.Load().Server.HttpPort;
        return $"http://{GetViewsHost()}:{port.ToString(CultureInfo.InvariantCulture)}/views";
    }

    private string GetSelectedViewUrl()
    {
        var pageUrl = GetViewsPageUrl();
        return LoadedViewsListBox.SelectedItem is ViewListItem { IsAll: false } view
            ? $"{pageUrl}/{Uri.EscapeDataString(view.Name)}"
            : pageUrl;
    }

    private void RefreshViewUrls()
    {
        ViewsPageUrlTextBlock.Text = GetViewsPageUrl().Replace("http://", string.Empty, StringComparison.Ordinal);
        var host = GetViewsHost();
        ViewsPageHintTextBlock.Text = host == "localhost"
            ? "No network address found. Only this computer can open views."
            : $"Point FinishLynx at {host}";
        SelectedViewUrlText.Text = GetSelectedViewUrl();
    }

    private async void CopyViewUrl_OnClick(object? sender, RoutedEventArgs e)
    {
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
            return;

        await clipboard.SetTextAsync(GetSelectedViewUrl());
        CopyUrlButtonText.Text = "Copied";
        _copiedResetTimer.Stop();
        _copiedResetTimer.Start();
    }

    private async void OpenViewInBrowser_OnClick(object? sender, RoutedEventArgs e)
    {
        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (launcher is null)
            return;

        // This computer's own browser can always use localhost, whichever address FinishLynx uses.
        var url = GetSelectedViewUrl().Replace($"//{GetViewsHost()}:", "//localhost:", StringComparison.Ordinal);
        if (!await launcher.LaunchUriAsync(new Uri(url)))
            await ShowErrorDialogAsync($"Could not open {url} in a browser.");
    }

    // ===== Saving =====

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

            _loadingSettings = true;
            try
            {
                RefreshDiscoveredViews(AppConfiguration.Load().Server);
            }
            finally
            {
                _loadingSettings = false;
            }

            _loadedFieldsFingerprint = GetFieldsFingerprint();
            SetHasUnsavedChanges(false);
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

    // ===== Numeric fields =====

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

    // ===== File pickers =====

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

    // ===== Announcements =====

    private void ForcedAnnouncementApply_OnClick(object? sender, RoutedEventArgs e)
    {
        _announcementOverride.Apply(ForcedAnnouncementTextBox.Text);
        UpdateAnnouncementDisplays();
    }

    private void ForcedAnnouncementClear_OnClick(object? sender, RoutedEventArgs e)
    {
        _announcementOverride.Clear();
        ForcedAnnouncementTextBox.Text = string.Empty;
        UpdateAnnouncementDisplays();
    }

    private void AnnouncementAddFavourite_OnClick(object? sender, RoutedEventArgs e)
    {
        var text = ForcedAnnouncementTextBox.Text ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
            return;

        if (_announcementFavourites.Any(f => string.Equals(f, text, StringComparison.Ordinal)))
            return;

        _announcementFavourites.Add(text);
        PersistAnnouncementFavourites();
        RefreshAnnouncementFavouritesList();
    }

    private void AnnouncementFavourite_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: AnnouncementFavouriteItem item })
            ForcedAnnouncementTextBox.Text = item.Text;
    }

    private void AnnouncementRemoveFavourite_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AnnouncementFavouriteItem item })
            return;

        _announcementFavourites.RemoveAll(f => string.Equals(f, item.Text, StringComparison.Ordinal));
        PersistAnnouncementFavourites();
        RefreshAnnouncementFavouritesList();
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

        RefreshAnnouncementFavouritesList();
    }

    private void RefreshAnnouncementFavouritesList()
    {
        AnnouncementFavourites.Clear();
        foreach (var favourite in _announcementFavourites)
            AnnouncementFavourites.Add(new AnnouncementFavouriteItem(favourite));

        NoFavouritesText.IsVisible = AnnouncementFavourites.Count == 0;
    }

    private void PersistAnnouncementFavourites()
    {
        var settings = AppConfiguration.Load();
        settings.Announcements.Favourites = _announcementFavourites.ToList();
        AppConfiguration.Save(settings);
    }

    /// <summary>Updates the override banner, the "On air now" card and the Live screen's announcement card.</summary>
    private void UpdateAnnouncementDisplays()
    {
        var overrideActive = _announcementOverride.IsActive;
        var finishLynxMessage = _raceStateManager?.GetCurrentRaceState().AnnouncementMessage;
        var onAir = overrideActive ? _announcementOverride.ForcedMessage : finishLynxMessage;
        var hasText = !string.IsNullOrWhiteSpace(onAir);

        OverrideBanner.IsVisible = overrideActive;
        OverrideBannerText.Text = overrideActive ? _announcementOverride.ForcedMessage : string.Empty;

        var sourceText = overrideActive ? "Override" : "From FinishLynx";
        var text = hasText ? onAir!.Trim() : "No announcement";
        var foreground = hasText
            ? (IBrush)this.FindResource("TextStrongBrush")!
            : (IBrush)this.FindResource("TextMutedBrush")!;

        foreach (var (chip, source, body) in new[]
                 {
                     (OnAirChip, OnAirSourceText, OnAirText),
                     (LiveAnnouncementChip, LiveAnnouncementSourceText, LiveAnnouncementText)
                 })
        {
            chip.Classes.Set("warning", overrideActive);
            source.Text = sourceText;
            body.Text = text;
            body.Foreground = foreground;
        }
    }

    // ===== Exit =====

    private async void MainWindow_OnClosing(object? sender, WindowClosingEventArgs e)
    {
        // Already confirmed, or the OS is shutting down and must not be held up.
        if (_readyToClose || e.CloseReason == WindowCloseReason.OSShutdown)
        {
            StopTimers();
            return;
        }

        var serverRunning = _tcpServer is not null;
        var hasUnsavedChanges = SaveBar.IsVisible;
        if (!serverRunning && !hasUnsavedChanges)
        {
            StopTimers();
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

            if (!await ShowConfirmDialogAsync(GetExitWarning(serverRunning, hasUnsavedChanges), "Exit"))
            {
                return;
            }

            IsEnabled = false;
            Title = "WebLynx2 – Shutting down…";
            StopTimers();
            if (serverRunning)
                await StopServicesForExitAsync();
            _readyToClose = true;
        }
        finally
        {
            _closeInProgress = false;
        }

        Close();
    }

    public static string GetExitWarning(bool serverRunning, bool hasUnsavedChanges) =>
        (serverRunning, hasUnsavedChanges) switch
        {
            (true, true) => "The server is running and you have unsaved changes. Exiting will disconnect FinishLynx, stop serving race data to overlays, and discard your changes.\n\nExit anyway?",
            (true, false) => "The server is running. Exiting will disconnect FinishLynx and stop serving race data to overlays.\n\nExit anyway?",
            _ => "You have unsaved changes. Exiting will discard them.\n\nExit anyway?",
        };

    private void ExitButton_OnClick(object? sender, RoutedEventArgs e) => Close();

    /// <summary>Ctrl+Q exits on Windows and Linux. macOS gets Cmd+Q from its standard app menu.</summary>
    private void MainWindow_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (!OperatingSystem.IsMacOS() && e.Key == Key.Q && e.KeyModifiers == KeyModifiers.Control)
        {
            e.Handled = true;
            Close();
        }
    }

    private void StopTimers()
    {
        _raceStateRefreshTimer.Stop();
        _raceClockTimer.Stop();
        _copiedResetTimer.Stop();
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

    // ===== Server =====

    private async void ServerToggleButton_OnClick(object? sender, RoutedEventArgs e)
    {
        ServerToggleButton.IsEnabled = false;
        try
        {
            if (_tcpServer is null)
                await StartServerAsync();
            else
                await StopServerAsync();
        }
        finally
        {
            ServerToggleButton.IsEnabled = true;
        }
    }

    private async Task StartServerAsync()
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
        ApplyHttpStatus(listening: true, httpPort);
        RefreshRaceStateDisplay();
    }

    private async Task StopServerAsync()
    {
        if (_tcpServer is null)
            return;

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
            ApplyHttpStatus(listening: false, port: 0);
            ApplyTcpChannelStatus(TcpChannelKind.Clock, TcpChannelUiStatus.NotListening);
            ApplyTcpChannelStatus(TcpChannelKind.Results, TcpChannelUiStatus.NotListening);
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

    private void SetServerChromeRunning(bool running)
    {
        ServerToggleText.Text = running ? "Stop server" : "Start server";
        ServerToggleButton.Classes.Set("serverStop", running);
        ServerToggleButton.Classes.Set("serverStart", !running);

        ResultsPortTextBox.IsEnabled = !running;
        ClockPortTextBox.IsEnabled = !running;
        HttpPortTextBox.IsEnabled = !running;
        PortsLockedNote.IsVisible = running;
        LiveStoppedNotice.IsVisible = !running;
    }

    // ===== Race display =====

    private void RefreshRaceStateDisplay()
    {
        if (_raceStateManager is null)
        {
            ClearRaceStateDisplay();
            return;
        }

        var race = _raceStateManager.GetCurrentRaceState();
        var delaySeconds = GetDelayedDisplaySeconds();
        var ev = race.Event;

        var raceNumber = ev?.EventNumber?.Trim();
        var hasNumber = !string.IsNullOrEmpty(raceNumber);
        RaceNumberTextBlock.Text = hasNumber ? raceNumber : "–";
        LiveRaceNumberText.Text = raceNumber ?? string.Empty;
        LiveRaceNumberText.IsVisible = hasNumber;

        var title = ev is null
            ? "Waiting for a race"
            : string.IsNullOrWhiteSpace(ev.EventName) ? "Untitled race" : ev.EventName.Trim();
        RaceTitleTextBlock.Text = title;
        ToolTip.SetTip(RaceTitleTextBlock, title);
        LiveRaceTitleText.Text = title;

        var details = FormatRaceDetails(ev, race.Racers.Count);
        RaceSubtitleTextBlock.Text = ev is null
            ? "Connected. Start a race in FinishLynx."
            : JoinNonEmpty(FormatStatus(race.Status), details);
        LiveRaceDetailText.Text = details;
        LiveRaceDetailText.IsVisible = details.Length > 0;

        LiveRaceStatusText.Text = ev is null ? "Waiting" : FormatStatus(race.Status);
        LiveRaceStatusChip.Classes.Set("success", race.Status == RaceStatus.Running);

        RacersNoteText.Text = $"Delayed lap display: {delaySeconds.ToString(CultureInfo.InvariantCulture)} s · Splits are cumulative";

        UpdateLeader(race.Racers);
        UpdateRacerRows(race.Racers, delaySeconds);
        UpdateAnnouncementDisplays();
        RefreshRaceClock();
    }

    private void UpdateLeader(IReadOnlyList<Racer> racers)
    {
        var leader = racers
            .Where(r => r.Place.HasPlaceData)
            .OrderBy(r => r.Place)
            .FirstOrDefault();

        if (leader is null)
        {
            LeaderLapsText.Text = "–";
            LeaderNameText.Text = racers.Count == 0 ? "No racers yet" : "No places yet";
            LeaderDetailText.Text = string.Empty;
            return;
        }

        LeaderLapsText.Text = leader.HasFinished
            ? "Finished"
            : leader.LapsRemaining > 0
                ? $"{FormatLapsRemaining(leader.LapsRemaining)} {(leader.LapsRemaining == 1 ? "lap" : "laps")} to go"
                : "–";
        LeaderNameText.Text = leader.Name;
        LeaderDetailText.Text = JoinNonEmpty($"Lane {leader.Lane.ToString(CultureInfo.InvariantCulture)}", leader.Affiliation);
    }

    private void UpdateRacerRows(IReadOnlyList<Racer> racers, int delaySeconds)
    {
        // Leaders first once FinishLynx sends places; lane order before that.
        var ordered = racers
            .OrderBy(r => r.Place.HasPlaceData ? 0 : 1)
            .ThenBy(r => r.Place)
            .ThenBy(r => r.Lane)
            .ToList();

        // Update rows in place — Clear()+Add every refresh was thrashing Avalonia bindings
        // while the HTTP server also served 100ms race-data polls (original WebLynx has no UI grid).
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

        RacersEmptyText.IsVisible = RaceRacers.Count == 0;
    }

    private void RefreshRaceClock()
    {
        var time = _raceStateManager?.GetCurrentRaceState().CurrentTime;
        RaceClockTextBlock.Text = FormatClock(time);
        RaceClockTextBlock.Foreground = time is null
            ? (IBrush)this.FindResource("BarMutedTextBrush")!
            : Brushes.White;
    }

    private void ClearRaceStateDisplay()
    {
        var running = _tcpServer is not null;

        RaceNumberTextBlock.Text = "–";
        LiveRaceNumberText.IsVisible = false;
        RaceTitleTextBlock.Text = running ? "Waiting for a race" : "No race yet";
        ToolTip.SetTip(RaceTitleTextBlock, null);
        LiveRaceTitleText.Text = RaceTitleTextBlock.Text;
        RaceSubtitleTextBlock.Text = running
            ? "Waiting for race data from FinishLynx"
            : "Start the server to receive races from FinishLynx";
        LiveRaceDetailText.Text = string.Empty;
        LiveRaceDetailText.IsVisible = false;
        LiveRaceStatusText.Text = running ? "Waiting" : "No feed";
        LiveRaceStatusChip.Classes.Set("success", false);

        LeaderLapsText.Text = "–";
        LeaderNameText.Text = "No racers yet";
        LeaderDetailText.Text = string.Empty;

        RacersNoteText.Text = string.Empty;
        RaceRacers.Clear();
        RacersEmptyText.IsVisible = true;
        RacersEmptyText.Text = running ? "No racers yet." : "Start the server to see racers.";

        RefreshRaceClock();
        UpdateAnnouncementDisplays();
    }

    private static string FormatStatus(RaceStatus status) => status switch
    {
        RaceStatus.NotStarted => "Not started",
        RaceStatus.Running => "Running",
        RaceStatus.Finished => "Finished",
        _ => status.ToString()
    };

    private static string FormatRaceDetails(RaceEvent? ev, int racerCount)
    {
        if (ev is null)
            return string.Empty;

        return JoinNonEmpty(
            ev.HeatNumber > 0 ? $"Heat {ev.HeatNumber.ToString(CultureInfo.InvariantCulture)}" : string.Empty,
            ev.RoundNumber > 0 ? $"Round {ev.RoundNumber.ToString(CultureInfo.InvariantCulture)}" : string.Empty,
            racerCount > 0 ? $"{racerCount.ToString(CultureInfo.InvariantCulture)} {(racerCount == 1 ? "skater" : "skaters")}" : string.Empty);
    }

    private static string JoinNonEmpty(params string?[] parts) =>
        string.Join(" · ", parts.Where(p => !string.IsNullOrWhiteSpace(p)));

    /// <summary>The band's clock: minutes, seconds and tenths, like a scoreboard.</summary>
    private static string FormatClock(TimeSpan? time)
    {
        if (time is null)
            return "0:00.0";

        var t = time.Value.Duration();
        var tenths = (int)(t.Milliseconds / 100);
        var minutes = (int)t.TotalMinutes;
        return string.Create(CultureInfo.InvariantCulture, $"{minutes}:{t.Seconds:00}.{tenths}");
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

    private static string FormatLapsRemaining(decimal lapsRemaining) =>
        lapsRemaining == 0 ? string.Empty : lapsRemaining.ToString("0.##", CultureInfo.InvariantCulture);

    // ===== Channel status =====

    private void OnTcpChannelStatusFromBackground(TcpChannelKind kind, TcpChannelUiStatus status)
    {
        if (Dispatcher.UIThread.CheckAccess())
            ApplyTcpChannelStatus(kind, status);
        else
            Dispatcher.UIThread.Post(() => ApplyTcpChannelStatus(kind, status));
    }

    private void ApplyTcpChannelStatus(TcpChannelKind kind, TcpChannelUiStatus status)
    {
        var (card, dot, label, name) = kind == TcpChannelKind.Clock
            ? (ClockChannelCard, ClockChannelDot, ClockChannelLabel, "FinishLynx running time")
            : (ResultsChannelCard, ResultsChannelDot, ResultsChannelLabel, "FinishLynx live results");

        var (text, brushKey) = status switch
        {
            TcpChannelUiStatus.Connected => ("Connected", "SuccessDotBrush"),
            TcpChannelUiStatus.Listening => ("Waiting", "WarningDotBrush"),
            _ => ("Stopped", "OffDotBrush")
        };

        SetChannel(card, dot, label, name, text, brushKey, live: status == TcpChannelUiStatus.Connected);
    }

    private void ApplyHttpStatus(bool listening, int port)
    {
        SetChannel(
            WebChannelCard,
            WebChannelDot,
            WebChannelLabel,
            "Web server for views",
            listening ? $"Serving :{port.ToString(CultureInfo.InvariantCulture)}" : "Stopped",
            listening ? "SuccessDotBrush" : "OffDotBrush",
            live: listening);
    }

    private void SetChannel(Border card, Ellipse dot, TextBlock label, string name, string text, string brushKey, bool live)
    {
        label.Text = text;
        if (this.TryFindResource(brushKey, out var res) && res is IBrush brush)
            dot.Fill = brush;
        dot.Classes.Set("live", live);
        if (!live)
            dot.Opacity = 1;

        // The tooltip keeps the status when the band is too narrow to show its words.
        ToolTip.SetTip(card, $"{name}: {text}");
    }

    private void ApplyChannelLabelVisibility(double bandWidth)
    {
        var show = bandWidth >= ChannelLabelMinBandWidth;
        ClockChannelLabel.IsVisible = show;
        ResultsChannelLabel.IsVisible = show;
        WebChannelLabel.IsVisible = show;
    }

    // ===== Helpers =====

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
