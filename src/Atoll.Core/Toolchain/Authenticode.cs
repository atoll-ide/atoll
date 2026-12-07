using System;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;

namespace Atoll.Core.Toolchain;

/// <summary>
/// Checks a downloaded program's digital signature (Authenticode) with Windows' own WinVerifyTrust, and
/// who signed it. Used for Microsoft's Build Tools bootstrapper, for which Microsoft publishes no checksum.
/// </summary>
public static class Authenticode
{
    /// <summary>
    /// The file's embedded signature is valid (chain to a trusted root, not revoked as far as Windows can tell)
    /// and its signer's organization is <paramref name="organization"/>. Returns null when so, else the reason.
    /// </summary>
    public static string? Check(string path, string organization)
    {
        if (!OperatingSystem.IsWindows())
        {
            return "проверка подписи есть только в Windows";
        }

        var trust = Verify(path);
        if (trust != 0)
        {
            return $"цифровая подпись недействительна (0x{trust:X8})";
        }

        try
        {
#pragma warning disable SYSLIB0057 // the signer of a signed file; the replacement API (X509CertificateLoader) does not read Authenticode
            using var signer = new X509Certificate2(X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            var name = signer.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
            var subject = signer.Subject;
            return subject.Contains($"O={organization}", StringComparison.Ordinal)
                ? null
                : $"файл подписан не {organization}, а «{name}»";
        }
        catch (System.Security.Cryptography.CryptographicException ex)
        {
            return "не удалось прочитать подпись: " + ex.Message;
        }
    }

    private static int Verify(string path)
    {
        var file = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = path,
        };
        var filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(file, filePointer, false);
            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = 2, // WTD_UI_NONE
                fdwRevocationChecks = 1, // WTD_REVOKE_WHOLECHAIN
                dwUnionChoice = 1, // WTD_CHOICE_FILE
                pFile = filePointer,
                dwStateAction = 0,
                dwProvFlags = 0x80, // WTD_REVOCATION_CHECK_CHAIN_EXCLUDE_ROOT
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(filePointer);
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WINTRUST_DATA data);
}
