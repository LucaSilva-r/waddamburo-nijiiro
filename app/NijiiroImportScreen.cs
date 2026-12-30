using System.Diagnostics;
using System.Globalization;
using Waddamburo.App.Home;
using Waddamburo.Game.Flow;
using Waddamburo.Platform.Sdl;
using Waddamburo.Platform.Sdl.Rendering;
using Waddamburo.Providers.Stock;

namespace Waddamburo.App.Frontends;

/// <summary>
/// The import's own screen, before the game: what it needs (the dump, the keys, the songs or not),
/// then how it goes, then whether everything is there. The dump is this device's, or a paired PC's (<see cref="NijiiroFromPc"/>). The settings with it, or null when it was closed without.
/// </summary>
internal static class NijiiroImportScreen
{
    /// <summary>The settings once a dump is in: its folder first for the screens, last for songs alone; keys it had no need
    /// of stay as they were, for the installations there are.</summary>
    public static ArcadeSettings Filled(ArcadeSettings settings, string into, bool screens, bool songs, string key, string chartKey)
    {
        var others = ArcadeSettings.Folders(settings.NijiiroFolder).Where(other => other != into);
        return settings with
        {
            Frontend = screens ? FrontendKind.Nijiiro : settings.Frontend,
            NijiiroSongs = songs,
            NijiiroDatatableKey = key.Length > 0 ? key : settings.NijiiroDatatableKey,
            NijiiroFumenKey = chartKey.Length > 0 ? chartKey : settings.NijiiroFumenKey,
            NijiiroFolder = ArcadeSettings.JoinFolders(screens ? [into, .. others] : [.. others, into]),
        };
    }

    /// <summary>The key in what was copied, spaces and line ends around or in it aside; null: there is none.</summary>
    public static string? CopiedKey(string clipboard) =>
        string.Concat(clipboard.Where(static c => !char.IsWhiteSpace(c))) is { Length: 64 } copied && copied.All(char.IsAsciiHexDigit) ? copied : null;

    /// <summary>A key as its page shows it, to compare with the player's own: two lines, in eights.</summary>
    public static string[] KeyLines(string key) =>
        [.. key.Chunk(32).Select(static line => string.Join(' ', line.Chunk(8).Select(static part => new string(part))))];

    public static ArcadeSettings? Run(ImportPlace place)
    {
        var (application, fonts) = SetupScreen.OpenWindow();
        using var window = application;
        using var menu = new OverlayMenu(application, fonts.Service);
        var phone = place.Into is not null;
        var data = Path.Combine(place.Into ?? "", "Nijiiro");
        ImportSource? dump = null;
        NijiiroFromPc? pc = null; // chosen in place of a dump here
        var installed = ArcadeSettings.Folders(place.Settings.NijiiroFolder);
        // A PC's: the library being added, else the installation there is already.
        var folder = phone ? null : place.Library ?? installed.ElementAtOrDefault(0);
        var screens = place.Library is null;
        var songs = place.Library is not null || place.Settings.NijiiroSongs && installed.Count > 0;
        NijiiroImport.Dump? seen = null; // what the dump chosen is, once looked at
        var key = new OverlayTextField(64, static c => char.IsAsciiHexDigit(c) ? c : null);
        var chartKey = new OverlayTextField(64, static c => char.IsAsciiHexDigit(c) ? c : null);
        key.Set(place.Settings.NijiiroDatatableKey);
        chartKey.Set(place.Settings.NijiiroFumenKey);
        OverlayTextField? typing = null;
        var typed = ""; // its name
        var before = ""; // what it held
        var keyboardUp = false; // the screen keyboard has come up for it

        NijiiroImport? import = null;
        Task? running = null;
        CancellationTokenSource? stop = null;
        (string Text, RenderColor Colour)? ended = null;
        string? report = null;
        ArcadeSettings? filled = null;
        OverlayPage progress = null!;
        // Until a PC answers: how the search goes, and the code to pair one. Closes by itself then.
        OverlayPage connecting = null!;
        connecting = new OverlayPage(() => Strings.T("sync.pair_here"), () => [new OverlayRow(Strings.T("first_setup.import_back"), Enter: menu.Pop)],
            Centred: true, Legend: false, Body: () => pc?.Lines() ?? []);
        (string Text, RenderColor Colour)? deleted = null; // how deleting the dump went
        var deleting = false;
        // The pickers answer on other threads.
        var answers = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        void fail(string text) => menu.Push(new OverlayPage(() => Strings.T("service.import_nijiiro"),
            () => [new OverlayRow(Strings.T("service.ok"), Enter: menu.Pop)], Centred: true, Legend: false, Body: () => [(text, OverlayMenu.Yellow)]));

        void pickArchive(Action<ImportSource> picked)
        {
            void answered(IReadOnlyList<ImportSource> sources)
            {
                if (sources is [var source, ..])
                    answers.Enqueue(() => picked(source));
            }
            if (Boot.PickArchive is { } pick)
                pick(answered);
            else
                SdlApplication.PickFiles("zip", "zip", many: false, files => answered([.. files.Select(static file =>
                    new ImportSource(Path.GetFileName(file), new FileInfo(file).Length, () => File.OpenRead(file)))]));
        }

        void pickFolder()
        {
            if (PlatformInfo.IsSwitch) // no system folder picker: the SD card's folders on the menu
                SetupScreen.BrowseFolders(menu, "/", picked => { folder = picked; look(() => NijiiroImport.Look(picked)); });
            else
                application.PickFolder(folder);
        }

        // What was picked is told apart at once: an older release has songs only, and needs no keys.
        void look(Func<NijiiroImport.Dump?> dumpOf)
        {
            seen = null;
            var (picked, from) = (dump, folder);
            Task.Run(() =>
            {
                NijiiroImport.Dump? found = null;
                string? problem = null;
                try
                {
                    found = dumpOf();
                }
                catch (Exception exception) // whatever an archive's reader throws: the file can't be used
                {
                    problem = exception.Message;
                    Console.Error.WriteLine($"The dump can't be read: {exception}");
                }
                answers.Enqueue(() =>
                {
                    if (picked != dump || from != folder)
                        return; // another was chosen since
                    if (found is null)
                    {
                        (dump, folder) = (null, null);
                        fail(Strings.T("import.failed", problem ?? Strings.T("import.no_data")));
                        return;
                    }
                    seen = found;
                    if (!found.Screens)
                    {
                        if (screens)
                            fail(Strings.T("import.songs_only"));
                        (screens, songs) = (false, true);
                    }
                });
            });
        }

        // This device's dump, or a paired PC's game.
        void otherSource()
        {
            pc?.Dispose();
            pc = pc is null ? new NijiiroFromPc() : null;
            if (pc is not null)
                menu.Push(connecting);
        }

        static string hex(byte[]? value) => value is null ? "" : Convert.ToHexString(value);

        // A key's row: the key there is, to be pasted or typed. (iOS asks the player before it hands over what was copied: only when they chose to paste.)
        void enter(OverlayTextField field, string name) => menu.Push(new OverlayPage(() => name,
            () =>
            [
                // The Switch has nothing to paste from; its keyboard edits the whole key over this page.
                .. SdlApplication.HasSystemKeyboard ? Array.Empty<OverlayRow>() : [new OverlayRow(Strings.T("import.paste"), Enter: () => paste(field))],
                new OverlayRow(Strings.T("import.type"), Enter: () =>
                {
                    if (SdlApplication.HasSystemKeyboard)
                    {
                        if (application.EditWithSystemKeyboard(field.Text, name, 64) is { } edited)
                            field.Set(edited);
                        return;
                    }
                    menu.Pop();
                    type(field, name);
                }),
                new OverlayRow(Strings.T("first_setup.import_back"), Enter: menu.Pop),
            ], Centred: true, Legend: false, Body: () => field.Text.Length == 0 ? [(Strings.T("import.no_key_yet"), OverlayMenu.White)]
                : field.Text.Length == 64 ? [.. KeyLines(field.Text).Select(static line => (line, OverlayMenu.Green))]
                : [.. KeyLines(field.Text).Select(static line => (line, OverlayMenu.Yellow)), ($"{field.Text.Length}/64", OverlayMenu.Yellow)]));

        void paste(OverlayTextField field)
        {
            if (CopiedKey(SdlApplication.GetClipboard()) is { } copied)
                field.Set(copied);
            else
                fail(Strings.T("import.nothing_copied"));
        }

        void type(OverlayTextField field, string name)
        {
            (typing, typed, before, keyboardUp) = (field, name, field.Text, false);
            if (field.Text.Length == 64)
                field.Set(""); // another key in its place
            application.TakeTypedText();
            application.StartTextInput();
        }

        void endTyping()
        {
            var field = typing!;
            typing = null;
            application.StopTextInput();
            if (field.Text.Length == 0)
                field.Set(before); // nothing typed: as it was
            else
                enter(field, typed); // the key typed, in full
        }

        string keyText(OverlayTextField field) => typing == field ? $"{field.Shown(typing: true)}"
            : field.Text.Length == 64 ? $"{{{Strings.T("import.set")}}}"
            : field.Text.Length > 0 ? $"{{{field.Text.Length}/64}}" : $"{{{Strings.T(seen?.Encrypted == true ? "import.needed" : "import.optional")}}}";

        void start()
        {
            if (pc is not null)
            {
                if (pc.Found is null)
                    fail(Strings.T("import.need_pc"));
                else if (!screens && !songs)
                    fail(Strings.T("import.need_part"));
                else
                    begin();
            }
            else if (phone ? dump is null : folder is null)
                fail(Strings.T("import.need_dump"));
            else if (seen is null)
                fail(Strings.T("import.looking"));
            else if (!screens && !songs)
                fail(Strings.T("import.need_part"));
            else if (key.Text.Length is not (0 or 64))
                fail(Strings.T("import.need_key", key.Text.Length));
            else if (songs && chartKey.Text.Length is not (0 or 64))
                fail(Strings.T("import.need_chart_key", chartKey.Text.Length));
            else if (seen.Encrypted == true && key.Text.Length == 0)
                fail(Strings.T("import.failed", Strings.T("import.no_key")));
            else if (seen.Encrypted == true && songs && chartKey.Text.Length == 0)
                fail(Strings.T("import.failed", Strings.T("import.no_chart_key")));
            else
                begin();
        }

        void begin()
        {
            (ended, report, stop) = (null, null, new CancellationTokenSource());
            var token = stop.Token;
            // ponytail: one folder for the dumps without screens, so a second such one replaces the first; one each if players add several.
            // (A PC's copy never goes into a dump the player put on an SD card.)
            var from = pc?.Found;
            var into = from is not null ? Path.Combine(place.Copies, phone ? "Nijiiro" : "Nijiiro from PC")
                : !phone ? folder! : seen!.Screens ? data : data + " (songs)";
            var keys = from?.Keys ?? NijiiroKeys.Parse(key.Text, chartKey.Text);
            var work = import = new NijiiroImport(into, from is null ? dump : null, keys, screens, songs,
                astc: phone && !application.Supports(TextureBlockFormat.Bc7) && application.Supports(TextureBlockFormat.Astc) && Bc7.ConvertsToAstc,
                from is null ? null : (from.Client, from.Game));
            menu.Push(progress);
            running = Task.Run(() =>
            {
                var (started, clock) = (DateTimeOffset.Now, Stopwatch.StartNew());
                Exception? problem = null;
                try
                {
                    work.Run(token);
                }
                catch (Exception exception)
                {
                    problem = exception;
                }
                answers.Enqueue(() =>
                {
                    var minutes = clock.Elapsed.ToString(@"m\:ss", CultureInfo.InvariantCulture);
                    if (problem is null)
                    {
                        filled = Filled(place.Settings, into, screens, songs, hex(keys.Datatable), hex(keys.Fumen));
                        ended = (screens || phone || from is not null ? Strings.T("import.done", work.Files, minutes) : Strings.T("import.added"), OverlayMenu.Green);
                        return;
                    }
                    if (problem is OperationCanceledException)
                    {
                        ended = (Strings.T("import.cancelled"), OverlayMenu.Yellow);
                        return;
                    }
                    Console.Error.WriteLine($"Import failed: {problem}");
                    ended = (Strings.T("import.failed", problem.Message), OverlayMenu.Red);
                    report = DeviceImport.WriteReport(string.Create(CultureInfo.InvariantCulture, $"""
                        Waddamburo {BuildInfo.Version} Nijiiro import, {started:yyyy-MM-dd HH:mm:ss zzz}, {minutes} min
                        Device: {Boot.DeviceName}, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}
                        Source: {(from is not null ? "a paired PC" : dump?.Name ?? "a folder")} ({from?.Game.Bytes ?? dump?.Size:N0} bytes); screens {screens}, songs {songs}; keys given: data {keys.Datatable is not null}, charts {keys.Fumen is not null}
                        Files in place: {work.Files:N0}

                        {problem}
                        """), started, into);
                });
            });
        }

        var confirm = new OverlayPage(() => Strings.T("service.import_nijiiro"), () =>
        [
            new OverlayRow(Strings.T("import.keep_going"), Enter: menu.Pop),
            new OverlayRow(Strings.T("import.cancel"), Enter: () => { stop?.Cancel(); menu.Pop(); }),
        ], Centred: true, Legend: false, Message: () => Strings.T("import.cancel_confirm"));
        // A phone has its own copy now; the player's file is only ever deleted by their own choice, and only after a whole import.
        void deleteDump()
        {
            menu.Pop();
            if (deleting || filled is null || dump?.Delete is not { } delete)
                return;
            (deleting, deleted) = (true, (Strings.T("import.deleting"), OverlayMenu.White));
            Task.Run(() =>
            {
                var gone = delete();
                answers.Enqueue(() => deleted = gone ? (Strings.T("import.deleted"), OverlayMenu.Green) : (Strings.T("import.not_deleted"), OverlayMenu.Yellow));
            });
        }
        var confirmDelete = new OverlayPage(() => Strings.T("service.import_nijiiro"), () =>
        [
            new OverlayRow(Strings.T("import.keep_dump"), Enter: menu.Pop),
            new OverlayRow(Strings.T("import.delete"), Enter: deleteDump, Colour: static () => OverlayMenu.Red),
        ], Centred: true, Legend: false, Message: () => Strings.T("import.delete_confirm", dump?.Name));
        bool cancelling() => ended is null && stop?.IsCancellationRequested == true;

        progress = new OverlayPage(() => Strings.T("service.import_nijiiro"), () => cancelling() ? [new OverlayRow("")]
            : ended is null ? [new OverlayRow(Strings.T("import.cancel"), Enter: () => menu.Push(confirm))]
            : filled is not null ? [
                new OverlayRow(Strings.T("import.play"), Enter: application.RequestQuit),
                .. !deleting && pc is null && dump is { Delete: not null } file
                    ? [new OverlayRow(Strings.T("import.delete") + (file.Size is { } size ? string.Create(CultureInfo.InvariantCulture, $" ({size / 1e9:0.0} GB)") : ""),
                        Enter: () => menu.Push(confirmDelete))] : Array.Empty<OverlayRow>(),
            ]
            : [
                new OverlayRow(Strings.T("first_setup.import_back"), Enter: menu.Pop),
                .. report is not null && Boot.OpenGameFiles is { } files ? [new OverlayRow(Strings.T("menu.game_files"), Enter: files)] : Array.Empty<OverlayRow>(),
            ],
            Centred: true, Legend: false,
            Back: () =>
            {
                if (ended is null && !cancelling())
                    menu.Push(confirm);
                else if (ended is not null && filled is null)
                    menu.Pop();
            },
            Body: () => ended is { } end
                ? [end, .. deleted is { } note ? new[] { note } : [], .. report is null ? [] : new[] { ("", OverlayMenu.White), (Strings.T("first_setup.import_report", report), OverlayMenu.White) }]
                : cancelling() ? [(Strings.T("import.cancelling"), OverlayMenu.Yellow)]
                : [.. (import?.Progress() ?? []).Select(static line => (line, OverlayMenu.White))],
            Footer: () => ended is null ? [(OverlayMenu.upper(Strings.T("import.keep_open")), OverlayMenu.Cyan)] : []);

        if (folder is not null)
            look(() => NijiiroImport.Look(folder));
        menu.Open(new OverlayPage(() => Strings.T("service.import_nijiiro"), () =>
        [
            .. place.Library is null ? [new OverlayRow(Strings.T("import.from"), 300, () => $"{{{Strings.T(pc is null ? "import.from.here" : "service.add_from_pc")}}}", 640,
                Enter: otherSource, Hint: Strings.T("import.from.hint"))] : Array.Empty<OverlayRow>(),
            pc is not null ? new OverlayRow(Strings.T("import.pc"), 300, () => $"{{{pc.Found?.Client.Device.Name ?? Strings.T("sync.looking")}}}", 640,
                Enter: () => { if (pc.Found is null) menu.Push(connecting); }) : new OverlayRow(Strings.T("import.dump"), 300, () => $"{{{(phone ? dump?.Name : Path.GetFileName(folder)) ?? Strings.T("import.choose")}}}", 640,
                Enter: () => { if (phone) pickArchive(source => { dump = source; look(() => NijiiroImport.Look(source)); }); else pickFolder(); },
                Hint: Strings.T(phone ? "import.dump.hint" : "import.dump.hint_pc")),
            // The keys near the top: a phone's keyboard covers the lower two thirds.
            .. pc is null && seen?.Encrypted != false ? [new OverlayRow(Strings.T("import.key"), 300, () => keyText(key), 640, Enter: () => enter(key, Strings.T("import.key")), Hint: Strings.T("import.key.hint"))]
                : Array.Empty<OverlayRow>(),
            .. pc is null && songs && seen?.Encrypted != false ? [new OverlayRow(Strings.T("import.chart_key"), 300, () => keyText(chartKey), 640, Enter: () => enter(chartKey, Strings.T("import.chart_key")), Hint: Strings.T("import.chart_key.hint"))]
                : Array.Empty<OverlayRow>(),
            // An older release has none that can run: its songs are all there is to take.
            .. pc is not null || seen?.Screens != false ? [new OverlayRow(Strings.T("import.screens"), 300, () => $"{{{Strings.T(screens ? "menu.yes" : "menu.no")}}}", 640,
                Enter: () => screens = !screens, Hint: Strings.T("import.screens.hint"))] : Array.Empty<OverlayRow>(),
            new OverlayRow(Strings.T("import.songs"), 300, () => $"{{{Strings.T(songs ? "menu.yes" : "menu.no")}}}", 640,
                Enter: () => songs = !songs, Hint: Strings.T("import.songs.hint")),
            new OverlayRow(Strings.T("import.start"), 300, Gap: true, Enter: start, Colour: static () => OverlayMenu.Green),
            new OverlayRow(Strings.T("first_setup.import_back"), 300, Enter: application.RequestQuit),
        ], Back: application.RequestQuit), home: true);

        application.Run(_ => menu.Frame(), keys =>
        {
            application.TakePointerEvents([]);
            while (answers.TryDequeue(out var answer))
                answer();
            if (pc?.Found is not null && ReferenceEquals(menu.Page, connecting))
                menu.Pop();
            while (SdlApplication.TryTakePickedFolder(out var picked))
            {
                folder = picked;
                look(() => NijiiroImport.Look(picked));
            }
            var presses = new SdlKeyboardSnapshot(keys.Presses.Select(static press => press.Key));
            if (typing is { } field)
            {
                menu.Tick(SdlKeyboardSnapshot.Empty, SdlKeyboardSnapshot.Empty, false, readPointer: false); // the blink only
                field.Edit(application.TakeTypedText(), presses);
                var hidden = keyboardUp && !application.ScreenKeyboardShown; // by the player
                keyboardUp |= application.ScreenKeyboardShown;
                if (hidden || field.Text.Length == 64 || presses.IsDown(SdlKeyboardKey.Enter) || presses.IsDown(SdlKeyboardKey.Escape)
                    || application.PointerEvents.Any(static input => input.Kind == Waddamburo.Lumen.Runtime.LumenPointerKind.Up)) // a tap anywhere
                    endTyping();
                return;
            }
            menu.Tick(presses, keys, presses.IsDown(SdlKeyboardKey.Escape));
        });
        stop?.Cancel();
        running?.Wait();
        stop?.Dispose();
        pc?.Dispose();
        return filled;
    }
}
