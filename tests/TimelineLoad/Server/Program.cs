using System.Diagnostics;
using LoadServer;
using Skopka.Chat.ServerTrusted;
using Skopka.Chat.ServerTrusted.Blazor;
using TimelineLoad;

var builder = WebApplication.CreateBuilder(args);
var count = builder.Configuration.GetValue("Rows", 1000);
if (count is < 100 or > 100000) throw new InvalidOperationException("Unsupported history size.");
var measureModel = builder.Configuration.GetValue<bool>("MeasureModel");
var files = builder.Configuration.GetValue<bool>("FileRoundTrips") ? new SyntheticFiles() : null;
if (files is not null && !measureModel) throw new InvalidOperationException("File transfers require model mode.");
var attachments = files is not null || builder.Configuration.GetValue<bool>("Attachments");
builder.WebHost.ConfigureKestrel(options => options.Listen(System.Net.IPAddress.Loopback, 5288));
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var signals = builder.Configuration.GetValue<bool>("Live") ? new InProcessServerTrustedChatSignalHub() : null;
if (signals is not null)
{
    builder.Services.AddSingleton<IServerTrustedChatLiveSignals>(signals);
}
var store = new InMemoryServerTrustedChatStore();
var chat = new ServerTrustedChatService(store, new ParticipantPolicy(),
    new UnlimitedServerTrustedChatRateLimiter(), new ServerTrustedChatOptions(), TimeProvider.System, signals, files, files);
var user = Guid.NewGuid();
var peer = Guid.NewGuid();
var conversation = (await chat.GetOrCreateConversationAsync("load:test", TrustedConversationKind.Direct,
    [new TrustedParticipantSpec(user, TrustedParticipantRole.Writer, "local"),
     new TrustedParticipantSpec(peer, TrustedParticipantRole.Writer, "peer")])).Value!;
TrustedMessageId? previous = null;
var bytesTransferred = 0L;
var seedAllocations = GC.GetTotalAllocatedBytes(precise: true);
var seed = Stopwatch.StartNew();
for (var i = 1; i <= count; i++)
{
    var author = i % 2 == 0 ? user : peer;
    TrustedAttachmentId[] attachmentIds = [];
    byte[]? content = null;
    if (files is not null && i % 4 == 0)
    {
        content = SyntheticFiles.Content(i);
        using var source = new MemoryStream(content, writable: false);
        var upload = await chat.UploadAttachmentAsync(author, conversation.Id, $"synthetic-{i}.txt", "text/plain", source);
        attachmentIds = [upload.Value?.Id ?? throw new InvalidOperationException("Synthetic upload failed.")];
    }
    else if (attachments && i % 4 == 0)
    {
        var info = new TrustedAttachmentInfo(TrustedAttachmentId.New(), $"synthetic-{i}.txt", "text/plain", 1);
        await store.BeginAttachmentAsync(new TrustedAttachmentRecord(info, conversation.Id, author, DateTimeOffset.UnixEpoch, null, false));
        if (!await store.CompleteAttachmentAsync(info.Id)) throw new InvalidOperationException("Synthetic attachment seeding failed.");
        attachmentIds = [info.Id];
    }

    var sent = await chat.SendAsync(author, conversation.Id, new TrustedSendRequest
    {
        ClientMessageId = Guid.NewGuid(),
        Text = History.Line(i),
        ReplyToMessageId = i % 5 == 0 ? previous : null,
        AttachmentIds = attachmentIds
    });
    previous = sent.Value?.Id ?? throw new InvalidOperationException("Synthetic seeding failed.");
    if (content is not null)
    {
        var download = await chat.OpenAttachmentAsync(peer, attachmentIds[0]);
        using var destination = new MemoryStream(content.Length);
        var file = download.Value ?? throw new InvalidOperationException("Synthetic download failed.");
        await file.CopyToAsync(destination);
        if (!destination.GetBuffer().AsSpan(0, (int)destination.Length).SequenceEqual(content))
            throw new InvalidOperationException("Synthetic download mismatch.");
        bytesTransferred += content.Length;
    }
}
var seedMs = seed.ElapsedMilliseconds;
var seedBytes = GC.GetTotalAllocatedBytes(precise: true) - seedAllocations;
builder.Services.AddSingleton(chat);
builder.Services.AddSingleton(new Fixture(user, conversation.Id.Value));
var app = builder.Build();
if (measureModel)
{
    var runner = new ScopedServerTrustedChatOperationRunner(app.Services.GetRequiredService<IServiceScopeFactory>());
    var model = new ServerTrustedChatViewModel(conversation.Id, user, runner, 100);
    if (!await model.LoadAsync()) throw new InvalidOperationException("Initial load failed.");
    var start = GC.GetTotalAllocatedBytes(precise: true);
    var watch = Stopwatch.StartNew();
    while (model.HasMoreBefore)
    {
        if (!await model.LoadOlderAsync()) throw new InvalidOperationException("History load failed.");
    }

    var pageMs = watch.ElapsedMilliseconds;
    var loaded = GC.GetTotalAllocatedBytes(precise: true);
    var original = model.Messages;
    watch.Restart();
    for (var i = 0; i < 100; i++)
    {
        model.SetDraft(History.Line(count + i + 1));
        if (!await model.SendDraftAsync()) throw new InvalidOperationException("Send failed.");
    }

    var sendMs = watch.ElapsedMilliseconds;
    var sentBytes = GC.GetTotalAllocatedBytes(precise: true) - loaded;
    if (original.Count != count || model.Messages.Count != count + 100 ||
        model.Messages.Where((message, index) => message.Sequence != index + 1 ||
            message.Attachments.Count != (attachments && index < count && (index + 1) % 4 == 0 ? 1 : 0)).Any())
    {
        throw new InvalidOperationException("Unexpected history sequence.");
    }

    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new
    {
        count, attachments, bytesTransferred, seedMs, seedBytes, pageMs, pageBytes = loaded - start, sendMs, sentBytes
    }));
    await app.DisposeAsync();
    return;
}

app.UseStaticFiles();
app.UseAntiforgery();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
await app.RunAsync();

internal sealed record Fixture(Guid User, Guid Conversation);

internal sealed class ParticipantPolicy : IServerTrustedChatAccessPolicy
{
    public ValueTask<bool> AuthorizeAsync(ServerTrustedAccessContext context, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(context.Participant is not null);
}
