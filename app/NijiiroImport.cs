using System.Collections.Concurrent;
using Waddamburo.App.Cli;
using Waddamburo.Formats.Audio;
using Waddamburo.Formats.Nut;
using Waddamburo.Platform.Sdl.Media;
using Waddamburo.Platform.Sdl.Rendering;
using Waddamburo.Providers.Stock;

namespace Waddamburo.App.Frontends;

/// <summary>Why an import stopped, in the player's language.</summary>
internal sealed class NijiiroImportException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Takes Nijiiro from the player's own dump, whole or not at all. On a phone: out of an archive into the app's folder, the
/// sounds turned into Opus and the pictures into ASTC (where the GPU reads no BC7) as they land, the app's own copies of
/// the originals going with it. On a PC the dump stays as it is and only the sounds are decoded, into the cache. Anything
/// missing, damaged or unreadable stops it (<see cref="NijiiroImportException"/>), and the settings stay as they were.
/// </summary>
/// <param name="folder">Where the data goes (a phone) or is (a PC): the folder that holds <c>Data/x64</c>, or that one itself.</param>
/// <param name="dump">The archive to take it from; null: it is in <paramref name="folder"/> already.</param>
/// <param name="keys">The player's keys.</param>
/// <param name="screens">What the frontend needs.</param>
/// <param name="songs">The game's songs (with the screens, their stages too).</param>
/// <param name="astc">Turn the pictures into ASTC.</param>
internal sealed class NijiiroImport(string folder, ImportSource? dump, NijiiroKeys keys, bool screens, bool songs, bool astc)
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
    private readonly ImportProgress _progress = new();
    private volatile bool _read;

    /// <summary>Files in place.</summary>
    public int Files => _reading?.Files ?? _progress.Total;

    /// <summary>How it goes, for the screen: the unpacking, what is left to convert, how long that may take, and what each
    /// core is at.</summary>
    public IEnumerable<string> Progress()
    {
        if (_progress.Total == 0)
            return [Strings.T("import.checking")];
        var sounds = _progress.Running.Where(static file => isBank(file.Path)).ToArray(); // pictures are done in a moment
        return
        [
            .. _reading is { } reading && !_read ? [Strings.T("import.unpacking", reading.Progress)] : Array.Empty<string>(),
            Strings.T("import.converting", _progress.Done, _progress.Total, _progress.Total - _progress.Done),
            _progress.Left(TimeProvider.System.GetTimestamp()) switch
            {
                null => Strings.T("import.left_unknown"),
                { TotalMinutes: < 1 } => Strings.T("import.left_soon"),
                { TotalHours: < 1 } left => Strings.T("import.left_minutes", (int)Math.Ceiling(left.TotalMinutes)),
                { } left => Strings.T("import.left_hours", (int)left.TotalHours, left.Minutes),
            },
            "",
            // Two to a line, four on a PC of many cores: the page has room for few lines.
            .. sounds.Select(static file => $"{file.Name} {file.Share:P0}").Chunk(sounds.Length > 8 ? 4 : 2).Select(static pair => string.Join("      ", pair)),
        ];
    }

    // What a file costs to convert, in bytes of sound: a picture's block is copied into another format, a sound decoded and encoded.
    private static double cost(string path, long size) => isBank(path) ? size : size * .15;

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
        using var stream = source.Open();
        var listed = DumpImport.List(stream);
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
        // First what costs a second to find wrong, not after minutes of copying.
        if (SongLibraries.VgmstreamProblem is { } vgmstream)
            throw new NijiiroImportException(vgmstream);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        // Bounded: reading waits for the converting, so a phone never holds many originals at once.
        using var landed = new BlockingCollection<string>(dump is null ? 1 << 16 : 64);
        Exception? failure = null;
        var workers = Enumerable.Range(0, Math.Clamp(Environment.ProcessorCount, 2, 16)).Select(_ => Task.Factory.StartNew(() =>
        {
            try
            {
                foreach (var path in landed.GetConsumingEnumerable(stop.Token))
                {
                    var file = _progress.Start(path);
                    convert(path, share =>
                    {
                        stop.Token.ThrowIfCancellationRequested(); // a song takes a phone half a minute
                        file.Share = share * .75; // the rest: saving it as Opus
                    });
                    _progress.Finish(file);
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
            root = dump is null ? found(landed, stop.Token) : read(dump, landed, stop.Token);
            _read = true;
        }
        catch (OperationCanceledException) when (failure is not null)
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
        if (songs && !new NijiiroCatalogProvider(root, keys: keys).OpensCharts())
            throw new NijiiroImportException(Strings.T(keys.Fumen is null ? "import.no_chart_key" : "import.wrong_chart_key"));
        if (dump is not null)
            ImportMark.Finish(folder, screens, songs);
    }

    // Out of the archive, into the app's folder.
    private string read(ImportSource source, BlockingCollection<string> landed, CancellationToken token)
    {
        var mark = ImportMark.Source(folder);
        var from = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{source.Name}|{source.Size}");
        // Before anything is written, or an earlier import given up for this one.
        try
        {
            using var listing = source.Open();
            var files = DumpImport.List(listing);
            if (screens && IsOldRelease(files.Select(static file => file.Name)))
                throw new NijiiroImportException(Strings.T("import.old_release"));
            if (files.Count > 0 && !files.Any(file => Match(file.Name, screens, songs) is not null))
                throw new NijiiroImportException(Strings.T("import.no_data"));
            foreach (var (name, size) in files)
                if (Match(name, screens, songs) is { } place && Path.Combine(folder, place) is var path && (isBank(path) || astc && isPicture(path)))
                    _progress.Expect(path, cost(path, size));
        }
        catch (Exception exception) when (unreadable(exception))
        {
            throw new NijiiroImportException(Strings.T("import.damaged", source.Name), exception);
        }
        if (File.Exists(mark) && File.ReadAllText(mark) != from)
            Directory.Delete(folder, recursive: true); // our own copy of another dump
        Directory.CreateDirectory(folder);
        foreach (var leftover in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories)
            .Where(static path => path.EndsWith(".import", StringComparison.Ordinal) || path.EndsWith(".part", StringComparison.Ordinal)))
            File.Delete(leftover);
        if (!File.Exists(mark))
        {
            // What the 2026 releases take: 2 GB, and 3 more with the songs (their originals pass through a few at a time).
            var (needed, free) = ((screens ? 2300L : 0) + (songs ? 3200L : 0), new DriveInfo(Path.GetFullPath(folder)).AvailableFreeSpace / 1048576);
            if (free < needed)
                throw new NijiiroImportException(Strings.T("import.space", needed, free));
        }
        File.WriteAllText(mark, from);
        var root = Path.Combine(folder, "Data", "x64");
        var import = _reading = new DumpImport(folder, entry => Match(entry, screens, songs))
        {
            Kept = (path, size) =>
            {
                var kept = converted(path);
                if (kept)
                    _progress.Skip(path);
                return kept;
            },
            Landed = path =>
            {
                // The key is tried as soon as the first table is there.
                if (Path.GetFileName(path).Equals("musicinfo.bin", StringComparison.OrdinalIgnoreCase))
                    requireKey(root);
                if (isBank(path) || astc && isPicture(path))
                    landed.Add(path, token);
            },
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

    // (SharpCompress's own exceptions are internal: matched by namespace.)
    private static bool unreadable(Exception exception) => exception is InvalidDataException or EndOfStreamException
        || exception.GetType().Namespace?.StartsWith("SharpCompress", StringComparison.Ordinal) == true;

    // Where the dump is: only its sounds are gone through.
    private string found(BlockingCollection<string> landed, CancellationToken token)
    {
        var root = new NijiiroCatalogProvider(folder).Root;
        if (!Directory.Exists(Path.Combine(root, "lumen")) && !Directory.Exists(Path.Combine(root, "sound")))
            throw new NijiiroImportException(Strings.T("import.no_data"));
        if (screens && there(root, "datatable/musicinfo.bin") && !there(root, Title))
            throw new NijiiroImportException(Strings.T("import.old_release"));
        requireWhole(root);
        var banks = Directory.EnumerateFiles(Path.Combine(root, "sound"), "*.nus3bank")
            .Where(path => Match("x64/sound/" + Path.GetFileName(path), screens, songs) is not null).ToArray();
        // Songs alone, as a library: each is decoded when it is first played. One now, to know that they can be.
        if (!screens)
            banks = banks[..1];
        foreach (var bank in banks)
            _progress.Expect(bank, cost(bank, new FileInfo(bank).Length));
        foreach (var bank in banks)
            landed.Add(bank, token);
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

    private void convert(string path, Action<double> progress)
    {
        if (!isBank(path))
        {
            if (NutexbFile.WithAstc(File.ReadAllBytes(path), static (blocks, width, height) => Bc7.ToAstc(blocks.Span, width, height)) is not { } made)
                return;
            File.WriteAllBytes(path + ".part", made);
            File.Move(path + ".part", path, overwrite: true);
            return;
        }
        var streams = Nus3BankIndex.Load(path).PlayableTones.Length;
        // A song is one tune, which the game asks for as the bank's default stream (0): the cache keeps it under that.
        var whole = dump is not null ? Vgmstream.ConvertInPlace(path, streams, progress)
            : Path.GetFileName(path).StartsWith("song_", StringComparison.OrdinalIgnoreCase) ? Vgmstream.TryPrepareOpus(path, 0, progress) is not null
            : Enumerable.Range(1, streams).All(stream => Vgmstream.TryPrepareOpus(path, (uint)stream, progress) is not null);
        if (!whole)
            throw new NijiiroImportException(Strings.T("import.bad_sound", Path.GetFileName(path)));
    }

    private static bool isBank(string path) => path.EndsWith(".nus3bank", StringComparison.OrdinalIgnoreCase);

    // The movies' (and the notes' newer sheet): fonts are read letter by letter as BC7, Don-chan's models are BC3.
    private static bool isPicture(string path) => path.EndsWith(".nutexb", StringComparison.OrdinalIgnoreCase)
        && path.Replace('\\', '/') is var normal && (normal.Contains("/x64/lumen/", StringComparison.Ordinal) || normal.Contains("/x64/textures/", StringComparison.Ordinal));

    // A file of ours in the place of a dump's (its size is another): the bank cut to its header, the picture as ASTC.
    private static bool converted(string path)
    {
        if (isBank(path))
            return Vgmstream.Converted(path, 1) is not null && new FileInfo(path).Length == Nus3BankIndex.ReadHeader(path).Length;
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
