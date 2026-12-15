using System;
using System.Runtime.InteropServices;

namespace AgentWorkbench;

// Opens the Windows folder picker on the window's UI thread for
// POST /api/pick-folder, using the Shell's IFileOpenDialog (the modern
// dialog: drives, typed paths, new folder). Returns the chosen folder, or
// null when cancelled; Shown is false when there is no window (serve mode),
// so the page can fall back to its own folder browser.
internal static class FolderPicker
{
    private const uint FOS_PICKFOLDERS = 0x20;
    private const uint FOS_FORCEFILESYSTEM = 0x40;
    private const uint SIGDN_FILESYSPATH = 0x80058000;

    [ComImport, Guid("DC1C5A9C-E88A-4dde-A5A1-60F82A20AEF7")]
    private class FileOpenDialog
    {
    }

    [ComImport, Guid("42f85136-db7e-439c-85f1-e4075d135fc8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFileDialog
    {
        [PreserveSig] int Show(IntPtr parent);
        void SetFileTypes(uint cFileTypes, IntPtr rgFilterSpec);
        void SetFileTypeIndex(uint iFileType);
        uint GetFileTypeIndex();
        uint Advise(IntPtr pfde);
        void Unadvise(uint dwCookie);
        void SetOptions(uint fos);
        uint GetOptions();
        void SetDefaultFolder(IShellItem psi);
        void SetFolder(IShellItem psi);
        IShellItem GetFolder();
        IShellItem GetCurrentSelection();
        void SetFileName([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetFileName([MarshalAs(UnmanagedType.LPWStr)] out string pszName);
        void SetTitle([MarshalAs(UnmanagedType.LPWStr)] string pszTitle);
        void SetOkButtonLabel([MarshalAs(UnmanagedType.LPWStr)] string pszText);
        void SetFileNameLabel([MarshalAs(UnmanagedType.LPWStr)] string pszLabel);
        IShellItem GetResult();
        void AddPlace(IShellItem psi, int fdap);
        void SetDefaultExtension([MarshalAs(UnmanagedType.LPWStr)] string pszDefaultExtension);
        void Close(int hr);
        void SetClientGuid(ref Guid guid);
        void ClearClientData();
        void SetFilter(IntPtr pFilter);
        void GetResults(out IntPtr ppenum);
        void GetSelectedItems(out IntPtr ppsai);
    }

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        void BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        void GetParent(out IShellItem ppsi);
        void GetDisplayName(uint sigdnName, [MarshalAs(UnmanagedType.LPWStr)] out string ppszName);
        void GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        void Compare(IShellItem psi, uint hint, out int piOrder);
    }

    public static (string? Path, bool Shown) Pick(string? title, string? start)
    {
        var app = System.Windows.Application.Current;
        if (app == null) return (null, false);
        return app.Dispatcher.Invoke<(string? Path, bool Shown)>(() =>
        {
            var owner = app.MainWindow;
            if (owner == null) return (null, false);
            var hwnd = new System.Windows.Interop.WindowInteropHelper(owner).Handle;
            var dialog = (IFileDialog)new FileOpenDialog();
            dialog.SetOptions(dialog.GetOptions() | FOS_PICKFOLDERS | FOS_FORCEFILESYSTEM);
            if (!string.IsNullOrWhiteSpace(title)) dialog.SetTitle(title);
            var hr = dialog.Show(hwnd);
            if (hr != 0) return (null, true);
            try
            {
                var item = dialog.GetResult();
                item.GetDisplayName(SIGDN_FILESYSPATH, out var path);
                return (path, true);
            }
            catch (Exception ex)
            {
                Log.Info("pick-folder: result: " + ex.Message);
                return (null, true);
            }
        });
    }
}
