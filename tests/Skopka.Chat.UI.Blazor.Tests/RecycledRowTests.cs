using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Skopka.Chat.Attachments;
using Skopka.Chat.Client;
using Skopka.Chat.Presentation;
using Skopka.Chat.Protocol;
using Skopka.Chat.UI.Blazor;

namespace Skopka.Chat.UI.Blazor.Tests;

public sealed class RecycledRowTests
{
    [Fact]
    public void Reply_lookup_rechecks_positions_and_does_not_reuse_missing_or_conflicted_targets()
    {
        var model = CreateModel(new DeferredSender(), 3);
        var id = model.Timeline[1].ContentId;
        var missing = ChatContentId.New();
        Assert.Same(model.Timeline[1], ReplyIndex.Find(model, id));
        Assert.Null(ReplyIndex.Find(model, missing));
        Add(model, 0);
        Assert.Same(model.Timeline[2], ReplyIndex.Find(model, id));

        model.Apply(new ReceivedChatContent(MessageId.New(), model.ConversationId, model.CurrentUserId,
            DeviceId.New(), DateTimeOffset.UnixEpoch.AddSeconds(4), new ChatTextContent(missing, "synthetic")));
        Assert.Same(model.Timeline[^1], ReplyIndex.Find(model, missing));
        Assert.Null(ReplyIndex.Find(CreateModel(new DeferredSender(), 3), missing));
        model.Apply(new ReceivedChatContent(MessageId.New(), model.ConversationId, model.CurrentUserId,
            DeviceId.New(), DateTimeOffset.UnixEpoch, new ChatTextContent(id, "conflict")));
        Assert.Null(ReplyIndex.Find(model, id));
        Assert.Same(model.Timeline[^1], ReplyIndex.Find(model, missing));
    }

    [Fact]
    public async Task Recycled_keys_preserve_overlap_and_do_not_alias_other_content_after_a_jump_or_prepend()
    {
        var model = CreateModel(new DeferredSender(), 500);
        var keys = new TimelineRowKeys();
        using var window = new TimelineWindow { Feed = new ElementReference("synthetic") };
        var rows = model.Timeline;
        object[] VisibleKeys()
        {
            window.Update(model, rows, static row => row.ContentId.Value, enabled: true);
            keys.Update(rows, window);
            var visible = rows.Skip(window.Start).Take(window.End - window.Start)
                .Select(row => keys.Get(row.ContentId)).ToArray();
            Assert.Equal(visible.Length, visible.Distinct().Count());
            return visible;
        }

        VisibleKeys();
        await using var js = new WindowRuntime();
        await window.ConnectAsync(js, "module", () => { });
        window.ShowRows(0);
        var first = VisibleKeys();
        window.ShowRows(8);
        var next = VisibleKeys();
        Assert.Equal(first[8..], next[..^8]);
        window.ShowRows(160);
        var distant = VisibleKeys();
        Assert.Equal(next, distant);

        var anchor = rows[160].ContentId;
        Add(model, 0);
        rows = model.Timeline;
        var prepended = VisibleKeys();
        Assert.Equal(anchor, rows[window.Start].ContentId);
        Assert.Same(distant[0], prepended[0]);
        window.ShowRows(-1);
        var full = VisibleKeys();
        Assert.Equal(rows.Count, full.Length);
        Assert.Same(distant[0], full[161]);
    }

    [Fact]
    public async Task Jump_with_shifted_attachment_positions_reuses_the_matching_component_types()
    {
        var model = CreateModel(new DeferredSender(), 0);
        for (var i = 0; i < 500; i++)
        {
            if (i % 4 != 0)
            {
                Add(model, i);
                continue;
            }

            model.Apply(new ReceivedChatContent(MessageId.New(), model.ConversationId, model.CurrentUserId,
                DeviceId.New(), DateTimeOffset.UnixEpoch.AddSeconds(i),
                new ChatAttachmentContent(ChatContentId.New(), AttachmentId.New(), "synthetic.pdf",
                    "application/pdf", 128, 148, 4096, new byte[32], new byte[32], new byte[16])));
        }

        var keys = new TimelineRowKeys();
        using var window = new TimelineWindow { Feed = new ElementReference("synthetic") };
        var rows = model.Timeline;
        window.Update(model, rows, static row => row.ContentId.Value, enabled: true);
        keys.Update(rows, window);
        await using var js = new WindowRuntime();
        await window.ConnectAsync(js, "module", () => { });
        window.ShowRows(0);
        keys.Update(rows, window);
        var types = rows.Take(TimelineWindow.Capacity).ToDictionary(row => keys.Get(row.ContentId), row => row.GetType());
        window.ShowRows(101);
        keys.Update(rows, window);
        foreach (var row in rows.Skip(window.Start).Take(TimelineWindow.Capacity))
        {
            Assert.True(types.Remove(keys.Get(row.ContentId), out var type));
            Assert.Equal(type, row.GetType());
        }

        Assert.Empty(types);
    }

    [Fact]
    public async Task Same_button_targets_the_rebound_row_and_late_failure_cannot_release_another_command()
    {
        var sender = new DeferredSender();
        var model = CreateModel(sender, 2);
        var actions = new RowReactions();
        var failures = 0;
        var failed = EventCallback.Factory.Create<SkopkaChatCommand>(this, () => failures++);
        var first = model.Timeline[0].ContentId;
        var second = model.Timeline[1].ContentId;
        actions.Bind(model, first, failed);
        var choices = SkopkaChatDefaults.Reactions;
        var click = actions.Handler(choices, choices[0]);
        var old = click();
        Assert.True(actions.Pending);
        actions.Bind(model, second, failed);
        Assert.False(actions.Pending);
        Assert.Same(click, actions.Handler(choices, choices[0]));
        var current = click();
        Assert.Equal([first, second], sender.Requests.Select(request => request.Target));
        sender.Requests[0].Result.SetResult(ChatContentSendResult.Failed);
        await old;
        Assert.True(actions.Pending);
        Assert.Equal(0, failures);
        sender.Requests[1].Result.SetResult(ChatContentSendResult.Failed);
        await current;
        Assert.False(actions.Pending);
        Assert.Equal(1, failures);
    }

    private static ChatViewModel CreateModel(DeferredSender sender, int count)
    {
        var model = new ChatViewModel(ConversationId.New(), UserId.New(), sender);
        for (var index = 1; index <= count; index++) Add(model, index);
        return model;
    }

    private static void Add(ChatViewModel model, int index) =>
        model.Apply(new ReceivedChatContent(MessageId.New(), model.ConversationId, model.CurrentUserId,
            DeviceId.New(), DateTimeOffset.UnixEpoch.AddSeconds(index), new ChatTextContent(ChatContentId.New(), "synthetic")));

    private sealed class DeferredSender : IChatContentSender
    {
        internal List<(ChatContentId Target, TaskCompletionSource<ChatContentSendResult> Result)> Requests { get; } = [];

        public ValueTask<ChatContentSendResult> SendAsync(
            ConversationId conversationId, ChatContent content, CancellationToken cancellationToken = default)
        {
            var result = new TaskCompletionSource<ChatContentSendResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            Requests.Add((((ChatReactionContent)content).TargetContentId, result));
            return new(result.Task);
        }
    }

    private sealed class WindowRuntime : IJSRuntime, IJSObjectReference
    {
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            ValueTask.FromResult(identifier == "import" ? (TValue)(object)this : default!);

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args) =>
            InvokeAsync<TValue>(identifier, args);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
