namespace Agenvory.Domain.Enums;

/// <summary>
/// Who produced a conversation message.
/// </summary>
public enum MessageRole
{
    User = 0,
    Assistant = 1,

    /// <summary>An operator instruction, not something a participant said.</summary>
    System = 2
}
