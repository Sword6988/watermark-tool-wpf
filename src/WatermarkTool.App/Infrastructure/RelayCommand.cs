using System;
using System.Windows.Input;

namespace WatermarkTool.App.Infrastructure
{
    /// <summary>同步命令：把「能不能点」与「点了做什么」收在一处，视图只绑命令。</summary>
    public sealed class RelayCommand : ICommand
    {
        private readonly Action<object> _execute;
        private readonly Func<object, bool> _canExecute;

        public RelayCommand(Action execute, Func<bool> canExecute = null)
            : this(_ => execute(), canExecute == null ? (Func<object, bool>)null : _ => canExecute())
        {
        }

        public RelayCommand(Action<object> execute, Func<object, bool> canExecute = null)
        {
            _execute = execute ?? throw new ArgumentNullException(nameof(execute));
            _canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged;

        public bool CanExecute(object parameter) => _canExecute == null || _canExecute(parameter);

        public void Execute(object parameter) => _execute(parameter);

        /// <summary>由 ViewModel 在状态变化时显式调用（原版也没有 CommandManager 轮询）。</summary>
        public void Refresh() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
    }
}
