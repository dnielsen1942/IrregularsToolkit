using System.Text;

namespace Irregulars.Core.Telemetry;

/// <summary>
/// Follows a growing text file (like `tail -f`). Detects the game recreating Game.log
/// on launch and starts over from the top of the new file.
/// </summary>
public sealed class LogTailer : IDisposable
{
    private readonly string _path;
    private readonly TimeSpan _poll;
    private CancellationTokenSource? _cts;
    private Task? _loop;

    public LogTailer(string path, TimeSpan? poll = null)
    {
        _path = path;
        _poll = poll ?? TimeSpan.FromMilliseconds(250);
    }

    public string Path => _path;

    /// <summary>(line, isReplay)</summary>
    public event Action<string, bool>? LineRead;

    /// <summary>The file was recreated/truncated: a new game session started.</summary>
    public event Action? FileReset;

    public event Action<Exception>? Faulted;

    public void Start(bool replayExisting)
    {
        Stop();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        _loop = Task.Run(() => RunAsync(replayExisting, token), token);
    }

    public void Stop()
    {
        _cts?.Cancel();
        try { _loop?.Wait(1000); } catch { /* cancelled */ }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    private async Task RunAsync(bool replayExisting, CancellationToken token)
    {
        long position = -1;
        DateTime created = default;
        var decoder = Encoding.UTF8.GetDecoder();
        var partial = new StringBuilder();
        var buffer = new byte[64 * 1024];
        var chars = new char[Encoding.UTF8.GetMaxCharCount(buffer.Length)];
        var first = true;

        while (!token.IsCancellationRequested)
        {
            try
            {
                var fi = new FileInfo(_path);
                if (!fi.Exists)
                {
                    await Task.Delay(1000, token);
                    continue;
                }

                if (position < 0)
                {
                    created = fi.CreationTimeUtc;
                    position = replayExisting ? 0 : fi.Length;
                }
                else if (fi.CreationTimeUtc != created || fi.Length < position)
                {
                    created = fi.CreationTimeUtc;
                    position = 0;
                    partial.Clear();
                    decoder.Reset();
                    first = false;
                    FileReset?.Invoke();
                }

                if (fi.Length > position)
                {
                    using var fs = new FileStream(_path, FileMode.Open, FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete);
                    fs.Seek(position, SeekOrigin.Begin);
                    int read;
                    while ((read = await fs.ReadAsync(buffer, token)) > 0)
                    {
                        position += read;
                        var n = decoder.GetChars(buffer, 0, read, chars, 0);
                        for (var i = 0; i < n; i++)
                        {
                            var ch = chars[i];
                            if (ch == '\n')
                            {
                                var line = partial.ToString().TrimEnd('\r');
                                partial.Clear();
                                LineRead?.Invoke(line, first);
                            }
                            else partial.Append(ch);
                        }
                    }
                }

                // After the initial catch-up everything is live.
                first = false;
                await Task.Delay(_poll, token);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Faulted?.Invoke(ex);
                try { await Task.Delay(2000, token); } catch (OperationCanceledException) { return; }
            }
        }
    }

    public void Dispose() => Stop();
}
