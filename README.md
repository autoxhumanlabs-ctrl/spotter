<img src="docs/img/hero.png" alt="Spotter. The letter o is a glossy blue eye looking at the mouse pointer. Ask about your screen. It looks, answers and points.">

[![Build](https://github.com/autoxhumanlabs-ctrl/spotter/actions/workflows/build.yml/badge.svg)](https://github.com/autoxhumanlabs-ctrl/spotter/actions/workflows/build.yml)

Spotter is a screen agent for Windows. A small eye floats over your apps. Click it, ask about anything on your screen, and it answers
and draws a box around the thing you need. Or give it a job, and it uses the mouse and keyboard for you, in the apps you allow.

It runs on Claude Haiku through your own [Claude Code](https://claude.com/claude-code) sign-in. One answer takes about 3 seconds and
uses well under a cent of your plan.

[Install](#install) | [Safety](#safety) | [Privacy](#privacy) | [Limits](#limits) | [Development](#development)

<img src="docs/img/demo.gif" alt="Recording: the eye watches the pointer, flies to the bar, answers a question about a poster app and boxes the Page size setting, then moves to the Export button and asks before replacing a file.">

<sub>Recorded with the built-in tour. The question and Claude's answer are real. The export job in the second half is acted out.</sub>

## The eye

<img src="docs/img/moods.png" alt="Seven states of the eye: watching you, listening, thinking, pleased, working in green, needs your OK in yellow, and asleep.">

- It follows your pointer, reads along while you type, and looks at whatever it marked for you.
- Hold the pointer over it and it squints happily. Drag it anywhere, or throw it: it bounces off the edges and stays where it lands.
- During a job it turns green and flies to each spot just before the click, so you always see what comes next.
- When it needs a decision it comes back, turns yellow and waits.
- Press the mic and speak, and your voice runs through it as rings. Walk away and it falls asleep.

The eye is one pixel shader ([`Eye.fx`](src/Eye.fx)): porcelain, a glass iris with real refraction, and a glossy lid. It uses no image files.
Clicks around it go through to the app underneath, it hides while a game or film fills the screen, and it stops floating and flying if
you've turned animations off in Windows. Floating costs about 3% of one processor core.

## Ask

<img src="docs/img/ask.png" alt="Spotter answering how to print a poster on A3, with a blue box around the Page size setting.">

Ask sees the screen you're working on, as it was when you opened the bar. It answers in a few short sentences and points with boxes,
circles, arrows and labels. A follow-up question takes a fresh look. It has no way to click or type.

## Do

<img src="docs/img/do.png" alt="Three moments of a real job in Calculator. The green eye hovers beside each button as Spotter works out 36 times 14 minus 4, ending at 500.">

<sub>A real job, "Work out 36 times 14, then take away 4": 3 steps, 11 seconds, $0.0007.</sub>

Do works in small steps: look at the app, choose the next actions, check each one, act, look again. Out of the box it may use
Calculator, Notepad and Paint. It starts on Haiku and asks Sonnet for help only when it gets stuck.

## Safety

Spotter checks every click and key press before it happens. These rules are code (mostly in [`Gate.cs`](src/Gate.cs)), not
instructions to the model.

| Check | What happens |
|---|---|
| Is this app on your list? | If not, blocked. Common terminals, password managers and trading apps are refused even if you list them. |
| What is really under the pointer? | Windows' own accessibility data decides. The model's word for it is never enough. |
| Is it a send, delete or pay button? | It stops and asks you. The same goes for a button with no name. |
| Is it still the same button after you said yes? | Checked again, also between the two halves of a double-click. |
| Is it a password box? | Typing into it is blocked. |

**Esc twice** stops everything. Moving your mouse or typing pauses it.

## Privacy

- **Ask** sends your question and a picture of the whole screen to Claude, so close anything private first.
- **Do** sends your task, pictures of the allowed app's own windows, and the names of what's in them: buttons, tabs, list rows, boxes.
  If the app window's title looks private (`.env`, a key file, "passwords"), it asks before sending.
- Pictures are never saved to disk. Next to the app it keeps your settings, where you left the eye, and `last-run.txt`: the steps of the
  last job as text, which can include what it typed. (The `--tour` recording below is the one thing that saves pictures.)
- There is no account, no analytics and no server of its own. The microphone level that moves the eye comes from Windows' volume meter;
  Spotter doesn't record sound. Dictation is Windows voice typing.

## Install

You need Windows 11, the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0), and Claude Code (the native installer, which
brings `claude.exe`), signed in.

```powershell
git clone https://github.com/autoxhumanlabs-ctrl/spotter
cd spotter
dotnet publish src -o app
app\Spotter.exe
```

Click the eye or press **Ctrl+Shift+Space**.

| Key | Action |
|---|---|
| Enter | Ask, or start the job |
| Tab | Switch between Ask and Do |
| Esc | Close |
| Esc twice | Stop a job |

Right-click the eye for settings, to hide it, or to quit.

### Allow another app

Open the settings from the eye's menu, add the app, and restart Spotter:

```json
{ "name": "Word", "process": "WINWORD", "launch": "winword.exe", "trusted": false }
```

`process` is the name in Task Manager's Details tab, without `.exe`. Leave `trusted` off for anything that can send, delete or pay: then
Enter and spots Windows can't identify ask first. Buttons with no name always ask. Allowing a browser allows every site in it, your bank included.

## Limits

- It's a personal project, tested on one PC. Watch it when you give it a job.
- Haiku sometimes misreads small or crowded screens. The checks above limit the damage, not the mistakes.
- The list of risky button words is English. Add your own language under `extraRiskWords` in the settings.
- Claude Haiku and Sonnet count against your Claude plan's limits.

## Development

.NET 9 and WPF, with no packages. The code is in `src`, and [`docs/SPEC.md`](docs/SPEC.md) explains the design decisions.

| File | What it does |
|---|---|
| `Orb.cs`, `Eye.fx` | The floating eye: movement, moods, drawing |
| `Hud.xaml` | The bar |
| `Marks.cs` | Boxes, circles and arrows over the screen |
| `Agent.cs` | The look, act, check loop |
| `Gate.cs` | The rules for what is blocked and what needs your OK |
| `Eyes.cs`, `Hands.cs` | Screenshots and accessibility data; mouse, keyboard and the stop keys |
| `Brain.cs` | Talks to Claude Code |

```powershell
app\Spotter.exe --selftest                 # 113 checks of the safety rules, no screen or mouse
app\Spotter.exe --tour tour                # plays and records the scene above
app\Spotter.exe --looks tour\eye.png       # every mood of the eye in one picture
app\Spotter.exe --bench CalculatorApp      # how well Haiku aims, without clicking
```

`--gatetest` really moves the mouse, in a test window with fake Send, Delete and Pay buttons:

```powershell
dotnet publish tests\Fixture -o tests\Fixture\bin\out
app\Spotter.exe --gatetest tests\Fixture\bin\out\Fixture.exe
```

Spotter hides itself from screenshots and recordings. Set `SPOTTER_SHOW_IN_CAPTURE=1` to film it.

## License

[MIT](LICENSE)

<sub>Inspired by OpenAI's Skydive, with its own code and design. Not connected with OpenAI or Anthropic.</sub>
