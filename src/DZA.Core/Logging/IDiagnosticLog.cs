namespace DZA.Core.Logging;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warning = 2,
    Error = 3,
}

/// <summary>Structured diagnostic log. Never logs file names, search queries or window titles.</summary>
public interface IDiagnosticLog
{
    void Write(LogLevel level, string component, string message, Exception? exception = null,
        IReadOnlyDictionary<string, object?>? fields = null);
}

public static class DiagnosticLogExtensions
{
    public static void Debug(this IDiagnosticLog log, string component, string message,
        IReadOnlyDictionary<string, object?>? fields = null) =>
        log.Write(LogLevel.Debug, component, message, null, fields);

    public static void Info(this IDiagnosticLog log, string component, string message,
        IReadOnlyDictionary<string, object?>? fields = null) =>
        log.Write(LogLevel.Info, component, message, null, fields);

    public static void Warn(this IDiagnosticLog log, string component, string message,
        Exception? exception = null, IReadOnlyDictionary<string, object?>? fields = null) =>
        log.Write(LogLevel.Warning, component, message, exception, fields);

    public static void Error(this IDiagnosticLog log, string component, string message,
        Exception? exception = null, IReadOnlyDictionary<string, object?>? fields = null) =>
        log.Write(LogLevel.Error, component, message, exception, fields);
}

public sealed class NullDiagnosticLog : IDiagnosticLog
{
    public static readonly NullDiagnosticLog Instance = new();

    public void Write(LogLevel level, string component, string message, Exception? exception = null,
        IReadOnlyDictionary<string, object?>? fields = null)
    {
    }
}
