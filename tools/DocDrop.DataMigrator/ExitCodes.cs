namespace DocDrop.DataMigrator;

/// <summary>The deployment workflow and Aspire treat anything but <see cref="Success"/> as a failed migration.</summary>
internal static class ExitCodes
{
    public const int Success = 0;
    public const int Failed = 1;
    public const int InvalidConfiguration = 2;
    public const int Cancelled = 3;
}
