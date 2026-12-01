using System.Threading.Tasks;
using UnityEngine;

namespace Companion.Apps.Compass
{
    /// <summary>Compass's fire-and-forget work (a page's answer, a photo) runs on: its failures are logged, never lost.</summary>
    internal static class TaskExtensions
    {
        /// <summary>Lets <paramref name="task"/> run on its own, logging the exception if it fails.</summary>
        public static void Forget(this Task task)
        {
            if (task == null) return;
            if (task.IsCompleted)
            {
                if (task.IsFaulted) Debug.LogException(task.Exception);
                return;
            }
            task.ContinueWith(t => Debug.LogException(t.Exception), TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
        }
    }
}
