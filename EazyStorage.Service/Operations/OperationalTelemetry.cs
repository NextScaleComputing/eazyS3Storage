using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace EazyStorage.Service.Operations;

public static class OperationalTelemetry
{
    public const string ActivitySourceName = "EazyStorage.Operations";
    public const string MeterName = "EazyStorage.Operations";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
    private static readonly Meter Meter = new(MeterName);

    public static readonly Histogram<double> OperationDurationMilliseconds =
        Meter.CreateHistogram<double>("eazystorage.operation.duration", "ms", "Operational action duration.");
}
