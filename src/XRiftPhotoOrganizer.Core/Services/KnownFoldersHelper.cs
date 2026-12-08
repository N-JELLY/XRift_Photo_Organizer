using System.Runtime.InteropServices;

namespace XRiftPhotoOrganizer.Core.Services;

public static class KnownFoldersHelper
{
    private static readonly Guid DownloadsFolderGuid = new("374DE290-123F-4565-9164-39C4925E467B");

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(
        [MarshalAs(UnmanagedType.LPStruct)] Guid rfid,
        uint dwFlags,
        IntPtr hToken,
        out IntPtr ppszPath);

    public static string GetDefaultDownloadsFolder()
    {
        if (OperatingSystem.IsWindows())
        {
            IntPtr pathPtr = IntPtr.Zero;
            try
            {
                int hr = SHGetKnownFolderPath(DownloadsFolderGuid, 0, IntPtr.Zero, out pathPtr);
                if (hr == 0 && pathPtr != IntPtr.Zero)
                {
                    string? path = Marshal.PtrToStringUni(pathPtr);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        return path;
                    }
                }
            }
            catch
            {
                // Fall back to user profile path below.
            }
            finally
            {
                if (pathPtr != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(pathPtr);
                }
            }
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(userProfile, "Downloads");
    }

    public static string GetDefaultXRiftPicturesFolder()
    {
        var candidates = new List<string>();

        string? oneDrive = Environment.GetEnvironmentVariable("OneDrive");
        if (!string.IsNullOrWhiteSpace(oneDrive))
        {
            candidates.Add(Path.Combine(oneDrive, "Pictures", "XRift"));
        }

        string? oneDriveConsumer = Environment.GetEnvironmentVariable("OneDriveConsumer");
        if (!string.IsNullOrWhiteSpace(oneDriveConsumer))
        {
            candidates.Add(Path.Combine(oneDriveConsumer, "Pictures", "XRift"));
        }

        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            candidates.Add(Path.Combine(userProfile, "OneDrive", "Pictures", "XRift"));
        }

        string myPictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        if (!string.IsNullOrWhiteSpace(myPictures))
        {
            candidates.Add(Path.Combine(myPictures, "XRift"));
        }

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Directory.Exists(candidate))
            {
                return candidate;
            }
        }

        foreach (string candidate in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string? parent = Path.GetDirectoryName(candidate);
            if (!string.IsNullOrWhiteSpace(parent) && Directory.Exists(parent))
            {
                return candidate;
            }
        }

        return candidates.FirstOrDefault() ?? Path.Combine(userProfile, "Pictures", "XRift");
    }

    public static string GetDefaultAppDataDirectory()
    {
        string appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        return Path.Combine(appData, "XRiftPhotoOrganizer");
    }
}
