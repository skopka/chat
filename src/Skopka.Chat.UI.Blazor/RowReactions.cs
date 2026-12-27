using Microsoft.AspNetCore.Components;
using Skopka.Chat.Client;

namespace Skopka.Chat.UI.Blazor;

// Only cache the fixed set of built-in actions. Their delegates are stable for the
// lifetime of the card, but resolve the target at click time.
internal sealed class RowReactions
{
    private Dictionary<string, Func<Task>>? _defaults;
    private ChatViewModel _model = null!;
    private ChatContentId _id;
    private object? _operation;
    private EventCallback<SkopkaChatCommand> _failed;

    internal bool Pending => _operation is not null;

    internal void Bind(ChatViewModel model, ChatContentId id, EventCallback<SkopkaChatCommand> failed)
    {
        if (!ReferenceEquals(_model, model) || _id != id)
        {
            _operation = null;
        }

        _model = model;
        _id = id;
        _failed = failed;
    }

    internal Func<Task> Handler(IReadOnlyList<string> choices, string reaction)
    {
        if (!ReferenceEquals(choices, SkopkaChatDefaults.Reactions))
        {
            return CreateHandler(reaction);
        }

        _defaults ??= new(StringComparer.Ordinal);
        if (!_defaults.TryGetValue(reaction, out var handler))
        {
            _defaults[reaction] = handler = CreateHandler(reaction);
        }

        return handler;
    }

    private Func<Task> CreateHandler(string reaction) => () => ToggleAsync(reaction);

    internal async Task ToggleAsync(string reaction)
    {
        var operation = _operation = new object();
        try
        {
            if (!await _model.ToggleReactionAsync(_id, reaction) && _operation == operation)
            {
                await _failed.InvokeAsync(SkopkaChatCommand.ToggleReaction);
            }
        }
        finally
        {
            // A late completion must not release a newer command after a scroll.
            if (_operation == operation) _operation = null;
        }
    }
}
