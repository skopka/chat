# Adaptable UI

The 0.15.0 browser target is exercised as a published standalone WASM
application, not inferred from component availability. UI.Blazor references the
Components.Web package instead of the ASP.NET Core shared framework. Use
[Client.Browser and the runnable sample](browser.md) for actual browser E2EE;
never prerender decrypted components or use Blazor Server for this integration.
This prohibition applies to the E2EE UI packages only. The separate server-trusted mode, in which the server
already reads every message, ships its own Blazor Server components with prerender; see
[server-trusted.md](server-trusted.md).

`Skopka.Chat.UI.Core`, `Skopka.Chat.UI.Blazor` and `Skopka.Chat.UI.Maui` are optional client-side packages. They never run on the server and do not change the protocol-v1 envelope. Their timeline projects content-v1 text/reactions, content-v2 attachment manifests and author-validated content-v3 edits already authenticated by Client.

## Package boundary

```mermaid
flowchart LR
    Blazor[Skopka.Chat.UI.Blazor] --> Core[Skopka.Chat.UI.Core]
    Maui[Skopka.Chat.UI.Maui] --> Core
    Core --> Client[Skopka.Chat.Client]
    Client --> Protocol[Skopka.Chat.Protocol]
    Host[Host application] --> Blazor
    Host --> Maui
    Host --> Sender[IChatContentSender implementation]
    Sender --> Client
    Sender --> Transport[IChatTransport / host transport]
```

`ChatViewModel` owns an in-memory `Timeline` containing text and attachment items, a legacy text-only `Messages` view, bounded composer draft, reply/edit target and generic command-failure state. It accepts only `ReceivedChatContent`, so a host should call `ChatReceiver.ReceiveContentAsync` before `Apply`. It does not decrypt envelopes/files, upload ciphertext, enumerate devices, choose a transport, store history or log failures.

`IChatContentSender` is the replaceable host boundary. The repository's standard `MultiDeviceChatContentSender` composes `ChatMultiDeviceSender` and a local-echo committer. For one logical event that path:

1. keep the supplied `ChatContentId` stable;
2. enumerates current active peer and sibling devices through the authenticated directory;
3. create a distinct `MessageId` and encrypted envelope for each device;
4. stores the exact plan before network I/O and submits the envelopes with normal idempotency handling;
5. return `ChatContentSendResult.Success` with a matching authenticated local echo, or `ChatContentSendResult.Failed` for an expected bounded failure.

Unexpected programming failures and caller cancellation may still throw. Do not copy remote response bodies, plaintext or access tokens into exception messages or telemetry.

## Blazor component

Add the two coordinated packages and place the component in a Blazor page:

```razor
@using Skopka.Chat.UI
@using Skopka.Chat.UI.Blazor
@using Skopka.Chat.Client
@using Skopka.Chat.Protocol

<SkopkaChat ViewModel="Chat"
            CssClass="my-chat"
            Strings="RussianStrings"
            ReactionChoices="MyReactions"
            ForwardRequested="ChooseForwardTarget"
            AttachmentSender="SendBrowserAttachmentAsync"
            AttachmentDownloadRequested="DownloadAndDecrypt" />

@code {
    [Parameter, EditorRequired]
    public ChatViewModel Chat { get; set; } = null!;

    private static readonly SkopkaChatStrings RussianStrings = SkopkaChatStrings.Default with
    {
        EmptyConversation = "Сообщений пока нет",
        ComposerPlaceholder = "Напишите сообщение",
        Send = "Отправить",
        Reply = "Ответить",
        Forward = "Переслать",
        Edit = "Изменить",
        Edited = "изменено",
        EditingMessage = "Редактирование сообщения",
        EditingCaption = "Редактирование подписи",
        Save = "Сохранить",
    };

    private static readonly IReadOnlyList<string> MyReactions = ["👍", "🔥", "❤️"];

    private async Task ChooseForwardTarget(ProjectedChatMessage message)
    {
        ConversationId? target = await ShowConversationPickerAsync();
        if (target is not null)
        {
            await Chat.ForwardAsync(message.ContentId, target.Value);
        }
    }
}
```

The default Edit action is visible only for projected items whose authenticated `SenderUserId` equals `ChatViewModel.CurrentUserId`. `BeginEdit` reuses the composer for a text body or attachment caption, while preserving the prior unsent draft/reply state until save or cancel:

For product-owned mention autocomplete, pass the optional synchronous mention
resolver to `ChatViewModel`. It maps visible draft aliases to stable `ChatMention`
targets immediately before the immutable send content is created. The callback sees
plaintext and must not log it. It is not invoked for edit events. Forwarding drops
structured targets even when copied visible text still contains an `@name` token.

```csharp
chat.BeginEdit(ownItem.ContentId);
chat.SetDraftText("corrected text");
bool saved = await chat.TrySendDraftAsync();
```

Saving emits a new `ChatEditContent`; it never mutates the original server row. `IsEdited`/`EditedAt` identify the selected edit in projection. Empty attachment-caption input is encoded as a canonical clear operation. Blank text edits, another user's items, unchanged values and wrong target types are rejected or not sent. See [ADR 0013](adr/0013-encrypted-message-edits.md).

The package uses CSS isolation. A normal Blazor application includes referenced-library isolated styles through its generated application stylesheet. Scope brand overrides with `CssClass` or set custom properties through `Style`:

```css
.my-chat {
    --skopka-chat-background: #101418;
    --skopka-chat-surface: #182028;
    --skopka-chat-own-surface: #153c32;
    --skopka-chat-text: #f7fafc;
    --skopka-chat-muted: #a0aec0;
    --skopka-chat-accent: #52b788;
    --skopka-chat-border: #2d3748;
    --skopka-chat-radius: 1.1rem;
    --skopka-chat-font: Inter, system-ui, sans-serif;
    --skopka-chat-max-width: 64rem;
}
```

The standard composer shows a photo/video picker only when `AttachmentSender` is supplied. Its unchecked default uses media `Auto` mode; the user can select “Send as file” for byte-exact `File` mode. The callback owns browser stream limits and maps the selection to `Skopka.Chat.Media`; see [media.md](media.md) for the prepare → encrypt → upload example. Applications can omit the callback or replace `ComposerTemplate` to provide a different picker and policy.

### Timeline behavior

Serve the package's static assets under `_content/Skopka.Chat.UI.Blazor/`. The optional `chatTimeline.js`
module observes element sizes locally. A new conversation starts at the end. New rows and composer size changes
keep the last message visible while the reader is within 32 CSS pixels of the bottom. Scrolling up pauses following.
Prepending older messages preserves the first retained row's position. Use a stable keyed root element for a
custom message template. Native scrolling still works without the module.

With more than 192 loaded messages the default interactive component mounts 32 rows in
WebAssembly and 64 over an interactive server circuit. WebAssembly recycles cards as they
leave the window. A DOM element can represent a different message after scrolling.
Resolve actions and lookups by logical content ID. Avoid holding references to rendered elements.
The browser estimates the height outside that window and uses measured positions inside it.
For very long histories the browser scales the off-screen spacers to stay within layout limits.
Visible rows retain their measured heights. Scrollbar positions are approximate.
The component preserves the reading position when a single arrival or a burst first takes
the list above the threshold. Fast scrollbar jumps can briefly wait for new rows.
Browser find, print and select-all can only see mounted rows. For complete results use the host's
history or search feature. Custom row or attachment templates, static rendering, and failure to load
the module use the full list. Tab and Shift+Tab move through the mounted controls and scrolling
updates the window as focus advances. An exceptionally tall viewport that fits the whole window
falls back to the full list.
The model still holds all loaded events. Page and limit the history in the host.
When replacing a large conversation, unmount the previous chat before building the new
model. The browser sample clears its model, calls `StateHasChanged()` and awaits `Task.Yield()`
before replaying the next history. This lets the parent release references from its previous
render tree. It does not erase managed memory or force WebAssembly to shrink its heap.

The default composer validates UTF-8 length and blocks submission of an older draft while the displayed input
is invalid. The default timeline avoids re-rendering on each keystroke. Custom templates can still depend on the draft.

## MAUI control

`SkopkaChatView` is the native equivalent over the same `ChatViewModel`:

```xml
<chat:SkopkaChatView
    ViewModel="{Binding Chat}"
    Strings="{Binding ChatStrings}"
    ReactionChoices="{Binding Reactions}"
    ForwardRequested="{Binding ForwardRequested}"
    AttachmentSendRequested="{Binding AttachmentSendRequested}"
    AttachmentDownloadRequested="{Binding AttachmentDownloadRequested}"
    LoadOlderRequested="{Binding LoadOlderRequested}" />
```

The default timeline is a virtualized `CollectionView`. `MauiChatPresentation` keeps wrapper identities stable by `ChatContentId`, updates them on the MAUI dispatcher and reports prepend/change information so the view can preserve the scroll anchor or auto-scroll only when the user is already near the end. XAML uses compiled bindings; custom data templates should declare their own `x:DataType` to keep trimming/AOT behavior predictable.

Notifications queued before the dispatcher runs share one refresh. `DiffApplied` describes
the resulting snapshot. Use the event journal to track individual deliveries.

The control exposes `MessageTemplate`, `AttachmentTemplate`, `ComposerTemplate` and `EmptyTemplate`, localized `MauiChatStrings`, reaction commands and overridable light/dark resources. Default bubbles include reply, forward, reaction, edit and authenticated-download actions. All file, forward and page-loading operations are host callbacks with generic failure state. A callback never causes an attachment URI/path to be opened automatically.

History remains outside UI. A MAUI host normally connects `LoadOlderRequested` to `ChatHistoryPager.LoadPreviousAsync` and gives `ChatSyncCoordinator` the same idempotent projection registry. See [maui.md](maui.md) for lifecycle, SecureStorage and file handling.

In 0.22.0, a pending attachment selection is ignored if the control is disposed or now
shows a different view model. The host still owns cleanup of files or uploads created by its callback.

## Replacement levels

- `MessageTemplate` replaces every message bubble while retaining the standard timeline and composer.
- `AttachmentTemplate` replaces every attachment card; `AttachmentDownloadRequested` delegates authenticated retrieval/decryption to the host.
- `ComposerTemplate` replaces the composer, including the optional media picker, while retaining the timeline.
- `EmptyTemplate` replaces the empty state.
- `SenderLabel` and `TimeFormatter` control identity and timestamp presentation.
- `ReactionChoices`, edit labels/markers in `SkopkaChatStrings`, CSS variables and `AdditionalAttributes` customize the standard components.
- An application can ignore both framework adapters and bind Avalonia, another native toolkit or custom web controls directly to `ChatViewModel`.

Templates receive decrypted managed strings. Razor text expressions HTML-encode by default; using `MarkupString`, raw DOM APIs or third-party renderers makes escaping the host's responsibility.

## Deliberate limits

The components are a conversation surface, not a product shell. They do not provide routing, authentication, contacts, conversation selection, device verification dialogs, protected history, notifications, push/background execution, automatic attachment previews or cross-device history synchronization. MAUI provides timeline virtualization. The current Blazor source also windows the standard interactive timeline. The default attachment card never embeds remote media; the host retrieves and authenticates it. The default forward action raises a callback so the host can choose a target conversation; it never invents one, and attachment forwarding is not implemented.

Drafts, edit buffers, pre-edit composer state, reply previews and projected messages are plaintext managed strings and cannot be reliably zeroed. Keep component lifetime and browser/server logs bounded, use protected local persistence where needed, review Blazor Server circuit exposure, and never treat E2EE as local-at-rest protection.
