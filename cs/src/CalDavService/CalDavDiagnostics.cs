using System;

namespace CalDavService;

/// <summary>
/// 2026-11-28：CalDAV 层的诊断出口。这个项目是独立库，不能直接依赖 QuickNote.Cs 的 Log，
/// 所以留一个静态 Sink，由宿主（QuickNote.Cs）在启动时装上 Log.Info / Log.Error。
/// 没装 Sink 时静默（不影响库的独立测试）。
/// </summary>
public static class CalDavDiagnostics
{
    /// <summary>普通信息（连接、耗时、条数）。</summary>
    public static Action<string> Info { get; set; }

    /// <summary>错误（异常全文）。</summary>
    public static Action<string> Error { get; set; }

    internal static void I(string message)
    {
        try { if (Info != null) Info(message); } catch { }
    }

    internal static void E(string message)
    {
        try { if (Error != null) Error(message); } catch { }
    }
}
