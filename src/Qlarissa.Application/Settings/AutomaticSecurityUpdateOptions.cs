namespace Qlarissa.Application.Settings;

public sealed class AutomaticSecurityUpdateOptions
{
    public const string SectionName = "AutomaticSecurityUpdates";

    /// <summary>A non-REGULAR market state observed within this window prevents an exchange from being treated as always-open.</summary>
    public static readonly TimeSpan NonRegularLookback = TimeSpan.FromDays(5);

    /// <summary>Master switch for the background workers (the update logic itself stays available to manual updates).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Evaluation interval for always-open exchanges. Evaluation slots are aligned to UTC (counted from a fixed UTC epoch) and shifted by
    /// <see cref="AlwaysOpenExchangeSecurityUpdateDelay"/>, e.g. 1h + 5min evaluates at HH:05 UTC.
    /// </summary>
    public TimeSpan AlwaysOpenExchangeSecurityUpdateInterval { get; set; } = TimeSpan.FromHours(1);

    public TimeSpan AlwaysOpenExchangeSecurityUpdateDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>How often the outbox is polled for pending exchange transitions.</summary>
    public TimeSpan OutboxPollInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>Securities loaded per batch while working through an exchange.</summary>
    public int BatchSize { get; set; } = 50;

    public TimeSpan RetryInitialDelay { get; set; } = TimeSpan.FromSeconds(5);

    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>Absolute http(s) URL whose reachability (any HTTP response) is taken as proof of upstream connectivity.</summary>
    public string ConnectivityProbeUrl { get; set; } = "https://query1.finance.yahoo.com/";

    public TimeSpan ConnectivityProbeTimeout { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>Delay between probes while offline (grows up to <see cref="RetryMaxDelay"/>).</summary>
    public TimeSpan ConnectivityRecheckInterval { get; set; } = TimeSpan.FromSeconds(10);

    public IEnumerable<string> GetErrors()
    {
        if (AlwaysOpenExchangeSecurityUpdateInterval <= TimeSpan.Zero || AlwaysOpenExchangeSecurityUpdateInterval >= TimeSpan.FromDays(1))
            yield return "AlwaysOpenExchangeSecurityUpdateInterval must be greater than zero and shorter than 24 hours.";
        if (AlwaysOpenExchangeSecurityUpdateDelay < TimeSpan.Zero || AlwaysOpenExchangeSecurityUpdateDelay >= AlwaysOpenExchangeSecurityUpdateInterval)
            yield return "AlwaysOpenExchangeSecurityUpdateDelay must not be negative and must be shorter than the interval.";
        if (OutboxPollInterval <= TimeSpan.Zero || OutboxPollInterval > TimeSpan.FromHours(1))
            yield return "OutboxPollInterval must be greater than zero and at most one hour.";
        if (BatchSize is < 1 or > 1000)
            yield return "BatchSize must be between 1 and 1000.";
        if (RetryInitialDelay <= TimeSpan.Zero || RetryMaxDelay < RetryInitialDelay)
            yield return "RetryInitialDelay must be greater than zero and RetryMaxDelay must not be shorter.";
        if (!Uri.TryCreate(ConnectivityProbeUrl, UriKind.Absolute, out var url) || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            yield return "ConnectivityProbeUrl must be an absolute http(s) URL.";
        if (ConnectivityProbeTimeout <= TimeSpan.Zero || ConnectivityProbeTimeout > TimeSpan.FromMinutes(1))
            yield return "ConnectivityProbeTimeout must be greater than zero and at most one minute.";
        if (ConnectivityRecheckInterval <= TimeSpan.Zero)
            yield return "ConnectivityRecheckInterval must be greater than zero.";
    }
}
