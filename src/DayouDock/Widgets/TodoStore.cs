using System.Text.Json;
using DayouDock.Config;

namespace DayouDock.Widgets;

/// <summary>
/// The to-do list, kept in a file of its own next to the configuration. It is saved whole after every change, the new
/// file replacing the old in one step. A file that cannot be understood is put aside as "todos.broken.json" for
/// someone to look at, never written over.
/// </summary>
internal sealed class TodoStore
{
    private readonly string _path;

    public List<TodoItem> Items { get; } = new();
    /// <summary>The list changed and was saved: what shows it draws itself again.</summary>
    public event Action? Changed;

    public TodoStore(string path)
    {
        _path = path;
        Load();
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            TodoFile? file;
            try { file = JsonSerializer.Deserialize(File.ReadAllText(_path), AppConfig.AppJsonContext.Default.TodoFile); }
            catch (JsonException ex)
            {
                string aside = Path.Combine(Path.GetDirectoryName(_path)!, "todos.broken.json");
                File.Move(_path, aside, overwrite: true);
                Log.Warn($"to-do list: the file could not be understood and was put aside as {aside}: {ex.Message}");
                return;
            }
            if (file is null) return;
            foreach (TodoItem item in file.Items)
                if (!string.IsNullOrWhiteSpace(item.Text)) Items.Add(item);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"to-do list: could not be read: {ex.Message}");
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            string json = JsonSerializer.Serialize(new TodoFile { Items = Items }, AppConfig.AppJsonContext.Default.TodoFile);
            string tmp = _path + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Error($"to-do list: could not be saved: {ex.Message}");
        }
    }

    public TodoItem? Find(Guid id) => Items.FirstOrDefault(i => i.Id == id);

    public TodoItem Add(string text)
    {
        var item = new TodoItem { Text = text.Trim(), Created = DateTimeOffset.Now };
        Items.Add(item);
        ChangedAndSaved();
        return item;
    }

    public void Toggle(TodoItem item)
    {
        item.Done = !item.Done;
        item.DoneAt = item.Done ? DateTimeOffset.Now : null;
        ChangedAndSaved();
    }

    public void Remove(TodoItem item)
    {
        Items.Remove(item);
        ChangedAndSaved();
    }

    /// <summary>Takes out what was done before today. Returns how many went.</summary>
    public int ClearDoneBefore(DateTime today)
    {
        int gone = Items.RemoveAll(i => i.Done && (i.DoneAt is not { } done || done.Date < today));
        if (gone > 0) ChangedAndSaved();
        return gone;
    }

    public int ClearDone()
    {
        int gone = Items.RemoveAll(i => i.Done);
        if (gone > 0) ChangedAndSaved();
        return gone;
    }

    private void ChangedAndSaved()
    {
        Save();
        Changed?.Invoke();
    }
}
