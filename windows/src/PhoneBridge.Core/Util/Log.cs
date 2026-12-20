namespace PhoneBridge.Core.Util;

public enum LogLevel { Debug, Info, Warn, Error }

public interface ILog
{
    void Write(LogLevel level, string message, Exception? exception = null);
}

public static class LogExtensions
{
    public static void Debug(this ILog log, string message) => log.Write(LogLevel.Debug, message);
    public static void Info(this ILog log, string message) => log.Write(LogLevel.Info, message);
    public static void Warn(this ILog log, string message, Exception? e = null) => log.Write(LogLevel.Warn, message, e);
    public static void Error(this ILog log, string message, Exception? e = null) => log.Write(LogLevel.Error, message, e);
}

public sealed class NullLog : ILog
{
    public static readonly NullLog Instance = new();
    public void Write(LogLevel level, string message, Exception? exception = null) { }
}

public sealed class ConsoleLog(string prefix = "") : ILog
{
    private static readonly object Gate = new();

    public void Write(LogLevel level, string message, Exception? exception = null)
    {
        lock (Gate)
        {
            Console.WriteLine($"{DateTime.Now:HH:mm:ss.fff} {level,-5} {prefix}{message}{(exception is null ? "" : " :: " + exception)}");
        }
    }
}
