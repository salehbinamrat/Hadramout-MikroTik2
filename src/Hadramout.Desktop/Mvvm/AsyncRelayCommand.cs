using System.Windows.Input;

namespace Hadramout.Desktop.Mvvm;

/// <summary>
/// Reentrancy-safe, cancellation-aware async ICommand that replaces unsafe async void UI handlers.
/// </summary>
public sealed class AsyncRelayCommand : ObservableObject, ICommand, IDisposable
{
    private readonly Func<CancellationToken, Task> execute;
    private readonly Func<bool>? canExecute;
    private readonly Action<Exception>? onError;
    private readonly Action? onCanceled;
    private CancellationTokenSource? currentCancellation;
    private bool isRunning;
    private bool disposed;

    public AsyncRelayCommand(
        Func<CancellationToken, Task> execute,
        Func<bool>? canExecute = null,
        Action<Exception>? onError = null,
        Action? onCanceled = null)
    {
        ArgumentNullException.ThrowIfNull(execute);
        this.execute = execute;
        this.canExecute = canExecute;
        this.onError = onError;
        this.onCanceled = onCanceled;
    }

    public event EventHandler? CanExecuteChanged;

    public bool IsRunning
    {
        get => isRunning;
        private set
        {
            if (SetProperty(ref isRunning, value))
            {
                RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanExecute(object? parameter) =>
        !disposed && !IsRunning && (canExecute?.Invoke() ?? true);

    public void Execute(object? parameter)
    {
        if (CanExecute(parameter))
        {
            _ = ExecuteAsync();
        }
    }

    public async Task ExecuteAsync()
    {
        if (!CanExecute(null))
        {
            return;
        }

        using var cts = new CancellationTokenSource();
        currentCancellation = cts;
        IsRunning = true;

        try
        {
            await execute(cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            onCanceled?.Invoke();
        }
        catch (Exception ex)
        {
            onError?.Invoke(ex);
        }
        finally
        {
            if (ReferenceEquals(currentCancellation, cts))
            {
                currentCancellation = null;
            }

            IsRunning = false;
        }
    }

    public void Cancel()
    {
        CancellationTokenSource? cts = currentCancellation;
        if (cts is not null && !cts.IsCancellationRequested)
        {
            try
            {
                cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Operation already completed and disposed its token source.
            }
        }
    }

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        Cancel();
        RaiseCanExecuteChanged();
    }
}
