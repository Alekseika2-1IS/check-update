using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;

namespace UpdateHub
{
    public static class UpdatePolicy
    {
        public static bool IsUnknownVersion(string version)
        {
            return String.Equals((version ?? "").Trim(), "Unknown", StringComparison.OrdinalIgnoreCase);
        }

        public static string SteamAppId(string uninstall)
        {
            var match = Regex.Match(uninstall ?? "", "(?:^|\\s)\"?steam://uninstall/([1-9][0-9]{0,9})\"?\\s*\\z", RegexOptions.IgnoreCase);
            uint id;
            return match.Success && UInt32.TryParse(match.Groups[1].Value, out id) ? match.Groups[1].Value : null;
        }

        public static string SteamDetailsUri(string id)
        {
            if (id == null || SteamAppId("steam://uninstall/" + id) != id) throw new ArgumentException("Некорректный ID Steam.");
            return "steam://nav/games/details/" + id;
        }

        public static bool ShouldElevate(int code, bool msiDenied, bool alreadyElevated, bool scheduled)
        {
            return !alreadyElevated && !scheduled && (unchecked((uint)code) == 0x8A150019
                || (unchecked((uint)code) == 0x8A150030 && msiDenied));
        }

        public static bool IsMsiAdminMessage(string source, string message, string product, DateTime time, DateTime started)
        {
            return source == "MsiInstaller" && time >= started.AddSeconds(-1) && time <= DateTime.UtcNow.AddSeconds(1)
                && !String.IsNullOrWhiteSpace(product) && message != null
                && message.IndexOf(product, StringComparison.OrdinalIgnoreCase) >= 0 && Regex.IsMatch(message, @"\b1730\b");
        }

        private static bool MsiNeedsAdministrator(string product, DateTime started)
        {
            try
            {
                using (var log = new EventLog("Application"))
                {
                    int count = log.Entries.Count;
                    for (int i = count - 1; i >= Math.Max(0, count - 100); i--)
                    {
                        var entry = log.Entries[i];
                        var time = entry.TimeGenerated.ToUniversalTime();
                        if (time < started.AddSeconds(-1)) break;
                        if (entry.Source == "MsiInstaller" && IsMsiAdminMessage(entry.Source, entry.Message, product, time, started)) return true;
                    }
                }
            }
            catch (Exception) { /* Missing event-log access must never authorize elevation. */ }
            return false;
        }

        public static bool IsInstallerBusy(CommandResult result)
        {
            return result.Code == 1618 || unchecked((uint)result.Code) == 0x8A150102
                || Regex.IsMatch((result.Output ?? "") + "\n" + result.Error,
                    @"(?:exit code\s*:?|installer failed\s*:|failed with\s+)\s*1618\b", RegexOptions.IgnoreCase);
        }

        public static CommandResult Execute(Package package, bool scheduled, bool alreadyElevated,
            Func<string, bool, CommandResult> execute, Func<DateTime, bool> msiEvidence, Action<int> wait)
        {
            Winget.Quote(package.Id);
            if (package.SteamId != null) return new CommandResult { Code = unchecked((int)0x8A15002B), Error = "Эта программа обновляется через Steam." };
            bool unknown = IsUnknownVersion(package.Installed);
            if (scheduled && unknown) return new CommandResult { Code = unchecked((int)0x8A15002B), Error = "Неизвестная версия требует ручного подтверждения." };
            string arguments = Winget.UpgradeArguments(package.Id) + (unknown ? " --include-unknown" : "");
            DateTime started = DateTime.UtcNow;
            var result = execute(arguments, false);
            var trace = new StringBuilder();
            bool elevated = false;
            bool denied = !scheduled && !alreadyElevated && unchecked((uint)result.Code) == 0x8A150030 && msiEvidence(started);
            if (ShouldElevate(result.Code, denied, alreadyElevated, scheduled))
            {
                trace.AppendLine("Предыдущая попытка требует прав администратора. Запрошен UAC только для выбранного пакета.");
                elevated = true;
                result = execute(arguments, true);
            }
            if (IsInstallerBusy(result))
            {
                trace.AppendLine("Windows Installer занят. Через 5 секунд выполняется одна попытка установки или обновления того же пакета.");
                wait(5000);
                // Unlike upgrade, install can recover after the old MSI was removed
                // but the new installer returned 1618. No force/hash override is used.
                result = execute(Winget.RecoveryArguments(package.Id), elevated);
            }
            result.Output = trace.ToString() + result.Output;
            return result;
        }

        public static CommandResult Run(Package package, bool scheduled)
        {
            bool elevated;
            using (var identity = WindowsIdentity.GetCurrent())
                elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
            return Execute(package, scheduled, elevated, (arguments, admin) => admin ? RunElevated(arguments) : Winget.Run(arguments, -1),
                started => MsiNeedsAdministrator(package.Name, started), milliseconds => System.Threading.Thread.Sleep(milliseconds));
        }

        public static ProcessStartInfo ElevatedStartInfo(string arguments)
        {
            return new ProcessStartInfo(Winget.ExecutablePath(), arguments)
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Environment.SystemDirectory };
        }

        private static CommandResult RunElevated(string arguments)
        {
            DateTime started = DateTime.UtcNow;
            try
            {
                using (var process = Process.Start(ElevatedStartInfo(arguments)))
                {
                    if (process == null) throw new IOException("Windows не вернула процесс WinGet.");
                    int pid = process.Id;
                    process.WaitForExit();
                    return new CommandResult { Code = process.ExitCode, Output = ReadElevatedLog(pid, started) };
                }
            }
            catch (System.ComponentModel.Win32Exception ex)
            {
                if (ex.NativeErrorCode != 1223) throw;
                return new CommandResult { Code = unchecked((int)0x800704C7), Error = "Запрос прав Windows отменён. Обновление не повторялось." };
            }
        }

        private static string ReadElevatedLog(int pid, DateTime started)
        {
            try
            {
                string directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Packages", "Microsoft.DesktopAppInstaller_8wekyb3d8bbwe", "LocalState", "DiagOutputDir");
                foreach (var file in new DirectoryInfo(directory).EnumerateFiles("WinGet-*.log")
                    .Where(f => f.LastWriteTimeUtc >= started.AddSeconds(-2) && f.Length < 1024 * 1024)
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(12))
                {
                    string text = File.ReadAllText(file.FullName);
                    if (text.Contains("Process: winget.exe[" + pid + "]")) return text;
                }
            }
            catch (Exception) { /* Version verification remains independent of diagnostic-log access. */ }
            return "WinGet запущен с правами администратора. Детали доступны в его локальном журнале.";
        }
    }
}
