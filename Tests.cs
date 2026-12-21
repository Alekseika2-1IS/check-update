using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UpdateHub;

public static class Tests
{
    static int checks;
    static void Check(bool condition, string label) { if (!condition) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
    static string Row(string name, string id, string version, string available) { return name.PadRight(25) + id.PadRight(30) + version.PadRight(18) + available; }
    static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        window.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
        window.UpdateLayout();
        var content = (FrameworkElement)window.Content;
        var bitmap = new RenderTargetBitmap((int)content.ActualWidth, (int)content.ActualHeight, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, name))) encoder.Save(stream);
    }
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length == 3 && args[0] == "--startup-fixture")
        {
            System.Threading.Thread.Sleep(Int32.Parse(args[2]));
            Environment.Exit(Int32.Parse(args[1]));
            return;
        }
        if (args.Contains("--rollback-only")) { CheckStartupRollback(); return; }
        if (args.Contains("--session-diagnostics-only")) { CheckSessionDiagnostics(); return; }
        if (args.Contains("--update-policy-only")) { CheckUpdatePolicy(); return; }
        if (args.Contains("--history-names-only")) { CheckHistoryNames(); return; }
        if (args.Contains("--history-live-audit"))
        {
            var scan = Winget.Run("list --source winget --accept-source-agreements --disable-interactivity", 120000);
            Check(scan.Code == 0, "real catalog read succeeds");
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UpdateHub", "history.jsonl");
            byte[] before = File.ReadAllBytes(path);
            var entries = new UpdateHistory(path).Read();
            var facts = entries.Select(entry => entry.Name + "|" + entry.Before + "|" + entry.Requested + "|" + entry.Installed + "|" + entry.Time.Ticks + "|" + entry.Result).ToArray();
            UpdateHistory.ResolveNames(entries, Winget.Parse(scan.Output));
            foreach (var entry in entries.Where(entry => entry.DisplayName != entry.Name))
                Console.WriteLine(entry.PackageId + ": " + entry.Name + " -> " + entry.DisplayName);
            Check(entries.Select(entry => entry.Name + "|" + entry.Before + "|" + entry.Requested + "|" + entry.Installed + "|" + entry.Time.Ticks + "|" + entry.Result).SequenceEqual(facts),
                "live resolution preserves every recorded fact");
            Check(File.ReadAllBytes(path).SequenceEqual(before), "live history file remains byte-for-byte unchanged");
            Console.WriteLine("Resolved labels: " + entries.Count(entry => entry.DisplayName != entry.Name));
            return;
        }
        if (args.Contains("--read-only-scan"))
        {
            var scan = Winget.Run("list --source winget --accept-source-agreements --disable-interactivity", 120000);
            Check(scan.Code == 0, "real read-only WinGet scan succeeds without starting the scheduler");
            Check(Winget.Parse(scan.Output).Count > 0, "real read-only WinGet output parses");
            return;
        }
        CheckAutomaticInstallArguments();
        CheckHistoryNames();
        CheckSessionDiagnostics();
        CheckUpdatePolicy();
        CheckStartupRollback();
        CheckProgramTransferAndSchedule();
        CheckRateLimitResponse();
        CheckShortcutIcon();
        Check(NvidiaUpdates.InstalledVersion("32.0.16.2124") == new Version(621, 24)
            && NvidiaUpdates.InstalledVersion("32.0.15.6094") == new Version(560, 94)
            && NvidiaUpdates.InstalledVersion("32.0") == null, "NVIDIA Windows driver versions convert to catalog versions");
        Check(NvidiaUpdates.LoggingNotice(NvidiaUpdates.InstalledVersion("32.0.16.2124")).Contains("возможна")
            && NvidiaUpdates.LoggingNotice(NvidiaUpdates.InstalledVersion("32.0.16.2140")).Contains("исправление")
            && NvidiaUpdates.LoggingNotice(new Version(621, 41)) == null && NvidiaUpdates.LoggingNotice(null) == null,
            "NVIDIA logging notices apply only to the specifically documented versions");
        string hardware = "2486_10DE_87C6_1043";
        string offer = "{\"criteria\":{\"IsSupported\":{\"state\":\"true\",\"DeviceID\":\"2486\",\"Vendor\":\"10DE\",\"SubSystemID\":\"87C6\",\"SubVendorID\":\"1043\"}},\"DriverAttributes\":{\"Version\":\"621.24\",\"IsCRD\":1,\"IsBeta\":0,\"IsDC\":1}}";
        Check(NvidiaUpdates.ReadOffer(offer, hardware, true) == new Version(621, 24)
            && NvidiaUpdates.ReadOffer(offer, hardware, false) == null
            && NvidiaUpdates.ReadOffer(offer, "2486_10DE_0000_1043", true) == null
            && NvidiaUpdates.ReadOffer(offer.Replace("\"IsBeta\":0", "\"IsBeta\":1"), hardware, true) == null,
            "NVIDIA offers must match adapter and channel and exclude beta");
        Check(Winget.UpgradeNeedsVerification(unchecked((int)0x8A150109))
            && !Winget.UpgradeNeedsVerification(unchecked((int)0x8A15010A)), "WinGet distinguishes a pending restart from an installation that should be retried");
        string historyPath = Path.Combine(Path.GetTempPath(), "CheckUpdate-history-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var history = new UpdateHistory(historyPath);
            var entry = new HistoryEntry { Name = "Пример", Before = "1.0", Requested = "2.0", Result = "Версия не подтверждена" };
            history.Append(entry);
            entry.Verify(new Package { Installed = "1.0", Available = "2.0" }, true);
            Check(entry.Installed == null, "stale version is not recorded as installed");
            File.AppendAllText(historyPath, "{");
            entry.Verify(new Package { Installed = "2.0" }, true);
            history.Append(entry);
            var failed = new HistoryEntry { Name = "Другая программа", Before = "2.0", Requested = "3.0", Result = "Не завершено" };
            history.Append(failed);
            var reopened = new UpdateHistory(historyPath).Read();
            Check(reopened.Count == 2 && reopened.Any(row => row.Id == entry.Id && row.Target == "2.0" && row.Result == "Установлено")
                && reopened.Any(row => row.Id == failed.Id && row.Result == "Не завершено"), "history survives restart and a truncated line without duplicate attempts");
            var matching = new Package { Name = "Другая программа", Id = "Vendor.App" };
            var other = new Package { Name = matching.Name, Id = "Other.App" };
            Check(failed.CanRetry && !failed.CanRecheck && failed.FindPackage(new[] { matching, other }) == null,
                "legacy recovery rejects ambiguous program names");
            failed.PackageId = matching.Id;
            Check(failed.FindPackage(new[] { matching, other }) == matching, "recovery uses the saved package ID");
        }
        finally { File.Delete(historyPath); }
        string header = Row("Name", "Id", "Version", "Available") + "\n" + new string('-', 90) + "\n";
        var parsed = Winget.Parse(header + Row("Пример приложения", "Vendor.Example", "< 2.0", "3.0") + "\n" + Row("Other", "Vendor.Other", "1.0", ""));
        Check(parsed.Count == 2 && parsed.Any(p => p.Id == "Vendor.Example" && p.Available == "3.0" && p.Installed == "< 2.0"), "localized names and versions");
        Check(parsed.Count(p => p.CanUpdate) == 1 && parsed.All(p => !p.Selected), "updates optional and unselected by default");
        parsed = Winget.Parse(header + Row("Truncated", "Vendor.Long…", "1", "2") + "\n" + Row("Safe", "Vendor.Safe", "1", "2"));
        Check(parsed.Count == 1 && parsed[0].Id == "Vendor.Safe", "clipped identifiers excluded");
        parsed = Winget.Parse(header + Row("One", "Vendor.Same", "1", "") + "\n" + Row("One", "Vendor.Same", "1", "2"));
        Check(parsed.Count == 1 && parsed[0].CanUpdate, "duplicate targets merged");
        string three = "Name                     Id                            Version\n" + new string('-', 80) + "\n" + Row("Example", "Vendor.Example", "1", "");
        Check(!Winget.Parse(three)[0].CanUpdate, "table without update column");
        bool rejected = false; try { Winget.Parse("Unexpected response"); } catch (FormatException) { rejected = true; }
        Check(rejected, "unexpected output fails visibly");
        rejected = false; try { Winget.Quote("Vendor.App --all"); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "invalid target rejected");
        int scans = 0; int waits = 0;
        var verified = UpdateVerifier.VerifyAsync(new[] { "Vendor.App" }, () => {
            scans++;
            return Task.FromResult(new System.Collections.Generic.List<Package> { new Package { Id = "Vendor.App", Installed = scans == 1 ? "1" : "2", Available = scans == 1 ? "2" : "" } });
        }, milliseconds => { waits++; return Task.FromResult(0); }).GetAwaiter().GetResult();
        Check(scans == 2 && waits == 1 && verified.Pending == 0 && !verified.Packages[0].CanUpdate, "delayed Windows data refreshed automatically");
        scans = 0;
        verified = UpdateVerifier.VerifyAsync(new[] { "Vendor.App" }, () => {
            scans++;
            return Task.FromResult(new System.Collections.Generic.List<Package> { new Package { Id = "Vendor.App", Available = "2" } });
        }, milliseconds => Task.FromResult(0)).GetAwaiter().GetResult();
        Check(scans == 4 && verified.Pending == 1, "unconfirmed updates remain visible with bounded retries");
        scans = 0;
        verified = UpdateVerifier.VerifyAsync(new[] { "Vendor.App" }, () => {
            scans++; throw new IOException("offline");
        }, milliseconds => Task.FromResult(0)).GetAwaiter().GetResult();
        Check(scans == 4 && verified.Packages == null && verified.Error != null, "scan failure does not fabricate successful removal");
        scans = 0;
        verified = UpdateVerifier.VerifyAsync(new[] { "Vendor.App" }, () => {
            scans++;
            if (scans == 1) throw new IOException("temporary");
            return Task.FromResult(new System.Collections.Generic.List<Package> { new Package { Id = "Vendor.App", Installed = "2", Available = "" } });
        }, milliseconds => Task.FromResult(0)).GetAwaiter().GetResult();
        Check(scans == 2 && verified.Error == null && verified.Pending == 0, "temporary scan failure recovers");
        Check(SelfUpdate.ParseVersion("v1.2.3") == new Version(1, 2, 3, 0) && SelfUpdate.ParseVersion("v1.2.3-beta") == null, "stable release version parsing");
        Check(!SelfUpdate.IsTrustedAsset("https://github.com/other/app/releases/download/v9.0.0/Check-Update.exe", "v9.0.0", SelfUpdate.AssetName)
            && !SelfUpdate.IsTrustedAsset("http://github.com/" + SelfUpdate.Repository + "/releases/download/v9.0.0/Check-Update.exe", "v9.0.0", SelfUpdate.AssetName),
            "foreign update sources rejected");
        Check(SelfUpdate.IsTrustedAssetRedirect(new Uri("https://release-assets.githubusercontent.com/file?signature=example"))
            && !SelfUpdate.IsTrustedAssetRedirect(new Uri("https://example.org/file"))
            && !SelfUpdate.IsTrustedAssetRedirect(new Uri("http://release-assets.githubusercontent.com/file")),
            "release redirects stay on the HTTPS GitHub asset host");
        string releaseJson = "{\"tag_name\":\"v9.0.0\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\"Check-Update.exe\",\"size\":100,\"browser_download_url\":\"https://github.com/" + SelfUpdate.Repository + "/releases/download/v9.0.0/Check-Update.exe\"},{\"name\":\"Check-Update.exe.sha256\",\"size\":64,\"browser_download_url\":\"https://github.com/" + SelfUpdate.Repository + "/releases/download/v9.0.0/Check-Update.exe.sha256\"}]}";
        rejected = false;
        try { SelfUpdate.ParseRelease(releaseJson, new Version(1, 0, 0, 0)); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "a newer unsigned release is refused");
        releaseJson = releaseJson.Insert(releaseJson.LastIndexOf(']'),
            ",{\"name\":\"Check-Update.exe.sig\",\"size\":384,\"browser_download_url\":\"https://github.com/"
            + SelfUpdate.Repository + "/releases/download/v9.0.0/Check-Update.exe.sig\"}");
        Check(SelfUpdate.ParseRelease(releaseJson, new Version(1, 0, 0, 0)) != null, "new release with expected assets detected");
        Check(!SelfUpdate.VerifyReleaseSignature("v9.0.0", SelfUpdate.AssetName, new string('0', 64), new byte[384]),
            "an invalid release signature is refused");
        Check(!SelfUpdate.ValidHash(new string('a', 64) + "\n"), "checksum must end after the 64th hex digit");
        rejected = false;
        try { SelfUpdate.ParseRelease(releaseJson.Replace("/v9.0.0/", "/v8.0.0/"), new Version(1, 0, 0, 0)); }
        catch (InvalidDataException) { rejected = true; }
        Check(rejected, "release asset paths must match the exact release tag");
        Check(SelfUpdate.ParseRelease(releaseJson, new Version(9, 0, 0, 0)) == null && SelfUpdate.ParseRelease(releaseJson.Replace("\"prerelease\":false", "\"prerelease\":true"), new Version(1, 0)) == null, "current versions and previews ignored");
        rejected = false; try { SelfUpdate.ParseRelease(releaseJson.Replace("Check-Update.exe.sha256", "wrong.txt"), new Version(1, 0)); } catch (InvalidDataException) { rejected = true; }
        Check(rejected, "release missing checksum rejected");
        string temp = Path.Combine(Path.GetTempPath(), "CheckUpdate-test-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(temp);
        string source = Path.Combine(temp, "new.exe"), destination = Path.Combine(temp, "app.exe");
        File.WriteAllText(source, "new version"); File.WriteAllText(destination, "old version");
        bool started = false;
        bool blockedWrite = false;
        SelfUpdate.ReplaceAndRestart(source, destination, SelfUpdate.Hash(source), path =>
        {
            started = File.ReadAllText(path) == "new version";
            try { using (File.OpenWrite(path)) { } }
            catch (IOException) { blockedWrite = true; }
        });
        Check(blockedWrite, "verified installed executable remains read-only until restart");
        Check(started && File.ReadAllText(destination + ".previous") == "old version", "update replaces file and preserves previous version");
        File.WriteAllText(destination, "restore this version");
        try { SelfUpdate.ReplaceAndRestart(source, destination, SelfUpdate.Hash(source), path => { throw new IOException("restart failed"); }); } catch (IOException) { }
        Check(File.ReadAllText(destination) == "restore this version", "restart failure restores previous executable");
        rejected = false; try { SelfUpdate.ReplaceAndRestart(source, destination, new string('0', 64), path => { }); } catch (InvalidDataException) { rejected = true; }
        Check(rejected && File.ReadAllText(destination) == "restore this version", "checksum mismatch leaves installed file intact");
        File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), source, true);
        SelfUpdate.ReplaceAndRestart(source, destination, SelfUpdate.Hash(source), path =>
        {
            using (var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path, "/d /c exit 0")
            { UseShellExecute = false, CreateNoWindow = true }))
                Check(process.WaitForExit(5000) && process.ExitCode == 0, "Windows launches the locked verified executable");
        });
        File.Delete(source); File.Delete(destination); File.Delete(destination + ".previous"); Directory.Delete(temp);
        bool offline = args.Contains("--offline");
        var real = parsed;
        if (!offline)
        {
            var result = Winget.Run("list --source winget --disable-interactivity", 120000);
            Check(result.Code == 0, "real read-only winget scan");
            real = Winget.Parse(result.Output);
            Check(real.Count > 0, "real packages parsed");
        }
        Console.WriteLine("Recognized: " + real.Count + ", with updates: " + real.Count(p => p.CanUpdate));
        var app = new Application();
        var window = new MainWindow(!offline, offline ? new Func<Task<System.Collections.Generic.List<Package>>>(
            () => Task.FromResult(new System.Collections.Generic.List<Package>())) : null) { ShowActivated = false, Left = -10000, Top = -10000 };
        if (!offline)
        {
            var startup = (System.Windows.Controls.CheckBox)typeof(MainWindow).GetField("scanOnStartup", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
            startup.IsChecked = true;
        }
        System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(window.Dispatcher));
        window.Show();
        CheckInterfaceFont(window);
        Capture(window, "preview-empty.png");
        if (!offline)
        {
            var frame = new DispatcherFrame();
            var busyField = typeof(MainWindow).GetField("busy", BindingFlags.Instance | BindingFlags.NonPublic);
            var deadline = DateTime.UtcNow.AddSeconds(130);
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (sender, e) =>
            {
                if (!(bool)busyField.GetValue(window) || DateTime.UtcNow >= deadline) frame.Continue = false;
            };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Check(!(bool)busyField.GetValue(window), "startup scan finishes");
        }
        else
        {
            CheckEmptyProgramList(window);
            typeof(MainWindow).GetMethod("ReplacePackages", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, new object[] { real, false });
            typeof(MainWindow).GetMethod("ShowProgress", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, new object[] { "Проверка завершена", 1, 1, false });
        }
        var field = typeof(MainWindow).GetField("packages", BindingFlags.Instance | BindingFlags.NonPublic);
        Check(((System.Collections.ICollection)field.GetValue(window)).Count > 0, offline ? "window displays offline fixture" : "startup scan fills the list without a manual check");
        var items = (System.Collections.ObjectModel.ObservableCollection<Package>)field.GetValue(window);
        var search = (System.Windows.Controls.TextBox)typeof(MainWindow).GetField("search", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        CheckSearchField(window, search);
        var view = System.Windows.Data.CollectionViewSource.GetDefaultView(items);
        var target = items.First();
        var onlyUpdates = (System.Windows.Controls.CheckBox)typeof(MainWindow).GetField("onlyUpdates", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        if (!items.Any(p => p.CanUpdate)) { onlyUpdates.IsChecked = false; view.Refresh(); }
        else target = items.First(p => p.CanUpdate);
        search.Text = target.Id.ToLowerInvariant();
        Check(view.Cast<Package>().Count() == 1 && view.Cast<Package>().First().Id == target.Id, "search finds identifier regardless of case");
        var select = (System.Windows.Controls.CheckBox)typeof(MainWindow).GetField("selectAll", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        select.IsChecked = true; select.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        Check(items.Count(p => p.Selected) == (target.CanUpdate ? 1 : 0) && target.Selected == target.CanUpdate, "select all only selects visible updateable results");
        var selectedCounter = (System.Windows.Controls.TextBlock)typeof(MainWindow).GetField("selectedCount", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        Check(selectedCounter.Text == items.Count(p => p.Selected).ToString(), "selected counter follows selection through search");
        if (target.CanSelect)
        {
            search.Text = "no-such-package-for-selection-test";
            Check(select.IsChecked == false && !select.IsEnabled && target.Selected,
                "select shown resets for an empty filter and keeps the hidden selection");
            search.Text = target.Id;
            Check(select.IsChecked == true && select.IsEnabled, "select shown follows the newly visible selection");
            target.Selected = false;
            Check(select.IsChecked == false, "clearing an individual row updates the select shown checkbox");
            target.Selected = true;
        }
        CheckUpdateControls(window, select);
        foreach (var p in items) p.Selected = false; select.IsChecked = false;
        search.Text = "no-such-program-xyz";
        Check(!view.Cast<Package>().Any(), "unmatched search returns empty view");
        Capture(window, "preview-search-empty.png");
        search.Clear();
        Check(view.Cast<Package>().Count() == items.Count(p => onlyUpdates.IsChecked != true || p.CanUpdate), "clearing search restores active filter");
        if (target.CanUpdate)
        {
            target.Skipped = true;
            onlyUpdates.IsChecked = true;
            view.Refresh();
            Check(!target.CanSelect && !view.Cast<Package>().Contains(target), "skipped version is hidden from updates and excluded from selection");
            onlyUpdates.IsChecked = false;
            view.Refresh();
            Check(view.Cast<Package>().Contains(target), "skipped version remains accessible in all programs");
            target.Skipped = false;
            onlyUpdates.IsChecked = true;
            view.Refresh();
            Check(target.CanSelect && view.Cast<Package>().Contains(target), "restoring skipped version returns it to updates");
        }
        var meter = (System.Windows.Controls.ProgressBar)typeof(MainWindow).GetField("progress", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        Check(!meter.IsIndeterminate && meter.Value == meter.Maximum, "scan progress completes");
        typeof(MainWindow).GetMethod("ShowProgress", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, new object[] { "Queue test", 1, 3, false });
        Check(meter.Value == 1 && meter.Maximum == 3 && !meter.IsIndeterminate, "queue progress measures completed programs");
        typeof(MainWindow).GetMethod("ShowProgress", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, new object[] { "Проверка завершена", 1, 1, false });
        Capture(window, "preview.png");
        window.Width = window.MinWidth; window.Height = window.MinHeight;
        Capture(window, "preview-small.png");
        CheckVisualEffects(window);
        CheckCardLighting(window);
        var table = (System.Windows.Controls.DataGrid)typeof(MainWindow).GetField("table", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        var action = (System.Windows.Controls.Button)typeof(MainWindow).GetField("rowRecovery", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
        var attempt = new HistoryEntry { PackageId = target.Id, Requested = target.Available, Result = "Не завершено", Detail = "Закройте программу." };
        target.LastAttempt = attempt;
        table.SelectedItem = null;
        table.SelectedItem = target;
        Check(action.Visibility == Visibility.Visible && (string)action.Content == "Повторить обновление", "failed program row offers individual retry");
        attempt.Result = "Версия не подтверждена";
        typeof(MainWindow).GetMethod("RefreshRecoveryButtons", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
        Check((string)action.Content == "Сверить версию", "unconfirmed program row offers verification");
        target.SteamId = "1905180";
        typeof(MainWindow).GetMethod("RefreshRecoveryButtons", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(window, null);
        Check(action.Visibility == Visibility.Visible && (string)action.Content == "Открыть Steam" && !target.CanSelect,
            "Steam row offers its own manager instead of a WinGet retry");
        target.SteamId = null;
        if (!offline)
        {
            var checkingSystem = typeof(MainWindow).GetField("checkingSystem", BindingFlags.Instance | BindingFlags.NonPublic);
            var deadline = DateTime.UtcNow.AddSeconds(130);
            while ((bool)checkingSystem.GetValue(window) && DateTime.UtcNow < deadline) WaitForAnimation(100);
            Check(!(bool)checkingSystem.GetValue(window), "system checks finish independently of the program scan");
        }
        if (target.CanUpdate) CheckMaintenanceCard(window, target);
        CheckJournal(window);
        CheckSidebarNavigation(window);
        CheckConfirmations(window);
        CheckHistoryNamesInterface();
        window.Close(); app.Shutdown();
        Console.WriteLine("All " + checks + " checks passed. No updates installed.");
    }

    private static void CheckSearchField(MainWindow window, System.Windows.Controls.TextBox input)
    {
        var host = (System.Windows.Controls.Grid)input.Parent;
        var hint = (System.Windows.Controls.TextBlock)host.Children[1];
        var previousFocus = System.Windows.Input.FocusManager.GetFocusedElement(window);
        System.Windows.Input.FocusManager.SetFocusedElement(window, null);
        input.Clear();
        window.UpdateLayout();
        Check(hint.Visibility == Visibility.Visible, "empty search field shows its hint without focus");
        System.Windows.Input.FocusManager.SetFocusedElement(window, input);
        window.UpdateLayout();
        Check(input.IsFocused && hint.Visibility == Visibility.Collapsed, "search hint hides on focus before typing");
        input.Text = "abc";
        window.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
        window.UpdateLayout();
        var caret = input.GetRectFromCharacterIndex(0);
        Check(!caret.IsEmpty && caret.X <= 9, "search caret starts close to the left edge (" + caret + ")");
        System.Windows.Input.FocusManager.SetFocusedElement(window, null);
        Check(hint.Visibility == Visibility.Collapsed, "search hint stays hidden while the field has text");
        input.Clear();
        Check(hint.Visibility == Visibility.Visible, "search hint returns when the empty field loses focus");
        System.Windows.Input.FocusManager.SetFocusedElement(window, previousFocus);
    }

    private static void CheckJournal(MainWindow window)
    {
        var file = Path.Combine(Path.GetTempPath(), "CheckUpdate-journal-" + Guid.NewGuid().ToString("N") + ".log");
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var pathField = typeof(MainWindow).GetField("logFile", flags);
        var logPath = pathField.GetValue(window);
        string fixture = "2026-11-24 10:15:10Z Проверка: 0\r\nКаталог успешно прочитан.\r\n" +
            "2026-11-24 10:15:22Z Обновление Example.App: 1603\r\n\u001b[31mУстановщик вернул ошибку.\u001b[0m\r\nСохраните работу и закройте программу.\r\n" +
            "2026-11-24 10:16:12Z [Ошибка] Проверка Windows Update: нет подключения.\r\n";
        try
        {
            Check(JournalSnapshot.Read(file).Entries.Count == 0, "missing activity log is an empty journal");
            File.WriteAllText(file, fixture);
            var snapshot = JournalSnapshot.Read(file);
            Check(snapshot.Entries.Count == 3 && !snapshot.Entries[0].IsError && snapshot.Entries.Skip(1).All(entry => entry.IsError)
                && snapshot.Entries[1].Message.Contains("Сохраните работу") && !snapshot.Entries[1].Message.Contains("\u001b"),
                "journal keeps multiline details and detects legacy and marked errors");
            Check(!new JournalEntry(null, "Обновление Example.App: -1978334967").IsError,
                "journal does not flag a successful installation that requires a restart");
            File.WriteAllText(file, new string('я', 150000) + "\r\n" + fixture);
            snapshot = JournalSnapshot.Read(file);
            Check(snapshot.Truncated && snapshot.Entries.Count == 3 && snapshot.Entries[0].Timestamp != null,
                "large logs show recent complete entries");
            File.WriteAllText(file, fixture);
            pathField.SetValue(window, file);
            typeof(MainWindow).GetMethod("Log", flags).Invoke(window, new object[] { "UTC timestamp regression", false });
            string logged = JournalSnapshot.Read(file).Entries.Last().Timestamp;
            var instant = DateTime.ParseExact(logged, "yyyy-MM-dd HH:mm:ss'Z'", System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal);
            Check(Math.Abs((DateTime.UtcNow - instant).TotalSeconds) < 5, "journal Z timestamp records UTC rather than local time");
            File.WriteAllText(file, fixture);

            var shell = (System.Windows.Controls.Grid)window.Content;
            var sidebar = (System.Windows.Controls.DockPanel)((System.Windows.Controls.Border)shell.Children[0]).Child;
            var links = ((System.Windows.Controls.StackPanel)sidebar.Children[2]).Children.OfType<System.Windows.Controls.Button>().ToArray();
            links.Last().RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var reading = typeof(MainWindow).GetField("readingJournal", flags);
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while ((bool)reading.GetValue(window) && DateTime.UtcNow < deadline) WaitForAnimation(30);
            Check(!(bool)reading.GetValue(window) && shell.Children[4].IsVisible
                && System.Windows.Automation.AutomationProperties.GetItemStatus(links.Last()) == "Выбран раздел",
                "journal opens and finishes loading inside the main window");
            var editor = (System.Windows.Controls.RichTextBox)typeof(MainWindow).GetField("journalText", flags).GetValue(window);
            var errorHeading = (System.Windows.Documents.Run)((System.Windows.Documents.Paragraph)editor.Document.Blocks.LastBlock).Inlines.FirstInline;
            Check(editor.Document.Blocks.Count == 3 && errorHeading.Foreground.ToString() == "#FFFFBF77",
                "journal highlights errors in the log viewer");
            Capture(window, "preview-journal.png");
            var errors = (System.Windows.Controls.CheckBox)typeof(MainWindow).GetField("journalErrorsOnly", flags).GetValue(window);
            errors.IsChecked = true;
            errors.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(editor.Document.Blocks.Count == 2, "journal errors-only filter excludes successful records");
            var search = (System.Windows.Controls.TextBox)typeof(MainWindow).GetField("journalSearch", flags).GetValue(window);
            CheckSearchField(window, search);
            search.Text = "сохраните работу";
            Check(editor.Document.Blocks.Count == 1, "journal search matches multiline content while keeping the error filter");
            search.Clear();
            errors.IsChecked = false;
            errors.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            File.AppendAllText(file, "2026-11-24 10:17:10Z Проверка: 0\r\n");
            var refresh = (System.Windows.Controls.Button)typeof(MainWindow).GetField("journalRefresh", flags).GetValue(window);
            refresh.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            deadline = DateTime.UtcNow.AddSeconds(5);
            while ((bool)reading.GetValue(window) && DateTime.UtcNow < deadline) WaitForAnimation(30);
            Check(editor.Document.Blocks.Count == 4, "journal refresh loads newly appended records");
            links[0].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(!shell.Children[4].IsVisible, "leaving the journal restores the programs page");
        }
        finally
        {
            pathField.SetValue(window, logPath);
            File.Delete(file);
        }
    }

    private static void CheckInterfaceFont(MainWindow window)
    {
        var faces = window.FontFamily.GetTypefaces().ToList();
        var regular = faces.First(t => t.Weight == FontWeights.Normal);
        GlyphTypeface glyphs;
        Check(regular.TryGetGlyphTypeface(out glyphs) && glyphs.FamilyNames.Values.Any(name => name == "Manrope")
            && "Обновления Ёё".Where(c => !Char.IsWhiteSpace(c)).All(c => glyphs.CharacterToGlyphMap.ContainsKey(c))
            && faces.Any(t => t.Weight == FontWeights.SemiBold) && faces.Any(t => t.Weight == FontWeights.Bold),
            "embedded Manrope covers Russian text and includes heading weights");
    }

    private static void CheckEmptyProgramList(MainWindow window)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var caption = (TextBlock)typeof(MainWindow).GetField("emptyTitle", flags).GetValue(window);
        var failed = typeof(MainWindow).GetField("programScanFailed", flags);
        var refresh = typeof(MainWindow).GetMethod("RefreshView", flags);
        Check(caption.Text == "Начнём с проверки", "the initial catalog invites the user to scan");
        failed.SetValue(window, true);
        refresh.Invoke(window, null);
        Check(caption.Text == "Не удалось проверить программы", "a failed scan gets a distinct empty state");
        typeof(MainWindow).GetMethod("ReplacePackages", flags).Invoke(window, new object[] { new System.Collections.Generic.List<Package>(), false });
        Check(caption.Text == "Список программ пуст", "a successful empty scan is displayed as an empty catalog");
    }

    private static void CheckHistoryNamesInterface()
    {
        string directory = Path.Combine(Path.GetTempPath(), "CheckUpdate-history-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "history.jsonl");
        var storage = new UpdateHistory(path);
        storage.Append(new HistoryEntry { PackageId = "Happ.Happ", Name = "Happ - Proxy Utility 4.8.3(640)",
            Before = "< 4.8.11", Requested = "4.8.17", Installed = "> 4.8.17", Result = "Установлено" });
        byte[] before = File.ReadAllBytes(path);
        int mode = 0, calls = 0;
        Func<Task<System.Collections.Generic.List<Package>>> lookup = () =>
        {
            calls++;
            if (mode == 2) return Task.FromResult<System.Collections.Generic.List<Package>>(null);
            if (mode == 1)
            {
                var failed = new TaskCompletionSource<System.Collections.Generic.List<Package>>();
                failed.SetException(new IOException("Test catalog unavailable"));
                return failed.Task;
            }
            return Task.FromResult(new System.Collections.Generic.List<Package> {
                new Package { Id = "Happ.Happ", Name = "Happ - Proxy Utility 4.8.17(657)", Installed = "> 4.8.17" } });
        };
        var window = new MainWindow(false, lookup) { ShowActivated = false, WindowStartupLocation = WindowStartupLocation.Manual, Left = -10000, Top = -10000 };
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(MainWindow).GetField("updateHistory", flags).SetValue(window, storage);
        typeof(MainWindow).GetField("logFile", flags).SetValue(window, Path.Combine(directory, "activity.log"));
        try
        {
            window.Show();
            var shell = (Grid)window.Content;
            var sidebar = (DockPanel)((Border)shell.Children[0]).Child;
            var links = ((StackPanel)sidebar.Children[2]).Children.OfType<Button>().ToArray();
            links.Single(button => System.Windows.Automation.AutomationProperties.GetName(button) == "История")
                .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var grid = (DataGrid)typeof(MainWindow).GetField("historyTable", flags).GetValue(window);
            var refresh = (Button)typeof(MainWindow).GetField("historyNamesRefresh", flags).GetValue(window);
            Check(calls == 1 && ((System.Collections.Generic.IEnumerable<HistoryEntry>)grid.ItemsSource).Single().DisplayName.Contains("4.8.17(657)"),
                "opening history without a catalog resolves old records using a read-only lookup");
            Check(((System.Windows.Data.Binding)((DataGridTextColumn)grid.Columns[1]).Binding).Path.Path == "DisplayName",
                "the history column and sorting use the resolved display name");
            Capture(window, "preview-history-names.png");
            mode = 1;
            refresh.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(((System.Collections.Generic.IEnumerable<HistoryEntry>)grid.ItemsSource).Single().DisplayName.Contains("4.8.17(657)"),
                "a failed name lookup retains the last successful catalog instead of erasing labels");
            mode = 2;
            refresh.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(((System.Collections.Generic.IEnumerable<HistoryEntry>)grid.ItemsSource).Single().DisplayName.Contains("4.8.17(657)"),
                "a null catalog cannot discard the previously resolved history names");
            Check(refresh.IsEnabled && !(bool)typeof(MainWindow).GetField("busy", flags).GetValue(window)
                && ((TextBlock)typeof(MainWindow).GetField("historyMessage", flags).GetValue(window)).Text.Contains("не удалось"),
                "failed history lookup restores controls and explains stale metadata");
            Check(File.ReadAllBytes(path).SequenceEqual(before), "resolving old history labels never rewrites its original stored facts");
        }
        finally { window.Close(); Directory.Delete(directory, true); }
    }

    private static void CheckHistoryNames()
    {
        var display = typeof(HistoryEntry).GetProperty("DisplayName");
        var names = typeof(UpdateHistory).GetMethod("ResolveNames");
        Check(display != null && names != null, "history separates the current display label from the historical name");
        Action<HistoryEntry, Package[]> resolve = (row, catalog) => names.Invoke(null, new object[] { new[] { row }, catalog });
        Func<HistoryEntry, string> label = row => (string)display.GetValue(row, null);
        var entry = new HistoryEntry { PackageId = "Happ.Happ", Name = "Happ - Proxy Utility 4.8.3(640)",
            Before = "< 4.8.11", Requested = "4.8.17", Result = "Версия не подтверждена", Time = new DateTime(2026, 12, 21, 10, 20, 30, 123, DateTimeKind.Utc) };
        var current = new Package { Id = "happ.happ", Name = "Happ - Proxy Utility 4.8.17(657)", Installed = "> 4.8.17" };
        string original = entry.Name, before = entry.Before, requested = entry.Requested, id = entry.Id;
        DateTime time = entry.Time;
        entry.Verify(current, true);
        Check(label(entry) == current.Name && entry.Name == original && entry.Before == before && entry.Requested == requested
            && entry.Id == id && entry.Time == time && entry.Installed == "> 4.8.17", "successful verification refreshes the label without rewriting historical facts");
        string confirmed = entry.Installed, result = entry.Result, detail = entry.Detail;
        current.Name = "Happ - Proxy Utility 5.0.0";
        current.Installed = "5.0.0";
        resolve(entry, new[] { current });
        Check(label(entry) == current.Name && entry.Installed == confirmed && entry.Result == result && entry.Detail == detail,
            "later catalog names never replace the recorded version or result of an older attempt");
        resolve(entry, new Package[0]);
        Check(label(entry) == "Happ - Proxy Utility 4.8.17(657)", "without a current catalog the last verified label is retained");
        string path = Path.Combine(Path.GetTempPath(), "CheckUpdate-history-names-" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            var history = new UpdateHistory(path);
            history.Append(entry);
            var read = history.Read().Single();
            Check(label(read) == label(entry) && read.Name == original && read.Before == before && read.Time == time,
                "the verified label survives restart while the original history record remains readable");
            Check(!File.ReadAllText(path).Contains("DisplayName"), "catalog-only display labels are not serialized as historical facts");
        }
        finally { File.Delete(path); }
        var mysql = new HistoryEntry { PackageId = "Oracle.MySQL", Name = "MySQL Server 8.0", Requested = "8.4.9", Installed = "8.4.9", Result = "Установлено" };
        resolve(mysql, new[] { new Package { Id = "Oracle.MySQL", Name = "MySQL Installer", Installed = "1.6.15.0", DetectedVersions = new[] { "1.6.15.0", "8.0.43", "8.4.9" } } });
        Check(label(mysql) == mysql.Name, "a shared ID never renames a server after an unrelated installer component");
        resolve(mysql, new[] { new Package { Id = "Oracle.MySQL", Name = "A" }, new Package { Id = "Oracle.MySQL", Name = "B" } });
        Check(label(mysql) == mysql.Name, "ambiguous duplicate IDs fail closed for name resolution");
        var legacy = new HistoryEntry { Name = "Legacy 1.0" };
        resolve(legacy, new[] { new Package { Id = "Vendor.Legacy", Name = "Legacy 2.0" } });
        Check(label(legacy) == "Legacy 1.0", "old records without IDs are not matched by fuzzy names or stripped version numbers");
        var samples = new[] { "Bruno 4.4.0", "CrystalDiskInfo 9.9.5", "Microsoft .NET Runtime - 8.0.34 (x64)",
            "Microsoft Visual C++ 2005 Redistributable", "7-Zip 26.06 (x64)", "Python 3.14.11 (64-bit)", "Программа для учёбы 2027" };
        foreach (string name in samples)
        {
            var row = new HistoryEntry { PackageId = "Vendor.App", Name = "Старая подпись", Result = "Не завершено", Before = "1", Requested = "2" };
            resolve(row, new[] { new Package { Id = "Vendor.App", Name = name, Installed = "1" } });
            Check(label(row) == name && row.Result == "Не завершено" && row.Installed == null,
                "generic ID-based names preserve all product digits and failure facts: " + name);
            resolve(row, new[] { new Package { Id = "Vendor.Other", Name = name, Installed = "2" } });
            Check(label(row) == row.Name, "a renamed or removed package cannot borrow another ID's label: " + name);
        }
    }

    private static void CheckUpdatePolicy()
    {
        var type = typeof(Winget).Assembly.GetType("UpdateHub.UpdatePolicy");
        Check(type != null, "package updates have a bounded, testable recovery policy");
        Func<string, object[], object> call = (name, values) => type.GetMethod(name).Invoke(null, values);
        int uninstall = unchecked((int)0x8A150030);
        Check((bool)call("ShouldElevate", new object[] { uninstall, true, false, false })
            && !(bool)call("ShouldElevate", new object[] { uninstall, false, false, false })
            && !(bool)call("ShouldElevate", new object[] { uninstall, true, false, true })
            && !(bool)call("ShouldElevate", new object[] { uninstall, true, true, false }),
            "only a confirmed admin requirement elevates one manual package, never the app or schedule");
        Check((string)call("SteamAppId", new object[] { "\"D:\\Steam\\steam.exe\" steam://uninstall/1905180" }) == "1905180"
            && call("SteamAppId", new object[] { "steam://uninstall/1905180?override=bad" }) == null
            && call("SteamAppId", new object[] { "https://example.com/1905180" }) == null,
            "Steam management accepts only a validated app ID, not arbitrary URLs");
        var now = DateTime.UtcNow;
        Check((bool)call("IsMsiAdminMessage", new object[] { "MsiInstaller", "Product: Java 8 -- Error 1730", "Java 8", now, now.AddSeconds(-1) })
            && !(bool)call("IsMsiAdminMessage", new object[] { "Other", "Java 8 Error 1730", "Java 8", now, now.AddSeconds(-1) })
            && !(bool)call("IsMsiAdminMessage", new object[] { "MsiInstaller", "Other App Error 1730", "Java 8", now, now.AddSeconds(-1) })
            && !(bool)call("IsMsiAdminMessage", new object[] { "MsiInstaller", "Java 8 Error 1730", "Java 8", now.AddMinutes(-5), now }),
            "MSI elevation evidence is scoped to the current product, source and attempt");
        var run = type.GetMethod("Execute");
        var seen = new System.Collections.Generic.List<string>();
        Func<string, bool, CommandResult> executor = (arguments, elevated) =>
        {
            seen.Add((elevated ? "admin " : "user ") + arguments);
            return seen.Count == 1 ? new CommandResult { Code = uninstall } : new CommandResult { Code = 0 };
        };
        var package = new Package { Id = "Oracle.JavaRuntimeEnvironment", Name = "Java 8", Installed = "1", Available = "2" };
        Func<DateTime, bool> evidence = started => true;
        Action<int> wait = milliseconds => { };
        var result = (CommandResult)run.Invoke(null, new object[] { package, false, false, executor, evidence, wait });
        Check(result.Code == 0 && seen.Count == 2 && seen[0].StartsWith("user upgrade") && seen[1].StartsWith("admin upgrade"),
            "a manual MSI permission failure gets exactly one targeted UAC retry");
        seen.Clear();
        executor = (arguments, elevated) => { seen.Add(arguments); return new CommandResult { Code = unchecked((int)0x800704C7) }; };
        result = (CommandResult)run.Invoke(null, new object[] { package, false, false, executor, evidence, wait });
        Check(seen.Count == 1 && result.Code == unchecked((int)0x800704C7), "cancelled UAC is not retried");
        seen.Clear();
        executor = (arguments, elevated) => { seen.Add(arguments); return new CommandResult { Code = seen.Count == 1 ? 1618 : 0 }; };
        result = (CommandResult)run.Invoke(null, new object[] { package, false, false, executor, evidence, wait });
        Check(result.Code == 0 && seen.Count == 2 && seen[1].StartsWith("install --id") && !seen[1].Contains("--no-upgrade"),
            "a busy MSI retries once with install-or-upgrade to recover a removed previous version");
        seen.Clear();
        int waits = 0;
        executor = (arguments, elevated) => { seen.Add(arguments); return new CommandResult { Code = 1618 }; };
        Action<int> countedWait = milliseconds => { Check(milliseconds == 5000, "installer recovery uses the documented bounded delay"); waits++; };
        result = (CommandResult)run.Invoke(null, new object[] { package, false, false, executor, evidence, countedWait });
        Check(seen.Count == 2 && waits == 1 && result.Code == 1618, "a persistently busy installer never creates an infinite retry loop");
        seen.Clear();
        executor = (arguments, elevated) => { seen.Add((elevated ? "admin " : "user ") + arguments); return new CommandResult { Code = uninstall }; };
        run.Invoke(null, new object[] { package, true, false, executor, evidence, wait });
        Check(seen.Count == 1 && seen[0].StartsWith("user "), "scheduled MSI denial does not trigger an unattended UAC retry");
        package.Installed = "Unknown";
        seen.Clear();
        executor = (arguments, elevated) => { seen.Add(arguments); return new CommandResult { Code = 0 }; };
        run.Invoke(null, new object[] { package, false, false, executor, evidence, wait });
        Check(seen.Single().Contains("--include-unknown"), "manual confirmation permits updating an unknown non-Steam version");
        seen.Clear();
        result = (CommandResult)run.Invoke(null, new object[] { package, true, false, executor, evidence, wait });
        Check(seen.Count == 0 && result.Code != 0, "schedule never silently overrides an unknown version");
        typeof(Package).GetProperty("SteamId").SetValue(package, "1905180", null);
        seen.Clear();
        result = (CommandResult)run.Invoke(null, new object[] { package, false, false, executor, evidence, wait });
        Check(seen.Count == 0 && !package.CanSelect && result.Code != 0, "Steam packages never reach a WinGet installer even when version is unknown");
    }

    private static void CheckSessionDiagnostics()
    {
        var pending = new HistoryEntry { Result = "Ожидает сверки", Before = "1", Requested = "2" };
        Check(pending.CanRecheck && !pending.CanRetry, "awaiting verification is pending, not an installer failure");
        var color = new StatusColor();
        Check(color.Convert(pending.Result, null, null, null).ToString() != color.Convert("Не завершено", null, null, null).ToString(),
            "pending verification does not use the installation-failure color");
        string table = Row("Name", "Id", "Version", "Available") + "\n" + new string('-', 90) + "\n";
        var mapped = Winget.Parse(table + Row("MySQL Installer", "Oracle.MySQL", "1.6.15.0", "") + "\n"
            + Row("MySQL Server 8.0", "Oracle.MySQL", "8.0.43", "") + "\n"
            + Row("MySQL Server 8.4", "Oracle.MySQL", "8.4.9", "")).Single();
        var mysql = new HistoryEntry { Before = "8.0.43", Requested = "8.4.9", Result = "Ожидает сверки" };
        mysql.Verify(mapped, true);
        Check(mysql.Installed == "8.4.9" && mysql.Result == "Установлено" && mysql.Detail.Contains("несколько"),
            "duplicate WinGet IDs confirm the exact target and disclose side-by-side versions");
        mapped = Winget.Parse(table + Row("MySQL Installer", "Oracle.MySQL", "1.6.15.0", "") + "\n"
            + Row("MySQL Server 8.0", "Oracle.MySQL", "8.0.43", "")).Single();
        mysql = new HistoryEntry { Before = "8.0.43", Requested = "8.4.9", Result = "Ожидает сверки" };
        mysql.Verify(mapped, true);
        Check(mysql.Installed == null && mysql.CanRecheck, "a different component with the same ID cannot confirm a missing target");
        var explain = typeof(Winget).GetMethod("UpgradeDetail", new[] { typeof(int), typeof(string) });
        Check(explain != null, "upgrade diagnostics use both the exit code and command output");
        string unknown = (string)explain.Invoke(null, new object[] { unchecked((int)0x8A15002B), "This package's version number cannot be determined. --include-unknown" });
        string generic = (string)explain.Invoke(null, new object[] { unchecked((int)0x8A15002B), "No applicable upgrade found." });
        Check(unknown.Contains("определить установленную версию") && !generic.Contains("определить установленную версию"),
            "unknown installed version is distinguished from no applicable update");
        Check(Winget.UpgradeDetail(unchecked((int)0x801901C3)).Contains("451")
            && Winget.UpgradeDetail(unchecked((int)0x8A150030)).Contains("удалить предыдущую"),
            "HTTP access refusal and previous-version uninstall failure have actionable explanations");
    }

    private static void CheckAutomaticInstallArguments()
    {
        foreach (string methodName in new[] { "UpgradeArguments", "InstallArguments" })
        {
            var builder = typeof(Winget).GetMethod(methodName, BindingFlags.Public | BindingFlags.Static);
            Check(builder != null, methodName + " exposes the actual silent installation policy");
            string arguments = (string)builder.Invoke(null, new object[] { "Notepad++.Notepad++" });
            Check(arguments.Contains(" --silent ") && !arguments.Contains("--interactive")
                && arguments.Contains("--exact --source winget") && arguments.Contains("--disable-interactivity")
                && arguments.Contains("--accept-package-agreements") && arguments.Contains("--accept-source-agreements"),
                methodName + " requests silent exact installation with noninteractive agreements");
            Check(methodName != "InstallArguments" || arguments.Contains("--no-upgrade"), "import never upgrades an existing package");
            bool rejected = false;
            try { builder.Invoke(null, new object[] { "Vendor.App --override bad" }); }
            catch (TargetInvocationException ex) { rejected = ex.InnerException is ArgumentException; }
            Check(rejected, methodName + " rejects command injection in package IDs");
        }
    }

    private static void CheckStartupRollback()
    {
        var monitor = typeof(SelfUpdate).GetMethod("StartAndMonitor", BindingFlags.Public | BindingFlags.Static);
        Check(monitor != null, "self-update observes the new process instead of only creating it");
        var replacement = typeof(SelfUpdate).GetMethod("ReplaceAndRestart", new[] { typeof(string), typeof(string), typeof(string), typeof(Action<string>), typeof(Action<string>) });
        Check(replacement != null, "rollback supports one verified restart of the previous executable");
        Action<System.Diagnostics.ProcessStartInfo, int> observe = (info, milliseconds) =>
        {
            try { monitor.Invoke(null, new object[] { info, milliseconds }); }
            catch (TargetInvocationException ex) { throw ex.InnerException; }
        };
        string directory = Path.Combine(Path.GetTempPath(), "CheckUpdate-startup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string source = Path.Combine(directory, "new.exe"), target = Path.Combine(directory, "app.exe");
        try
        {
            File.Copy(Path.Combine(Environment.SystemDirectory, "cmd.exe"), source);
            Action<string, int> launch = (path, code) => observe(new System.Diagnostics.ProcessStartInfo(path, "/d /c exit " + code)
                { UseShellExecute = false, CreateNoWindow = true }, 5000);
            Action<Action<string>, Action<string>> replace = (start, previous) =>
            {
                try { replacement.Invoke(null, new object[] { source, target, SelfUpdate.Hash(source), start, previous }); }
                catch (TargetInvocationException ex) { throw ex.InnerException; }
            };
            File.WriteAllText(target, "previous version");
            bool restoredStarted = false, writeBlocked = false, failed = false;
            try
            {
                replace(path => launch(path, 23), path =>
                {
                    restoredStarted = File.ReadAllText(path) == "previous version";
                    try { using (File.OpenWrite(path)) { } } catch (IOException) { writeBlocked = true; }
                });
            }
            catch (IOException) { failed = true; }
            Check(failed && restoredStarted && writeBlocked && File.ReadAllText(target) == "previous version",
                "a real process exiting with an error restores and restarts the locked previous version");
            restoredStarted = false;
            replace(path => launch(path, 0), path => restoredStarted = true);
            Check(!restoredStarted && SelfUpdate.Hash(target) == SelfUpdate.Hash(source)
                && File.ReadAllText(target + ".previous") == "previous version", "normal early close does not trigger rollback");
            File.WriteAllText(target, "previous version");
            string detail = null;
            try { replace(path => launch(path, 24), path => { throw new IOException("previous start failed"); }); }
            catch (IOException ex) { detail = ex.Message; }
            Check(File.ReadAllText(target) == "previous version" && detail != null && detail.Contains("восстановлена"),
                "failed recovery launch still leaves the restored executable and reports it accurately");
            restoredStarted = false;
            detail = null;
            try
            {
                replace(path => { File.WriteAllText(path + ".previous", "damaged backup"); throw new IOException("failed start"); },
                    path => restoredStarted = true);
            }
            catch (IOException ex) { detail = ex.Message; }
            Check(!restoredStarted && detail != null && detail.Contains("не прошёл проверку"),
                "a changed backup is never launched or recommended for manual launch");
            File.WriteAllText(target, "previous version");
            FileStream locked = null;
            try
            {
                detail = null;
                try { replace(path => { locked = File.OpenRead(path); throw new IOException("failed start"); }, path => restoredStarted = true); }
                catch (IOException ex) { detail = ex.Message; }
                Check(detail != null && detail.Contains(target + ".previous") && File.ReadAllText(target + ".previous") == "previous version",
                    "failed file restoration preserves the backup and reports its path");
            }
            finally { if (locked != null) locked.Dispose(); }
            string fixture = Assembly.GetExecutingAssembly().Location;
            var running = new System.Diagnostics.ProcessStartInfo(fixture, "--startup-fixture 23 600")
                { UseShellExecute = false, CreateNoWindow = true };
            var clock = System.Diagnostics.Stopwatch.StartNew();
            observe(running, 50);
            Check(clock.ElapsedMilliseconds >= 50 && clock.ElapsedMilliseconds < 2000,
                "startup observation waits for its bounded interval and ignores later exits");
            System.Threading.Thread.Sleep(700);
            bool invalidTimeout = false;
            try { observe(running, -1); } catch (ArgumentOutOfRangeException) { invalidTimeout = true; }
            Check(invalidTimeout, "invalid observation interval is rejected before creating a process");
        }
        finally { Directory.Delete(directory, true); }
    }

    private static void CheckConfirmations(MainWindow owner)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var queue = Enumerable.Range(1, 28).Select(i => new Package
        {
            Name = i == 2 ? "Microsoft Visual C++ 2015–2022 Redistributable (x64) — компонент с длинным названием" : "Программа " + i,
            Installed = "1.2." + i,
            Available = "1.3." + i
        }).ToList();
        queue[0].Name = "Пример обновления программы";
        var programs = (Window)typeof(MainWindow).GetMethod("BuildProgramConfirmation", flags).Invoke(owner, new object[] { queue });
        Check(!ExerciseConfirmation(programs, false, (body, actions) =>
        {
            var card = (System.Windows.Controls.Border)body.Children[2];
            var list = (System.Windows.Controls.DataGrid)card.Child;
            Check(list.Items.Count == queue.Count && list.Columns.Count == 3
                && ((System.Windows.Controls.TextBlock)body.Children[1]).Text.Contains(queue.Count.ToString()),
                "program confirmation displays the complete queue and version columns");
            Check(((System.Windows.Controls.Button)actions.Children[1]).Content.Equals("Обновить")
                && actions.IsVisible && actions.TranslatePoint(new Point(0, actions.ActualHeight), body).Y <= body.ActualHeight,
                "program confirmation actions fit beneath the scrollable list");
            Check(card.Clip is RectangleGeometry && !card.Clip.FillContains(new Point(1, 1)) &&
                card.Clip.FillContains(new Point(card.ActualWidth / 2, 1)),
                "table content is clipped to the rounded frame");
            var viewer = (System.Windows.Controls.ScrollViewer)list.Template.FindName("DG_ScrollViewer", list);
            var bar = (System.Windows.Controls.Primitives.ScrollBar)viewer.Template.FindName("PART_VerticalScrollBar", viewer);
            var headers = (FrameworkElement)viewer.Template.FindName("PART_ColumnHeadersPresenter", viewer);
            Check(bar.IsVisible && bar.TranslatePoint(new Point(), viewer).Y < headers.ActualHeight / 2 &&
                bar.ActualHeight > viewer.ActualHeight - 10,
                "the table scroll track spans the header and row viewport");
            Capture(programs, "preview-confirm-programs.png");
            list.ScrollIntoView(queue.Last());
            programs.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
            Check(list.ItemContainerGenerator.ContainerFromItem(queue.Last()) is System.Windows.Controls.DataGridRow
                && actions.IsVisible, "long program queue scrolls to the last entry with actions still visible");
        }), "program confirmation cancels without accepting the queue");

        queue[0].Installed = "Unknown";
        var unknown = (Window)typeof(MainWindow).GetMethod("BuildProgramConfirmation", flags).Invoke(owner, new object[] { queue });
        Check(!ExerciseConfirmation(unknown, false, (body, actions) =>
        {
            Check(body.Children.OfType<TextBlock>().Any(text => text.Text.Contains("неизвестной установленной версией"))
                && actions.TranslatePoint(new Point(0, actions.ActualHeight), body).Y <= body.ActualHeight,
                "unknown-version consent is explicit and its confirmation actions remain visible");
            Capture(unknown, "preview-confirm-unknown.png");
        }), "unknown-version installation still requires an explicit confirmation");

        var help = (Window)typeof(MainWindow).GetMethod("BuildButtonHelp", flags).Invoke(owner, null);
        Check(!ExerciseConfirmation(help, false, (body, actions) =>
        {
            var scroll = (System.Windows.Controls.ScrollViewer)body.Children[2];
            var entries = (System.Windows.Controls.StackPanel)scroll.Content;
            Check(scroll.ScrollableHeight > 0 && actions.Children.Count == 1 && actions.IsVisible
                && entries.Children.OfType<System.Windows.Controls.TextBlock>().Any(entry => entry.Text == "Перенести программы"),
                "button reference covers transfer and scrolls with a visible close action");
            Capture(help, "preview-button-help.png");
        }), "button reference closes without confirming any action");
        CheckUpdateGuideRoute(owner);

        var restart = (Window)typeof(MainWindow).GetMethod("BuildRestartConfirmation", flags).Invoke(owner, new object[] { new Version(0, 10, 2, 0) });
        Check(ExerciseConfirmation(restart, true, (body, actions) =>
        {
            var versions = (System.Windows.Controls.Grid)((System.Windows.Controls.Border)body.Children[2]).Child;
            var current = (System.Windows.Controls.TextBlock)((System.Windows.Controls.StackPanel)versions.Children[0]).Children[1];
            var next = (System.Windows.Controls.TextBlock)((System.Windows.Controls.StackPanel)versions.Children[1]).Children[1];
            Check(current.Text == SelfUpdate.CurrentVersion.ToString(3) && next.Text == "0.10.2", "restart confirmation compares installed and downloaded versions");
            Capture(restart, "preview-confirm-restart.png");
        }), "restart confirmation accepts an explicit button click");
    }

    private static void CheckUpdateGuideRoute(MainWindow owner)
    {
        var shortcut = owner.InputBindings.OfType<KeyBinding>().Single(binding => binding.Key == Key.F1 && binding.Modifiers == ModifierKeys.None);
        Exception failure = null;
        bool opened = false;
        owner.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            var help = owner.OwnedWindows.Cast<Window>().FirstOrDefault(window => window.IsVisible && window.Title == "Справка");
            try
            {
                Check(help != null, "F1 opens the button reference");
                var helpBody = (StackPanel)((Border)help.Content).Child;
                var entries = (StackPanel)((ScrollViewer)helpBody.Children[2]).Content;
                var openGuide = entries.Children.OfType<Button>().Single(button => Equals(button.Content, "Как работают обновления"));
                Check(openGuide.IsVisible && openGuide.IsEnabled, "button reference shows an enabled update guide link");
                help.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                {
                    var guide = help.OwnedWindows.Cast<Window>().FirstOrDefault(window => window.IsVisible);
                    try
                    {
                        Check(guide != null && guide.Title == "Как работают обновления", "the update guide opens inside the help window");
                        var body = (StackPanel)((Border)guide.Content).Child;
                        var panel = (StackPanel)((ScrollViewer)body.Children[2]).Content;
                        var scenarios = panel.Children.OfType<WrapPanel>().Single(group => group.Name == "GuideScenarios");
                        var stages = panel.Children.OfType<WrapPanel>().Single(group => group.Name == "GuideSteps");
                        var illustration = panel.Children.OfType<Grid>().Single();
                        var diagram = ((StackPanel)((Border)illustration.Children[0]).Child).Children.OfType<Image>().Single();
                        var heading = ((StackPanel)((Border)illustration.Children[1]).Child).Children.OfType<TextBlock>().Single(block => block.Name == "GuideStageTitle");
                        Check(scenarios.Children.Count == 4 && heading.Text == "WinGet собирает список" &&
                            ((DrawingImage)diagram.Source).Drawing.Bounds.Width >= 650, "guide loads four scenarios and the embedded vector diagram");
                        var drawing = (DrawingGroup)((DrawingImage)diagram.Source).Drawing;
                        var cartridge = (DrawingGroup)drawing.Children[drawing.Children.Count - 1];
                        var offset = (TranslateTransform)cartridge.Transform;
                        var initialStation = (double)offset.GetAnimationBaseValue(TranslateTransform.XProperty);
                        ((Button)scenarios.Children[2]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        ((Button)stages.Children[stages.Children.Count - 1]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        Check(stages.Children.Count == 6 && heading.Text == "Возвращается предыдущая версия",
                            "clicking the rollback step updates the guide text");
                        var frame = new DispatcherFrame();
                        var settle = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(850) };
                        settle.Tick += (s, e) => { settle.Stop(); frame.Continue = false; };
                        settle.Start();
                        Dispatcher.PushFrame(frame);
                        Check(offset.X > initialStation + 100 &&
                            Math.Abs(offset.X - (double)offset.GetAnimationBaseValue(TranslateTransform.XProperty)) < 0.1,
                            "the illustrated cartridge reaches the rollback station");
                        Capture(guide, "preview-update-guide.png");
                        opened = true;
                    }
                    catch (Exception ex) { failure = ex; }
                    finally
                    {
                        if (guide != null) guide.Close();
                    }
                }));
                openGuide.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            catch (Exception ex) { failure = ex; }
            finally
            {
                if (help != null) help.Close();
            }
        }));
        ((RoutedCommand)shortcut.Command).Execute(null, owner);
        if (failure != null) throw new InvalidOperationException("Update guide check failed.", failure);
        Check(opened, "the F1 update guide opens and closes without accepting an update");
    }

    private static bool ExerciseConfirmation(Window dialog, bool confirm, Action<System.Windows.Controls.StackPanel, System.Windows.Controls.StackPanel> inspect)
    {
        Exception failure = null;
        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
        dialog.Left = -10000;
        dialog.Top = -10000;
        dialog.ShowActivated = false;
        dialog.Loaded += (sender, args) => dialog.Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
        {
            try
            {
                var body = (System.Windows.Controls.StackPanel)((System.Windows.Controls.Border)dialog.Content).Child;
                var actions = (System.Windows.Controls.StackPanel)body.Children[body.Children.Count - 1];
                inspect(body, actions);
                var button = (System.Windows.Controls.Button)actions.Children[confirm ? 1 : 0];
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }
            catch (Exception ex)
            {
                failure = ex;
                dialog.DialogResult = false;
            }
        }));
        bool result = dialog.ShowDialog() == true;
        if (failure != null) throw new InvalidOperationException("Confirmation window check failed.", failure);
        return result;
    }

    private static void CheckMaintenanceCard(MainWindow window, Package target)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(MainWindow);
        var action = (System.Windows.Controls.Button)type.GetField("maintenanceAction", flags).GetValue(window);
        var headline = (System.Windows.Controls.TextBlock)type.GetField("maintenanceTitle", flags).GetValue(window);
        var summary = (System.Windows.Controls.TextBlock)type.GetField("maintenanceSummary", flags).GetValue(window);
        var system = (System.Windows.Controls.TextBlock)type.GetField("maintenanceSystem", flags).GetValue(window);
        var attempts = (System.Collections.Generic.List<HistoryEntry>)type.GetField("maintenanceAttempts", flags).GetValue(window);
        var refresh = type.GetMethod("RefreshMaintenance", flags);
        var table = (System.Windows.Controls.DataGrid)type.GetField("table", flags).GetValue(window);
        table.SelectedItem = null;
        var status = (System.Windows.Controls.TextBlock)type.GetField("status", flags).GetValue(window);
        status.Text = "Проверка завершена.";
        var windows = new SystemUpdateReport { RestartRequired = true };
        windows.Windows.Add("Обновление Windows");
        type.GetField("windowsReport", flags).SetValue(window, windows);
        type.GetField("windowsChecked", flags).SetValue(window, true);
        type.GetField("nvidiaReport", flags).SetValue(window, new NvidiaUpdateReport { HasAdapter = true, HasUpdate = true });
        type.GetField("nvidiaChecked", flags).SetValue(window, true);
        refresh.Invoke(window, null);
        Check(summary.Text.Contains("Программ к обновлению") && (string)action.Content == "Обновить все программы"
            && system.Text.Contains("нужна перезагрузка") && system.Text.Contains("NVIDIA: доступен драйвер"),
            "maintenance card summarizes available programs, restart and NVIDIA driver");
        Capture(window, "preview-maintenance.png");

        type.GetField("windowsReport", flags).SetValue(window, null);
        type.GetField("nvidiaReport", flags).SetValue(window, new NvidiaUpdateReport { HasAdapter = true, Complete = false });
        refresh.Invoke(window, null);
        Check(system.Text.Contains("Windows: проверка не удалась") && system.Text.Contains("NVIDIA: проверка неполная"),
            "maintenance card distinguishes failed and partial checks from up-to-date results");

        var failed = new HistoryEntry { PackageId = target.Id, Name = target.Name, Result = "Не завершено", Detail = "Закройте программу и повторите обновление." };
        var pending = new HistoryEntry { Name = "Вторая программа", Result = "Версия не подтверждена" };
        attempts.Add(failed);
        attempts.Add(pending);
        attempts.Add(new HistoryEntry { Name = "Третья программа", Result = "Установлено" });
        refresh.Invoke(window, null);
        Check(headline.Text == "Итог сеанса" && summary.Text == "Обновлено: 1 · Не удалось: 1 · Не подтверждено: 1"
            && (string)action.Content == "Повторить обновление" && system.Text.Contains(failed.Detail),
            "maintenance result shows the three outcomes and the next retry");
        status.Text = "Список обновлён автоматически.";
        Capture(window, "preview-maintenance-result.png");
        target.Skipped = true;
        refresh.Invoke(window, null);
        Check((string)action.Content == "Сверить версию", "maintenance card skips ignored versions when offering recovery");
        attempts.Remove(pending);
        refresh.Invoke(window, null);
        Check(action.Visibility == Visibility.Collapsed, "maintenance card does not offer recovery for an ignored update");
        target.Skipped = false;
    }

    private static void CheckUpdateControls(MainWindow window, System.Windows.Controls.CheckBox select)
    {
        window.UpdateLayout();
        var box = (System.Windows.Controls.Border)select.Template.FindName("Box", select);
        var mark = (System.Windows.Shapes.Path)select.Template.FindName("Mark", select);
        var pen = new Pen(mark.Stroke, mark.StrokeThickness)
        {
            StartLineCap = mark.StrokeStartLineCap, EndLineCap = mark.StrokeEndLineCap, LineJoin = mark.StrokeLineJoin
        };
        foreach (int thickness in new[] { 1, 2 })
        {
            box.BorderThickness = new Thickness(thickness);
            window.UpdateLayout();
            var ink = mark.RenderedGeometry.GetRenderBounds(pen);
            var center = mark.TranslatePoint(new Point(ink.Left + ink.Width / 2, ink.Top + ink.Height / 2), box);
            Check(mark.IsVisible && Math.Abs(center.X - box.ActualWidth / 2) < 0.1 && Math.Abs(center.Y - box.ActualHeight / 2) < 0.1,
                "select shown checkmark is centered with border " + thickness);
        }
        box.ClearValue(System.Windows.Controls.Border.BorderThicknessProperty);

        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var scan = (System.Windows.Controls.Button)typeof(MainWindow).GetField("scan", flags).GetValue(window);
        var download = (System.Windows.Controls.Button)typeof(MainWindow).GetField("appUpdate", flags).GetValue(window);
        var showRelease = typeof(MainWindow).GetMethod("ShowAppRelease", flags);
        showRelease.Invoke(window, new object[] { new AppRelease { Tag = "v0.10.1" } });
        Check(UpdateIcon(scan) != UpdateIcon(download)
            && System.Windows.Automation.AutomationProperties.GetName(download) == "Скачать обновление",
            "scan and download have distinct vector icons and an accessible download name");
        Check(System.Windows.Automation.AutomationProperties.GetHelpText(download).Contains("Скачивает")
            && System.Windows.Controls.ToolTipService.GetShowOnDisabled(download), "download tooltip explains the action even when disabled");
        Capture(window, "preview-update-controls.png");
        var buttonContent = (System.Windows.Controls.StackPanel)download.Content;
        var label = (System.Windows.Controls.TextBlock)buttonContent.Children[1];
        label.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
        Check(label.DesiredSize.Width + buttonContent.Children[0].DesiredSize.Width + download.Padding.Left + download.Padding.Right
            <= download.ActualWidth - download.BorderThickness.Left - download.BorderThickness.Right, "download label fits inside its button");
        showRelease.Invoke(window, new[] { typeof(MainWindow).GetField("availableRelease", flags).GetValue(window) });
        select.IsChecked = false;
        Check(mark.Visibility == Visibility.Collapsed, "unchecked box hides the checkmark");
    }

    private static string UpdateIcon(System.Windows.Controls.Button button)
    {
        var row = (System.Windows.Controls.StackPanel)button.Content;
        var viewbox = (System.Windows.Controls.Viewbox)row.Children[0];
        var canvas = (System.Windows.Controls.Canvas)viewbox.Child;
        return ((System.Windows.Shapes.Path)canvas.Children[0]).Data.ToString();
    }

    private static void CheckSidebarNavigation(MainWindow window)
    {
        var shell = (System.Windows.Controls.Grid)window.Content;
        var sidebar = (System.Windows.Controls.DockPanel)((System.Windows.Controls.Border)shell.Children[0]).Child;
        var list = (System.Windows.Controls.StackPanel)sidebar.Children[2];
        var links = list.Children.OfType<System.Windows.Controls.Button>().ToArray();
        var pages = new[] { shell.Children[1], shell.Children[1], shell.Children[2], shell.Children[3] };
        string[] names = { "Обновления", "Все программы", "История", "Windows и NVIDIA", "Журнал" };
        Check(links.Select(System.Windows.Automation.AutomationProperties.GetName).SequenceEqual(names),
            "sidebar buttons expose their labels to accessibility tools");
        for (int i = 0; i < pages.Length; i++)
        {
            links[i].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Check(pages[i].IsVisible &&
                links.Where(link => System.Windows.Automation.AutomationProperties.GetItemStatus(link) == "Выбран раздел").SequenceEqual(new[] { links[i] }),
                "sidebar opens and highlights " + names[i]);
            if (i < 2)
            {
                window.UpdateLayout();
                var update = (System.Windows.Controls.Button)typeof(MainWindow).GetField("update", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window);
                var origin = update.TranslatePoint(new Point(), window);
                Check(update.IsVisible && origin.X >= 0 && origin.Y >= 0
                    && origin.X + update.ActualWidth <= window.ActualWidth
                    && origin.Y + update.ActualHeight <= window.ActualHeight,
                    "primary install action remains visible in " + names[i]);
            }
            if (names[i] == "Windows и NVIDIA") Capture(window, "preview-system.png");
        }
    }

    private static void CheckRateLimitResponse()
    {
        var calculate = typeof(SelfUpdate).GetMethod("RateLimitRetryTime", BindingFlags.Static | BindingFlags.NonPublic);
        var epoch = new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var now = epoch.AddSeconds(1000);
        using (var response = new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Forbidden))
        {
            Check(calculate.Invoke(null, new object[] { response, now }) == null, "ordinary forbidden response is not reported as a request limit");
            response.Headers.Add("X-RateLimit-Remaining", "0");
            response.Headers.Add("X-RateLimit-Reset", "1120");
            Check((DateTimeOffset)calculate.Invoke(null, new object[] { response, now }) == now.AddMinutes(2),
                "GitHub rate limit honors the reset time");
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(45));
            Check((DateTimeOffset)calculate.Invoke(null, new object[] { response, now }) == now.AddSeconds(45),
                "explicit GitHub retry delay takes priority");
        }
    }

    private sealed class EffectButton : System.Windows.Controls.Button
    {
        public void SetPressed(bool pressed) { IsPressed = pressed; }
    }

    private static void WaitForAnimation(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (sender, e) => frame.Continue = false;
        timer.Start();
        Dispatcher.PushFrame(frame);
        timer.Stop();
    }

    private static void CheckCardLighting(MainWindow owner)
    {
        var content = new System.Windows.Controls.Button { Content = "Проверить версию" };
        var originalPadding = new Thickness(13);
        var card = new System.Windows.Controls.Border { Width = 320, Height = 160, Padding = originalPadding,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(12), Child = content };
        typeof(MainWindow).GetMethod("IlluminateCard", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(owner, new object[] { card });
        var layers = (System.Windows.Controls.Grid)card.Child;
        var light = (System.Windows.Controls.Border)layers.Children[0];
        light.Tag = true;
        var preview = new Window { Content = card, SizeToContent = SizeToContent.WidthAndHeight, ShowActivated = false, Left = -10000, Top = -10000 };
        preview.Show(); preview.UpdateLayout();
        try
        {
            var padding = (System.Windows.Controls.Border)layers.Children[1];
            Check(card.Padding == new Thickness(0) && padding.Padding == originalPadding && padding.Child == content
                && Math.Abs(light.ActualWidth - (card.ActualWidth - 2)) < 0.1
                && Math.Abs(light.ActualHeight - (card.ActualHeight - 2)) < 0.1,
                "card shimmer covers the full surface while retaining content padding");
            Check(!light.IsHitTestVisible && light.CornerRadius == card.CornerRadius && card.Clip != null,
                "card shimmer respects rounded corners and does not block actions");
            WaitForAnimation(100);
            var transform = (TranslateTransform)((LinearGradientBrush)light.Background).RelativeTransform;
            double first = transform.X;
            WaitForAnimation(180);
            Check(transform.HasAnimatedProperties && transform.X > first, "card shimmer moves continuously");
            light.Tag = false;
            WaitForAnimation(80);
            Check(light.Opacity == 0 && !((LinearGradientBrush)light.Background).RelativeTransform.HasAnimatedProperties,
                "card shimmer stops when animations are disabled");
        }
        finally { preview.Close(); }
    }

    private static void CheckProgramTransferAndSchedule()
    {
        using (var file = new MemoryStream())
        {
            ProgramList.Write(file, new[] { new Package { Id = "Vendor.First" }, new Package { Id = "vendor.first" }, new Package { Id = "Vendor.Second" } });
            file.Position = 0;
            var missing = ProgramList.Missing(ProgramList.Read(file), new[] { new Package { Id = "VENDOR.FIRST" } });
            Check(missing.SequenceEqual(new[] { "Vendor.Second" }), "program list survives export and excludes already installed IDs on import");
        }
        bool rejected = false;
        using (var file = new MemoryStream(System.Text.Encoding.UTF8.GetBytes("{\"Format\":1,\"Programs\":[\"Vendor.App --all\"]}")))
        {
            try { ProgramList.Read(file); }
            catch (ArgumentException) { rejected = true; }
        }
        Check(rejected, "program list rejects identifiers containing command arguments");
        var due = typeof(MainWindow).GetMethod("IsScheduleDue", BindingFlags.Static | BindingFlags.NonPublic);
        var now = new DateTime(2026, 11, 26, 19, 5, 0);
        Func<string, string, bool> shouldRun = (time, day) => (bool)due.Invoke(null, new object[] { now, time, day });
        Check(shouldRun("19:00", "2026-11-25") && !shouldRun("19:00", "2026-11-26")
            && !shouldRun("19:06", null) && !shouldRun(null, null),
            "daily schedule catches up after the selected time and runs at most once that day");
        var validate = typeof(MainWindow).GetMethod("ValidateSchedulePolicy", BindingFlags.Static | BindingFlags.NonPublic);
        Func<string[], string[]> policy = value => (string[])validate.Invoke(null, new object[] { value });
        Check(policy(null).Length == 0 && policy(new[] { "19:00" }).Length == 0
            && policy(new[] { "19:00", "Vendor.App --all" }).Length == 0
            && policy(new[] { "19:00", "Vendor.App" }).Length == 2,
            "schedule fails closed without an explicit valid allowlist");
        var queue = typeof(MainWindow).GetMethod("ScheduledQueue", BindingFlags.Static | BindingFlags.NonPublic);
        var packages = new[]
        {
            new Package { Id = "Vendor.App", Available = "2" },
            new Package { Id = "Vendor.Other", Available = "2" },
            new Package { Id = "Vendor.Skipped", Available = "2", Skipped = true },
            new Package { Id = "Vendor.UpToDate" }
        };
        var allowed = new System.Collections.Generic.HashSet<string>(new[] { "vendor.app", "Vendor.Skipped", "Vendor.UpToDate" },
            StringComparer.OrdinalIgnoreCase);
        var scheduled = (System.Collections.Generic.List<Package>)queue.Invoke(null, new object[] { packages, allowed });
        Check(scheduled.SequenceEqual(new[] { packages[0] }), "schedule includes only allowed, available, non-skipped updates");
    }

    private static void CheckVisualEffects(MainWindow window)
    {
        var panel = new System.Windows.Controls.StackPanel();
        var style = (Style)window.FindResource("StatusBadge");
        var available = new System.Windows.Controls.ContentControl { Content = "Есть обновление", Tag = true, Style = style };
        var installed = new System.Windows.Controls.ContentControl { Content = "Установлено", Tag = true, Style = style };
        var current = new System.Windows.Controls.ContentControl { Content = "Без обновлений", Tag = true, Style = style };
        var metric = (System.Windows.Controls.Border)typeof(MainWindow).GetMethod("Metric", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(window, new object[] { new System.Windows.Controls.TextBlock(), "Программ найдено", "#EDF4FC" });
        var metricSheen = (System.Windows.Controls.Border)((System.Windows.Controls.Grid)metric.Child).Children[0];
        metricSheen.Tag = true;
        var button = new EffectButton { Content = "Проверить обновления", Tag = true, Style = (Style)window.FindResource("AnimatedButton") };
        panel.Children.Add(available);
        panel.Children.Add(installed);
        panel.Children.Add(current);
        panel.Children.Add(metric);
        panel.Children.Add(button);
        var preview = new Window { Content = panel, Width = 300, Height = 280, ShowActivated = false, Left = -10000, Top = -10000 };
        preview.Show();
        preview.UpdateLayout();
        WaitForAnimation(100);
        try
        {
            var blue = (System.Windows.Controls.Border)available.Template.FindName("BadgeShimmer", available);
            var green = (System.Windows.Controls.Border)installed.Template.FindName("BadgeShimmer", installed);
            var silver = (System.Windows.Controls.Border)current.Template.FindName("BadgeShimmer", current);
            var blueBrush = (LinearGradientBrush)blue.Background;
            var greenBrush = (LinearGradientBrush)green.Background;
            Check(blue.IsVisible && green.IsVisible && blueBrush.GradientStops[1].Color != greenBrush.GradientStops[1].Color,
                "available and installed badges display distinct highlights");
            Check(blueBrush.RelativeTransform.HasAnimatedProperties && greenBrush.RelativeTransform.HasAnimatedProperties,
                "both status highlights animate");
            Check(silver.IsVisible && ((LinearGradientBrush)silver.Background).RelativeTransform.HasAnimatedProperties, "current version badge has its own shimmer");
            Check(metricSheen.Opacity > 0 && ((LinearGradientBrush)metricSheen.Background).RelativeTransform.HasAnimatedProperties, "summary card shimmer runs");
            available.Content = "Не завершено";
            installed.Tag = false;
            metricSheen.Tag = false;
            Check(blue.Visibility == Visibility.Collapsed && green.Visibility == Visibility.Collapsed && metricSheen.Opacity == 0,
                "inactive statuses and disabled motion suppress shimmer");
            button.SetPressed(true);
            WaitForAnimation(140);
            var shell = (System.Windows.Controls.Border)button.Template.FindName("Shell", button);
            var pulse = (System.Windows.Controls.Border)button.Template.FindName("PressLight", button);
            Check(((ScaleTransform)shell.RenderTransform).ScaleX < 1 && pulse.Opacity > 0,
                "primary button scales and lights on press");
            button.SetPressed(false);
            WaitForAnimation(240);
            Check(((ScaleTransform)shell.RenderTransform).ScaleX > 0.99 && pulse.Opacity < 0.01,
                "primary button returns to rest on release");
        }
        finally { preview.Close(); }
    }

    static void CheckShortcutIcon()
    {
        string folder = Path.Combine(Path.GetTempPath(), "CheckUpdate-shortcut-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string shortcut = Path.Combine(folder, "Icon test.lnk");
        object shell = null;
        object link = null;
        try
        {
            var type = Type.GetTypeFromProgID("WScript.Shell");
            shell = Activator.CreateInstance(type);
            link = type.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcut });
            link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { typeof(MainWindow).Assembly.Location });
            link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            var rows = new System.Collections.Generic.List<Package>
            {
                new Package { Name = "Icon test 1.0", Id = "Fixture.Icon" },
                new Package { Name = "Differently named program", Id = "Fixture.Directory" },
                new Package { Name = "Sibling program", Id = "Fixture.Sibling" }
            };
            string targetDirectory = Path.GetDirectoryName(typeof(MainWindow).Assembly.Location);
            var locations = new System.Collections.Generic.Dictionary<string, string>
            {
                { rows[1].Name, targetDirectory },
                { rows[2].Name, targetDirectory.Substring(0, targetDirectory.Length - 1) }
            };
            typeof(PackageIcons).GetMethod("LoadShortcutIcons", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { rows, new[] { folder }, locations });
            Check(rows[0].Icon != null && rows[0].Icon.IsFrozen, "missing icon is recovered from a matching Start menu shortcut target");
            Check(rows[1].Icon != null && rows[2].Icon == null, "differently named shortcut matches the install directory without matching a partial path");
        }
        finally
        {
            if (link != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(link);
            if (shell != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            File.Delete(shortcut);
            Directory.Delete(folder);
        }
    }
}
