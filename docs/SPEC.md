# Spotter: spec (22 Dec 2026)

A Skydive-style screen agent for Windows. Press a hotkey, ask about the screen or give it a job, and it
answers with marks drawn on the screen, or does the job with the mouse and keyboard in allowed apps.
Main goal: cheap models do the work.

## Decisions
| Question | Choice | Why |
|---|---|---|
| Where it lives | Its own app, with a floating eye and a bar | One crash can't take anything else down |
| Stack | .NET 9 WPF, no packages | Hotkey, capture, input and UI Automation are all built in |
| Models | Haiku through `claude -p` (the user's own Claude plan). Sonnet only when stuck | Measured 22 Dec: both hit 5/5 test buttons within 2 px in ~3 s; Haiku costs ~25x less |
| Ollama | Not in v1 | Haiku is already about $0.001 of plan usage per look |
| Voice | Windows dictation (Win+H) in the text box | Built into Windows |

## Two modes
- **Ask**: sees the whole screen being worked on, as it was when the bar opened; a follow-up takes a new picture. Answers in text and can draw circles, boxes, arrows and
  labels. It has no way to click or type.
- **Do**: sees only the target app's own windows (each draws itself, so a chat pop-up on top is not in the picture) plus the names and
  positions of its controls from Windows. Loop: look, get a short batch of actions, check and run each one, look again.

## The eye
One pixel shader in a small click-through window. A spring moves it, so it leans into a flight and settles with barely any overshoot.
Its colour is the state: blue looks, green acts, yellow waits. It is hidden from screenshots, so the model never sees it. It draws
12 frames a second asleep, 32 floating and 60 when something moves; one frame costs about 1 ms, so 3 to 6% of one core.
Windows' "Animation effects" switch turns the floating and flying off; the gaze still follows the pointer.

## Safety (enforced in code, not by the model)
Right before every click, key press or typing run:
1. The window under the pointer (or the focused window) must belong to an allowed app. Default: Calculator, Notepad, Paint.
   Claude and the common terminals, password managers, registry tools and trading apps listed in `Gate.cs` can never be allowed.
2. Windows' own accessibility info says what is really under the pointer. The model's label is never trusted on its own.
3. It pauses for the user's OK when the thing is a send / delete / pay kind of button, a button with no name, or a spot Windows can't identify.
   Same for Enter, Delete outside a text box, and any unusual shortcut. Win-key combos are blocked. So is typing into a password box.
4. After the user's OK it checks again that the same thing is still there.
5. A button is checked before every single press, also inside a double-click: Next can turn into Send.
6. Open and Save windows are never trusted, not even Notepad's: they can delete, overwrite and start files. Saving there asks; Ctrl+S on a file that already has a name does not.
7. The list of allowed apps can't be changed while a job runs.
8. Esc twice stops it. Moving the mouse, typing or one Esc pauses it. With Spotter's own bar in front, one Esc stops it.

`trusted: true` on an app (the three defaults) means there is nothing to send, delete or pay in it, so Enter and canvas clicks
don't pause. Send, delete and pay words still do; milder ones like OK, Replace and Remove don't.

## Privacy
Screenshots stay in memory and go only to Claude. In Do, an app window whose title looks private (.env, key files,
passwords) needs the user's OK first. Claude runs with no tools, no hooks, no plugins and no saved session. Kept on disk: the settings,
where the eye was left, and `last-run.txt`, the steps of the last job as text, which can include what it typed.

## Measured (22 Dec 2026)
Calculator, "48 times 27, then add 19": 11 s, 3 steps, $0.0008. Notepad list: 14 s, $0.0011. Paint rectangle: 8 s, $0.0019. Ask with a
pointer: 2.7 s, $0.0012. Hitting the right button: 0 of 5 from the picture alone, 4 of 5 with the list of controls, 5 of 5 once the reply
has to name the target before its x,y.

## Done means
Hotkey, then a question answered on the overlay; and a multi-step job finished in one allowed app; and the gate tests pass on a
fixture window with fake Send, Delete, Pay and unnamed buttons.
