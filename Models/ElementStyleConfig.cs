using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskbarTimeline.Models;

[JsonConverter(typeof(TickAlignmentJsonConverter))]
public enum TickAlignment
{
    Center,
    Bottom,
    Top
}

[JsonConverter(typeof(IdleOverlapPriorityJsonConverter))]
public enum IdleOverlapPriority
{
    ActiveUpcomingPast,
    PastUpcomingActive
}

[JsonConverter(typeof(MonitorDisplayModeJsonConverter))]
public enum MonitorDisplayMode
{
    PrimaryOnly,
    AllMonitors
}

public sealed class TickAlignmentJsonConverter : JsonConverter<TickAlignment>
{
    public override TickAlignment Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string? val = reader.GetString()?.Trim().ToLowerInvariant();
            return val switch
            {
                "bottom" => TickAlignment.Bottom,
                "top" => TickAlignment.Top,
                _ => TickAlignment.Center
            };
        }
        return TickAlignment.Center;
    }

    public override void Write(Utf8JsonWriter writer, TickAlignment value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value switch
        {
            TickAlignment.Bottom => "bottom",
            TickAlignment.Top => "top",
            _ => "center"
        });
    }
}

public sealed class IdleOverlapPriorityJsonConverter : JsonConverter<IdleOverlapPriority>
{
    public override IdleOverlapPriority Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string? val = reader.GetString()?.Trim().ToLowerInvariant();
            return val switch
            {
                "past-upcoming-active" or "pastupcomingactive" => IdleOverlapPriority.PastUpcomingActive,
                _ => IdleOverlapPriority.ActiveUpcomingPast
            };
        }
        return IdleOverlapPriority.ActiveUpcomingPast;
    }

    public override void Write(Utf8JsonWriter writer, IdleOverlapPriority value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value switch
        {
            IdleOverlapPriority.PastUpcomingActive => "past-upcoming-active",
            _ => "active-upcoming-past"
        });
    }
}

public sealed class MonitorDisplayModeJsonConverter : JsonConverter<MonitorDisplayMode>
{
    public override MonitorDisplayMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            string? val = reader.GetString()?.Trim().ToLowerInvariant();
            return val switch
            {
                "all" or "allmonitors" or "all-monitors" => MonitorDisplayMode.AllMonitors,
                _ => MonitorDisplayMode.PrimaryOnly
            };
        }
        return MonitorDisplayMode.PrimaryOnly;
    }

    public override void Write(Utf8JsonWriter writer, MonitorDisplayMode value, JsonSerializerOptions options)
    {
        writer.WriteStringValue(value switch
        {
            MonitorDisplayMode.AllMonitors => "all",
            _ => "primary"
        });
    }
}
