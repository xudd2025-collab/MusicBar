using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

internal static class CertificateFirstLauncher
{
    [STAThread]
    private static int Main(string[] args)
    {
        try
        {
            string installerArguments = GetInstallerArguments(args);
            using (var certificate = ReadCertificate())
            {
                if (!IsTrusted(certificate))
                {
                    ShowImportWizard(certificate);
                    if (!IsTrusted(certificate))
                        return 1;
                }
                OpenInstaller(certificate, installerArguments);
            }
            return 0;
        }
        catch (Exception error)
        {
            MessageBox.Show(error.Message, "MusicBar 安装", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }
    }

    private static string GetInstallerArguments(string[] args)
    {
        if (args.Length == 0)
            return "";

        // Older MusicBar updaters pass the current installation directory as /DIR.
        const string directorySwitch = "/DIR=";
        if (args.Length != 1 || !args[0].StartsWith(directorySwitch, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("安装启动器只接受 /DIR 参数。");

        string directory = args[0].Substring(directorySwitch.Length);
        string root = Path.GetPathRoot(directory);
        if (String.IsNullOrEmpty(root) || root.Length < 3 || !Directory.Exists(directory))
            throw new ArgumentException("找不到当前 MusicBar 安装目录。");

        directory = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (directory.EndsWith(":", StringComparison.Ordinal))
            directory += "\\.";
        return directorySwitch + "\"" + directory + "\"";
    }

    private static Stream OpenResource(string name)
    {
        Stream resource = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (resource == null)
            throw new InvalidDataException("安装包缺少必要文件，请重新下载。");
        return resource;
    }

    private static X509Certificate2 ReadCertificate()
    {
        using (Stream resource = OpenResource("MusicBar.Certificate.cer"))
        using (var bytes = new MemoryStream())
        {
            resource.CopyTo(bytes);
            return new X509Certificate2(bytes.ToArray());
        }
    }

    private static bool IsTrusted(X509Certificate2 certificate)
    {
        using (var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser))
        {
            store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
            return store.Certificates.Find(X509FindType.FindByThumbprint, certificate.Thumbprint, false).Count > 0;
        }
    }

    private static void ShowImportWizard(X509Certificate2 certificate)
    {
        const uint certContext = 2;
        const uint fixedDestination = 0x00010000;
        const uint allowCertificate = 0x00020000;
        using (var store = new X509Store(StoreName.Root, StoreLocation.CurrentUser))
        {
            store.Open(OpenFlags.ReadWrite | OpenFlags.OpenExistingOnly);
            var source = new CertificateImportSource
            {
                Size = (uint)Marshal.SizeOf(typeof(CertificateImportSource)),
                SubjectChoice = certContext,
                CertificateContext = certificate.Handle,
                Password = ""
            };
            CryptUIWizImport(fixedDestination | allowCertificate, IntPtr.Zero,
                "MusicBar 签名证书 · 当前用户", ref source, store.StoreHandle);
        }
        GC.KeepAlive(certificate);
    }

    private static void OpenInstaller(X509Certificate2 certificate, string arguments)
    {
        string folder = Path.Combine(Path.GetTempPath(), "MusicBar-Setup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string installer = Path.Combine(folder, "MusicBar-Setup.exe");
        try
        {
            using (var compressed = new GZipStream(OpenResource("MusicBar.Setup.gz"), CompressionMode.Decompress))
            using (var output = new FileStream(installer, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                compressed.CopyTo(output);

            CopyDownloadZone(Assembly.GetExecutingAssembly().Location, installer);
            using (var input = new FileStream(installer, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                VerifyInstaller(installer, input, certificate);
                using (var setup = Process.Start(new ProcessStartInfo(installer, arguments)
                {
                    UseShellExecute = true,
                    WorkingDirectory = folder
                }))
                {
                    if (setup == null)
                        throw new InvalidOperationException("Windows 未启动 MusicBar 安装向导。");
                    setup.WaitForExit();
                }
            }
        }
        finally
        {
            // Inno can briefly keep the executable open while its final process exits.
            try { File.Delete(installer); Directory.Delete(folder); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static void VerifyInstaller(string path, Stream installer, X509Certificate2 certificate)
    {
        using (var expectedHash = new StreamReader(OpenResource("MusicBar.Setup.sha256")))
        using (var sha256 = SHA256.Create())
        {
            string actualHash = BitConverter.ToString(sha256.ComputeHash(installer)).Replace("-", "");
            if (!String.Equals(actualHash, expectedHash.ReadToEnd().Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包的 SHA-256 校验失败，请重新下载。");
        }

        using (var signer = X509Certificate.CreateFromSignedFile(path))
        {
            if (!String.Equals(signer.GetCertHashString(), certificate.Thumbprint, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装包的签名证书不匹配，请重新下载。");
        }

        const uint noUi = 2;
        const uint fileChoice = 1;
        // A self-signed local certificate has no online revocation endpoint.
        const uint cacheOnly = 0x00001000;
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        IntPtr fileInfo = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(TrustFileInfo)));
        try
        {
            var file = new TrustFileInfo { Size = (uint)Marshal.SizeOf(typeof(TrustFileInfo)), Path = path };
            Marshal.StructureToPtr(file, fileInfo, false);
            try
            {
                var data = new TrustData
                {
                    Size = (uint)Marshal.SizeOf(typeof(TrustData)), UiChoice = noUi,
                    UnionChoice = fileChoice, File = fileInfo, ProviderFlags = cacheOnly
                };
                if (WinVerifyTrust(new IntPtr(-1), ref action, ref data) != 0)
                    throw new InvalidDataException("Windows 未通过安装包验签。请核对证书和安装包来源。");
            }
            finally { Marshal.DestroyStructure(fileInfo, typeof(TrustFileInfo)); }
        }
        finally { Marshal.FreeHGlobal(fileInfo); }
    }

    private static void CopyDownloadZone(string source, string destination)
    {
        const string stream = ":Zone.Identifier";
        const uint read = 0x80000000;
        const uint write = 0x40000000;
        using (SafeFileHandle input = CreateFile(source + stream, read, 1, IntPtr.Zero, 3, 0, IntPtr.Zero))
        {
            if (input.IsInvalid)
            {
                int error = Marshal.GetLastWin32Error();
                // Some file systems do not provide named streams.
                if (error == 2 || error == 3 || error == 50 || error == 123)
                    return;
                throw new Win32Exception(error);
            }
            using (SafeFileHandle output = CreateFile(destination + stream, write, 0, IntPtr.Zero, 2, 0, IntPtr.Zero))
            {
                if (output.IsInvalid)
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                using (var from = new FileStream(input, FileAccess.Read))
                using (var to = new FileStream(output, FileAccess.Write))
                    from.CopyTo(to);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct CertificateImportSource
    {
        public uint Size, SubjectChoice;
        public IntPtr CertificateContext;
        public uint Flags;
        public string Password;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct TrustFileInfo
    {
        public uint Size;
        public string Path;
        public IntPtr FileHandle, KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public IntPtr CallbackData, SipData;
        public uint UiChoice, RevocationChecks, UnionChoice;
        public IntPtr File;
        public uint StateAction;
        public IntPtr StateData, UrlReference;
        public uint ProviderFlags, UiContext;
        public IntPtr SignatureSettings;
    }

    [DllImport("cryptui.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CryptUIWizImport(uint flags, IntPtr parent, string title,
        ref CertificateImportSource source, IntPtr store);

    [DllImport("wintrust.dll", ExactSpelling = true)]
    private static extern int WinVerifyTrust(IntPtr parent, ref Guid action, ref TrustData data);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);
}
