using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace GxbrielZapret.LiteSetup
{
    [DataContract]
    internal sealed class PackageManifest
    {
        [DataMember] public string Version { get; set; } = "";
        [DataMember] public string FileName { get; set; } = "";
        [DataMember] public string Url { get; set; } = "";
        [DataMember] public string Sha256 { get; set; } = "";
        [DataMember] public long Size { get; set; }
    }

    internal static class Program
    {
        private const string Repository = "gxbriel-17/GXBRIEL_ZAPRET";
        private const string RuntimeUrl = "https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe";
        private const string PublicKeyDerBase64 = "MIIBojANBgkqhkiG9w0BAQEFAAOCAY8AMIIBigKCAYEAzz5+Ze5Yl4TdZiavILfdn6OGqI9oluWsTS/jBN6rl7FJCp/7K+JOirAbh5Q+4EkKrwPDNmDZDQsKDZsImsHTwyy7F27MWLM6X1EGPH8eTk8Vw0K0Ipw0qm0uQ5giwAQjFDW736jhIReNAPBLG+LCaw45GAY8eCDzakr+3fxK63dxazcKgUDPKGxw57eFsB8/ULoYfbYZVdopuKCI9rdANU/dzgzZyVjVaRaJw2PKggQoCfweqWUIfrQwmbIaWlRaetmyERvS8ilZbMo53xhrVto25kxAgkJDYe4nOl+HWWIuhEu9h/rwp38HsRX1fzG5dFrHdXXyjDR4vXFAwM7mHXQ9sQvf0/seP7mnfa408cKPn9mp2a7t7mHPFfRa9dUnDyCECEJ48bRH/QHfabtVEEzeZJi5XIeOOIxHu8FZEKvchgvsB84PhcaoLfX1+2JP8TryOaM1Rp5E3y5X7ee+svfmQrFpdySrOoXApUCymKSGZ2zK+UhRYQw+ZHdclTG5AgMBAAE=";
        private static readonly string AppVersion = typeof(Program).Assembly.GetName().Version.ToString(3);
        private static readonly string InstallRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "GXBRIEL_ZAPRET");

        [STAThread]
        private static int Main(string[] args)
        {
            if (args.Contains("--self-test-key", StringComparer.Ordinal))
            {
                try { using (var rsa = new RSACryptoServiceProvider(2048)) rsa.ImportParameters(DecodePublicKey(Convert.FromBase64String(PublicKeyDerBase64))); return 0; }
                catch { return 2; }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                if (!IsAdministrator())
                {
                    var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName) { UseShellExecute = true, Verb = "runas" };
                    using (Process.Start(start)) { }
                    return 0;
                }
                Install();
                return 0;
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "Установка GXBRIEL_ZAPRET", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return 1;
            }
        }

        private static bool IsAdministrator()
        {
            using (var identity = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }

        private static void Install()
        {
            if (!Environment.Is64BitOperatingSystem) throw new InvalidOperationException("Lite Setup предназначен для Windows x64. Скачайте Portable-версию для другой архитектуры.");
            if (MessageBox.Show("Установщик проверит официальный .NET Desktop Runtime 10 x64, при необходимости загрузит его у Microsoft, затем установит GXBRIEL_ZAPRET. Продолжить?",
                "Установка GXBRIEL_ZAPRET", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;

            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string work = Path.Combine(Path.GetTempPath(), "GXBRIEL_ZAPRET-LiteSetup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string stage = Path.Combine(Path.GetDirectoryName(InstallRoot), ".GXBRIEL_ZAPRET-stage-" + Guid.NewGuid().ToString("N"));
            string backup = Path.Combine(Path.GetDirectoryName(InstallRoot), ".GXBRIEL_ZAPRET-backup-" + Guid.NewGuid().ToString("N"));
            bool movedOld = false;
            bool installedNew = false;
            bool committed = false;
            try
            {
                EnsureDesktopRuntime(work);
                PackageManifest manifest;
                string archive;
                if (TryLoadEmbeddedManifest(out var embeddedManifest) && embeddedManifest != null)
                {
                    manifest = embeddedManifest;
                    archive = Path.Combine(work, manifest.FileName);
                    ExtractEmbeddedResource("GXBRIEL_ZAPRET-Lite.zip", archive);
                }
                else
                {
                    manifest = FetchManifest();
                    archive = Path.Combine(work, manifest.FileName);
                    DownloadBounded("архив приложения с GitHub", manifest.Url, archive, manifest.Size);
                }
                VerifyFileHash(archive, manifest);
                Directory.CreateDirectory(stage);
                ExtractSafe(archive, stage);
                string app = Path.Combine(stage, "GXBRIEL_ZAPRET.exe");
                if (!File.Exists(app)) throw new InvalidDataException("Пакет Lite неполный: приложение не найдено.");

                if (Directory.Exists(InstallRoot)) { Directory.Move(InstallRoot, backup); movedOld = true; }
                Directory.Move(stage, InstallRoot);
                installedNew = true;
                string installedExe = Path.Combine(InstallRoot, "GXBRIEL_ZAPRET.exe");
                using (var process = Process.Start(new ProcessStartInfo(installedExe) { UseShellExecute = true, WorkingDirectory = InstallRoot }))
                {
                    if (process == null) throw new IOException("Windows не запустила приложение.");
                    if (!process.WaitForExit(10000) || process.ExitCode == 0)
                    {
                        committed = true;
                        try { CreateShortcuts(installedExe); } catch { }
                        if (movedOld) { try { Directory.Delete(backup, true); } catch { } }
                        MessageBox.Show("GXBRIEL_ZAPRET установлен и запущен.", "Установка завершена", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        return;
                    }
                    throw new InvalidOperationException("Новая версия завершилась с ошибкой при первом запуске. Выполняю откат.");
                }
            }
            catch
            {
                if (!committed)
                {
                    if (installedNew && Directory.Exists(InstallRoot)) Directory.Delete(InstallRoot, true);
                    if (movedOld && Directory.Exists(backup)) Directory.Move(backup, InstallRoot);
                }
                throw;
            }
            finally
            {
                if (Directory.Exists(stage)) Directory.Delete(stage, true);
                if (Directory.Exists(work)) Directory.Delete(work, true);
            }
        }

        private static bool TryLoadEmbeddedManifest(out PackageManifest? manifest)
        {
            manifest = null;
            byte[]? data = ReadEmbeddedResource("lite-package.json");
            byte[]? signature = ReadEmbeddedResource("lite-package.sig");
            if (data == null || signature == null) return false;
            manifest = VerifyAndParseManifest(data, signature);
            return true;
        }

        private static PackageManifest FetchManifest()
        {
            string tag = "v" + AppVersion;
            byte[] data = DownloadBytes("манифест с GitHub", Asset(tag, "lite-package.json"), 32768);
            byte[] signature = DownloadBytes("подпись манифеста с GitHub", Asset(tag, "lite-package.sig"), 1024);
            return VerifyAndParseManifest(data, signature);
        }

        private static PackageManifest VerifyAndParseManifest(byte[] data, byte[] signature)
        {
            string tag = "v" + AppVersion;
            using (var rsa = new RSACryptoServiceProvider(2048))
            {
                rsa.ImportParameters(DecodePublicKey(Convert.FromBase64String(PublicKeyDerBase64)));
                if (!rsa.VerifyData(data, CryptoConfig.MapNameToOID("SHA256"), signature)) throw new CryptographicException("Подпись пакета Lite недействительна.");
            }
            var serializer = new DataContractJsonSerializer(typeof(PackageManifest));
            PackageManifest manifest;
            using (var stream = new MemoryStream(data)) manifest = (PackageManifest)serializer.ReadObject(stream);
            string expectedUrl = Asset(tag, "GXBRIEL_ZAPRET-Lite.zip");
            if (manifest == null || manifest.Version != AppVersion || manifest.FileName != "GXBRIEL_ZAPRET-Lite.zip" || manifest.Url != expectedUrl || manifest.Sha256 == null ||
                manifest.Size < 1 || manifest.Size > 536870912 || manifest.Sha256.Length != 64 || manifest.Sha256.Any(c => !Uri.IsHexDigit(c)))
                throw new InvalidDataException("Подписанный манифест Lite не соответствует выпуску.");
            return manifest;
        }

        private static byte[]? ReadEmbeddedResource(string suffix)
        {
            var asm = typeof(Program).Assembly;
            string? name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (name == null) return null;
            using (var stream = asm.GetManifestResourceStream(name)!)
            using (var ms = new MemoryStream())
            {
                stream.CopyTo(ms);
                return ms.ToArray();
            }
        }

        private static void ExtractEmbeddedResource(string suffix, string destination)
        {
            var asm = typeof(Program).Assembly;
            string name = asm.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException("Встроенный архив приложения не найден: " + suffix);
            using (var stream = asm.GetManifestResourceStream(name))
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                stream.CopyTo(output);
        }

        private static RSAParameters DecodePublicKey(byte[] encoded)
        {
            int position = 0;
            int outerLength = ReadDerHeader(encoded, ref position, 0x30);
            int outerEnd = position + outerLength;
            int algorithmLength = ReadDerHeader(encoded, ref position, 0x30);
            position += algorithmLength;
            int bitStringLength = ReadDerHeader(encoded, ref position, 0x03);
            if (bitStringLength < 1 || encoded[position++] != 0) throw new CryptographicException("Некорректный открытый ключ.");
            int rsaLength = ReadDerHeader(encoded, ref position, 0x30);
            int rsaEnd = position + rsaLength;
            byte[] modulus = ReadDerValue(encoded, ref position, 0x02);
            byte[] exponent = ReadDerValue(encoded, ref position, 0x02);
            if (position != rsaEnd || rsaEnd != outerEnd || bitStringLength != rsaLength + 1) throw new CryptographicException("Некорректная структура открытого ключа.");
            if (modulus.Length > 0 && modulus[0] == 0) modulus = modulus.Skip(1).ToArray();
            return new RSAParameters { Modulus = modulus, Exponent = exponent };
        }

        private static int ReadDerHeader(byte[] bytes, ref int position, byte tag)
        {
            if (position >= bytes.Length || bytes[position++] != tag) throw new CryptographicException("Некорректная структура открытого ключа.");
            return ReadLength(bytes, ref position);
        }
        private static byte[] ReadDerValue(byte[] bytes, ref int position, byte tag)
        {
            int length = ReadDerHeader(bytes, ref position, tag);
            if (length < 0 || position + length > bytes.Length) throw new CryptographicException("Некорректная длина открытого ключа.");
            var value = new byte[length]; Buffer.BlockCopy(bytes, position, value, 0, length); position += length; return value;
        }
        private static int ReadLength(byte[] bytes, ref int position)
        {
            if (position >= bytes.Length) throw new CryptographicException("Некорректная длина открытого ключа.");
            int first = bytes[position++]; if (first < 128) return first;
            int count = first & 0x7f; if (count < 1 || count > 4 || position + count > bytes.Length) throw new CryptographicException("Некорректная длина открытого ключа.");
            int length = 0; for (int i = 0; i < count; i++) length = checked((length << 8) | bytes[position++]); return length;
        }

        private static string Asset(string tag, string name) => "https://github.com/" + Repository + "/releases/download/" + tag + "/" + name;

        private static byte[] DownloadBytes(string stageLabel, string url, int max)
        {
            Exception? firstError = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    ServicePointManager.Expect100Continue = false;
                    var request = (HttpWebRequest)WebRequest.Create(url);
                    request.UserAgent = "GXBRIEL_ZAPRET-LiteSetup/" + AppVersion;
                    request.Timeout = 60000; request.ReadWriteTimeout = 60000;
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var input = response.GetResponseStream())
                    using (var output = new MemoryStream())
                    {
                        byte[] buffer = new byte[4096]; int read;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            if (output.Length + read > max) throw new InvalidDataException("Ответ сервера имеет недопустимый размер.");
                            output.Write(buffer, 0, read);
                        }
                        if (output.Length == 0) throw new InvalidDataException("Сервер прислал пустой ответ.");
                        return output.ToArray();
                    }
                }
                catch (Exception ex) { firstError = ex; }
            }

            string tmp = Path.Combine(Path.GetTempPath(), "gx-dl-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (TryCurlDownload(url, tmp, 45))
                {
                    byte[] bytes = File.ReadAllBytes(tmp);
                    if (bytes.Length > 0 && bytes.Length <= max) return bytes;
                }
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }

            throw new WebException("Не удалось загрузить " + stageLabel + " (" + url + "): " + firstError?.Message, firstError);
        }

        private static void DownloadBounded(string stageLabel, string url, string path, long expectedSize)
        {
            Exception? firstError = null;
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (File.Exists(path)) File.Delete(path);
                    ServicePointManager.Expect100Continue = false;
                    var request = (HttpWebRequest)WebRequest.Create(url);
                    request.UserAgent = "GXBRIEL_ZAPRET-LiteSetup/" + AppVersion;
                    request.Timeout = 60000; request.ReadWriteTimeout = 90000;
                    using (var response = (HttpWebResponse)request.GetResponse())
                    using (var input = response.GetResponseStream())
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] buffer = new byte[131072]; int read; long total = 0;
                        while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                        {
                            total += read;
                            if (total > expectedSize) throw new InvalidDataException("Архив превышает подписанный размер.");
                            output.Write(buffer, 0, read);
                        }
                        if (total != expectedSize) throw new InvalidDataException("Загрузка архива прервалась: размер не совпадает.");
                        return;
                    }
                }
                catch (Exception ex) { firstError = ex; }
            }

            if (File.Exists(path)) try { File.Delete(path); } catch { }
            if (TryCurlDownload(url, path, 120) && File.Exists(path) && new FileInfo(path).Length == expectedSize)
                return;

            throw new WebException("Не удалось загрузить " + stageLabel + " (" + url + "): " + firstError?.Message, firstError);
        }

        private static bool TryCurlDownload(string url, string destination, int maxSeconds)
        {
            try
            {
                var psi = new ProcessStartInfo("curl.exe")
                {
                    Arguments = "-4 --ssl-revoke-best-effort -L --connect-timeout 15 --max-time " + maxSeconds + " -f -sS -o \"" + destination + "\" \"" + url + "\"",
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    if (p == null) return false;
                    if (!p.WaitForExit((maxSeconds + 5) * 1000)) { try { p.Kill(); } catch { } return false; }
                    return p.ExitCode == 0;
                }
            }
            catch { return false; }
        }

        private static void VerifyFileHash(string path, PackageManifest manifest)
        {
            using (var sha = SHA256.Create())
            using (var stream = File.OpenRead(path))
                if (!String.Equals(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", ""), manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                    throw new CryptographicException("Контрольная сумма Lite-пакета не совпадает.");
        }

        private static void EnsureDesktopRuntime(string work)
        {
            if (IsDesktopRuntimeInstalled()) return;
            string installer = Path.Combine(work, "windowsdesktop-runtime.exe");
            DownloadRuntimeInstaller(installer);
            string ps = "$s=Get-AuthenticodeSignature -LiteralPath '" + installer.Replace("'", "''") + "'; if ($s.Status -ne 'Valid' -or $s.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { exit 17 }";
            var verify = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + ps.Replace("\"", "`\"") + "\"") { UseShellExecute = false, CreateNoWindow = true });
            if (verify == null) throw new CryptographicException("Не удалось запустить проверку подписи .NET Runtime.");
            if (!verify.WaitForExit(30000)) { try { verify.Kill(); } catch { } throw new TimeoutException("Проверка подписи .NET Runtime превысила лимит времени."); }
            if (verify.ExitCode != 0) throw new CryptographicException("Подпись установщика .NET Runtime не подтверждена Microsoft.");
            var runtime = Process.Start(new ProcessStartInfo(installer, "/install /quiet /norestart") { UseShellExecute = false, CreateNoWindow = true });
            if (runtime == null) throw new InvalidOperationException("Не удалось запустить установщик .NET Desktop Runtime.");
            if (!runtime.WaitForExit(300000)) { try { runtime.Kill(); } catch { } throw new TimeoutException("Установка .NET Desktop Runtime превысила лимит времени."); }
            if (runtime.ExitCode != 0 && runtime.ExitCode != 3010)
                throw new InvalidOperationException("Не удалось установить .NET Desktop Runtime 10. Установка GX отменена.");
            if (!IsDesktopRuntimeInstalled()) throw new InvalidOperationException("Установщик завершился, но .NET Desktop Runtime 10 не обнаружен.");
        }

        private static bool IsDesktopRuntimeInstalled()
        {
            string runtimeRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            return Directory.Exists(runtimeRoot) && Directory.GetDirectories(runtimeRoot, "10.*").Length > 0;
        }

        private static void DownloadRuntimeInstaller(string destination)
        {
            var request = (HttpWebRequest)WebRequest.Create(RuntimeUrl);
            request.UserAgent = "GXBRIEL_ZAPRET-LiteSetup/" + AppVersion;
            request.Timeout = 30000; request.ReadWriteTimeout = 60000;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var input = response.GetResponseStream())
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[131072]; int read; long total = 0;
                while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > 157286400) throw new InvalidDataException("Установщик Runtime превышает допустимый размер.");
                    output.Write(buffer, 0, read);
                }
                if (total < 1024 * 1024) throw new InvalidDataException("Сервер прислал неполный установщик Runtime.");
            }
        }

        private static void ExtractSafe(string archive, string destination)
        {
            string root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
            using (var zip = ZipFile.OpenRead(archive))
            {
                foreach (var entry in zip.Entries)
                {
                    string target = Path.GetFullPath(Path.Combine(destination, entry.FullName.Replace('/', Path.DirectorySeparatorChar)));
                    if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("В архиве обнаружен недопустимый путь.");
                    if (entry.FullName.EndsWith("/", StringComparison.Ordinal) || entry.FullName.EndsWith("\\", StringComparison.Ordinal)) { Directory.CreateDirectory(target); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    using (var source = entry.Open()) using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None)) source.CopyTo(output);
                }
            }
        }

        private static void CreateShortcuts(string exe)
        {
            string programs = Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms);
            string folder = Path.Combine(programs, "GXBRIEL_ZAPRET"); Directory.CreateDirectory(folder);
            CreateShortcut(Path.Combine(folder, "GXBRIEL_ZAPRET.lnk"), exe);
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory);
            CreateShortcut(Path.Combine(desktop, "GXBRIEL_ZAPRET.lnk"), exe);
        }

        private static void CreateShortcut(string path, string target)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object shortcut = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { path });
            var shortcutType = shortcut.GetType();
            shortcutType.InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { target });
            shortcutType.InvokeMember("WorkingDirectory", System.Reflection.BindingFlags.SetProperty, null, shortcut, new object[] { Path.GetDirectoryName(target) });
            shortcutType.InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, shortcut, null);
            Marshal.FinalReleaseComObject(shortcut); Marshal.FinalReleaseComObject(shell);
        }
    }
}
