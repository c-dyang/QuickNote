using System;
using System.Collections.Concurrent;
using System.Windows.Threading;

namespace QuickNote.Cs.Services
{
    /// <summary>
    /// 外部打开队列（域 9）。
    ///
    /// 第二实例 / 文件关联 / 拖放都会把「要打开的文件」丢进来，而不是直接调 UI ——
    /// 那些调用点可能不在 Dispatcher 线程，而 <see cref="Enqueue"/> 是线程安全的。
    /// 真正分发由 200ms 的 <see cref="DispatcherTimer"/> 在 UI 线程做，一 tick 清空整队，
    /// 保证「同一批打开请求按入队顺序到达」。
    ///
    /// 本卡的验收只要求：API 存在，且 selftest 喂一条路径后真的能开出标签页。
    /// </summary>
    public sealed class OpenQueue : IDisposable
    {
        private readonly ConcurrentQueue<string> _queue = new ConcurrentQueue<string>();
        private readonly DispatcherTimer _timer;
        private bool _disposed;

        /// <summary>队列里有一条待打开路径时触发（UI 线程）。</summary>
        public event Action<string> PathReceived;

        public OpenQueue()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _timer.Tick += OnTick;
            _timer.Start();
        }

        /// <summary>待处理条数（selftest / 诊断用）。</summary>
        public int PendingCount
        {
            get { return _queue.Count; }
        }

        /// <summary>投递一条待打开路径；空白路径直接忽略。</summary>
        public void Enqueue(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return;
            _queue.Enqueue(path);
        }

        /// <summary>立刻排空队列（不等下一个 tick）。selftest 用。</summary>
        public void Flush()
        {
            OnTick(null, EventArgs.Empty);
        }

        private void OnTick(object sender, EventArgs e)
        {
            if (_disposed) return;

            string path;
            while (_queue.TryDequeue(out path))
            {
                var handler = PathReceived;
                if (handler == null) continue;

                try
                {
                    handler(path);
                }
                catch (Exception ex)
                {
                    Log.Error("OpenQueue：分发 " + path + " 失败：" + ex);
                }
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _timer.Stop();
                _timer.Tick -= OnTick;
            }
            catch { }
        }
    }
}
