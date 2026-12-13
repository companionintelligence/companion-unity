# Scan consent

Companion Scan asks for a yes before a scan sends camera photos, where the device was, the room's layout and the
device's details to the person's Scan server. The app keeps one answer, a yes or a withdrawal, with the version of the
words and the server it was given for (`Assets/Apps/Scan/Scripts/ScanConsent.cs`). It also keeps the servers the person
withdrew from: what waits on the device for one of them is not sent until scanning is allowed for it again. `ScanApp.cs`
asks at Start and records Allow and Withdraw. The capture package's `ScanCapture.cs` takes a scan through its phases:
preparing, opening a session, recording, finalizing and withdrawing.

The model follows one run of the app on a device that sends camera frames. A device that gives no camera frames keeps
its poses on the device, and is left out. So is what the capture sends for a scan after Stop, once the capture is idle
again: keyframes kept on the device after a failed upload, a model kept after a failed upload, a walk's last model when
the app was ended before Stop, a finalize that waits for them or did not land (later in the run or at a later launch),
and a scan sent again with changes. These go to the server the scan ran on, and wait while it is held. The model starts
where an older build left the app: server A is set, and the person said yes to version 3 of the words for it. The words
are at version 4. The model's `Main` page stands for every page but the consent page, Settings included: the Scan server
and Tagging are set there, and a phone's Withdraw is there.

## Story: Ask before a scan

> As a person scanning a room, I want Scan to ask me before a scan starts, so that no scan runs without my yes.

### Start asks for a yes when there is none for this server and these words

Start works on the main page while no scan runs. With no Scan server set, it says where to set one and asks nothing.
On /infer, a yes kept for this server and this version of the words starts the scan. Anything else opens the consent
page.

```quint
type Phase = Idle | Preparing | Opening | Recording | Finalizing | Withdrawing
type Page = Main | ConsentPage
type Server = NoServer | ServerA | ServerB
type Answer = Granted | Withdrawn
type Kept = { answer: Answer, version: int, server: Server }
type Scan = {
  phase: Phase,
  page: Page,
  server: Server,
  detect: bool,
  kept: Kept,
  allowedAtStart: bool,
  hasLast: bool,
}

pure val WORDS_VERSION: int = 4

pure val initial: Scan = {
  phase: Idle,
  page: Main,
  server: ServerA,
  detect: false,
  kept: { answer: Granted, version: 3, server: ServerA },
  allowedAtStart: false,
  hasLast: false,
}

pure def holdsYes(s: Scan): bool =
  s.kept.answer == Granted and s.kept.version == WORDS_VERSION and s.kept.server == s.server

pure def running(s: Scan): bool =
  s.phase == Preparing or s.phase == Opening or s.phase == Recording or s.phase == Finalizing

pure def canStart(s: Scan): bool = s.page == Main and s.phase == Idle

pure def start(s: Scan): Scan =
  if (s.server == NoServer) s
  else if (s.detect or not(holdsYes(s))) { ...s, page: ConsentPage }
  else { ...s, phase: Preparing, allowedAtStart: false }
```

### Allow keeps the yes and starts the scan

The yes names the server the capture points at and the current version of the words. It replaces the answer kept
before, so the app holds a yes for one server at a time.

```quint
pure def canAllow(s: Scan): bool = s.page == ConsentPage

pure def allow(s: Scan): Scan = {
  ...s,
  page: Main,
  kept: { answer: Granted, version: WORDS_VERSION, server: s.server },
  phase: Preparing,
  allowedAtStart: true,
}
```

### Not now goes back and starts nothing

```quint
pure def canDecline(s: Scan): bool = s.page == ConsentPage

pure def decline(s: Scan): Scan = { ...s, page: Main }
```

### A started scan opens a session and records, or goes back to idle

The capture asks for the camera, then opens a session on the server. A refused or unanswered camera prompt, no camera
frames, no usable Scan server, or a session that does not open ends the start. The capture starts nothing while the last
keyframe upload is still finishing, while the last scan is being sent again with changes, or while an earlier scan's
keyframes kept on the device are landing on the server the new scan would use. The model reads that as a start that ends
at once. Stop ends the recording, as does the capture itself when the session reaches the server's keyframe limit or the
app was away longer than a scan waits, and the scan is finalized.

```quint
pure def canOpenSession(s: Scan): bool = s.phase == Preparing

pure def openSession(s: Scan): Scan = { ...s, phase: Opening }

pure def canFailStart(s: Scan): bool = s.phase == Preparing or s.phase == Opening

pure def failStart(s: Scan): Scan = { ...s, phase: Idle }

pure def canBeginRecording(s: Scan): bool = s.phase == Opening

pure def beginRecording(s: Scan): Scan = { ...s, phase: Recording, hasLast: false }

pure def canStop(s: Scan): bool = s.phase == Recording

pure def stop(s: Scan): Scan = { ...s, phase: Finalizing, hasLast: true }

pure def canEndFinalize(s: Scan): bool = s.phase == Finalizing

pure def endFinalize(s: Scan): Scan = { ...s, phase: Idle }
```

### A scan runs only with a yes for its server and these words

While a scan prepares, opens a session, records or is finalized right after Stop, the kept answer is a yes for the server
the capture points at, to the current version of the words.

```quint
pure def alwaysRunsWithYes(s: Scan): bool = running(s) implies holdsYes(s)
```

### A scan runs only with a Scan server set

```quint
pure def alwaysRunsWithServer(s: Scan): bool = running(s) implies s.server != NoServer
```

### Some run records a scan

```quint
pure def sometimesRecording(s: Scan): bool = s.phase == Recording
```

### Some run asks again because the words changed

```quint
pure def sometimesAskedForNewWords(s: Scan): bool =
  s.page == ConsentPage and s.kept.answer == Granted and s.kept.version != WORDS_VERSION
```

## Story: A yes names one server

> As a person scanning, I want a yes for one Scan server not to count for another, so that I choose each server my
> scans go to.

### The server changes only while no scan runs

Settings changes the Scan server only while the scan is idle. Clearing the address leaves no server set when the build
has none.

```quint
pure def canSetServer(s: Scan, chosen: Server): bool = s.page == Main and s.phase == Idle and chosen != s.server

pure def setServer(s: Scan, chosen: Server): Scan = { ...s, server: chosen }
```

### Some run asks again for another server

```quint
pure def sometimesAskedForAnotherServer(s: Scan): bool =
  s.page == ConsentPage and s.kept.answer == Granted and s.kept.version == WORDS_VERSION and s.kept.server != s.server
```

## Story: Tagging on /detect asks at every Start

> As a person scanning with Tagging on /detect, I want to be asked at every Start, so that I know my photos also go to
> the detection service.

### Tagging switches between /infer and /detect only while no scan runs

```quint
pure def canSwitchTagging(s: Scan): bool = s.page == Main and s.phase == Idle

pure def switchTagging(s: Scan): Scan = { ...s, detect: not(s.detect) }
```

### On /detect a scan runs only after Allow at its own Start

```quint
pure def alwaysDetectAllowedAtStart(s: Scan): bool = (running(s) and s.detect) implies s.allowedAtStart
```

### Some run records a scan on /detect

```quint
pure def sometimesRecordingOnDetect(s: Scan): bool = s.phase == Recording and s.detect
```

## Story: Withdraw ends the yes

> As a person who scanned, I want Withdraw to end my yes and stop the scan at once, so that the next scan asks me
> again.

### Withdraw keeps a withdrawal in place of the yes

Withdraw can be pressed while a scan prepares, a session opens, records or is finalized, and after a scan until a
withdrawal of it ends or the next scan starts recording. The app takes two presses within 4 seconds; the model starts at
the second. It keeps a withdrawal for the server the capture points at, in place of the answer kept before. Pressed
while a scan prepares or a session opens, it calls that start off: the capture goes idle, deleting only what that start
opened, the earlier scan is left as it was and can still be withdrawn, and the next Start asks again. Pressed at any
other time, the capture stops the scan and asks the server it ran on to delete the scan's frames and model, and what
earlier scans keep on the device is held until scanning is allowed for that server again. The model leaves those
deletes and that hold out.

```quint
pure def starting(s: Scan): bool = s.phase == Preparing or s.phase == Opening

pure def canWithdraw(s: Scan): bool =
  s.page == Main and (starting(s) or s.phase == Recording or s.phase == Finalizing or s.hasLast)

pure def withdraw(s: Scan): Scan = {
  ...s,
  kept: { answer: Withdrawn, version: WORDS_VERSION, server: s.server },
  phase: if (starting(s)) Idle else Withdrawing,
  hasLast: s.hasLast or s.phase == Recording or s.phase == Finalizing,
}

pure def canEndWithdrawal(s: Scan): bool = s.phase == Withdrawing

pure def endWithdrawal(s: Scan): Scan = { ...s, phase: Idle, hasLast: false }
```

### While a withdrawal runs, no yes is kept

```quint
pure def alwaysWithdrawingHoldsNoYes(s: Scan): bool = s.phase == Withdrawing implies s.kept.answer == Withdrawn
```

### Some run asks again after a withdrawal

```quint
pure def sometimesAskedAfterWithdrawal(s: Scan): bool = s.page == ConsentPage and s.kept.answer == Withdrawn
```
