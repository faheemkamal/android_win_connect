using System.Runtime.InteropServices;

namespace PhoneBridge.App.Infrastructure;

/// <summary>
/// Whether the app runs with MSIX package identity. Bluetooth calling needs it: the
/// phoneLineTransportManagement capability only exists inside a package.
/// </summary>
public static class PackageInfo
{
    private const int AppModelErrorNoPackage = 15700;

    private static readonly Lazy<bool> Identity = new(() =>
    {
        try
        {
            int length = 0;
            int result = GetCurrentPackageFullName(ref length, null);
            return result != AppModelErrorNoPackage;
        }
        catch (EntryPointNotFoundException)
        {
            return false;
        }
    });

    public static bool HasIdentity => Identity.Value;

    public static string Version
    {
        get
        {
            if (HasIdentity)
            {
                try
                {
                    var v = Windows.ApplicationModel.Package.Current.Id.Version;
                    return $"{v.Major}.{v.Minor}.{v.Build}";
                }
                catch
                {
                    // fall through to the assembly version
                }
            }
            var version = typeof(PackageInfo).Assembly.GetName().Version;
            return version is null ? "0.0.0" : $"{version.Major}.{version.Minor}.{version.Build}";
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, char[]? packageFullName);
}
