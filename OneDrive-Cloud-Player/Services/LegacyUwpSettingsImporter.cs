using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OneDrive_Cloud_Player.Core.Services;
using Windows.Foundation.Collections;
using Windows.Storage;

namespace OneDrive_Cloud_Player.Services
{
    /// <summary>
    /// Reads legacy UWP preferences from <see cref="ApplicationData.Current"/> during an MSIX upgrade
    /// so existing users keep their volume and subtitle preferences when migrating to settings.json.
    /// </summary>
    public static class LegacyUwpSettingsImporter
    {
        private const int AppModelErrorNoPackage = 15700;

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, StringBuilder? packageFullName);

        private static bool HasPackageIdentity()
        {
            int length = 0;
            return GetCurrentPackageFullName(ref length, null) != AppModelErrorNoPackage;
        }

        public static JsonSettingsService.InitialSettings? TryRead()
        {
            if (!HasPackageIdentity())
            {
                return null;
            }

            try
            {
                IPropertySet values = ApplicationData.Current.LocalSettings.Values;

                int? mediaVolume = null;
                if (values.TryGetValue("MediaVolume", out object? volumeObj) && volumeObj is not null)
                {
                    mediaVolume = Convert.ToInt32(volumeObj);
                }

                bool? showDefaultSubtitles = null;
                if (values.TryGetValue("ShowDefaultSubtitles", out object? subtitlesObj) && subtitlesObj is bool boolValue)
                {
                    showDefaultSubtitles = boolValue;
                }

                if (mediaVolume is null && showDefaultSubtitles is null)
                {
                    return null;
                }

                return new JsonSettingsService.InitialSettings(mediaVolume, showDefaultSubtitles);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to read legacy UWP LocalSettings: {ex.Message}");
                return null;
            }
        }
    }
}
