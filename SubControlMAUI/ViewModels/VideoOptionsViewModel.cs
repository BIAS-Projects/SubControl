using CommunityToolkit.Maui.Core;
using CommunityToolkit.Maui.Storage;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using SubControlMAUI.Models;
using SubControlMAUI.Services;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace SubControlMAUI.ViewModels
{
    public partial class VideoOptionsViewModel : BaseViewModel
    {
        private readonly IMessenger _messenger;
        private readonly ILogger<VideoOptionsViewModel> _logger;
        private readonly ApplicationStateService _applicationStateService;
        private SQLiteService _sqliteService;


        private readonly IFolderPicker _folderPicker;

        public VideoOptionsViewModel(
            IMessenger messenger,
            ILogger<VideoOptionsViewModel> logger,
            ApplicationStateService applicationStateService,
            SQLiteService sqliteService,
            IFolderPicker folderPicker)
        {
            Title = "Video Options";
            _messenger = messenger;
            _logger = logger;
            _applicationStateService = applicationStateService;
            _sqliteService = sqliteService;
            _folderPicker = folderPicker;

            FilePath = _applicationStateService.SnapShotPath;
        }

        [ObservableProperty]
        public partial string FilePath { get; set; } = string.Empty;


        [ObservableProperty]
        public partial string StatusText { get; set; } = string.Empty;

        public bool CanSave = true;



        static async Task<bool> ArePermissionsGranted()
        {

                var readPermissionStatus = await Permissions.RequestAsync<Permissions.StorageRead>();
                var writePermissionStatus = await Permissions.RequestAsync<Permissions.StorageWrite>();

                if (readPermissionStatus is PermissionStatus.Granted
                    && writePermissionStatus is PermissionStatus.Granted)
                {
                    return true;
                }

                return false;

        }




        [RelayCommand]
        async Task PickFolderInstance(CancellationToken cancellationToken)
        {
            IsBusy = true;
            if (!await ArePermissionsGranted())
            {
                StatusText = "File access permissions not granted";
                return;
            }

            var folderPickerInstance = new FolderPickerImplementation();
            try
            {
                var folderPickerResult = await folderPickerInstance.PickAsync(cancellationToken);
                folderPickerResult.EnsureSuccess();

                FilePath = folderPickerResult.Folder.Path;
            }
            catch (Exception e)
            {
                StatusText = $"Folder is not picked, {e.Message}";
            }
            finally
            { IsBusy = false; }
        }



        [RelayCommand]
        private async Task Save()
        {
            IsBusy = true;
            try
            {
                if(String.IsNullOrEmpty(FilePath))
                {
                    StatusText = "The file path is null or empty";
                    return;
                }
                _applicationStateService.SnapShotPath = FilePath;
                _sqliteService.Config.SnapShotPath = FilePath;


                if (await _sqliteService.SaveConfigAsync(true) == 1)
                {
                    StatusText = "Settings saved";
                }
                else
                {
                    StatusText = "Error saving settings";
                }


            }
            finally
            {
                IsBusy = false;
            }
        }

        [RelayCommand]
        private async Task GoBack()
        {
            StatusText = string.Empty;
            await Shell.Current.GoToAsync("..");
        }
    }
}