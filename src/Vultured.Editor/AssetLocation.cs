using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Vultured.Editor;

internal static partial class AssetLocation
{
    internal static string Resolve(Workspace project, ProjectAssets assets, string key, bool folder)
    {
        if (File.GetAttributes(project.PathOnDisk).HasFlag(FileAttributes.ReparsePoint) ||
            File.GetAttributes(project.Assets).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("The project and its Assets folder must not be links.");

        var path = folder && key.Length == 0 ? project.Assets : assets.TextureFile(key);
        path = Path.GetFullPath(path);
        var attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException("Asset locations cannot be links.");
        if (attributes.HasFlag(FileAttributes.Directory) != folder)
            throw new IOException(folder ? "The asset folder no longer exists." : "The asset is not a file.");
        return path;
    }

    internal static void Open(string path, bool folder)
    {
        if (OperatingSystem.IsWindows() && !folder)
        {
            SelectWindowsFile(path);
            return;
        }

        var program = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")
            : OperatingSystem.IsMacOS() ? "/usr/bin/open" : "xdg-open";
        var start = new ProcessStartInfo(program) { UseShellExecute = false };
        if (!folder && OperatingSystem.IsMacOS()) start.ArgumentList.Add("-R");
        start.ArgumentList.Add(!folder && OperatingSystem.IsLinux() ? Path.GetDirectoryName(path)! : path);
        using var process = Process.Start(start);
    }

    private static void SelectWindowsFile(string path)
    {
        const int ApartmentThreaded = 2;
        const int ChangedMode = unchecked((int)0x80010106);
        var initialized = CoInitializeEx(0, ApartmentThreaded);
        if (initialized != ChangedMode) Marshal.ThrowExceptionForHR(initialized);
        nint item = 0;
        try
        {
            Marshal.ThrowExceptionForHR(SHParseDisplayName(path, 0, out item, 0, 0));
            // A fully qualified item with no selection array opens the parent and selects the file.
            Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, 0, 0));
        }
        finally
        {
            Marshal.FreeCoTaskMem(item);
            if (initialized >= 0) CoUninitialize();
        }
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, int mode);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHParseDisplayName(string name, nint context, out nint item, uint attributes, nint resultAttributes);

    [LibraryImport("shell32.dll")]
    private static partial int SHOpenFolderAndSelectItems(nint folder, uint count, nint items, uint flags);
}
