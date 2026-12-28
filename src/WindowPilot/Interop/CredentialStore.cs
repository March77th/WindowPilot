using System.ComponentModel;
using System.Runtime.InteropServices;
using WindowPilot.Services;
using Windows.Win32.Security.Credentials;
using static Windows.Win32.PInvoke;
using static Windows.Win32.Security.Credentials.CRED_TYPE;

namespace WindowPilot.Interop;

internal static class CredentialStore
{
#if DEBUG
    private const string Target = "WindowPilot.Debug/WebDAV";
#else
    private const string Target = "WindowPilot/WebDAV";
#endif

    public static unsafe void Write(DavConnection connection, string password)
    {
        // 仅在同步写入期间固定字符串，密码按 UTF-16 字节数保存。
        fixed (char* target = Target, user = connection.User, address = connection.Address, secret = password)
        {
            var credential = new CREDENTIALW
            {
                Type = CRED_TYPE_GENERIC, Persist = CRED_PERSIST.CRED_PERSIST_LOCAL_MACHINE,
                TargetName = target, UserName = user, Comment = address,
                CredentialBlobSize = (uint)password.Length * sizeof(char), CredentialBlob = (byte*)secret
            };
            if (!CredWrite(credential, 0)) throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }

    public static unsafe string? Read(DavConnection connection)
    {
        string? password = null;
        if (CredRead(Target, CRED_TYPE_GENERIC, out var credential))
        {
            using (credential)
            {
                var record = credential.DangerousValue;
                // 地址或账户被改动后，不将原凭据发往新的服务器。
                if (record->Comment.ToString() == connection.Address && record->UserName.ToString() == connection.User)
                {
                    password = new string((char*)record->CredentialBlob, 0, (int)record->CredentialBlobSize / sizeof(char));
                }
            }
        }
        return password;
    }

    public static void Delete()
    {
        if (!CredDelete(Target, CRED_TYPE_GENERIC) && Marshal.GetLastPInvokeError() != 1168)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }
    }
}
