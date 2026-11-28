using System;

namespace QuickNote.Cs.Services
{
    /// <summary>全局热键服务：按名字注册，spec 形如 "ctrl+alt+q"。</summary>
    public interface IHotkeyService : IDisposable
    {
        bool Register(string name, string spec, Action callback);  // spec 形如 "ctrl+alt+q"
        void Unregister(string name);
        void Suspend();
        void Resume();
    }
}
