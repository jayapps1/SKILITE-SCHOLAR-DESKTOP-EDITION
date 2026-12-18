using System.Reflection;
using System.Runtime.InteropServices;
using SkiliteScholar.Application.About;

namespace SkiliteScholar.Desktop.Hosting;

internal static class ApplicationInfoFactory
{
    public static ApplicationInfo Create()
    {
        var assembly = typeof(App).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        var version = informational?.Split('+')[0] ?? assembly.GetName().Version?.ToString(3) ?? "1.0.0";

        return new ApplicationInfo(
            ProductName: "Skilite Scholar",
            Edition: "Desktop Edition",
            Version: version,
            RuntimeVersion: RuntimeInformation.FrameworkDescription,
            OperatingSystem: RuntimeInformation.OSDescription,
            Architecture: RuntimeInformation.ProcessArchitecture.ToString());
    }
}
