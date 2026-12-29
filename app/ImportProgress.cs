using System.Diagnostics;

namespace Waddamburo.App.Frontends;

/// <summary>
/// How far an import's conversions are: files done and left, those running, and the time left at the pace of the last
/// minutes. A file counts by its cost (<see cref="Expect"/>), so big songs and small pictures share one estimate.
/// </summary>
internal sealed class ImportProgress
{
    /// <summary>A file being converted.</summary>
    public sealed class File(string path, double cost)
    {
        public string Path { get; } = path;
        public string Name { get; } = System.IO.Path.GetFileNameWithoutExtension(path);
        public double Cost { get; } = cost;

        /// <summary>How much of it is done (0 to 1).</summary>
        public double Share { get => Volatile.Read(ref _share); set => Volatile.Write(ref _share, value); }

        private double _share;
    }

    // Long enough to even out a stretch of the archive with nothing to convert.
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(3), Enough = TimeSpan.FromSeconds(15);

    private readonly Lock _lock = new();
    private readonly Dictionary<string, double> _costs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<File> _running = [];
    private readonly Queue<(long At, double Done)> _pace = new();
    private double _cost, _costDone;
    private int _done;

    /// <summary>Files to convert in all.</summary>
    public int Total { get { lock (_lock) return _costs.Count; } }

    /// <summary>Files converted, or found converted.</summary>
    public int Done { get { lock (_lock) return _done; } }

    /// <summary>The files being converted, the longest running first.</summary>
    public IReadOnlyList<File> Running { get { lock (_lock) return [.. _running]; } }

    /// <summary>A file there is to convert.</summary>
    public void Expect(string path, double cost)
    {
        lock (_lock)
        {
            _cost += cost - _costs.GetValueOrDefault(path);
            _costs[path] = cost;
        }
    }

    /// <summary>An earlier import converted it: it costs nothing, and says nothing about the pace.</summary>
    public void Skip(string path)
    {
        lock (_lock)
            if (_costs.TryGetValue(path, out var cost))
            {
                _cost -= cost;
                _costs[path] = 0;
            }
    }

    public File Start(string path)
    {
        lock (_lock)
        {
            var file = new File(path, _costs.GetValueOrDefault(path));
            _running.Add(file);
            return file;
        }
    }

    public void Finish(File file)
    {
        lock (_lock)
        {
            _running.Remove(file);
            _costDone += file.Cost;
            _done++;
        }
    }

    /// <summary>The time left at <paramref name="now"/> (a <see cref="Stopwatch"/> timestamp); null: too early to say.</summary>
    public TimeSpan? Left(long now)
    {
        lock (_lock)
        {
            var done = _costDone + _running.Sum(static file => file.Cost * file.Share);
            if (_pace.Count == 0 || Stopwatch.GetElapsedTime(_pace.Last().At, now) >= TimeSpan.FromSeconds(1))
                _pace.Enqueue((now, done));
            while (_pace.Count > 2 && Stopwatch.GetElapsedTime(_pace.Peek().At, now) > Window)
                _pace.Dequeue();
            var (since, before) = _pace.Peek();
            var elapsed = Stopwatch.GetElapsedTime(since, now);
            return elapsed < Enough || done <= before ? null : elapsed * (Math.Max(0, _cost - done) / (done - before));
        }
    }
}
