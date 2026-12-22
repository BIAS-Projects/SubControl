
using CommunityToolkit.Maui;
using CommunityToolkit.Maui.Storage;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Maui.LifecycleEvents;
using SkiaSharp.Views.Maui.Controls.Hosting;
using SubControlMAUI.Pages;
using SubControlMAUI.Services;
using SubControlMAUI.ViewModels;

namespace SubControlMAUI
{
    public static class MauiProgram
    {
        public static MauiApp CreateMauiApp()
        {




            // Call this FIRST before any FFmpeg service is registered or resolved
            RtspFrameDecoder.InitialiseFfmpeg();

            var builder = MauiApp.CreateBuilder();
            builder
                .UseMauiApp<App>()
                .UseSkiaSharp()
                .UseMauiCommunityToolkit()
                    .ConfigureMauiHandlers(handlers =>
                    {
                        #if WINDOWS
                            handlers.AddHandler<Microsoft.Maui.Controls.Picker, 
                            Platforms.Windows.CustomPickerHandler>();
                        #endif
                    })
                .ConfigureFonts(fonts =>
                {
                    fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
                    fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
                });

#if DEBUG
    		builder.Logging.AddDebug();
#endif
            builder.Services.AddSingleton<Pages.MainPage>();
            builder.Services.AddSingleton<MainViewModel>();

            builder.Services.AddSingleton<ConfigMenuPage>();
            builder.Services.AddSingleton<ConfigMenuViewModel>();

            builder.Services.AddSingleton<SettingsPage>();
            builder.Services.AddSingleton<SettingsViewModel>();

            builder.Services.AddSingleton<Comms>();
            builder.Services.AddSingleton<CommsViewModel>();

            builder.Services.AddSingleton<AppShell>();
          //  builder.Services.AddSingleton<AppShellViewModel>();



            builder.Services.AddSingleton<I2CSettingsPage>();
            builder.Services.AddSingleton<I2CSettingsViewModel>();

            builder.Services.AddSingleton<RS232SettingsPage>();
            builder.Services.AddSingleton<RS232SettingsViewModel>();

            builder.Services.AddSingleton<PeriscopeCommandSettingsPage>();
            builder.Services.AddSingleton<PeriscopeCommandViewModel>();

            builder.Services.AddSingleton<FeatureOptionsPage>();
            builder.Services.AddSingleton<FeatureOptionViewModel>();

            builder.Services.AddSingleton<PeriscopePage>();
            builder.Services.AddSingleton<PeriscopeViewModel>();

            builder.Services.AddSingleton<VideoConfigPage>();
            builder.Services.AddSingleton<VideoConfigViewModel>();

            builder.Services.AddSingleton<TechPage>();
            builder.Services.AddSingleton<TechViewModel>();

            builder.Services.AddSingleton<RotatorPage>();
            builder.Services.AddSingleton<RotatorViewModel>();

            builder.Services.AddSingleton<RotatorOptionsPage>();
            builder.Services.AddSingleton<RotatorOptionsViewModel>();

            builder.Services.AddSingleton<USBConfigMenuPage>();
            builder.Services.AddSingleton<USBConfigMenuViewModel>();

            builder.Services.AddSingleton<VideoOptionsPage>();
            builder.Services.AddSingleton<VideoOptionsViewModel>();

            builder.Services.AddSingleton<PiPage>();
            builder.Services.AddSingleton<PiViewModel>();

            builder.Services.AddSingleton<ConsolePage>();
            builder.Services.AddSingleton<ConsoleViewModel>();

            builder.Services.AddSingleton<LogsPage>();
            builder.Services.AddSingleton<LogsViewModel>();

            builder.Services.AddSingleton<SliderPage>();
            builder.Services.AddSingleton<SliderViewModel>();

            builder.Services.AddSingleton<ClawPage>();
            builder.Services.AddSingleton<ClawViewModel>();

            builder.Services.AddSingleton<SQLiteService>();

            builder.Services.AddSingleton<SshService>();

            builder.Services.AddSingleton<IAlertService, AlertService>();

            builder.Services.AddSingleton<TcpSocketService>();
            builder.Services.AddSingleton<IMessenger>(StrongReferenceMessenger.Default);

            builder.Services.AddTransient<IRtspFrameDecoder, RtspFrameDecoder>();

            builder.Services.AddSingleton<INavigationService, NavigationService>();

            builder.Services.AddSingleton<ApplicationStateService>();

            builder.Services.AddTransient<CommandDispatcherService>();


            // Register the FolderPicker as a singleton
            builder.Services.AddSingleton<IFolderPicker>(FolderPicker.Default);


            //  Handles 0x80070490  exception MAUI bug
            builder.ConfigureLifecycleEvents(events =>
            {
#if WINDOWS
                events.AddWindows(windows =>
                {
                    windows.OnWindowCreated(nativeWindow =>
                    {
                        // Keep custom titlebar on the primary window (Windows[0]),
                        // but use the standard system titlebar on secondary windows to prevent 0x80070490 on close
                        if (Application.Current?.Windows.Count > 1)
                        {
                            nativeWindow.ExtendsContentIntoTitleBar = false;
                        }
                    });
                });
#endif
            });

            return builder.Build();
        }


    }
}
