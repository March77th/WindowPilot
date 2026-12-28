using System.ComponentModel;
using Meziantou.Framework.Win32;
using WindowPilot.Services;

namespace WindowPilot.Interop;

internal static class CredentialStore
{
#if DEBUG
    private const string Target = "WindowPilot.Debug/WebDAV";
#else
    private const string Target = "WindowPilot/WebDAV";
#endif

    public static void Write(DavConnection connection, string password)
    {
        try
        {
            CredentialManager.WriteCredential(Target, connection.User, password, connection.Address, CredentialPersistence.LocalMachine);
        }
        catch (ArgumentOutOfRangeException)
        {
            // 组件提前检查长度，沿用原来的凭据写入失败回滚流程。
            throw new Win32Exception(87, "地址或密码超过 Windows 凭据长度限制。");
        }
    }

    public static string? Read(DavConnection connection)
    {
        Credential? credential;
        try
        {
            credential = CredentialManager.ReadCredential(Target);
        }
        catch (Win32Exception)
        {
            // 凭据不可读时仍允许重新连接。
            return null;
        }

        // 仅向原地址和账户提供密码，空密码与缺失凭据分开处理。
        return credential != null && credential.Comment == connection.Address && credential.UserName == connection.User
            ? credential.Password ?? string.Empty
            : null;
    }

    public static void Delete() => CredentialManager.TryDeleteCredential(Target);
}
