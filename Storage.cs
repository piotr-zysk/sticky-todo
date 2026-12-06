using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace StickyTodo;

public class TaskDto
{
    [JsonRequired] public Guid Id { get; set; }
    public Guid? ParentId { get; set; }
    public DateTimeOffset? SubtasksDeletedAt { get; set; }
    [JsonRequired] public string Title { get; set; } = "";
    public string? Due { get; set; }
    [JsonRequired] public string Priority { get; set; } = "normal";
    public DateTime? CompletedAt { get; set; }
    [JsonRequired] public DateTimeOffset UpdatedAt { get; set; }
}

public static class Storage
{
    // When launched as `dotnet StickyTodo.dll`, ProcessPath names the shared host rather than the app.
    static readonly string Dir = string.Equals(Path.GetFileNameWithoutExtension(Environment.ProcessPath), "dotnet", StringComparison.OrdinalIgnoreCase)
        ? AppContext.BaseDirectory
        : Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
    public static readonly string TasksDirectory = Path.Combine(Dir, "tasks");
    public static readonly string TasksPath = Path.Combine(TasksDirectory, "tasks.yaml");
    public static readonly string CompletionsPath = Path.Combine(TasksDirectory, "task-completions.yaml");
    public static readonly string DeletionsPath = Path.Combine(TasksDirectory, "subtask-deletions.yaml");
    public static readonly string SettingsPath = Path.Combine(Dir, "_settings.yaml");

    public static void InitializeTaskStorage(string? applicationDirectory = null)
    {
        var root = applicationDirectory ?? Dir;
        var destination = Path.Combine(root, "tasks");
        var legacyTasks = Path.Combine(root, "tasks.yaml");
        var activeTasks = Path.Combine(destination, "tasks.yaml");
        if (File.Exists(legacyTasks) && File.Exists(activeTasks))
            throw new IOException($"Both {legacyTasks} and {activeTasks} exist. Move one aside before restarting.");
        Directory.CreateDirectory(destination);
        if (File.Exists(legacyTasks)) File.Move(legacyTasks, activeTasks);
        RecoverTransaction(destination);
    }

    public static string DetailsPath(Guid id) => Path.Combine(TasksDirectory, $"{id:N}.txt");
    public static string LoadDetails(Guid id) => File.Exists(DetailsPath(id)) ? File.ReadAllText(DetailsPath(id)) : "";
    public static void SaveDetails(Guid id, string text) => WriteText(DetailsPath(id), text);
    public static void DeleteDetails(Guid id) => File.Delete(DetailsPath(id));

    static void WriteText(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, text, new System.Text.UTF8Encoding(false));
        File.Move(tmp, path, true);
    }

    static string LegacySettingsPath => Path.Combine(Dir, "settings.yaml");

    static AppearanceSettings ReadSettings(string path)
    {
        var settings = Deser.Deserialize<AppearanceSettings>(File.ReadAllText(path)) ?? new();
        settings.WindowBackgroundColors = settings.WindowBackgroundColors;
        settings.TaskWindowModes = settings.TaskWindowModes;
        return settings;
    }

    public static AppearanceSettings LoadSettings()
    {
        try
        {
            var legacyPath = LegacySettingsPath;
            if (!File.Exists(SettingsPath) && File.Exists(legacyPath))
            {
                try { File.Move(legacyPath, SettingsPath); }
                catch { return ReadSettings(legacyPath); }
            }
            return File.Exists(SettingsPath)
                ? ReadSettings(SettingsPath)
                : new();
        }
        catch { return new(); }
    }

    public static void SaveSettings(AppearanceSettings settings)
    {
        var saved = settings.Copy();
        saved.RecentColors = settings.RecentColors;
        saved.Profiles = LoadSettings().Profiles;
        WriteSettings(saved);
    }

    static AppearanceSettings ReadSettingsForProfiles()
    {
        if (File.Exists(SettingsPath)) return ReadSettings(SettingsPath);
        if (File.Exists(LegacySettingsPath)) return ReadSettings(LegacySettingsPath);
        return new();
    }

    public static IReadOnlyDictionary<string, SettingsProfile?> LoadSettingsProfiles() =>
        ReadSettingsForProfiles().Profiles ?? new();

    public static void SaveSettingsProfile(string title, AppearanceSettings settings, bool overwrite)
    {
        var saved = ReadSettingsForProfiles();
        var profiles = saved.Profiles ??= new();
        SettingsProfile? fields = null;
        if (overwrite)
        {
            if (!profiles.TryGetValue(title, out fields))
                throw new IOException($"The profile '{title}' no longer exists.");
            fields ??= new();
        }
        else
        {
            title = title.Trim();
            if (title.Length == 0) throw new ArgumentException("Enter a profile title.", nameof(title));
            if (profiles.Keys.Contains(title, StringComparer.OrdinalIgnoreCase))
                throw new IOException($"A profile titled '{title}' already exists. Select it to overwrite it.");
        }

        profiles[title] = SettingsProfile.Capture(settings, fields);
        WriteSettings(saved);
    }

    static void WriteSettings(AppearanceSettings settings) => WriteText(SettingsPath, Ser.Serialize(settings));

    static readonly ISerializer Ser = new SerializerBuilder()
        .WithTypeConverter(new TimestampConverter())
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull)
        .Build();

    static readonly IDeserializer Deser = new DeserializerBuilder()
        .WithTypeConverter(new TimestampConverter())
        .WithNamingConvention(CamelCaseNamingConvention.Instance)
        .IgnoreUnmatchedProperties()
        .Build();

    sealed class TimestampConverter : IYamlTypeConverter
    {
        public bool Accepts(Type type) => type == typeof(DateTimeOffset);
        public object ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer) =>
            DateTimeOffset.ParseExact(parser.Consume<Scalar>().Value, "O", CultureInfo.InvariantCulture, DateTimeStyles.None);
        public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer) =>
            emitter.Emit(new Scalar(((DateTimeOffset)value!).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)));
    }

    static List<TaskDto> Read(string path)
    {
        if (!File.Exists(path)) return new();
        try
        {
            var text = File.ReadAllText(path);
            return Deser.Deserialize<List<TaskDto>>(text) ?? new();
        }
        catch
        {
            try { File.Copy(path, path + ".bad", true); } catch { }
            throw;
        }
    }

    public static TaskDto ToDto(TaskItem t, DateTime? completed = null) => new()
    {
        Id = t.Id,
        ParentId = t.ParentId,
        SubtasksDeletedAt = t.SubtasksDeletedAt,
        Title = t.Title,
        Due = t.DueSerialized,
        Priority = t.IsHigh ? "high" : "normal",
        CompletedAt = completed,
        UpdatedAt = t.UpdatedAt
    };

    public static List<TaskItem> LoadTasks()
    {
        InitializeTaskStorage();
        MigrateRecords();
        return TaskTree.Build(Read(TasksPath).Where(d => !string.IsNullOrWhiteSpace(d.Title)).Select(d =>
        {
            var task = ToTask(d);
            task.HasDetails = !string.IsNullOrWhiteSpace(LoadDetails(task.Id));
            return task;
        }));
    }

    static void MigrateRecords()
    {
        var records = Read(TasksPath);
        var ids = new HashSet<Guid>();
        bool changed = false;
        var fileTime = File.Exists(TasksPath) ? new DateTimeOffset(File.GetLastWriteTimeUtc(TasksPath)) : DateTimeOffset.UnixEpoch;
        foreach (var d in records)
        {
            if (d.Id == Guid.Empty || !ids.Add(d.Id))
            {
                d.Id = Guid.NewGuid();
                ids.Add(d.Id);
                changed = true;
            }
            if (d.UpdatedAt != default) continue;
            var timestamp = fileTime;
            if (File.Exists(DetailsPath(d.Id)))
            {
                var detailsTime = new DateTimeOffset(File.GetLastWriteTimeUtc(DetailsPath(d.Id)));
                if (detailsTime > timestamp) timestamp = detailsTime;
            }
            if (d.CompletedAt is { } completed && new DateTimeOffset(completed.ToUniversalTime()) > timestamp)
                timestamp = new DateTimeOffset(completed.ToUniversalTime());
            d.UpdatedAt = timestamp;
            changed = true;
        }
        if (changed) SaveActiveTasks(records);
    }

    public static TaskItem ToTask(TaskDto d)
    {
        var t = new TaskItem { Id = d.Id, ParentId = d.ParentId, SubtasksDeletedAt = d.SubtasksDeletedAt, Title = d.Title.Trim(), IsHigh = string.Equals(d.Priority, "high", StringComparison.OrdinalIgnoreCase) };
        if (!string.IsNullOrWhiteSpace(d.Due))
        {
            var parts = d.Due.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (DateTime.TryParseExact(parts[0], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                TimeSpan? time = null;
                if (parts.Length > 1 && TaskItem.TryParseTime(parts[1], out var ts)) time = ts;
                t.SetDue(date, time);
            }
        }
        t.UpdatedAt = d.UpdatedAt;
        return t;
    }

    public static void SaveTasks(IEnumerable<TaskItem> tasks) =>
        SaveActiveTasks(TaskTree.Flatten(tasks).Select(t => ToDto(t)));

    static void SaveActiveTasks(IEnumerable<TaskDto> tasks) => WriteTransaction(new()
    {
        ["tasks.yaml"] = Ser.Serialize(tasks.ToList())
    });

    internal static void SaveTaskMove(IEnumerable<TaskItem> tasks, TaskItem task, Guid? parentId,
        DateTimeOffset updatedAt, IReadOnlySet<TaskItem> refreshedDescendants)
    {
        var subtree = TaskTree.Flatten(new[] { task }).ToList();
        var moved = subtree.ToHashSet();
        var record = ToDto(task);
        record.ParentId = parentId;
        record.UpdatedAt = updatedAt;
        // Appending the subtree's records makes its root the last sibling wherever it is attached.
        SaveActiveTasks(TaskTree.Flatten(tasks).Where(t => !moved.Contains(t)).Select(t => ToDto(t))
            .Append(record).Concat(subtree.Skip(1).Select(t =>
            {
                var descendant = ToDto(t);
                if (refreshedDescendants.Contains(t)) descendant.UpdatedAt = updatedAt;
                return descendant;
            })));
    }

    public static void CompleteTask(TaskItem task, IEnumerable<TaskItem> remaining) =>
        CompleteTask(task, remaining, DateTimeOffset.Now);

    public static void CompleteTask(TaskItem task, IEnumerable<TaskItem> roots, DateTimeOffset removedAt,
        Func<Guid, string?>? liveDetails = null)
    {
        RecoverTransaction(TasksDirectory);
        var active = TaskTree.Flatten(roots).Select(t => ToDto(t)).ToList();
        if (active.All(t => t.Id != task.Id))
            throw new InvalidOperationException("The completed task must belong to an active task tree.");
        var removed = TaskTree.Flatten(new[] { task }).ToList();
        var removedIds = removed.Select(t => t.Id).ToHashSet();
        var timestamp = TaskItem.NextTimestamp(removed.Max(t => t.UpdatedAt));
        var writes = new Dictionary<string, string?>();
        StageWeeklyArchive(writes, active, removedIds, removedAt, liveDetails);
        if (task.ParentId == null)
        {
            var completions = Read(CompletionsPath).Where(t => t.Id != task.Id).ToList();
            var completed = ToDto(task, removedAt.UtcDateTime);
            completed.UpdatedAt = timestamp;
            completed.SubtasksDeletedAt = timestamp;
            completions.Add(completed);
            writes["task-completions.yaml"] = Ser.Serialize(completions);
        }
        var deletions = ReadDeletions().Where(d => !removedIds.Contains(d.Id)).ToList();
        deletions.AddRange(removed.Where(t => t.ParentId != null).Select(t => new TaskDeletion
        {
            Id = t.Id, ParentId = t.ParentId!.Value, DeletedAt = timestamp
        }));
        writes["tasks.yaml"] = Ser.Serialize(active.Where(t => !removedIds.Contains(t.Id)).ToList());
        writes["subtask-deletions.yaml"] = Ser.Serialize(deletions);
        foreach (var item in removed) writes[$"{item.Id:N}.txt"] = null;
        WriteTransaction(writes);
        task.UpdatedAt = timestamp;
    }

    sealed class ArchivedTree
    {
        public Guid RootId { get; set; }
        public List<ArchivedTask> Tasks { get; set; } = new();
    }

    sealed class ArchivedTask
    {
        public TaskDto Task { get; set; } = new();
        public string Details { get; set; } = "";
        public DateTimeOffset? RemovedAt { get; set; }
    }

    static void StageWeeklyArchive(Dictionary<string, string?> writes, List<TaskDto> active,
        HashSet<Guid> removedIds, DateTimeOffset removedAt, Func<Guid, string?>? liveDetails = null)
    {
        if (removedIds.Count == 0) return;

        var byId = active.ToDictionary(t => t.Id);
        var affectedRoots = new HashSet<Guid>();
        var affected = new HashSet<Guid>();
        foreach (var id in removedIds)
        {
            var task = byId[id];
            while (affected.Add(task.Id))
            {
                if (task.ParentId is not { } parentId)
                {
                    affectedRoots.Add(task.Id);
                    break;
                }
                task = byId[parentId];
            }
        }

        var monday = removedAt.Date.AddDays(-(((int)removedAt.DayOfWeek + 6) % 7));
        var name = $"task-archive-{monday.ToString("yyyyMMdd", CultureInfo.InvariantCulture)}.yaml";
        var path = Path.Combine(TasksDirectory, name);
        var archive = File.Exists(path)
            ? Deser.Deserialize<List<ArchivedTree>>(File.ReadAllText(path)) ?? throw new InvalidDataException($"Empty task archive: {path}")
            : new();
        var archivedByRoot = archive.ToDictionary(t => t.RootId);
        var children = active.ToLookup(t => t.ParentId);
        foreach (var root in children[null].Where(t => affectedRoots.Contains(t.Id)))
        {
            if (!archivedByRoot.TryGetValue(root.Id, out var tree))
            {
                tree = new ArchivedTree { RootId = root.Id };
                archive.Add(tree);
            }

            var previous = tree.Tasks.ToDictionary(t => t.Task.Id);
            var current = new List<ArchivedTask>();
            var pending = new Stack<TaskDto>();
            pending.Push(root);
            while (pending.TryPop(out var task))
            {
                previous.Remove(task.Id, out var archived);
                current.Add(new ArchivedTask
                {
                    Task = task,
                    Details = liveDetails?.Invoke(task.Id) ?? LoadDetails(task.Id),
                    RemovedAt = removedIds.Contains(task.Id) ? removedAt : archived?.RemovedAt
                });
                foreach (var child in children[task.Id].Reverse()) pending.Push(child);
            }
            current.AddRange(tree.Tasks.Where(t => previous.ContainsKey(t.Task.Id)));
            tree.Tasks = current;
        }
        writes[name] = Ser.Serialize(archive);
    }

    static List<TaskDeletion> ReadDeletions()
    {
        if (!File.Exists(DeletionsPath)) return new();
        try { return Deser.Deserialize<List<TaskDeletion>>(File.ReadAllText(DeletionsPath)) ?? new(); }
        catch
        {
            try { File.Copy(DeletionsPath, DeletionsPath + ".bad", true); } catch { }
            throw;
        }
    }

    public static void SaveTaskDetails(TaskItem task, string text, IEnumerable<TaskItem> tasks)
    {
        var timestamp = TaskItem.NextTimestamp(task.UpdatedAt);
        var records = TaskTree.Flatten(tasks).Select(t => ToDto(t)).ToList();
        records.Single(t => t.Id == task.Id).UpdatedAt = timestamp;
        WriteTransaction(new()
        {
            [$"{task.Id:N}.txt"] = text,
            ["tasks.yaml"] = Ser.Serialize(records)
        });
        task.UpdatedAt = timestamp;
    }

    public static SyncSnapshot LoadSnapshot()
    {
        InitializeTaskStorage();
        MigrateRecords();
        var snapshot = new SyncSnapshot
        {
            Tasks = Read(TasksPath).Concat(Read(CompletionsPath)).Select(d => new SyncTask
            {
                Id = d.Id, ParentId = d.ParentId, SubtasksDeletedAt = d.SubtasksDeletedAt, Title = d.Title, Due = d.Due, Priority = d.Priority,
                CompletedAt = d.CompletedAt, UpdatedAt = d.UpdatedAt,
                Details = d.CompletedAt.HasValue ? "" : LoadDetails(d.Id)
            }).ToList(),
            Deletions = ReadDeletions()
        };
        snapshot.Validate();
        return snapshot;
    }

    public static void ApplySnapshot(SyncSnapshot snapshot)
    {
        snapshot.Validate();
        RecoverTransaction(TasksDirectory);
        var active = Read(TasksPath);
        var activeIds = snapshot.Tasks.Where(t => !t.CompletedAt.HasValue).Select(t => t.Id).ToHashSet();
        var removedIds = active.Where(t => !activeIds.Contains(t.Id)).Select(t => t.Id).ToHashSet();
        var writes = new Dictionary<string, string?>();
        StageWeeklyArchive(writes, active, removedIds, DateTimeOffset.Now);
        writes["tasks.yaml"] = Ser.Serialize(snapshot.Tasks.Where(t => !t.CompletedAt.HasValue).Select(Metadata).ToList());
        writes["task-completions.yaml"] = Ser.Serialize(snapshot.Tasks.Where(t => t.CompletedAt.HasValue).Select(Metadata).ToList());
        writes["subtask-deletions.yaml"] = Ser.Serialize(snapshot.Deletions);
        foreach (var id in removedIds) writes[$"{id:N}.txt"] = null;
        foreach (var deleted in snapshot.Deletions) writes[$"{deleted.Id:N}.txt"] = null;
        foreach (var task in snapshot.Tasks)
            writes[$"{task.Id:N}.txt"] = task.CompletedAt.HasValue ? null : task.Details;
        WriteTransaction(writes);
    }

    static TaskDto Metadata(SyncTask t) => new()
    {
        Id = t.Id, ParentId = t.ParentId, SubtasksDeletedAt = t.SubtasksDeletedAt, Title = t.Title, Due = t.Due, Priority = t.Priority,
        CompletedAt = t.CompletedAt, UpdatedAt = t.UpdatedAt
    };

    // A durable undo journal makes multi-file saves recoverable after either an I/O failure or a crash.
    static void WriteTransaction(Dictionary<string, string?> writes)
    {
        Directory.CreateDirectory(TasksDirectory);
        RecoverTransaction(TasksDirectory);
        var previous = writes.Keys.ToDictionary(name => name, name =>
            File.Exists(Path.Combine(TasksDirectory, name)) ? File.ReadAllText(Path.Combine(TasksDirectory, name)) : null);
        var journal = Path.Combine(TasksDirectory, ".transaction.json");
        WriteText(journal, JsonSerializer.Serialize(previous));
        try
        {
            ApplyFiles(TasksDirectory, writes);
            File.Delete(journal);
        }
        catch
        {
            RecoverTransaction(TasksDirectory);
            throw;
        }
    }

    static void RecoverTransaction(string directory)
    {
        var journal = Path.Combine(directory, ".transaction.json");
        if (!File.Exists(journal)) return;
        var previous = JsonSerializer.Deserialize<Dictionary<string, string?>>(File.ReadAllText(journal))
            ?? throw new IOException("Cannot read the task storage recovery journal.");
        ApplyFiles(directory, previous);
        File.Delete(journal);
    }

    static void ApplyFiles(string directory, Dictionary<string, string?> files)
    {
        foreach (var (name, text) in files)
        {
            if (Path.GetFileName(name) != name || name is "." or ".." || name.Contains(':'))
                throw new IOException("Invalid path in the task storage journal.");
            var path = Path.Combine(directory, name);
            // Recovery need not replace a file that never changed (it may still be locked).
            if (text != null && File.Exists(path) && File.ReadAllText(path) == text) continue;
            if (text == null) File.Delete(path); else WriteText(path, text);
        }
    }
}
