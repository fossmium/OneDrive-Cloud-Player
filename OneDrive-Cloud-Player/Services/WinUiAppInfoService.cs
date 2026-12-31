using System.Reflection;
using OneDrive_Cloud_Player.Core.Abstractions;

namespace OneDrive_Cloud_Player.Services
{
    public sealed class WinUiAppInfoService : IAppInfoService
    {
        public string DisplayName { get; }
        public string Version { get; }

        public WinUiAppInfoService()
        {
            Assembly assembly = Assembly.GetExecutingAssembly();
            AssemblyProductAttribute? product = assembly.GetCustomAttribute<AssemblyProductAttribute>();
            DisplayName = !string.IsNullOrWhiteSpace(product?.Product)
                ? product.Product
                : "Cloud Player for OneDrive";

            System.Version? version = assembly.GetName().Version;
            Version = version is not null
                ? $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}"
                : "1.3.0.0";
        }
    }
}
