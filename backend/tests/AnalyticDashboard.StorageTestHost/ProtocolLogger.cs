using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.Extensions.Logging;

sealed class ProtocolLogger : ILogger<LocalFileStorage>
{
    private readonly string _gate;

    public ProtocolLogger(string gate)
    {
        _gate = gate;
    }

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        var message = formatter(state, exception);
        if (message.EndsWith("lock is busy.", StringComparison.Ordinal))
        {
            Console.WriteLine("blocked");
        }
        else if (message.EndsWith(_gate == "persisted" ? "closure persisted." : "lock acquired.", StringComparison.Ordinal)
            && _gate != "none")
        {
            Console.WriteLine("locked");
            if (Console.ReadLine() != "continue")
            {
                throw new InvalidOperationException("The test process did not receive its lock barrier command.");
            }
        }
    }
}
