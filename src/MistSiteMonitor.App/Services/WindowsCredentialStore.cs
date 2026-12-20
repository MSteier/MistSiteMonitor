using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using MistSiteMonitor.Core.Security;

namespace MistSiteMonitor.App.Services;

/// <summary>
/// Stores the UptimeRobot API key in Windows Credential Manager
/// (Control Panel > Credential Manager > Windows Credentials > "MistTechnologies/MistSiteMonitor/...").
/// Windows encrypts it with your login (DPAPI); only your Windows account can read it.
/// Uses the Win32 Cred* functions in advapi32.dll directly, no third-party code.
/// </summary>
public sealed class WindowsCredentialStore : ICredentialStore
{
    public const string TargetName = "MistTechnologies/MistSiteMonitor/UptimeRobotApiKey";

    private const uint CredTypeGeneric = 1;
    private const uint CredPersistLocalMachine = 2; // survives reboots, stays on this PC, per Windows user
    private const int ErrorNotFound = 1168;

    public string? ReadApiKey()
    {
        if (!NativeMethods.CredRead(TargetName, CredTypeGeneric, 0, out var pointer))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == ErrorNotFound) return null;
            throw new Win32Exception(error, "Could not read the API key from Windows Credential Manager.");
        }

        try
        {
            var credential = Marshal.PtrToStructure<NativeMethods.Credential>(pointer);
            if (credential.CredentialBlob == IntPtr.Zero || credential.CredentialBlobSize == 0) return null;
            var bytes = new byte[credential.CredentialBlobSize];
            Marshal.Copy(credential.CredentialBlob, bytes, 0, bytes.Length);
            var key = Encoding.Unicode.GetString(bytes);
            Array.Clear(bytes);
            return string.IsNullOrWhiteSpace(key) ? null : key;
        }
        finally
        {
            NativeMethods.CredFree(pointer);
        }
    }

    public void SaveApiKey(string apiKey)
    {
        var key = ApiKeyValidator.Normalize(apiKey);
        var bytes = Encoding.Unicode.GetBytes(key);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var credential = new NativeMethods.Credential
            {
                Type = CredTypeGeneric,
                TargetName = TargetName,
                Comment = "UptimeRobot API key used by Mist Site Monitor (read-only access).",
                CredentialBlobSize = (uint)bytes.Length,
                CredentialBlob = blob,
                Persist = CredPersistLocalMachine,
                UserName = "UptimeRobot",
            };
            if (!NativeMethods.CredWrite(ref credential, 0))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not save the API key to Windows Credential Manager.");
        }
        finally
        {
            Marshal.Copy(new byte[bytes.Length], 0, blob, bytes.Length); // wipe our copy
            Marshal.FreeHGlobal(blob);
            Array.Clear(bytes);
        }
    }

    public void DeleteApiKey()
    {
        if (NativeMethods.CredDelete(TargetName, CredTypeGeneric, 0)) return;
        var error = Marshal.GetLastWin32Error();
        if (error != ErrorNotFound)
            throw new Win32Exception(error, "Could not remove the API key from Windows Credential Manager.");
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct Credential
        {
            public uint Flags;
            public uint Type;
            public string TargetName;
            public string? Comment;
            public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
            public uint CredentialBlobSize;
            public IntPtr CredentialBlob;
            public uint Persist;
            public uint AttributeCount;
            public IntPtr Attributes;
            public string? TargetAlias;
            public string? UserName;
        }

        [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);

        [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CredWrite(ref Credential credential, uint flags);

        [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool CredDelete(string target, uint type, uint flags);

        [DllImport("advapi32.dll")]
        public static extern void CredFree(IntPtr buffer);
    }
}
