using Waddamburo.App.Frontends;
using Waddamburo.App.Home;
using Waddamburo.App.Sync;
using Waddamburo.Formats.Nut;
using Waddamburo.Game.Flow;
using Waddamburo.Platform.Sdl.Media;
using Waddamburo.Providers.Stock;

namespace Waddamburo.App.Tests;

public sealed class NijiiroImportTests
{
    [Theory]
    [InlineData("Dump/Data/x64/sound/se_common_v12a.nus3bank", "Data/x64/sound/se_common_v12a.nus3bank", true)]
    [InlineData(@"SBWY\Data\X64\LUMEN\000_default\common\credit.nulm", "Data/x64/lumen/000_default/common/credit.nulm", true)]
    [InlineData("datatable/musicinfo.bin", "Data/x64/datatable/musicinfo.bin", true)]
    [InlineData("Data/x64/sound/song_abc.nus3bank", "Data/x64/sound/song_abc.nus3bank", false)]
    [InlineData("Data/x64/fumen/abc/abc_m.bin", "Data/x64/fumen/abc/abc_m.bin", false)]
    [InlineData("Data/x64/lumen/001_miku/a.nulm", "Data/x64/lumen/001_miku/a.nulm", false)]
    public void ADumpsFilesFindTheirPlace(string entry, string place, bool withoutSongs)
    {
        Assert.Equal(place, NijiiroImport.Match(entry, screens: true, songs: true));
        Assert.Equal(withoutSongs ? place : null, NijiiroImport.Match(entry, screens: true, songs: false));
    }

    [Theory]
    [InlineData("Data/x64/movie/demo.wmv")]
    [InlineData("Data/x64/font/kr_30.nutexb")]
    [InlineData("Data/x64/lumen/test/a.nulm")]
    [InlineData("Data/x64/sound/../../../sound/a.nus3bank")]
    [InlineData("Executable/Release/sound/a.nus3bank")]
    public void WhatNothingUsesStaysOut(string entry) => Assert.Null(NijiiroImport.Match(entry, screens: true, songs: true));

    [Theory]
    [InlineData("Data/x64/sound/song_abc.nus3bank", true)]
    [InlineData("Data/x64/fumen/abc/abc_m.bin", true)]
    [InlineData("Data/x64/datatable/wordlist.bin", true)]
    [InlineData("Data/x64/sound/se_common_v12a.nus3bank", false)]
    [InlineData("Data/x64/lumen/000_default/common/credit.nulm", false)]
    public void SongsAloneTakeNoScreens(string entry, bool taken) => Assert.Equal(taken, NijiiroImport.Match(entry, screens: false, songs: true) is not null);

    /// <summary>Songs alone leave the frontend and the keys of other installations; the screens' folder goes first.</summary>
    /// <summary>A zip or 7z still being copied is said to be one, in place of its reader's own words.</summary>
    [Theory]
    [InlineData("dump.zip", 100)]
    [InlineData("dump.7z", 32)]
    public void AHalfCopiedDumpIsSaidToBeOne(string name, int kept)
    {
        var whole = new MemoryStream();
        if (name.EndsWith(".zip", StringComparison.Ordinal))
            using (var zip = new System.IO.Compression.ZipArchive(whole, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
                zip.CreateEntry("Data/x64/datatable/musicinfo.bin").Open().Dispose();
        else // a 7z's first 32 bytes: its signature, version, checksum, and where its list of files is (far past the end)
        {
            byte[] place = [.. BitConverter.GetBytes(4_000_000_000L), .. BitConverter.GetBytes(1000L), 1, 2, 3, 4];
            whole.Write([0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C, 0, 4, 0x94, 0x18, 0xA2, 0xF2, .. place]);
        }
        var half = whole.ToArray()[..kept];
        var problem = Assert.Throws<NijiiroImportException>(() => NijiiroImport.Look(new Sync.ImportSource(name, half.Length, () => new MemoryStream(half))));
        Assert.Equal(Strings.T("import.cut", name), problem.Message);
    }

    /// <summary>A copied key is taken with the spaces and line ends around it, and nothing else is.</summary>
    [Fact]
    public void OnlyAWholeKeyIsPasted()
    {
        var key = string.Concat(Enumerable.Repeat("0aF9", 16));
        Assert.Equal(key, NijiiroImportScreen.CopiedKey($" {key[..32]}\n{key[32..]}\r\n"));
        Assert.Null(NijiiroImportScreen.CopiedKey(key[1..]));
        Assert.Null(NijiiroImportScreen.CopiedKey(key[1..] + "g"));
        Assert.Null(NijiiroImportScreen.CopiedKey(""));
        // Shown whole, in parts one can compare.
        Assert.Equal(Enumerable.Repeat("0aF90aF9 0aF90aF9 0aF90aF9 0aF90aF9", 2), NijiiroImportScreen.KeyLines(key));
    }

    [Fact]
    public void WhatWasImportedIsSet()
    {
        var before = new ArcadeSettings { Frontend = FrontendKind.Green, NijiiroFolder = ArcadeSettings.JoinFolders(["/a"]), NijiiroDatatableKey = "K", NijiiroFumenKey = "C", NijiiroSongs = false };
        var songs = NijiiroImportScreen.Filled(before, "/b", screens: false, songs: true, "", "");
        Assert.Equal((FrontendKind.Green, true, "K", "C"), (songs.Frontend, songs.NijiiroSongs, songs.NijiiroDatatableKey, songs.NijiiroFumenKey));
        Assert.Equal(["/a", "/b"], ArcadeSettings.Folders(songs.NijiiroFolder));
        var screens = NijiiroImportScreen.Filled(songs, "/b", screens: true, songs: true, "K2", "C2");
        Assert.Equal((FrontendKind.Nijiiro, "K2", "C2"), (screens.Frontend, screens.NijiiroDatatableKey, screens.NijiiroFumenKey));
        Assert.Equal(["/b", "/a"], ArcadeSettings.Folders(screens.NijiiroFolder));
    }

    /// <summary>
    /// A dump added for its songs (WADDAMBURO_NIJIIRO_LIBRARY: an unpacked one, with its keys if it is encrypted) is told
    /// apart, asks for what it lacks, and adds nothing until it is all there.
    /// </summary>
    [Fact]
    public void ADumpIsAddedForItsSongs()
    {
        if (Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_LIBRARY") is not { Length: > 0 } dump)
            return;
        var seen = NijiiroImport.Look(dump)!;
        Assert.Equal(seen.Screens, seen.Encrypted); // 0.4 and 0.8: neither; version 39: both
        var keys = seen.Encrypted == true ? NijiiroKeys.Parse(Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_KEY"), Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_CHART_KEY")) : NijiiroKeys.None;
            var guided = 0;
            var arcade = new ArcadeSettings { NijiiroDatatableKey = hex(keys.Datatable), NijiiroFumenKey = hex(keys.Fumen) };
            ArcadeSettings add(ArcadeSettings to) => HomeControls.AddOfficialFolder(to, dump, Assert.Fail, () => guided++);
            if (seen.Encrypted == true)
            {
                _ = add(arcade with { NijiiroDatatableKey = "" });
                _ = add(arcade with { NijiiroFumenKey = "" });
                Assert.Equal(2, guided);
                Assert.Throws<NijiiroImportException>(() => new NijiiroImport(dump, null, keys with { Fumen = null }, screens: false, songs: true, astc: false).Run(CancellationToken.None));
            }
            var asked = guided;
            Assert.Equal([dump], ArcadeSettings.Folders(add(arcade).NijiiroFolder));
            Assert.Equal(asked, guided);
            new NijiiroImport(dump, null, keys, screens: false, songs: true, astc: false).Run(CancellationToken.None);
            if (!seen.Screens)
                Assert.Throws<NijiiroImportException>(() => new NijiiroImport(dump, null, keys, screens: true, songs: true, astc: false).Run(CancellationToken.None));

        static string hex(byte[]? key) => key is null ? "" : Convert.ToHexString(key);
    }

    /// <summary>0.4 and 0.8 are refused by their file list, before anything is written; an archive of something else isn't called old.</summary>
    [Theory]
    [InlineData(true, "Data/x64/datatable/musicinfo.bin", "Data/x64/lua/entry/entry.lua")]
    [InlineData(false, "Data/x64/datatable/musicinfo.bin", "Data/x64/lua/entry/entry.lua", "Data/X64/Script/attract/title.tlb")]
    [InlineData(false, "Data/x64/sound/a.nus3bank")]
    public void AnOlderReleaseIsToldByItsFiles(bool old, params string[] entries)
    {
        using var zip = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(zip, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
            foreach (var entry in entries)
                archive.CreateEntry("Nijiiro/" + entry);
        zip.Position = 0;
        Assert.Equal(old, NijiiroImport.IsOldRelease(Cli.DumpImport.List(zip).Select(static file => file.Name)));
    }

    /// <summary>A cancelled or cut import is never played from; adding songs and giving up leaves the screens, without songs.</summary>
    [Fact]
    public void OnlyAFinishedImportIsPlayed()
    {
        var folder = Directory.CreateTempSubdirectory("nijiiro-mark").FullName;
        try
        {
            Assert.True(ImportMark.Finished(folder, songs: true)); // a dump used where it is
            File.WriteAllText(ImportMark.Source(folder), "dump.7z|1");
            Assert.False(ImportMark.Finished(folder, songs: false));
            var data = Path.Combine(folder, "Data", "x64");
            Directory.CreateDirectory(Path.Combine(data, "lumen"));
            Directory.CreateDirectory(Path.Combine(data, "script", "attract"));
            File.WriteAllText(Path.Combine(data, "script", "attract", "title.tlb"), "x");
            var arcade = new ArcadeSettings { NijiiroFolder = folder };
            Assert.Equal(Strings.T("service.nijiiro_unfinished"), new NijiiroModule().Problem(arcade, full: false));
            ImportMark.Finish(folder, screens: true, songs: false);
            Assert.NotEqual(Strings.T("service.nijiiro_unfinished"), new NijiiroModule().Problem(arcade, full: false));
            Assert.Equal((true, false), (ImportMark.Finished(folder, songs: false), ImportMark.Finished(folder, songs: true)));
            ImportMark.Finish(folder, screens: false, songs: true); // the songs added later
            Assert.Equal((true, true), (ImportMark.Finished(folder, songs: false), ImportMark.Finished(folder, songs: true)));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>
    /// A PC's whole Nijiiro: offered only to a device that asks for games, with its keys; everything asked for is copied, and one
    /// that is gone stops the copy. With WADDAMBURO_NIJIIRO_PC (an unpacked dump, with its keys as below): the import itself from
    /// it, its songs too, into WADDAMBURO_NIJIIRO_INTO, then again with everything there. (Port 8381: not beside a running Waddamburo.)
    /// </summary>
    [Fact]
    public async Task APcSendsItsWholeGame()
    {
        var before = SyncWire.Folder;
        var folder = Directory.CreateTempSubdirectory("nijiiro-pc").FullName;
        try
        {
            SyncWire.Folder = Path.Combine(folder, "sync");
            var token = SyncWire.NewToken();
            SyncWire.Pair(new PairedDevice(SyncWire.DeviceId, "phone", token, Serves: false));
            var real = Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_PC");
            var data = real is null ? Path.Combine(folder, "x64") : new NijiiroCatalogProvider(real).Root;
            var keys = real is null ? new NijiiroKeys([1, .. new byte[31]], null)
                : NijiiroKeys.Parse(Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_KEY"), Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_CHART_KEY"));
            if (real is null)
                foreach (var file in (string[])["datatable/musicinfo.bin", "script/attract/title.tlb", "movie/demo.wmv"])
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(data, file))!);
                    File.WriteAllText(Path.Combine(data, file), file);
                }
            var game = SyncLibrary.Of(NijiiroSync.Game, "Nijiiro", ("Data/x64", data)) with { GameKeys = keys };
            SyncServer server;
            try { server = new SyncServer([game], "PC"); }
            catch (System.Net.Sockets.SocketException) { return; }
            using var _ = server;
            var client = new SyncClient(new SyncDevice(SyncWire.DeviceId, "PC", System.Net.IPAddress.Loopback), new PairedDevice(SyncWire.DeviceId, "PC", token, Serves: true));
            Assert.Empty(await client.LibrariesAsync());
            var offered = (await client.NijiiroAsync())!;
            var sent = await client.KeysAsync(offered);
            Assert.Equal(keys.Datatable, sent.Datatable);
            Assert.Equal(keys.Fumen, sent.Fumen);
            // An older receiver's question.
            using (var rsa = System.Security.Cryptography.RSA.Create(2048))
            using (var line = await SyncWire.ConnectAsync(System.Net.IPAddress.Loopback, SyncWire.SyncPort, default))
                Assert.Equal(keys.Datatable, NijiiroSync.UnwrapKeys(rsa, await SyncWire.AskAsync(line.GetStream(), default, token, "nijiiro-config", offered.Id, NijiiroSync.PublicKey(rsa))).Datatable);
            if (real is not null)
            {
                var into = Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_INTO")!;
                foreach (var songs in (bool[])[false, true, true])
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    var import = new NijiiroImport(into, null, sent, screens: true, songs, astc: true, (client, offered));
                    using var said = new Timer(_ => Console.WriteLine(string.Join(" | ", import.Progress())), null, 5_000, 5_000);
                    import.Run(CancellationToken.None);
                    Console.WriteLine($"songs {songs}: {import.Files} files, {clock.Elapsed.TotalSeconds:F1} s");
                    Assert.Equal((true, songs), (ImportMark.Finished(into, songs: false), ImportMark.Finished(into, songs: true)));
                }
                Assert.Throws<NijiiroImportException>(() => new NijiiroImport(into, null, NijiiroKeys.None, screens: true, songs: true, astc: true, (client, offered)).Run(CancellationToken.None));
                return;
            }
            var copy = Path.Combine(folder, "copy");
            var files = await client.FilesAsync(offered, copy);
            var landed = new System.Collections.Concurrent.ConcurrentBag<string>();
            await client.CopyAsync(offered, copy, files, landed.Add);
            Assert.Equal(3, landed.Count);
            Assert.All(files, file => Assert.Equal(file.Path["Data/x64/".Length..], File.ReadAllText(Path.Combine(copy, file.Path))));
            File.Delete(Path.Combine(data, "movie/demo.wmv"));
            await Assert.ThrowsAsync<InvalidDataException>(() => client.CopyAsync(offered, Path.Combine(folder, "again"), files, landed.Add));
        }
        finally
        {
            SyncWire.Unpair(SyncWire.DeviceId);
            SyncWire.Folder = before;
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>The estimate follows the pace, by the files' sizes; what an earlier import left done doesn't count.</summary>
    [Fact]
    public void TheTimeLeftFollowsThePace()
    {
        var progress = new ImportProgress();
        foreach (var name in (string[])["a", "b", "c", "old"])
            progress.Expect(name + ".nus3bank", 100);
        progress.Expect("old.nus3bank", 0);
        progress.Finish("old.nus3bank");
        Assert.Null(progress.Left(0));
        progress.Finish("a.nus3bank");
        progress.Finish("a.nus3bank"); // an update's copy of it
        var left = progress.Left(30 * System.Diagnostics.Stopwatch.Frequency); // 100 of 300 in 30 s
        Assert.Equal(60, left!.Value.TotalSeconds, 1);
        Assert.Equal((2, 4, 300), (progress.Done, progress.Total, progress.Cost));
        // Many small files first say little about the large ones: 1,000 charts in 20 s, as many MB of music to go.
        progress = new ImportProgress();
        for (var i = 0; i < 1000; i++)
            progress.Expect($"{i}.bin", 1000);
        for (var i = 0; i < 100; i++)
            progress.Expect($"{i}.nus3bank", 10_000_000);
        Assert.Null(progress.Left(0));
        for (var i = 0; i < 1000; i++)
            progress.Finish($"{i}.bin");
        Assert.InRange(progress.Left(20 * System.Diagnostics.Stopwatch.Frequency)!.Value.TotalSeconds, 40, 120);
    }

    /// <summary>
    /// With the player's own dump (WADDAMBURO_NIJIIRO_DUMP: a zip, or an unpacked folder as on a PC), its keys
    /// (WADDAMBURO_NIJIIRO_KEY; with WADDAMBURO_NIJIIRO_CHART_KEY its songs too): everything is taken, every bank plays, and a
    /// second run finds it done.
    /// </summary>
    [Fact]
    public void AWholeDumpIsTakenAndConverted()
    {
        if (Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_DUMP") is not { } dump)
            return;
        var folder = Directory.CreateTempSubdirectory("nijiiro-import").FullName;
        try
        {
            var keys = NijiiroKeys.Parse(Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_KEY"), Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_CHART_KEY"));
            var songs = keys.Fumen is not null;
            var archive = File.Exists(dump);
            var into = archive ? Path.Combine(folder, "Nijiiro") : dump;
            ImportSource? source = archive ? new(Path.GetFileName(dump), new FileInfo(dump).Length, () => File.OpenRead(dump)) : null;
            foreach (var time in (string[])["first", "again"])
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var import = new NijiiroImport(into, source, keys, screens: true, songs, astc: archive);
                using var said = new Timer(_ => Console.WriteLine(string.Join(" | ", import.Progress())), null, 10_000, 10_000);
                import.Run(CancellationToken.None);
                Console.WriteLine($"{time}: {import.Files} files, {clock.Elapsed.TotalSeconds:F1} s");
            }
            Assert.True(ImportMark.Finished(into, songs));
            if (songs) // without the charts' key: refused
                Assert.Throws<NijiiroImportException>(() => new NijiiroImport(into, source, keys with { Fumen = null }, screens: true, songs, astc: archive).Run(CancellationToken.None));
            if (!archive)
                return;
            var root = Path.Combine(into, "Data", "x64");
            foreach (var bank in Directory.EnumerateFiles(Path.Combine(root, "sound"), "*.nus3bank"))
            {
                foreach (var tone in Formats.Audio.Nus3BankIndex.Load(bank).PlayableTones)
                    using (var sound = NativeAudioDecoder.GameSounds!(bank, tone.Subsong))
                        Assert.True(sound?.Length > 44, $"{bank} {tone.Name}");
                using var decoder = new NativeAudioDecoder(bank, 48000, 2, 1);
                Assert.True(decoder.Read(new float[9600]) > 0);
            }
            Assert.All(Directory.EnumerateFiles(Path.Combine(root, "lumen"), "*.nutexb", SearchOption.AllDirectories).Take(20),
                static path => Assert.NotEqual(NutexbFile.FormatBc7, NutexbFile.Parse(File.ReadAllBytes(path)).Format));
            Assert.Empty(Directory.EnumerateFiles(into, "*.part", SearchOption.AllDirectories));
            Assert.Throws<NijiiroImportException>(() => new NijiiroImport(into, source, NijiiroKeys.None, screens: true, songs: false, astc: true).Run(CancellationToken.None));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// <summary>Its movies draw no back, search, scores or notices button: the engine has to, or a phone is caught in its menus.</summary>
    [Fact]
    public void TheEngineDrawsItsCornerButtons() => Assert.False(NijiiroModule.Offers.CornerButtons);

    /// <summary>A dump without its sounds is refused, whatever else it has.</summary>
    [Fact]
    public void AnIncompleteDumpNamesWhatIsMissing()
    {
        var root = Directory.CreateTempSubdirectory("nijiiro-missing").FullName;
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "sound"));
            File.WriteAllText(Path.Combine(root, "sound", "se_common_v12a.nus3bank"), "x");
            var missing = NijiiroImport.Missing(root, screens: true, songs: true);
            Assert.DoesNotContain("sound/se_common_v12a.nus3bank", missing);
            Assert.Contains("sound/voice_enso_v12a.nus3bank", missing);
            Assert.Contains("fumen", missing);
            Assert.DoesNotContain("fumen", NijiiroImport.Missing(root, screens: true, songs: false));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
