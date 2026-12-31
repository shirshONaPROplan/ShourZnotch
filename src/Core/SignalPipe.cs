using System.IO;
using System.IO.Pipes;

namespace ShourZnotch.Core;

/// A named pipe that only this Windows account can open. Each connection sends one line of at most 64 KB.
public sealed class SignalPipe : IDisposable
{
    public const int MaxLine = 64 * 1024;
    static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(2);

    readonly string _name;
    readonly Action<byte[]> _received;
    readonly Action<string> _log;
    readonly CancellationTokenSource _stop = new();

    /// received is called on a background thread, without the line break.
    public SignalPipe(string name, Action<byte[]> received, Action<string> log)
    {
        _name = name;
        _received = received;
        _log = log;
        // two waiting ends, so that hooks firing together do not have to queue
        for (int i = 0; i < 2; i++) _ = Task.Run(Listen);
    }

    async Task Listen()
    {
        var token = _stop.Token;
        while (!token.IsCancellationRequested)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(_name, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly, MaxLine, 0);
                await pipe.WaitForConnectionAsync(token).ConfigureAwait(false);
                if (await ReadLine(pipe, token).ConfigureAwait(false) is { } line) _received(line);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
            catch (OperationCanceledException) { }                  // a sender that connected and then said nothing
            catch (Exception ex)
            {
                _log($"Signal pipe: {ex.Message}");
                try { await Task.Delay(2000, token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }
    }

    static async Task<byte[]?> ReadLine(Stream pipe, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(ReadLimit);
        var line = new MemoryStream();
        var buffer = new byte[4096];
        while (true)
        {
            int read = await pipe.ReadAsync(buffer, limit.Token).ConfigureAwait(false);
            if (read == 0) break;
            int end = Array.IndexOf(buffer, (byte)'\n', 0, read);
            line.Write(buffer, 0, end < 0 ? read : end);
            if (line.Length > MaxLine) return null;
            if (end >= 0) break;
        }
        return line.Length == 0 ? null : line.ToArray();
    }

    public void Dispose() => _stop.Cancel();
}
