namespace TaskbarTimeline.Models;

public sealed class CalendarSourceConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    public bool IsEnabled { get; set; } = true;
    public string? CustomUpcomingColorHex { get; set; }

    public void Normalize()
    {
        if (string.IsNullOrWhiteSpace(Id))
        {
            Id = Guid.NewGuid().ToString("N");
        }

        Name = Name?.Trim() ?? string.Empty;
        Url = NormalizeUrl(Url);
        if (string.IsNullOrWhiteSpace(CustomUpcomingColorHex))
        {
            CustomUpcomingColorHex = null;
        }
        else if (!AppConfig.IsValidHexColor(CustomUpcomingColorHex))
        {
            CustomUpcomingColorHex = null;
        }
        else
        {
            CustomUpcomingColorHex = CustomUpcomingColorHex.Trim().ToUpperInvariant();
        }
    }

    public static string NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return string.Empty;
        }

        string trimmed = url.Trim();
        if (trimmed.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
        {
            return "https://" + trimmed["webcals://".Length..];
        }

        if (trimmed.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase))
        {
            return "https://" + trimmed["webcal://".Length..];
        }

        return trimmed;
    }

    public CalendarSourceConfig Clone() => new()
    {
        Id = Id,
        Name = Name,
        Url = Url,
        IsEnabled = IsEnabled,
        CustomUpcomingColorHex = CustomUpcomingColorHex
    };
}
