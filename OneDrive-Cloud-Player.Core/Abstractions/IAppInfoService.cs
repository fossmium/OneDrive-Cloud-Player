namespace OneDrive_Cloud_Player.Core.Abstractions;

public interface IAppInfoService
{
    string DisplayName { get; }
    string Version { get; }
}
