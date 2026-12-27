using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using Skopka.Chat.Attachments;
using Skopka.Chat.Protocol;

namespace Skopka.Chat.Client;

/// <summary>Outcome of applying authenticated content to a conversation projection.</summary>
public enum ChatProjectionApplyResult
{
    /// <summary>The event changed projected state.</summary>
    Applied = 1,

    /// <summary>The same authenticated logical event was already present.</summary>
    Duplicate = 2,

    /// <summary>The content ID was reused with conflicting authenticated data and is excluded.</summary>
    Conflict = 3,
}

/// <summary>One active reaction token and the authenticated users who selected it.</summary>
public sealed class ProjectedChatReaction
{
    private readonly ReadOnlyCollection<UserId> _senderUserIds;

    internal ProjectedChatReaction(string reaction, IEnumerable<UserId> senderUserIds)
    {
        Reaction = reaction;
        _senderUserIds = Array.AsReadOnly(senderUserIds.ToArray());
    }

    /// <summary>Decrypted rendering token.</summary>
    public string Reaction { get; }

    /// <summary>Authenticated users with an active matching reaction.</summary>
    public IReadOnlyList<UserId> SenderUserIds => _senderUserIds;

    /// <summary>Number of authenticated users with this active reaction.</summary>
    public int Count => _senderUserIds.Count;

    /// <inheritdoc />
    public override string ToString() => $"ProjectedChatReaction(Count={Count}, Reaction=[REDACTED])";
}

/// <summary>One projected text item with reply, forward, edit and active-reaction state.</summary>
public sealed class ProjectedChatMessage : IProjectedChatItem
{
    private readonly ReadOnlyCollection<ProjectedChatReaction> _reactions;

    internal ProjectedChatMessage(
        ReceivedChatContent delivery,
        ChatTextContent content,
        ReceivedChatContent? edit,
        IEnumerable<ProjectedChatReaction> reactions, bool containsBackupHistory = false)
    {
        ContainsBackupHistory = containsBackupHistory;
        ContentId = content.ContentId;
        DeliveryMessageId = delivery.DeliveryMessageId;
        SenderUserId = delivery.SenderUserId;
        SenderDeviceId = delivery.SenderDeviceId;
        SentAt = delivery.SentAt;
        Text = edit?.Content is ChatEditContent editContent ? editContent.NewValue! : content.Text;
        ReplyToContentId = content.ReplyToContentId;
        IsForwarded = content.IsForwarded;
        Mentions = content.Mentions;
        EditedAt = edit?.SentAt;
        _reactions = Array.AsReadOnly(reactions.ToArray());
    }

    /// <summary>Logical content identifier used by replies and reactions.</summary>
    public ChatContentId ContentId { get; }

    /// <inheritdoc />
    public bool ContainsBackupHistory { get; }

    /// <summary>Recipient-specific envelope id that supplied this local projection.</summary>
    public MessageId DeliveryMessageId { get; }

    /// <summary>Authenticated sending user.</summary>
    public UserId SenderUserId { get; }

    /// <summary>Authenticated signing device.</summary>
    public DeviceId SenderDeviceId { get; }

    /// <summary>Sender-supplied timestamp authenticated by the envelope.</summary>
    public DateTimeOffset SentAt { get; }

    /// <summary>Current decrypted message text after applying the selected author edit, if any.</summary>
    public string Text { get; }

    /// <summary>Referenced logical content, including when it is absent from this projection.</summary>
    public ChatContentId? ReplyToContentId { get; }

    /// <summary>Sender assertion that this text was forwarded; not proof of its original author.</summary>
    public bool IsForwarded { get; }

    /// <summary>Encrypted structured mention targets from the original immutable text event.</summary>
    public IReadOnlyList<ChatMention> Mentions { get; }

    /// <inheritdoc />
    public bool IsEdited => EditedAt.HasValue;

    /// <inheritdoc />
    public DateTimeOffset? EditedAt { get; }

    /// <summary>Active reactions grouped by rendering token.</summary>
    public IReadOnlyList<ProjectedChatReaction> Reactions => _reactions;

    /// <inheritdoc />
    public override string ToString() =>
        $"ProjectedChatMessage(ContentId={ContentId}, Reactions={Reactions.Count}, Text=[REDACTED])";
}

/// <summary>Common rendering state for projected text and attachment items.</summary>
public interface IProjectedChatItem
{
    /// <summary>Conservative trust warning: this projection contains recovery-key-authenticated history, not reverified sender signatures. Delivery IDs of restored items are display-only and must never be acknowledged.</summary>
    bool ContainsBackupHistory => false;

    /// <summary>Logical content identifier used by replies and reactions.</summary>
    ChatContentId ContentId { get; }

    /// <summary>Recipient-specific envelope id that supplied this projection.</summary>
    MessageId DeliveryMessageId { get; }

    /// <summary>Authenticated sending user.</summary>
    UserId SenderUserId { get; }

    /// <summary>Authenticated signing device.</summary>
    DeviceId SenderDeviceId { get; }

    /// <summary>Sender-supplied timestamp authenticated by the envelope.</summary>
    DateTimeOffset SentAt { get; }

    /// <summary>Optional referenced logical content.</summary>
    ChatContentId? ReplyToContentId { get; }

    /// <summary>Active reactions grouped by rendering token.</summary>
    IReadOnlyList<ProjectedChatReaction> Reactions { get; }

    /// <summary>Whether an authenticated edit from the original sender is applied.</summary>
    bool IsEdited { get; }

    /// <summary>Authenticated but sender-controlled time of the currently applied edit.</summary>
    DateTimeOffset? EditedAt { get; }
}

/// <summary>One projected attachment manifest with active reactions.</summary>
public sealed class ProjectedChatAttachment : IProjectedChatItem
{
    private readonly ReadOnlyCollection<ProjectedChatReaction> _reactions;

    internal ProjectedChatAttachment(
        ReceivedChatContent delivery,
        ChatAttachmentContent content,
        ReceivedChatContent? edit,
        IEnumerable<ProjectedChatReaction> reactions, bool containsBackupHistory = false)
    {
        ContainsBackupHistory = containsBackupHistory;
        ContentId = content.ContentId;
        DeliveryMessageId = delivery.DeliveryMessageId;
        SenderUserId = delivery.SenderUserId;
        SenderDeviceId = delivery.SenderDeviceId;
        SentAt = delivery.SentAt;
        AttachmentId = content.AttachmentId;
        FileName = content.FileName;
        MediaType = content.MediaType;
        PlaintextLength = content.PlaintextLength;
        Caption = edit?.Content is ChatEditContent editContent ? editContent.NewValue : content.Caption;
        ReplyToContentId = content.ReplyToContentId;
        EditedAt = edit?.SentAt;
        Manifest = content;
        _reactions = Array.AsReadOnly(reactions.ToArray());
    }

    /// <inheritdoc />
    public ChatContentId ContentId { get; }

    /// <inheritdoc />
    public bool ContainsBackupHistory { get; }

    /// <inheritdoc />
    public MessageId DeliveryMessageId { get; }

    /// <inheritdoc />
    public UserId SenderUserId { get; }

    /// <inheritdoc />
    public DeviceId SenderDeviceId { get; }

    /// <inheritdoc />
    public DateTimeOffset SentAt { get; }

    /// <summary>Opaque separately stored blob identifier.</summary>
    public AttachmentId AttachmentId { get; }

    /// <summary>Decrypted display file name.</summary>
    public string FileName { get; }

    /// <summary>Decrypted sender-declared media type.</summary>
    public string MediaType { get; }

    /// <summary>Expected decrypted size.</summary>
    public long PlaintextLength { get; }

    /// <summary>Current optional decrypted caption after applying the selected author edit, if any.</summary>
    public string? Caption { get; }

    /// <inheritdoc />
    public ChatContentId? ReplyToContentId { get; }

    /// <inheritdoc />
    public IReadOnlyList<ProjectedChatReaction> Reactions => _reactions;

    /// <inheritdoc />
    public bool IsEdited => EditedAt.HasValue;

    /// <inheritdoc />
    public DateTimeOffset? EditedAt { get; }

    /// <summary>
    /// Original content-v2 decryption manifest for a trusted host attachment transport.
    /// Use <see cref="Caption"/> for the current projected caption.
    /// </summary>
    public ChatAttachmentContent Manifest { get; }

    /// <inheritdoc />
    public override string ToString() =>
        $"ProjectedChatAttachment(ContentId={ContentId}, AttachmentId={AttachmentId}, Manifest=[REDACTED])";
}

/// <summary>
/// Thread-safe in-memory reducer for authenticated text, attachment, edit and reaction events in one conversation.
/// Hosts remain responsible for protected durable local history.
/// </summary>
public sealed class ChatConversationProjection
{
    private readonly object _gate = new();
    private readonly Dictionary<ChatContentId, ReceivedChatContent> _events = [];
    private readonly HashSet<ChatContentId> _conflictedContentIds = [];
    private readonly HashSet<ChatContentId> _restoredIds = [];
    private readonly Dictionary<ChatContentId, ReceivedChatContent> _items = [];
    private readonly Dictionary<ReactionKey, ReceivedChatContent> _reactionStates = [];
    private ILookup<ChatContentId, ReceivedChatContent>? _activeReactions;
    private readonly Dictionary<EditKey, ReceivedChatContent> _editStates = [];
    private ImmutableList<IProjectedChatItem>? _timeline;
    private ReceivedChatContent? _pendingRow;

    /// <summary>Creates an empty projection for exactly one conversation.</summary>
    public ChatConversationProjection(ConversationId conversationId)
    {
        if (conversationId.Value == Guid.Empty)
        {
            throw new ArgumentException("Conversation ID must not be empty.", nameof(conversationId));
        }

        ConversationId = conversationId;
    }

    /// <summary>Conversation accepted by this projection.</summary>
    public ConversationId ConversationId { get; }

    /// <summary>
    /// Applies verified content. Reactions and edits may arrive before their target and become visible when it arrives.
    /// </summary>
    public ChatProjectionApplyResult Apply(ReceivedChatContent delivery) => ApplyInternal(delivery, false);

    /// <summary>Explicit display-only import. No delivery, acknowledgement or external callback runs. Verified local events always take precedence over restored assertions.</summary>
    public ChatProjectionApplyResult ApplyRestored(RestoredChatContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return ApplyInternal(content.ProjectionOnly(), true);
    }

    /// <summary>True when this reducer contains imported assertions or conflicts, including edits/reactions. Display an archive trust warning.</summary>
    public bool ContainsBackupHistory { get { lock (_gate) { return _restoredIds.Count != 0; } } }

    private ChatProjectionApplyResult ApplyInternal(ReceivedChatContent delivery, bool restored)
    {
        ArgumentNullException.ThrowIfNull(delivery);
        if (delivery.ConversationId != ConversationId)
        {
            throw new ArgumentException("Content belongs to another conversation.", nameof(delivery));
        }

        lock (_gate)
        {
            var contentId = delivery.Content.ContentId;
            if (restored && !_restoredIds.Contains(contentId) && (_events.ContainsKey(contentId) || _conflictedContentIds.Contains(contentId)))
            {
                return _events.TryGetValue(contentId, out var verified) && IsSameEvent(verified, delivery) ? ChatProjectionApplyResult.Duplicate : ChatProjectionApplyResult.Conflict;
            }
            if (!restored && _restoredIds.Remove(contentId))
            { _events.Remove(contentId); _conflictedContentIds.Remove(contentId); Rebuild(); }
            if (_conflictedContentIds.Contains(contentId))
            {
                return ChatProjectionApplyResult.Conflict;
            }

            if (_events.TryGetValue(contentId, out var existing))
            {
                if (IsSameEvent(existing, delivery))
                {
                    return ChatProjectionApplyResult.Duplicate;
                }

                _events.Remove(contentId);
                _conflictedContentIds.Add(contentId);
                Rebuild();
                return ChatProjectionApplyResult.Conflict;
            }

            if (restored) { _restoredIds.Add(contentId); }
            _events.Add(contentId, delivery);
            ApplyCore(delivery);
            // A single verified event affects at most one row. An edit or reaction can
            // arrive before its target, in which case there is no visible row to refresh.
            if (_timeline is not null && _pendingRow is null && !restored)
            {
                _pendingRow = delivery.Content switch
                {
                    ChatEditContent edit => _items.GetValueOrDefault(edit.TargetContentId),
                    ChatReactionContent reaction => _items.GetValueOrDefault(reaction.TargetContentId),
                    _ => delivery,
                };
            }
            else
            {
                // Batches and archive trust changes require a complete projection.
                InvalidateTimeline();
            }

            return ChatProjectionApplyResult.Applied;
        }
    }

    /// <summary>Returns an immutable, deterministically ordered view of current text and reactions.</summary>
    public IReadOnlyList<ProjectedChatMessage> Snapshot()
    {
        lock (_gate)
        {
            var messages = _items.Values
                .Where(static item => item.Content is ChatTextContent)
                .OrderBy(static item => item.SentAt)
                .ThenBy(static item => item.Content.ContentId.Value)
                .Select(CreateProjectedMessage)
                .ToArray();
            return Array.AsReadOnly(messages);
        }
    }

    /// <summary>Returns all visible text and attachment items in deterministic order.</summary>
    public IReadOnlyList<IProjectedChatItem> SnapshotTimeline()
    {
        lock (_gate)
        {
            if (_timeline is not null && _pendingRow is { } changed)
            {
                var row = CreateProjectedItem(changed);
                // Share unchanged subtrees with older immutable snapshots. A single
                // send or reaction must not allocate an array the size of the history.
                var index = _timeline.BinarySearch(row, TimelineOrder);
                _timeline = index >= 0 ? _timeline.SetItem(index, row) : _timeline.Insert(~index, row);
                _pendingRow = null;
            }

            _timeline ??= _items.Values
                .OrderBy(static item => item.SentAt)
                .ThenBy(static item => item.Content.ContentId.Value)
                .Select(CreateProjectedItem)
                .ToImmutableList();
            return _timeline;
        }
    }

    private static readonly IComparer<IProjectedChatItem> TimelineOrder =
        Comparer<IProjectedChatItem>.Create(static (left, right) =>
        {
            var time = left.SentAt.CompareTo(right.SentAt);
            return time != 0 ? time : left.ContentId.Value.CompareTo(right.ContentId.Value);
        });

    private void InvalidateTimeline()
    {
        _timeline = null;
        _pendingRow = null;
    }

    /// <summary>Returns logical IDs excluded after conflicting authenticated reuse.</summary>
    public IReadOnlyList<ChatContentId> ConflictedContentIds()
    {
        lock (_gate)
        {
            var identifiers = _conflictedContentIds.OrderBy(static item => item.Value).ToArray();
            return Array.AsReadOnly(identifiers);
        }
    }

    private ProjectedChatMessage CreateProjectedMessage(ReceivedChatContent delivery)
    {
        var text = (ChatTextContent)delivery.Content;
        return new ProjectedChatMessage(
            delivery,
            text,
            FindEdit(delivery, ChatEditField.Text),
            CreateReactions(text.ContentId), _restoredIds.Count != 0);
    }

    private IProjectedChatItem CreateProjectedItem(ReceivedChatContent delivery) => delivery.Content switch
    {
        ChatTextContent text => new ProjectedChatMessage(
            delivery,
            text,
            FindEdit(delivery, ChatEditField.Text),
            CreateReactions(text.ContentId), _restoredIds.Count != 0),
        ChatAttachmentContent attachment =>
            new ProjectedChatAttachment(
                delivery,
                attachment,
                FindEdit(delivery, ChatEditField.AttachmentCaption),
                CreateReactions(attachment.ContentId), _restoredIds.Count != 0),
        _ => throw new InvalidOperationException("Unsupported projected chat content type."),
    };

    private ReceivedChatContent? FindEdit(ReceivedChatContent target, ChatEditField field) =>
        _editStates.GetValueOrDefault(new EditKey(target.Content.ContentId, target.SenderUserId, field));

    private ProjectedChatReaction[] CreateReactions(ChatContentId targetContentId)
    {
        if (_reactionStates.Count == 0)
        {
            return [];
        }

        // Index only the winning adds once per change, instead of scanning all reactions for each row.
        _activeReactions ??= _reactionStates.Values
            .Where(static item => ((ChatReactionContent)item.Content).Operation == ChatReactionOperation.Add)
            .ToLookup(static item => ((ChatReactionContent)item.Content).TargetContentId);
        if (!_activeReactions.Contains(targetContentId))
        {
            return [];
        }

        return _activeReactions[targetContentId]
            .GroupBy(static item => ((ChatReactionContent)item.Content).Reaction, StringComparer.Ordinal)
            .OrderBy(static group => group.Key, StringComparer.Ordinal)
            .Select(group => new ProjectedChatReaction(
                group.Key,
                group.Select(static item => item.SenderUserId).OrderBy(static item => item.Value)))
            .ToArray();
    }

    private void ApplyCore(ReceivedChatContent delivery)
    {
        switch (delivery.Content)
        {
            case ChatTextContent:
            case ChatAttachmentContent:
                _items.Add(delivery.Content.ContentId, delivery);
                break;
            case ChatReactionContent reaction:
                var key = new ReactionKey(reaction.TargetContentId, delivery.SenderUserId, reaction.Reaction);
                if (!_reactionStates.TryGetValue(key, out var existing) || CompareEventOrder(existing, delivery) < 0)
                {
                    _reactionStates[key] = delivery;
                    _activeReactions = null;
                }

                break;
            case ChatEditContent edit:
                var editKey = new EditKey(edit.TargetContentId, delivery.SenderUserId, edit.Field);
                if (!_editStates.TryGetValue(editKey, out var existingEdit) ||
                    CompareEventOrder(existingEdit, delivery) < 0)
                {
                    _editStates[editKey] = delivery;
                }

                break;
            default:
                throw new InvalidOperationException("Unsupported chat content type.");
        }
    }

    private void Rebuild()
    {
        InvalidateTimeline();
        _items.Clear();
        _reactionStates.Clear();
        _activeReactions = null;
        _editStates.Clear();
        foreach (var delivery in _events.Values)
        {
            ApplyCore(delivery);
        }
    }

    private static int CompareEventOrder(ReceivedChatContent left, ReceivedChatContent right)
    {
        var timestamp = left.SentAt.CompareTo(right.SentAt);
        return timestamp != 0
            ? timestamp
            : left.Content.ContentId.Value.CompareTo(right.Content.ContentId.Value);
    }

    private static bool IsSameEvent(ReceivedChatContent left, ReceivedChatContent right)
    {
        if (left.ConversationId != right.ConversationId ||
            left.SenderUserId != right.SenderUserId ||
            left.SenderDeviceId != right.SenderDeviceId ||
            left.SentAt != right.SentAt ||
            left.Content.Kind != right.Content.Kind)
        {
            return false;
        }

        return (left.Content, right.Content) switch
        {
            (ChatTextContent first, ChatTextContent second) =>
                first.Text == second.Text &&
                first.ReplyToContentId == second.ReplyToContentId &&
                first.IsForwarded == second.IsForwarded &&
                first.Mentions.SequenceEqual(second.Mentions),
            (ChatReactionContent first, ChatReactionContent second) =>
                first.TargetContentId == second.TargetContentId &&
                first.Reaction == second.Reaction &&
                first.Operation == second.Operation,
            (ChatEditContent first, ChatEditContent second) =>
                first.TargetContentId == second.TargetContentId &&
                first.Field == second.Field &&
                first.NewValue == second.NewValue,
            (ChatAttachmentContent first, ChatAttachmentContent second) =>
                first.AttachmentId == second.AttachmentId &&
                first.FileName == second.FileName &&
                first.MediaType == second.MediaType &&
                first.PlaintextLength == second.PlaintextLength &&
                first.CiphertextLength == second.CiphertextLength &&
                first.ChunkPlaintextBytes == second.ChunkPlaintextBytes &&
                first.Caption == second.Caption &&
                first.ReplyToContentId == second.ReplyToContentId &&
                CryptographicOperations.FixedTimeEquals(first.CiphertextSha256.Span, second.CiphertextSha256.Span) &&
                CryptographicOperations.FixedTimeEquals(first.FileKey.Span, second.FileKey.Span) &&
                CryptographicOperations.FixedTimeEquals(first.NoncePrefix.Span, second.NoncePrefix.Span),
            _ => false,
        };
    }

    private readonly record struct ReactionKey(
        ChatContentId TargetContentId,
        UserId SenderUserId,
        string Reaction);

    private readonly record struct EditKey(
        ChatContentId TargetContentId,
        UserId SenderUserId,
        ChatEditField Field);
}
