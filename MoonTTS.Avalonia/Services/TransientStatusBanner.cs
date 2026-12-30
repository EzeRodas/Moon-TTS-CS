using System;
using System.Threading;
using System.Threading.Tasks;

namespace MoonTTS.Avalonia.Services;

/* File Structure:
        - TransientStatusBanner (Class)
            - TransientStatusBanner(Action<string?> setMessage, int durationMs)
            - Show(string message) : void
            - Clear() : void
            - Dispose() : void
            - ClearAfterDelayAsync(CancellationTokenSource cts, CancellationToken token) : Task
*/

/* Reusable auto-clearing status banner timer replacing duplicated CTS/delay boilerplate across ViewModels */
public sealed class TransientStatusBanner : IDisposable
{
    private readonly Action<string?> _setMessage;
    private readonly int _durationMs;
    private readonly Lock _lock = new();
    private CancellationTokenSource? _activeCts;

    /* Initializes a banner controller updating the caller's message property for durationMs milliseconds */
    public TransientStatusBanner(Action<string?> setMessage, int durationMs = 5000)
    {
        _setMessage = setMessage ?? throw new ArgumentNullException(nameof(setMessage));
        _durationMs = durationMs;
    }

    /* Shows message immediately and restarts the auto-clear timer */
    public void Show(string message)
    {
        CancellationTokenSource cts;
        CancellationToken token;
        lock (_lock)
        {
            _activeCts?.Cancel();
            cts = new CancellationTokenSource();
            _activeCts = cts;
            token = cts.Token;
        }

        _setMessage(message);
        _ = ClearAfterDelayAsync(cts, token);
    }

    /* Clears any active message and cancels the running timer */
    public void Clear()
    {
        lock (_lock)
        {
            _activeCts?.Cancel();
            _activeCts = null;
        }
        _setMessage(null);
    }

    /* Cancels any pending clear timer without altering the message property */
    public void Dispose()
    {
        lock (_lock)
        {
            _activeCts?.Cancel();
            _activeCts = null;
        }
    }

    /* Waits for the banner timeout and clears the message only if not superseded */
    private async Task ClearAfterDelayAsync(CancellationTokenSource cts, CancellationToken token)
    {
        try
        {
            await Task.Delay(_durationMs, token);
            bool stillActive;
            lock (_lock)
            {
                stillActive = ReferenceEquals(_activeCts, cts) && !token.IsCancellationRequested;
            }
            if (stillActive)
                _setMessage(null);
        }
        catch (OperationCanceledException)
        {
            /* Superseded by a newer status message or explicit clear */
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(_activeCts, cts))
                    _activeCts = null;
            }
            cts.Dispose();
        }
    }
}
