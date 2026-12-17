using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace AegisDivina.Core.Paths;

public sealed record ShortcutInfo(string TargetPath, string Arguments, string WorkingDirectory, string Description);

/// <summary>
/// Pure Win32 COM IShellLinkW reader (plus internal writer for tests) with STA marshaling and zero UI prompts.
/// </summary>
public static class ShortcutResolver
{
    private static readonly Guid ClsidShellLink = new("00021401-0000-0000-C000-000000000046");
    private const uint SlgpRawPath = 0x0004;
    private const int StgmRead = 0x00000000;

    public static ShortcutInfo? TryRead(string lnkPath)
    {
        if (string.IsNullOrWhiteSpace(lnkPath) || !File.Exists(lnkPath))
            return null;

        return RunInSta(() =>
        {
            object? linkObj = null;
            try
            {
                var shellLinkType = Type.GetTypeFromCLSID(ClsidShellLink, throwOnError: true)!;
                linkObj = Activator.CreateInstance(shellLinkType);
                if (linkObj is not IShellLinkW link || linkObj is not IPersistFile persist)
                    return null;

                persist.Load(lnkPath, StgmRead);

                var pathBuf = new StringBuilder(1024);
                link.GetPath(pathBuf, pathBuf.Capacity, IntPtr.Zero, SlgpRawPath);
                var target = pathBuf.ToString().Trim();
                if (string.IsNullOrEmpty(target))
                {
                    pathBuf.Clear();
                    link.GetPath(pathBuf, pathBuf.Capacity, IntPtr.Zero, 0);
                    target = pathBuf.ToString().Trim();
                }

                if (!string.IsNullOrEmpty(target))
                    target = Environment.ExpandEnvironmentVariables(target);

                var argsBuf = new StringBuilder(4096);
                link.GetArguments(argsBuf, argsBuf.Capacity);

                var dirBuf = new StringBuilder(1024);
                link.GetWorkingDirectory(dirBuf, dirBuf.Capacity);
                var workDir = Environment.ExpandEnvironmentVariables(dirBuf.ToString().Trim());

                var descBuf = new StringBuilder(1024);
                link.GetDescription(descBuf, descBuf.Capacity);

                return new ShortcutInfo(target, argsBuf.ToString().Trim(), workDir, descBuf.ToString().Trim());
            }
            catch
            {
                return null;
            }
            finally
            {
                if (linkObj is not null && Marshal.IsComObject(linkObj))
                    Marshal.FinalReleaseComObject(linkObj);
            }
        });
    }

    internal static void CreateShortcut(string lnkPath, string targetPath, string arguments = "", string workingDirectory = "", string description = "")
    {
        RunInSta(() =>
        {
            object? linkObj = null;
            try
            {
                var shellLinkType = Type.GetTypeFromCLSID(ClsidShellLink, throwOnError: true)!;
                linkObj = Activator.CreateInstance(shellLinkType)!;
                var link = (IShellLinkW)linkObj;
                var persist = (IPersistFile)linkObj;

                link.SetPath(targetPath);
                if (!string.IsNullOrEmpty(arguments)) link.SetArguments(arguments);
                if (!string.IsNullOrEmpty(workingDirectory)) link.SetWorkingDirectory(workingDirectory);
                if (!string.IsNullOrEmpty(description)) link.SetDescription(description);

                var parent = Path.GetDirectoryName(lnkPath);
                if (!string.IsNullOrEmpty(parent))
                    Directory.CreateDirectory(parent);

                persist.Save(lnkPath, fRemember: true);
                return true;
            }
            finally
            {
                if (linkObj is not null && Marshal.IsComObject(linkObj))
                    Marshal.FinalReleaseComObject(linkObj);
            }
        });
    }

    private static T RunInSta<T>(Func<T> func)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return func();

        T? result = default;
        Exception? captured = null;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { captured = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        thread.Join();

        if (captured is not null)
            throw new InvalidOperationException("COM STA shortcut call failed.", captured);

        return result!;
    }

    [ComImport]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    [Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cchMaxPath, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cchMaxName);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cchMaxPath);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cchMaxPath);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out short pwHotkey);
        void SetHotkey(short wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cchIconPath, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }
}
