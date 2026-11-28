using System;

namespace QuickNote.Cs.Services
{
    /// <summary>托盘服务：图标 / 气泡 / 暂停态 / 三个菜单意图。</summary>
    public interface ITrayService : IDisposable
    {
        void ShowInfo(string title, string text);
        void SetPaused(bool paused);
        bool IsPaused { get; }
        event Action ShowMainRequested;
        event Action SettingsRequested;
        event Action ExitRequested;
    }
}
