using CommunityToolkit.Mvvm.ComponentModel;
using SubControlMAUI.ViewModels;

namespace SubControlMAUI.Models
{
    public partial class Feature : ObservableObject
    {
        public enum Status
        {
            Unknown,
            CommOpen,
            CommClosed,
            Enabled,
            Disabled
        }


        public static string VideoName = "Video";
        public static string RotatorName = "Rotator";
        public static string SliderName = "Slider";

        public static string ClawName = "Claw";
        public static string TOMInput = "TOM Input";
        public static string TOMOutput = "TOM Output";
        public static string TOMAHRS = "TOM AHRS";
        public static string TOMGNSS = "TOM GNSS";
        public static string TOMFLIR = "TOM FLIR";

       // public static string Slider = "Slider";
        public static string PushNotification = "PUSH";
        public const string GpioUart0 = "GPIO_UART0"; // must match GpioUartOptions.FunctionName server-side

        [ObservableProperty]
        public partial string Name { get; set; } = String.Empty;

        [ObservableProperty]
        public partial bool IsFitted { get; set; } = false;

        [ObservableProperty]
        public partial bool IsCommPortOpen { get; set; } = false;

        [ObservableProperty]
        public partial bool IsEnabled { get; set; } = false;

        // Derived status
        public Status CurrentStatus
        {
            get
            {
                if (!IsFitted)
                    return Status.Unknown;

                if (!IsCommPortOpen)
                    return Status.CommClosed;

                if (IsEnabled)
                    return Status.Enabled;

                return Status.Disabled;
            }
        }

        // Notify UI when dependent properties change
        partial void OnIsFittedChanged(bool value)
        {
            OnPropertyChanged(nameof(CurrentStatus));
        }

        partial void OnIsCommPortOpenChanged(bool value)
        {
            OnPropertyChanged(nameof(CurrentStatus));
        }

        partial void OnIsEnabledChanged(bool value)
        {
            OnPropertyChanged(nameof(CurrentStatus));
        }
    }
}