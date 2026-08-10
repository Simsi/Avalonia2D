#if !BROWSER
using System.Text;

namespace Avalonia2D.Core.Diagnostics;

/// <summary>
/// Bounded asynchronous JSONL file sink. Producer threads only copy one immutable log entry into a ring buffer;
/// formatting, filesystem writes and periodic flushes happen on a dedicated background thread. When saturated,
/// the oldest queued entry is dropped rather than blocking the simulation/render hot path.
/// </summary>
public sealed class FileEngineLogSink2D : IEngineLogSink2D, IDisposable
{
    private readonly object _gate = new();
    private readonly EngineLogEntry2D[] _queue;
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _worker;
    private readonly StreamWriter _writer;
    private int _read;
    private int _write;
    private int _count;
    private long _droppedEntries;
    private bool _stopping;
    private bool _disposed;
    private Exception? _workerFailure;

    public FileEngineLogSink2D(string path, int queueCapacity = 4096)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("Path cannot be null or whitespace.", nameof(path));
        if (queueCapacity is < 64 or > 1_048_576) throw new ArgumentOutOfRangeException(nameof(queueCapacity));
        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        _writer = new StreamWriter(new FileStream(fullPath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite, 64 * 1024, FileOptions.SequentialScan), new UTF8Encoding(false))
        {
            AutoFlush = false
        };
        _queue = new EngineLogEntry2D[queueCapacity];
        _worker = new Thread(DrainLoop)
        {
            IsBackground = true,
            Name = "Avalonia2D JSONL logger"
        };
        _worker.Start();
    }

    public int QueueCapacity => _queue.Length;
    public long DroppedEntries => Interlocked.Read(ref _droppedEntries);
    public Exception? WorkerFailure => Volatile.Read(ref _workerFailure);

    public void Write(in EngineLogEntry2D entry)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_count == _queue.Length)
            {
                _read = (_read + 1) % _queue.Length;
                _count--;
                Interlocked.Increment(ref _droppedEntries);
            }
            _queue[_write] = entry;
            _write = (_write + 1) % _queue.Length;
            _count++;
        }
        _signal.Set();
    }

    private void DrainLoop()
    {
        try
        {
            var batch = new EngineLogEntry2D[Math.Min(256, _queue.Length)];
            while (true)
            {
                _signal.WaitOne(250);
                while (true)
                {
                    int count;
                    lock (_gate)
                    {
                        count = Math.Min(_count, batch.Length);
                        for (var index = 0; index < count; index++)
                        {
                            batch[index] = _queue[_read];
                            _queue[_read] = default;
                            _read = (_read + 1) % _queue.Length;
                        }
                        _count -= count;
                    }
                    if (count == 0) break;
                    for (var index = 0; index < count; index++) _writer.WriteLine(EngineLogJsonFormatter2D.Format(batch[index]));
                    _writer.Flush();
                }
                lock (_gate) if (_stopping && _count == 0) break;
            }
            _writer.Flush();
        }
        catch (Exception exception)
        {
            // Logging must never terminate the process from an unobserved background-thread exception.
            // The failure remains queryable so support bundles can report that file persistence degraded.
            Volatile.Write(ref _workerFailure, exception);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _stopping = true;
        }
        _signal.Set();
        _worker.Join();
        _writer.Dispose();
        _signal.Dispose();
    }
}
#endif
