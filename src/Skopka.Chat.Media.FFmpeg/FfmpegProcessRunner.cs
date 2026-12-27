using System.ComponentModel;
using System.Diagnostics;

namespace Skopka.Chat.Media.FFmpeg;

internal sealed record FfmpegInvocation(
    string ExecutablePath,
    string WorkingDirectory,
    IReadOnlyList<string> Arguments,
    TimeSpan Timeout);

internal interface IFfmpegProcessRunner
{
    ValueTask<int> RunAsync(FfmpegInvocation invocation, CancellationToken cancellationToken);
}

internal sealed class FfmpegProcessRunner : IFfmpegProcessRunner
{
    public async ValueTask<int> RunAsync(FfmpegInvocation invocation, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var startInfo = new ProcessStartInfo
        {
            FileName = invocation.ExecutablePath,
            WorkingDirectory = invocation.WorkingDirectory,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in invocation.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = new Process { StartInfo = startInfo };
        try
        {
            if (!process.Start())
            {
                throw new MediaPreparationException("Media processor could not be started.");
            }
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            throw new MediaPreparationException("Media processor could not be started.");
        }

        process.StandardInput.Close();
        using var output = process.StandardOutput;
        using var error = process.StandardError;
        using var timeout = new CancellationTokenSource(invocation.Timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            var stdout = output.BaseStream.CopyToAsync(Stream.Null, linked.Token);
            var stderr = error.BaseStream.CopyToAsync(Stream.Null, linked.Token);
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            await AwaitDrainsAsync(stdout, stderr, linked.Token).ConfigureAwait(false);
            return process.ExitCode;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            TryKill(process);
            throw new MediaPreparationException("Media processing timed out.");
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
    }

    internal static async Task AwaitDrainsAsync(Task stdout, Task stderr, CancellationToken cancellationToken)
    {
        try
        {
            // A descendant can inherit the pipes and keep them open after the parent has exited.
            await Task.WhenAll(stdout, stderr).WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Ignore a closed pipe, but never turn cancellation into a successful preparation.
            cancellationToken.ThrowIfCancellationRequested();
        }
    }

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
        }
        catch (SystemException)
        {
        }
    }
}
