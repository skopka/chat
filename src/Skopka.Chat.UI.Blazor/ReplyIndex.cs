using System.Runtime.CompilerServices;
using Skopka.Chat.Client;

namespace Skopka.Chat.UI.Blazor;

internal sealed class ReplyIndex
{
    // Positions are hints scoped to one model. Never hold the messages or a previous
    // snapshot alive, and never trust a position without checking its current ID.
    private static readonly ConditionalWeakTable<ChatViewModel, ReplyIndex> Indexes = new();
    private readonly Dictionary<ChatContentId, int> _positions = [];
    private WeakReference<IReadOnlyList<IProjectedChatItem>>? _indexed;

    internal static IProjectedChatItem? Find(ChatViewModel model, ChatContentId id)
    {
        var index = Indexes.GetValue(model, static _ => new ReplyIndex());
        var rows = model.Timeline;
        lock (index._positions)
        {
            if (index._positions.TryGetValue(id, out var position) &&
                position < rows.Count && rows[position].ContentId == id)
            {
                return rows[position];
            }

            if (index._indexed is not null && index._indexed.TryGetTarget(out var snapshot) &&
                ReferenceEquals(snapshot, rows))
            {
                return null;
            }

            // A prepend, conflict or previously unseen target can invalidate the hints.
            index._positions.Clear();
            index._positions.EnsureCapacity(rows.Count);
            var i = 0;
            foreach (var row in rows)
            {
                index._positions.Add(row.ContentId, i++);
            }

            index._indexed = new(rows);
            return index._positions.TryGetValue(id, out position) ? rows[position] : null;
        }
    }
}
