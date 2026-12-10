using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace WatermarkTool.App.Infrastructure
{
    /// <summary>
    /// 最小 <see cref="INotifyPropertyChanged"/> 实现：只做「值变了才通知」，
    /// 并顺带提供批量通知，避免一次参数改动触发几十次界面重排。
    /// </summary>
    public abstract class ObservableObject : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value;
            Raise(name);
            return true;
        }

        protected void Raise([CallerMemberName] string name = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }

        protected void Raise(params string[] names)
        {
            foreach (var name in names) Raise(name);
        }

        protected static string NameOf<T>(Expression<Func<T>> expr)
        {
            var body = expr.Body as MemberExpression;
            return body?.Member.Name ?? string.Empty;
        }
    }
}
