using System.Diagnostics;
using System.Globalization;
using Waddamburo.App.Home;
using Waddamburo.Game.Flow;
using Waddamburo.Platform.Sdl;
using Waddamburo.Platform.Sdl.Media;
using Waddamburo.Platform.Sdl.Rendering;
using Waddamburo.Providers.Stock;

namespace Waddamburo.App.Frontends;

/// <summary>
/// The import's own screen, before the game: what it needs (the dump, the player's vgmstream, the keys, the songs or not),
/// then how it goes, then whether everything is there. The settings with it, or null when it was closed without.
/// </summary>
internal static class NijiiroImportScreen
{
    private const string VgmstreamName = "vgmstream-wasm.zip";

    public static ArcadeSettings? Run(ImportPlace place)
    {
        var (application, fonts) = SetupScreen.OpenWindow();
        using var window = application;
        using var menu = new OverlayMenu(application, fonts.Service);
        var phone = place.Into is not null;
        var data = Path.Combine(place.Into ?? "", "Nijiiro");
        ImportSource? dump = null;
        string? folder = null;
        var songs = false;
        var key = new OverlayTextField(64, static c => char.IsAsciiHexDigit(c) ? c : null);
        var chartKey = new OverlayTextField(64, static c => char.IsAsciiHexDigit(c) ? c : null);
        key.Set(place.Settings.NijiiroDatatableKey);
        chartKey.Set(place.Settings.NijiiroFumenKey);
        OverlayTextField? typing = null;

        NijiiroImport? import = null;
        Task? running = null;
        CancellationTokenSource? stop = null;
        (string Text, RenderColor Colour)? ended = null;
        string? report = null;
        ArcadeSettings? filled = null;
        OverlayPage progress = null!;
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

        void takeVgmstream(ImportSource source)
        {
            try
            {
                Directory.CreateDirectory(place.GameFolder);
                var target = Path.Combine(place.GameFolder, VgmstreamName);
                using (var from = source.Open())
                using (var to = File.Create(target + ".part"))
                    from.CopyTo(to);
                File.Move(target + ".part", target, overwrite: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                fail(exception.Message);
            }
        }

        // The key as it was copied, if the clipboard holds one; else typed.
        void enter(OverlayTextField field)
        {
            if (SdlApplication.GetClipboard().Trim() is { Length: 64 } copied && copied.All(char.IsAsciiHexDigit) && !copied.Equals(field.Text, StringComparison.OrdinalIgnoreCase))
            {
                field.Set(copied);
                return;
            }
            typing = field;
            application.TakeTypedText();
            application.StartTextInput();
        }

        string keyText(OverlayTextField field) => typing == field ? $"{field.Shown(typing: true)}"
            : field.Text.Length == 64 ? $"{{{Strings.T("import.set")}}}"
            : field.Text.Length > 0 ? $"{{{field.Text.Length}/64}}" : $"{{{Strings.T("import.optional")}}}";

        void start()
        {
            if (phone ? dump is null : folder is null)
                fail(Strings.T("import.need_dump"));
            else if (!Vgmstream.IsInstalled)
                fail(Strings.T("library.no_vgmstream"));
            else if (key.Text.Length is not (0 or 64))
                fail(Strings.T("import.need_key", key.Text.Length));
            else if (songs && chartKey.Text.Length is not (0 or 64))
                fail(Strings.T("import.need_chart_key", chartKey.Text.Length));
            else
                begin();
        }

        void begin()
        {
            (ended, report, stop) = (null, null, new CancellationTokenSource());
            var token = stop.Token;
            var work = import = new NijiiroImport(phone ? data : folder!, dump, NijiiroKeys.Parse(key.Text, chartKey.Text), songs,
                astc: phone && !application.Supports(TextureBlockFormat.Bc7) && application.Supports(TextureBlockFormat.Astc) && Bc7.ConvertsToAstc);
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
                        var into = phone ? data : folder!;
                        filled = place.Settings with
                        {
                            Frontend = FrontendKind.Nijiiro, NijiiroSongs = songs,
                            NijiiroDatatableKey = key.Text, NijiiroFumenKey = chartKey.Text,
                            NijiiroFolder = ArcadeSettings.JoinFolders([into, .. ArcadeSettings.Folders(place.Settings.NijiiroFolder).Where(other => other != into)]),
                        };
                        ended = (Strings.T("import.done", work.Files, minutes), OverlayMenu.Green);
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
                        Source: {dump?.Name ?? "a folder"} ({dump?.Size:N0} bytes); songs {songs}; keys given: data {key.Text.Length == 64}, charts {chartKey.Text.Length == 64}
                        Files in place: {work.Files:N0}

                        {problem}
                        """), started, data);
                });
            });
        }

        var confirm = new OverlayPage(() => Strings.T("service.import_nijiiro"), () =>
        [
            new OverlayRow(Strings.T("import.keep_going"), Enter: menu.Pop),
            new OverlayRow(Strings.T("import.cancel"), Enter: () => { stop?.Cancel(); menu.Pop(); }),
        ], Centred: true, Legend: false, Message: () => Strings.T("import.cancel_confirm"));
        bool cancelling() => ended is null && stop?.IsCancellationRequested == true;

        progress = new OverlayPage(() => Strings.T("service.import_nijiiro"), () => cancelling() ? [new OverlayRow("")]
            : ended is null ? [new OverlayRow(Strings.T("import.cancel"), Enter: () => menu.Push(confirm))]
            : filled is not null ? [new OverlayRow(Strings.T("import.play"), Enter: application.RequestQuit)]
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
                ? [end, .. report is null ? [] : new[] { ("", OverlayMenu.White), (Strings.T("first_setup.import_report", report), OverlayMenu.White) }]
                : cancelling() ? [(Strings.T("import.cancelling"), OverlayMenu.Yellow)]
                : [.. (import?.Progress() ?? []).Select(static line => (line, OverlayMenu.White))],
            Footer: () => ended is null ? [(OverlayMenu.upper(Strings.T("import.keep_open")), OverlayMenu.Cyan)] : []);

        menu.Open(new OverlayPage(() => Strings.T("service.import_nijiiro"), () =>
        [
            new OverlayRow(Strings.T("import.dump"), 300, () => $"{{{(phone ? dump?.Name : Path.GetFileName(folder)) ?? Strings.T("import.choose")}}}", 640,
                Enter: () => { if (phone) pickArchive(source => dump = source); else application.PickFolder(folder); },
                Hint: Strings.T(phone ? "import.dump.hint" : "import.dump.hint_pc")),
            // The keys near the top: a phone's keyboard covers the lower two thirds.
            new OverlayRow(Strings.T("import.key"), 300, () => keyText(key), 640, Enter: () => enter(key), Hint: Strings.T("import.key.hint")),
            .. songs ? [new OverlayRow(Strings.T("import.chart_key"), 300, () => keyText(chartKey), 640, Enter: () => enter(chartKey), Hint: Strings.T("import.chart_key.hint"))]
                : Array.Empty<OverlayRow>(),
            new OverlayRow(Strings.T("import.vgmstream"), 300, () => $"{{{Strings.T(Vgmstream.IsInstalled ? "import.found" : "import.choose")}}}", 640,
                Enter: () => pickArchive(takeVgmstream), Hint: Strings.T("import.vgmstream.hint")),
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
            while (SdlApplication.TryTakePickedFolder(out var picked))
                folder = picked;
            var presses = new SdlKeyboardSnapshot(keys.Presses.Select(static press => press.Key));
            if (typing is { } field)
            {
                menu.Tick(SdlKeyboardSnapshot.Empty, SdlKeyboardSnapshot.Empty, false); // the blink only
                field.Edit(application.TakeTypedText(), presses);
                if (presses.IsDown(SdlKeyboardKey.Enter) || presses.IsDown(SdlKeyboardKey.Escape))
                {
                    typing = null;
                    application.StopTextInput();
                }
                return;
            }
            menu.Tick(presses, keys, presses.IsDown(SdlKeyboardKey.Escape));
        });
        stop?.Cancel();
        running?.Wait();
        stop?.Dispose();
        return filled;
    }
}
