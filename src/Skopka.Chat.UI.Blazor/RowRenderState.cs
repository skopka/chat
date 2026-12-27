using System.Globalization;
using Skopka.Chat.Client;

namespace Skopka.Chat.UI.Blazor;

// Projected items are immutable. Resolve the reply separately because its original
// can change without replacing the item. Never cache host formatters or mutable choices.
internal readonly record struct RowRenderState(
    ChatViewModel Model,
    IProjectedChatItem Item,
    IProjectedChatItem? Reply,
    SkopkaChatStrings Strings,
    bool Actions,
    bool HostAction,
    bool Pending,
    CultureInfo Culture,
    bool Reusable);
