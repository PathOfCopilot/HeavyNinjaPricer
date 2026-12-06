using System;
using System.IO;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using NAudio.Wave;

namespace NinjaPricer;

internal sealed class DropSoundQueue : IDisposable
{
    private readonly record struct Alert(string Path, float Volume);

    private readonly Channel<Alert> _alerts = Channel.CreateUnbounded<Alert>();
    private readonly CancellationTokenSource _shutdown = new();
    private readonly Action<string> _logError;
    private readonly Task _worker;

    public DropSoundQueue(Action<string> logError)
    {
        _logError = logError;
        var cancellation = _shutdown.Token;
        _worker = Task.Run(() => PlayAlerts(cancellation));
    }

    public bool TryEnqueue(string path, float volume) =>
        File.Exists(path) && _alerts.Writer.TryWrite(new Alert(path, volume));

    public void ClearPending()
    {
        while (_alerts.Reader.TryRead(out _)) { }
    }

    public void Dispose()
    {
        if (_alerts.Writer.TryComplete())
            _ = ShutDown();
    }

    private async Task ShutDown()
    {
        try
        {
            await _shutdown.CancelAsync().ConfigureAwait(false);
            await _worker.ConfigureAwait(false);
        }
        finally
        {
            _shutdown.Dispose();
        }
    }

    private async Task PlayAlerts(CancellationToken cancellation)
    {
        try
        {
            await foreach (var alert in _alerts.Reader.ReadAllAsync(cancellation).ConfigureAwait(false))
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    await PlayToEnd(alert, cancellation).ConfigureAwait(false);
                }
                catch (Exception exception) when (!cancellation.IsCancellationRequested)
                {
                    _logError($"Could not play the drop alert '{Path.GetFileName(alert.Path)}': {exception.Message}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }
    }

    private static async Task PlayToEnd(Alert alert, CancellationToken cancellation)
    {
        using var recording = new AudioFileReader(alert.Path) { Volume = alert.Volume };
        using var output = new WaveOutEvent();
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        output.PlaybackStopped += (_, args) =>
        {
            if (args.Exception != null)
                stopped.TrySetException(args.Exception);
            else
                stopped.TrySetResult();
        };

        output.Init(recording);
        output.Play();
        await stopped.Task.WaitAsync(cancellation).ConfigureAwait(false);
    }
}
