using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace UpdateHub
{
    [DataContract]
    public sealed class HistoryEntry
    {
        [DataMember] public string Id { get; set; }
        [DataMember] public DateTime Time { get; set; }
        [DataMember] public string Name { get; set; }
        [DataMember] public string Before { get; set; }
        [DataMember] public string Requested { get; set; }
        [DataMember] public string Installed { get; set; }
        [DataMember] public string Result { get; set; }
        [DataMember(EmitDefaultValue = false)] public string PackageId { get; set; }
        [DataMember(EmitDefaultValue = false)] public string Detail { get; set; }
        [DataMember(EmitDefaultValue = false)] public string VerifiedName { get; set; }
        private string catalogName;

        public string DisplayName { get { return catalogName ?? (String.IsNullOrWhiteSpace(VerifiedName) ? Name : VerifiedName); } }
        public string NameDetail
        {
            get
            {
                string source = catalogName != null ? "Название из последней проверки программ."
                    : !String.IsNullOrWhiteSpace(VerifiedName) ? "Сохранённое название при успешной сверке. Текущее название не подтверждено каталогом."
                    : "Название из исходной записи. Текущее название не определено однозначно.";
                return source + "\nПри начале попытки: " + Name + "\nВерсии, дата и результат относятся к самой попытке обновления.";
            }
        }

        private bool CanUseName(Package current)
        {
            return current != null && !String.IsNullOrWhiteSpace(current.Name)
                && (current.DetectedVersions == null || current.DetectedVersions.Length <= 1)
                && (String.IsNullOrEmpty(PackageId) ? String.Equals(current.Name, Name, StringComparison.OrdinalIgnoreCase)
                    : String.Equals(current.Id, PackageId, StringComparison.OrdinalIgnoreCase));
        }

        public void ResolveName(Package current)
        {
            catalogName = CanUseName(current) ? current.Name : null;
        }

        public bool CanRecheck { get { return Result == "Версия не подтверждена" || Result == "Ожидает сверки"; } }
        public bool CanRetry { get { return Result == "Не завершено"; } }
        public string StatusDetail { get { return Detail ?? Result; } }

        public Package FindPackage(IEnumerable<Package> packages)
        {
            var matches = packages.Where(p => String.IsNullOrEmpty(PackageId)
                ? String.Equals(p.Name, Name, StringComparison.OrdinalIgnoreCase)
                : String.Equals(p.Id, PackageId, StringComparison.OrdinalIgnoreCase)).Take(2).ToList();
            return matches.Count == 1 ? matches[0] : null;
        }

        public HistoryEntry()
        {
            Id = Guid.NewGuid().ToString("N");
            Time = DateTime.UtcNow;
        }

        public string Date { get { return Time.ToLocalTime().ToString("dd.MM.yyyy HH:mm"); } }
        public string Target { get { return String.IsNullOrEmpty(Installed) ? Requested + " (цель)" : Installed; } }

        public bool MatchesInstalledVersion(Package current)
        {
            return ConfirmedInstalledVersion(current) != null;
        }

        private string ConfirmedInstalledVersion(Package current)
        {
            if (current == null) return null;
            // A single WinGet ID can map to different products and side-by-side
            // versions. Never substitute an arbitrary component's version.
            if (current.DetectedVersions != null && current.DetectedVersions.Length > 1)
                return current.DetectedVersions.FirstOrDefault(version => !String.IsNullOrWhiteSpace(version)
                    && !String.Equals(version, "Unknown", StringComparison.OrdinalIgnoreCase)
                    && !String.Equals(version, Before, StringComparison.OrdinalIgnoreCase)
                    && String.Equals(version, Requested, StringComparison.OrdinalIgnoreCase));
            return !String.IsNullOrWhiteSpace(current.Installed) &&
                !String.Equals(current.Installed, "Unknown", StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(current.Installed, Before, StringComparison.OrdinalIgnoreCase) &&
                (String.Equals(current.Installed, Requested, StringComparison.OrdinalIgnoreCase) || !current.CanUpdate)
                    ? current.Installed : null;
        }

        public void Verify(Package current, bool scanSucceeded)
        {
            string confirmed = scanSucceeded ? ConfirmedInstalledVersion(current) : null;
            if (confirmed != null)
            {
                if (CanUseName(current)) VerifiedName = current.Name;
                ResolveName(current);
                Installed = confirmed;
                Result = "Установлено";
                Detail = current.DetectedVersions != null && current.DetectedVersions.Length > 1
                    ? "Целевая версия подтверждена. WinGet видит несколько установленных версий этого ID; прежняя версия или другой компонент могут оставаться. Работа служб и перенос данных не проверялись."
                    : "Установленная версия подтверждена.";
            }
            else Result = "Версия не подтверждена";
        }
    }

    public sealed class UpdateHistory
    {
        private static readonly Encoding Utf8 = new UTF8Encoding(false);
        private readonly string path;

        public UpdateHistory(string path) { this.path = path; }

        public static void ResolveNames(IEnumerable<HistoryEntry> entries, IEnumerable<Package> catalog)
        {
            var packages = catalog == null ? new List<Package>() : catalog.ToList();
            foreach (var entry in entries) entry.ResolveName(entry.FindPackage(packages));
        }

        public void Append(HistoryEntry entry)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var buffer = new MemoryStream())
            {
                new DataContractJsonSerializer(typeof(HistoryEntry)).WriteObject(buffer, entry);
                File.AppendAllText(path, "\n" + Utf8.GetString(buffer.ToArray()) + "\n", Utf8);
            }
        }

        public List<HistoryEntry> Read()
        {
            var entries = new Dictionary<string, HistoryEntry>();
            var serializer = new DataContractJsonSerializer(typeof(HistoryEntry));
            try
            {
                foreach (var line in File.ReadLines(path, Utf8))
                {
                    if (String.IsNullOrWhiteSpace(line)) continue;
                    try
                    {
                        using (var buffer = new MemoryStream(Utf8.GetBytes(line)))
                        {
                            var entry = (HistoryEntry)serializer.ReadObject(buffer);
                            if (entry != null && !String.IsNullOrEmpty(entry.Id)) entries[entry.Id] = entry;
                        }
                    }
                    catch (SerializationException) { /* A truncated record does not hide older entries. */ }
                }
            }
            catch (FileNotFoundException) { }
            catch (DirectoryNotFoundException) { }
            return entries.Values.OrderByDescending(entry => entry.Time).ToList();
        }
    }
}
