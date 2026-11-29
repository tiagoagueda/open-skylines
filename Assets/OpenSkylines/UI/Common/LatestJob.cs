using System;
using System.Threading;
using System.Threading.Tasks;

namespace OpenSkylines.UI
{
    /// <summary>
    /// Work a screen runs off the main thread where only the newest request
    /// matters, such as the new-game screen's map preview (issue #815):
    /// asking again cancels the one before, whose result is never given. The
    /// screen calls <see cref="Run"/> and polls <see cref="TryTake"/> from the
    /// main thread; the work must not touch Unity objects.
    /// </summary>
    public sealed class LatestJob<T>
    {
        Task<T> m_Task;
        CancellationTokenSource m_Cancel;

        /// <summary>True while a result is still to be taken.</summary>
        public bool Pending => m_Task != null;

        /// <summary>Starts <paramref name="work"/> on a worker, giving up on whatever ran before. It should check its token now and then.</summary>
        public void Run(Func<CancellationToken, T> work)
        {
            Cancel();
            m_Cancel = new CancellationTokenSource();
            CancellationToken token = m_Cancel.Token;
            m_Task = Task.Run(() => work(token), token);
        }

        /// <summary>
        /// True once, when the newest work has ended: with its
        /// <paramref name="result"/>, or with the <paramref name="error"/> it threw.
        /// </summary>
        public bool TryTake(out T result, out Exception error)
        {
            result = default;
            error = null;
            Task<T> task = m_Task;
            if (task == null || !task.IsCompleted) return false;
            m_Task = null;
            if (task.IsCanceled) return false;
            if (task.IsFaulted) error = task.Exception.GetBaseException();
            else result = task.Result;
            return true;
        }

        /// <summary>Gives up on the work in progress.</summary>
        public void Cancel()
        {
            m_Cancel?.Cancel();
            m_Cancel = null;
            m_Task = null;
        }
    }
}
