using CommunityToolkit.Maui.Views;
using System.Collections.ObjectModel;

namespace SubControlMAUI.Popups;

public partial class ProgressPopup : Popup
{
    private readonly string _title;
    private readonly TaskCompletionSource _opened = new();

    public ObservableCollection<string> Messages { get; } = new();

    /// <summary>Completes once the popup is on screen, so it is safe to close.</summary>
    public Task WhenOpened => _opened.Task;

    public ProgressPopup(string title)
    {
        InitializeComponent();
        _title = title;
        TitleLabel.Text = title;
        MessagesView.ItemsSource = Messages;
        Opened += (_, _) => _opened.TrySetResult();
    }

    public void AddMessage(string text)
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Messages.Add(text);
            MessagesView.ScrollTo(Messages.Count - 1, position: ScrollToPosition.End, animate: false);
        });
    }

    /// <summary>Leaves the popup open and lets the user dismiss it.</summary>
    public void ShowFailed()
    {
        MainThread.BeginInvokeOnMainThread(() =>
        {
            Spinner.IsRunning = false;
            Spinner.IsVisible = false;
            TitleLabel.Text = $"{_title} - failed";
            CloseButton.IsVisible = true;
        });
    }

    private async void OnCloseClicked(object? sender, EventArgs e) => await CloseAsync();
}