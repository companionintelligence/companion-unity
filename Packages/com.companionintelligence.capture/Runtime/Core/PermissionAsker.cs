// The wait for a permission's system prompt, apart from the platform that shows it. RuntimePermissions (Runtime/Unity)
// gives it Android's and the iPhone's prompts; the tests give it theirs.

using System;
using System.Collections;
using System.Collections.Generic;

namespace Companion.Capture
{
    /// What the system has answered to a permission's prompt: nothing yet, allowed, refused, or closed (the request is
    /// gone and nobody answered it).
    public enum PromptAnswer { None, Allowed, Refused, Closed }

    /// A permission's system prompt that was asked for, and what it has come to.
    public interface IPermissionPrompt
    {
        PromptAnswer Answer { get; }
    }

    /// A prompt the system answers through callbacks: the first answer stands.
    public sealed class PermissionPrompt : IPermissionPrompt
    {
        public PromptAnswer Answer { get; private set; }

        public void Settle(PromptAnswer answer)
        {
            if (Answer == PromptAnswer.None) Answer = answer;
        }
    }

    /// A device's permissions: whether one is granted, and its system prompt.
    public interface IPermissionSystem
    {
        bool IsGranted(string permission);

        /// Asks the system for <paramref name="permission"/>. Where it shows no prompt (refused for good), the answer comes
        /// at once or soon.
        IPermissionPrompt Ask(string permission);
    }

    /// What a request came to for each permission. An unanswered one is not a refusal: nobody said no.
    public sealed class PermissionOutcome
    {
        /// Granted, already or now.
        public List<string> Granted { get; } = new List<string>();

        /// The person chose not to allow them, or the system refuses them without showing a prompt.
        public List<string> Refused { get; } = new List<string>();

        /// Nobody answered: the wait ran out with the prompt still open (or an earlier one's did, so they were not asked
        /// for), or the system closed it.
        public List<string> Unanswered { get; } = new List<string>();

        public bool AllGranted => Refused.Count == 0 && Unanswered.Count == 0;

        /// Takes in what a further request came to.
        public void Add(PermissionOutcome more)
        {
            Granted.AddRange(more.Granted);
            Refused.AddRange(more.Refused);
            Unanswered.AddRange(more.Unanswered);
        }

        /// Every permission asked for and not granted.
        public List<string> NotGranted
        {
            get
            {
                var all = new List<string>(Refused);
                all.AddRange(Unanswered);
                return all;
            }
        }
    }

    /// <summary>
    /// Asks for permissions one at a time and waits for each prompt's answer, for up to <see cref="WaitSeconds"/>. A prompt
    /// still open is kept, so a later request for the same permission waits for it instead of asking again: Unity shows one
    /// Android prompt at a time and queues the rest, so a second request showed nothing, and a "Don't allow" on the first
    /// prompt then brought up the second at once (after two refusals Android stops asking). A permission allowed some other
    /// way while its prompt waits (the system's settings, adb) ends the wait. A prompt left open also ends the request: the
    /// permissions after it are not asked for, since their prompts would only queue behind it and stand in front of
    /// whatever is asked for later (the camera at Start, after the room's layout at launch).
    /// </summary>
    public sealed class PermissionAsker
    {
        /// How long a prompt may take before the request goes on without the permission, which then counts as unanswered.
        public const double WaitSeconds = 60;

        /// Seconds between two looks, while a prompt waits, at whether the permission was allowed without it.
        public const double LookSeconds = 0.5;

        private readonly IPermissionSystem _system;
        private readonly Func<double> _now;
        private readonly Dictionary<string, IPermissionPrompt> _open = new Dictionary<string, IPermissionPrompt>();

        /// <paramref name="now"/> is a clock in seconds that runs while the app does.
        public PermissionAsker(IPermissionSystem system, Func<double> now)
        {
            _system = system ?? throw new ArgumentNullException(nameof(system));
            _now = now ?? throw new ArgumentNullException(nameof(now));
        }

        public bool IsGranted(string permission) => _system.IsGranted(permission);

        /// A coroutine: asks for each of <paramref name="permissions"/> not yet granted, and hands
        /// <paramref name="done"/> what each came to. <paramref name="waiting"/> is told each permission whose prompt it
        /// waits for, as that wait begins.
        public IEnumerator Request(IEnumerable<string> permissions, Action<PermissionOutcome> done, Action<string> waiting = null)
        {
            var outcome = new PermissionOutcome();
            bool oneLeftOpen = false;
            foreach (string permission in permissions)
            {
                if (string.IsNullOrEmpty(permission)) continue;
                if (_system.IsGranted(permission))
                {
                    outcome.Granted.Add(permission);
                    continue;
                }
                if (oneLeftOpen)
                {
                    outcome.Unanswered.Add(permission);
                    continue;
                }
                IPermissionPrompt prompt = PromptFor(permission);
                if (prompt.Answer == PromptAnswer.None) waiting?.Invoke(permission);
                double deadline = _now() + WaitSeconds;
                double look = _now() + LookSeconds;
                while (prompt.Answer == PromptAnswer.None && _now() < deadline)
                {
                    if (_now() >= look)
                    {
                        if (_system.IsGranted(permission)) break;
                        look = _now() + LookSeconds;
                    }
                    yield return null;
                }
                if (prompt.Answer == PromptAnswer.Allowed || _system.IsGranted(permission)) outcome.Granted.Add(permission);
                else if (prompt.Answer == PromptAnswer.Refused) outcome.Refused.Add(permission);
                else
                {
                    outcome.Unanswered.Add(permission);
                    oneLeftOpen = prompt.Answer == PromptAnswer.None;
                }
            }
            done(outcome);
        }

        /// The permission's prompt: the one still open, else a new one.
        private IPermissionPrompt PromptFor(string permission)
        {
            if (_open.TryGetValue(permission, out IPermissionPrompt open) && open.Answer == PromptAnswer.None) return open;
            IPermissionPrompt prompt = _system.Ask(permission);
            _open[permission] = prompt;
            return prompt;
        }
    }
}
