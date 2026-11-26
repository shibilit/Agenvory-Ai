using Agenvory.Domain.Enums;

namespace Agenvory.Domain.Entities;

/// <summary>
/// One message in a conversation.
/// </summary>
/// <remarks>
/// Carries <see cref="OrganizationId"/> even though it could be reached through the
/// conversation. Denormalizing the tenant id onto every tenant-owned table lets the
/// query filter and the indexes work without a join, and means a child row cannot be
/// written into the wrong tenant by a missing join condition.
/// </remarks>
public class Message
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid OrganizationId { get; set; }

    public Guid ConversationId { get; set; }

    public Conversation? Conversation { get; set; }

    public MessageRole Role { get; set; }

    public string Content { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}
