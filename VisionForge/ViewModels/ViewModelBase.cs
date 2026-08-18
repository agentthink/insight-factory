using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace VisionForge.ViewModels
{
    public abstract class ViewModelBase : INotifyPropertyChanged
    {
            // 属性变更事件，WPF 绑定引擎会订阅此事件
            public event PropertyChangedEventHandler? PropertyChanged;

        // 通用属性设置器：先比较旧值与新值，只有真正变化时才赋值并通知
        // [CallerMemberName] 自动取调用方属性名，调用时无需手写 name
        protected bool SetProperty<T>(ref T field, T value, [CallerMemberName] string? name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            return true;
        }

        // 手动触发属性变更通知（用于计算属性等场景）
        protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
