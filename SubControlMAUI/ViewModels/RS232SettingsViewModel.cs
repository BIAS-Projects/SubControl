using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using SubControlMAUI.Services;
using System;
using System.Collections.Generic;
using System.Text;

namespace SubControlMAUI.ViewModels
{
    public partial class RS232SettingsViewModel : BaseViewModel
    {
        IAlertService _alertService;
        SQLiteService _sqlLiteService;
        IMessenger _messenger;
        ILogger<RS232SettingsViewModel> _logger;

        public RS232SettingsViewModel(IAlertService alertService, SQLiteService sqlLiteService, IMessenger messenger,
        ILogger<RS232SettingsViewModel> logger) 
        {
            Title = "RS232 Settings";
            _alertService = alertService;
            _sqlLiteService = sqlLiteService;
            _messenger = messenger;
            _logger = logger;
            LoadSettings();
        }


        [ObservableProperty]
        public partial string SelectedCommPort { get; set; } = string.Empty;

        [ObservableProperty]
        public partial List<string> CommPortList { get; set; } = new List<string>();

        [ObservableProperty]
        public partial List<string> BaudRateList { get; set; } = new List<string>();

        [ObservableProperty]
        public partial string SelectedBaudRate { get; set; } = string.Empty;

        [ObservableProperty]
        public partial List<string> ParityList { get; set; } = new List<string>();

        [ObservableProperty]
        public partial string SelectedParity { get; set; } = string.Empty;

        [ObservableProperty]
        public partial List<string> DataBitsList { get; set; } = new List<string>();

        [ObservableProperty]
        public partial string SelectedDataBits { get; set; } = string.Empty;

        [ObservableProperty]
        public partial List<string> StopBitsList { get; set; } = new List<string>();

        [ObservableProperty]
        public partial string SelectedStopBits { get; set; } = string.Empty;

        [ObservableProperty]
        public partial List<string> FlowControlList { get; set; } = new List<string>();

        [ObservableProperty]
        public partial string SelectedFlowControl { get; set; } = string.Empty;

        [RelayCommand]
        async Task Save()
        {
            if (await ValidateSettings())
            {
                _sqlLiteService.Config.Rs232Port = SelectedCommPort;
                _sqlLiteService.Config.BaudRate = Int32.Parse(SelectedBaudRate);
                _sqlLiteService.Config.Parity = SelectedParity;
                _sqlLiteService.Config.DataBits = Int32.Parse(SelectedDataBits);
                _sqlLiteService.Config.StopBits = SelectedStopBits;
                _sqlLiteService.Config.FlowControl = SelectedFlowControl;
                //_sqlLiteService.config.PeriscopeUpCommand = UpCommand;
                //_sqlLiteService.config.PeriscopeDownCommand = DownCommand;
                //_sqlLiteService.config.CutterLeftCommand = LeftCommand;
                //_sqlLiteService.config.CutterRightCommand = RightCommand;
                if (await _sqlLiteService.SaveConfigAsync(true) == 1)
                {
                    await _alertService.ShowAlertAsync("Informarion", $"Settings Saved Successfully", "OK");
                }
                else
                {
                    await _alertService.ShowAlertAsync("Error", $"Error Saving Settings: {_sqlLiteService.LastError}", "OK");
                }
            }
        }

        private async Task<bool> ValidateSettings()
        {
            return true;
        }

        private void LoadSettings()
        {

            SelectedCommPort = _sqlLiteService.Config.Rs232Port;
            CommPortList = new List<string> { "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "COM10" };
            SelectedBaudRate = _sqlLiteService.Config.BaudRate.ToString();
            BaudRateList = new List<string> { "1200", "2400", "4800", "9600", "19200", "38400", "57600", "115200" };
            SelectedParity = _sqlLiteService.Config.Parity;
            ParityList = new List<string> { "None", "Even", "Odd", "Mark", "Space" };
            SelectedDataBits = _sqlLiteService.Config.DataBits.ToString();
            DataBitsList = new List<string> { "5", "6", "7", "8" };
            SelectedStopBits = _sqlLiteService.Config.StopBits;
            StopBitsList = new List<string> { "None", "One", "OnePointFive", "Two" };
            SelectedFlowControl = _sqlLiteService.Config.FlowControl;
            FlowControlList = new List<string> { "None", "XOnXOff", "Hardware" };

        }

    }
}
