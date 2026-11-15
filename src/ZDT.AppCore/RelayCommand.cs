using System.Windows.Input;

namespace L12.App;

/// <summary>Simple ICommand for wiring buttons to methods.</summary>
public sealed class RelayCommand : ICommand
{
    /// <summary>
    /// Where every command's CanExecuteChanged subscriptions go. The platform sets it once at
    /// startup (WPF: CommandManager). Subscriptions are forwarded rather than kept here, because
    /// WPF holds them weakly — a static event of our own would keep every view the shell has
    /// thrown away alive through its buttons. Left null, nothing is ever re-queried, which is
    /// what a harness without a UI wants.
    /// </summary>
    public static ICommandRefresh? Requery { get; set; }

    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute()) { }

    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);

    public event EventHandler? CanExecuteChanged
    {
        add { if (value != null) Requery?.Subscribe(value); }
        remove { if (value != null) Requery?.Unsubscribe(value); }
    }
}
