namespace KeelMatrix.MailDelta;

/// <summary>Bounds one observation. The session copies and validates these settings at construction.</summary>
public sealed class MailDeltaOptions
{
    /// <summary>Gets or sets the maximum message count (1 through 10000, default 10000).</summary>
    public int MaxTrackedMessages { get; set; } = 10000;

    /// <summary>Gets or sets the maximum number of UIDs requested per FETCH (1 through 500, default 200).</summary>
    public int FetchBatchSize { get; set; } = 200;

    /// <summary>Gets or sets the maximum number of whole observations (1 through 2, default 2).</summary>
    public int MaxAttempts { get; set; } = 2;

    /// <summary>Gets or sets the maximum number of normalized keywords per UID (1 through 64, default 64).</summary>
    public int MaxKeywordsPerMessage { get; set; } = 64;

    /// <summary>Gets or sets the maximum byte length of one ASCII keyword (1 through 256, default 256).</summary>
    public int MaxKeywordUtf8Bytes { get; set; } = 256;

    /// <summary>Gets or sets the maximum total keyword byte length across accepted messages (1 through 1048576, default 1048576).</summary>
    public int MaxTotalKeywordUtf8Bytes { get; set; } = 1048576;

    /// <summary>Gets or sets the deadline for the entire operation, from one millisecond to five minutes (default 30 seconds).</summary>
    public TimeSpan OperationTimeout { get; set; } = TimeSpan.FromSeconds(30);

    internal MailDeltaOptions Snapshot()
    {
        var copy = (MailDeltaOptions)MemberwiseClone();
        Check(copy.MaxTrackedMessages, 10000, nameof(MaxTrackedMessages));
        Check(copy.FetchBatchSize, 500, nameof(FetchBatchSize));
        Check(copy.MaxAttempts, 2, nameof(MaxAttempts));
        Check(copy.MaxKeywordsPerMessage, 64, nameof(MaxKeywordsPerMessage));
        Check(copy.MaxKeywordUtf8Bytes, 256, nameof(MaxKeywordUtf8Bytes));
        Check(copy.MaxTotalKeywordUtf8Bytes, 1048576, nameof(MaxTotalKeywordUtf8Bytes));
        if (copy.OperationTimeout < TimeSpan.FromMilliseconds(1) || copy.OperationTimeout > TimeSpan.FromMinutes(5))
            throw new ArgumentOutOfRangeException(nameof(OperationTimeout));
        return copy;
    }

    private static void Check(int value, int max, string parameter)
    {
        if (value < 1 || value > max) throw new ArgumentOutOfRangeException(parameter);
    }
}
