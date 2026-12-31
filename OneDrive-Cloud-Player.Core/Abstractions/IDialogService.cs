namespace OneDrive_Cloud_Player.Core.Abstractions;

public interface IDialogService
{
    Task ShowInfoAsync(string title, string content, string closeButtonText = "Ok");
}
