using Companion.Geo.History;
using Companion.Geo.Unity;

namespace Companion.Apps.Compass
{
    /// <summary>
    /// What Compass's pages say when the user's Memory cannot be read, by how Compass reads it: with the Companion Account's
    /// sign-in (CI Portal, read only: history, places and photos) or with a Memory key typed in.
    /// </summary>
    internal static class MemoryWords
    {
        /// <summary>History, search and the kinds of memory with no Memory to read.</summary>
        public const string NotConfigured =
            "Your history comes from your Companion Memory. Sign in with your Companion Account in Settings and pick your Memory, " +
            "or set its address and a read-only key there (Memory address, Memory key), or give them at launch.";

        /// <summary>Memory refused the credentials: what to do about it.</summary>
        public static string Refused(MemoryConnection memory) =>
            memory != null && memory.UsesPortalSignIn
                ? "Your Memory refused your sign-in. Sign in again in Settings > Companion Account."
                : "Your Memory refused the key. Set another in Settings > Memory key.";

        /// <summary>Memory refused a question as outside what the sign-in may read.</summary>
        public static string OutsideTheSignIn(string what) =>
            what + " needs a Memory key: your Companion Account's sign-in reads history, places and photos only.";

        /// <summary>Why an answer failed, in words for a page (lower case, to follow "Couldn't …: ").</summary>
        public static string Explain<T>(MemoryAnswer<T> answer, MemoryConnection memory)
        {
            if (answer.IsUnauthenticated)
            {
                string refused = Refused(memory);
                return char.ToLowerInvariant(refused[0]) + refused.Substring(1);
            }
            return answer.Error ?? "no answer";
        }
    }
}
