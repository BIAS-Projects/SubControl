namespace SubControlMAUI.ViewModels;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using SkiaSharp;
using SubConsole.Models;
using SubControlMAUI.Messages;
using SubControlMAUI.Models;
using SubControlMAUI.Pages;
using SubControlMAUI.Services;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Xml.Serialization;

public partial class PeriscopeViewModel : BaseViewModel, IDisposable
{
    private readonly SQLiteService _sqliteService;
    private readonly IAlertService _alertService;
    private readonly ILogger<PeriscopeViewModel> _logger;
    private readonly IMessenger _messengerService;
    private readonly IRtspFrameDecoder _decoder;
    private readonly IRtspFrameDecoder _decoder2;

    /// <summary>
    /// Per-ViewModel dispatcher — owns the one-slot pending state for this
    /// ViewModel.  Injected so it can be mocked in tests.
    /// </summary>
    private readonly CommandDispatcherService _dispatcher;

    public ApplicationStateService AppState { get; }

    public volatile bool _isClosing;

    public int _closeRequested;

    // -------------------------------------------------------------------------
    // Frame storage
    //
    // Frames are rented from ArrayPool and released as soon as they are replaced,
    // so nothing outside this class may hold a reference to one. The view reads
    // frames ONLY through UseFrames(), which holds _frameLock for the duration of
    // the callback. The decoder thread takes the same lock to swap frames, so a
    // buffer can never be returned to the pool while it is being drawn.
    // -------------------------------------------------------------------------

    private readonly object _frameLock = new();
    private VideoFrame? _currentFrame;
    private VideoFrame? _currentFrame2;
    private volatile bool _disposed;
    private volatile bool _isDualStream;
    private int _invalidatePending;

    public bool IsDualStream => _isDualStream;

    /// <summary>Notify view that a repaint is required (raised on the UI thread).</summary>
    public event Action? FrameInvalidated;

    /// <summary>
    /// Gives the view access to the current frames. The frames are valid ONLY
    /// inside the callback — do not store them, and dispose any SKBitmap that
    /// points at their pixel data before the callback returns.
    /// The callback is not invoked at all once the ViewModel has been stopped.
    /// </summary>
    public void UseFrames(Action<VideoFrame?, VideoFrame?> use)
    {
        lock (_frameLock)
        {
            if (_disposed) return;
            use(_currentFrame, _currentFrame2);
        }
    }

    private void ClearFrames()
    {
        lock (_frameLock)
        {
            _currentFrame?.Release();
            _currentFrame = null;
            _currentFrame2?.Release();
            _currentFrame2 = null;
        }
    }

    /// <summary>
    /// Coalesced repaint request: at most one FrameInvalidated is queued on the
    /// UI thread at a time, so a fast decoder can't flood the dispatcher.
    /// </summary>
    private void RequestRepaint()
    {
        if (Interlocked.Exchange(ref _invalidatePending, 1) == 1) return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            Interlocked.Exchange(ref _invalidatePending, 0);
            if (!_disposed) FrameInvalidated?.Invoke();
        });
    }

    // -------------------------------------------------------------------------
    // FPS
    // -------------------------------------------------------------------------

    private int _frameCount;
    private DateTime _fpsTimer = DateTime.UtcNow;

    [ObservableProperty]
    public partial double Fps { get; set; } = 0;

    // -------------------------------------------------------------------------
    // UI state
    // -------------------------------------------------------------------------

    private readonly TimeSpan _timeout = TimeSpan.FromSeconds(10);

    [ObservableProperty]
    public partial string StatusText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RtspVideoUrl { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string RtspFLIRUrl { get; set; } = string.Empty;

    public string MTXRTSPPort { get; set; } = "8554";
    public string VideoEndPoint { get; set; } = "/usbcamera";
    public string FlirEndpoint { get; set; } = "/flir";

    [ObservableProperty]
    public partial bool IsStreaming { get; set; } = false;

    [ObservableProperty]
    public partial double ButtonSize { get; set; } = 0;

    [ObservableProperty]
    public partial double LayoutSpacing { get; set; } = 0;

    // -------------------------------------------------------------------------
    // Constructor
    // -------------------------------------------------------------------------

    public PeriscopeViewModel(
        SQLiteService sqliteService,
        IAlertService alertService,
        IMessenger messengerService,
        CommandDispatcherService dispatcher,
        ILogger<PeriscopeViewModel> logger,
        IRtspFrameDecoder decoder,
        IRtspFrameDecoder decoder2,
        ApplicationStateService applicationStateService)
    {
        Title = "Periscope";

        _sqliteService = sqliteService;
        _alertService = alertService;
        _messengerService = messengerService;
        _dispatcher = dispatcher;
        _dispatcher.Owner = nameof(PeriscopeViewModel);
        _logger = logger;
        _decoder = decoder;
        _decoder2 = decoder2;
        AppState = applicationStateService;

        ButtonSize = 20.0;

        // Messenger registration happens in Start() and is undone in Stop(),
        // so a closed window no longer receives TCP messages.
    }

    // -------------------------------------------------------------------------
    // Message registration
    // -------------------------------------------------------------------------

    private void RegisterMessages()
    {
        _messengerService.Register<TcpDataReceivedMessage>(this, (_, msg) =>
        {
            // Route ALL incoming messages through the dispatcher first.
            // The dispatcher will satisfy any pending SendAndWaitAsync /
            // SendAndWaitForPushAsync that matches function + command.
            _dispatcher.HandleIncoming(
                msg.Value.Function,
                msg.Value.Command,
                msg.Value.Data);
        });

        _messengerService.Register<TcpStatusMessage>(this, (_, msg) =>
        {
            if (!_isClosing)
            {
                SetStatus(msg.Value);
            }
        });

        _messengerService.Register<TcpErrorMessage>(this, (_, msg) =>
        {
            _logger.LogError("TcpErrorMessage: {Message}", msg.Value.Message);
            if (!_isClosing)
            {
                SetStatus(msg.Value.Message);
            }
        });

        _messengerService.Register<TcpAckTimeoutMessage>(this, (_, msg) =>
        {
            if (!_isClosing)
            {
                SetStatus($"No response to: {msg.Command}");
            }
        });

        _messengerService.Register<TcpNackMessage>(this, (_, msg) =>
        {
            if (!_isClosing)
            {
                SetStatus($"Server rejected '{msg.Command}': {msg.Reason}");
            }
        });

        _messengerService.Register<TcpIsConnected>(this, (_, msg) =>
        {
            if (!msg.Value)
            {
                MainThread.BeginInvokeOnMainThread(ClosePeriscopeWindow);
            }
        });
    }

    // -------------------------------------------------------------------------
    // Lifecycle
    // -------------------------------------------------------------------------

    public async Task InitializeAsync()
    {
        try
        {
            IsBusy = true;

            if (!await _sqliteService.GetConfigAsync())
            {
                StatusText = "Failed to load config";
                return;
            }

            // Currently using localhost; swap to _sqliteService.config.IPAddress
            // + MTXRTSPPort + endpoint when the server is remote.
            RtspVideoUrl = $"rtsp://{_sqliteService.Config.IPAddress}:8554/usbcamera";
            RtspFLIRUrl = $"rtsp://{_sqliteService.Config.IPAddress}:8554/flir";
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public void Start()
    {
        _closeRequested = 0;
        _isClosing = false;
        lock (_frameLock) _disposed = false;

        // Unsubscribe first so calling Start() twice can't double-subscribe
        Unsubscribe();

        _decoder.FrameReady += OnFrameReady;
        _decoder.StatusChanged += Decoder_StatusChanged;
        _decoder.ErrorOccurred += OnErrorOccurred;

        _decoder2.FrameReady += OnFrameReady2;
        _decoder2.StatusChanged += Decoder_StatusChanged;
        _decoder2.ErrorOccurred += OnErrorOccurred;

        _messengerService.UnregisterAll(this);
        RegisterMessages();
    }

    public void Stop()
    {
        // Any frame arriving from now on is released instead of stored
        lock (_frameLock) _disposed = true;
        _isClosing = true;

        Unsubscribe();
        _messengerService.UnregisterAll(this);

        // Stop the FFmpeg threads (idempotent)
        _decoder.Stop();
        _decoder2.Stop();

        // Last, once no more frames can arrive
        ClearFrames();
    }

    private void Unsubscribe()
    {
        _decoder.FrameReady -= OnFrameReady;
        _decoder.StatusChanged -= Decoder_StatusChanged;
        _decoder.ErrorOccurred -= OnErrorOccurred;

        _decoder2.FrameReady -= OnFrameReady2;
        _decoder2.StatusChanged -= Decoder_StatusChanged;
        _decoder2.ErrorOccurred -= OnErrorOccurred;
    }

    public void Dispose() => Stop();

    // -------------------------------------------------------------------------
    // Decoder callbacks (called on the decoder threads)
    // -------------------------------------------------------------------------

    private void OnFrameReady(VideoFrame newFrame)
    {
        lock (_frameLock)
        {
            if (_disposed) { newFrame.Release(); return; }

            // Safe: a painter or snapshot would be holding this same lock
            _currentFrame?.Release();
            _currentFrame = newFrame;
        }

        _frameCount++;
        var elapsed = (DateTime.UtcNow - _fpsTimer).TotalSeconds;
        if (elapsed >= 1.0)
        {
            var fps = _frameCount / elapsed;
            _frameCount = 0;
            _fpsTimer = DateTime.UtcNow;
            MainThread.BeginInvokeOnMainThread(() => { if (!_disposed) Fps = fps; });
        }

        RequestRepaint();
    }

    private void OnFrameReady2(VideoFrame newFrame)
    {
        lock (_frameLock)
        {
            if (_disposed) { newFrame.Release(); return; }

            _currentFrame2?.Release();
            _currentFrame2 = newFrame;
        }

        RequestRepaint();
    }

    private void Decoder_StatusChanged(string status)
    {
        if (_disposed) return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_disposed) return;   // re-check: the window may have closed while queued

            StatusText = status;
            IsStreaming = status.StartsWith("●");
            IsBusy = status.StartsWith("Init") || status.StartsWith("Connect");
        });
    }

    private void OnErrorOccurred(string error)
    {
        if (_disposed) return;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            if (_disposed) return;

            StatusText = $"Stream Error: {error}";
            IsBusy = false;
            IsStreaming = false;
        });
    }

    // -------------------------------------------------------------------------
    // Commands — video control
    // -------------------------------------------------------------------------

    [RelayCommand]
    private void DisplayDualVideo()
    {
        if (_disposed) return;

        _isDualStream = true;
        ClearFrames();

        StatusText = "Connecting dual stream...";
        IsBusy = true;

        _decoder.Start(RtspVideoUrl);
        _decoder2.Start(RtspFLIRUrl);
    }

    [RelayCommand]
    private void DisplayStandardVideo()
    {
        if (_disposed) return;

        _isDualStream = false;
        _decoder2.Stop();
        StartStream(RtspVideoUrl);
    }

    [RelayCommand]
    private void DisplayFLIRVideo()
    {
        if (_disposed) return;

        _isDualStream = false;
        _decoder2.Stop();
        StartStream(RtspFLIRUrl);
    }

    [RelayCommand]
    private void StopVideo()
    {
        _isDualStream = false;
        _decoder.Stop();
        _decoder2.Stop();
        ClearFrames();

        MainThread.BeginInvokeOnMainThread(() => { if (!_disposed) Fps = 0; });
        RequestRepaint();
        StatusText = "Stopped";
    }

    // -------------------------------------------------------------------------
    // Commands — FLIR palette (all use Request/Response via the dispatcher)
    //
    // "TOM FLIR" uses Request/Response: we send "WRITE TEXT" and the server
    // echoes it back on the "TOM FLIR" channel with a CommandResponse body.
    // -------------------------------------------------------------------------

    [RelayCommand]
    private Task SetFlirWhitehot()
        => SetFlirPaletteAsync("White hot", FLIR.LUTtoWHITEHOT);

    [RelayCommand]
    private Task SetFlirRainbow()
        => SetFlirPaletteAsync("Rainbow", FLIR.LUTtoRAINBOW);

    [RelayCommand]
    private Task SetFlirBlackhot()
        => SetFlirPaletteAsync("Black hot", FLIR.LUTtoBLACKHOT);

    [RelayCommand]
    private Task SetFlirIronbow()
        => SetFlirPaletteAsync("Iron bow", FLIR.LUTtoIRONBOW);

    [RelayCommand]
    private Task SetFlirGlowbow()
        => SetFlirPaletteAsync("Glow bow", FLIR.LUTtoGLOBOW);

    private async Task SetFlirPaletteAsync(string paletteName, string lutCommand)
    {
        IsBusy = true;
        try
        {
            StatusText = $"Attempting to set FLIR to {paletteName}...";
            var result = await _dispatcher.SendAndWaitAsync(
                "TOM FLIR", "WRITE TEXT", lutCommand, _timeout);

            bool ok = IsSuccessResponse(result);

            StatusText = ok
                ? $"FLIR set to {paletteName}"
                : "Update failed — could not set colour palette";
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

    // -------------------------------------------------------------------------
    // Commands — snapshot
    //
    // The pixels are copied / composited inside UseFrames() (fast, holds the
    // frame lock), then the slow PNG encode + file write happens outside the
    // lock so the decoder is never blocked by disk I/O.
    // -------------------------------------------------------------------------

    [RelayCommand]
    private async Task TakeSnapShot()
    {
        StatusText = "Taking Snapshot...";
        IsBusy = true;

        try
        {
            if (_isDualStream)
                await SaveDualSnapshotAsync();
            else
                await SaveSingleSnapshotAsync();
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task SaveDualSnapshotAsync()
    {
        SKImage? image = null;

        UseFrames((f1, f2) =>
        {
            int w1 = f1?.Width ?? 0, h1 = f1?.Height ?? 0;
            int w2 = f2?.Width ?? 0, h2 = f2?.Height ?? 0;
            int totalWidth = w1 + w2;
            int totalHeight = Math.Max(h1, h2);

            if (totalWidth <= 0 || totalHeight <= 0) return;

            using var surface = SKSurface.Create(
                new SKImageInfo(totalWidth, totalHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
            var canvas = surface.Canvas;
            canvas.Clear(SKColors.Black);

            if (f1 is not null)
                DrawFrameToCanvas(canvas, f1, new SKRect(0, 0, w1, totalHeight));

            if (f2 is not null)
                DrawFrameToCanvas(canvas, f2, new SKRect(w1, 0, w1 + w2, totalHeight));

            image = surface.Snapshot();
        });

        if (image is null) return;

        try
        {
            using (image)
            {
                string path = Path.Combine(
                    AppState.SnapShotPath,
                    $"snap_dual_{DateTime.Now:yyyyMMdd_HHmmss}.png");

                using var png = image.Encode(SKEncodedImageFormat.Png, 95);
                await using var fs = File.Create(path);
                png.SaveTo(fs);
            }

            StatusText = "Dual Snapshot Saved";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Dual snapshot failed");
            StatusText = "Snapshot Failed";
        }
    }

    private async Task SaveSingleSnapshotAsync()
    {
        SKImage? image = null;

        UseFrames((f, _) =>
        {
            if (f is null) return;

            var info = new SKImageInfo(
                f.Width, f.Height, SKColorType.Bgra8888, SKAlphaType.Premul);

            // Copies the pixels, so the image stays valid after the frame is released
            image = SKImage.FromPixelCopy(
                info, new ReadOnlySpan<byte>(f.Data, 0, f.DataLength), f.Stride);
        });

        if (image is null) return;

        try
        {
            using (image)
            {
                string path = Path.Combine(
                    AppState.SnapShotPath,
                    $"snap_{DateTime.Now:yyyyMMdd_HHmmss}.png");

                using var png = image.Encode(SKEncodedImageFormat.Png, 95);
                await using var fs = File.Create(path);   // Create (not OpenWrite) truncates existing files
                png.SaveTo(fs);
            }

            StatusText = "Snapshot Saved";
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Snapshot failed");
            StatusText = "Snapshot Failed";
        }
    }

    // Mirrors the letterboxing logic in PeriscopePage.xaml.cs.
    // Must only be called from inside UseFrames().
    private static void DrawFrameToCanvas(SKCanvas canvas, VideoFrame frame, SKRect destRect)
    {
        float scaleX = destRect.Width / frame.Width;
        float scaleY = destRect.Height / frame.Height;
        float scale = Math.Min(scaleX, scaleY);

        float drawW = frame.Width * scale;
        float drawH = frame.Height * scale;
        float offsetX = destRect.Left + (destRect.Width - drawW) / 2f;
        float offsetY = destRect.Top + (destRect.Height - drawH) / 2f;

        var centredRect = new SKRect(offsetX, offsetY, offsetX + drawW, offsetY + drawH);

        var handle = GCHandle.Alloc(frame.Data, GCHandleType.Pinned);
        try
        {
            using var bmp = new SKBitmap();
            bmp.InstallPixels(
                new SKImageInfo(frame.Width, frame.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                handle.AddrOfPinnedObject(),
                frame.Stride);

            canvas.DrawBitmap(bmp, centredRect);
        }
        finally
        {
            handle.Free();
        }
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private void StartStream(string? url)
    {
        if (_disposed) return;

        if (string.IsNullOrWhiteSpace(url))
        {
            StatusText = "Please enter a valid RTSP URL.";
            return;
        }

        ClearFrames();

        StatusText = "Connecting...";
        IsBusy = true;

        _decoder.Start(url);
    }

    private void SetStatus(string text)
    {
        try
        {
            if (MainThread.IsMainThread) StatusText = text;
            else MainThread.BeginInvokeOnMainThread(() => { if (!_isClosing) StatusText = text; });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Exception updating Status");
        }
    }


    // -------------------------------------------------------------------------
    // Commands — navigation
    // -------------------------------------------------------------------------

    [RelayCommand]
    private void ClosePeriscopeWindow()
    {
        // Prevent duplicate close calls from TCP disconnects + UI button clicks
        if (Interlocked.Exchange(ref _closeRequested, 1) == 1)
            return;

        // Sets _isClosing, detaches handlers, stops the decoders and releases
        // frames BEFORE the window and canvas are torn down.
        Stop();

        StatusText = string.Empty;

        MainThread.BeginInvokeOnMainThread(() =>
        {
            var windowToClose = Application.Current?.Windows
                .FirstOrDefault(w => w.Page is PeriscopePage ||
                                     (w.Page is NavigationPage nav && nav.CurrentPage is PeriscopePage));

            if (windowToClose is not null)
            {
                Application.Current?.CloseWindow(windowToClose);
            }
        });
    }
}