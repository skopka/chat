using System.Security.Cryptography;
using Skopka.Chat.Attachments;
using Skopka.Chat.ServerTrusted;

namespace LoadServer;

// Single-threaded model benchmark. No endpoints are exposed in this mode.
internal sealed class SyntheticFiles : IAttachmentStore, IServerTrustedAttachmentValidator
{
    private readonly Dictionary<AttachmentId, (StoredAttachment Metadata, byte[] Bytes)> _blobs = [];

    internal static byte[] Content(int index)
    {
        var data = new byte[index % 1000 == 0 ? 256 * 1024 : 256 + index % 3840];
        data.AsSpan().Fill((byte)('a' + index % 23));
        return data;
    }

    public ValueTask<ServerTrustedAttachmentVerdict> ValidateAsync(ServerTrustedAttachmentCandidate candidate,
        CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(candidate.DeclaredContentType == "text/plain" &&
            candidate.FileName.EndsWith(".txt", StringComparison.Ordinal) &&
            candidate.Content.Length is > 0 and <= 256 * 1024 &&
            !candidate.Content.Span.ContainsAnyExceptInRange((byte)'a', (byte)'z')
                ? ServerTrustedAttachmentVerdict.Accept("text/plain")
                : ServerTrustedAttachmentVerdict.Rejected);

    public ValueTask<StoredAttachment?> GetMetadataAsync(AttachmentId attachmentId, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(_blobs.TryGetValue(attachmentId, out var item) ? item.Metadata : null);

    public async ValueTask<AttachmentStoreResult> TryPutAsync(StoredAttachment attachment, Stream ciphertext,
        CancellationToken cancellationToken = default)
    {
        var bytes = new byte[checked((int)attachment.CiphertextLength)];
        await ciphertext.ReadExactlyAsync(bytes, cancellationToken);
        if (await ciphertext.ReadAsync(new byte[1], cancellationToken) != 0 ||
            !SHA256.HashData(bytes).AsSpan().SequenceEqual(attachment.CiphertextSha256.Span))
        {
            throw new InvalidOperationException("Synthetic upload mismatch.");
        }

        return _blobs.TryAdd(attachment.AttachmentId, (attachment, bytes))
            ? AttachmentStoreResult.Stored : AttachmentStoreResult.Conflict;
    }

    public ValueTask CopyToAsync(AttachmentId attachmentId, Stream destination, CancellationToken cancellationToken = default) =>
        destination.WriteAsync(_blobs[attachmentId].Bytes, cancellationToken);

    public ValueTask<bool> DeleteAsync(AttachmentId attachmentId, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(_blobs.Remove(attachmentId));

    public ValueTask<int> DeleteExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken = default) =>
        ValueTask.FromResult(0);
}
