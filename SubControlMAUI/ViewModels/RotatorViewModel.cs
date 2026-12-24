namespace SubControlMAUI.ViewModels;


using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using SubConsole.Models;
using SubControlMAUI.Messages;
using SubControlMAUI.Models;
using SubControlMAUI.Pages;
using SubControlMAUI.Services;
using System.Diagnostics;
using Windows.UI.ApplicationSettings;


// ─────────────────────────────────────────────────────────────────────────────
// Gauge drawable (unchanged from original)
// ─────────────────────────────────────────────────────────────────────────────
public class RotatorGaugeDrawable : IDrawable
{
    public double ArmAngle { get; set; }
    public int MinValue { get; set; }
    public int MaxValue { get; set; }

    public void Draw(ICanvas canvas, RectF dirtyRect)
    {
        float cx = dirtyRect.Width / 2f;
        float cy = dirtyRect.Height - 10f;
        float radius = Math.Min(cx, cy) * 0.85f;

        var path = new PathF();
        path.MoveTo(cx - radius, cy);
        path.LineTo(cx + radius, cy);
        path.AddArc(cx - radius, cy - radius, cx + radius, cy + radius, 0f, 180f, false);
        path.Close();
        canvas.FillColor = Color.FromArgb("#1A2979FF");
        canvas.FillPath(path);

        int range = Math.Max(1, MaxValue - MinValue);
        double clamped = Math.Clamp(ArmAngle, MinValue, MaxValue);
        double fraction = (clamped - MinValue) / range;
        double needleCanvasDeg = 180.0 - (fraction * 180.0);
        double needleRad = needleCanvasDeg * Math.PI / 180.0;
        float nx = cx + radius * (float)Math.Cos(needleRad);
        float ny = cy - radius * (float)Math.Sin(needleRad);

        canvas.StrokeColor = Color.FromArgb("#FF1744");
        canvas.StrokeSize = 3f;
        canvas.StrokeLineCap = LineCap.Round;
        canvas.DrawLine(cx, cy, nx, ny);

        canvas.FillColor = Color.FromArgb("#FF1744");
        canvas.FillCircle(cx, cy, 7);
        canvas.FillColor = Color.FromArgb("#FFFFFF");
        canvas.FillCircle(cx, cy, 3);
    }
}

// ─────────────────────────────────────────────────────────────────────────────
// RotatorViewModel
// ─────────────────────────────────────────────────────────────────────────────
public partial class RotatorViewModel : BaseViewModel
{
    // ── gauge ─────────────────────────────────────────────────────────────────
    public RotatorGaugeDrawable GaugeDrawable { get; } = new();
    public Action? RefreshGaugeView { get; set; }

    private static string ThemePrefix =>
        Application.Current?.RequestedTheme == AppTheme.Dark ? "dark" : "light";

    public string RotatorBrakeButtonImage =>
        $"{ThemePrefix}_padlock{(IsBrakeEnabled ? "" : "unlock")}.png";

    private void RefreshGauge()
    {
        GaugeDrawable.ArmAngle = ArmAngle;
        GaugeDrawable.MinValue = MinRotatorValue;
        GaugeDrawable.MaxValue = MaxRotatorValue;
        RefreshGaugeView?.Invoke();
    }

    // ── services ──────────────────────────────────────────────────────────────
    private readonly ILogger<RotatorViewModel> _logger;
    private readonly IMessenger _messenger;
    private readonly TcpSocketService _tcp;
    private readonly IAlertService _alertService;

    public volatile bool _isClosing;
    public int _closeRequested;
    private int interCommandDelay = 500;

    /// <summary>
    /// Shared dispatcher for request/response and push-confirm operations.
    /// The rotator exclusively uses push-confirm (SendAndWaitForPushAsync) because
    /// the device never echoes a CommandResponse JSON body.
    /// </summary>
    private readonly CommandDispatcherService _dispatcher;

    public ApplicationStateService AppState { get; }

    // ── command serialisation ─────────────────────────────────────────────────
    private readonly SemaphoreSlim _commandLock = new(1, 1);

    // ── polling ───────────────────────────────────────────────────────────────
    private CancellationTokenSource? _pollingCts;
    private readonly TimeSpan _pollingInterval = TimeSpan.FromMilliseconds(500);
    private bool _isPageVisible;

    // ── throttle ──────────────────────────────────────────────────────────────
    private long _lastStatusTick;
    private const long StatusThrottleMs = 100;

    // ── timeouts ──────────────────────────────────────────────────────────────
    private readonly TimeSpan _commandTimeout = TimeSpan.FromSeconds(10);
    private readonly TimeSpan _pollTimeout = TimeSpan.FromSeconds(1.5);
    private readonly TimeSpan _lockWaitTimeout = TimeSpan.FromSeconds(2);

    // ─────────────────────────────────────────────────────────────────────────
    // Constructor
    // ─────────────────────────────────────────────────────────────────────────
    public RotatorViewModel(
        IMessenger messenger,
        ILogger<RotatorViewModel> logger,
        TcpSocketService tcp,
        ApplicationStateService appState,
        IAlertService alertService,
        CommandDispatcherService dispatcher)
    {
        Title = "Rotator Control";
        _logger = logger;
        _messenger = messenger;
        AppState = appState;
        _tcp = tcp;
        _alertService = alertService;
        _dispatcher = dispatcher;
        _dispatcher.Owner = nameof(RotatorViewModel);

        ArmAngle = 73;

        RegisterMessages();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Message registration
    // ─────────────────────────────────────────────────────────────────────────
    private void RegisterMessages()
    {
        _messenger.Register<TcpDataReceivedMessage>(this, (_, msg) =>
        {
            // Let the dispatcher resolve any pending push-confirm first
            _dispatcher.HandleIncoming(
                msg.Value.Function,
                msg.Value.Command,
                msg.Value.Data);

            // Then do rotator-specific processing (encoder angle updates etc.)
            if (!_isClosing)
                _ = HandleTcpDataAsync(msg);
        });

        _messenger.Register<TcpStatusMessage>(this, (_, msg) => SetStatus(msg.Value));

        _messenger.Register<TcpErrorMessage>(this, (_, msg) =>
        {
            _logger.LogError("TcpErrorMessage: {Message}", msg.Value.Message);
            SetStatus(msg.Value.Message);
        });

        _messenger.Register<TcpAckTimeoutMessage>(this, (_, msg) =>
            SetStatus($"No response to: {msg.Command}"));

        _messenger.Register<TcpNackMessage>(this, (_, msg) =>
            SetStatus($"Server rejected '{msg.Command}': {msg.Reason}"));

        _messenger.Register<TcpIsConnected>(this, (_, msg) =>
        {
            if (!msg.Value)
                MainThread.BeginInvokeOnMainThread(CloseRotatorWindow);
        });
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Observable properties
    // ─────────────────────────────────────────────────────────────────────────
    [ObservableProperty] private double buttonSize;
    [ObservableProperty] private double layoutSpacing;
    [ObservableProperty] private string statusText = string.Empty;
    [ObservableProperty] private double armAngle;
    [ObservableProperty] private bool isNotMinRotatorValue = false;
    [ObservableProperty] private bool isNotMaxRotatorValue = false;
    [ObservableProperty] private bool canNudgeBackward = false;
    [ObservableProperty] private bool canNudgeForward = false;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BrakeButtonText))]
    private bool isBrakeEnabled = false;

    public string BrakeButtonText => IsBrakeEnabled ? "UNBRAKE" : "BRAKE";

    partial void OnArmAngleChanged(double value) => RefreshGauge();

    [ObservableProperty] private int minRotatorValue;
    partial void OnMinRotatorValueChanged(int value) => RefreshGauge();

    [ObservableProperty] private int maxRotatorValue;
    partial void OnMaxRotatorValueChanged(int value) => RefreshGauge();

    [ObservableProperty] private int adjustValue;

    public void UpdateRotatorSettings()
    {
        StatusText = string.Empty;

        MinRotatorValue = Rotator.MinRotatorValue;
        MaxRotatorValue = Rotator.MaxRotatorValue;
        AdjustValue = Rotator.AdjustValue;

        RefreshGauge();
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Commands
    // ─────────────────────────────────────────────────────────────────────────
    [RelayCommand]
    private Task Park()
        => RunCommandAsync(
            "Parking rotator...", "Rotator park command accepted", "Park rotator command failed",
            Rotator.GenerateParkOrDeployCommandString(true),
            data => MatchesCommandCode(data, "MML"));

    [RelayCommand]
    private Task Deploy()
        => RunCommandAsync(
            "Deploying rotator...", "Rotator deploy command accepted", "Deploy rotator command failed",
            Rotator.GenerateParkOrDeployCommandString(false),
            data => MatchesCommandCode(data, "MML"));

    [RelayCommand]
    private Task Forward()
        => RunCommandAsync(
            "Driving rotator forward...", "Rotator forward command accepted", "Forward rotator command failed",
            Rotator.GenerateParkOrDeployCommandString(false),
            data => MatchesCommandCode(data, "MML"));

    [RelayCommand]
    private Task Backward()
        => RunCommandAsync(
            "Driving rotator backward...", "Rotator backward command accepted", "Backward rotator command failed",
            Rotator.GenerateParkOrDeployCommandString(true),
            data => MatchesCommandCode(data, "MML"));

    [RelayCommand]
    private Task Stop()
        => RunCommandAsync(
            "Stopping rotator...", "Rotator stop command accepted", "Stop rotator command failed",
            Rotator.StopPanMotorA,
            data => MatchesCommandCode(data, "MST"));

    [RelayCommand]
    private async Task Brake()
    {
        if (!AppState.RotatorBrakeEnabled)
        {
            var (success, _) = await RunCommandWithResultAsync(
                "Sending brake on command...", "Brake on command accepted", "brake on command failed",
                Rotator.BrakeOn,
                data => MatchesCommandCode(data, "MBS"));
            if (success)
            {
                IsBrakeEnabled = true;
                AppState.RotatorBrakeEnabled = true;
            }
        }
        else
        {
            var (success, _) = await RunCommandWithResultAsync(
                "Sending brake off command...", "Brake off command accepted", "brake off command failed",
                Rotator.BrakeOff,
                data => MatchesCommandCode(data, "MBR"));
            if (success)
            {
                IsBrakeEnabled = false;
                AppState.RotatorBrakeEnabled = false;
            }
        }
    }

    [RelayCommand]
    private Task AdjustBackward()
        => RunCommandAsync(
            "Adjusting rotator backwards...", "Rotator backwards adjust command accepted", "Adjust backward command failed",
            Rotator.GenerateNudgeCommandString(true, ArmAngle),
            data => MatchesCommandCode(data, "MML"));

    [RelayCommand]
    private Task AdjustForward()
        => RunCommandAsync(
            "Adjusting rotator forwards...", "Rotator forwards adjust command accepted", "Adjust forward command failed",
            Rotator.GenerateNudgeCommandString(false, ArmAngle),
            data => MatchesCommandCode(data, "MML"));

    [RelayCommand]
    private void CloseRotatorWindow()
    {
        // Nothing to close if the window isn't open
        var windowToClose = Application.Current?.Windows
            .FirstOrDefault(w => w.Page is RotatorPage ||
                                 (w.Page is NavigationPage nav && nav.CurrentPage is RotatorPage));

        if (windowToClose is null) return;

        // Prevent duplicate close calls from TCP disconnects + UI button clicks
        if (Interlocked.Exchange(ref _closeRequested, 1) == 1) return;

        // Stop processing incoming TCP messages immediately
        _isClosing = true;

        MainThread.BeginInvokeOnMainThread(() => Application.Current?.CloseWindow(windowToClose));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Shared command runner
    //
    // All rotator commands are push-confirm: we write a string over the rotator
    // serial port and wait for the device to push back a response on the same
    // channel that satisfies confirmPredicate.
    // ─────────────────────────────────────────────────────────────────────────
    private async Task RunCommandAsync(
        string pendingMessage,
        string successMessage,
        string failureMessage,
        string payload,
        Func<string, bool> confirmPredicate)
    {
        _ = await RunCommandWithResultAsync(pendingMessage, successMessage, failureMessage, payload, confirmPredicate);
    }

    private async Task<(bool Success, string Message)> RunCommandWithResultAsync(
        string pendingMessage,
        string successMessage,
        string failureMessage,
        string payload,
        Func<string, bool> confirmPredicate)
    {
        if (!await _commandLock.WaitAsync(_lockWaitTimeout))
        {
            string lockFail = "Command already in progress";
            SetStatus(lockFail);
            return (false, lockFail);
        }

        IsBusy = true;
        try
        {
            SetStatus(pendingMessage);

            bool ok = await _dispatcher.SendAndWaitForPushAsync(
                Feature.RotatorName,
                "WRITE TEXT",
                payload,
                Feature.RotatorName,
                confirmPredicate,
                _commandTimeout) is not null;

            string finalMessage = ok ? successMessage : failureMessage;
            SetStatus(finalMessage);
            return (ok, finalMessage);
        }
        finally
        {
            IsBusy = false;
            _commandLock.Release();
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // TCP data handler — encoder angle processing
    //
    // The dispatcher already resolved any pending push-confirm before this
    // method is called.  Here we only extract the encoder position for the
    // gauge needle; we don't need to touch the dispatcher again.
    // ─────────────────────────────────────────────────────────────────────────
    private Task HandleTcpDataAsync(TcpDataReceivedMessage msg)
    {
        try
        {
            var function = msg.Value.Function;
            var raw = msg.Value.Data;

            if (!function.Equals(Feature.RotatorName, StringComparison.OrdinalIgnoreCase))
                return Task.CompletedTask;

            Debug.WriteLine($"RotatorViewModel raw incoming: '{raw}'");

            var data = raw?.Trim();
            if (string.IsNullOrWhiteSpace(data)) return Task.CompletedTask;

            bool hasValidHeader = Rotator.Headers.Any(h => data.StartsWith(h, StringComparison.OrdinalIgnoreCase));
            bool hasValidTerminator = Rotator.Terminators.Any(t => data.EndsWith(t, StringComparison.OrdinalIgnoreCase));

            if (!hasValidHeader || !hasValidTerminator) return Task.CompletedTask;

            long now = Environment.TickCount64;
            if ((now - Interlocked.Read(ref _lastStatusTick)) >= StatusThrottleMs)
                Interlocked.Exchange(ref _lastStatusTick, now);

            if (MatchesCommandCode(data, "MRL"))
                UpdateEncoderAngle(data);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "HandleTcpDataAsync threw unexpectedly");
        }

        return Task.CompletedTask;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Polling
    // ─────────────────────────────────────────────────────────────────────────
    public void OnAppearing()
    {
        _closeRequested = 0;
        _isClosing = false;
        _isPageVisible = true;
        _pollingCts?.Cancel();
        _pollingCts = new CancellationTokenSource();
        _ = StartPollingAsync(_pollingCts.Token);
        IsBrakeEnabled = AppState.RotatorBrakeEnabled;
    }

    public void OnDisappearing()
    {
        _isClosing = true;
        _isPageVisible = false;
        _pollingCts?.Cancel();
        _pollingCts?.Dispose();
        _pollingCts = null;
    }

    private async Task StartPollingAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_isPageVisible && !IsBusy)
                    await PollEncoderAsync(token);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Rotator polling failed");
                SetStatus(ex.Message);
            }

            try { await Task.Delay(_pollingInterval, token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task PollEncoderAsync(CancellationToken token)
    {
        if (!await _commandLock.WaitAsync(TimeSpan.Zero, token)) return;
        try
        {
            // Encoder poll uses the dispatcher directly; the response will also
            // come through HandleTcpDataAsync which calls UpdateEncoderAngle.
            await _dispatcher.SendAndWaitForPushAsync(
                Feature.RotatorName, "WRITE TEXT", Rotator.EncoderLocationA,
                Feature.RotatorName, data => MatchesCommandCode(data, "MRL"),
                _pollTimeout);
        }
        catch (OperationCanceledException) { }
        finally { _commandLock.Release(); }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Encoder angle parsing
    // ─────────────────────────────────────────────────────────────────────────
    private void UpdateEncoderAngle(string response)
    {
        try
        {
            response = response.Trim();
            if (response.Length < 10) return;
            if (!response.Substring(2, 3).Equals("MRL", StringComparison.OrdinalIgnoreCase)) return;

            if (!double.TryParse(response.Substring(5, 4), out double encoder))
            {
                SetStatus("Rotator reported a non-numeric position");
                return;
            }

            double degrees = (encoder - 5000) * 0.0879;
            double roundedDegrees = Math.Round(degrees);

            // All bound properties are updated on the UI thread, and only if the
            // window is still open by the time this actually runs
            MainThread.BeginInvokeOnMainThread(() =>
            {
                if (_isClosing) return;

                IsNotMinRotatorValue = roundedDegrees > MinRotatorValue;
                IsNotMaxRotatorValue = roundedDegrees < MaxRotatorValue;

                CanNudgeBackward = (roundedDegrees - AdjustValue) >= MinRotatorValue;
                CanNudgeForward = (roundedDegrees + AdjustValue) <= MaxRotatorValue;

                if (degrees > MaxRotatorValue || degrees < MinRotatorValue)
                {
                    StatusText = $"Rotator position reported as {degrees} — " +
                                 $"min {MinRotatorValue}, max {MaxRotatorValue}";
                }

                ArmAngle = degrees;
            });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed parsing encoder response '{Response}'", response);
        }
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Helpers
    // ─────────────────────────────────────────────────────────────────────────
    private static bool MatchesCommandCode(string received, string code)
    {
        received = received.Trim();
        return received.Length >= 10
            && received.Substring(2, 3).Equals(code, StringComparison.OrdinalIgnoreCase);
    }

    private void SetStatus(string text)
    {
        try
        {
            void Apply()
            {
                if (!_isClosing) StatusText = text;
            }

            if (MainThread.IsMainThread) Apply();
            else MainThread.BeginInvokeOnMainThread(Apply);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception updating Status");
        }
    }

    // Public so MainViewModel can call it during system enable
    public async Task<bool> EnableRotatorAsync()
    {
        if (!await _commandLock.WaitAsync(_lockWaitTimeout))
        {
            SetStatus("Command already in progress");
            return false;
        }
        try
        {
            return await EnableRotatorInternalAsync();
        }
        finally
        {
            _commandLock.Release();
        }
    }

    private async Task<bool> EnableRotatorInternalAsync()
    {
        var mspResponse = await _dispatcher.SendAndWaitForPushAsync(
            Feature.RotatorName, "WRITE TEXT",
            Rotator.GenerateSetSpeedCommandString(),
            Feature.RotatorName,
            r => r.Contains("MSP"),
            _commandTimeout);

        if (mspResponse is null)
        {
            SetStatus("Rotator failed to respond to set speed command");
            return false;
        }

        await Task.Delay(interCommandDelay);

        var mrkResponse = await GetBrakeSettingInternal();

        if (String.IsNullOrWhiteSpace(mrkResponse))
        {
            SetStatus("Rotator failed to respond to read brake status command");
            return false;
        }

        string brakeSetting = GetBrakeSettingFromCommand(mrkResponse);
        if (brakeSetting.Equals("On"))
            AppState.RotatorBrakeEnabled = true;
        else if (brakeSetting.Equals("Off"))
            AppState.RotatorBrakeEnabled = false;
        else
            SetStatus("Rotator read brake status response format incorrect");

        await Task.Delay(interCommandDelay);

        var mrvResponse = await _dispatcher.SendAndWaitForPushAsync(
            Feature.RotatorName, "WRITE TEXT",
            Rotator.GetFirmwareVersion,
            Feature.RotatorName,
            r => r.Contains("MRV"),
            _commandTimeout);

        if (mrvResponse is null)
        {
            SetStatus("Rotator failed to respond to firmware version request");
            return false;
        }

        // Extract version from e.g. "#AMRVJ1.0r" — chars 5-8
        if (mrvResponse.Length >= 9)
        {
            string version = mrvResponse.Substring(5, 4).Trim();
            Rotator.Version = version;
        }

        await Task.Delay(interCommandDelay);

        var mfrResponse = await _dispatcher.SendAndWaitForPushAsync(
            Feature.RotatorName, "WRITE TEXT",
            Rotator.FactoryReset,
            Feature.RotatorName,
            r => r.Contains("MFR"),
            _commandTimeout);

        if (mfrResponse is null)
        {
            SetStatus("Rotator failed to respond to factory reset request");
            return false;
        }

        await Task.Delay(interCommandDelay);

        var mlfResponse = await _dispatcher.SendAndWaitForPushAsync(
            Feature.RotatorName, "WRITE TEXT",
            Rotator.SetForwardLimitTo360,
            Feature.RotatorName,
            r => r.Contains("MLF"),
            _commandTimeout);

        if (mlfResponse is null)
        {
            SetStatus("Rotator failed to respond to set forward limit request");
            return false;
        }

        await Task.Delay(interCommandDelay);

        var mrfResponse = await _dispatcher.SendAndWaitForPushAsync(
            Feature.RotatorName, "WRITE TEXT",
            Rotator.GetForwardLimit,
            Feature.RotatorName,
            r => r.Contains("MRF"),
            _commandTimeout);

        if (mrfResponse is null)
        {
            SetStatus("Rotator failed to respond to report forward limit request");
            return false;
        }

        await Task.Delay(interCommandDelay);

        Rotator.ReportedForwardLimit = Rotator.ReturnCommandResponseAsDegrees(mrfResponse);

        var mrbResponse = await _dispatcher.SendAndWaitForPushAsync(
            Feature.RotatorName, "WRITE TEXT",
            Rotator.GetBackwardLimit,
            Feature.RotatorName,
            r => r.Contains("MRB"),
            _commandTimeout);

        if (mrbResponse is null)
        {
            SetStatus("Rotator failed to respond to report backward limit request");
            return false;
        }

        Rotator.ReportedBackwardLimit = Rotator.ReturnCommandResponseAsDegrees(mrbResponse);

        return true;
    }

    // ─────────────────────────────────────────────────────────────────────────
    // Public device operations
    // ─────────────────────────────────────────────────────────────────────────

    // Takes the command lock, runs the operation, then leaves the inter-command gap
    private async Task<string> RunLockedAsync(Func<Task<string>> operation)
    {
        if (!await _commandLock.WaitAsync(_lockWaitTimeout))
            return String.Empty;

        try
        {
            string result = await operation();
            await Task.Delay(interCommandDelay);
            return result ?? String.Empty;
        }
        finally
        {
            _commandLock.Release();
        }
    }

    // Writes a command and waits for a reply containing replyCode
    private async Task<string> SendAsync(string payload, string replyCode)
    {
        var response = await _dispatcher.SendAndWaitForPushAsync(
            Feature.RotatorName, "WRITE TEXT",
            payload,
            Feature.RotatorName,
            r => r.Contains(replyCode),
            _commandTimeout);

        return response ?? String.Empty;
    }

    private Task<string> SendLockedAsync(string payload, string replyCode)
        => RunLockedAsync(() => SendAsync(payload, replyCode));

    private Task<string> GetBrakeSettingInternal()
        => SendAsync(Rotator.GetBrakeSetting, "MRK");

    public Task<string> MoveRotatorForward() => SendLockedAsync(Rotator.PanMotorAForward, "MMF");

    public Task<string> MoveRotatorBackward() => SendLockedAsync(Rotator.PanMotorABackward, "MMB");

    public Task<string> StopRotator() => SendLockedAsync(Rotator.StopPanMotorA, "MST");

    public Task<string> GetRotatorLocation() => SendLockedAsync(Rotator.EncoderLocationA, "MRL");

    public Task<string> RotatorPositionReset() => SendLockedAsync(Rotator.MotorPositionResetToZero, "MPR");

    public Task<string> SetMotorDriveCurrent(int percentage)
        => percentage < 0 || percentage > 100
            ? Task.FromResult(String.Empty)
            : SendLockedAsync(Rotator.GenerateSetMotorCurrentCommand(percentage), "MMC");

    public Task<string> SetMotorSpeed(int speed)
        => speed < 1 || speed > 40
            ? Task.FromResult(String.Empty)
            : SendLockedAsync(Rotator.GenerateMotorSpeedCommand(speed), "MSP");

    public Task<string> SetMotorLimit(bool isBackwardLimit, int limitInDegrees)
        => limitInDegrees < -360 || limitInDegrees > 360
            ? Task.FromResult(String.Empty)
            : SendLockedAsync(Rotator.GenerateMotorLimitCommand(isBackwardLimit, limitInDegrees), "ML");

    public Task<string> SetMotorBrake(bool brakeOn)
        => SendLockedAsync(Rotator.GenerateMotorBrakeCommand(brakeOn), "MB");

    public Task<string> SetMotorBrakePower(int percentage)
        => percentage < 0 || percentage > 100
            ? Task.FromResult(String.Empty)
            : SendLockedAsync(Rotator.GenerateSetMotorBrakePowerCommand(percentage), "MBP");

    public Task<string> WriteEepromRegister(string data)
        => SendLockedAsync(Rotator.GenerateWriteEepromRegisterCommand(data), "MEE");

    public Task<string> SetMotorStepType(int stepType)
        => SendLockedAsync(Rotator.GenerateSetMotorStepTypeCommand(stepType), "MMS");

    public Task<string> RestoreFactoryDefaults() => SendLockedAsync(Rotator.FactoryReset, "MFR");

    public Task<string> GetSpeedSetting() => SendLockedAsync(Rotator.GetSpeedSetting, "MRS");

    public Task<string> GetBackwardsLimit() => SendLockedAsync(Rotator.GetBackwardLimit, "MRB");

    public Task<string> GetForwardsLimit() => SendLockedAsync(Rotator.GetForwardLimit, "MRF");

    public Task<string> GetBrakeSetting() => RunLockedAsync(GetBrakeSettingInternal);

    public Task<string> GetBrakePower() => SendLockedAsync(Rotator.GetBrakePower, "MRP");

    public Task<string> GetFirmwareVersion() => SendLockedAsync(Rotator.GetFirmwareVersion, "MRV");

    public Task<string> ReadEepromLocation(int location)
        => SendLockedAsync(Rotator.GenerateReadEepromLocationCommand(location), "MRE");


    public Task<string> ReadRAMLocation(int location)
        => SendLockedAsync(Rotator.GenerateReadRAMLocationCommand(location), "MRR");

    public Task<string> GetMotorDriveCurrent() => SendLockedAsync(Rotator.GetMotorDriveCurrent, "MRC");

    public Task<string> GetMotorStepType() => SendLockedAsync(Rotator.GetMotorStepType, "MRM");

    public Task<string> GetMotorTemp() => SendLockedAsync(Rotator.GetMotorTemp, "TMP");

    private static string GetBrakeSettingFromCommand(string response)
    {
        if (String.IsNullOrEmpty(response))
            return "Empty response";

        if (response.Length < 9)
            return "Short response";

        string code = response.Substring(8, 1);
        return code switch
        {
            "0" => "Off",
            "1" => "On",
            _ => $"Unknown ({code})"
        };
    }
}