using System;
using System.Collections;
using System.Diagnostics;


namespace Companion.Capture
{
    /// The Scan server's reachability, from `GET /health`, for the status panel: whether it answers, how fast, and what it
    /// says about its vision model (`engineLoadState`: loading, ready or failed). Keyframe uploads tell the same story
    /// while a scan records; this covers the time before a scan, when nothing else is sent.
    public sealed class ScanServerHealth
    {
        public enum State
        {
            /// Not checked yet.
            Unknown,
            /// The server answered `/health`.
            Reachable,
            /// No answer: the name did not resolve, the connection failed or timed out.
            Unreachable,
            /// It answered, but not with a healthy reply (an error status, or a proxy's page).
            Refused,
            /// No usable address is set (or a release build was given plain http).
            NotConfigured,
        }

        public State Current { get; private set; } = State.Unknown;
        /// The vision model the server names, or "".
        public string Model { get; private set; } = "";
        /// The server's `engineLoadState`: loading, ready, failed, or "".
        public string Engine { get; private set; } = "";
        /// Why the last check failed, or "".
        public string Problem { get; private set; } = "";
        /// The last check's round trip.
        public long LatencyMs { get; private set; }
        /// Checks made, and whether one is in flight.
        public int Checks { get; private set; }
        public bool InFlight { get; private set; }

        public bool IsReachable => Current == State.Reachable;

        /// Checks the server once; <paramref name="done"/> is called when the answer is in (also when nothing was sent).
        public IEnumerator Check(ScanServerClient client, Action done = null)
        {
            if (InFlight) yield break;
            if (client == null || !client.IsUsable)
            {
                Current = State.NotConfigured;
                Problem = client != null ? client.Problem ?? "no usable address" : "no Scan server";
                done?.Invoke();
                yield break;
            }
            InFlight = true;
            var clock = Stopwatch.StartNew();
            ApiResult result = default;
            yield return client.CheckHealth(r => result = r);
            InFlight = false;
            Apply(result, clock.ElapsedMilliseconds);
            done?.Invoke();
        }

        /// Takes one `/health` answer.
        public void Apply(ApiResult result, long latencyMs)
        {
            Checks++;
            LatencyMs = latencyMs;
            if (!result.Ok)
            {
                Current = result.Status > 0 ? State.Refused : State.Unreachable;
                Problem = result.Describe();
                return;
            }
            if (!JsonText.TryGetString(result.Body, "status", out string status) || status != "ok")
            {
                Current = State.Refused;
                Problem = "the reply is not the Scan server's health";
                return;
            }
            Current = State.Reachable;
            Problem = "";
            Model = JsonText.TryGetString(result.Body, "model", out string model) ? model : "";
            Engine = JsonText.TryGetString(result.Body, "engineLoadState", out string engine) ? engine : "";
        }

        /// One line for the panel: "connected, 85 ms · qwen3-vl:4b ready" or why not.
        public string Describe()
        {
            switch (Current)
            {
                case State.Unknown: return InFlight ? "checking…" : "not checked yet";
                case State.NotConfigured: return "not set: " + Problem;
                case State.Unreachable: return "not reachable: " + Problem;
                case State.Refused: return "answered with an error: " + Problem;
                default:
                    string line = "connected, " + LatencyMs + " ms";
                    if (Model.Length > 0) line += " · " + Model;
                    if (Engine.Length > 0) line += Engine == "ready" ? " ready" : Engine == "loading" ? " loading" : " (vision model " + Engine + ")";
                    return line;
            }
        }
    }
}
