using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ephir.Editor.Ui;

/// <summary>
/// The system's own "choose a folder" dialog: the common dialog on Windows, Finder's on macOS, and zenity or kdialog
/// on Linux. It runs off the frame loop, so the window keeps drawing while it is open.
/// </summary>
/// <example><code>
/// var folder = await FolderPicker.Pick("Open a project", startIn: "~/Games");
/// if (folder is not null) Open(folder);
/// </code></example>
public static class FolderPicker
{
    /// <summary>Thrown when this system has no folder dialog Ephir knows how to show.</summary>
    public sealed class UnavailableException(string message) : Exception(message);

    /// <summary>The folder the person chose, or null when they cancelled.</summary>
    public static Task<string?> Pick(string title, string? startIn = null)
    {
        var start = startIn is { Length: > 0 } && Directory.Exists(startIn) ? Path.GetFullPath(startIn) : null;
        if (OperatingSystem.IsWindows()) return OnStaThread(() => OperatingSystem.IsWindows() ? Windows.Pick(title, start) : null);
        if (OperatingSystem.IsMacOS()) return Task.Run(() => Mac(title, start));
        return Task.Run(() => Linux(title, start));
    }

    // ---------------------------------------------------------------- Linux

    static async Task<string?> Linux(string title, string? start)
    {
        var zenity = new List<string> { "--file-selection", "--directory", $"--title={title}" };
        if (start is not null) zenity.Add($"--filename={start.TrimEnd('/')}/");
        var (found, path) = await Run("zenity", zenity);
        if (found) return path;

        (found, path) = await Run("kdialog", ["--title", title, "--getexistingdirectory", start ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)]);
        if (found) return path;

        throw new UnavailableException("No folder dialog found: install zenity (or kdialog), or type the folder's path.");
    }

    static async Task<string?> Mac(string title, string? start)
    {
        static string Quote(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        var script = $"POSIX path of (choose folder with prompt \"{Quote(title)}\"" +
                     (start is null ? "" : $" default location (POSIX file \"{Quote(start)}\")") + ")";
        var (found, path) = await Run("osascript", ["-e", script]);
        return found ? path : throw new UnavailableException("osascript isn't there: type the folder's path.");
    }

    /// <summary>
    /// Runs a dialog program, whose output is the chosen path. Found is false when the program isn't installed;
    /// a null path means the person cancelled.
    /// </summary>
    static async Task<(bool Found, string? Path)> Run(string program, IEnumerable<string> args)
    {
        var info = new ProcessStartInfo(program) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args) info.ArgumentList.Add(a);
        Process? process;
        try { process = Process.Start(info); }
        catch (System.ComponentModel.Win32Exception) { return (false, null); }
        if (process is null) return (false, null);
        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var path = (await output).Trim();
            if (process.ExitCode != 0 || path.Length == 0) return (true, null);
            return (true, path.Length > 1 ? path.TrimEnd('/') : path);
        }
    }

    static Task<string?> OnStaThread(Func<string?> pick)
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(pick()); }
            catch (Exception e) { done.SetException(e); }
        }) { IsBackground = true, Name = "Folder picker" };
        if (OperatingSystem.IsWindows()) thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    // ---------------------------------------------------------------- Windows

    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static class Windows
    {
        const uint PickFolders = 0x20, ForceFileSystem = 0x40, PathMustExist = 0x800;
        const uint FileSystemPath = 0x80058000;
        const int Cancelled = unchecked((int)0x800704C7);

        public static string? Pick(string title, string? start)
        {
            var dialog = (IFileOpenDialog)new FileOpenDialog();
            try
            {
                dialog.GetOptions(out var options);
                dialog.SetOptions(options | PickFolders | ForceFileSystem | PathMustExist);
                dialog.SetTitle(title);
                if (start is not null && SHCreateItemFromParsingName(start, IntPtr.Zero, typeof(IShellItem).GUID, out var folder) == 0)
                    dialog.SetFolder(folder);
                int hr = dialog.Show(IntPtr.Zero);
                if (hr == Cancelled) return null;
                Marshal.ThrowExceptionForHR(hr);
                dialog.GetResult(out var item);
                item.GetDisplayName(FileSystemPath, out var name);
                try { return Marshal.PtrToStringUni(name); }
                finally { Marshal.FreeCoTaskMem(name); }
            }
            finally { Marshal.ReleaseComObject(dialog); }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr context, [MarshalAs(UnmanagedType.LPStruct)] Guid iid, out IShellItem item);

        [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
        class FileOpenDialog;

        // IFileOpenDialog's methods in vtable order; the ones Ephir doesn't call are kept as placeholders.
        [ComImport, Guid("d57c7288-d4ad-4768-be02-9d969532d960"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IFileOpenDialog
        {
            [PreserveSig] int Show(IntPtr parent);
            void SetFileTypes();
            void SetFileTypeIndex();
            void GetFileTypeIndex();
            void Advise();
            void Unadvise();
            void SetOptions(uint options);
            void GetOptions(out uint options);
            void SetDefaultFolder(IShellItem item);
            void SetFolder(IShellItem item);
            void GetFolder();
            void GetCurrentSelection();
            void SetFileName();
            void GetFileName();
            void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string title);
            void SetOkButtonLabel();
            void SetFileNameLabel();
            void GetResult(out IShellItem item);
        }

        [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellItem
        {
            void BindToHandler();
            void GetParent();
            void GetDisplayName(uint kind, out IntPtr name);
        }
    }
}
