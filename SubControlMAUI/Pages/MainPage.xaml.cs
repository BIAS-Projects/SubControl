namespace SubControlMAUI.Pages;

using SkiaSharp;
using SkiaSharp.Views.Maui;
using SubControlMAUI.Services;
using SubControlMAUI.ViewModels;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

public partial class MainPage : ContentPage
{


    MainViewModel _viewModel;

    public double ButtonSizeScalingFactor { get; set; } = 0.1;

    public double LayoutSizeScalingFactor { get; set; } = 5;

    private bool _initialPowerCheckDone;

    public MainPage(MainViewModel viewModel)
    {
        InitializeComponent();
        this._viewModel = viewModel;
        BindingContext = _viewModel;

        this.SizeChanged += OnSizeChanged;
        _viewModel.SwitchesResyncRequested += OnSwitchesResyncRequested;
    }



    protected override async void OnAppearing()
    {
        base.OnAppearing();

        if (_initialPowerCheckDone) return;       // first display only
        _initialPowerCheckDone = true;
        await _viewModel.GetConfig();
        await _viewModel.CheckInitialPowerStateAsync();
    }

    void OnSizeChanged(object? sender, EventArgs e)
    {
        _viewModel.ButtonSize = this.Width * ButtonSizeScalingFactor;
        _viewModel.LayoutSpacing = this.Width * LayoutSizeScalingFactor;

    }

    private void OnThemeSwitchToggled(object sender, ToggledEventArgs e)
    {
        if (BindingContext is MainViewModel vm)
            vm.ToggleThemeCommand.Execute(e.Value);
    }

    // Forces every switch back to the ViewModel's real state. Called after each switch
    // operation (success or failure). Setting a switch to the value it should have pushes
    // that value into the ViewModel setter, which ignores it because it matches the
    // current state, so this can't trigger another operation.
    private void OnSwitchesResyncRequested()
    {
        SystemPowerSwitch.IsToggled = _viewModel.IsSystemPowerOn;
        ConnectSwitch.IsToggled = _viewModel.IsConnectSwitchOn;

        VideoPowerSwitch.IsToggled = _viewModel.IsVideoPowerOn;
        VideoEnableSwitch.IsToggled = _viewModel.IsVideoEnabled;

        RotatorPowerSwitch.IsToggled = _viewModel.IsRotatorPowerOn;
        RotatorEnableSwitch.IsToggled = _viewModel.IsRotatorEnabled;

        SliderPowerSwitch.IsToggled = _viewModel.IsSliderPowerOn;
        SliderEnableSwitch.IsToggled = _viewModel.IsSliderEnabled;

        ClawPowerSwitch.IsToggled = _viewModel.IsClawPowerOn;
        ClawEnableSwitch.IsToggled = _viewModel.IsClawEnabled;
    }

}