namespace OneDrive_Cloud_Player.Core.Services;

public static class AppStoragePaths
{
    public static string GetAppDataDirectory()
    {
        string baseDir = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string appDir = Path.Combine(baseDir, "OneDrive-Cloud-Player");
        Directory.CreateDirectory(appDir);
        return appDir;
    }
}
