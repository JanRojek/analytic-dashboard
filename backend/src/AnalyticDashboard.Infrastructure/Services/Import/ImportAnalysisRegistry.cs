using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace AnalyticDashboard.Infrastructure.Services.Import;

public sealed class ImportAnalysisRegistry(IOptions<ImportAnalysisOptions> options, TimeProvider clock)
    : BackgroundService
{
    private readonly Dictionary<(Guid Session, Guid Analysis), Entry> _entries = [];
    private readonly object _gate = new();
    private bool _stopping;

    public sealed class Entry : IDisposable
    {
        internal readonly CancellationTokenSource Stop = new();
        internal readonly object ReadGate = new();
        internal bool ReadInProgress;
        internal Guid Owner, Session, Id;
        internal long Revision;
        internal string? Settings;
        internal DateTime Until;
        internal string State = "running";
        internal long? Validated;
        internal bool Discard;
        internal Entry? Previous;
        internal string? Error;
        internal LocalFileStorage.Workspace? Workspace;
        internal ImportDiagnosticIndex? Index;

        internal Entry() { }

        internal void ReleaseFiles()
        {
            if (ReadInProgress)
            {
                return;
            }

            Index?.Dispose();
            Index = null;

            Workspace?.Dispose();
            Workspace = null;
        }

        public void Dispose()
        {
            ReleaseFiles();
            Stop.Dispose();
        }
    }

    private int ReadAccessStatus(Entry entry, long revision)
    {
        if (!_entries.TryGetValue((entry.Session, entry.Id), out var current)
            || !ReferenceEquals(current, entry)
            || entry.Discard
            || entry.Until <= clock.GetUtcNow().UtcDateTime)
        {
            return 404;
        }

        return (entry.Validated ?? entry.Revision) != revision
               || entry.State is not ("complete" or "partial")
            ? 409
            : 200;
    }

    internal ImportDiagnosticIndex? TryBeginRead(
        Entry entry,
        long revision,
        out int status)
    {
        lock (_gate)
        {
            status = ReadAccessStatus(entry, revision);

            if (status != 200)
            {
                return null;
            }

            if (entry.ReadInProgress)
            {
                status = 429;
                return null;
            }

            entry.ReadInProgress = true;

            return entry.Index!;
        }
    }

    internal void EndRead(Entry entry)
    {
        lock (_gate)
        {
            entry.ReadInProgress = false;

            if (entry.Discard
                || entry.Until <= clock.GetUtcNow().UtcDateTime)
            {
                Remove(entry);
            }
            else if (entry.State is "stale" or "failed")
            {
                entry.ReleaseFiles();
            }
        }
    }

    public async Task<(Entry? Entry, int Status)> BeginAsync(Guid id, Guid owner, Guid session, long revision,
        DateTime expiry, LocalFileStorage storage, ImportAnalysisContext context, CancellationToken ct,
        Entry? previous = null)
    {
        var entry = new Entry
        {
            Id = id, Owner = owner, Session = session, Revision = revision, Until = expiry
        };
        lock (_gate)
        {
            if (_stopping)
            {
                entry.Dispose();
                return (null, 503);
            }
            Reap();
            if (_entries.ContainsKey((session, id)) || _entries.Values.Any(e => e.Session == session && e.State == "running"))
            {
                entry.Dispose();
                return (null, 409);
            }
            if (previous is not null && ReadAccessStatus(previous, revision) != 200)
            {
                entry.Dispose();
                return (null, 409);
            }
            var active = _entries.Values
                .Where(e => e.State != "stale" || e.ReadInProgress)
                .ToArray();

            var older = active
                .Where(e => e.Session == session)
                .ToArray();

            // Keep the previous analysis available for retry while the edit is uncommitted,
            // provided both workspaces fit the configured admission limits.
            if (previous is not null && active.Length < options.Value.Slots
                && active.Count(e => e.Owner == owner) < options.Value.OwnerSlots)
            {
                entry.Previous = previous;
                older = older.Where(e => !ReferenceEquals(e, previous)).ToArray();
            }

            var replaceable = older.Count(e => !e.ReadInProgress);

            if (active.Length - replaceable >= options.Value.Slots
                || active.Count(e => e.Owner == owner) - replaceable >= options.Value.OwnerSlots)
            {
                entry.Dispose();
                return (null, 429);
            }
            foreach (var old in older)
            {
                old.State = "stale";
                old.ReleaseFiles();
            }
            var tombstones = _entries.Values
                .Where(e => e.State == "stale" && !e.ReadInProgress)
                .OrderBy(e => e.Until)
                .ToArray();
            foreach (var old in tombstones.Take(Math.Max(0, tombstones.Length - options.Value.Slots)))
            {
                Remove(old);
            }
            _entries.Add((session, id), entry);
        }
        try
        {
            entry.Workspace = await storage.CreateWorkspaceAsync(ct);
            entry.Index = new ImportDiagnosticIndex(entry.Workspace.Directory.FullName, options.Value.IndexBytes);
            context.Index = entry.Index;
            return (entry, 200);
        }
        catch
        {
            lock (_gate) { Remove(entry); }
            throw;
        }
    }

    public CancellationToken Cancellation(Entry entry) => entry.Stop.Token;

    public (Entry? Entry, int Status) Resolve(Guid owner, Guid session, Guid id, long revision, string? settings)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue((session, id), out var entry) || entry.Owner != owner)
                return (null, 404);

            var status = ReadAccessStatus(entry, revision);
            if (status != 200)
                return (null, status);
            if (settings is null || entry.Settings != settings)
                return (null, 409);

            return (entry, 200);
        }
    }

    public StructuredEdit? PrepareEdit(Entry entry, StructuredCorrection request, out int status)
    {
        lock (entry.ReadGate)
        {
            var index = TryBeginRead(entry, request.ExpectedRevision, out status);
            if (index is null)
                return null;
            try
            {
                return StructuredCorrectionBuilder.Build(index, request);
            }
            catch (Exception exception) when (IsIndexFailure(exception))
            {
                status = FailRead(entry, request.ExpectedRevision);
                return null;
            }
            finally
            {
                EndRead(entry);
            }
        }
    }

    public void Finish(Entry entry, long? revision, string? error, long? draftRevision = null)
    {
        lock (_gate)
        {
            if (_stopping || entry.Discard)
            {
                Remove(entry);
                return;
            }
            if (draftRevision.HasValue && entry.Previous is { } previous && !previous.Discard)
            {
                previous.State = "stale";
                previous.ReleaseFiles();
            }
            entry.Previous = null;
            entry.Revision = draftRevision ?? entry.Revision;
            entry.Validated = revision;
            entry.Error = error;
            entry.Settings = entry.Index?.SettingsKey;
            if (error is not null)
            {
                entry.ReleaseFiles();
            }
            entry.State = error is not null ? "failed"
                : entry.Index is { UncertainBoundaries: true } or { BudgetExceeded: true } ? "partial" : "complete";
            var deadline = clock.GetUtcNow().UtcDateTime.AddMinutes(options.Value.RetentionMinutes);
            if (deadline < entry.Until)
            {
                entry.Until = deadline;
            }
        }
    }

    public object? Read(
        Guid owner,
        Guid session,
        Guid id,
        long revision,
        string? group,
        int start,
        int count,
        long? row,
        int? column,
        out int status)
    {
        Entry entry;

        lock (_gate)
        {
            status = 404;

            if (!_entries.TryGetValue((session, id), out var found)
                || found.Owner != owner
                || found.Discard
                || found.Until <= clock.GetUtcNow().UtcDateTime)
            {
                return null;
            }

            entry = found;

            var state = (entry.Validated ?? entry.Revision) != revision
                ? "stale"
                : entry.State;

            var readable = state is "complete" or "partial";

            if (group is null && row is null)
            {
                status = 200;

                return new ImportAnalysisStatus(
                    id,
                    entry.Revision,
                    state == "complete" ? entry.Validated : null,
                    entry.Settings,
                    state,
                    readable && !entry.Index!.UncertainBoundaries,
                    readable && !entry.Index!.BudgetExceeded,
                    readable ? entry.Index!.Bytes : 0,
                    readable ? entry.Index!.Groups() : [],
                    entry.Error,
                    readable ? entry.Index!.LastCertifiedRow : null,
                    readable ? entry.Index!.BoundaryOffset : null
                );
            }

            if (!readable)
            {
                status = 409;
                return null;
            }
        }

        lock (entry.ReadGate)
        {
            var index = TryBeginRead(entry, revision, out status);

            if (index is null)
            {
                return null;
            }

            try
            {
                object? result = null;

                if (row is { } number)
                {
                    var record = index.Find(number, column, start, count);

                    if (record is not null)
                    {
                        result = DiagnosticRecordView.Read(
                            record,
                            column,
                            start,
                            count,
                            index.Corrections
                        );
                    }
                }
                else
                {
                    var rows = index.Page(group!, start, count);

                    if (rows is not null)
                    {
                        var counts = index.Groups()
                            .Single(g => g.Code == group);

                        var following = (long)start + rows.Length;

                        result = new ImportAnalysisPage(
                            id,
                            group!,
                            counts.Occurrences,
                            counts.Records,
                            counts.Available,
                            !index.UncertainBoundaries,
                            !index.BudgetExceeded,
                            rows,
                            following < counts.Available
                                ? checked((int)following)
                                : null
                        );
                    }
                }

                lock (_gate)
                {
                    status = ReadAccessStatus(entry, revision);

                    if (status != 200)
                    {
                        return null;
                    }

                    status = result is null ? 404 : 200;

                    return result;
                }
            }
            catch (Exception exception) when (IsIndexFailure(exception))
            {
                status = FailRead(entry, revision);
                return null;
            }
            finally
            {
                EndRead(entry);
            }
        }
    }

    private static bool IsIndexFailure(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException
            or ObjectDisposedException or System.Text.Json.JsonException;

    private int FailRead(Entry entry, long revision)
    {
        lock (_gate)
        {
            var status = ReadAccessStatus(entry, revision);
            if (status != 200)
                return status;

            entry.Error = "diagnostic_index_unreadable";
            entry.State = "failed";
            return 503;
        }
    }

    public void CancelSession(Guid owner, Guid session)
    {
        lock (_gate)
        {
            foreach (var entry in _entries.Values.Where(e => e.Owner == owner && e.Session == session).ToArray())
            {
                if (entry.State == "running")
                {
                    entry.Discard = true;
                    entry.Stop.Cancel();
                }
                else
                {
                    Remove(entry);
                }
            }
        }
    }

    public bool Cancel(Guid owner, Guid session, Guid id)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue((session, id), out var entry)
                || entry.Owner != owner
                || entry.Discard)
            {
                return false;
            }
            if (entry.State == "running")
                entry.Stop.Cancel();
            else
                Remove(entry);
            return true;
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30), clock);
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            lock (_gate) { Reap(); }
        }
    }

    private void Reap()
    {
        foreach (var entry in _entries.Values.Where(e => e.Until <= clock.GetUtcNow().UtcDateTime).ToArray())
        {
            if (entry.State == "running")
                entry.Stop.Cancel();
            else
                Remove(entry);
        }
    }

    private void Remove(Entry entry)
    {
        if (entry.ReadInProgress)
        {
            entry.Discard = true;
            entry.State = "stale";
            return;
        }

        _entries.Remove((entry.Session, entry.Id));

        entry.Dispose();
    }

    public override void Dispose()
    {
        lock (_gate)
        {
            _stopping = true;
            foreach (var entry in _entries.Values.ToArray())
            {
                if (entry.State == "running")
                    entry.Stop.Cancel();
                else
                    Remove(entry);
            }
        }
        base.Dispose();
    }
}
