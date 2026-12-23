namespace SubControlMAUI.ViewModels;

using CommunityToolkit.Maui.Extensions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;

using Microsoft.Extensions.Logging;

using SubConsole.Models;
using SubControlMAUI.Messages;
using SubControlMAUI.Models;
using SubControlMAUI.Pages;
using SubControlMAUI.Popups;
using SubControlMAUI.Services;
using System.Text.Json;

public partial class MainViewModel : BaseViewModel
{
    // -------------------------------------------------------------------------
    // Services
    // -------------------------------------------------------------------------

    private readonly SQLiteService _sqliteService;
    private readonly IAlertService _alertService;
    private readonly INavigationService _navigationService;
    private readonly ILogger<MainViewModel> _loggerService;
    private readonly IMessenger _messengerService;
    private readonly TcpSocketService _tcpService;
    private readonly RotatorViewModel _rotatorViewModel;
    private readonly SshService _sshService;
    private readonly IServiceProvider _serviceProvider;

    /// <summary>
    /// Handles all TCP request/response and push-confirm logic for this ViewModel.
    /// Each ViewModel gets its own instance (registered as Transient in DI) so
    /// their one-slot pending state never collides.
    /// </summary>
    private readonly CommandDispatcherService _dispatcher;

    public ApplicationStateService AppState { get; }

    // -------------------------------------------------------------------------
    // Protocol constants
    // -------------------------------------------------------------------------

    private static string SerialFeature => nameof(MainViewModel);
    private static string CameraFeature => nameof(MainViewModel) + "CAMERA";
    private static string SystemFeature => nameof(MainViewModel) + "SYSTEM";
    private static string RotatorFeature => Feature.RotatorName;

    private const string TomFlirPort = "TOM FLIR";

    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    private const int MtxRtspPort = 8554;
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    // Keys identifying the four switchable features
    private const string KeyVideo = "Video";
    private const string KeyRotator = "Rotator";
    private const string KeySlider = "Slider";
    private const string KeyClaw = "Claw";

    // -------------------------------------------------------------------------
    // Observable properties
    // -------------------------------------------------------------------------

    [ObservableProperty]
    public partial bool IsConnected { get; set; } = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotSystemEnabled))]
    [NotifyPropertyChangedFor(nameof(CanEnableSystem))]
    [NotifyPropertyChangedFor(nameof(CanDisableSystem))]
    [NotifyPropertyChangedFor(nameof(SystemToggleButtonImage))]
    public partial bool IsSystemEnabled { get; set; } = false;

    public bool IsNotSystemEnabled => !IsSystemEnabled;
    public bool CanEnableSystem => AppState.IsConnected && !IsSystemEnabled;
    public bool CanDisableSystem => AppState.IsConnected && IsSystemEnabled;

    [ObservableProperty]
    public partial double ButtonSize { get; set; }

    [ObservableProperty]
    public partial double LayoutSpacing { get; set; }

    [ObservableProperty]
    public partial string StatusText { get; set; } = "Disconnected";

    [ObservableProperty]
    public partial bool IsDarkTheme { get; set; } = false;

    [ObservableProperty]
    public partial Color VideoStatusColor { get; set; }

    [ObservableProperty]
    public partial Color SliderStatusColor { get; set; }

    [ObservableProperty]
    public partial Color ClawStatusColor { get; set; }

    [ObservableProperty]
    public partial Color RotatorStatusColor { get; set; }

    [ObservableProperty]
    public partial string ServerVersion { get; set; } = string.Empty;

    // -------------------------------------------------------------------------
    // Power / Enable switch properties
    //
    // The switches bind two-way to these. The setter is the user's request;
    // the getter is the real state. If an operation fails, RefreshFeatureState()
    // raises PropertyChanged, the getter returns the unchanged value, and the
    // switch snaps back.
    // -------------------------------------------------------------------------

    // Power state is client-side only until the power feature is implemented.
    private readonly HashSet<string> _powered = new();
    private bool IsPowered(string key) => _powered.Contains(key);

    public bool IsVideoPowerOn
    {
        get => IsPowered(KeyVideo);
        set => _ = RequestPowerAsync(KeyVideo, value);
    }
    public bool IsRotatorPowerOn
    {
        get => IsPowered(KeyRotator);
        set => _ = RequestPowerAsync(KeyRotator, value);
    }
    public bool IsSliderPowerOn
    {
        get => IsPowered(KeySlider);
        set => _ = RequestPowerAsync(KeySlider, value);
    }
    public bool IsClawPowerOn
    {
        get => IsPowered(KeyClaw);
        set => _ = RequestPowerAsync(KeyClaw, value);
    }

    // These also drive the navigation buttons' IsEnabled (one-way)
    public bool IsVideoEnabled
    {
        get => AppState.IsVideoEnabled;
        set => _ = RequestEnableAsync(KeyVideo, value);
    }
    public bool IsRotatorEnabled
    {
        get => AppState.IsRotatorEnabled;
        set => _ = RequestEnableAsync(KeyRotator, value);
    }
    public bool IsSliderEnabled
    {
        get => AppState.IsSliderEnabled;
        set => _ = RequestEnableAsync(KeySlider, value);
    }
    public bool IsClawEnabled
    {
        get => AppState.IsClawEnabled;
        set => _ = RequestEnableAsync(KeyClaw, value);
    }

    // Power switch usable: connected and fitted
    public bool CanPowerVideo => CanPowerKey(KeyVideo);
    public bool CanPowerRotator => CanPowerKey(KeyRotator);
    public bool CanPowerSlider => CanPowerKey(KeySlider);
    public bool CanPowerClaw => CanPowerKey(KeyClaw);

    // Enable switch usable: as above and powered on
    public bool CanEnableVideo => CanEnableKey(KeyVideo);
    public bool CanEnableRotator => CanEnableKey(KeyRotator);
    public bool CanEnableSlider => CanEnableKey(KeySlider);
    public bool CanEnableClaw => CanEnableKey(KeyClaw);

    private bool IsFeatureFitted(string name) =>
        AppState.GetFeatureByName(name)?.IsFitted == true;

    private bool IsKeyFitted(string key) => key switch
    {
        KeyVideo => IsFeatureFitted(Feature.TOMInput) && IsFeatureFitted(Feature.TOMOutput),
        KeyRotator => IsFeatureFitted(Feature.RotatorName),
        KeySlider => IsFeatureFitted(Feature.SliderName),
        KeyClaw => IsFeatureFitted(Feature.ClawName),
        _ => false
    };

    private bool IsKeyEnabled(string key) => key switch
    {
        KeyVideo => AppState.IsVideoEnabled,
        KeyRotator => AppState.IsRotatorEnabled,
        KeySlider => AppState.IsSliderEnabled,
        KeyClaw => AppState.IsClawEnabled,
        _ => false
    };

    private bool CanPowerKey(string key) => AppState.IsConnected && IsKeyFitted(key);
    private bool CanEnableKey(string key) => CanPowerKey(key) && IsPowered(key);

    // -------------------------------------------------------------------------
    // Status colour map
    // -------------------------------------------------------------------------

    public enum Status { Unknown, CommOpen, CommClosed, Enabled, Disabled }

    private readonly Dictionary<Status, Color> _statusColours = new()
    {
        [Status.CommOpen] = Colors.Orange,
        [Status.CommClosed] = Colors.Red,
        [Status.Enabled] = Colors.Green,
        [Status.Disabled] = Colors.Orange,
        [Status.Unknown] = Colors.Gray,
    };

    // -------------------------------------------------------------------------
    // Button image helpers
    // -------------------------------------------------------------------------

    private static string ThemePrefix =>
        Application.Current?.RequestedTheme == AppTheme.Dark ? "dark" : "light";

    public string SystemToggleButtonImage =>
        $"{ThemePrefix}_{(IsSystemEnabled ? "on" : "off")}_button.png";

    // -------------------------------------------------------------------------
    // Progress popup (shows StatusText history while a feature is being enabled)
    // -------------------------------------------------------------------------

    private ProgressPopup? _progressPopup;

    // Every StatusText change is mirrored into the popup while one is active
    partial void OnStatusTextChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            _progressPopup?.AddMessage(value);
    }

    private async Task<bool> RunWithProgressAsync(string title, Func<Task<bool>> action)
    {
        var popup = new ProgressPopup(title);
        _progressPopup = popup;

        // ShowPopupAsync only completes when the popup closes, so don't await it
        _ = Shell.Current.CurrentPage.ShowPopupAsync(popup);
        await Task.WhenAny(popup.WhenOpened, Task.Delay(TimeSpan.FromSeconds(2)));

        bool ok;
        try
        {
            ok = await action();
        }
        catch (Exception ex)
        {
            _loggerService.LogError(ex, "{Title} threw", title);
            StatusText = $"Error: {ex.Message}";
            ok = false;
        }

        if (!ok)
            StatusText = $"{title} failed";

        _progressPopup = null;

        try
        {
            if (ok)
                await popup.CloseAsync();   // success: close automatically
            else
                popup.ShowFailed();         // failure: stay open with a Close button
        }
        catch (Exception ex)
        {
            _loggerService.LogWarning(ex, "Progress popup could not be updated");
        }

        return ok;
    }

    // -------------------------------------------------------------------------
    // Constructor
    // -------------------------------------------------------------------------

    public MainViewModel(
        SQLiteService sqliteService,
        IAlertService alertService,
        IMessenger messengerService,
        CommandDispatcherService dispatcher,
        ILogger<MainViewModel> loggerService,
        INavigationService navigationService,
        ApplicationStateService applicationStateService,
        TcpSocketService tcpService,
        RotatorViewModel rotatorViewModel,
        SshService sshService,
        IServiceProvider serviceProvider)
    {
        Title = "Main Menu";
        _sqliteService = sqliteService;
        _alertService = alertService;
        _messengerService = messengerService;
        _dispatcher = dispatcher;
        _dispatcher.Owner = nameof(MainViewModel);
        _loggerService = loggerService;
        _navigationService = navigationService;
        AppState = applicationStateService;
        _tcpService = tcpService;
        _rotatorViewModel = rotatorViewModel;
        _sshService = sshService;
        _serviceProvider = serviceProvider;

        VideoStatusColor = _statusColours[Status.Unknown];
        RotatorStatusColor = _statusColours[Status.Unknown];
        SliderStatusColor = _statusColours[Status.Unknown];
        ClawStatusColor = _statusColours[Status.Unknown];

        RegisterMessages();

        AppState.PropertyChanged += (_, e) =>
        {
            switch (e.PropertyName)
            {
                case nameof(AppState.IsConnected):
                    OnPropertyChanged(nameof(CanEnableSystem));
                    OnPropertyChanged(nameof(CanDisableSystem));
                    IsConnected = AppState.IsConnected;
                    RefreshFeatureState();
                    break;

                case nameof(AppState.IsVideoEnabled):
                case nameof(AppState.IsRotatorEnabled):
                case nameof(AppState.IsSliderEnabled):
                case nameof(AppState.IsClawEnabled):
                    RefreshFeatureState();
                    break;
            }
        };

        App.ThemeChanged += () => OnPropertyChanged(nameof(SystemToggleButtonImage));
    }

    // -------------------------------------------------------------------------
    // Message registration
    // -------------------------------------------------------------------------

    private void RegisterMessages()
    {
        _messengerService.Register<TcpDataReceivedMessage>(this, (_, msg) =>
        {
            // Route every incoming message through the dispatcher.
            _dispatcher.HandleIncoming(
                msg.Value.Function,
                msg.Value.Command,
                msg.Value.Data);
        });

        _messengerService.Register<TcpStatusMessage>(this, (_, msg) =>
            MainThread.BeginInvokeOnMainThread(() => StatusText = msg.Value));

        _messengerService.Register<TcpErrorMessage>(this, (_, msg) =>
        {
            _loggerService.LogError("TcpErrorMessage: {Message}", msg.Value.Message);
            MainThread.BeginInvokeOnMainThread(() => StatusText = msg.Value.Message);
        });

        _messengerService.Register<TcpAckTimeoutMessage>(this, (_, msg) =>
            MainThread.BeginInvokeOnMainThread(
                () => StatusText = $"No response to: {msg.Command}"));

        _messengerService.Register<TcpNackMessage>(this, (_, msg) =>
            MainThread.BeginInvokeOnMainThread(
                () => StatusText = $"Server rejected '{msg.Command}': {msg.Reason}"));

        _messengerService.Register<TcpIsConnected>(this, (_, msg) =>
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                IsConnected = msg.Value;
                if (!msg.Value)
                    ResetClientState();
            });
        });

        _messengerService.Register<FeatureUpdateMessage>(this, (_, _) => RefreshFeatureState());
    }

    // -------------------------------------------------------------------------
    // Connect / Disconnect
    // -------------------------------------------------------------------------

    [RelayCommand]
    private async Task Connect()
    {
        IsBusy = true;
        try
        {
            string host = _sqliteService.Config.IPAddress;
            int port = int.Parse(_sqliteService.Config.Port);

            StatusText = $"Testing Connection to {host} : {port}...";

            var (reachable, detail) = await NetworkChecks.TcpConnectAsync(host, port, TimeSpan.FromSeconds(2));
            if (!reachable)
            {
                StatusText = $"{host} : {port} not reachable ({detail})";
                return;
            }

            await _tcpService.StartAsync(host, port);

            if (!AppState.IsConnected)
            {
                StatusText = "Connection failed";
                return;
            }

            StatusText = "Querying system version...";
            await QueryServerVersionAsync();

            StatusText = "Querying system features...";
            var serialFunctions = await QuerySerialRegisteredAsync();

            foreach (var feature in AppState.Features.ToList())
            {
                feature.IsFitted = serialFunctions.Contains(feature.Name);
                feature.IsCommPortOpen = false;
                feature.IsEnabled = false;
                AppState.UpdateFeature(feature);
            }

            RefreshFeatureState();
            StatusText = "Connected";
        }
        catch (Exception ex)
        {
            StatusText = $"Error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task Disconnect()
    {
        IsBusy = true;
        try
        {
            // Power down video first (best-effort) while the connection is still up
            var tomInput = AppState.GetFeatureByName(Feature.TOMInput);
            if (tomInput?.IsFitted == true && tomInput.IsEnabled)
            {
                StatusText = "Disabling video...";
                await DisableVideo();

                if (!AppState.SysemTesting)
                    await CloseFeatureCommPort(TomFlirPort);
            }

            // Close every open comm port on the server
            foreach (var feature in AppState.Features.ToList().Where(f => f.IsCommPortOpen))
            {
                StatusText = $"Closing {feature.Name}...";
                await CloseFeatureCommPort(feature.Name);
            }

            await _tcpService.StopAsync();

            ResetClientState();
            StatusText = "Disconnected";
        }
        finally
        {
            RefreshFeatureState();
            IsBusy = false;
        }
    }

    // -------------------------------------------------------------------------
    // ToggleSystem (Pi shutdown)
    // -------------------------------------------------------------------------

    [RelayCommand]
    private async Task ToggleSystem()
    {
        if (AppState.IsNotConnected) return;

        IsBusy = true;
        try
        {
            if (!_sshService.IsConnected)
            {
                await _sshService.ConnectAsync(
                    host: _sqliteService.Config.IPAddress,
                    username: _sqliteService.Config.PiUserName,
                    password: _sqliteService.Config.PiPassword);
            }

            if (_sshService.IsConnected)
            {
                await _sshService.ShutdownAsync(_sqliteService.Config.PiPassword);

                // The Pi is going down, so drop the TCP link and reset the UI
                // without trying to close ports on the server.
                await _tcpService.StopAsync();
                ResetClientState();

                StatusText = "Shutdown command sent.";
            }
            else
            {
                StatusText = $"Unable to connect to {_sqliteService.Config.IPAddress}.";
            }
        }
        catch (Exception ex)
        {
            _loggerService.LogError(ex, "Shutdown command failed");
            StatusText = $"Unable to shut down {ex.Message}.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    // -------------------------------------------------------------------------
    // Power switch (placeholder until the power feature is implemented)
    // -------------------------------------------------------------------------

    // TODO: implement real power control. Returning true keeps the UI flow working.
    private Task<bool> PowerOnFeatureAsync(string key) => Task.FromResult(true);
    private Task<bool> PowerOffFeatureAsync(string key) => Task.FromResult(true);

    private async Task RequestPowerAsync(string key, bool on)
    {
        if (IsPowered(key) == on) return;                    // binding echo
        if (IsBusy || !CanPowerKey(key))
        {
            RefreshFeatureState();                           // snap the switch back
            return;
        }

        IsBusy = true;
        try
        {
            if (on)
            {
                if (!await PowerOnFeatureAsync(key))
                {
                    StatusText = $"{key} power on failed";
                    return;
                }

                _powered.Add(key);
                StatusText = $"{key} power on";
            }
            else
            {
                // Power off implies disable first
                if (IsKeyEnabled(key))
                    await DisableFeatureAsync(key);

                if (!await PowerOffFeatureAsync(key))
                {
                    StatusText = $"{key} power off failed";
                    return;
                }

                _powered.Remove(key);
                StatusText = $"{key} power off";
            }
        }
        catch (Exception ex)
        {
            _loggerService.LogError(ex, "Power change failed for {Key}", key);
            StatusText = $"{key} power error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshFeatureState();
        }
    }

    // -------------------------------------------------------------------------
    // Enable switch
    // -------------------------------------------------------------------------

    private async Task RequestEnableAsync(string key, bool on)
    {
        if (IsKeyEnabled(key) == on) return;                 // binding echo
        if (IsBusy || !CanEnableKey(key))
        {
            RefreshFeatureState();                           // snap the switch back
            return;
        }

        IsBusy = true;
        try
        {
            if (on)
                await RunWithProgressAsync($"Enabling {key}", () => EnableFeatureAsync(key));
            else
                await DisableFeatureAsync(key);
        }
        catch (Exception ex)
        {
            _loggerService.LogError(ex, "Enable change failed for {Key}", key);
            StatusText = $"{key} error: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            RefreshFeatureState();
        }
    }

    private Task<bool> EnableFeatureAsync(string key) => key switch
    {
        KeyVideo => EnableVideoFeatureAsync(),
        KeyRotator => EnableSingleAsync(Feature.RotatorName, KeyRotator, EnableRotator, AppState.SetRotatorEnabled),
        KeySlider => EnableSingleAsync(Feature.SliderName, KeySlider, EnableSlider, AppState.SetSliderEnabled),
        KeyClaw => EnableSingleAsync(Feature.ClawName, KeyClaw, EnableClaw, AppState.SetClawEnabled),
        _ => Task.FromResult(false)
    };

    private Task DisableFeatureAsync(string key) => key switch
    {
        KeyVideo => DisableVideoFeatureAsync(),
        KeyRotator => DisableSingleAsync(Feature.RotatorName, KeyRotator, DisableRotator, AppState.SetRotatorEnabled),
        KeySlider => DisableSingleAsync(Feature.SliderName, KeySlider, DisableSlider, AppState.SetSliderEnabled),
        KeyClaw => DisableSingleAsync(Feature.ClawName, KeyClaw, DisableClaw, AppState.SetClawEnabled),
        _ => Task.CompletedTask
    };

    // ----- Helpers shared by all features -----

    private async Task<bool> EnsurePortOpenAsync(Feature feature)
    {
        if (feature.IsCommPortOpen) return true;
        if (!await OpenFeatureCommPort(feature.Name)) return false;

        feature.IsCommPortOpen = true;
        AppState.UpdateFeature(feature);
        return true;
    }

    // ----- Rotator / Slider / Claw (single comm port) -----

    private async Task<bool> EnableSingleAsync(
        string featureName, string label, Func<Task<bool>> powerOnAction, Action<bool> setAppEnabled)
    {
        var feature = AppState.GetFeatureByName(featureName);
        if (feature is null || !feature.IsFitted)
        {
            StatusText = $"{label} is not fitted";
            return false;
        }

        if (!await EnsurePortOpenAsync(feature))
            return false;

        StatusText = $"Enabling {label}...";
        if (!await powerOnAction())
        {
            // Roll back so the switch returns to off with the port closed
            await CloseFeatureCommPort(featureName);
            feature.IsCommPortOpen = false;
            AppState.UpdateFeature(feature);
            return false;
        }

        feature.IsEnabled = true;
        AppState.UpdateFeature(feature);
        setAppEnabled(true);
        StatusText = $"{label} enabled";
        return true;
    }

    private async Task DisableSingleAsync(
        string featureName, string label, Func<Task<bool>> powerOffAction, Action<bool> setAppEnabled)
    {
        var feature = AppState.GetFeatureByName(featureName);
        if (feature is null) return;

        StatusText = $"Disabling {label}...";
        await powerOffAction();                       // best-effort
        await CloseFeatureCommPort(featureName);      // best-effort

        feature.IsEnabled = false;
        feature.IsCommPortOpen = false;
        AppState.UpdateFeature(feature);
        setAppEnabled(false);
        StatusText = $"{label} disabled";
    }

    // ----- Video (TOM Input + TOM Output + FLIR control port) -----

    private async Task<bool> EnableVideoFeatureAsync()
    {
        var tomInput = AppState.GetFeatureByName(Feature.TOMInput);
        var tomOutput = AppState.GetFeatureByName(Feature.TOMOutput);
        if (tomInput is null || !tomInput.IsFitted || tomOutput is null || !tomOutput.IsFitted)
        {
            StatusText = "TOM Input/Output is not fitted";
            return false;
        }

        if (!await EnsurePortOpenAsync(tomInput))
            return false;

        if (!await EnsurePortOpenAsync(tomOutput))
        {
            await CloseFeatureCommPort(Feature.TOMInput);
            SetTomState(portsOpen: false, enabled: false);
            return false;
        }

        SetTomState(portsOpen: true, enabled: false);

        if (!await EnableVideo())                     // sets StatusText on failure
        {
            await CloseTomPortsAsync(includeFlir: true);
            return false;
        }

        SetTomState(portsOpen: true, enabled: true);
        StatusText = "Video enabled";
        return true;
    }

    private async Task DisableVideoFeatureAsync()
    {
        StatusText = "Disabling video...";
        await DisableVideo();                         // best-effort
        await CloseTomPortsAsync(includeFlir: true);
        StatusText = "Video disabled";
    }

    private async Task CloseTomPortsAsync(bool includeFlir)
    {
        if (includeFlir && !AppState.SysemTesting)
            await CloseFeatureCommPort(TomFlirPort);

        await CloseFeatureCommPort(Feature.TOMOutput);
        await CloseFeatureCommPort(Feature.TOMInput);
        SetTomState(portsOpen: false, enabled: false);
    }

    private void SetTomState(bool portsOpen, bool enabled)
    {
        foreach (var name in new[] { Feature.TOMInput, Feature.TOMOutput })
        {
            var f = AppState.GetFeatureByName(name);
            if (f is null) continue;

            f.IsCommPortOpen = portsOpen;
            f.IsEnabled = enabled && name == Feature.TOMInput;
            AppState.UpdateFeature(f);
        }

        AppState.SetVideoCommPortOpen(portsOpen);
        AppState.SetVideoEnabled(enabled);
    }

    // -------------------------------------------------------------------------
    // Navigation commands
    // -------------------------------------------------------------------------

    [RelayCommand]
    private async Task Video()
    {
        if (AppState.IsNotConnected) return;

        // Already open? Bring it to the front before doing any network work
        var existingWindow = Application.Current?.Windows
            .FirstOrDefault(w => w.Page is PeriscopePage ||
                                 (w.Page is NavigationPage nav && nav.CurrentPage is PeriscopePage));

        if (existingWindow is not null)
        {
            Application.Current?.ActivateWindow(existingWindow);
            return;
        }

        IsBusy = true;
        try
        {
            // Streams were set up in EnableVideo, but can drop afterwards
            // (camera unplugged, MediaMTX restarted). This is one quick round-trip.
            StatusText = "Checking video streams...";
            var (usb, flir) = await ProbeStreamsAsync();

            if (!usb.IsPresent || !flir.IsPresent)
            {
                StatusText = $"Video streams unavailable (USB: {usb.Detail}, FLIR: {flir.Detail})";
                return;
            }

            StatusText = string.Empty;

            var periscopePage = _serviceProvider.GetRequiredService<PeriscopePage>();
            var periscopeWindow = new Window(periscopePage)
            {
                Width = 1450,
                Height = 750
            };

            Application.Current?.OpenWindow(periscopeWindow);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static bool IsSuccessResponse(string? response)
    {
        if (response is null) return false;
        try
        {
            using var doc = JsonDocument.Parse(response);
            return doc.RootElement.TryGetProperty("ok", out var prop)
                   && prop.GetBoolean();
        }
        catch
        {
            return false;
        }
    }

    [RelayCommand]
    private void Rotator()
    {
        _rotatorViewModel.UpdateRotatorSettings();

        // 1. Check if a window hosting RotatorPage is already open
        var existingWindow = Application.Current?.Windows
            .FirstOrDefault(w => w.Page is RotatorPage ||
                                 (w.Page is NavigationPage nav && nav.CurrentPage is RotatorPage));

        // 2. If it exists, bring it to the front and exit
        if (existingWindow is not null)
        {
            Application.Current?.ActivateWindow(existingWindow);
            return;
        }

        // 3. Otherwise, create and open a new window
        var rotatorPage = _serviceProvider.GetRequiredService<RotatorPage>();
        var rotatorWindow = new Window(rotatorPage)
        {
            Width = 1450,
            Height = 750
        };

        Application.Current?.OpenWindow(rotatorWindow);
    }

    [RelayCommand]
    private void Slider()
    {
        var existingWindow = Application.Current?.Windows
            .FirstOrDefault(w => w.Page is SliderPage ||
                                 (w.Page is NavigationPage nav && nav.CurrentPage is SliderPage));

        if (existingWindow is not null)
        {
            Application.Current?.ActivateWindow(existingWindow);
            return;
        }

        var sliderPage = _serviceProvider.GetRequiredService<SliderPage>();
        var sliderWindow = new Window(sliderPage)
        {
            Width = 1450,
            Height = 750
        };

        Application.Current?.OpenWindow(sliderWindow);
    }

    [RelayCommand]
    private void Claw()
    {
        var existingWindow = Application.Current?.Windows
            .FirstOrDefault(w => w.Page is ClawPage ||
                                 (w.Page is NavigationPage nav && nav.CurrentPage is ClawPage));

        if (existingWindow is not null)
        {
            Application.Current?.ActivateWindow(existingWindow);
            return;
        }

        var clawPage = _serviceProvider.GetRequiredService<ClawPage>();
        var clawWindow = new Window(clawPage)
        {
            Width = 1450,
            Height = 750
        };

        Application.Current?.OpenWindow(clawWindow);
    }

    [RelayCommand]
    private async Task Settings()
    {
        var popup = new PasswordPopup();
        await Shell.Current.CurrentPage.ShowPopupAsync(popup);

        if (popup.EnteredPassword is null) { StatusText = string.Empty; return; }

        if (popup.EnteredPassword.Equals(string.Empty))
        {
            StatusText = "Incorrect settings password entered";
            return;
        }

        if (popup.EnteredPassword.Equals(AppState.ConfigScreenPassword))
        {
            StatusText = string.Empty;
            await Shell.Current.GoToAsync(nameof(ConfigMenuPage));
        }
        else
        {
            StatusText = "Incorrect settings password entered";
        }
    }

    [RelayCommand]
    private void ToggleTheme(bool value)
    {
        IsDarkTheme = value;
        Application.Current!.UserAppTheme = value ? AppTheme.Dark : AppTheme.Light;
    }

    // -------------------------------------------------------------------------
    // Initialisation helpers
    // -------------------------------------------------------------------------

    public async Task ButtonLoaded()
    {
        if (_sqliteService.ConfigLoadedError)
        {
            await _alertService.ShowAlertAsync(
                "Error",
                $"Failed To Load Configuration File, Failed To Load Default Settings, {_sqliteService.LastError}",
                "OK");
            return;
        }

        if (_sqliteService.DefaultsLoaded)
        {
            await _alertService.ShowAlertAsync(
                "Warning",
                "Failed To Load Configuration File, Restoring Default Settings",
                "OK");
            _sqliteService.DefaultsLoaded = false;
        }
    }

    public async Task GetConfig()
    {
        if (!await _sqliteService.GetConfigAsync())
        {
            if (await _sqliteService.SetDefaultConfig())
            {
                _sqliteService.DefaultsLoaded = true;
                StatusText = "Default Settings Loaded";
            }
        }
        else
        {
            AppState.SnapShotPath = _sqliteService.Config.SnapShotPath;
            AppState.ConfigScreenPassword = _sqliteService.Config.ConfigScreenPassword;
            Models.Rotator.MinRotatorValue = _sqliteService.Config.MinRotatorValue;
            Models.Rotator.MaxRotatorValue = _sqliteService.Config.MaxRotatorValue;
            Models.Rotator.AdjustValue = _sqliteService.Config.AdjustValue;
            Models.RaspberryPi.UserName = _sqliteService.Config.PiUserName;
            Models.RaspberryPi.Password = _sqliteService.Config.PiPassword;
        }
    }

    // -------------------------------------------------------------------------
    // Feature comm-port helpers (thin wrappers around dispatcher)
    // -------------------------------------------------------------------------

    private async Task<bool> OpenFeatureCommPort(string featureName)
    {
        StatusText = $"Opening {featureName}...";

        bool ok = await _dispatcher.SendAndWaitAsync(
            SerialFeature, "OPEN", featureName, _timeout) is not null;

        StatusText = ok
            ? $"{featureName} comm port opened"
            : $"{featureName} comm port open failed";

        return ok;
    }

    private async Task<bool> CloseFeatureCommPort(string featureName)
    {
        StatusText = $"Closing {featureName}...";

        bool ok = await _dispatcher.SendAndWaitAsync(
            SerialFeature, "CLOSE", featureName, _timeout) is not null;

        StatusText = ok
            ? $"{featureName} comm port closed"
            : $"{featureName} comm port close failed";

        return ok;
    }

    // -------------------------------------------------------------------------
    // Domain-level enable / disable helpers
    // -------------------------------------------------------------------------

    private async Task<bool> EnableVideo()
    {
        StatusText = "Checking FFmpeg...";
        if (await _dispatcher.SendAndWaitAsync(CameraFeature, "CHECK FFMPEG", "", _timeout) is null)
        {
            StatusText = "Enable failed — FFmpeg not available";
            return false;
        }

        StatusText = "Checking MediaMTX...";
        if (await _dispatcher.SendAndWaitAsync(CameraFeature, "CHECK MTX VERSION", "", _timeout) is null)
        {
            StatusText = "Enable failed — MediaMTX not available";
            return false;
        }

        if (!AppState.SysemTesting)
        {
            StatusText = "Enabling Video System...";
            // TOM power-on: send on "TOM Input", wait for push on "TOM Output"
            if (await _dispatcher.SendAndWaitForPushAsync(
                    Feature.TOMInput, "WRITE TEXT", TOMCommands.TurnOnAllSystemsCommand,
                    Feature.TOMOutput, IsTomPowerOn,
                    _timeout) is null)
            {
                StatusText = "Enable failed — Video System did not confirm power on";
                return false;
            }

            StatusText = "Waiting for Video system to wake...";
            if (!await OpenFlirPortAsync())
            {
                StatusText = "Enable failed — FLIR control port could not be opened";
                return false;
            }
        }

        // Cameras are powered by now, so streams can be discovered and published
        return await EnsureStreamsAsync();   // sets StatusText on failure
    }

    // Retries because the FLIR port may not exist yet while the TOM is waking up
    private async Task<bool> OpenFlirPortAsync(int attempts = 10, int delayMs = 1000)
    {
        for (int i = 1; i <= attempts; i++)
        {
            if (await _dispatcher.SendAndWaitAsync(SerialFeature, "OPEN", TomFlirPort, _timeout) is not null)
                return true;

            // No pointless delay after the final failed attempt
            if (i < attempts)
                await Task.Delay(delayMs);
        }

        return false;
    }

    private async Task<bool> EnsureStreamsAsync()
    {
        // Server side: are the MediaMTX paths configured?
        StatusText = "Checking video streams...";
        var result = await _dispatcher.SendAndWaitAsync(CameraFeature, "CHECK MTX STREAMS", "", _timeout);

        if (!IsSuccessResponse(result))
        {
            StatusText = "Streams not ready — attempting to start...";
            var discoverJson = JsonSerializer.Serialize(new CameraDiscoverRequest { AutoAdd = true });

            if (await _dispatcher.SendAndWaitAsync(CameraFeature, "DISCOVER", discoverJson, _timeout) is null)
            {
                StatusText = "Enable failed — could not start video streams";
                return false;
            }

            StatusText = "Verifying streams...";
            var verify = await _dispatcher.SendAndWaitAsync(CameraFeature, "CHECK MTX STREAMS", "", _timeout);
            if (!IsSuccessResponse(verify))
            {
                StatusText = "Enable failed — video streams failed to start";
                return false;
            }
        }

        // Client side: are they actually being served to this machine?
        // Retry a few times, as freshly discovered streams can take a moment to publish.
        StatusText = "Checking stream availability...";
        var (usb, flir) = await ProbeStreamsAsync(attempts: 3, delayMs: 1000);

        if (!usb.IsPresent || !flir.IsPresent)
        {
            StatusText = $"Enable failed — streams unavailable (USB: {usb.Detail}, FLIR: {flir.Detail})";
            return false;
        }

        return true;
    }

    private async Task<(RtspProbeResult Usb, RtspProbeResult Flir)> ProbeStreamsAsync(
        int attempts = 1, int delayMs = 1000)
    {
        var host = _sqliteService.Config.IPAddress;
        (RtspProbeResult Usb, RtspProbeResult Flir) last = default;

        for (int i = 1; i <= attempts; i++)
        {
            var probes = await Task.WhenAll(
                RtspProbe.CheckAsync(host, MtxRtspPort, "/usbcamera", ProbeTimeout),
                RtspProbe.CheckAsync(host, MtxRtspPort, "/flir", ProbeTimeout));

            last = (probes[0], probes[1]);

            if (last.Usb.IsPresent && last.Flir.IsPresent)
                break;

            if (i < attempts)
                await Task.Delay(delayMs);
        }

        return last;
    }

    // best-effort; caller decides how to handle false
    private async Task<bool> DisableVideo()
    {
        bool ok = await _dispatcher.SendAndWaitForPushAsync(
            Feature.TOMInput, "WRITE TEXT", TOMCommands.TurnOffAllSystemsCommand,
            Feature.TOMOutput, IsTomPowerOff,
            _timeout) is not null;

        if (!ok)
            StatusText = "Warning — TOM did not confirm power off";

        return ok;
    }

    private async Task<bool> EnableRotator()
    {
        if (await _rotatorViewModel.EnableRotatorAsync())
            return true;

        StatusText = "Rotator enable failed";
        return false;
    }

    // Slider/Claw have no enable commands yet. Add them here when they exist.
    private Task<bool> EnableSlider() => Task.FromResult(true);
    private Task<bool> EnableClaw() => Task.FromResult(true);

    // Placeholders for any "power off" command each device needs before its port closes
    private Task<bool> DisableRotator() => Task.FromResult(true);
    private Task<bool> DisableSlider() => Task.FromResult(true);
    private Task<bool> DisableClaw() => Task.FromResult(true);

    // -------------------------------------------------------------------------
    // LIST REGISTERED query (uses a local one-shot TCS, not the dispatcher,
    // because the response shape is a different JSON type, not CommandResponse)
    // -------------------------------------------------------------------------

    private async Task<HashSet<string>> QuerySerialRegisteredAsync()
    {
        const string command = "LIST REGISTERED";
        var tcs = new TaskCompletionSource<string?>();

        void Handler(object r, TcpDataReceivedMessage msg)
        {
            if (msg.Value.Function.Equals(SerialFeature) &&
                msg.Value.Command.Equals(command))
                tcs.TrySetResult(msg.Value.Data);
        }

        _messengerService.Register<TcpDataReceivedMessage>(tcs, Handler);

        try
        {
            bool sent = await _tcpService.SendCommandAsync(
                new TCPMessageBody<string>(SerialFeature, command, string.Empty),
                CancellationToken.None);

            if (!sent) return new HashSet<string>();

            var completed = await Task.WhenAny(tcs.Task, Task.Delay(_timeout));
            if (completed != tcs.Task) return new HashSet<string>();

            var json = tcs.Task.Result;
            if (string.IsNullOrWhiteSpace(json)) return new HashSet<string>();

            var response = JsonSerializer.Deserialize<ListRegisteredResponse>(
                json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });

            return response?.Ok == true && response.Data is not null
                ? response.Data
                    .Where(e => !string.IsNullOrWhiteSpace(e.FunctionName))
                    .Select(e => e.FunctionName!)
                    .ToHashSet()
                : new HashSet<string>();
        }
        catch
        {
            return new HashSet<string>();
        }
        finally
        {
            _messengerService.Unregister<TcpDataReceivedMessage>(tcs);
        }
    }

    // -------------------------------------------------------------------------
    // VERSION query
    // -------------------------------------------------------------------------

    private async Task QueryServerVersionAsync()
    {
        var result = await _dispatcher.SendAndWaitAsync(SystemFeature, "VERSION", string.Empty, _timeout);

        if (result is null)
        {
            _loggerService.LogWarning("VERSION query failed or timed out");
            ServerVersion = string.Empty;
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(result);

            if (doc.RootElement.TryGetProperty("data", out var dataElement) &&
                dataElement.TryGetProperty("version", out var versionElement))
            {
                ServerVersion = versionElement.GetString() ?? string.Empty;
                _loggerService.LogInformation("Server reported version {Version}", ServerVersion);
            }
            else
            {
                _loggerService.LogWarning("VERSION response missing expected fields: {Response}", result);
                ServerVersion = string.Empty;
            }
        }
        catch (JsonException ex)
        {
            _loggerService.LogError(ex, "Failed to parse VERSION response: {Response}", result);
            ServerVersion = string.Empty;
        }
    }

    // -------------------------------------------------------------------------
    // TOM power-state predicates
    // -------------------------------------------------------------------------

    // $PBLUTP,R,PWR,STAT,1,15,0,2.61*28  → field[5] == "15" means ON
    private static bool IsTomPowerOn(string nmea)
    {
        var parts = nmea.Split(',');
        return parts.Length > 5 && parts[5] == "15";
    }

    // $PBLUTP,R,PWR,STAT,1,0,0,2.61*1C   → field[5] == "0" means OFF
    private static bool IsTomPowerOff(string nmea)
    {
        var parts = nmea.Split(',');
        return parts.Length > 5 && parts[5] == "0";
    }

    // -------------------------------------------------------------------------
    // UI state refresh / reset
    // -------------------------------------------------------------------------

    private Color GetStatusColour(Feature? f) => f switch
    {
        null or { IsFitted: false } => _statusColours[Status.Unknown],
        { IsEnabled: true } => _statusColours[Status.Enabled],
        { IsCommPortOpen: true } => _statusColours[Status.CommOpen],
        _ => _statusColours[Status.CommClosed]
    };

    private void RefreshFeatureState()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            // A feature that is no longer fitted can't be powered
            _powered.RemoveWhere(k => !IsKeyFitted(k));

            VideoStatusColor = GetStatusColour(AppState.GetFeatureByName(Feature.TOMInput));
            RotatorStatusColor = GetStatusColour(AppState.GetFeatureByName(Feature.RotatorName));
            SliderStatusColor = GetStatusColour(AppState.GetFeatureByName(Feature.SliderName));
            ClawStatusColor = GetStatusColour(AppState.GetFeatureByName(Feature.ClawName));

            // Re-raising these also snaps a switch back if its operation failed
            foreach (var name in new[]
            {
                nameof(IsVideoPowerOn),   nameof(IsRotatorPowerOn),
                nameof(IsSliderPowerOn),  nameof(IsClawPowerOn),
                nameof(IsVideoEnabled),   nameof(IsRotatorEnabled),
                nameof(IsSliderEnabled),  nameof(IsClawEnabled),
                nameof(CanPowerVideo),    nameof(CanPowerRotator),
                nameof(CanPowerSlider),   nameof(CanPowerClaw),
                nameof(CanEnableVideo),   nameof(CanEnableRotator),
                nameof(CanEnableSlider),  nameof(CanEnableClaw),
            })
            {
                OnPropertyChanged(name);
            }
        });
    }

    // Resets everything the client believes about the system. No server calls.
    private void ResetClientState()
    {
        foreach (var feature in AppState.Features.ToList())
        {
            feature.IsCommPortOpen = false;
            feature.IsEnabled = false;
            feature.IsFitted = false;
            AppState.UpdateFeature(feature);
        }

        AppState.SetVideoEnabled(false);
        AppState.SetVideoCommPortOpen(false);
        AppState.SetRotatorEnabled(false);
        AppState.SetSliderEnabled(false);
        AppState.SetClawEnabled(false);

        _powered.Clear();
        IsSystemEnabled = false;
        RefreshFeatureState();
    }

    // -------------------------------------------------------------------------
    // Nested types
    // -------------------------------------------------------------------------

    public sealed class CameraDiscoverRequest
    {
        public bool AutoAdd { get; init; } = true;
    }

    private sealed class SerialRegisteredEntry
    {
        public string FunctionName { get; init; } = string.Empty;
        public string CurrentPort { get; init; } = string.Empty;
    }

    private sealed class CameraRegisteredEntry
    {
        public string StreamPathName { get; init; } = string.Empty;
    }

    private sealed class ListCameraRegisteredResponse
    {
        public bool Ok { get; init; }
        public List<CameraRegisteredEntry>? Data { get; init; }
    }

    // -------------------------------------------------------------------------
    // GPIO test helpers
    // -------------------------------------------------------------------------

    [RelayCommand]
    public async Task SendToGPIO()
    {
        await WriteGpioUartAsync("test");
    }

    private async Task<bool> WriteGpioUartAsync(string text)
    {
        StatusText = $"Sending to {Feature.GpioUart0}...";

        bool ok = await _dispatcher.SendAndWaitAsync(
            Feature.GpioUart0, "WRITE TEXT", text, _timeout) is not null;

        StatusText = ok
            ? $"{Feature.GpioUart0} write sent"
            : $"{Feature.GpioUart0} write failed";

        return ok;
    }

    private async Task<bool> WriteGpioUartAndWaitAsync(string text, Func<string, bool> matchPredicate)
    {
        bool ok = await _dispatcher.SendAndWaitForPushAsync(
            Feature.GpioUart0, "WRITE TEXT", text,
            Feature.GpioUart0, matchPredicate,
            _timeout) is not null;

        if (!ok)
            StatusText = $"{Feature.GpioUart0} did not respond as expected";

        return ok;
    }
}