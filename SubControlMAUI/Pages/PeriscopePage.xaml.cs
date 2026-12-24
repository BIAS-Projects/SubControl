using SkiaSharp;
using SkiaSharp.Views.Maui;
using SubControlMAUI.Services;
using SubControlMAUI.ViewModels;
using System.Runtime.InteropServices;

namespace SubControlMAUI.Pages;

public partial class PeriscopePage : ContentPage
{
    private readonly PeriscopeViewModel _viewModel;

    // Set while the page is on screen; lets OnAppearing notice that the page
    // went away while InitializeAsync() was still awaiting.
    private volatile bool _isAppearing;

    private bool _closed;

    public double ButtonSizeScalingFactor { get; set; } = 0.1;

    public double LayoutSizeScalingFactor { get; set; } = 5;

    private readonly SKPaint _videoPaint = new()
    {
        FilterQuality = SKFilterQuality.Low,
        IsAntialias = false
    };

    void OnSizeChanged(object sender, EventArgs e)
    {
        _viewModel.ButtonSize = this.Width * ButtonSizeScalingFactor;
        _viewModel.LayoutSpacing = this.Width * LayoutSizeScalingFactor;
    }

    public PeriscopePage(PeriscopeViewModel vm)
    {
        InitializeComponent();

        BindingContext = vm;
        _viewModel = vm;

        // FrameInvalidated is subscribed in OnAppearing and unsubscribed in
        // Cleanup(), so a closed page never receives repaint requests.
    }

    // -------------------------------------------------------------------------
    // Lifecycle
    // -------------------------------------------------------------------------

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_closed) return;
        _isAppearing = true;

        try
        {
            await _viewModel.InitializeAsync();

            // The page may have been closed while we were awaiting
            if (!_isAppearing) return;

            _viewModel.FrameInvalidated -= OnFrameInvalidated;
            _viewModel.FrameInvalidated += OnFrameInvalidated;
            _viewModel.Start();
        }
        catch (Exception ex)
        {
            // async void: never let an exception escape
            System.Diagnostics.Debug.WriteLine($"PeriscopePage.OnAppearing failed: {ex}");
        }
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();
        _isAppearing = false;
        Cleanup();
    }



    public void Shutdown()
    {
        if (_closed) return;
        _closed = true;
        _isAppearing = false;
        _viewModel.StatusText = string.Empty;
        Cleanup();                    // stops the decoders and releases frames
        BindingContext = null;
        this.DisconnectHandlers();
    }

    // Safety net: on some platforms OnDisappearing isn't guaranteed when the
    // whole window is closed, but the handler is always disconnected.
    protected override void OnHandlerChanging(HandlerChangingEventArgs args)
    {
        if (args.NewHandler is null)
        {
            _isAppearing = false;
            Cleanup();
        }

        base.OnHandlerChanging(args);
    }

    // Safe to call more than once (ViewModel.Stop() is idempotent).
    private void Cleanup()
    {
        _viewModel.FrameInvalidated -= OnFrameInvalidated;
        _viewModel.Stop();
    }

    // -------------------------------------------------------------------------
    // Rendering
    // -------------------------------------------------------------------------

    // Raised by the ViewModel on the UI thread (already coalesced)
    private void OnFrameInvalidated()
    {
        // The native view is gone once the handler is detached
        if (CanvasView.Handler is null) return;

        CanvasView.InvalidateSurface();
    }

    private void OnPaintSurface(object sender, SKPaintSurfaceEventArgs e)
    {
        var canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Black);

        float width = e.Info.Width;
        float height = e.Info.Height;
        bool dual = _viewModel.IsDualStream;

        // Frames are only valid inside this callback: the ViewModel holds its
        // frame lock while we draw, so the decoder can't recycle a buffer
        // mid-draw. After Stop() the callback is simply not invoked and the
        // canvas stays black.
        _viewModel.UseFrames((frame1, frame2) =>
        {
            if (dual)
            {
                DrawFrame(canvas, frame1, new SKRect(0, 0, width / 2f, height));
                DrawFrame(canvas, frame2, new SKRect(width / 2f, 0, width, height));
            }
            else
            {
                DrawFrame(canvas, frame1, new SKRect(0, 0, width, height));
            }
        });
    }

    private void DrawFrame(SKCanvas canvas, VideoFrame? frame, SKRect destRect)
    {
        if (frame is null) return;

        var info = new SKImageInfo(frame.Width, frame.Height,
            SKColorType.Bgra8888, SKAlphaType.Premul);

        // Calculate letterboxed rect within destRect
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
            // The bitmap points at the pooled buffer, so it must be disposed
            // before the frame lock is released (i.e. before we return).
            using var bmp = new SKBitmap();
            bmp.InstallPixels(info, handle.AddrOfPinnedObject(), frame.Stride);
            canvas.DrawBitmap(bmp, centredRect, _videoPaint);
        }
        finally
        {
            handle.Free();
        }
    }
}