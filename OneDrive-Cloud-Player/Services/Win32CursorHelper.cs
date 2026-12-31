using System.Runtime.InteropServices;

namespace OneDrive_Cloud_Player.Services
{
    /// <summary>
    /// Hides and restores the mouse cursor in WinUI 3 using Win32 ShowCursor.
    /// Tracks state because Win32 ShowCursor maintains an internal display counter.
    /// </summary>
    public sealed class Win32CursorHelper
    {
        [DllImport("user32.dll")]
        private static extern int ShowCursor(bool bShow);

        private bool _isHidden;

        public void Hide()
        {
            if (_isHidden)
            {
                return;
            }

            while (ShowCursor(false) >= 0)
            {
            }

            _isHidden = true;
        }

        public void Show()
        {
            if (!_isHidden)
            {
                return;
            }

            while (ShowCursor(true) < 0)
            {
            }

            _isHidden = false;
        }
    }
}
