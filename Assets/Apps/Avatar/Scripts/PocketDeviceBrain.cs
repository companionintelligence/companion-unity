#if COMPANION_POCKET_DEVICE || !UNITY_5_3_OR_NEWER
#define POCKET_NATIVE_ABI
#endif
using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Text.RegularExpressions;
using Companion.AI;

namespace Companion.Avatar
{
    // One worker owns the entire native session. Never unload llama.cpp on the UI thread
    // or issue another native call concurrently with a prompt decode.
    internal sealed class PocketDeviceBrain : IDisposable
    {
#if POCKET_NATIVE_ABI
#if (UNITY_IOS || UNITY_VISIONOS) && !UNITY_EDITOR
        const string Library = "__Internal";
#else
        const string Library = "pocket_native";
#endif
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr pocket_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int threads);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int pocket_prepare(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string system);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int pocket_begin(IntPtr ctx, [MarshalAs(UnmanagedType.LPUTF8Str)] string system,
            [MarshalAs(UnmanagedType.LPUTF8Str)] string question, int maxTokens);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern int pocket_next(IntPtr ctx, [Out] byte[] output, int capacity);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void pocket_reset(IntPtr ctx);
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        static extern void pocket_close(IntPtr ctx);
#if UNITY_ANDROID && !UNITY_EDITOR
        [DllImport("pocket_launch", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr pocket_launch_take([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int threads);
#endif
#endif

        internal enum Kind { Ready, Exhibit, Sentence, Complete, Failed, Unavailable }
        internal readonly struct Result
        {
            public readonly Kind kind;
            public readonly string text;
            public readonly int version;
            public Result(Kind kind, int version, string text = "")
            {
                this.kind = kind;
                this.text = text;
                this.version = version;
            }
        }

        readonly BlockingCollection<(int version, string name, string question)> _requests =
            new BlockingCollection<(int, string, string)>();
        readonly ConcurrentQueue<Result> _results = new ConcurrentQueue<Result>();
        int _version;
        bool _closed;
#if POCKET_NATIVE_ABI
        // Keep only exhibit notes, never a second copy of the user's text.
        string _note = "";
        int _turnsSinceExhibit;
#endif

        internal static string ExhibitNote(string text)
        {
            string line = text.ToLowerInvariant();
            if (Regex.IsMatch(line, @"\b(floppy|floppies|diskettes?)\b"))
                return "A floppy disk stored documents, games and programs. A common 3.5-inch disk held 1.44 MB. " +
                       "It had a flexible magnetic disk in a square plastic case with a sliding metal shutter. " +
                       "It was too small for a typical movie.";
            if (Regex.IsMatch(line, @"\b(punch(ed)? cards?|keypunch)\b"))
                return "Holes in the columns of paper cards encoded data or instructions. The reader read them in order.";
            if (Regex.IsMatch(line, @"\b(tapes?|reels?)\b"))
                return "A tape drive reads magnetic tape sequentially. It winds past earlier records to reach later ones.";
            if (Regex.IsMatch(line, @"\b(xerox alto|alto computer)\b"))
                return "The Xerox Alto was a 1973 computer with a mouse, windows and a page-shaped screen.";
            return "";
        }

        // This small model invents capacities and even describes the disk as a tape.
        // Serve specific label questions from the exhibit and visibly identify the source.
        internal static string LabelAnswer(string question, string exhibit)
        {
            if (exhibit.Length == 0) return "";
            var line = question.ToLowerInvariant().Trim().TrimEnd('.', '?', '!');
            if (exhibit.StartsWith("Holes in the columns", StringComparison.Ordinal))
            {
                if (Regex.IsMatch(line, @"^did (the )?punch(ed)? cards? use (holes( or ink)?|ink or holes)$"))
                    return "Punch cards stored information in patterns of holes. Some cards also had printed labels.";
                if (Regex.IsMatch(line, @"^what (did|could|do|can) (those |these |the )?holes (represent|mean|encode)$"))
                    return "The holes could represent numbers, letters or instructions.";
            }
            if (exhibit.StartsWith("A floppy disk", StringComparison.Ordinal))
            {
                if (Regex.IsMatch(line, @"^what (does|did) (it|(the |a )?(floppy disk|diskette)) look like$"))
                    return "A 3.5-inch floppy had a flexible magnetic disk in a square plastic case with a sliding metal shutter.";
                if (Regex.IsMatch(line, @"^what (are|were|is|was) (it|they|(the |a )?(floppy disks?|diskettes?)) used for$"))
                    return "Floppy disks stored documents, games and programs.";
            }
            return Regex.IsMatch(line, @"^what (is|are|was|were) (a |the )?(floppy disks?|diskettes?|punch(ed)? cards?|tape drives?|xerox alto)$")
                ? exhibit : "";
        }

#if POCKET_NATIVE_ABI
        void Forget(IntPtr ctx)
        {
            Volatile.Write(ref _preparedVersion, -1);
            _note = "";
            _turnsSinceExhibit = 0;
            pocket_reset(ctx);
        }

#endif
        internal static int ThreadBudget(int cores, string model)
        {
#if COMPANION_POCKET_EMULATOR
            return 1;
#else
            // A software emulator oversubscribes its host. Leave CPU time for XR compositing.
            var device = (model ?? "").ToLowerInvariant();
            if (device.Contains("emulator") || device.Contains("sdk_gphone") || device.Contains("goldfish"))
                return 1;
            return Math.Max(1, Math.Min(3, cores / 2));
#endif
        }

        // A whitespace-prefixed token can contain only part of a word. Split before it.
        internal static bool SplitBefore(int length, bool sent, char firstChar) =>
            !sent && length >= 33 && firstChar == ' ';

        internal static string Prompt(string name, string note) =>
            SafetyPrompt.Text + " You are " + name +
            ", a museum guide. Give one short sentence. Admit uncertainty. You cannot see or act." +
            (note.Length == 0 ? "" : " Exhibit facts: " + note);

        public PocketDeviceBrain(string path, int threads = 1, string initialName = null)
        {
#if POCKET_NATIVE_ABI
            new Thread(() => Run(path, threads, initialName)) { IsBackground = true, Name = "Pocket device chat" }.Start();
#else
            throw new PlatformNotSupportedException();
#endif
        }

        public bool PromptReady => !_closed && Volatile.Read(ref _preparedVersion) == Volatile.Read(ref _version);
        int _preparedVersion = -1;

        public void Ask(string name, string question) => _requests.Add((_version, name, question));
        public void Clear(string nextName = null) =>
            _requests.Add((Interlocked.Increment(ref _version), nextName, null));
        public void Dispose()
        {
            if (_closed) return;
            _closed = true;
            Interlocked.Increment(ref _version);
            _requests.CompleteAdding();
        }

        public bool Read(out Result result)
        {
            while (_results.TryDequeue(out result))
                if (!_closed && (result.version == -1 || _version == result.version)) return true;
            return false;
        }

#if POCKET_NATIVE_ABI
        // A portrait change starts a fresh conversation. Warm the selected persona while
        // the user reads the panel, skipping stale work during rapid gallery navigation.
        void Prepare(IntPtr ctx, string name, int version)
        {
            if (string.IsNullOrEmpty(name) || _requests.Count != 0 || Volatile.Read(ref _version) != version)
                return;
            try
            {
                if (pocket_prepare(ctx, Prompt(name, "")) != 0) Forget(ctx);
                else Volatile.Write(ref _preparedVersion, version);
            }
            catch (EntryPointNotFoundException) { } // Optional for older plugins.
        }

        void Run(string path, int threads, string initialName)
        {
            IntPtr ctx = IntPtr.Zero;
            try
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // The Android launcher can open the model while Unity is starting.
                // Older packs and uncached paths retain the ordinary worker open.
                try { ctx = pocket_launch_take(path, threads); }
                catch (DllNotFoundException) { }
                catch (EntryPointNotFoundException) { }
#if COMPANION_POCKET_EMULATOR
                if (ctx != IntPtr.Zero) UnityEngine.Debug.Log("[PocketQA] adopted");
#endif
#endif
                if (ctx == IntPtr.Zero) ctx = pocket_open(path, threads);
                if (ctx == IntPtr.Zero) throw new InvalidOperationException();
                _results.Enqueue(new Result(Kind.Ready, -1));
                Prepare(ctx, initialName, 0);
                foreach (var job in _requests.GetConsumingEnumerable())
                {
                    if (Volatile.Read(ref _version) != job.version) continue;
                    if (job.question == null)
                    {
                        Forget(ctx);
                        Prepare(ctx, job.name, job.version);
                    }
                    else if (!Generate(ctx, job.version, job.name, job.question))
                    {
                        Forget(ctx);
                        _results.Enqueue(new Result(Kind.Failed, job.version));
                    }
                }
            }
            catch (Exception)
            {
                // Never include prompts, generated text or file paths in diagnostics.
                _results.Enqueue(new Result(Kind.Unavailable, -1));
            }
            finally
            {
                if (ctx != IntPtr.Zero) pocket_close(ctx);
            }
        }

        bool Generate(IntPtr ctx, int version, string name, string question)
        {
            var note = ExhibitNote(question);
            if (note.Length > 0) { _note = note; _turnsSinceExhibit = 0; }
            else if (++_turnsSinceExhibit > 3) _note = "";
            var label = LabelAnswer(question, _note);
            if (label.Length > 0)
            {
                _results.Enqueue(new Result(Kind.Exhibit, version, label));
                _results.Enqueue(new Result(Kind.Complete, version));
                return true;
            }
            string prompt = Prompt(name, _note);
            if (pocket_begin(ctx, prompt, question, 60) != 0) return false;
            var output = new byte[4096];
            var chars = new char[4098];
            var decoder = Encoding.UTF8.GetDecoder();
            var part = new StringBuilder();
            bool sent = false;
            while (Volatile.Read(ref _version) == version)
            {
                int n = pocket_next(ctx, output, output.Length);
                if (n < 0 || n > output.Length) return false;
                int count = decoder.GetChars(output, 0, n, chars, 0, n == 0);
                if (count > 0 && SplitBefore(part.Length, sent, chars[0]))
                {
                    string phrase = part.ToString().Trim();
                    part.Clear();
                    if (phrase.Length > 0)
                    {
                        sent = true;
                        _results.Enqueue(new Result(Kind.Sentence, version, phrase));
                    }
                }
                part.Append(chars, 0, count);
                // A token may end at the dot in "3.5". Never read its two halves separately.
                bool numberDot = part.Length >= 2 && part[part.Length - 1] == '.' &&
                    char.IsDigit(part[part.Length - 2]);
                if (n == 0 || (count > 0 && !numberDot && (".!?\n".IndexOf(chars[count - 1]) >= 0 ||
                    (!sent && part.Length >= 16 && chars[count - 1] == ','))))
                {
                    var sentence = part.ToString().Trim();
                    part.Clear();
                    if (sentence.Length > 0)
                    {
                        sent = true;
                        _results.Enqueue(new Result(Kind.Sentence, version, sentence));
                    }
                }
                if (n == 0)
                {
                    if (sent) _results.Enqueue(new Result(Kind.Complete, version));
                    return sent;
                }
            }
            return false;
        }
#endif
    }
}
