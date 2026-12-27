using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Skopka.Chat.ServerTrusted;
using Skopka.Chat.ServerTrusted.Blazor;

namespace Skopka.Chat.ServerTrusted.Blazor.Tests;

public sealed class ServerTrustedChatUnreadBadgeTests
{
    [Fact]
    public async Task Changing_user_during_initial_refresh_starts_only_the_current_subscription()
    {
        PausingRunner? runner = null;
        await using var host = TestHost.Create(services => services.AddSingleton<IServerTrustedChatOperationRunner>(provider =>
            runner = new PausingRunner(new ScopedServerTrustedChatOperationRunner(provider.GetRequiredService<IServiceScopeFactory>()))));
        await using var renderer = new InteractiveTestRenderer(host.Provider, host.Provider.GetRequiredService<ILoggerFactory>());
        var (_, id) = await renderer.AttachAsync<ServerTrustedChatUnreadBadge>();
        var first = renderer.SetParametersAsync(id, new Dictionary<string, object?> { [nameof(ServerTrustedChatUnreadBadge.UserId)] = TestHost.Learner });
        await TestHost.WaitUntilAsync(() => Task.FromResult(runner is not null));
        await runner!.Completed;
        var second = renderer.SetParametersAsync(id, new Dictionary<string, object?> { [nameof(ServerTrustedChatUnreadBadge.UserId)] = TestHost.Teacher });
        await runner.SecondCompleted;
        runner.Resume();
        await Task.WhenAll(first, second);
        await TestHost.WaitUntilAsync(() => Task.FromResult(host.Hub.SubscriberCount == 1));
        Assert.Empty(renderer.Exceptions);
    }

    [Fact]
    public async Task Badge_renders_unread_total_with_accessible_label()
    {
        await using var host = TestHost.Create();
        var conversation = await host.CreateLearnerTeacherAsync();
        await host.SendAsync(conversation, TestHost.Teacher, "one");
        await host.SendAsync(conversation, TestHost.Teacher, "two");
        await host.SendAsync(conversation, TestHost.Learner, "own messages are never unread");

        var html = await RenderBadgeAsync(host, TestHost.Learner);

        Assert.Contains("class=\"skopka-chat-unread\"", html, StringComparison.Ordinal);
        Assert.Contains(">2</span>", html, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Unread messages: 2\"", html, StringComparison.Ordinal);
        Assert.Equal(0, host.Hub.SubscriberCount);
    }

    [Fact]
    public async Task Badge_renders_nothing_for_zero_unread()
    {
        await using var host = TestHost.Create();
        var conversation = await host.CreateLearnerTeacherAsync();
        await host.SendAsync(conversation, TestHost.Learner, "only own");

        var html = await RenderBadgeAsync(host, TestHost.Learner);

        Assert.True(string.IsNullOrWhiteSpace(html), html);
    }

    [Fact]
    public async Task Badge_caps_display_with_localized_overflow_text()
    {
        await using var host = TestHost.Create();
        var conversation = await host.CreateLearnerTeacherAsync();
        for (var index = 0; index < 101; index++)
        {
            await host.SendAsync(conversation, TestHost.Teacher, $"message {index}");
        }

        var html = System.Net.WebUtility.HtmlDecode(
            await RenderBadgeAsync(host, TestHost.Learner, ServerTrustedChatStrings.Russian with { UnreadOverflow = "много" }, "menu-badge"));

        Assert.Contains(">много</span>", html, StringComparison.Ordinal);
        Assert.Contains("skopka-chat-unread menu-badge", html, StringComparison.Ordinal);
        Assert.Contains("Непрочитанные сообщения: много", html, StringComparison.Ordinal);
    }

    private static Task<string> RenderBadgeAsync(TestHost host, Guid user, ServerTrustedChatStrings? strings = null, string? cssClass = null) =>
        host.RenderAsync<ServerTrustedChatUnreadBadge>(new Dictionary<string, object?>
        {
            [nameof(ServerTrustedChatUnreadBadge.UserId)] = user,
            [nameof(ServerTrustedChatUnreadBadge.Strings)] = strings,
            [nameof(ServerTrustedChatUnreadBadge.CssClass)] = cssClass,
        });

    private sealed class PausingRunner(IServerTrustedChatOperationRunner inner) : IServerTrustedChatOperationRunner
    {
        private readonly TaskCompletionSource _completed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _secondCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _first = 1;

        public Task Completed => _completed.Task;

        public Task SecondCompleted => _secondCompleted.Task;

        public void Resume() => _resume.TrySetResult();

        public async ValueTask<TResult> RunAsync<TResult>(Func<ServerTrustedChatService, CancellationToken, ValueTask<TResult>> operation, CancellationToken cancellationToken = default)
        {
            var pause = Interlocked.Exchange(ref _first, 0) == 1;
            var result = await inner.RunAsync(operation, cancellationToken);
            if (pause)
            {
                _completed.TrySetResult();
                await _resume.Task;
            }
            else
            {
                _secondCompleted.TrySetResult();
            }

            return result;
        }
    }
}
