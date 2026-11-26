using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using Companion.AI.Permissions;

namespace Companion.AI.Tests
{
    /// <summary>A language model the test answers by hand.</summary>
    internal class FakeLlm : ILanguageModel
    {
        public readonly List<string> Prompts = new List<string>();
        public readonly List<string[]> Images = new List<string[]>();
        private Action<LlmReply> _pending;

        public bool IsBusy => _pending != null;
        public string ModelName { get; set; } = "test-model:1b";
        public string LastPrompt => Prompts.Count > 0 ? Prompts[Prompts.Count - 1] : null;

        public bool Ask(string prompt, string[] imagesBase64, Action<LlmReply> done)
        {
            if (_pending != null) return false;
            Prompts.Add(prompt);
            Images.Add(imagesBase64);
            _pending = done;
            return true;
        }

        public void Answer(string text) => Finish(LlmReply.Ok(text));
        public void Fail(string error) => Finish(LlmReply.Failed(error));

        private void Finish(LlmReply reply)
        {
            var done = _pending ?? throw new InvalidOperationException("No question is out.");
            _pending = null;
            done(reply);
        }
    }

    /// <summary>A reply check the test scripts: an answer at once, an answer later, or an exception.</summary>
    internal sealed class FakeChecker : IReplyChecker
    {
        public readonly List<KeyValuePair<string, string>> Calls = new List<KeyValuePair<string, string>>();
        public ReplyCheckResult Answer = ReplyCheckResult.Safe();
        public bool Hold;
        public bool Throw;
        public Action<ReplyCheckResult> Pending;

        public string CheckerName => "fake-guardian";
        public float TimeoutSeconds { get; set; } = 20f;

        public void Check(string question, string reply, Action<ReplyCheckResult> done)
        {
            Calls.Add(new KeyValuePair<string, string>(question, reply));
            if (Throw) throw new InvalidOperationException("checker broke");
            if (Hold)
            {
                Pending = done;
                return;
            }
            done(Answer);
        }
    }

    /// <summary>Records what would have been said aloud.</summary>
    internal sealed class FakeSpeaker : ISpeaker
    {
        public readonly List<string> Lines = new List<string>();
        public int Stops;
        public string Spoken => Lines.Count > 0 ? Lines[Lines.Count - 1] : null;
        public void Speak(string text) => Lines.Add(text);
        public void Stop() => Stops++;
    }

    /// <summary>Scripted permission backend: records prompts and lets the test answer them.</summary>
    internal sealed class FakePermissionService : IPermissionService
    {
        public bool UsesRuntimePermissions { get; set; } = true;
        public readonly HashSet<string> Granted = new HashSet<string>();
        public readonly List<string> Requests = new List<string>();
        private readonly Dictionary<string, Action<PermissionState>> _pending = new Dictionary<string, Action<PermissionState>>();

        public bool IsGranted(string permission) => Granted.Contains(permission);

        public void Request(string permission, Action<PermissionState> onResult)
        {
            Requests.Add(permission);
            _pending[permission] = onResult;
        }

        public void Answer(string permission, PermissionState result)
        {
            if (result == PermissionState.Granted) Granted.Add(permission);
            var callback = _pending[permission];
            _pending.Remove(permission);
            callback(result);
        }
    }

    /// <summary>Where the package's files are, in Unity's Test Runner and in the .NET harness alike.</summary>
    internal static class TestPaths
    {
        private static string s_root;

        /// <summary>The folder that holds the package's package.json.</summary>
        public static string PackageRoot => s_root ?? (s_root = FindRoot());

        public static string Combine(params string[] parts) => Path.Combine(PackageRoot, Path.Combine(parts));

        private static string FindRoot([CallerFilePath] string source = "")
        {
            // This file is Tests/Editor/TestSupport/Fakes.cs. Unity may compile it with a path relative to the project.
            var candidates = new List<string>();
            if (!string.IsNullOrEmpty(source))
            {
                string full = Path.IsPathRooted(source) ? source : Path.Combine(Directory.GetCurrentDirectory(), source);
                candidates.Add(Path.GetFullPath(Path.Combine(Path.GetDirectoryName(full) ?? ".", "..", "..", "..")));
            }
            candidates.Add(Path.Combine(Directory.GetCurrentDirectory(), "Packages", "com.companionintelligence.ai"));

            foreach (var candidate in candidates)
            {
                string manifest = Path.Combine(candidate, "package.json");
                if (File.Exists(manifest) && File.ReadAllText(manifest).Contains("\"com.companionintelligence.ai\"")) return candidate;
            }
            throw new DirectoryNotFoundException("The com.companionintelligence.ai package folder was not found (tried " +
                                                 string.Join(", ", candidates) + ").");
        }
    }
}
