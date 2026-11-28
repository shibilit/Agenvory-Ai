using System.Text.Json;
using System.Text.Json.Serialization;
using Agenvory.Application.Interfaces;

namespace Agenvory.Infrastructure.Progress;

/// <summary>
/// The wire format shared by the publisher and the listener, and the PostgreSQL channel
/// they meet on.
/// </summary>
/// <remarks>
/// One type, so the two halves cannot drift apart: a publisher writing a field the
/// listener does not read is a bug that only shows up at runtime, in a different
/// process, as a dashboard that silently stops updating.
/// </remarks>
internal static class RunProgressChannel
{
    /// <summary>
    /// The <c>NOTIFY</c> channel name. A PostgreSQL identifier, not a configuration
    /// value: both ends of this are in this solution, and a mismatched name would be a
    /// deployment that appears to work and reports nothing.
    /// </summary>
    public const string Name = "agenvory_run_progress";

    /// <summary>
    /// How much of <see cref="RunProgress.Detail"/> survives into the payload.
    /// </summary>
    /// <remarks>
    /// A <c>NOTIFY</c> payload is capped at 8000 bytes by PostgreSQL, and exceeding it
    /// raises an error rather than truncating. Detail is the only unbounded field — a
    /// task description or a failure reason — so it is cut here, well under the limit,
    /// where the cut is visible and deliberate.
    /// </remarks>
    public const int MaxDetailCharacters = 1_000;

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        // The stage travels as its name. A number would make a payload captured from a
        // log unreadable, and reordering the enum would silently reinterpret old ones.
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(RunProgress progress)
    {
        var detail = progress.Detail;

        if (detail is { Length: > MaxDetailCharacters })
        {
            detail = detail[..MaxDetailCharacters] + "…";
        }

        return JsonSerializer.Serialize(
            progress with { Detail = detail, At = progress.OccurredAt }, Json);
    }

    /// <summary>
    /// Reads a payload back, or null if it cannot be read.
    /// </summary>
    /// <remarks>
    /// Null rather than an exception. The payload arrives from outside this process, and
    /// one unreadable message must not take down the listener that would have delivered
    /// the next thousand.
    /// </remarks>
    public static RunProgress? Deserialize(string payload)
    {
        try
        {
            return JsonSerializer.Deserialize<RunProgress>(payload, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
