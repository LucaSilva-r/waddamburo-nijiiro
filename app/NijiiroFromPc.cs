using System.Net.Sockets;
using Waddamburo.App.Home;
using Waddamburo.Platform.Sdl.Rendering;
using Waddamburo.Providers.Stock;

namespace Waddamburo.App.Frontends;

/// <summary>
/// Looks for a paired PC with a whole Nijiiro to copy, again every few seconds until one answers; meanwhile a PC can pair with
/// the code it shows. The keys come with what is found, so there is nothing to type.
/// </summary>
internal sealed class NijiiroFromPc : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly PairingListener? _pairing;
    private volatile string _said = Strings.T("sync.looking");
    private volatile Copy? _found;

    /// <summary>The game on a PC, and the keys that open it.</summary>
    public sealed record Copy(SyncClient Client, RemoteLibrary Game, NijiiroKeys Keys);

    public NijiiroFromPc()
    {
        try { _pairing = new PairingListener(Boot.DeviceName); }
        catch (SocketException exception) { Console.Error.WriteLine($"No pairing here: {exception.Message}"); } // the PCs paired already still answer
        _ = Task.Run(search);
    }

    /// <summary>What was found; null: nothing yet.</summary>
    public Copy? Found => _found;

    /// <summary>How the search goes, and how to pair while it finds nothing.</summary>
    public (string Text, RenderColor Colour)[] Lines() =>
    [
        (_said, OverlayMenu.Cyan),
        .. _pairing is { LockedOut: false } pairing
            ? [(Strings.T("sync.pair_here.how", pairing.Name), OverlayMenu.White), (pairing.Code, OverlayMenu.Yellow)]
            : _pairing is null ? [] : new[] { (Strings.T("transfer.receive.locked"), OverlayMenu.Red) },
    ];

    private async Task search()
    {
        var token = _stop.Token;
        try
        {
            while (true)
            {
                try
                {
                    var servers = await SyncClient.FindAsync(TimeSpan.FromSeconds(1.5), token).ConfigureAwait(false);
                    foreach (var server in servers)
                        if (await server.NijiiroAsync(token).ConfigureAwait(false) is { } game)
                        {
                            _found = new Copy(server, game, await server.KeysAsync(game, token).ConfigureAwait(false));
                            _pairing?.Dispose();
                            return;
                        }
                    _said = servers.Count > 0 ? Strings.T("import.pc_without", servers[0].Device.Name)
                        : Strings.T(SyncWire.Addresses().Count == 0 ? "transfer.receive.offline"
                            : SyncWire.Paired().Any(static device => device.Serves) ? "sync.not_found" : "import.pc_unpaired");
                }
                catch (Exception exception) when (!token.IsCancellationRequested) // whatever it is: said here, or the page waits for ever
                {
                    Console.Error.WriteLine($"No Nijiiro from a PC: {exception}");
                    _said = Strings.T("transfer.failed", exception.Message);
                }
                await Task.Delay(2000, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _pairing?.Dispose(); // its port is free for the next one
    }
}
