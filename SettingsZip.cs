using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SaveDrop;

record GameCopy(string Id, byte[] Bindings, Dictionary<string, string> Options, Dictionary<string, string> Graphics)
{
    public void Validate(Game game)
    {
        if (!game.Embark)
        {
            PortableSettings.Validate(game, this);
            return;
        }
        if (Bindings is not { Length: > 0 and <= 524288 } || Options is not { Count: > 0 and <= 1024 }
            || Graphics is not { Count: > 0 and <= 128 })
            throw new InvalidDataException("В архиве отсутствуют настройки.");
        EmbarkSave.ValidateKeys(game, Bindings);
        EmbarkSave.Check(Options.All(e => e.Value != null && EmbarkSave.Allowed(e.Key, e.Value))
            && Graphics.All(e => e.Value != null && GraphicsIni.Allowed(e.Key, e.Value)));
        EmbarkSave.Check(Options.ContainsKey(game.SensitivityKey) && Options.ContainsKey("Audio.MasterVolume")
            && Graphics.ContainsKey("ResolutionSizeX") && Graphics.ContainsKey("ResolutionSizeY"));
    }
}

record SettingsZip(int Format, GameCopy[] Games)
{
    private const string EntryName = "gamesync.json";
    private const int MaxSize = 2 * 1024 * 1024;

    // Paths and game folders always come from the local catalog, never from ZIP entries.
    public static SettingsZip Open(string path)
    {
        using var file = File.OpenRead(path);
        return Open(file);
    }

    public static SettingsZip Open(Stream file)
    {
        EmbarkSave.Check(file.Length <= MaxSize);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        EmbarkSave.Check(zip.Entries.Count == 1);
        var entry = zip.Entries[0];
        EmbarkSave.Check(entry.FullName == EntryName && entry.Length is > 0 and <= MaxSize);
        using var content = entry.Open();
        var bytes = new byte[entry.Length];
        content.ReadExactly(bytes);
        EmbarkSave.Check(content.ReadByte() == -1);
        var copy = JsonSerializer.Deserialize<SettingsZip>(bytes, new JsonSerializerOptions
        {
            AllowDuplicateProperties = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            MaxDepth = 8
        });
        if (copy is not { Format: 1 or 2, Games.Length: > 0 } || copy.Games.Length > GameSearch.Games.Length)
            throw new TransferException("Выберите совместимый архив SaveDrop.");
        var ids = new HashSet<string>();
        foreach (var item in copy.Games)
        {
            var game = GameSearch.Games.FirstOrDefault(g => g.Id == item?.Id);
            if (item == null || game == null || (copy.Format == 1 && !game.Embark) || !ids.Add(item.Id))
                throw new InvalidDataException("В архиве неизвестная или повторяющаяся игра.");
            item.Validate(game);
        }
        return copy;
    }

    private static GameCopy ReadGame(GameResult result)
    {
        var game = result.Game;
        if (!game.Supported || !result.Available || result.NeedsChoice)
            throw new TransferException($"Проверьте выбор игры и профиля для {game.Name}.");
        var file = result.Keys;
        try
        {
            if (!game.Embark)
            {
                var data = new GameCopy(game.Id, [], new(), new());
                var settings = new PortableSettings(data);
                foreach (var source in result.Files.Where(f => f.Found))
                {
                    file = source;
                    Transfer.CheckPath(file.FullPath);
                    settings.Process(file.Setting, Transfer.Read(file.FullPath));
                }
                if (data.Options.Count + data.Graphics.Count == 0)
                    throw new TransferException($"В профиле {game.Name} пока нет параметров для переноса. " +
                        "Измените настройки в игре, закройте её и обновите список.");
                data.Validate(game);
                return data;
            }
            var keys = EmbarkSave.KeyboardAndMouse(game, Transfer.Read(file.FullPath));
            var copy = new GameCopy(game.Id, keys, new(), new());
            file = result.Options;
            EmbarkSave.OptionsFile(game, Transfer.Read(file.FullPath), copy.Options, importing: false);
            if (!copy.Options.ContainsKey(game.SensitivityKey) || !copy.Options.ContainsKey("Audio.MasterVolume"))
            {
                string missing = !copy.Options.ContainsKey(game.SensitivityKey) ? "чувствительность мыши" : "общую громкость";
                throw new TransferException($"Не удалось сохранить настройки {game.Name}.\n\n" +
                    $"В файле «{Path.GetFileName(file.FullPath)}» не удалось прочитать {missing}. " +
                    "Проверьте это значение в игре и сохраните настройки.");
            }
            file = result.Graphics;
            GraphicsIni.Process(Transfer.Read(file.FullPath), copy.Graphics, importing: false);
            return copy;
        }
        catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or JsonException)
        {
            if (ex.Data["OptionsCode"] is string code)
                throw new TransferException($"Не удалось сохранить настройки {game.Name}.\n\n" +
                    $"SaveDrop не распознал структуру файла «{Path.GetFileName(file.FullPath)}». " +
                    $"Сообщите разработчику версию игры и код {code}.", ex);
            throw new TransferException($"Не удалось сохранить настройки {game.Name}.\n\n" +
                $"SaveDrop не распознал файл «{Path.GetFileName(file.FullPath)}». " +
                "Закройте игру и повторите попытку. Если ошибка повторится, сообщите название файла и версию игры.", ex);
        }
    }

    public static byte[] Pack(GameResult[] selected)
    {
        Transfer.RequireClosed(selected);
        var copies = selected.Select(ReadGame).ToArray();

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        using (var content = zip.CreateEntry(EntryName).Open())
            JsonSerializer.Serialize(content, new SettingsZip(selected.All(g => g.Game.Embark) ? 1 : 2, copies));
        buffer.Position = 0;
        var bytes = buffer.ToArray();
        Open(buffer);
        return bytes;
    }

    public static void Save(string path, GameResult[] selected)
    {
        if (!string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase))
            throw new TransferException("Укажите имя файла с расширением .zip.");
        byte[] bytes = Pack(selected);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally { File.Delete(temp); }
    }
}
