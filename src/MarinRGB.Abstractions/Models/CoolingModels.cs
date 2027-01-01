namespace MarinRGB.Abstractions.Models;

public sealed record CurvePoint(double TempC, double DutyPercent);

public sealed record TemperatureSensorInfo(
    string SensorId,
    string DisplayName,
    string Group,
    double CurrentTempC,
    bool IsVirtual = false);

public sealed record FanChannelInfo(
    string ControlId,
    string HardwareName,
    string ChipName,
    int? CurrentRpm,
    double? CurrentDutyPercent,
    bool SupportsControl,
    double RecommendedMinFloorPercent = 20.0);

public sealed record TelemetrySnapshot(
    DateTimeOffset TimestampUtc,
    IReadOnlyDictionary<string, double> TemperaturesC,
    IReadOnlyDictionary<string, double> LoadsPercent,
    IReadOnlyDictionary<string, int> FanRpms,
    IReadOnlyDictionary<string, double> FanDutiesPercent,
    IReadOnlyList<TemperatureSensorInfo> TemperatureSensors,
    IReadOnlyList<FanChannelInfo> FanChannels,
    bool IsAvailable,
    string? StatusMessage = null)
{
    public static TelemetrySnapshot Empty(string? status = null) => new(
        DateTimeOffset.UtcNow,
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase),
        Array.Empty<TemperatureSensorInfo>(),
        Array.Empty<FanChannelInfo>(),
        false,
        status);
}

public sealed class FanCurveConfig
{
    public string ControlId { get; set; } = string.Empty;
    public string HardwareName { get; set; } = string.Empty;
    public string? Alias { get; set; }
    public bool Enabled { get; set; } = true;
    public FanControlMode Mode { get; set; } = FanControlMode.Curve;
    public string SensorId { get; set; } = "virtual:max-cpu-gpu";
    public double FixedDutyPercent { get; set; } = 50.0;
    public double HysteresisC { get; set; } = 2.0;
    public double StepUpPercentPerSec { get; set; } = 8.0;
    public double StepDownPercentPerSec { get; set; } = 4.0;
    public double MinSafetyFloorPercent { get; set; } = 20.0;
    public List<CurvePoint> Points { get; set; } =
    [
        new(30, 30),
        new(50, 45),
        new(65, 65),
        new(78, 85),
        new(88, 100)
    ];

    public FanCurveConfig Clone() => new()
    {
        ControlId = ControlId,
        HardwareName = HardwareName,
        Alias = Alias,
        Enabled = Enabled,
        Mode = Mode,
        SensorId = SensorId,
        FixedDutyPercent = FixedDutyPercent,
        HysteresisC = HysteresisC,
        StepUpPercentPerSec = StepUpPercentPerSec,
        StepDownPercentPerSec = StepDownPercentPerSec,
        MinSafetyFloorPercent = MinSafetyFloorPercent,
        Points = new List<CurvePoint>(Points)
    };
}
