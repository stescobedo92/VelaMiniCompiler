using System.Text.Json.Serialization;
using Vela.Backend.Portable;

internal sealed record AvrTimingReport(
    RealtimeAnalysis Analysis,
    string Device = "ATmega2560",
    int ClockHz = AvrFirmware.ClockHz,
    int PeriodCycles = AvrFirmware.PeriodCycles,
    int SampleToOutputCycles = AvrFirmware.SampleToOutputCycles,
    bool HardwareVerified = false);

internal sealed record GuestTimingReport(
    int PeriodCounts, int ExpandedNodes, int MaxCallDepth, int NodeLimit, int DepthLimit, bool WcetVerified = false);

[JsonSerializable(typeof(AppManifest))]
[JsonSerializable(typeof(AvrTimingReport))]
[JsonSerializable(typeof(GuestTimingReport))]
internal sealed partial class PlatformJsonContext : JsonSerializerContext;
