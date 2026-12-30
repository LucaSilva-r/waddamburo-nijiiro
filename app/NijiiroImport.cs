using System.Collections.Concurrent;
using System.Net.Sockets;
using Waddamburo.App.Cli;
using Waddamburo.Formats.Nut;
using Waddamburo.Platform.Sdl.Rendering;
using Waddamburo.Providers.Stock;

namespace Waddamburo.App.Frontends;

/// <summary>Why an import stopped, in the player's language.</summary>
internal sealed class NijiiroImportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Takes Nijiiro from the player's own dump, whole or not at all. On a phone: out of an archive into the app's folder, the
/// pictures turned into ASTC as they land where the GPU reads no BC7. From a paired PC the same way, file by file. On a PC the
/// dump is used as it is: only looked through.
/// Anything missing, damaged or unreadable stops it (<see cref="NijiiroImportException"/>), and the settings stay as they were.
/// </summary>
/// <param name="folder">Where the data goes (a phone) or is (a PC): the folder that holds <c>Data/x64</c>, or that one itself.</param>
/// <param name="dump">The archive to take it from; null: it is in <paramref name="folder"/> already.</param>
/// <param name="keys">The player's keys.</param>
/// <param name="screens">What the frontend needs.</param>
/// <param name="songs">The game's songs (with the screens, their stages too).</param>
/// <param name="astc">Turn the pictures into ASTC.</param>
/// <param name="pc">The paired PC to copy it from, in place of an archive.</param>
internal sealed class NijiiroImport(string folder, ImportSource? dump, NijiiroKeys keys, bool screens, bool songs, bool astc,
    (SyncClient Client, RemoteLibrary Game)? pc = null)
{
    private static readonly string[] Folders = ["animation", "datatable", "font", "fumen", "lumen", "model", "script", "sound", "textures"];

    /// <summary>What the frontend can't do without, songs aside.</summary>
    private static readonly string[] Required =
    [
        "animation", "font", "model", "lumen/000_default", "lumen/enso", Title, "script/song_select",
        "datatable/musicinfo.bin", "datatable/wordlist.bin", "datatable/enso_post.bin",
        .. new[]
        {
            "bgm_entry_v12a", "bgm_result_v12a", "bgm_senkyoku_v12a", "se_common_v12a", "se_enso_v12a", "se_neiro_00_v12a", "se_result_v12a",
            "se_senkyoku_v12a", "voice_common_v12a", "voice_enso_v12a", "voice_entry_v12a", "voice_result_v12a", "voice_senkuoku_v12a",
        }.Select(static bank => $"sound/{bank}.nus3bank"),
    ];

    /// <summary>What a library of songs can't do without.</summary>
    private static readonly string[] RequiredSongs = ["datatable", "fumen", "sound/song_*.nus3bank"];

    private DumpImport? _reading;
    private volatile bool _copying; // from a PC
    private readonly ImportProgress _progress = new();

    /// <summary>Files in place.</summary>
    public int Files => _reading?.Files ?? _progress.Total;

    /// <summary>How it goes, for the screen: the unpacking, the files left, and how long that may take.</summary>
    public IEnumerable<string> Progress()
    {
        if (_reading is null && !_copying)
            return [Strings.T("import.checking")];
        var unpacking = _reading is { } reading ? Strings.T("import.unpacking", reading.Progress) : Strings.T("import.copying", pc?.Client.Device.Name);
        return _progress.Total == 0 ? [unpacking] : // an update package lists nothing
        [
            unpacking,
            Strings.T("import.files", _progress.Done, _progress.Total, _progress.Total - _progress.Done),
            _progress.Left(TimeProvider.System.GetTimestamp()) switch
            {
                null => Strings.T("import.left_unknown"),
                { TotalMinutes: < 1 } => Strings.T("import.left_soon"),
                { TotalHours: < 1 } left => Strings.T("import.left_minutes", (int)Math.Ceiling(left.TotalMinutes)),
                { } left => Strings.T("import.left_hours", (int)left.TotalHours, left.Minutes),
            },
        ];
    }

    /// <summary>
    /// A dump's file by its place under <c>Data/x64</c>, wherever that sits in it; null: not needed. The screens' and sounds'
    /// always, the songs' (their charts, music and stages) with <paramref name="songs"/>. The Chinese and Korean fonts, the demo
    /// films, the cabinet's shaders and tests stay out.
    /// </summary>
    public static string? Match(string entry, bool screens, bool songs)
    {
        var parts = entry.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Contains("..")) // never outside the folder
            return null;
        var root = Array.FindIndex(parts, static part => part.Equals("x64", StringComparison.OrdinalIgnoreCase)) + 1;
        if (parts.Length - root < 2 || !Folders.Contains(parts[root], StringComparer.OrdinalIgnoreCase))
            return null;
        parts[root] = parts[root].ToLowerInvariant();
        var (kind, name) = (parts[root], parts[root + 1]);
        var song = kind == "sound" && name.StartsWith("song_", StringComparison.OrdinalIgnoreCase);
        var taken = kind switch
        {
            "datatable" => true,
            _ when !screens && kind != "fumen" && !song => false,
            "fumen" => songs,
            "sound" => name.EndsWith(".nus3bank", StringComparison.OrdinalIgnoreCase) && (songs || !song),
            "lumen" => name != "test" && (songs || name.StartsWith("000_", StringComparison.Ordinal) || !char.IsAsciiDigit(name[0])),
            "font" => name.StartsWith("jp_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("en_", StringComparison.OrdinalIgnoreCase),
            _ => true,
        };
        return taken ? string.Join('/', ["Data", "x64", .. parts[root..]]) : null;
    }

    /// <summary>What of the data is not in <paramref name="root"/> (its <c>Data/x64</c>).</summary>
    public static List<string> Missing(string root, bool screens, bool songs) =>
        [.. (screens ? Required : []).Concat(songs ? RequiredSongs : []).Where(path => !there(root, path))];

    /// <summary>What a dump turned out to be: whether it has the screens the frontend runs (older releases don't), and
    /// whether its files are encrypted (null: only known once it is unpacked).</summary>
    public sealed record Dump(bool Screens, bool? Encrypted);

    /// <summary>Looks at a dump before anything is done with it; null: no Nijiiro in it.</summary>
    public static Dump? Look(string folder)
    {
        var plain = new NijiiroCatalogProvider(folder);
        return plain.Exists ? new Dump(there(plain.Root, Title), !(plain.Problem is null && (!there(plain.Root, "fumen") || plain.OpensCharts()))) : null;
    }

    /// <inheritdoc cref="Look(string)"/>
    public static Dump? Look(ImportSource source)
    {
        List<(string Name, long Size)> listed;
        try
        {
            using var stream = source.Open();
            listed = [.. DumpImport.List(stream)];
        }
        catch (Exception exception) when (unreadable(exception))
        {
            throw new NijiiroImportException(Strings.T("import.cut", source.Name), exception);
        }
        if (listed.Count == 0)
            return new Dump(true, null); // an update package lists nothing: the import finds out
        var files = listed.Select(static file => Match(file.Name, screens: true, songs: true)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return files.Count == 0 ? null : new Dump(files.Contains("Data/x64/" + Title), null);
    }

    private const string Title = "script/attract/title.tlb";

    /// <summary>
    /// A release from before the screens the frontend runs (0.4, 0.8), told by its files: their scripts are Lua source in
    /// <c>lua</c>, version 39 has them compiled in <c>script</c>. (Those releases' tables and charts aren't encrypted either.)
    /// </summary>
    public static bool IsOldRelease(IEnumerable<string> entries)
    {
        var places = entries.Select(static entry => Match(entry, screens: true, songs: false)).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        return places.Contains("Data/x64/datatable/musicinfo.bin") && !places.Contains("Data/x64/" + Title);
    }

    private static bool there(string root, string path)
    {
        var full = Path.Combine(root, path);
        return path.Contains('*', StringComparison.Ordinal)
            ? Directory.Exists(Path.GetDirectoryName(full)) && Directory.EnumerateFiles(Path.GetDirectoryName(full)!, Path.GetFileName(full)).Any()
            : new FileInfo(full) is { Exists: true, Length: > 0 } || Directory.Exists(full) && Directory.EnumerateFileSystemEntries(full).Any();
    }

    /// <summary>Runs it to its end; throws when it can't be whole.</summary>
    public void Run(CancellationToken token)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Bounded: reading waits for the converting, so a phone never holds many originals at once.
        using var landed = new BlockingCollection<string>(64);
        Exception? failure = null;
        var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount, 2, 16)).Select(_ => Task.Factory.StartNew(() =>
        {
            try
            {
                foreach (var path in landed.GetConsumingEnumerable(stop.Token))
                {
                    convert(path);
                    _progress.Finish(path);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception exception)
            {
                Interlocked.CompareExchange(ref failure, exception, null);
                stop.Cancel();
            }
        }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();
        string root;
        try
        {
            root = pc is { } from ? copy(from.Client, from.Game, landed, stop.Token) : dump is null ? found() : read(dump, landed, stop.Token);
        }
        catch (Exception) when (failure is not null)
        {
            root = "";
        }
        catch
        {
            stop.Cancel();
            throw;
        }
        finally
        {
            landed.CompleteAdding();
            Task.WaitAll(workers, CancellationToken.None);
        }
        if (failure is not null)
            throw failure as NijiiroImportException ?? new NijiiroImportException(failure.Message, failure);
        token.ThrowIfCancellationRequested();
        requireWhole(root);
        if (songs)
            requireChartKey(root);
        if (dump is not null || pc is not null)
            ImportMark.Finish(folder, screens, songs);
    }

    // Out of the archive, into the app's folder.
    private string read(ImportSource source, BlockingCollection<string> landed, CancellationToken token)
    {
        List<(string Path, long Size)> wanted;
        try
        {
            using var listing = source.Open();
            var files = DumpImport.List(listing);
            if (screens && IsOldRelease(files.Select(static file => file.Name)))
                throw new NijiiroImportException(Strings.T("import.old_release"));
            if (files.Count > 0 && !files.Any(file => Match(file.Name, screens, songs) is not null))
                throw new NijiiroImportException(Strings.T("import.no_data"));
            wanted = [.. files.Where(static file => file.Size > 0 && !file.Name.EndsWith('/')).Select(file => (Match(file.Name, screens, songs) ?? "", file.Size))
                .Where(static file => file.Item1.Length > 0)];
        }
        catch (Exception exception) when (unreadable(exception))
        {
            throw new NijiiroImportException(Strings.T("import.damaged", source.Name), exception);
        }
        makeRoom(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{source.Name}|{source.Size}"), wanted);
        var root = Path.Combine(folder, "Data", "x64");
        var land = landing(root, landed, token);
        var import = _reading = new DumpImport(folder, entry => Match(entry, screens, songs))
        {
            Kept = static (path, _) => converted(path),
            Landed = land,
        };
        try
        {
            using var stream = source.Open();
            import.Import(stream, token);
        }
        catch (Exception exception) when (unreadable(exception))
        {
            throw new NijiiroImportException(Strings.T("import.damaged", import.Current?.Entry ?? source.Name), exception);
        }
        if (import.Files == 0)
            throw new NijiiroImportException(Strings.T("import.no_data"));
        return root;
    }

    // From a paired PC, into the same place. What an earlier try left there stays.
    private string copy(SyncClient client, RemoteLibrary game, BlockingCollection<string> landed, CancellationToken token)
    {
        try
        {
            var files = client.FilesAsync(game, folder, token).GetAwaiter().GetResult();
            var wanted = files.Where(file => Match(file.Path, screens, songs) == file.Path).ToList();
            if (wanted.Count == 0)
                throw new NijiiroImportException(Strings.T("import.no_data"));
            // By all it has, so that the songs can be added later to the screens copied now.
            makeRoom(string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{game.Id}|{files.Sum(static file => file.Size)}"),
                [.. wanted.Select(static file => (file.Path, file.Size))]);
            var root = Path.Combine(folder, "Data", "x64");
            var land = landing(root, landed, token);
            _copying = true;
            var missing = new List<(string Path, long Size, long Time)>();
            // What the keys are tried on first.
            foreach (var file in wanted.OrderBy(static file => file.Path.StartsWith("Data/x64/datatable/", StringComparison.Ordinal) ? 0
                : file.Path.StartsWith("Data/x64/fumen/", StringComparison.Ordinal) ? 1 : 2))
                if (Path.Combine(folder, file.Path) is var path && File.Exists(path) && (new FileInfo(path).Length == file.Size || converted(path)))
                    land(path);
                else
                    missing.Add(file);
            var gate = new Lock();
            client.CopyAsync(game, folder, missing, path =>
            {
                lock (gate)
                    land(path);
            }, token).GetAwaiter().GetResult();
            return root;
        }
        catch (Exception exception) when (exception is not NijiiroImportException && !token.IsCancellationRequested
            && exception is IOException or SocketException or InvalidDataException or OperationCanceledException)
        {
            throw new NijiiroImportException(Strings.T("import.pc_lost", client.Device.Name, exception.Message), exception);
        }
    }

    // Before anything is written: an earlier import of another dump given up for this one, its files counted, the space asked for.
    private void makeRoom(string from, List<(string Path, long Size)> wanted)
    {
        var mark = ImportMark.Source(folder);
        if (File.Exists(mark) && File.ReadAllText(mark) != from)
            Directory.Delete(folder, recursive: true); // our own copy of another dump
        Directory.CreateDirectory(folder);
        foreach (var leftover in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(".import", StringComparison.Ordinal) || path.EndsWith(".part", StringComparison.Ordinal)))
            File.Delete(leftover);
        foreach (var (place, size) in wanted)
            _progress.Expect(Path.Combine(folder, place), Path.Combine(folder, place) is var path && new FileInfo(path) is { Exists: true } known
                && (known.Length == size || converted(path)) ? 0 : size);
        // (An update package lists nothing: what the 2026 releases take.)
        var (needed, free) = ((wanted.Count > 0 ? _progress.Cost : ((screens ? 2300L : 0) + (songs ? 4100L : 0)) << 20) / 1048576 + 100,
            new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace / 1048576);
        if (free < needed)
            throw new NijiiroImportException(Strings.T("import.space", needed, free));
        File.WriteAllText(mark, from);
    }

    // A file is in its place, whole: tried, then converted or done.
    private Action<string> landing(string root, BlockingCollection<string> landed, CancellationToken token)
    {
        var chart = false;
        return path =>
        {
            // The keys are tried as soon as there is something to open, not after minutes of copying.
            if (Path.GetFileName(path).Equals("musicinfo.bin", StringComparison.OrdinalIgnoreCase))
                requireKey(root);
            else if (!chart && path.Contains(Path.DirectorySeparatorChar + "fumen" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                requireChartKey(root);
                chart = true;
            }
            if (astc && isPicture(path))
                landed.Add(path, token);
            else
                _progress.Finish(path);
        };
    }

    // (SharpCompress's own exceptions are internal: matched by namespace.)
    private static bool unreadable(Exception exception) => exception is InvalidDataException or EndOfStreamException
        || exception.GetType().Namespace?.StartsWith("SharpCompress", StringComparison.Ordinal) == true;

    // Where the dump is.
    private string found()
    {
        var root = new NijiiroCatalogProvider(folder).Root;
        if (!Directory.Exists(Path.Combine(root, "lumen")) && !Directory.Exists(Path.Combine(root, "sound")))
            throw new NijiiroImportException(Strings.T("import.no_data"));
        if (screens && there(root, "datatable/musicinfo.bin") && !there(root, Title))
            throw new NijiiroImportException(Strings.T("import.old_release"));
        return root;
    }

    private void requireWhole(string root)
    {
        if (Missing(root, screens, songs) is { Count: > 0 } missing)
        {
            var named = string.Join(", ", missing.Take(3));
            throw new NijiiroImportException(Strings.T("import.incomplete", missing.Count > 3 ? Strings.T("import.more", named, missing.Count - 3) : named));
        }
        requireKey(root);
    }

    private void requireChartKey(string root)
    {
        if (!new NijiiroCatalogProvider(root, keys: keys).OpensCharts())
            throw new NijiiroImportException(Strings.T(keys.Fumen is null ? "import.no_chart_key" : "import.wrong_chart_key"));
    }

    private void requireKey(string root)
    {
        var wrong = Strings.T(keys.Datatable is null ? "import.no_key" : "import.wrong_key");
        try
        {
            _ = new NijiiroCatalogProvider(root, keys: keys).NewestSong is > 0 ? true
                : throw new NijiiroImportException(wrong);
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException)
        {
            throw new NijiiroImportException(wrong, exception);
        }
    }

    private static void convert(string path)
    {
        if (NutexbFile.WithAstc(File.ReadAllBytes(path), static (blocks, width, height) => Bc7.ToAstc(blocks.Span, width, height)) is not { } made)
            return;
        File.WriteAllBytes(path + ".part", made);
        File.Move(path + ".part", path, overwrite: true);
    }

    // The movies' (and the notes' newer sheet): fonts are read letter by letter as BC7, Don-chan's models are BC3.
    private static bool isPicture(string path) => path.EndsWith(".nutexb", StringComparison.OrdinalIgnoreCase)
        && path.Replace('\\', '/') is var normal && (normal.Contains("/x64/lumen/", StringComparison.Ordinal) || normal.Contains("/x64/textures/", StringComparison.Ordinal));

    // A picture of ours in the place of the dump's (its size is another).
    private static bool converted(string path)
    {
        if (!isPicture(path))
            return false;
        using var file = File.OpenRead(path);
        Span<byte> format = stackalloc byte[4];
        if (file.Length < NutexbFile.FooterLength)
            return false;
        file.Position = file.Length - 0x2C + 12;
        file.ReadExactly(format);
        return System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(format) == NutexbFile.FormatAstc;
    }
}
