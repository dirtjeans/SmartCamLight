# Button remapping, gestures and per-app profiles

*Design only. None of this is built yet.*

The plan is to let the app take over chosen buttons for a while, with the HID++ feature 0x1B04 (reprogrammable controls). A taken-over button no longer does its normal job. Instead, the mouse tells the app when it goes down and up, and the app does whatever the user picked. Nothing is stored on the device. The app gives the buttons back when it quits, and the device resets them when it restarts.

## What the devices offer

The read-only probe found these controls (CID = control ID):

| Device | Controls the app can take over |
| --- | --- |
| MX Master 3 | 0x52 middle button, 0x53 back, 0x56 forward, 0xC3 gesture (thumb) button, 0xC4 the button under the wheel. All five can also report mouse movement while held ("raw XY"). |
| ERGO K860 | 22 of its 24 controls: the F-keys, media keys and a few special keys. |

When we probed, something (most likely Logi Tune) had already taken over back, forward and one K860 key. So these features need Logi Tune closed, the same as the settings on the Mouse & keyboard page.

## How it works

1. **Read the controls.** On connect, call 0x1B04 function 0 for the count, then function 1 for each control. That returns its CID and flags. Flag 0x20 means "can be taken over", and 0x100 means "can report movement".
2. **Take over a button.** Function 3 (setCidReporting) with `[cid hi, cid lo, flags, 0, 0, 0]`. Each flag has a "valid" bit just above it. Take over is `0x03`, give back is `0x02`, and movement reporting adds `0x30`. Never set the "persistent" flag (0x04). Then a crash or a pulled receiver can't leave a button dead for good.
3. **Listen.** Event 0 from the 0x1B04 index lists up to four held CIDs. An empty list means all were let go. Event 1 carries movement (dx, dy as signed 16-bit numbers) while a button with movement reporting is held. Both arrive through the `Notification` event that `src/Hidpp.cs` already raises.
4. **Act.** The worker thread posts each press to the UI thread. The UI thread sends keys with `SendInput`, or runs a command.
5. **Take over again on reconnect.** The device forgets all this when it sleeps or reconnects. The reconnect code in `LogiManager.ApplySaved` already handles that case, so it gains one more step.
6. **Give back on exit.** `LogiManager.Dispose` resets each button it took over, so the mouse works normally right away.

## Actions

- **Simple actions:** default (don't take over), back, forward, copy, paste, undo, Task View, switch desktop, mute, play or pause, or a key combination the user records.
- **Gestures:** take over the gesture button with movement reporting, and add up dx and dy while it's held. On release, a short move counts as a click. Otherwise the main direction picks one of four actions, such as switching desktops left or right.
- **Per-app profiles:** watch the foreground window with `SetWinEventHook(EVENT_SYSTEM_FOREGROUND)` and look up its process name. Each profile only changes the app's own action table, so switching apps sends nothing to the mouse. Pointer speed and SmartShift per app would be the one exception. Those need a write on each switch, held back for half a second so quick switches don't flood the receiver.

## Interface

- On each device card, a **Buttons** section lists the controls it can take over. Each one has a drop-down for its action, and the gesture button gets four direction rows.
- A **Profiles** list on the same page adds apps. Each app shows only the settings that differ from the default.

## Rules carried over

- In `--preview`, take nothing over. It is a write, so the existing rule applies.
- Never send firmware, update or pairing commands. Taking over a button is the only new write.
- If Logi Tune or Logi Options+ is running, show the existing warning and take nothing over. Two programs fighting over a button would leave it half working.

## Effort and risks

It's about 600 to 900 lines, mostly the interface and key sending. The main risks:

- **Speed.** A press goes from the receiver to the reader thread, then the worker, then the UI thread. That should stay well under 20 ms, but it needs measuring.
- **Key repeat.** A held, taken-over key doesn't repeat by itself. The app would need its own repeat timer.
- **Dead buttons.** If the app crashes or hangs, a taken-over button stays dead until the device sleeps or reconnects. Turning the mouse off and on fixes it. A watchdog that gives the buttons back after a hang would cover most cases.
