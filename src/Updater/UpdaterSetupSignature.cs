// Shared Updater Client (Self-update) - src/Updater/UpdaterSetupSignature.cs
// <github.com/jdlugosz/Shared-Updater-Client> - © 2026 John Długosz. See LICENSE.txt.

using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace SharedUpdater;

internal static class UpdaterSetupSignature
{
    private const uint UiNone = 2;
    private const uint RevocationWholeChain = 1;
    private const uint ChoiceFile = 1;
    private const uint StateVerify = 1;
    private const uint StateClose = 2;
    private const uint CheckRevocationExceptRoot = 0x80;
    private const uint DisableMd2Md4 = 0x2000;
#if UPDATER_SETUP_USES_LAUNCHER_SIGNER
    private const string PublisherResource = "SharedUpdater.LauncherArchiveSigner.cer";
#else
    private const string PublisherResource = "SharedUpdater.UpdaterSetupSigner.cer";
#endif
#if UPDATER_SETUP_RELEASE_USES_LAUNCHER_RELEASE_SIGNER
    private const string ReleasePublisherResource = "SharedUpdater.LauncherArchiveReleaseSigner.cer";
#else
    private const string ReleasePublisherResource = "SharedUpdater.UpdaterSetupReleaseSigner.cer";
#endif
    private static readonly byte[]? Publisher = ReadPublisher(PublisherResource);
    private static readonly byte[]? ReleasePublisher = ReadPublisher(ReleasePublisherResource);

    internal static bool Available => Publisher is not null || ReleasePublisher is not null;

    internal static bool IsTrusted(FileStream setup)
    {
        if (!Available)
            return false;

        var path = Marshal.StringToCoTaskMemUni(setup.Name);
        var file = new TrustFile
        {
            Size = (uint)Marshal.SizeOf<TrustFile>(),
            Path = path,
            Handle = setup.SafeFileHandle.DangerousGetHandle(),
        };
        var fileInfo = Marshal.AllocCoTaskMem(Marshal.SizeOf<TrustFile>());
        Marshal.StructureToPtr(file, fileInfo, false);
        var data = new TrustData
        {
            Size = (uint)Marshal.SizeOf<TrustData>(),
            Ui = UiNone,
            Revocation = RevocationWholeChain,
            Choice = ChoiceFile,
            FileInfo = fileInfo,
            StateAction = StateVerify,
            Flags = CheckRevocationExceptRoot | DisableMd2Md4,
        };
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2
        try
        {
            if (WinVerifyTrust(-1, ref action, ref data) != 0)
                return false;

            // Pin the signer that WinVerifyTrust evaluated, rather than independently
            // extracting a certificate that might belong to a different signature.
            nint provider = WTHelperProvDataFromStateData(data.State);
            nint signer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            nint certificate = signer == 0 ? 0 : WTHelperGetProvCertFromChain(signer, 0);
            if (certificate == 0)
                return false;

            nint context = Marshal.PtrToStructure<ProviderCertificate>(certificate).Context;
            if (context == 0)
                return false;
            var leaf = Marshal.PtrToStructure<CertificateContext>(context);
            if (leaf.Encoded == 0 || leaf.Length is <= 0 or > 1024 * 1024)
                return false;
            byte[] der = new byte[leaf.Length];
            Marshal.Copy(leaf.Encoded, der, 0, der.Length);
            return MatchesPublisher(SHA256.HashData(der), Publisher, ReleasePublisher);
        }
        finally
        {
            if (data.State != 0)
            {
                data.StateAction = StateClose;
                WinVerifyTrust(-1, ref action, ref data);
            }
            Marshal.FreeCoTaskMem(fileInfo);
            Marshal.FreeCoTaskMem(path);
            GC.KeepAlive(setup);
        }
    }

    internal static bool MatchesPublisher(ReadOnlySpan<byte> evaluatedSigner, byte[]? publisher, byte[]? releasePublisher) =>
        (publisher is not null && CryptographicOperations.FixedTimeEquals(evaluatedSigner, publisher)) ||
        (releasePublisher is not null && CryptographicOperations.FixedTimeEquals(evaluatedSigner, releasePublisher));

    private static byte[]? ReadPublisher(string resourceName)
    {
        using var certificate = typeof(UpdaterSetupSignature).Assembly
            .GetManifestResourceStream(resourceName);
        return certificate is null ? null : SHA256.HashData(certificate);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile
    {
        public uint Size;
        public nint Path, Handle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint PolicyData, SipData;
        public uint Ui, Revocation, Choice;
        public nint FileInfo;
        public uint StateAction;
        public nint State, Url;
        public uint Flags, UiContext;
        public nint SignatureSettings;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertificate
    {
        public uint Size;
        public nint Context;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CertificateContext
    {
        public uint Encoding;
        public nint Encoded;
        public int Length;
    }

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperProvDataFromStateData(nint state);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperGetProvSignerFromChain(nint provider, uint index,
        [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterSignerIndex);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern nint WTHelperGetProvCertFromChain(nint signer, uint index);
}
