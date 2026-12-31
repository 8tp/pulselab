using System.Windows;
using PulseLab.Core;

namespace PulseLab.App.Views;

/// <summary>One reader per page. Cancel obsolete scans, especially before recording starts.</summary>
internal sealed class HistoryReader
{
    private CancellationTokenSource? _pending;

    public void Cancel()
    {
        _pending?.Cancel();
        _pending?.Dispose();
        _pending = null;
    }

    public async Task<IReadOnlyList<RunSummary>> Read(FrameworkElement page, string directory)
    {
        Cancel();
        // Detached preview pages render synchronously, without a dispatcher loop.
        if (!page.IsLoaded) return RunStore.LoadDirectory(directory);
        _pending = new();
        var token = _pending.Token;
        var runs = await RunStore.LoadDirectoryAsync(directory, token);
        token.ThrowIfCancellationRequested();
        return runs;
    }
}
