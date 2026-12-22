using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace SaveDrop;

sealed class TransferException(string message, Exception? inner = null) : IOException(message, inner);

static class Transfer
{
    private record Change(string Path, string RelativePath, byte[]? Original, byte[]? Updated, bool ProtectBackup = false);

    public static void RequireClosed(GameResult[] selected)
    {
        if (selected.Length == 0) throw new TransferException("Выберите игру.");
        var running = new List<string>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try { running.Add(process.ProcessName); }
                catch (InvalidOperationException) { } // Already exited.
            }
        }
        foreach (var result in selected)
        {
            var names = result.Game.Processes;
            if (running.Any(p => names.Any(n => p.Equals(n, StringComparison.OrdinalIgnoreCase) ||
                        p.StartsWith(n + "-", StringComparison.OrdinalIgnoreCase) ||
                        p.StartsWith(n + "_", StringComparison.OrdinalIgnoreCase))))
                throw new TransferException($"Закройте {result.Game.Name} и повторите попытку.");
        }
    }

    public static byte[] Read(string path, int limit = 2097152)
    {
        try
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            EmbarkSave.Check(file.Length > 0 && file.Length <= limit);
            var data = new byte[file.Length];
            file.ReadExactly(data);
            return data;
        }
        catch (Exception ex) when (IsLocked(ex) || ex is UnauthorizedAccessException)
        {
            throw new TransferException(FileError(ex, path), ex);
        }
    }

    public static bool IsLocked(Exception ex) => ex is IOException && (ex.HResult & 0xffff) is 32 or 33;

    public static string FileError(Exception ex, string path) => ex switch
    {
        TransferException => ex.Message,
        _ when IsLocked(ex) => $"Файл «{Path.GetFileName(path)}» занят. Закройте игру и другие программы, которые используют файл, и повторите попытку.",
        UnauthorizedAccessException => $"Нет доступа к «{Path.GetFileName(path)}». Проверьте права на папку и снимите атрибут «Только чтение», если у вас есть разрешение.",
        IOException when (ex.HResult & 0xffff) is 39 or 112 => "На диске нет места. Освободите место и повторите попытку.",
        _ => "Не удалось записать файл. Проверьте доступ к папке и свободное место на диске."
    };

    internal static void CheckPath(string path)
    {
        for (string? p = path; p != null; p = Path.GetDirectoryName(p))
        {
            try
            {
                if (File.GetAttributes(p).HasFlag(FileAttributes.ReparsePoint))
                    throw new TransferException("Путь к настройкам содержит ссылку. Замена отменена.");
            }
            catch (FileNotFoundException) when (p == path) { } // First key overrides on this PC.
        }
    }

    public static string? Apply(SettingsZip archive, GameResult[] selected, bool keepGraphics, string backupRoot, out int skipped)
    {
        skipped = 0;
        RequireClosed(selected);
        var changes = new List<Change>();
        foreach (var result in selected)
        {
            Game game = result.Game;
            if (!game.Supported || result.NeedsChoice || !result.Available)
                throw new TransferException($"Проверьте выбор игры и профиля для {game.Name}.");
            var copy = archive.Games.Single(c => c.Id == game.Id);
            copy.Validate(game);
            var settings = new PortableSettings(copy, importing: true, keepGraphics);
            foreach (var file in result.Files)
            {
                if (game.Embark && file == result.Graphics && (keepGraphics || file.Missing))
                {
                    if (!keepGraphics) skipped += copy.Graphics.Count;
                    continue;
                }
                if (!game.Embark && ((!file.Found && !file.CanCreateKeys) || !copy.Options.Keys.Concat(keepGraphics ? [] : copy.Graphics.Keys)
                        .Any(k => k.StartsWith(file.Setting.Kind + "/", StringComparison.Ordinal)))) continue;
                string path = Path.Combine(result.Directory, file.Setting.RelativePath);
                CheckPath(path);
                try
                {
                    byte[]? original;
                    try { original = Read(path); }
                    catch (FileNotFoundException) when (game.Embark && file == result.Keys || file.CanCreateKeys) { original = null; }
                    byte[] updated;
                    if (!game.Embark)
                    {
                        var local = original ?? "\"config\"\r\n{\r\n}\r\n"u8.ToArray();
                        updated = settings.Process(file.Setting, local);
                        if (original == null && updated == local) continue;
                    }
                    else if (file == result.Keys)
                    {
                        updated = EmbarkSave.KeyboardAndMouse(game, copy.Bindings, original);
                    }
                    else if (file == result.Options)
                    {
                        updated = EmbarkSave.OptionsFile(game, original!, copy.Options, true, keepGraphics, out int missing);
                        skipped += missing;
                    }
                    else
                    {
                        updated = GraphicsIni.Process(original!, copy.Graphics, true, out int missing);
                        skipped += missing;
                    }

                    if (original == null || !original.AsSpan().SequenceEqual(updated))
                        changes.Add(new(path, result.BackupPath(file), original, updated, ProtectBackup: !game.Embark));
                }
                catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException or JsonException)
                {
                    string detail = ex.Data["OptionsCode"] is string code ? $" Код {code}." : "";
                    throw new TransferException($"Не удалось применить настройки {game.Name}.\n\n" +
                        $"Проверьте файл «{Path.GetFileName(path)}» на этом ПК и версии игр на обоих ПК. " +
                        $"Файлы не изменены.{detail}", ex);
                }
            }
            if (!game.Embark && settings.Imported == 0)
                throw new TransferException($"В {game.Name} не нашлось совместимых параметров. Проверьте профиль и выбор графики.");
            if (!game.Embark)
                skipped += copy.Options.Count + (keepGraphics ? 0 : copy.Graphics.Count) - settings.Imported;
        }
        if (changes.Count == 0) return null;

        string folder = Path.Combine(backupRoot, $"{DateTime.Now:yyyyMMdd-HHmmssfff}-{Guid.NewGuid():N}");
        string pending = folder + ".pending";
        Directory.CreateDirectory(backupRoot);
        CheckPath(backupRoot);
        var hashes = new Dictionary<string, string?>();
        foreach (var change in changes)
        {
            string backup = Path.Combine(pending, change.RelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            CheckPath(backup);
            if (change.Original == null) File.WriteAllText(backup + ".absent", "");
            else File.WriteAllBytes(backup, change.ProtectBackup
                ? ProtectedData.Protect(change.Original, System.Text.Encoding.UTF8.GetBytes(change.RelativePath), DataProtectionScope.CurrentUser)
                : change.Original);
            hashes.Add(change.RelativePath, change.Original == null ? null : Convert.ToHexString(SHA256.HashData(change.Original)));
        }
        File.WriteAllBytes(Path.Combine(pending, "files.json"), JsonSerializer.SerializeToUtf8Bytes(hashes));

        RequireClosed(selected);
        Commit(changes, pending, () => Directory.Move(pending, folder));
        return folder;
    }

    public static void Restore(LocalBackup backup)
    {
        RequireClosed(backup.Games);
        backup.EnsureCurrent();
        var changes = new List<Change>();
        foreach (var entry in backup.Files)
        {
            string path = entry.Path;
            CheckPath(path);
            byte[]? current = ReadIfPresent(path);
            if (!Same(current, entry.Data))
                changes.Add(new(path, entry.RelativePath, current, entry.Data));
        }
        Commit(changes, backup.Folder, backup.MarkRestored);
    }

    private static byte[]? ReadIfPresent(string path)
    {
        try { return Read(path); }
        catch (FileNotFoundException) { return null; }
    }

    private static bool Same(byte[]? a, byte[]? b) =>
        a == null ? b == null : b != null && a.AsSpan().SequenceEqual(b);

    private static void Commit(List<Change> changes, string folder, Action complete)
    {
        var applied = new Stack<Change>();
        string target = folder;
        try
        {
            foreach (var change in changes)
            {
                target = change.Path;
                CheckPath(change.Path);
                if (!Same(ReadIfPresent(change.Path), change.Original))
                    throw new TransferException("Настройки изменились во время операции. Закройте игру и повторите попытку.");
                Replace(change.Path, change.Updated, change.Original != null);
                applied.Push(change);
            }
            target = folder;
            complete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            bool restored = true;
            foreach (var change in applied)
            {
                try
                {
                    CheckPath(change.Path);
                    if (!Same(ReadIfPresent(change.Path), change.Updated)) { restored = false; continue; }
                    Replace(change.Path, change.Original, change.Updated != null);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                { restored = false; }
            }
            throw new TransferException(restored
                ? "Изменения отменены. " + FileError(error, target)
                : $"Не все файлы удалось вернуть. {FileError(error, target)}\n\nПапка исходных настроек\n{folder}", error);
        }
    }

    private static void Replace(string path, byte[]? data, bool overwrite)
    {
        if (data == null)
        {
            File.Delete(path);
            return;
        }
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                file.Write(data);
            File.Move(temp, path, overwrite);
        }
        finally { File.Delete(temp); }
    }
}
