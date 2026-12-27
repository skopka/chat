using Skopka.Chat.Client;
using Skopka.Chat.Presentation;

namespace Skopka.Chat.UI.Blazor;

// Keep the keyed components of overlapping rows. Only a scroll over an unchanged
// snapshot may recycle the components that have left the mounted range.
internal sealed class TimelineRowKeys
{
    private readonly Stack<object> _text = new(TimelineWindow.Capacity);
    private readonly Stack<object> _attachments = new(TimelineWindow.Capacity);
    private Dictionary<ChatContentId, object> _keys = new(TimelineWindow.Capacity);
    private Dictionary<ChatContentId, object> _next = new(TimelineWindow.Capacity);
    private IReadOnlyList<IProjectedChatItem>? _snapshot;
    private int _start = -1;

    internal void Update(IReadOnlyList<IProjectedChatItem> rows, TimelineWindow window)
    {
        if (!window.Active)
        {
            _snapshot = null;
            _start = -1;
            return;
        }

        var scrolling = ReferenceEquals(_snapshot, rows);
        if (scrolling && _start == window.Start) return;

        // A message and an attachment use different component types. Reuse only
        // compatible outgoing cards, in their original order, even after a jump.
        _text.Clear();
        _attachments.Clear();
        if (scrolling)
        {
            for (var index = _start + TimelineWindow.Capacity - 1; index >= _start; index--)
            {
                if (index >= window.Start && index < window.End) continue;
                var previous = rows[index];
                var key = _keys[previous.ContentId];
                if (key is not ChatContentId) Pool(previous).Push(key);
            }
        }

        _next.Clear();
        for (var index = window.Start; index < window.End; index++)
        {
            var id = rows[index].ContentId;
            if (!_keys.TryGetValue(id, out var key))
            {
                // Preserve identity when crossing the threshold from a short list.
                if (_snapshot is null)
                {
                    key = id;
                }
                else
                {
                    // A content ID must never become the key of another message.
                    key = Pool(rows[index]).TryPop(out var previous) ? previous : new object();
                }
            }

            _next.Add(id, key);
        }

        (_keys, _next) = (_next, _keys);
        _snapshot = rows;
        _start = window.Start;
    }

    internal object Get(ChatContentId id) => _keys.TryGetValue(id, out var key) ? key : id;

    private Stack<object> Pool(IProjectedChatItem item) => item is ProjectedChatAttachment ? _attachments : _text;
}
