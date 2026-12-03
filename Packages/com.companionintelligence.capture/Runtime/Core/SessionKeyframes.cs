using System;
using System.Collections.Generic;

namespace Companion.Capture
{
    /// Which keyframes of a session a viewer asks for. `GET /sessions/:id` lists the indices the session holds
    /// (`keyframeIndices`): a keyframe whose upload failed leaves a gap, so 0 to keyframeCount - 1 can name a frame that is
    /// not there while the last ones are never asked for. A server older than contract version 1 lists none; then the
    /// indices are counted from keyframeCount, and a thumbnail whose frame answers 404 asks for the next index instead.
    public sealed class SessionKeyframes
    {
        /// Indices one thumbnail tries after its own answered 404, at most.
        public const int MaxSteps = 8;

        private readonly int[] _indices;

        private SessionKeyframes(int[] indices, bool listed)
        {
            _indices = indices;
            Listed = listed;
        }

        /// True when the server listed the indices; false when they were counted from keyframeCount.
        public bool Listed { get; }

        /// The indices, ascending.
        public IReadOnlyList<int> Indices => _indices;

        /// The keyframes of a `GET /sessions/:id` reply (null when it failed), or 0 to <paramref name="keyframeCount"/> - 1
        /// when the reply lists none.
        public static SessionKeyframes From(string sessionJson, int keyframeCount)
        {
            if (ScanServer.TryParseKeyframeIndices(sessionJson, out int[] listed)) return new SessionKeyframes(listed, true);
            int count = Math.Max(0, Math.Min(keyframeCount, ScanServer.MaxKeyframesPerSession));
            var counted = new int[count];
            for (int i = 0; i < count; i++) counted[i] = i;
            return new SessionKeyframes(counted, false);
        }

        /// True when a keyframe fetch that answered <paramref name="status"/> should try the next index: the frame is not
        /// there (404). Any other failure would fail the same way for the next one.
        public static bool TriesTheNext(long status)
        {
            return status == 404;
        }

        /// The indices thumbnail <paramref name="slot"/> of <paramref name="slots"/> asks for, in order: its own, spread evenly
        /// from the first keyframe to the last, then the ones after it, for as long as each answers 404, up to the next
        /// thumbnail's own index and at most MaxSteps more. Counted indices step through every index after their own,
        /// since a gap moves the frames held to higher ones. Empty when the session has no keyframes.
        public IReadOnlyList<int> Candidates(int slot, int slots)
        {
            var result = new List<int>();
            int n = _indices.Length;
            if (n == 0 || slots <= 0 || slot < 0 || slot >= slots) return result;
            int position = PositionOf(slot, slots, n);
            int own = _indices[position];
            int limit = slot + 1 < slots ? _indices[PositionOf(slot + 1, slots, n)] : ScanServer.MaxKeyframesPerSession;
            result.Add(own);
            if (Listed)
            {
                for (int p = position + 1; p < n && _indices[p] < limit && result.Count <= MaxSteps; p++) result.Add(_indices[p]);
            }
            else
            {
                for (int index = own + 1; index < limit && result.Count <= MaxSteps; index++) result.Add(index);
            }
            return result;
        }

        /// Where thumbnail `slot` falls in a list of `n`: the first and the last keyframe at the ends, the rest evenly
        /// between, rounded as the viewer always did (Mathf.RoundToInt, to even).
        private static int PositionOf(int slot, int slots, int n)
        {
            if (slots == 1) return 0;
            return (int)Math.Round(slot * (n - 1) / (double)(slots - 1));
        }
    }
}
