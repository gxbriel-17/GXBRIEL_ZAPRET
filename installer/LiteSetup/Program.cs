using System;
using System.ComponentModel;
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
            if (args.Contains("--self-test-install", StringComparer.Ordinal)) return LiteSetupSelfTests.InstallRollback();
            if (args.Contains("--self-test-runtime", StringComparer.Ordinal)) return LiteSetupSelfTests.RuntimePreflight();
            if (args.Contains("--self-test-faults", StringComparer.Ordinal)) return LiteSetupSelfTests.FaultInjection();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                return RunElevationFlow(IsAdministrator(), RelaunchElevated, Install) ? 0 : 1;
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

        internal static bool RunElevationFlow(bool isAdministrator, Func<bool> relaunchElevated, Action install)
        {
            if (!isAdministrator) return relaunchElevated();
            install();
            return true;
        }

        private static bool RelaunchElevated()
        {
            var start = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName) { UseShellExecute = true, Verb = "runas" };
            return TryRelaunchElevated(() => Process.Start(start));
        }

        internal static bool TryRelaunchElevated(Func<Process> startElevated)
        {
            try
            {
                using (startElevated()) { }
                return true;
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                return false;
            }
        }

        private static void Install()
        {
            if (!Environment.Is64BitOperatingSystem) throw new InvalidOperationException("Lite Setup предназначен для Windows x64. Скачайте Portable-версию для другой архитектуры.");
            if (MessageBox.Show("Установщик проверит .NET Desktop Runtime 10 x64 и при необходимости загрузит его с официального сайта Microsoft (около 57 МиБ). Затем загрузит и установит GXBRIEL_ZAPRET (около 28 МиБ). Первая загрузка — до 86 МиБ; если Runtime уже установлен — около 28 МиБ. Файлы проверяются перед установкой.\n\nПосле установки рекомендуем включить запуск самого приложения при входе в Windows, если вы пользуетесь GX постоянно. Автозапуск обхода — отдельная настройка: сначала оставьте его выключенным и включайте только по желанию. Riot Vanguard и некоторые античиты могут конфликтовать с WinDivert. Если вы вручную включите обход, приложение запомнит этот выбор и восстановит его при следующем запуске.\n\nПродолжить?",
                "Установка GXBRIEL_ZAPRET", MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;

            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            try { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)12288; } catch { }
            ServicePointManager.Expect100Continue = false;
            ServicePointManager.DefaultConnectionLimit = 16;
            string work = Path.Combine(Path.GetTempPath(), "GXBRIEL_ZAPRET-LiteSetup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(work);
            string stage = Path.Combine(Path.GetDirectoryName(InstallRoot), ".GXBRIEL_ZAPRET-stage-" + Guid.NewGuid().ToString("N"));
            string backup = Path.Combine(Path.GetDirectoryName(InstallRoot), ".GXBRIEL_ZAPRET-backup-" + Guid.NewGuid().ToString("N"));
            try
            {
                EnsureDesktopRuntime(work);
                var manifest = FetchManifest();
                string archive = Path.Combine(work, manifest.FileName);
                DownloadBounded(manifest.Url, archive, manifest.Size);
                VerifyFileHash(archive, manifest);
                Directory.CreateDirectory(stage);
                ExtractSafe(archive, stage);
                string app = Path.Combine(stage, "GXBRIEL_ZAPRET.exe");
                if (!File.Exists(app)) throw new InvalidDataException("Пакет Lite неполный: приложение не найдено.");

                LiteInstallTransaction.Commit(stage, InstallRoot, backup,
                    installedExe => StartInstalledApp(installedExe),
                    CreateShortcuts);
                MessageBox.Show("GXBRIEL_ZAPRET установлен и запущен.", "Установка завершена", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            finally
            {
                try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch { }
                try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
            }
        }

        private static bool StartInstalledApp(string installedExe)
        {
            using (var process = Process.Start(new ProcessStartInfo(installedExe)
            {
                UseShellExecute = true,
                WorkingDirectory = Path.GetDirectoryName(installedExe)
            }))
            {
                if (process == null) throw new IOException("Windows не запустила приложение.");
                return !process.WaitForExit(10000) || process.ExitCode == 0;
            }
        }

        private static PackageManifest FetchManifest()
        {
            string tag = "v" + AppVersion;
            byte[] data = DownloadBytes(Asset(tag, "lite-package.json"), 32768);
            byte[] signature = DownloadBytes(Asset(tag, "lite-package.sig"), 1024);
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

        private static RSAParameters DecodePublicKey(byte[] encoded)
        {
            int position = 0;
            int outerLength = ReadDerHeader(encoded, ref position, 0x30);
            int outerEnd = position + outerLength;
            int algorithmLength = ReadDerHeader(encoded, ref position, 0x30);
            position += algorithmLength;
            int bitStringLength = ReadDerHeader(encoded, ref position, 0x03);
            if (bitStringLength < 1 || encoded[position++] != 0) throw new CryptographicException("Некорректный открытый ключ.");
            int rsaStart = position;
            int rsaLength = ReadDerHeader(encoded, ref position, 0x30);
            int rsaEnd = position + rsaLength;
            byte[] modulus = ReadDerValue(encoded, ref position, 0x02);
            byte[] exponent = ReadDerValue(encoded, ref position, 0x02);
            if (position != rsaEnd || rsaEnd != outerEnd || bitStringLength != position - rsaStart + 1) throw new CryptographicException("Некорректная структура открытого ключа.");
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

        private static byte[] DownloadBytes(string url, int max)
        {
            return ExecuteDownloadWithRetry(url, "манифест выпуска", (request) =>
            {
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
            });
        }

        private static void DownloadBounded(string url, string path, long expectedSize)
        {
            ExecuteDownloadWithRetry(url, "архив приложения", (request) =>
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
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
                }
                return true;
            });
        }

        private static T ExecuteDownloadWithRetry<T>(string url, string label, Func<HttpWebRequest, T> action)
        {
            Exception? lastError = null;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    var request = (HttpWebRequest)WebRequest.Create(url);
                    request.UserAgent = "GXBRIEL_ZAPRET-LiteSetup/" + AppVersion;
                    request.Timeout = 60000;
                    request.ReadWriteTimeout = 90000;
                    if (attempt > 1) request.Proxy = null;
                    return action(request);
                }
                catch (Exception ex) when (ex is WebException || ex is IOException)
                {
                    lastError = ex;
                    if (attempt < 3) Thread.Sleep(attempt * 1500);
                }
            }
            string host = Uri.TryCreate(url, UriKind.Absolute, out var uri) ? uri.Host : url;
            throw new InvalidOperationException(
                "Не удалось скачать " + label + " (" + host + "): " + (lastError?.Message ?? "неизвестная ошибка") +
                "\n\nЕсли провайдер замедляет или блокирует GitHub, временно включите VPN для установки или скачайте автономный GXBRIEL_ZAPRET.exe со страницы релиза.",
                lastError);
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
            EnsureRuntimeAvailable(IsDesktopRuntimeInstalled, () => InstallDesktopRuntime(work));
        }

        private static void InstallDesktopRuntime(string work)
        {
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
        }

        internal static void EnsureRuntimeAvailable(Func<bool> isInstalled, Action installRuntime)
        {
            if (isInstalled()) return;
            installRuntime();
            if (!isInstalled()) throw new InvalidOperationException("Установщик завершился, но .NET Desktop Runtime 10 не обнаружен.");
        }

        private static bool IsDesktopRuntimeInstalled() => HasDesktopRuntime(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));

        internal static bool HasDesktopRuntime(string programFilesRoot)
        {
            string runtimeRoot = Path.Combine(programFilesRoot, "dotnet", "shared", "Microsoft.WindowsDesktop.App");
            return Directory.Exists(runtimeRoot) && Directory.GetDirectories(runtimeRoot, "10.*").Length > 0;
        }

        private static void DownloadRuntimeInstaller(string destination)
        {
            ExecuteDownloadWithRetry(RuntimeUrl, ".NET Desktop Runtime 10", (request) =>
            {
                try { if (File.Exists(destination)) File.Delete(destination); } catch { }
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
                return true;
            });
        }

        internal static void ExtractSafe(string archive, string destination)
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

    internal static class LiteInstallTransaction
    {
        internal static void Commit(string stage, string installRoot, string backup,
            Func<string, bool> firstLaunch, Action<string> onCommitted)
        {
            bool movedOld = false;
            bool installedNew = false;
            try
            {
                if (Directory.Exists(backup)) throw new IOException("Каталог резервной копии уже существует.");
                if (Directory.Exists(installRoot)) { Directory.Move(installRoot, backup); movedOld = true; }
                Directory.Move(stage, installRoot);
                installedNew = true;
                string installedExe = Path.Combine(installRoot, "GXBRIEL_ZAPRET.exe");
                if (!firstLaunch(installedExe))
                    throw new InvalidOperationException("Новая версия завершилась с ошибкой при первом запуске. Выполняю откат.");
            }
            catch
            {
                if (installedNew && Directory.Exists(installRoot)) Directory.Delete(installRoot, true);
                if (movedOld && Directory.Exists(backup)) Directory.Move(backup, installRoot);
                throw;
            }

            try { onCommitted(Path.Combine(installRoot, "GXBRIEL_ZAPRET.exe")); } catch { }
            if (movedOld) { try { Directory.Delete(backup, true); } catch { } }
        }
    }

    internal static class LiteSetupSelfTests
    {
        internal static int InstallRollback()
        {
            string root = Path.Combine(Path.GetTempPath(), "GXBRIEL_ZAPRET-LiteSetup-selftest-" + Guid.NewGuid().ToString("N"));
            string install = Path.Combine(root, "Program Files", "GXBRIEL_ZAPRET");
            string backup = Path.Combine(root, "Program Files", ".GXBRIEL_ZAPRET-backup");
            string failedStage = Path.Combine(root, ".stage-failed");
            string successfulStage = Path.Combine(root, ".stage-success");
            try
            {
                Directory.CreateDirectory(install);
                File.WriteAllText(Path.Combine(install, "version.txt"), "old");
                Directory.CreateDirectory(failedStage);
                File.WriteAllText(Path.Combine(failedStage, "GXBRIEL_ZAPRET.exe"), "new exe");
                File.WriteAllText(Path.Combine(failedStage, "version.txt"), "new");

                bool rolledBack = false;
                try { LiteInstallTransaction.Commit(failedStage, install, backup, _ => false, _ => { }); }
                catch (InvalidOperationException) { rolledBack = true; }
                if (!rolledBack || !File.Exists(Path.Combine(install, "version.txt")) ||
                    File.ReadAllText(Path.Combine(install, "version.txt")) != "old" || Directory.Exists(backup))
                    return 2;

                Directory.CreateDirectory(successfulStage);
                File.WriteAllText(Path.Combine(successfulStage, "GXBRIEL_ZAPRET.exe"), "new exe");
                File.WriteAllText(Path.Combine(successfulStage, "version.txt"), "new");
                LiteInstallTransaction.Commit(successfulStage, install, backup, _ => true, _ => { });
                if (!File.Exists(Path.Combine(install, "version.txt")) ||
                    File.ReadAllText(Path.Combine(install, "version.txt")) != "new" || Directory.Exists(backup))
                    return 3;

                string failedUpgrade = Path.Combine(root, ".stage-failed-upgrade");
                Directory.CreateDirectory(failedUpgrade);
                File.WriteAllText(Path.Combine(failedUpgrade, "GXBRIEL_ZAPRET.exe"), "broken exe");
                File.WriteAllText(Path.Combine(failedUpgrade, "version.txt"), "broken");
                bool upgradeRolledBack = false;
                try { LiteInstallTransaction.Commit(failedUpgrade, install, backup, _ => false, _ => { }); }
                catch (InvalidOperationException) { upgradeRolledBack = true; }
                if (!upgradeRolledBack || File.ReadAllText(Path.Combine(install, "version.txt")) != "new" || Directory.Exists(backup))
                    return 4;
                return 0;
            }
            catch { return 5; }
            finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
        }

        internal static int FaultInjection()
        {
            string root = Path.Combine(Path.GetTempPath(), "GXBRIEL_ZAPRET-LiteSetup-fault-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                int installCalls = 0;
                bool elevated = Program.RunElevationFlow(false,
                    () => Program.TryRelaunchElevated(() => throw new Win32Exception(1223)),
                    () => installCalls++);
                if (elevated || installCalls != 0) return 2;

                string corruptArchive = Path.Combine(root, "corrupt.zip");
                string destination = Path.Combine(root, "extract");
                Directory.CreateDirectory(root);
                File.WriteAllBytes(corruptArchive, new byte[] { 0x50, 0x4b, 0x03, 0x04, 0x00, 0x00 });
                bool rejected = false;
                try { Program.ExtractSafe(corruptArchive, destination); }
                catch (InvalidDataException) { rejected = true; }
                catch (IOException) { rejected = true; }
                if (!rejected || Directory.Exists(destination) && Directory.GetFileSystemEntries(destination).Length != 0) return 3;
                return 0;
            }
            catch { return 4; }
            finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
        }

        internal static int RuntimePreflight()
        {
            string root = Path.Combine(Path.GetTempPath(), "GXBRIEL_ZAPRET-LiteSetup-runtime-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                if (Program.HasDesktopRuntime(root)) return 2;
                string shared = Path.Combine(root, "dotnet", "shared", "Microsoft.WindowsDesktop.App");
                Directory.CreateDirectory(Path.Combine(shared, "9.0.0"));
                if (Program.HasDesktopRuntime(root)) return 3;
                Directory.CreateDirectory(Path.Combine(shared, "10.0.0"));
                if (!Program.HasDesktopRuntime(root)) return 4;
                int unnecessaryInstallCalls = 0;
                Program.EnsureRuntimeAvailable(() => Program.HasDesktopRuntime(root), () => unnecessaryInstallCalls++);
                if (unnecessaryInstallCalls != 0) return 5;
                Directory.Delete(Path.Combine(shared, "10.0.0"));
                int installCalls = 0;
                Program.EnsureRuntimeAvailable(() => Program.HasDesktopRuntime(root), () =>
                {
                    installCalls++;
                    Directory.CreateDirectory(Path.Combine(shared, "10.0.1"));
                });
                if (installCalls != 1 || !Program.HasDesktopRuntime(root)) return 6;
                Directory.Delete(Path.Combine(shared, "10.0.1"));
                bool offlineFailed = false;
                try { Program.EnsureRuntimeAvailable(() => Program.HasDesktopRuntime(root), () => throw new WebException("offline")); }
                catch (WebException) { offlineFailed = true; }
                if (!offlineFailed || Program.HasDesktopRuntime(root)) return 7;
                return 0;
            }
            catch { return 5; }
            finally { try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { } }
        }
    }
}
