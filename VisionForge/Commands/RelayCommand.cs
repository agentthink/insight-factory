using System.Windows.Input;

namespace VisionForge.Commands;

public sealed class RelayCommand : ICommand
{
    // 执行命令时实际要调用的方法（无参数委托）
    private readonly Action execute;
    // 判断命令是否可执行的委托，可为 null（null 表示永远可执行）
    private readonly Func<bool>? canExecute;

    // 构造函数：注入执行逻辑与可选的"可执行判断"逻辑
    public RelayCommand(Action execute, Func<bool>? canExecute = null)
    {
        this.execute = execute;
        this.canExecute = canExecute;
    }

    // 当命令的可执行状态发生变化时触发，WPF 的 CommandManager 会订阅此事件来刷新按钮的启用/禁用状态
    public event EventHandler? CanExecuteChanged;

    // 返回命令当前是否可执行：若未提供 canExecute 委托则默认可执行（返回 true）
    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;

    // 执行命令：直接调用注入的 execute 委托
    public void Execute(object? parameter) => execute();

    // 手动触发 CanExecuteChanged，用于当"可执行条件"发生变化时主动通知 UI 刷新（例如 CanSave 属性改变后调用）
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

