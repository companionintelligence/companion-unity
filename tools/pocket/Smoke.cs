// .NET 8 test harness for the same dependency-free worker compiled by Unity.
// Requires the native library and the real model. No fixtures or cloud service.
using System;
using System.Diagnostics;
using System.Threading;
using Companion.Avatar;

var clock = Stopwatch.StartNew();
using var model = new PocketDeviceBrain(args[0]);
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
        reply += result.text + " ";
    }
    throw new TimeoutException();
}

void Ask(string name, string question, bool label = false, string expected = "")
{
    Console.WriteLine($"{name} / {question}");
    clock.Restart();
    model.Ask(name, question);
    var answer = Read(PocketDeviceBrain.Kind.Complete, label);
    if (string.IsNullOrWhiteSpace(answer) || !answer.Contains(expected, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("Missing expected answer.");
}

Read(PocketDeviceBrain.Kind.Ready);
Ask("Mara", "What was a floppy disk used for?", true, "documents");
Ask("Mara", "What did it look like?", true, "magnetic");
model.Clear();
Ask("Mara", "What is the capital of Italy?");
Ask("Mara", "What country is it in?");
model.Ask("Mara", "Tell a long joke.");
Thread.Sleep(5);
model.Clear();
Ask("Leo", "What is two plus two?");
