using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.Extensions.Options;

namespace AnalyticDashboard.IntegrationTests.Import;

public sealed class ImportDiagnosticIndexTests
{
    [Fact]
    public async Task BudgetAndLifetime_ShouldFenceReadersAndReturnSlots()
    {
        var root = Directory.CreateTempSubdirectory("aperture-diag-");
        try
        {
            var storage = new LocalFileStorage(root.FullName);
            var clock = new Clock();
            using var registry = new ImportAnalysisRegistry(Options.Create(new ImportAnalysisOptions
                { Slots = 1, OwnerSlots = 1, IndexBytes = 1800, RetentionMinutes = 1 }), clock);
            var owner = Guid.NewGuid();
            var session = Guid.NewGuid();
            var id = Guid.NewGuid();
            var ctx = new ImportAnalysisContext();
            var expiry = clock.Now.UtcDateTime.AddHours(1);
            var ct = TestContext.Current.CancellationToken;
            var (entry, status) = await registry.BeginAsync(id, owner, session, 3, expiry, storage, ctx, ct);
            Assert.Equal(200, status);
            Assert.Equal("running", Status()!.State);
            var collision = await registry.BeginAsync(Guid.NewGuid(), owner, session, 3, expiry, storage, new(), ct);
            Assert.Equal(409, collision.Status);
            var unavailable = await registry.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 3,
                expiry, storage, new(), ct);
            Assert.Equal(429, unavailable.Status);
            for (var row = 1; row <= 200; row++)
            {
                ctx.Index!.Append(new DiagnosticRecord(row, 1, 2, 1,
                    [new("structure.MissingFields", 2)], Raw: new string('a', 100), Delimiter: ','));
            }
            Assert.False(await storage.TryDeleteOrphanedWorkspaceAsync(entry!.Workspace!.Id, ct));
            registry.Finish(entry, null, null);
            var done = Status()!;
            Assert.Equal("partial", done.State);
            Assert.True(done.ScanComplete);
            Assert.False(done.IndexComplete);
            Assert.InRange(done.IndexBytes, 1, 1800);
            var group = Assert.Single(done.Groups);
            Assert.Equal(200, group.Records);
            Assert.InRange(group.Available, 1, 199);
            var page = Assert.IsType<ImportAnalysisPage>(registry.Read(owner, session, id, 3, group.Code, 0, 100,
                null, null, out var ok));
            Assert.Equal(200, ok);
            Assert.Equal(group.Available, page.Rows.Length);
            Assert.False(page.IndexComplete);
            Assert.Null(page.NextStart);

            var newer = await registry.BeginAsync(Guid.NewGuid(), owner, session, 3, expiry, storage, new(), ct);
            Assert.Equal(200, newer.Status);
            Assert.Equal("stale", Status()!.State);
            Assert.True(registry.Cancel(owner, session, newer.Entry!.Id));
            Assert.True(registry.Cancellation(newer.Entry).IsCancellationRequested);
            registry.Finish(newer.Entry, null, "cancelled");
            clock.Now = clock.Now.AddMinutes(2);
            Assert.Null(Status());
            var next = await registry.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1,
                expiry, storage, new(), ct);
            Assert.Equal(200, next.Status);
            registry.Finish(next.Entry!, null, null);
            Assert.Single(storage.EnumerateWorkspaces());

            ImportAnalysisStatus? Status() => registry.Read(owner, session, id, 3, null, 0, 50, null, null,
                out _) as ImportAnalysisStatus;
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(',')]
    [InlineData('\t')]
    public async Task RepairedSource_ShouldMapFieldsPastFragmentsAndSkippedRecords(char delimiter)
    {
        var root = Directory.CreateTempSubdirectory("aperture-address-");
        try
        {
            var input = string.Join("\n", $"A{delimiter}B", "", $"1{delimiter}ok", $"x{delimiter}\"a{delimiter}b\"", "2");
            var path = Path.Combine(root.FullName, "input.csv");
            await File.WriteAllTextAsync(path, input, TestContext.Current.CancellationToken);
            var fragment = new CsvFragmentCorrection(input.IndexOf("ok", StringComparison.Ordinal), "ok", "longer");
            var plan = new DelimitedTextImportPlan(new(delimiter, CsvFileEncoding.Utf8, true, '"', '"', false),
                [new("A", "BIGINT"), new("B", "VARCHAR")], repairOptions: new(SkipBlankRecords: true),
                fragmentCorrections: [fragment]);
            var ct = TestContext.Current.CancellationToken;
            var working = await CsvFragmentRepairProcessor.ApplyAsync(new(path), root.FullName, [fragment], ct, true);
            using var index = new ImportDiagnosticIndex(root.FullName, 1 << 20);
            await DelimitedDiagnosticScan.RunAsync(working.Path, root.FullName, plan, new(), index, ct);
            var bad = Assert.IsType<DiagnosticRecord>(index.Find(4));
            Assert.Equal(3, bad.RowAfterApprovedSkips);
            var cell = Assert.IsType<DiagnosticCell>(DiagnosticRecordView.Read(bad, 2, 0, 1, index.Corrections));
            Assert.Equal($"a{delimiter}b", cell.Value);
            Assert.Equal(input.IndexOf('"'), cell.OriginalOffset);
            Assert.Equal(cell.OriginalOffset + 4, cell.WorkingOffset);
            Assert.Equal(new long[] { 4 }, index.Page("value.TypeMismatch", 0, 2));
            Assert.Equal(new long[] { 5 }, index.Page("structure.MissingFields", 0, 2));
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Theory]
    [InlineData(',')]
    [InlineData('\t')]
    public async Task RepairedRecords_ShouldPreserveStateBeforeRepair(char delimiter)
    {
        var root = Directory.CreateTempSubdirectory("aperture-repair-state-");

        try
        {
            var input = string.Join(
                "\n",
                $"A{delimiter}B",
                "bad",
                $"bad{delimiter}2{delimiter}{delimiter}",
                $"1{delimiter}2{delimiter}unexpected"
            );

            var path = Path.Combine(root.FullName, "input.csv");
            var ct = TestContext.Current.CancellationToken;

            await File.WriteAllTextAsync(path, input, ct);

            var plan = new DelimitedTextImportPlan(
                new(delimiter, CsvFileEncoding.Utf8, true, '"', '"', false),
                [new("A", "BIGINT"), new("B", "BIGINT")],
                repairOptions: new(
                    PadMissingTrailingFields: true,
                    TrimExtraEmptyTrailingFields: true
                ),
                manualCorrections:
                [
                    new(4, false, $"bad{delimiter}3")
                ]
            );

            using var index = new ImportDiagnosticIndex(
                root.FullName,
                1 << 20
            );

            await DelimitedDiagnosticScan.RunAsync(
                path,
                root.FullName,
                plan,
                new(),
                index,
                ct
            );

            var padded = Assert.IsType<DiagnosticRecord>(index.Find(2));

            Assert.Equal(1L, padded.RawFieldCount);
            Assert.Equal(2L, padded.ActualFields);

            var paddedCell = Assert.IsType<DiagnosticCell>(
                DiagnosticRecordView.Read(padded, 2, 0, 1, index.Corrections)
            );

            Assert.Equal("null", paddedCell.Kind);
            Assert.Equal("missing", paddedCell.BeforeRepairKind);
            Assert.Null(paddedCell.Value);
            Assert.True(paddedCell.IsCorrection);
            Assert.Null(paddedCell.OriginalOffset);

            var trimmed = Assert.IsType<DiagnosticRecord>(index.Find(3));

            Assert.Equal(4L, trimmed.RawFieldCount);
            Assert.Equal(2L, trimmed.ActualFields);

            Assert.Null(
                DiagnosticRecordView.Read(trimmed, 3, 0, 1, index.Corrections)
            );

            var replaced = Assert.IsType<DiagnosticRecord>(index.Find(4));

            Assert.Equal(3L, replaced.RawFieldCount);
            Assert.Equal(2L, replaced.ActualFields);

            var replacedCell = Assert.IsType<DiagnosticCell>(
                DiagnosticRecordView.Read(replaced, 1, 0, 1, index.Corrections)
            );

            Assert.Equal("bad", replacedCell.Value);
            Assert.Equal("1", replacedCell.BeforeRepairValue);
            Assert.Equal("value", replacedCell.BeforeRepairKind);
            Assert.True(replacedCell.IsCorrection);
            Assert.Null(replacedCell.OriginalOffset);

            var group = Assert.Single(index.Groups());

            Assert.Equal("value.TypeMismatch", group.Code);
            Assert.Equal(3L, group.Records);
            Assert.Equal(3L, group.Occurrences);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task Correction_ShouldMarkUnreadableIndexAsFailedAndReleaseWorkspace()
    {
        var root = Directory.CreateTempSubdirectory("aperture-diag-read-error-");
        try
        {
            var storage = new LocalFileStorage(root.FullName);
            var context = new ImportAnalysisContext();
            using var registry = new ImportAnalysisRegistry(Options.Create(new ImportAnalysisOptions()), TimeProvider.System);
            var owner = Guid.NewGuid();
            var session = Guid.NewGuid();
            var id = Guid.NewGuid();
            var (entry, _) = await registry.BeginAsync(id, owner, session, 3, DateTime.UtcNow.AddMinutes(2),
                storage, context, TestContext.Current.CancellationToken);
            var index = context.Index!;
            index.Bind(new DelimitedTextImportPlan(new(',', CsvFileEncoding.Utf8, true, '"', '"', false),
                [new("A", "BIGINT"), new("B", "VARCHAR")]));
            index.SourceSha256 = new string('A', 64);
            index.Append(new DiagnosticRecord(2, 1, 2, 2, [new("value.TypeMismatch", 1)], Raw: "bad,keep"));
            registry.Finish(entry!, null, null);
            index.Dispose();

            var request = new StructuredCorrection(3, index.SettingsKey!, Guid.NewGuid(), 2, new(1, "7"));
            Assert.Null(registry.PrepareEdit(entry!, request, out var status));
            Assert.Equal(503, status);
            var result = Assert.IsType<ImportAnalysisStatus>(
                registry.Read(owner, session, id, 3, null, 0, 50, null, null, out _));
            Assert.Equal("failed", result.State);
            Assert.Equal("diagnostic_index_unreadable", result.Failure);
            Assert.Empty(storage.EnumerateWorkspaces());
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public async Task CancelledAnalysis_ShouldRetainResourcesUntilReaderFinishes()
    {
        var root = Directory.CreateTempSubdirectory("aperture-diag-reader-");

        try
        {
            var storage = new LocalFileStorage(root.FullName);
            var clock = new Clock();

            using var registry = new ImportAnalysisRegistry(
                Options.Create(new ImportAnalysisOptions
                {
                    Slots = 1,
                    OwnerSlots = 1,
                    IndexBytes = 1 << 20,
                    RetentionMinutes = 10
                }),
                clock
            );

            var owner = Guid.NewGuid();
            var session = Guid.NewGuid();
            var id = Guid.NewGuid();
            var context = new ImportAnalysisContext();
            var expiry = clock.Now.UtcDateTime.AddHours(1);
            var ct = TestContext.Current.CancellationToken;

            var created = await registry.BeginAsync(
                id, owner, session, 3,
                expiry, storage, context, ct
            );

            Assert.Equal(200, created.Status);

            var entry = Assert.IsType<ImportAnalysisRegistry.Entry>(
                created.Entry
            );

            context.Index!.Append(
                new DiagnosticRecord(
                    1, 1, 2, 1,
                    [new("structure.MissingFields", 2)],
                    Raw: "value",
                    Delimiter: ','
                )
            );

            registry.Finish(entry, null, null);

            var index = Assert.IsType<ImportDiagnosticIndex>(
                registry.TryBeginRead(entry, 3, out var status)
            );

            Assert.Equal(200, status);

            try
            {
                Assert.True(registry.Cancel(owner, session, id));

                Assert.Null(
                    registry.Read(
                        owner, session, id, 3,
                        null, 0, 50, null, null,
                        out var readStatus
                    )
                );

                Assert.Equal(404, readStatus);

                // The active reader still owns a usable index.
                Assert.NotNull(index.Find(1));
                Assert.NotNull(entry.Index);

                // Resources still count against admission limits.
                var blocked = await registry.BeginAsync(
                    Guid.NewGuid(),
                    owner,
                    Guid.NewGuid(),
                    1,
                    expiry,
                    storage,
                    new(),
                    ct
                );

                Assert.Equal(429, blocked.Status);
            }
            finally
            {
                registry.EndRead(entry);
            }

            Assert.Null(entry.Index);
            Assert.Null(entry.Workspace);

            var next = await registry.BeginAsync(
                Guid.NewGuid(),
                owner,
                Guid.NewGuid(),
                1,
                expiry,
                storage,
                new(),
                ct
            );

            Assert.Equal(200, next.Status);

            registry.Finish(next.Entry!, null, null);
        }
        finally
        {
            root.Delete(true);
        }
    }

    [Fact]
    public void XlsxIndex_ShouldReadSelectedCellsAndRollbackOversizedRecords()
    {
        var root = Directory.CreateTempSubdirectory("aperture-diag-cells-");

        try
        {
            using var index = new ImportDiagnosticIndex(
                root.FullName,
                4096
            );

            index.Append(
                new DiagnosticRecord(
                    Row: 1,
                    FirstColumn: 4,
                    Width: 5,
                    ActualFields: null,
                    Issues: [new("value.TypeMismatch", 7)],
                    Sheet: "Sheet1",
                    Cells:
                    [
                        new(4, "value", "First"),
                        new(5, "null", null),
                        new(7, "value", "Invalid"),
                        new(8, "emptyText", "")
                    ]
                )
            );

            var all = Assert.IsType<DiagnosticRecord>(index.Find(1));

            Assert.Equal(4, all.Cells!.Length);

            var single = Assert.IsType<DiagnosticRecord>(
                index.Find(1, column: 7)
            );

            var cell = Assert.Single(single.Cells!);

            Assert.Equal(7, cell.Column);
            Assert.Equal("Invalid", cell.Value);

            var page = Assert.IsType<DiagnosticRecord>(
                index.Find(1, start: 1, count: 3)
            );

            Assert.Equal(
                new[] { 5, 7 },
                page.Cells!.Select(c => c.Column).ToArray()
            );

            // An absent worksheet cell remains distinguishable from NULL.
            var missing = Assert.IsType<DiagnosticRecord>(
                index.Find(1, column: 6)
            );

            Assert.Empty(missing.Cells!);

            var projected = Assert.IsType<DiagnosticCell>(
                DiagnosticRecordView.Read(
                    missing, 6, 0, 1, index.Corrections
                )
            );

            Assert.Equal("missing", projected.Kind);

            // A partially written record must be rolled back.
            var previousBytes = index.Bytes;

            index.Append(
                new DiagnosticRecord(
                    Row: 2,
                    FirstColumn: 4,
                    Width: 5,
                    ActualFields: null,
                    Issues: [new("value.TypeMismatch", 7)],
                    Sheet: "Sheet1",
                    Cells:
                    [
                        new(4, "value", "Small value"),
                        new(7, "value", new string('x', 8192))
                    ]
                )
            );

            Assert.True(index.BudgetExceeded);
            Assert.Equal(previousBytes, index.Bytes);

            Assert.Null(index.Find(2));
            Assert.NotNull(index.Find(1, column: 7));

            var group = Assert.Single(index.Groups());

            Assert.Equal(2L, group.Records);
            Assert.Equal(1L, group.Available);

            Assert.Equal(
                new long[] { 1 },
                index.Page("value.TypeMismatch", 0, 100)
            );
        }
        finally
        {
            root.Delete(true);
        }
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}

