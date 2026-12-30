using System.Diagnostics;

namespace Waddamburo.App.Frontends;

/// <summary>How far an import is: files done and left, and the time left at the pace of the last minutes, by their number and sizes.</summary>
internal sealed class ImportProgress
{
    // Long enough to even out a stretch of the archive with nothing in it for us.
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(3), Enough = TimeSpan.FromSeconds(15);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, long> _sizes = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _done = new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<(long At, long Done)> _pace = new();
    private long _workDone, _work;

    // Making a file takes about as long as writing this much more of it (an SD card: 45 a second, 15 MB a second). By bytes alone
    // the 16,000 charts of 1 KB made 39 hours of a copy's rest.
    private const long PerFile = 256 << 10;

    private static long work(long size) => size == 0 ? 0 : size + PerFile;

    /// <summary>Files in all.</summary>
    public int Total { get { lock (_lock) return _sizes.Count; } }

    /// <summary>Files done, or found done.</summary>
    public int Done { get { lock (_lock) return _done.Count; } }

    /// <summary>Bytes to do in all.</summary>
    public long Cost { get { lock (_lock) return _sizes.Values.Sum(); } }

    /// <summary>A file there is to do; one an earlier import left done costs nothing.</summary>
    public void Expect(string path, long size)
    {
        lock (_lock)
        {
            _work += work(size) - work(_sizes.GetValueOrDefault(path));
            _sizes[path] = size;
        }
    }

    public void Finish(string path)
    {
        lock (_lock)
            if (_sizes.TryGetValue(path, out var size) && _done.Add(path)) // (an update writes a file again)
                _workDone += work(size);
    }

    /// <summary>The time left at <paramref name="now"/> (a <see cref="Stopwatch"/> timestamp); null: too early to say.</summary>
    public TimeSpan? Left(long now)
    {
        lock (_lock)
        {
            if (_pace.Count == 0 || Stopwatch.GetElapsedTime(_pace.Last().At, now) >= TimeSpan.FromSeconds(1))
                _pace.Enqueue((now, _workDone));
            while (_pace.Count > 2 && Stopwatch.GetElapsedTime(_pace.Peek().At, now) > Window)
                _pace.Dequeue();
            var (at, before) = _pace.Peek();
            var elapsed = Stopwatch.GetElapsedTime(at, now);
            return elapsed < Enough || _workDone <= before ? null : elapsed * ((_work - _workDone) / (double)(_workDone - before));
        }
    }
}
