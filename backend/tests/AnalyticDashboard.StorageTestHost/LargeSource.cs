sealed class LargeSource : MemoryStream
{
    public override async Task CopyToAsync(
        Stream destination,
        int bufferSize,
        CancellationToken cancellationToken)
    {
        var buffer = new byte[81920];
        for (long remaining = 1L << 30; remaining > 0; remaining -= buffer.Length)
        {
            await destination.WriteAsync(buffer.AsMemory(0, (int)Math.Min(remaining, buffer.Length)), cancellationToken);
        }
    }
}
