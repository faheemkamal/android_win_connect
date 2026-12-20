using System.Diagnostics;
using System.Text;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.Infrastructure;

/// <summary>Writes logs\phonebridge.log, rolling over at 2 MB and keeping three old files.</summary>
public sealed class FileLog : ILog
{
    private const long MaxBytes = 2 * 1024 * 1024;
    private readonly object _gate = new();
    private readonly string _path;

    public FileLog(string directory)
    {
        _path = Path.Combine(directory, "phonebridge.log");
    }

    public string FilePath => _path;

    public void Write(LogLevel level, string message, Exception? exception = null)
    {
        var line = new StringBuilder()
            .Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"))
            .Append(' ').Append(level.ToString().ToUpperInvariant().PadRight(5))
            .Append(' ').Append(message);
        if (exception is not null) line.Append(" :: ").Append(exception);
        string text = line.ToString();
        Debug.WriteLine(text);
        lock (_gate)
        {
            try
            {
                Roll();
                File.AppendAllText(_path, text + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException)
            {
                // Logging must never take the app down.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private void Roll()
    {
        var info = new FileInfo(_path);
        if (!info.Exists || info.Length < MaxBytes) return;
        for (int i = 3; i >= 1; i--)
        {
            string older = $"{_path}.{i}";
            string newer = i == 1 ? _path : $"{_path}.{i - 1}";
            if (File.Exists(older)) File.Delete(older);
            if (File.Exists(newer)) File.Move(newer, older);
        }
    }
}
