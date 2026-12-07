using Serilog.Core;
using Serilog.Events;
using Serilog.Formatting.Display;

namespace DSPicoRA.Companion.Shared.Logging;

/// <summary>The app's log lines as text, as they are written: for the Logs page, a console and the tests.</summary>
public interface ILogFeed
{
    /// <summary>Raised for each log line ("HH:mm:ss.fff message", an exception on the lines after it), on the thread
    /// that logged it: UIs must dispatch.</summary>
    event Action<LogEventLevel, string>? LineWritten;
}

/// <summary>The Serilog sink behind <see cref="ILogFeed"/>: every <c>ILogger</c> of the app ends up here.</summary>
public sealed class LogFeed : ILogFeed, ILogEventSink
{
    private static readonly MessageTemplateTextFormatter Format =
        new("{Timestamp:HH:mm:ss.fff} {Message:lj}{NewLine}{Exception}");

    public event Action<LogEventLevel, string>? LineWritten;

    public void Emit(LogEvent logEvent)
    {
        var handlers = LineWritten;
        if (handlers == null)
            return;
        using var text = new StringWriter();
        Format.Format(logEvent, text);
        handlers(logEvent.Level, text.ToString().TrimEnd());
    }
}
