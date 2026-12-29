using System.Collections.Generic;

namespace Companion.Avatar
{
    // One active museum host, one named visitor. Never reconstruct a result from a model reply.
    internal sealed class MuseumVisit
    {
        internal enum Outcome { Walking, Completed, Refused, Failed, Cancelled }
        internal sealed class Receipt
        {
            public readonly string Visit, Request, Turn, Actor, Recipient, Target;
            public readonly int Revision;
            public Outcome Status { get; internal set; }
            public bool Witnessed { get; internal set; }
            internal Receipt(string visit, int revision, string request, string turn, string actor, string recipient, string target)
            {
                Visit = visit; Revision = revision; Request = request; Turn = turn;
                Actor = actor; Recipient = recipient; Target = target;
                Status = Outcome.Refused;
            }
        }

        public readonly string Id, Guest, Machine;
        public int Revision { get; private set; }
        public Receipt Pending { get; private set; }
        public Receipt LastSeen { get; private set; }
        public bool Invited { get; private set; }
        readonly Dictionary<string, Receipt> results = new Dictionary<string, Receipt>();
        readonly Queue<string> requests = new Queue<string>();

        public MuseumVisit(string id, string guest, string machine)
        {
            Id = id; Guest = guest; Machine = machine;
        }

        public void Invite(bool present)
        {
            if (present == Invited) return;
            Cancel();
            Invited = present;
            Revision++;
        }

        public void MachineChanged()
        {
            Cancel();
            Revision++;
        }

        // A retry must share its original result. Reuse of a key for a different intent is invalid.
        public Receipt Start(string visit, int revision, string request, string turn, string actor,
            string recipient, string target, bool available)
        {
            if (string.IsNullOrWhiteSpace(request) || request.Length > 128 ||
                string.IsNullOrWhiteSpace(turn) || turn.Length > 128) return null;
            if (results.TryGetValue(request, out var old))
                return old.Visit == visit && old.Revision == revision && old.Turn == turn &&
                    old.Actor == actor && old.Recipient == recipient && old.Target == target ? old : null;

            var result = new Receipt(visit, revision, request, turn, actor, recipient, target);
            if (requests.Count >= 128)
            {
                if (requests.Peek() == Pending?.Request) requests.Enqueue(requests.Dequeue());
                results.Remove(requests.Dequeue());
            }
            requests.Enqueue(request);
            results.Add(request, result);
            if (visit == Id && revision == Revision && actor == "June" && recipient == Guest &&
                target == Machine && Invited && available && Pending == null)
            {
                Revision++;
                Pending = result;
                result.Status = Outcome.Walking;
            }
            return result;
        }

        // The host calls this only after it verifies that the authored display changed state.
        public void Contact(Receipt request, bool verified, bool visible)
        {
            if (request == null || request != Pending) return;
            request.Status = verified && Invited ? Outcome.Completed : Outcome.Failed;
            if (request.Status == Outcome.Completed && visible)
            {
                request.Witnessed = true;
                LastSeen = request;
            }
            Pending = null;
            Revision++;
        }

        public void Cancel()
        {
            if (Pending == null) return;
            Pending.Status = Outcome.Cancelled;
            Pending = null;
            Revision++;
        }
    }
}
