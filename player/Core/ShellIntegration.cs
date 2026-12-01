using System.Runtime.InteropServices;
using System.IO;
using Microsoft.Win32;

namespace RedesignPlayer.Core;

/// <summary>
/// Adds "VLC Redesign" to Explorer's right-click "Open with" list for media files. Per-user
/// (HKCU) only, no admin rights, and it never takes over the default app for any file type.
/// </summary>
public static class ShellIntegration
{
    const string ProgId = "VLCRedesign.Media";
    // Keyed by the exe's file name, whatever the download was renamed to.
    static string AppKey => $@"Software\Classes\Applications\{Path.GetFileName(Exe)}";

    public static readonly string[] Extensions =
    {
        ".mkv", ".mp4", ".avi", ".mov", ".wmv", ".webm", ".m4v", ".flv", ".ts", ".m2ts", ".mts", ".mpg", ".mpeg", ".3gp", ".ogv", ".vob",
        ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wav", ".wma", ".m3u", ".m3u8", ".pls", ".xspf",
    };

    static string Exe => Environment.ProcessPath!;

    /// <summary>
    /// True when running as an MSIX/Store package. Packages declare their file types in the
    /// manifest instead (and their registry writes are virtualized), so registration is skipped.
    /// </summary>
    public static bool IsPackaged
    {
        get
        {
            try { uint len = 0; return GetCurrentPackageFullName(ref len, null) != 15700 /* APPMODEL_ERROR_NO_PACKAGE */; }
            catch (EntryPointNotFoundException) { return false; }
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern int GetCurrentPackageFullName(ref uint length, System.Text.StringBuilder? name);

    public static bool IsRegistered()
    {
        using var k = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command");
        return k?.GetValue("") is string cmd && cmd.Contains(Exe, StringComparison.OrdinalIgnoreCase);
    }

    public static void Register()
    {
        string command = $"\"{Exe}\" \"%1\"";
        using (var p = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ProgId}"))
        {
            p.SetValue("", "Media file");
            p.SetValue("FriendlyTypeName", "Media file");
            using (var icon = p.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{Exe}\",0");
            using (var open = p.CreateSubKey(@"shell\open"))
            {
                open.SetValue("FriendlyAppName", "VLC Redesign");
                using var cmd = open.CreateSubKey("command");
                cmd.SetValue("", command);
            }
        }
        using (var a = Registry.CurrentUser.CreateSubKey(AppKey))
        {
            a.SetValue("FriendlyAppName", "VLC Redesign");
            using (var icon = a.CreateSubKey("DefaultIcon")) icon.SetValue("", $"\"{Exe}\",0");
            using (var cmd = a.CreateSubKey(@"shell\open\command")) cmd.SetValue("", command);
            using var types = a.CreateSubKey("SupportedTypes");
            foreach (var ext in Extensions) types.SetValue(ext, "");
        }
        foreach (var ext in Extensions)
        {
            using var k = Registry.CurrentUser.CreateSubKey($@"Software\Classes\{ext}\OpenWithProgids");
            k.SetValue(ProgId, Array.Empty<byte>(), RegistryValueKind.None);
        }
        Notify();
    }

    public static void Unregister()
    {
        Registry.CurrentUser.DeleteSubKeyTree($@"Software\Classes\{ProgId}", throwOnMissingSubKey: false);
        Registry.CurrentUser.DeleteSubKeyTree(AppKey, throwOnMissingSubKey: false);
        foreach (var ext in Extensions)
        {
            using var k = Registry.CurrentUser.OpenSubKey($@"Software\Classes\{ext}\OpenWithProgids", writable: true);
            k?.DeleteValue(ProgId, throwOnMissingValue: false);
        }
        Notify();
    }

    // Tell Explorer the associations changed so the menu updates without a sign-out.
    static void Notify() => SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, 0, IntPtr.Zero, IntPtr.Zero);

    [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);

    // ------------------------------------------------------------------ Start menu
    // The release is a single exe with no installer, so nothing would ever put it in the Start
    // menu. Windows Search and the Start menu only list programs that have a shortcut in a
    // Programs folder, so the app keeps a per-user one (no admin rights) pointing at itself.
    // Store installs get their Start entry from the package instead.

    // VLC_REDESIGN_START_MENU_DIR points test runs at a scratch folder instead of the real Start menu.
    public static string StartMenuShortcut => Path.Combine(
        Environment.GetEnvironmentVariable("VLC_REDESIGN_START_MENU_DIR") is { Length: > 0 } dir ? dir : Environment.GetFolderPath(Environment.SpecialFolder.Programs),
        "VLC Redesign.lnk");

    public static bool HasStartMenuShortcut() => File.Exists(StartMenuShortcut);

    /// <summary>
    /// Creates the Start menu shortcut, or repoints it when the exe it pointed at is gone (a copy
    /// in Downloads that was moved somewhere permanent, say).
    /// </summary>
    public static void EnsureStartMenuShortcut()
    {
        if (IsPackaged) return;
        string path = StartMenuShortcut;
        // An existing shortcut to another copy that still exists wins, so running a second copy
        // (a test build, a USB stick) doesn't steal the Start entry. A dead one is repointed.
        if (File.Exists(path) && ShortcutTarget(path) is { Length: > 0 } target && File.Exists(target)) return;
        var link = (IShellLinkW)new ShellLink();
        link.SetPath(Exe);
        link.SetWorkingDirectory(Path.GetDirectoryName(Exe)!);
        link.SetDescription("Play videos and music with VLC's engine, in the VLC redesign");
        link.SetIconLocation(Exe, 0);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        ((IPersistFile)link).Save(path, true);
    }

    public static void RemoveStartMenuShortcut()
    {
        if (File.Exists(StartMenuShortcut)) File.Delete(StartMenuShortcut);
    }

    static string? ShortcutTarget(string lnk)
    {
        try
        {
            var link = (IShellLinkW)new ShellLink();
            ((IPersistFile)link).Load(lnk, 0);
            var sb = new System.Text.StringBuilder(1024);
            link.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
            return sb.ToString();
        }
        catch { return null; }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder file, int cch, IntPtr findData, uint flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder name, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder dir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder args, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] System.Text.StringBuilder iconPath, int cch, out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string iconPath, int icon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, uint reserved);
        void Resolve(IntPtr hwnd, uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    interface IPersistFile
    {
        void GetClassID(out Guid classId);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string file, uint mode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string file, [MarshalAs(UnmanagedType.Bool)] bool remember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string file);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string file);
    }
}
