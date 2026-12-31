using AnalyticDashboard.Application.Datasets.ImportSessions;
using AnalyticDashboard.Domain.ValueObjects;
using AnalyticDashboard.Infrastructure.Services.Import;
using AnalyticDashboard.Infrastructure.Storage;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

internal static class DiagnosticIndexProbe
{
    internal static async Task RunAsync(LocalFileStorage storage, Guid session, CancellationToken ct)
    {
        var registry = new ImportAnalysisRegistry(Options.Create(new ImportAnalysisOptions()), TimeProvider.System);
        var context = new ImportAnalysisContext();
        var (entry, _) = await registry.BeginAsync(Guid.NewGuid(), Guid.NewGuid(), session, 1,
            DateTime.UtcNow.AddMinutes(2), storage, context, ct);
        var source = $"datasets/{session:N}/source.csv";
        using var data = new MemoryStream("A,B\n1\nx,2\n"u8.ToArray());
        await storage.SaveAsync(source, data, ct);
        using var services = new ServiceCollection().BuildServiceProvider();
        var importer = new DuckDbCsvImporter(storage, NullLogger<DuckDbCsvImporter>.Instance,
            Options.Create(new ImportJobOptions()), TimeProvider.System);
        var validator = new DuckDbCsvImportValidator(storage, importer, NullLogger<DuckDbCsvImportValidator>.Instance,
            services.GetRequiredService<IServiceScopeFactory>(), analysis: context);
        var plan = new DelimitedTextImportPlan(new(',', CsvFileEncoding.Utf8, true, '"', '"', false),
            [new("A", "BIGINT"), new("B", "BIGINT")]);
        try
        {
            await validator.ValidateAsync(source, plan, ct);
            throw new InvalidOperationException("The intentionally invalid source passed validation.");
        }
        catch (CsvStructuralValidationException)
        {
            registry.Finish(entry!, null, null);
        }
        Console.WriteLine("indexed");
        // Parent kills this process while the finished analysis still owns its workspace.
        await Console.In.ReadLineAsync(ct);
        GC.KeepAlive(registry);
        registry.Dispose();
    }
}

