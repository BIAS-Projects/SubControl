using SubControlMAUI.ViewModels;
using static Microsoft.Maui.LifecycleEvents.WindowsLifecycle;

namespace SubControlMAUI.Pages;

public partial class SliderPage : ContentPage
{
    private readonly SliderViewModel _viewModel;

    private bool _closed;

    public SliderPage(SliderViewModel viewModel)
    {
        InitializeComponent();

        _viewModel = viewModel;

        BindingContext = _viewModel;

    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_closed) return;          // don't restart during teardown
        _viewModel.OnAppearing();
    }

    protected override void OnDisappearing()
    {
        base.OnDisappearing();

        _viewModel.OnDisappearing();
    }
    public void Shutdown()
    {
        if (_closed) return;
        _closed = true;

        _viewModel.OnDisappearing();  // stop timers/polling even if the event never fires
        BindingContext = null;
        this.DisconnectHandlers();
    }

}