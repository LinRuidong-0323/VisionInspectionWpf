using System;
using System.Threading;
using System.Threading.Tasks;

namespace VisionInspection.Services
{
    /// <summary>
    /// 串行调度连续检测任务，负责取消、暂停、异常恢复和后台线程释放。
    /// </summary>
    public sealed class InspectionScheduler : IDisposable
    {
        private readonly object _syncRoot = new object();
        private readonly ManualResetEventSlim _pauseGate = new ManualResetEventSlim(true);
        private CancellationTokenSource _cancellationSource;
        private Task _workerTask;
        private bool _disposed;

        /// <summary>单次检测异常后通知调用方记录日志。</summary>
        public event Action<Exception, int> CycleFailed;

        /// <summary>后台检测线程完全退出后通知调用方。</summary>
        public event Action Stopped;

        public bool IsRunning
        {
            get
            {
                lock (_syncRoot)
                {
                    return _workerTask != null && !_workerTask.IsCompleted;
                }
            }
        }

        /// <summary>启动串行检测循环；已运行时不重复创建后台线程。</summary>
        public bool Start(Action<CancellationToken> runOnce, TimeSpan interval)
        {
            if (runOnce == null) throw new ArgumentNullException(nameof(runOnce));

            lock (_syncRoot)
            {
                ThrowIfDisposed();
                if (_workerTask != null && !_workerTask.IsCompleted) return false;

                var cancellationSource = new CancellationTokenSource();
                _cancellationSource = cancellationSource;
                _pauseGate.Set();
                var effectiveInterval = interval <= TimeSpan.Zero ? TimeSpan.FromMilliseconds(1) : interval;
                _workerTask = Task.Factory.StartNew(
                    () => RunLoopAsync(runOnce, effectiveInterval, cancellationSource),
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default).Unwrap();
                return true;
            }
        }

        public bool Pause()
        {
            lock (_syncRoot)
            {
                if (!IsWorkerActive()) return false;
                _pauseGate.Reset();
                return true;
            }
        }

        public bool Resume()
        {
            lock (_syncRoot)
            {
                if (!IsWorkerActive()) return false;
                _pauseGate.Set();
                return true;
            }
        }

        /// <summary>请求停止，不阻塞调用线程；返回的任务表示后台线程已经释放。</summary>
        public Task StopAsync()
        {
            lock (_syncRoot)
            {
                if (!IsWorkerActive()) return Task.CompletedTask;
                _cancellationSource?.Cancel();
                _pauseGate.Set();
                return _workerTask;
            }
        }

        private async Task RunLoopAsync(Action<CancellationToken> runOnce, TimeSpan interval,
            CancellationTokenSource cancellationSource)
        {
            var cancellationToken = cancellationSource.Token;
            var retryCount = 0;
            try
            {
                while (!cancellationToken.IsCancellationRequested)
                {
                    try
                    {
                        _pauseGate.Wait(cancellationToken);
                        runOnce(cancellationToken);
                        retryCount = 0;
                        await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (Exception ex)
                    {
                        retryCount = Math.Min(retryCount + 1, 3);
                        RaiseCycleFailed(ex, retryCount);
                        await Task.Delay(TimeSpan.FromMilliseconds(200 * retryCount), cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // 正常取消，不记为异常。
            }
            finally
            {
                lock (_syncRoot)
                {
                    if (ReferenceEquals(_cancellationSource, cancellationSource))
                        _cancellationSource = null;
                }
                cancellationSource.Dispose();
                RaiseStopped();
            }
        }

        private bool IsWorkerActive()
        {
            return _workerTask != null && !_workerTask.IsCompleted;
        }

        private void RaiseCycleFailed(Exception ex, int retryCount)
        {
            try { CycleFailed?.Invoke(ex, retryCount); }
            catch { /* 日志回调失败不能影响检测循环。 */ }
        }

        private void RaiseStopped()
        {
            try { Stopped?.Invoke(); }
            catch { /* UI 通知失败不能影响后台线程退出。 */ }
        }

        private void ThrowIfDisposed()
        {
            if (_disposed) throw new ObjectDisposedException(nameof(InspectionScheduler));
        }

        public void Dispose()
        {
            Task workerTask;
            lock (_syncRoot)
            {
                if (_disposed) return;
                _disposed = true;
                _cancellationSource?.Cancel();
                _pauseGate.Set();
                workerTask = _workerTask;
            }

            try { workerTask?.GetAwaiter().GetResult(); }
            finally { _pauseGate.Dispose(); }
        }
    }
}
