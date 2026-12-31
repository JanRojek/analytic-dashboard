sealed class GatedCopyStream : MemoryStream
{
    public GatedCopyStream() : base("complete artifact"u8.ToArray())
    {
    }

    public override async Task CopyToAsync(
        Stream destination,
        int bufferSize,
        CancellationToken cancellationToken)
    {
        await destination.WriteAsync("complete "u8.ToArray(), cancellationToken);
        Console.WriteLine("copying");
        if (await Console.In.ReadLineAsync(cancellationToken) != "continue")
        {
            throw new InvalidOperationException("The test process did not receive its copy barrier command.");
        }
        await destination.WriteAsync("artifact"u8.ToArray(), cancellationToken);
    }
}
