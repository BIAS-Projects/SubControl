using SubControlMAUI.Pages;

namespace SubControlMAUI;

public partial class App : Application
{
    private readonly AppShell _appShell;
    public static event Action? ThemeChanged;

    public App(AppShell appShell)
    {
        InitializeComponent();
        _appShell = appShell;


    }

    protected override Window CreateWindow(IActivationState? activationState)
    {
        var window = new Window(_appShell);

        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeChanged += (_, _) =>
            {
                ThemeChanged?.Invoke();
            };
        }

        window.Destroying += (sender, args) =>
        {
            // Take a snapshot (.ToList()) because closing windows modifies the Windows collection
            var childWindows = Application.Current?.Windows
                .Where(w => w != window)
                .ToList();

            if (childWindows is not null)
            {
                foreach (var childWindow in childWindows)
                {
                    Application.Current?.CloseWindow(childWindow);
                }
            }
        };


        return window;
    }
}