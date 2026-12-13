namespace WoD.Sdk.Beta.Be.Observability.Tracing;

/// <summary>Configures <c>AddOpenTelemetryTracing</c>.</summary>
public sealed class TracingOptions
{
    /// <summary>Gets the request paths ASP.NET Core instrumentation skips, each with everything beneath it; probes would otherwise fill the trace store. Default <c>/health</c>.</summary>
    public IList<string> ExcludedPaths { get; } = ["/health"];
}
