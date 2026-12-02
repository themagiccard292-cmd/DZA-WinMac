using System.Text.Json;

namespace DZA.Core.Logging;

/// <summary>
/// JSON-lines log with size-based rotation. Writes are synchronous and rare (lifecycle events
/// only) so there is no background thread and no polling. Logging must never throw.
/// </summary>
public sealed class FileDiagnosticLog : IDiagnosticLog
{
    private readonly string _directory;
    private readonly string _baseName;
    private readonly long _maxBytes;
    private readonly int _keepFiles;
    private readonly LogLevel _minimum;
    private readonly Lock _gate = new();
    private readonly Func<DateTimeOffset> _clock;

    public FileDiagnosticLog(string directory, string baseName, LogLevel minimum = LogLevel.Info,
        long maxBytes = 1_000_000, int keepFiles = 5, Func<DateTimeOffset>? clock = null)
    {
        _directory = directory;
        _baseName = baseName;
        _minimum = minimum;
        _maxBytes = maxBytes;
        _keepFiles = Math.Max(1, keepFiles);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string CurrentFile => Path.Combine(_directory, _baseName + ".log");

    public void Write(LogLevel level, string component, string message, Exception? exception = null,
        IReadOnlyDictionary<string, object?>? fields = null)
    {
        if (level < _minimum)
        {
            return;
        }

        try
        {
            var record = new Dictionary<string, object?>
            {
                ["t"] = _clock().ToString("O"),
                ["lvl"] = level.ToString(),
                ["pid"] = Environment.ProcessId,
                ["c"] = component,
                ["msg"] = message,
            };
            if (fields is not null)
            {
                foreach (var (k, v) in fields)
                {
                    record[k] = v;
                }
            }
            if (exception is not null)
            {
                record["ex"] = exception.GetType().FullName;
                record["exMsg"] = exception.Message;
                record["exStack"] = exception.StackTrace;
            }

            var line = JsonSerializer.Serialize(record) + Environment.NewLine;

            lock (_gate)
            {
                Directory.CreateDirectory(_directory);
                RotateIfNeeded(line.Length);
                File.AppendAllText(CurrentFile, line);
            }
        }
        catch
        {
            // Logging must never take the application down.
        }
    }

    private void RotateIfNeeded(int incoming)
    {
        var current = new FileInfo(CurrentFile);
        if (!current.Exists || current.Length + incoming <= _maxBytes)
        {
            return;
        }

        var oldest = Path.Combine(_directory, $"{_baseName}.{_keepFiles - 1}.log");
        if (File.Exists(oldest))
        {
            File.Delete(oldest);
        }
        for (var i = _keepFiles - 2; i >= 1; i--)
        {
            var from = Path.Combine(_directory, $"{_baseName}.{i}.log");
            if (File.Exists(from))
            {
                File.Move(from, Path.Combine(_directory, $"{_baseName}.{i + 1}.log"), overwrite: true);
            }
        }
        File.Move(CurrentFile, Path.Combine(_directory, $"{_baseName}.1.log"), overwrite: true);
    }
}
