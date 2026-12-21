using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;

namespace UpdateHub
{
    [DataContract]
    public sealed class ProgramList
    {
        [DataMember(IsRequired = true)] public int Format { get; set; }
        [DataMember(IsRequired = true)] public string[] Programs { get; set; }

        public static string[] Read(Stream file)
        {
            if (file.Length > 1024 * 1024)
                throw new InvalidDataException("Файл списка слишком большой.");
            var list = (ProgramList)new DataContractJsonSerializer(typeof(ProgramList)).ReadObject(file);
            if (list == null || list.Format != 1 || list.Programs == null || list.Programs.Length > 2000)
                throw new InvalidDataException("Выберите файл списка, созданный в Check Update.");
            foreach (string id in list.Programs) Winget.Quote(id);
            return list.Programs.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        }

        public static void Write(Stream file, IEnumerable<Package> packages)
        {
            var ids = packages.Select(p => p.Id).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
            if (ids.Length > 2000) throw new InvalidDataException("В списке больше 2000 программ.");
            foreach (string id in ids) Winget.Quote(id);
            new DataContractJsonSerializer(typeof(ProgramList)).WriteObject(file,
                new ProgramList { Format = 1, Programs = ids });
        }

        public static string[] Missing(IEnumerable<string> imported, IEnumerable<Package> installed)
        {
            var existing = new HashSet<string>(installed.Select(p => p.Id), StringComparer.OrdinalIgnoreCase);
            return imported.Where(id => !existing.Contains(id)).ToArray();
        }
    }

    public partial class MainWindow
    {
        private const string ScheduleTimeKey = "DailyUpdateTime";
        private const string SchedulePolicyKey = "DailyUpdatePolicy";
        private const string LastScheduledDayKey = "LastDailyUpdateDay";
        private readonly DispatcherTimer scheduleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        private Button scheduleButton;
        private bool workflowDialogOpen;

        private StackPanel BuildWorkflowControls(Action showUpdates)
        {
            var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            var export = WorkflowButton("Сохранить список", async () => { showUpdates(); await TransferProgramsAsync(false); });
            var import = WorkflowButton("Перенести программы", async () => { showUpdates(); await TransferProgramsAsync(true); });
            scheduleButton = WorkflowButton("Расписание обновлений", ConfigureScheduleAsync);
            panel.Children.Add(export);
            panel.Children.Add(import);
            panel.Children.Add(scheduleButton);
            return panel;
        }

        private Button WorkflowButton(string name, Func<Task> action)
        {
            var button = new Button { Content = name, FontSize = 11, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 5) };
            ApplyButtonHelp(button, name);
            button.Click += async (s, e) =>
            {
                if (!busy && !downloadingApp && !workflowDialogOpen) await action();
            };
            return button;
        }

        private bool ShowWorkflowConfirmation(Window dialog)
        {
            workflowDialogOpen = true;
            try { return dialog.ShowDialog() == true; }
            finally { workflowDialogOpen = false; }
        }

        private async Task TransferProgramsAsync(bool importing)
        {
            FileDialog picker = importing ? (FileDialog)new OpenFileDialog() : new SaveFileDialog { FileName = "Check Update – список программ.json" };
            picker.Filter = "Список программ (*.json)|*.json";
            picker.DefaultExt = ".json";
            workflowDialogOpen = true;
            try
            {
                if (picker.ShowDialog(this) != true) return;
            }
            finally { workflowDialogOpen = false; }

            SetBusy(true);
            try
            {
                string[] requested = null;
                if (importing)
                    using (var file = File.OpenRead(picker.FileName)) requested = ProgramList.Read(file);
                status.Text = "Проверяем установленные программы…";
                var installed = await LoadPackagesAsync();
                if (!importing)
                {
                    if (installed.Count == 0) { status.Text = "WinGet не нашёл программ для переноса."; return; }
                    using (var file = new MemoryStream())
                    {
                        ProgramList.Write(file, installed);
                        File.WriteAllBytes(picker.FileName, file.ToArray());
                    }
                    status.Text = "Список сохранён. Откройте этот файл через «Перенести программы» на другом ПК.";
                    return;
                }

                var missing = ProgramList.Missing(requested, installed);
                if (missing.Length == 0) { status.Text = "В списке нет программ, которые нужно установить."; return; }
                var preview = new ScrollViewer { MaxHeight = 255, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                    Content = Label(String.Join(Environment.NewLine, missing), 13, "#EDF4FC") };
                var dialog = BuildConfirmation("Перенос программ", "Установить недостающие программы?",
                    "Найдено в списке для установки: " + missing.Length, preview,
                    "WinGet запросит тихую установку доступных программ. Windows может запросить права администратора. Данные и настройки программ в список не входят. Продолжая, вы принимаете условия установщиков и источника WinGet.",
                    "Установить", "Отмена", 650);
                if (!ShowWorkflowConfirmation(dialog)) { status.Text = "Перенос отменён."; return; }

                int completed = 0;
                int failures = 0;
                installing = true;
                foreach (string id in missing)
                {
                    ShowProgress("Устанавливаем " + id, completed, missing.Length, false);
                    var result = await Task.Run(() => Winget.Run(Winget.InstallArguments(id), -1));
                    Log("Перенос " + id + ": " + result.Code + "\n" + result.Output + "\n" + result.Error, result.Code != 0);
                    if (result.Code != 0) failures++;
                    completed++;
                }
                status.Text = String.Format("Перенос завершён. Успешных команд: {0}. Ошибок: {1}. Подробности в журнале.",
                    completed - failures, failures);
                ShowProgress("Перенос завершён", completed, missing.Length, false);
                try { ReplacePackages(await LoadPackagesAsync()); }
                catch (Exception ex) { Log("Проверка после переноса: " + ex, true); }
            }
            catch (Exception ex)
            {
                Log("Перенос списка программ: " + ex, true);
                status.Text = "Не удалось обработать список программ. Подробности в журнале.";
                ShowError(status.Text);
            }
            finally { installing = false; SetBusy(false); }
        }

        private async Task ConfigureScheduleAsync()
        {
            SetBusy(true);
            try
            {
                string[] policy;
                string legacyTime;
                using (var settings = Registry.CurrentUser.OpenSubKey(SettingsKey))
                {
                    policy = ReadSchedulePolicy(settings);
                    legacyTime = settings == null ? null : settings.GetValue(ScheduleTimeKey) as string;
                }
                var allowed = new HashSet<string>(policy.Skip(1), StringComparer.OrdinalIgnoreCase);
                List<Package> scanned = null;
                status.Text = "Проверяем программы для расписания…";
                try
                {
                    scanned = await LoadPackagesAsync();
                    LoadSkippedVersions(scanned, required: true);
                }
                catch (Exception ex) { scanned = null; Log("Предпросмотр расписания: " + ex, true); }
                status.Text = scanned == null ? "Не удалось проверить программы для расписания." : "Список программ для расписания получен.";

                var enabled = new CheckBox { Content = "Устанавливать обновления ежедневно", IsChecked = policy.Length > 0 };
                var time = new TextBox { Text = policy.FirstOrDefault() ?? legacyTime ?? "19:00", Width = 90,
                    HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 4, 0, 8) };
                System.Windows.Automation.AutomationProperties.SetName(time, "Местное время установки");
                var fields = new StackPanel();
                fields.Children.Add(enabled);
                fields.Children.Add(Label("Местное время (ЧЧ:ММ)", 12, "#9CAABB"));
                fields.Children.Add(time);
                fields.Children.Add(Label("Разрешённые программы", 13, "#EDF4FC"));
                var choices = new StackPanel();
                fields.Children.Add(new ScrollViewer { MaxHeight = 132, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = choices });
                var heading = Label("Что будет установлено по текущей проверке", 13, "#EDF4FC");
                heading.Margin = new Thickness(0, 8, 0, 4);
                fields.Children.Add(heading);
                var preview = Label("", 12, "#B1C0D4");
                fields.Children.Add(new ScrollViewer { MaxHeight = 90, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = preview });
                Action refreshPreview = () =>
                {
                    if (enabled.IsChecked != true) { preview.Text = "Расписание выключено."; return; }
                    if (scanned == null) { preview.Text = "Не удалось получить список обновлений. Откройте расписание ещё раз для проверки."; return; }
                    var queue = ScheduledQueue(scanned, allowed);
                    preview.Text = queue.Count == 0 ? "Для разрешённых программ сейчас нет обновлений."
                        : String.Join(Environment.NewLine, queue.Select(p => p.Name + " · " + p.Installed + " → " + p.Available));
                };
                var installed = (scanned ?? new List<Package>()).ToDictionary(p => p.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var id in installed.Keys.Union(allowed, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(id => installed.ContainsKey(id) ? installed[id].Name : id, StringComparer.CurrentCultureIgnoreCase))
                {
                    Package package;
                    var item = new CheckBox { Content = installed.TryGetValue(id, out package) ? package.Name : id,
                        IsChecked = allowed.Contains(id), ToolTip = id, Margin = new Thickness(0, 2, 0, 2) };
                    item.Checked += (s, e) => { allowed.Add(id); refreshPreview(); };
                    item.Unchecked += (s, e) => { allowed.Remove(id); refreshPreview(); };
                    choices.Children.Add(item);
                }
                if (choices.Children.Count == 0) choices.Children.Add(Label("Программы не найдены.", 12, "#9CAABB"));
                enabled.Checked += (s, e) => refreshPreview();
                enabled.Unchecked += (s, e) => refreshPreview();
                refreshPreview();

                string summary = legacyTime != null && policy.Length == 0
                    ? "Старое расписание приостановлено. Выберите программы и включите его снова."
                    : "Check Update должен быть открыт. При запуске после выбранного времени проверка начнётся в тот же день.";
                var dialog = BuildConfirmation("Расписание", "Ежедневные обновления", summary, fields,
                    "WinGet запросит тихое обновление разрешённых программ. Пропущенные версии, пакеты Steam и неизвестные версии исключаются. При нехватке прав точечный повтор с UAC доступен при ручном запуске. Установщик может закрыть программу или запросить права. Включая расписание, вы принимаете условия обновлений и источника WinGet.",
                    "Сохранить", "Отмена", 620);
                if (!ShowWorkflowConfirmation(dialog)) return;
                string selectedTime = time.Text.Trim();
                DateTime parsed;
                if (enabled.IsChecked == true && (!DateTime.TryParseExact(selectedTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)
                    || allowed.Count == 0 || allowed.Count > 2000))
                {
                    ShowError("Укажите время в формате ЧЧ:ММ и выберите от одной до 2000 программ. Настройка не сохранена.");
                    return;
                }
                using (var settings = Registry.CurrentUser.CreateSubKey(SettingsKey))
                {
                    settings.DeleteValue(ScheduleTimeKey, false);
                    if (enabled.IsChecked == true)
                        settings.SetValue(SchedulePolicyKey, new[] { selectedTime }.Concat(allowed).ToArray(), RegistryValueKind.MultiString);
                    else settings.DeleteValue(SchedulePolicyKey, false);
                }
                RefreshScheduleStatus(enabled.IsChecked == true ? selectedTime : null);
            }
            catch (Exception ex) { Log("Расписание: " + ex, true); ShowError("Не удалось сохранить расписание."); }
            finally { SetBusy(false); }
        }

        private static string[] ReadSchedulePolicy(RegistryKey settings)
        {
            var policy = settings == null ? null : settings.GetValue(SchedulePolicyKey) as string[];
            return ValidateSchedulePolicy(policy);
        }

        internal static string[] ValidateSchedulePolicy(string[] policy)
        {
            DateTime parsed;
            if (policy == null || policy.Length < 2 || policy.Length > 2001 ||
                !DateTime.TryParseExact(policy[0], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed))
                return new string[0];
            try { foreach (string id in policy.Skip(1)) Winget.Quote(id); }
            catch (ArgumentException) { return new string[0]; }
            return policy;
        }

        internal static List<Package> ScheduledQueue(IEnumerable<Package> available, HashSet<string> allowed)
        {
            return available.Where(p => p.CanSelect && !UpdatePolicy.IsUnknownVersion(p.Installed) && allowed.Contains(p.Id)).ToList();
        }

        private void StartUpdateSchedule()
        {
            scheduleTimer.Tick += async (s, e) => await CheckScheduledUpdatesAsync();
            Closed += (s, e) => scheduleTimer.Stop();
            scheduleTimer.Start();
            ScheduleTickOnStartup();
        }

        private async void ScheduleTickOnStartup() { await CheckScheduledUpdatesAsync(); }

        private void RefreshScheduleStatus(string time)
        {
            scheduleButton.Content = time == null ? "Расписание обновлений" : "Расписание · " + time;
            ApplyButtonHelp(scheduleButton, "Расписание обновлений");
            scheduleButton.ToolTip += time == null ? " Сейчас выключено." : " Сейчас выбрано " + time + ".";
        }

        internal static bool IsScheduleDue(DateTime now, string time, string lastDay)
        {
            DateTime parsed;
            return DateTime.TryParseExact(time, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out parsed)
                && now.TimeOfDay >= parsed.TimeOfDay
                && lastDay != now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private async Task CheckScheduledUpdatesAsync()
        {
            if (busy || downloadingApp || workflowDialogOpen) return;
            bool started = false;
            try
            {
                var policy = TryClaimSchedule(DateTime.Now);
                if (policy == null) return;
                started = true;
                SetBusy(true);
                status.Text = "Проверяем программы по расписанию…";
                ReplacePackages(await LoadPackagesAsync(), requireSkippedVersions: true);
                var allowed = new HashSet<string>(policy.Skip(1), StringComparer.OrdinalIgnoreCase);
                using (var settings = Registry.CurrentUser.OpenSubKey(SettingsKey))
                    allowed.IntersectWith(ReadSchedulePolicy(settings).Skip(1));
                var available = ScheduledQueue(packages, allowed);
                if (available.Count == 0) { status.Text = "Проверка по расписанию завершена. Для разрешённых программ обновлений нет."; return; }
                Log("Расписание: начата установка программ: " + available.Count);
                await InstallUpdatesAsync(available, scheduled: true);
            }
            catch (Exception ex)
            {
                Log("Обновления по расписанию: " + ex, true);
                if (started) status.Text = "Не удалось выполнить обновления по расписанию. Подробности в журнале.";
            }
            finally { if (started) SetBusy(false); }
        }

        private string[] TryClaimSchedule(DateTime now)
        {
            using (var identity = System.Security.Principal.WindowsIdentity.GetCurrent())
            using (var gate = new System.Threading.Mutex(false, @"Local\CheckUpdate.DailySchedule." + identity.User.Value))
            {
                try
                {
                    if (!gate.WaitOne(0)) return null;
                }
                catch (System.Threading.AbandonedMutexException) { /* The previous instance exited; this instance owns the mutex. */ }

                try
                {
                    using (var settings = Registry.CurrentUser.OpenSubKey(SettingsKey, true))
                    {
                        var policy = ReadSchedulePolicy(settings);
                        string time = policy.FirstOrDefault();
                        RefreshScheduleStatus(time);
                        if (settings == null || !IsScheduleDue(now, time, settings.GetValue(LastScheduledDayKey) as string)) return null;
                        settings.SetValue(LastScheduledDayKey, now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                        return policy;
                    }
                }
                finally { gate.ReleaseMutex(); }
            }
        }
    }
}
