using System.Runtime.InteropServices;

namespace PopCornAirplay;

/// <summary>
/// Starts the Windows Wireless Display (Connect) app, which owns the Miracast
/// receiver on Windows. The desktop WPF process cannot host the OS Miracast
/// media source itself, so the mirrored picture is shown in Windows' own window.
/// </summary>
internal static class WirelessDisplayLauncher
{
    private const string ReceiverAppUserModelId =
        "Microsoft.PPIProjection_cw5n1h2txyewy!Microsoft.PPIProjection";

    private static readonly Guid ApplicationActivationManagerClassId =
        new("45BA127D-10A8-46EA-8AB7-56EA9078943C");

    [ComImport]
    [Guid("2E941141-7F97-4756-BA1D-9DECDE894A3D")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IApplicationActivationManager
    {
        [PreserveSig]
        int ActivateApplication(
            [In, MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [In, MarshalAs(UnmanagedType.LPWStr)] string? arguments,
            [In] uint options,
            [Out] out uint processId);

        [PreserveSig]
        int ActivateForFile(
            [In, MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [In] IntPtr itemArray,
            [In, MarshalAs(UnmanagedType.LPWStr)] string? verb,
            [Out] out uint processId);

        [PreserveSig]
        int ActivateForProtocol(
            [In, MarshalAs(UnmanagedType.LPWStr)] string appUserModelId,
            [In] IntPtr itemArray,
            [Out] out uint processId);
    }

    public static bool TryLaunch(out string error)
    {
        object? manager = null;
        error = string.Empty;
        try
        {
            var managerType = Type.GetTypeFromCLSID(ApplicationActivationManagerClassId, throwOnError: true);
            manager = Activator.CreateInstance(managerType!)
                ?? throw new InvalidOperationException("Windows could not create the application activation manager.");
            if (manager is not IApplicationActivationManager activationManager)
                throw new InvalidOperationException("Windows returned an unexpected activation manager.");

            int result = activationManager.ActivateApplication(ReceiverAppUserModelId, null, 0, out _);
            if (result >= 0) return true;

            error = $"Windows Wireless Display activation failed (HRESULT 0x{result:X8}).";
            return false;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (manager is not null && Marshal.IsComObject(manager))
            {
                try { Marshal.ReleaseComObject(manager); }
                catch { /* The activation result is more useful than cleanup errors. */ }
            }
        }
    }
}
