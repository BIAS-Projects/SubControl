using SubControlMAUI.ViewModels;

namespace SubControlMAUI.Pages;

public partial class RotatorPage : ContentPage
{
    private readonly RotatorViewModel _viewModel;

    private bool _closed;

    public RotatorPage(RotatorViewModel viewModel)
    {
        InitializeComponent();
        _viewModel = viewModel;
        BindingContext = _viewModel;

        _viewModel.RefreshGaugeView = () => MainThread.BeginInvokeOnMainThread(() =>
        {
            if (!_closed) GaugeView.Invalidate(); 
        });
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (!_closed) _viewModel.OnAppearing();   // don't restart during teardown
    }


    protected override void OnDisappearing()
    {
        base.OnDisappearing();

        _viewModel.OnDisappearing();
    }

    public void Shutdown()
    {
        _closed = true;
        _viewModel.RefreshGaugeView = null;
        _viewModel.OnDisappearing();
        BindingContext = null;        // stop updates from the long-lived ViewModel
        this.DisconnectHandlers();    // detach the native controls (.NET 9 or later)
    }
}