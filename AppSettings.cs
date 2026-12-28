using System.Text.Json;
using Microsoft.Win32;

namespace Voltura.NetOn;

internal sealed class AppSettings
{
    public Guid? AdapterId { get; set; }
    public List<Guid> RestoreAdapterIds { get; set; } = [];
    public List<Guid> VirtualRestoreIds { get; set; } = [];
    public bool OffRequested { get; set; }
    // Runtime only. A verified ON changes the device state even if the disk is
    // temporarily locked. A later successful preference save also resolves this.
    internal bool RecoverySavePending { get; set; }
    internal bool RecoveryClearPending => RecoverySavePending && !OffRequested && RestoreAdapterIds is { Count: 0 };
    public bool MuteAllSounds { get; set; }
    public string? VoiceId { get; set; }
    public string Theme { get; set; } = "System";
    public int OnBackground { get; set; } = AppTheme.Green.ToArgb();
    public int OnForeground { get; set; } = Color.White.ToArgb();
    public int OffBackground { get; set; } = AppTheme.Red.ToArgb();
    public int OffForeground { get; set; } = Color.White.ToArgb();
    public static string DirectoryPath => SettingsDirectory(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify));

    // Each logon session owns a tray instance, but they share one recovery file.
    private string? loadedPath, loadedPrimary, loadedBackup;
    private bool readFailed, damagedList;
    [System.Text.Json.Serialization.JsonInclude]
    private Guid? SnapshotId { get; set; }

    internal static string SettingsDirectory(string localAppData) => Path.IsPathFullyQualified(localAppData)
        ? Path.Combine(localAppData, "Voltura", "NetOn")
        : throw new DirectoryNotFoundException("Windows could not locate your local application data folder.");

    // Keep an open reader on the original complete snapshot without preventing
    // another logon session from atomically replacing the path.
    internal static StreamReader OpenSettingsReader(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete));

    private static string? ReadIfPresent(string path)
    {
        try { using var reader = OpenSettingsReader(path); return reader.ReadToEnd(); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void EnsureRecoveryCurrent(bool forSave = false)
    {
        if (loadedPath is null) return;
        string? primary, backup;
        try
        {
            primary = ReadIfPresent(loadedPath);
            backup = loadedBackup is null ? null : ReadIfPresent(loadedPath + ".bak");
        }
        catch (IOException) when (!forSave && !readFailed && OffRequested && RestoreAdapterIds.Count > 0 &&
            loadedPrimary is not null && loadedBackup is null && SnapshotId.HasValue)
        {
            // A locked primary is not proof that the cached targets are still
            // current. Only allow ON when its independent mirror agrees.
            if (ReadIfPresent(loadedPath + ".bak") == loadedPrimary) return;
            throw;
        }
        if (readFailed && loadedBackup is not null && primary == loadedBackup && backup == loadedBackup)
        {
            // The primary was locked at startup but the mirror we loaded is exact.
            loadedPrimary = primary;
            loadedBackup = null;
            readFailed = false;
            return;
        }
        if (primary != loadedPrimary || backup != loadedBackup || readFailed)
            throw new IOException("NetOn settings changed or could not be read. Restart NetOn to reload them before switching connections.");
    }

    internal void Normalize()
    {
        if (RestoreAdapterIds is { Count: > 0 }) OffRequested = true;
        RestoreAdapterIds = (RestoreAdapterIds ?? []).Where(id => id != Guid.Empty).Distinct().ToList();
        VirtualRestoreIds = VirtualRestoreIds.Intersect(RestoreAdapterIds).ToList();
        if (AdapterId == Guid.Empty) AdapterId = null;
        Theme = Theme?.Trim().ToUpperInvariant() switch { "LIGHT" => "Light", "DARK" => "Dark", _ => "System" };
        if (string.IsNullOrWhiteSpace(VoiceId)) VoiceId = null;
    }

    internal static AppSettings Parse(string json)
    {
        using var document = JsonDocument.Parse(json, new JsonDocumentOptions
            { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.EnumerateObject().Any())
            throw new JsonException("Settings are empty.");

        // A bad selection, color or voice must never discard the list of adapters to restore.
        var fields = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in root.EnumerateObject())
        {
            // JsonDocument defers decoding escaped Unicode until a name is accessed.
            string name;
            try { name = field.Name; }
            catch (InvalidOperationException) { continue; }
            if (fields.TryGetValue(name, out var previous) &&
                (name.Equals(nameof(RestoreAdapterIds), StringComparison.OrdinalIgnoreCase) ||
                 name.Equals(nameof(OffRequested), StringComparison.OrdinalIgnoreCase) ||
                 name.Equals(nameof(SnapshotId), StringComparison.OrdinalIgnoreCase)) &&
                previous.GetRawText() != field.Value.GetRawText())
                throw new JsonException("Conflicting recovery data.");
            fields[name] = field.Value;
        }
        T Read<T>(string name, T fallback)
        {
            if (!fields.TryGetValue(name, out var value)) return fallback;
            try { return value.Deserialize<T>() ?? fallback; }
            catch (JsonException) { return fallback; }
        }
        bool Flag(string name, bool invalid = false)
        {
            if (!fields.TryGetValue(name, out var value)) return false;
            if (value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int n) && n is 0 or 1) return n == 1;
            return bool.TryParse(Read<string?>(name, null), out bool flag) ? flag : invalid;
        }
        var settings = new AppSettings();
        settings.SnapshotId = Read<Guid?>(nameof(SnapshotId), null);
        if (fields.TryGetValue(nameof(AdapterId), out var selected)) settings.AdapterId = AdapterGuid(selected);
        settings.MuteAllSounds = Flag(nameof(MuteAllSounds));
        settings.Theme = Read(nameof(Theme), settings.Theme);
        settings.VoiceId = Read<string?>(nameof(VoiceId), null);
        settings.OnBackground = Read(nameof(OnBackground), settings.OnBackground);
        settings.OnForeground = Read(nameof(OnForeground), settings.OnForeground);
        settings.OffBackground = Read(nameof(OffBackground), settings.OffBackground);
        settings.OffForeground = Read(nameof(OffForeground), settings.OffForeground);
        settings.OffRequested = Flag(nameof(OffRequested), invalid: true);
        if (fields.TryGetValue(nameof(RestoreAdapterIds), out var ids))
        {
            if (ids.ValueKind == JsonValueKind.Array)
            {
                if (ids.GetArrayLength() > 0) settings.OffRequested = true;
                foreach (var item in ids.EnumerateArray())
                {
                    if (AdapterGuid(item) is { } id) settings.RestoreAdapterIds.Add(id);
                    else settings.damagedList = true;
                }
            }
            else if (settings.SnapshotId.HasValue || ids.ValueKind != JsonValueKind.Null) settings.OffRequested = true;
        }
        if (settings.SnapshotId.HasValue && !fields.ContainsKey(nameof(RestoreAdapterIds)))
            settings.OffRequested = true;
        if (settings.OffRequested && settings.RestoreAdapterIds.Count == 0) settings.damagedList = true;
        settings.VirtualRestoreIds = Read<List<Guid>?>(nameof(VirtualRestoreIds), null) ?? [];
        settings.Normalize();
        return settings;
    }

    private static Guid? AdapterGuid(JsonElement value)
    {
        // Windows also displays interface GUIDs with braces. Keep the ID typed
        // even when a user repairs the file with a name copied from Windows.
        if (value.ValueKind != JsonValueKind.String) return null;
        try { return Guid.TryParse(value.GetString(), out var id) && id != Guid.Empty ? id : null; }
        catch (InvalidOperationException) { return null; }
    }

    public static AppSettings Load()
    {
        try { return LoadFromDirectory(DirectoryPath); }
        catch (DirectoryNotFoundException) { return new AppSettings { OffRequested = true }; }
    }

    internal static AppSettings LoadFromDirectory(string directory)
    {
        string path = Path.Combine(directory, "preferences.json");
        bool failed = false;
        AppSettings? TryLoad(string file, out string? json)
        {
            json = null;
            try
            {
                json = ReadIfPresent(file);
                return json is null ? null : Parse(json);
            }
            catch (JsonException) { return null; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed = true; return null; }
        }
        string? backup = null;
        var settings = TryLoad(path, out string? primary) ?? TryLoad(path + ".bak", out backup);
        // A syntactically valid primary may contain a damaged ID. Only borrow
        // missing IDs from a mirror of this exact save, never from an older OFF.
        if (settings is { damagedList: true, SnapshotId: not null } && backup is null &&
            TryLoad(path + ".bak", out backup) is { damagedList: false } mirror &&
            mirror.SnapshotId == settings.SnapshotId)
        {
            settings.RestoreAdapterIds = mirror.RestoreAdapterIds;
            settings.VirtualRestoreIds = mirror.VirtualRestoreIds;
            settings.OffRequested = mirror.OffRequested;
        }
        if (settings is null)
        {
            // Unreadable recovery data is not the same as a fresh installation. Don't
            // mistake lost IDs for permission to enable every previously disabled device.
            settings = new AppSettings { OffRequested = primary is not null || backup is not null || failed };
            try
            {
                string? old = ReadIfPresent(Path.Combine(directory, "settings.json"));
                if (old is not null)
                {
                    using var document = JsonDocument.Parse(old);
                    settings.AdapterId = AdapterGuid(document.RootElement);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
            settings.Normalize();
        }
        settings.loadedPath = path;
        settings.loadedPrimary = primary;
        settings.loadedBackup = backup;
        settings.readFailed = failed;
        return settings;
    }

    public void Save() => SaveToDirectory(DirectoryPath);

    internal void SaveToDirectory(string directory)
    {
        Normalize();
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "preferences.json");
        using var writer = new FileStream(path + ".lock", FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
        if (string.Equals(loadedPath, path, StringComparison.OrdinalIgnoreCase)) EnsureRecoveryCurrent(forSave: true);

        // The backup must describe this switch, not the previous one. Stage it first
        // so OFF can still be refused safely if the primary cannot be committed.
        SnapshotId = Guid.NewGuid();
        string json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
        byte[] data = System.Text.Encoding.UTF8.GetBytes(json);
        string backup = path + ".bak";
        string previous = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        WriteAtomic(backup, data, previous);
        try { WriteAtomic(path, data, null); }
        catch
        {
            if (File.Exists(previous)) File.Move(previous, backup, overwrite: true);
            else File.Delete(backup);
            throw;
        }
        DeleteTemporary(previous);
        loadedPath = path;
        loadedPrimary = json;
        loadedBackup = null;
        readFailed = false;
        RecoverySavePending = false;
    }

    private static void WriteAtomic(string path, byte[] data, string? backup)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(data);
                file.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, backup, ignoreMetadataErrors: true);
            else File.Move(temporary, path);
        }
        finally { DeleteTemporary(temporary); }
    }

    private static void DeleteTemporary(string path)
    {
        try { File.Delete(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // REST_NOCURRENTUSERRUN tells us whether Windows will ignore HKCU\...\Run.
    [System.Runtime.InteropServices.DllImport("shell32.dll", ExactSpelling = true)]
    private static extern uint SHRestricted(uint restriction);
    private static bool StartupBlocked() => SHRestricted(0x40000047) != 0;
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "Voltura NetOn";

    public static bool StartWithWindows
    {
        get => ReadStartWithWindows(() => { using var key = Registry.CurrentUser.OpenSubKey(RunKey); return key?.GetValue(RunName); }, blocked: StartupBlocked);
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            UpdateStartup(value, () => key.GetValue(RunName), command =>
            {
                if (command is null) key.DeleteValue(RunName, false);
                else key.SetValue(RunName, command);
            }, StartupBlocked);
        }
    }

    internal static void UpdateStartup(bool enable, Func<object?> read, Action<string?> write, Func<bool> blocked)
    {
        if (enable)
        {
            if (blocked()) throw new InvalidOperationException("Windows policy prevents this account from starting apps at sign-in.");
            write(AppLaunch.StartupCommand(Environment.ProcessPath!, typeof(AppSettings).Assembly.Location));
        }
        else if (read() is { } existing)
        {
            if (!ReadStartWithWindows(() => existing))
                throw new InvalidOperationException("Another copy has changed the startup entry. Reopen Settings and try again.");
            write(null);
        }
    }

    internal static bool ReadStartWithWindows(Func<object?> read, string? processPath = null, string? assemblyPath = null,
        Func<bool>? blocked = null)
    {
        try
        {
            if (read() is not string command || blocked?.Invoke() == true) return false;
            string process = processPath ?? Environment.ProcessPath!;
            string expected = AppLaunch.StartupCommand(process, assemblyPath ?? typeof(AppSettings).Assembly.Location);
            return command.Trim().Equals(expected, StringComparison.OrdinalIgnoreCase) ||
                (!process.Any(char.IsWhiteSpace) && expected == $"\"{process}\"" && command.Trim().Equals(process, StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.SecurityException) { return false; }
    }
}
