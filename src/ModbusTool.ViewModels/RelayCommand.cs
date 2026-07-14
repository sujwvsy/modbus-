using System.Windows.Input;

namespace ModbusTool.ViewModels;

public sealed class RelayCommand : ICommand
{
    private readonly Func<Task>? _asyncExecute;
    private readonly Action? _execute;
    private readonly Func<bool>? _canExecute;
    private readonly Func<Exception, Task>? _onException;
    private readonly bool _allowConcurrentExecution;
    private bool _isRunning;

    public RelayCommand(Action execute, Func<bool>? canExecute = null, bool allowConcurrentExecution = false, Func<Exception, Task>? onException = null)
    {
        _execute = execute;
        _canExecute = canExecute;
        _allowConcurrentExecution = allowConcurrentExecution;
        _onException = onException;
    }

    public RelayCommand(Func<Task> execute, Func<bool>? canExecute = null, bool allowConcurrentExecution = false, Func<Exception, Task>? onException = null)
    {
        _asyncExecute = execute;
        _canExecute = canExecute;
        _allowConcurrentExecution = allowConcurrentExecution;
        _onException = onException;
    }

    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter)
    {
        return (_allowConcurrentExecution || !_isRunning) && (_canExecute?.Invoke() ?? true);
    }

    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter))
        {
            return;
        }

        try
        {
            _isRunning = true;
            RaiseCanExecuteChanged();
            if (_asyncExecute is not null)
            {
                await _asyncExecute();
            }
            else
            {
                _execute?.Invoke();
            }
        }
        catch (Exception ex)
        {
            if (_onException is not null)
            {
                await _onException(ex);
            }
        }
        finally
        {
            _isRunning = false;
            RaiseCanExecuteChanged();
        }
    }

    public void RaiseCanExecuteChanged()
    {
        CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
