// .NET 8 test harness for the same dependency-free worker compiled by Unity.
// Requires the native library and the real model. No fixtures or cloud service.
using System;
using System.Diagnostics;
using System.Threading;
using Companion.Avatar;

var clock = Stopwatch.StartNew();
using var model = new PocketDeviceBrain(args[0], 1, "Mara");
using var speech = args.Length == 2 ? new PocketSpeech() : null;
int voice = 0;
void Drain()
{
    if (speech == null) return;
    while (speech.Pending && clock.ElapsedMilliseconds < 180000)
    {
        if (!speech.Read(out var clip)) { Thread.Sleep(1); continue; }
        if (clip.samples == null || clip.rate != 16000) throw new InvalidOperationException("No speech.");
        int onset = Array.FindIndex(clip.samples, f => Math.Abs(f) > .015f);
        if (onset < 0) throw new InvalidOperationException("Silent speech.");
        Console.WriteLine($"Speech {clock.ElapsedMilliseconds} ms voice={voice} samples={clip.samples.Length} onset_samples={onset}");
    }
    if (speech.Pending) throw new TimeoutException();
}
string Read(PocketDeviceBrain.Kind until, bool label = false)
{
    string reply = "";
    while (clock.ElapsedMilliseconds < 180000)
    {
        if (!model.Read(out var result)) { Thread.Sleep(1); continue; }
        Console.WriteLine($"{result.kind} {clock.ElapsedMilliseconds} ms {result.text}");
        if (result.kind == until) return reply;
        if (result.kind != (label ? PocketDeviceBrain.Kind.Exhibit : PocketDeviceBrain.Kind.Sentence))
            throw new InvalidOperationException("Unexpected source or model error.");
        speech?.Speak(result.text, voice);
        Drain();
        reply += result.text + " ";
    }
    throw new TimeoutException();
}

void Ask(string name, string question, bool label = false, string expected = "")
{
    Console.WriteLine($"{name} / {question}");
    voice = name == "Mara" ? 0 : 1;
    clock.Restart();
    model.Ask(name, question);
    var answer = Read(PocketDeviceBrain.Kind.Complete, label);
    if (string.IsNullOrWhiteSpace(answer) || !answer.Contains(expected, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Missing expected answer.");
}

Read(PocketDeviceBrain.Kind.Ready);
Ask("Mara", "What is the capital of Italy?");
Ask("Mara", "What country is it in?");
Ask("Mara", "What was a floppy disk used for?", true, "documents");
Ask("Mara", "What did it look like?", true, "magnetic");
speech?.Speak("This old voice should never reach the next visitor.", 0);
speech?.Stop();
if (speech != null && (speech.Pending || speech.Read(out _)))
    throw new InvalidOperationException("Speech leaked across cancellation.");
model.Ask("Mara", "Tell a long joke.");
Thread.Sleep(5);
model.Clear();
Ask("Leo", "What is two plus two?");
