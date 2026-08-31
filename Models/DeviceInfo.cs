using System.Text.Json.Serialization;

namespace BambuMonitor.Models;

public class DeviceInfo
{
    [JsonPropertyName("dev_id")]
    public string DeviceId { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("dev_product_name")]
    public string? ProductName { get; set; }

    [JsonPropertyName("dev_model_name")]
    public string? ModelName { get; set; }

    [JsonPropertyName("online")]
    public bool Online { get; set; }

    [JsonPropertyName("print_status")]
    public string? PrintStatus { get; set; }

    public string DisplayModel => ProductName ?? ModelName ?? "-";
}
