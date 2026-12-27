using Microsoft.AspNetCore.Components;
using Microsoft.JSInterop;

namespace Skopka.Chat.Presentation;

// Linked into both packages. Only indices cross JS interop. The component still owns every row.
internal sealed class TimelineWindow : IDisposable
{
    internal static int Capacity => OperatingSystem.IsBrowser() ? 32 : 64;
    private object? _owner;
    private Guid _head;
    private int _count;
    private bool _disabled;
    private ElementReference _connected;
    private DotNetObjectReference<TimelineWindow>? _reference;
    private Action? _render;

    internal ElementReference Feed { get; set; }
    internal int Start { get; private set; }
    internal int End { get; private set; }
    internal bool Active => End - Start < _count;

    internal void Update<T>(object owner, IReadOnlyList<T> rows, Func<T, Guid> key, bool enabled)
    {
        if (!ReferenceEquals(owner, _owner))
        {
            Reset();
            _owner = owner;
        }

        var added = rows.Count - _count;
        if (_disabled || !enabled || rows.Count <= 192)
        {
            Start = 0;
            End = rows.Count;
        }
        else
        {
            // Keep a retained row when the host prepends history. Appending while reading
            // earlier rows must not move the window back to the tail.
            if (_count > 0 && added > 0 && key(rows[added]) == _head)
            {
                Start += added;
            }
            else if (_count == 0 || (End == _count && added <= Capacity / 2))
            {
                Start = rows.Count - Capacity;
            }

            Start = Math.Clamp(Start, 0, rows.Count - Capacity);
            End = Start + Capacity;
        }

        _count = rows.Count;
        _head = _count == 0 ? default : key(rows[0]);
    }

    internal async Task ConnectAsync(IJSRuntime js, string path, Action render)
    {
        if (!Active || _connected.Equals(Feed)) return;
        _connected = Feed;
        _render = render;
        var reference = _reference ??= DotNetObjectReference.Create(this);
        var feed = Feed;
        try
        {
            await using var module = await js.InvokeAsync<IJSObjectReference>("import", path);
            if (reference == _reference && feed.Equals(Feed))
            {
                await module.InvokeVoidAsync("attachWindow", feed, reference, OperatingSystem.IsBrowser());
            }
        }
        catch (JSDisconnectedException) { }
        catch (Exception exception) when (exception is JSException or OperationCanceledException)
        {
            if (reference == _reference && feed.Equals(Feed))
            {
                _disabled = true;
                _render?.Invoke();
            }
        }
    }

    [JSInvokable]
    public void ShowRows(int start)
    {
        if (!Active || _render is null) return;
        if (start == -1)
        {
            // A window shorter than the viewport cannot provide scroll overscan.
            _disabled = true;
        }
        else
        {
            var next = Math.Clamp(start, 0, _count - Capacity);
            if (next == Start) return;
            Start = next;
            End = Start + Capacity;
        }

        _render();
    }

    internal void Reset()
    {
        _render = null;
        _reference?.Dispose();
        _reference = null;
        _connected = default;
        _owner = null;
        _disabled = false;
        _count = 0;
        _head = default;
        Start = End = 0;
    }

    public void Dispose() => Reset();
}
