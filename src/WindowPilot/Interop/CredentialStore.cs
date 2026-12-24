using System.ComponentModel;
using System.Runtime.InteropServices;
using WindowPilot.Services;

namespace WindowPilot.Interop;

internal static class CredentialStore
{
#if DEBUG
    private const string Target = "WindowPilot.Debug/WebDAV";
#else
    private const string Target = "WindowPilot/WebDAV";
#endif

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint BlobSize;
        public nint Blob;
        public uint Persist, AttributeCount;
        public nint Attributes, TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out nint credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(nint buffer);

    public static void Write(DavConnection connection, string password)
    {
        var credential = new Credential
        {
            Type = 1, Persist = 2, TargetName = Target, UserName = connection.User,
            Comment = connection.Address, BlobSize = (uint)password.Length * 2,
            Blob = Marshal.StringToCoTaskMemUni(password)
        };
        try
        {
            if (!CredWrite(ref credential, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
        finally
        {
            Marshal.ZeroFreeCoTaskMemUnicode(credential.Blob);
        }
    }

    public static string? Read(DavConnection connection)
    {
        string? password = null;
        if (CredRead(Target, 1, 0, out var ptr))
        {
            try
            {
                var record = Marshal.PtrToStructure<Credential>(ptr);
                // 地址或账户被改动后，不将原凭据发往新的服务器。
                if (record.Comment == connection.Address && record.UserName == connection.User)
                {
                    password = Marshal.PtrToStringUni(record.Blob, (int)record.BlobSize / 2);
                }
            }
            finally
            {
                CredFree(ptr);
            }
        }
        return password;
    }

    public static void Delete()
    {
        if (!CredDelete(Target, 1, 0) && Marshal.GetLastPInvokeError() != 1168)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }
}
