using System.Text.Json.Serialization;

namespace BambuMonitor.Models;

public class PrinterStatus
{
    [JsonPropertyName("print")]
    public PrintData? Print { get; set; }

    [JsonPropertyName("dev_model_name")]
    public string? DeviceModelName { get; set; }

    [JsonPropertyName("dev_product_name")]
    public string? DeviceProductName { get; set; }
}

public class PrintData
{
    [JsonPropertyName("gcode_state")]
    public string? GcodeState { get; set; }

    [JsonPropertyName("subtask_name")]
    public string? SubtaskName { get; set; }

    [JsonPropertyName("mc_percent")]
    public int? McPercent { get; set; }

    [JsonPropertyName("mc_remaining_time")]
    public int? McRemainingTime { get; set; }

    [JsonPropertyName("layer_num")]
    public int? LayerNum { get; set; }

    [JsonPropertyName("total_layer_num")]
    public int? TotalLayerNum { get; set; }

    [JsonPropertyName("nozzle_temper")]
    public double? NozzleTemper { get; set; }

    [JsonPropertyName("nozzle_target_temper")]
    public double? NozzleTargetTemper { get; set; }

    [JsonPropertyName("bed_temper")]
    public double? BedTemper { get; set; }

    [JsonPropertyName("bed_target_temper")]
    public double? BedTargetTemper { get; set; }

    [JsonPropertyName("chamber_temper")]
    public double? ChamberTemper { get; set; }

    [JsonPropertyName("cooling_fan_speed")]
    public string? CoolingFanSpeed { get; set; }

    [JsonPropertyName("big_fan1_speed")]
    public string? BigFan1Speed { get; set; }

    [JsonPropertyName("big_fan2_speed")]
    public string? BigFan2Speed { get; set; }

    [JsonPropertyName("heatbreak_fan_speed")]
    public string? HeatbreakFanSpeed { get; set; }

    [JsonPropertyName("wifi_signal")]
    public string? WifiSignal { get; set; }

    [JsonPropertyName("speed_lvl")]
    public int? SpeedLvl { get; set; }

    [JsonPropertyName("spd_lvl")]
    public int? SpdLvl { get; set; }

    [JsonPropertyName("sdcard")]
    public bool? SdCard { get; set; }

    [JsonPropertyName("ams")]
    public AmsData? Ams { get; set; }

    [JsonPropertyName("lights_report")]
    public List<LightReport>? LightsReport { get; set; }
}

public class AmsData
{
    [JsonPropertyName("ams")]
    public List<AmsUnit>? AmsUnits { get; set; }
}

public class AmsUnit
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("humidity")]
    public string? Humidity { get; set; }

    [JsonPropertyName("temp")]
    public string? Temp { get; set; }

    [JsonPropertyName("tray")]
    public List<AmsTray>? Trays { get; set; }
}

public class AmsTray
{
    [JsonPropertyName("id")]
    public int Id { get; set; }

    [JsonPropertyName("tray_type")]
    public string? TrayType { get; set; }

    [JsonPropertyName("tray_color")]
    public string? TrayColor { get; set; }
}

public class LightReport
{
    [JsonPropertyName("node")]
    public string? Node { get; set; }

    [JsonPropertyName("mode")]
    public string? Mode { get; set; }
}
