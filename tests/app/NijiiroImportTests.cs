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
        if (Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_LIBRARY") is not { Length: > 0 } dump || Environment.GetEnvironmentVariable("WADDAMBURO_VGMSTREAM") is not { } vgmstream)
            return;
        var seen = NijiiroImport.Look(dump)!;
        Assert.Equal(seen.Screens, seen.Encrypted); // 0.4 and 0.8: neither; version 39: both
        var keys = seen.Encrypted == true ? NijiiroKeys.Parse(Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_KEY"), Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_CHART_KEY")) : NijiiroKeys.None;
        var game = Vgmstream.GameFolder;
        var folder = Directory.CreateTempSubdirectory("nijiiro-library").FullName;
        try
        {
            Vgmstream.GameFolder = folder;
            var guided = 0;
            var arcade = new ArcadeSettings { NijiiroDatatableKey = hex(keys.Datatable), NijiiroFumenKey = hex(keys.Fumen) };
            ArcadeSettings add(ArcadeSettings to) => HomeControls.AddOfficialFolder(to, dump, Assert.Fail, () => guided++);
            Assert.Same(arcade, add(arcade)); // no vgmstream yet
            File.Copy(vgmstream, Path.Combine(folder, "vgmstream-wasm.zip"));
            if (seen.Encrypted == true)
            {
                _ = add(arcade with { NijiiroDatatableKey = "" });
                _ = add(arcade with { NijiiroFumenKey = "" });
                Assert.Equal(3, guided);
                Assert.Throws<NijiiroImportException>(() => new NijiiroImport(dump, null, keys with { Fumen = null }, screens: false, songs: true, astc: false).Run(CancellationToken.None));
            }
            var asked = guided;
            Assert.Equal([dump], ArcadeSettings.Folders(add(arcade).NijiiroFolder));
            Assert.Equal(asked, guided);
            new NijiiroImport(dump, null, keys, screens: false, songs: true, astc: false).Run(CancellationToken.None);
            if (!seen.Screens)
                Assert.Throws<NijiiroImportException>(() => new NijiiroImport(dump, null, keys, screens: true, songs: true, astc: false).Run(CancellationToken.None));
        }
        finally
        {
            Vgmstream.GameFolder = game;
            Directory.Delete(folder, recursive: true);
        }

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

    /// <summary>The estimate follows the pace, a running file's share included; what an earlier import left done doesn't count.</summary>
    [Fact]
    public void TheTimeLeftFollowsThePace()
    {
        var progress = new ImportProgress();
        foreach (var name in (string[])["a", "b", "c", "old"])
            progress.Expect(name + ".nus3bank", 100);
        progress.Skip("old.nus3bank");
        progress.Finish(progress.Start("old.nus3bank"));
        Assert.Null(progress.Left(0));
        progress.Finish(progress.Start("a.nus3bank"));
        progress.Start("b.nus3bank").Share = .5;
        var left = progress.Left(30 * System.Diagnostics.Stopwatch.Frequency); // 150 of 300 in 30 s
        Assert.Equal(30, left!.Value.TotalSeconds, 1);
        Assert.Equal((2, 4, "b"), (progress.Done, progress.Total, Assert.Single(progress.Running).Name));
    }

    /// <summary>
    /// With the player's own dump (WADDAMBURO_NIJIIRO_DUMP: a zip, or an unpacked folder as on a PC), its keys
    /// (WADDAMBURO_NIJIIRO_KEY; with WADDAMBURO_NIJIIRO_CHART_KEY its songs too) and vgmstream (WADDAMBURO_VGMSTREAM):
    /// everything is taken and converted, and a second run finds it done.
    /// </summary>
    [Fact]
    public void AWholeDumpIsTakenAndConverted()
    {
        if (Environment.GetEnvironmentVariable("WADDAMBURO_NIJIIRO_DUMP") is not { } dump || Environment.GetEnvironmentVariable("WADDAMBURO_VGMSTREAM") is not { } vgmstream)
            return;
        Assert.False(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("XDG_CACHE_HOME")), "Set XDG_CACHE_HOME to an empty folder: this run must not reach the player's caches.");
        var folder = Directory.CreateTempSubdirectory("nijiiro-import").FullName;
        var (cache, game) = (Vgmstream.CacheDirectory, Vgmstream.GameFolder);
        try
        {
            // The caches are made first, and only under an XDG_CACHE_HOME of the run's own: setting CacheDirectory to a folder
            // that is not there MOVES the player's real cache into it, and this test deletes its folder.
            Directory.CreateDirectory(Path.Combine(folder, "cache"));
            Directory.CreateDirectory(Path.Combine(folder, "game"));
            (Vgmstream.CacheDirectory, Vgmstream.GameFolder) = (Path.Combine(folder, "cache"), Path.Combine(folder, "game"));
            File.Copy(vgmstream, Path.Combine(Vgmstream.GameFolder, "vgmstream-wasm.zip"));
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
                    Assert.NotNull(Vgmstream.Converted(bank, tone.Subsong));
                using var decoder = new NativeAudioDecoder(bank, 48000, 2, 1);
                Assert.True(decoder.Info.SampleRate > 0);
            }
            Assert.All(Directory.EnumerateFiles(Path.Combine(root, "lumen"), "*.nutexb", SearchOption.AllDirectories).Take(20),
                static path => Assert.NotEqual(NutexbFile.FormatBc7, NutexbFile.Parse(File.ReadAllBytes(path)).Format));
            Assert.Empty(Directory.EnumerateFiles(into, "*.part", SearchOption.AllDirectories));
            Assert.Throws<NijiiroImportException>(() => new NijiiroImport(into, source, NijiiroKeys.None, screens: true, songs: false, astc: true).Run(CancellationToken.None));
        }
        finally
        {
            (Vgmstream.CacheDirectory, Vgmstream.GameFolder) = (cache, game);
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
