using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;
using Skopka.Chat.Presentation;

namespace Skopka.Chat.ServerTrusted.Blazor.Tests;

public sealed class TimelineWindowTests
{
    [Fact]
    public void Full_rendering_for_templates_and_short_lists_switches_to_a_bounded_interactive_tail()
    {
        using var window = new TimelineWindow();
        var owner = new object();
        var rows = History();
        window.Update(owner, rows[..192], static id => id, enabled: true);
        Assert.False(window.Active);
        Assert.Equal(192, window.End);
        window.Reset();
        window.Update(owner, rows, static id => id, enabled: true);
        Assert.True(window.Active);
        Assert.Equal(rows.Length, window.End);
        Assert.Equal(TimelineWindow.Capacity, window.End - window.Start);
        window.Update(owner, rows, static id => id, enabled: false);
        Assert.False(window.Active);
        Assert.Equal(0, window.Start);
        Assert.Equal(rows.Length, window.End);
    }

    [Fact]
    public async Task Failed_module_import_for_the_previous_conversation_cannot_disable_the_new_window()
    {
        using var window = new TimelineWindow();
        var rows = History();
        window.Update(new object(), rows, static id => id, enabled: true);
        window.Feed = new ElementReference("old");
        var old = new DelayedImport();
        var pending = window.ConnectAsync(old, "old", () => Assert.Fail("Obsolete render"));

        var owner = new object();
        window.Update(owner, rows, static id => id, enabled: true);
        window.Feed = new ElementReference("current");
        var renders = 0;
        await window.ConnectAsync(new VisibleDocumentJsRuntime(), "current", () => renders++);
        old.Fail();
        await pending;
        Assert.Equal(0, renders);
        window.ShowRows(20);
        window.Update(owner, rows, static id => id, enabled: true);
        Assert.Equal(1, renders);
        Assert.True(window.Active);
        Assert.Equal(20, window.Start);
    }

    [Fact]
    public void Prepending_retains_the_existing_head_and_smaller_histories_never_keep_an_invalid_range()
    {
        using var window = new TimelineWindow();
        var owner = new object();
        var rows = History();
        var tail = rows[100..];
        window.Update(owner, tail, static id => id, enabled: true);
        var head = tail[window.Start];
        window.Update(owner, rows, static id => id, enabled: true);
        Assert.Equal(head, rows[window.Start]);
        window.Update(owner, rows[..250], static id => id, enabled: true);
        Assert.Equal(250, window.End);
        window.Update(owner, Array.Empty<Guid>(), static id => id, enabled: true);
        Assert.False(window.Active);
        Assert.Equal(0, window.Start);
        Assert.Equal(0, window.End);
    }

    private sealed class DelayedImport : IJSRuntime
    {
        private readonly TaskCompletionSource _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Fail() => _completion.SetException(new JSException("Synthetic import failure"));

        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);

        public async ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            await _completion.Task.WaitAsync(cancellationToken);
            return default!;
        }
    }

    private static Guid[] History() =>
        Enumerable.Range(1, 500).Select(i => new Guid(i, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0)).ToArray();
}
