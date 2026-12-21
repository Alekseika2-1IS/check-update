using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace UpdateHub
{
    public sealed class GitHubRateLimitException : HttpRequestException
    {
        public GitHubRateLimitException() : base("GitHub временно ограничил число запросов.") { }
    }
    [DataContract]
    public class ReleaseAsset
    {
        [DataMember(Name = "name")] public string Name;
        [DataMember(Name = "browser_download_url")] public string Url;
        [DataMember(Name = "size")] public long Size;
    }

    [DataContract]
    public class AppRelease
    {
        [DataMember(Name = "tag_name")] public string Tag;
        [DataMember(Name = "draft")] public bool Draft;
        [DataMember(Name = "prerelease")] public bool Prerelease;
        [DataMember(Name = "assets")] public List<ReleaseAsset> Assets;
    }

    public static class SelfUpdate
    {
        public const string Repository = "Alekseika2-1IS/check-update";
        public const string AssetName = "Check-Update.exe";
        private const int SignatureSize = 384;
        public static Version CurrentVersion { get { return typeof(SelfUpdate).Assembly.GetName().Version; } }
        private const long MaxDownload = 50 * 1024 * 1024;

        public static Version ParseVersion(string tag)
        {
            Version value;
            if (String.IsNullOrEmpty(tag) || !Version.TryParse(tag.TrimStart('v', 'V'), out value)) return null;
            return new Version(value.Major, value.Minor, Math.Max(0, value.Build), Math.Max(0, value.Revision));
        }

        public static bool IsTrustedAsset(string url, string tag, string name)
        {
            Uri uri;
            return ParseVersion(tag) != null && Uri.TryCreate(url, UriKind.Absolute, out uri) && uri.Scheme == "https" && uri.Host == "github.com"
                && uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo) && String.IsNullOrEmpty(uri.Query)
                && String.IsNullOrEmpty(uri.Fragment)
                && uri.AbsolutePath == "/" + Repository + "/releases/download/" + tag + "/" + name;
        }

        public static bool IsTrustedAssetRedirect(Uri uri)
        {
            return uri != null && uri.IsAbsoluteUri && uri.Scheme == "https" && uri.IsDefaultPort
                && uri.Host == "release-assets.githubusercontent.com" && String.IsNullOrEmpty(uri.UserInfo)
                && String.IsNullOrEmpty(uri.Fragment);
        }

        public static AppRelease ParseRelease(string json, Version current)
        {
            AppRelease release;
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                release = (AppRelease)new DataContractJsonSerializer(typeof(AppRelease)).ReadObject(stream);
            if (release == null) throw new InvalidDataException("Ответ GitHub не содержит выпуска.");
            var version = ParseVersion(release.Tag);
            if (release.Draft || release.Prerelease || version == null || version <= current) return null;
            var executable = release.Assets == null ? null : release.Assets.SingleOrDefault(a => a.Name == AssetName);
            var checksum = release.Assets == null ? null : release.Assets.SingleOrDefault(a => a.Name == AssetName + ".sha256");
            var signature = release.Assets == null ? null : release.Assets.SingleOrDefault(a => a.Name == AssetName + ".sig");
            if (executable == null || checksum == null || !IsTrustedAsset(executable.Url, release.Tag, AssetName)
                || !IsTrustedAsset(checksum.Url, release.Tag, AssetName + ".sha256")
                || executable.Size <= 0 || executable.Size > MaxDownload || checksum.Size <= 0 || checksum.Size > 4096
                || signature == null || signature.Size != SignatureSize || !IsTrustedAsset(signature.Url, release.Tag, AssetName + ".sig"))
                throw new InvalidDataException("У выпуска отсутствует файл программы, контрольная сумма или цифровая подпись.");
            return release;
        }

        private static HttpClient Client()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            {
                Timeout = TimeSpan.FromSeconds(45),
                MaxResponseContentBufferSize = 1024 * 1024
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("CheckUpdate/" + CurrentVersion);
            return client;
        }

        private static DateTimeOffset nextVersionCheck;

        public static async Task<AppRelease> CheckAsync()
        {
            if (DateTimeOffset.UtcNow < nextVersionCheck) throw new GitHubRateLimitException();
            using (var client = Client())
            using (var response = await client.GetAsync("https://api.github.com/repos/" + Repository + "/releases/latest"))
            {
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                var retryAt = RateLimitRetryTime(response, DateTimeOffset.UtcNow);
                if (retryAt.HasValue)
                {
                    nextVersionCheck = retryAt.Value;
                    throw new GitHubRateLimitException();
                }
                response.EnsureSuccessStatusCode();
                return ParseRelease(await response.Content.ReadAsStringAsync(), CurrentVersion);
            }
        }

        private static DateTimeOffset? RateLimitRetryTime(HttpResponseMessage response, DateTimeOffset now)
        {
            if (response.StatusCode != HttpStatusCode.Forbidden && (int)response.StatusCode != 429) return null;
            IEnumerable<string> remaining;
            bool exhausted = response.Headers.TryGetValues("X-RateLimit-Remaining", out remaining) && remaining.Contains("0");
            var retry = response.Headers.RetryAfter;
            if (!exhausted && retry == null && (int)response.StatusCode != 429 &&
                (response.ReasonPhrase ?? "").IndexOf("rate limit", StringComparison.OrdinalIgnoreCase) < 0) return null;
            if (retry != null)
            {
                if (retry.Delta.HasValue && retry.Delta.Value > TimeSpan.Zero) return now + retry.Delta.Value;
                if (retry.Date.HasValue && retry.Date.Value > now) return retry.Date.Value;
            }
            IEnumerable<string> reset;
            long seconds;
            if (exhausted && response.Headers.TryGetValues("X-RateLimit-Reset", out reset) &&
                Int64.TryParse(reset.FirstOrDefault(), out seconds) && seconds >= 0 && seconds <= 253402300799)
            {
                var resetTime = new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds);
                if (resetTime > now) return resetTime;
            }
            return now.AddMinutes(1);
        }

        public static string Hash(string path)
        {
            using (var stream = File.OpenRead(path)) return Hash(stream);
        }

        private static string Hash(Stream stream)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
        }

        public static bool ValidHash(string hash)
        {
            return hash != null && System.Text.RegularExpressions.Regex.IsMatch(hash, @"\A[0-9a-fA-F]{64}\z");
        }

        public static byte[] SignaturePayload(string tag, string name, string hash)
        {
            var version = ParseVersion(tag);
            if (version == null || tag != "v" + version.ToString(3) || !ValidHash(hash)
                || (name != AssetName && name != "Check-Update-Setup.exe"))
                throw new InvalidDataException("Недопустимые данные подписи выпуска.");
            return Encoding.UTF8.GetBytes("Check Update release v1\n" + tag + "\n" + name + "\n" + hash.ToLowerInvariant() + "\n");
        }

        public static bool VerifyReleaseSignature(string tag, string name, string hash, byte[] signature)
        {
            if (signature == null || signature.Length != SignatureSize) return false;
            using (var key = new RSACryptoServiceProvider(new CspParameters(24)))
            using (var source = typeof(SelfUpdate).Assembly.GetManifestResourceStream("CheckUpdate.ReleasePublicKey.xml"))
            using (var reader = new StreamReader(source))
            {
                key.PersistKeyInCsp = false;
                key.FromXmlString(reader.ReadToEnd());
                return key.VerifyData(SignaturePayload(tag, name, hash), CryptoConfig.MapNameToOID("SHA256"), signature);
            }
        }

        public static void SyncInstalledVersion(string executable)
        {
            // Portable copies must never modify the installed application's entry.
            try
            {
                using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\CheckUpdate_is1", true))
                {
                    if (key == null) return;
                    string directory = key.GetValue("InstallLocation") as string;
                    if (String.IsNullOrWhiteSpace(directory)) return;
                    if (!String.Equals(Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar), Path.GetDirectoryName(Path.GetFullPath(executable)), StringComparison.OrdinalIgnoreCase)) return;
                    key.SetValue("DisplayVersion", System.Reflection.AssemblyName.GetAssemblyName(executable).Version.ToString(3));
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            catch (System.Security.SecurityException) { }
        }

        public sealed class DownloadedUpdate
        {
            public string Path { get; private set; }
            public string Hash { get; private set; }
            public string Tag { get; private set; }
            internal byte[] Signature { get; private set; }
            internal DownloadedUpdate(string path, string hash, string tag, byte[] signature)
            {
                Path = path;
                Hash = hash;
                Tag = tag;
                Signature = signature;
            }
        }

        private static async Task DownloadAssetAsync(HttpClient client, ReleaseAsset asset, Stream output,
            IProgress<int> progress, CancellationToken cancellation)
        {
            Uri url = new Uri(asset.Url);
            for (int redirects = 0; redirects <= 3; redirects++)
            {
                using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellation))
                {
                    int code = (int)response.StatusCode;
                    if (code == 301 || code == 302 || code == 303 || code == 307 || code == 308)
                    {
                        var next = response.Headers.Location;
                        if (!IsTrustedAssetRedirect(next)) throw new InvalidDataException("Неизвестный адрес перенаправления GitHub.");
                        url = next;
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    using (var input = await response.Content.ReadAsStreamAsync())
                    {
                        var buffer = new byte[81920];
                        long total = 0;
                        int read;
                        while ((read = await input.ReadAsync(buffer, 0, buffer.Length, cancellation)) > 0)
                        {
                            total += read;
                            if (total > asset.Size) throw new InvalidDataException("Размер файла отличается от указанного в выпуске.");
                            await output.WriteAsync(buffer, 0, read, cancellation);
                            if (progress != null) progress.Report((int)(total * 100 / asset.Size));
                        }
                        if (total != asset.Size) throw new InvalidDataException("Файл скачан не полностью.");
                    }
                    return;
                }
            }
            throw new InvalidDataException("Слишком много перенаправлений при скачивании.");
        }

        public static async Task<DownloadedUpdate> DownloadAsync(AppRelease release, IProgress<int> progress)
        {
            var asset = release.Assets.Single(a => a.Name == AssetName);
            var checksum = release.Assets.Single(a => a.Name == AssetName + ".sha256");
            var signatureAsset = release.Assets.Single(a => a.Name == AssetName + ".sig");
            if (!IsTrustedAsset(asset.Url, release.Tag, AssetName)
                || !IsTrustedAsset(checksum.Url, release.Tag, AssetName + ".sha256")
                || asset.Size <= 0 || asset.Size > MaxDownload || checksum.Size <= 0 || checksum.Size > 4096
                || signatureAsset.Size != SignatureSize || !IsTrustedAsset(signatureAsset.Url, release.Tag, AssetName + ".sig"))
                throw new InvalidDataException("Файлы выпуска не прошли проверку источника или размера.");
            string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CheckUpdate", "updates", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, AssetName);
            try
            {
                using (var client = Client())
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90)))
                using (var hashBuffer = new MemoryStream())
                using (var signatureBuffer = new MemoryStream())
                {
                    await DownloadAssetAsync(client, checksum, hashBuffer, null, deadline.Token);
                    var checksumText = Encoding.UTF8.GetString(hashBuffer.ToArray()).TrimStart('\uFEFF');
                    string expected = checksumText.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    if (!ValidHash(expected)) throw new InvalidDataException("Контрольная сумма обновления не распознана.");
                    await DownloadAssetAsync(client, signatureAsset, signatureBuffer, null, deadline.Token);
                    var signature = signatureBuffer.ToArray();
                    if (!VerifyReleaseSignature(release.Tag, AssetName, expected, signature))
                        throw new InvalidDataException("Подпись выпуска не подтверждена. Установка отменена.");
                    using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
                        await DownloadAssetAsync(client, asset, output, progress, deadline.Token);
                    if (!String.Equals(Hash(path), expected, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Проверка файла обновления не пройдена. Установка отменена.");
                    if (System.Reflection.AssemblyName.GetAssemblyName(path).Version != ParseVersion(release.Tag))
                        throw new InvalidDataException("Версия скачанного файла не совпадает с выпуском.");
                    return new DownloadedUpdate(path, expected, release.Tag, signature);
                }
            }
            catch { if (File.Exists(path)) File.Delete(path); throw; }
        }

        public static void ReplaceAndRestart(string source, string target, string expectedHash, Action<string> start,
            Action<string> restartPrevious = null)
        {
            if (!ValidHash(expectedHash) || !String.Equals(Hash(source), expectedHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Проверка обновления не пройдена.");
            string previousHash = Hash(target);
            string stage = target + ".update-" + Guid.NewGuid().ToString("N");
            string backup = target + ".previous";
            try
            {
                File.Copy(source, stage, false);
                if (!String.Equals(Hash(stage), expectedHash, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Проверка подготовленного файла не пройдена.");
                File.Replace(stage, target, backup, true);
                try
                {
                    // Keep the verified file protected through process creation and early-crash observation.
                    using (var installed = File.OpenRead(target))
                    {
                        if (!String.Equals(Hash(installed), expectedHash, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Установленный файл обновления не прошёл проверку.");
                        start(target);
                    }
                }
                catch (Exception startupError)
                {
                    try { File.Replace(backup, target, null); }
                    catch (Exception recoveryError)
                    {
                        throw new IOException("Новая версия не запустилась. Не удалось восстановить прежний файл. Резервная копия: " + backup,
                            new AggregateException(startupError, recoveryError));
                    }
                    try
                    {
                        using (var previous = File.OpenRead(target))
                        {
                            if (!String.Equals(Hash(previous), previousHash, StringComparison.OrdinalIgnoreCase))
                                throw new InvalidDataException("Резервная версия не прошла проверку контрольной суммы.");
                            if (restartPrevious != null) restartPrevious(target);
                        }
                    }
                    catch (InvalidDataException recoveryError)
                    {
                        throw new IOException("Восстановленный файл не прошёл проверку. Не запускайте его; установите Check Update из проверенного выпуска.",
                            new AggregateException(startupError, recoveryError));
                    }
                    catch (Exception recoveryError)
                    {
                        throw new IOException("Предыдущая версия восстановлена, но её автоматический запуск не удался. Откройте Check Update вручную.",
                            new AggregateException(startupError, recoveryError));
                    }
                    throw new IOException(restartPrevious == null ? "Новая версия не запустилась. Предыдущая версия восстановлена."
                        : "Новая версия завершилась с ошибкой. Предыдущая версия восстановлена и запущена.", startupError);
                }
            }
            finally { if (File.Exists(stage)) File.Delete(stage); }
        }

        public static void ScheduleInstall(DownloadedUpdate downloaded)
        {
            if (!String.Equals(Hash(downloaded.Path), downloaded.Hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Файл обновления изменился после скачивания.");
            string current = typeof(SelfUpdate).Assembly.Location;
            string helper = Path.Combine(Path.GetDirectoryName(downloaded.Path), "update-helper.exe");
            File.Copy(current, helper, false);
            using (var helperFile = File.OpenRead(helper))
            using (var parent = Process.GetCurrentProcess())
            {
                if (!String.Equals(Hash(helperFile), Hash(current), StringComparison.Ordinal))
                    throw new InvalidDataException("Копия программы для обновления не прошла проверку.");
                var info = ExecutableStartInfo(helper);
                info.Arguments = "--apply-update " + parent.Id + " \"" + current + "\" \"" + downloaded.Path
                    + "\" " + downloaded.Tag + " " + downloaded.Hash + " " + Convert.ToBase64String(downloaded.Signature);
                using (Process.Start(info)) { }
            }
        }

        private static ProcessStartInfo ExecutableStartInfo(string path)
        {
            return new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.SystemDirectory };
        }

        // A short-lived helper observes early crashes only. It never keeps running
        // with the application and never treats an ordinary close (exit 0) as a crash.
        public const int StartupObservationMilliseconds = 15000;

        public static void StartAndMonitor(ProcessStartInfo info, int observationMilliseconds)
        {
            if (observationMilliseconds < 0) throw new ArgumentOutOfRangeException("observationMilliseconds");
            using (var process = Process.Start(info))
            {
                if (process == null) throw new IOException("Windows не создала процесс Check Update.");
                if (observationMilliseconds > 0 && process.WaitForExit(observationMilliseconds) && process.ExitCode != 0)
                    throw new IOException(String.Format("Новая версия завершилась при запуске с кодом 0x{0:X8}.", process.ExitCode));
            }
        }

        public static bool RunHelper(string[] args)
        {
            if (args.Length == 0 || args[0] != "--apply-update") return false;
            try
            {
                if (args.Length != 7) throw new ArgumentException("Некорректные параметры обновления.");
                var next = ParseVersion(args[4]);
                if (next == null || next <= CurrentVersion
                    || !VerifyReleaseSignature(args[4], AssetName, args[5], Convert.FromBase64String(args[6]))
                    || !String.Equals(Hash(args[3]), args[5], StringComparison.OrdinalIgnoreCase)
                    || System.Reflection.AssemblyName.GetAssemblyName(args[3]).Version != next)
                    throw new InvalidDataException("Не удалось подтвердить подпись или версию обновления.");
                try { using (var parent = Process.GetProcessById(Int32.Parse(args[1]))) if (!parent.WaitForExit(60000)) throw new TimeoutException("Приложение ещё открыто. Закройте его и повторите обновление."); }
                catch (ArgumentException) { }
                var installed = System.Reflection.AssemblyName.GetAssemblyName(args[2]);
                if (installed.Name != typeof(SelfUpdate).Assembly.GetName().Name || installed.Version != CurrentVersion
                    || !String.Equals(Hash(args[2]), Hash(typeof(SelfUpdate).Assembly.Location), StringComparison.Ordinal))
                    throw new InvalidDataException("Установленный файл Check Update изменился. Повторите проверку версии.");
                ReplaceAndRestart(args[3], args[2], args[5],
                    path => StartAndMonitor(ExecutableStartInfo(path), StartupObservationMilliseconds),
                    path => StartAndMonitor(ExecutableStartInfo(path), 0));
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show("Не удалось завершить обновление приложения.\n\n" + ex.Message, "Check Update");
            }
            return true;
        }
    }
}
