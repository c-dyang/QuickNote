using System;
using System.IO;
using System.Text;

namespace QuickNote.Cs
{
    /// <summary>
    /// 最小日志：%LOCALAPPDATA%\QuickNote\logs\quicknote-cs.log。
    /// 不写 exe 目录 —— 常驻程序可能被放到 Program Files 一类的只读位置。
    /// stdout 只在 selftest 里由 SelfTestRunner 直接写，日志本身一律不污染 stdout。
    /// </summary>
    internal static class Log
    {
        private static readonly object Gate = new object();
        private static readonly string LogPath;

        static Log()
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "QuickNote", "logs");
                Directory.CreateDirectory(dir);
                LogPath = Path.Combine(dir, "quicknote-cs.log");
            }
            catch
            {
                LogPath = null;
            }
        }

        public static string FilePath { get { return LogPath; } }

        public static void Info(string msg) { Write("INFO ", msg); }
        public static void Warn(string msg) { Write("WARN ", msg); }
        public static void Error(string msg) { Write("ERROR", msg); }

        private static void Write(string level, string msg)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")
                          + " [" + level + "] " + msg;
            if (LogPath == null) return;
            try
            {
                lock (Gate)
                {
                    File.AppendAllText(LogPath, line + Environment.NewLine, Encoding.UTF8);
                }
            }
            catch { /* 日志失败绝不能影响主流程 */ }
        }
    }
}
