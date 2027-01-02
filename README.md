# MeshSignalMonitor

See what your [MeshCore](https://github.com/meshcore-dev/MeshCore) companion radio hears. This Windows app
connects to one or more radios over Bluetooth, logs every packet they receive, and shows it on a
dashboard in its own window:

- **Router health:** signal strength of each router, judged against its own normal
- **Messages** on Public and your radio's other channels, with every path a copy took to reach you
- **Traffic** over time, by packet type
- **Radio comparison:** what one radio hears and another misses
- **Sending** channel messages, and which repeaters picked them up
- **Tests** that send numbered messages at intervals, to compare radios, antennas or times of day
- **Ping:** which repeaters hear your radio directly, and how well
- **Map** of the routers around you by distance and direction

![The Overview page: routers heard by two radios, messages and packets over time](docs/screenshots/overview.png)

It transmits only when you press Send or Ping, or while a test you started is running, and never changes your
radio's settings.

**[Watch the two-minute overview on YouTube](https://www.youtube.com/watch?v=-Wxkz3Rxgec)**

<a href="https://www.youtube.com/watch?v=-Wxkz3Rxgec"><img src="docs/screenshots/video.png" width="480" alt="Video: which MeshCore repeaters can actually hear you?"></a>

## Requirements

- Windows 10 (version 2004) or later, 64-bit, with Bluetooth
- A MeshCore radio with Bluetooth companion firmware, paired in Windows Bluetooth settings
- For the window: WebView2, which is part of Windows 11 and on nearly every Windows 10 PC. Without it, the
  dashboard opens in your browser instead.

Disconnect the MeshCore app from the radio first, since a radio accepts one connection at a time.

## Install

1. Download the zip from the [latest release](../../releases/latest) and unzip it into a folder of your own,
   such as `Documents`. Don't use `Program Files`, because the records are kept beside the program.
2. Run `MeshSignalMonitor.Dashboard.exe`. Nothing else needs installing.

The program is not code-signed, so Windows may show "Windows protected your PC" the first time. Choose
**More info**, then **Run anyway**.

To check a download, compare its SHA-256 with the one in the release notes:

```
certutil -hashfile MeshSignalMonitor-v1.2.3-win-x64.zip SHA256
```

Releases after v1.4.0 also carry a record, made by GitHub, that the zip was built from this repository's
source at that tag. With the [GitHub CLI](https://cli.github.com) installed, check it with
`gh attestation verify <the zip> -R <owner>/<repository>`, using the owner and repository from this page's address.

The options below work the same with the exe, for example `MeshSignalMonitor.Dashboard.exe --lan`. Records go
into a `data` folder in the folder the program is started from. The version shows at the right of the top
bar. To update, replace the program files with those of a newer release and keep the `data` folder.

To run from source instead, install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
and use `dashboard.cmd` and `run.cmd`, which keep their records in `data` beside them.

## Dashboard

    dashboard.cmd                  # starts logging and opens the window
    dashboard.cmd --no-radio       # look at recorded data without connecting
    dashboard.cmd --lan            # also reachable from other devices on the network (no password)
    dashboard.cmd --no-window      # no window or icon: a console, and the page in your browser

The first time, it opens the **Radios** page: scan, then connect yours. While no radio is connected, the Overview
says so and offers to connect the ones it knows.

The blue bar at the top shows which radios are connected. Its **Auto** button switches between light and
dark colours, or follows how Windows is set. The pages are the tabs below it, and the version is at the
bottom of each page.

`--device`, `--data` and `--port` are also accepted, and `--no-browser` together with `--no-window`.

### The window and its icon

Recording goes on for as long as the program runs, whether or not its window is open. While it runs, it
has an icon in the notification area, by the clock. Windows may keep it behind the **^** there.

- **Closing the window** asks the first time whether to keep recording in the background or to stop and
  exit. Tick **Don't ask again** to make that the rule. The icon's menu can change it later.
- **To open the window again**, select the icon, or just start the program again.
- **To stop recording and exit**, use **Exit** at the right of the top bar, or right-click the icon. If a
  test is running, it asks first.

The same page is at `http://localhost:5080` in any browser on the PC while the program runs. Shutting down
or signing out of Windows closes the program properly.

With `--no-window`, Ctrl+C in the console stops it.

### Several radios

The **Radios** page scans for MeshCore radios and connects or disconnects them. Radios that were connected
are connected again at the next start.

With two or more, the main page shows each router's signal at every radio, and compares the radios over
the time they were all listening. The comparison is a tile on the Overview. Select it to open the full table. A transmission counts as shared when both received exactly the same
packet by the same path.

With `--lan`, anyone on the network can also connect and disconnect radios, and send messages and
start tests under your radio's name.

### Periods and markers

The buttons at the top of the Overview choose the period that every figure, table and chart covers:
the last 4 hours, 24 hours, 7 days or 30 days, or everything recorded.

When you change something, such as moving a radio or its antenna, select **Add marker** and say in a few
words what changed. Leave the time empty to mark this moment, or fill it in for a change you made earlier.
A marker can be about all radios or about one. Each marker then:

- starts a new period in the **Markers and tests** list, running until the next marker, or until now,
  so that what was recorded before and after the change isn't mixed together
- shows as a line on the charts
- restarts the router status for the radios it is about, since what is normal for a router may have changed

Every test is in that list as a period too, and shows as a bar along the top of the charts. Looking back
at a period that has ended, the signal shown for a router is its typical one in that period, and the
status column is left out, since status is about now. The Messages page follows a marker's or a test's
period, but not the fixed lengths of time.

Nothing is deleted or moved by any of this. Markers are kept in `markers.tsv`, and removing one only
removes the note.

### Sending

![The Messages page: messages on one channel, and the box that sends one](docs/screenshots/messages.png)

The box at the bottom of the **Messages** page sends to a channel from any connected radio. It is ready once the radio's
channels have been read, up to a minute after connecting. A message is sent once, without retries.

Each sent message then shows which repeaters picked it up: the first ID in the path of every repeat your
radios hear. The dot beside it means the same as on the Tests page. "No repeats heard" doesn't prove that it failed, as a repeater may be out of your radios'
hearing. The box also shows how many bytes per router ID the radio uses. Repeaters with firmware older
than 1.14 drop packets with more than 1.

### Ping

![A ping: which repeaters answered each radio, and the signal both ways](docs/screenshots/ping.png)

**Ping** on the **Tests** page asks every repeater within direct reach of a radio how well it hears that
radio. Each one that answers is listed with the signal both ways: how well it received the ping, and
how well your radio received its answer. This is the quickest way to find out which repeaters hear you,
which listening alone can't tell.

A ping and its answers are not passed on by anyone, so it loads the mesh far less than a message, and
it says nothing about what lies beyond your nearest repeaters. A repeater answers at most 4 pings in 2
minutes, from anyone. Repeaters that are hidden or run old firmware never answer, so silence doesn't
prove that a repeater can't hear you. The radio needs companion firmware that knows the command
(`CMD_SEND_CONTROL_DATA`); if it refuses, the page says so.

### Tests

![A finished test: how many messages from each radio were picked up, and by which repeaters](docs/screenshots/test.png)

The **Tests** page sends numbered messages such as `T3 A4/10` (test 3, first radio, message 4 of 10) at
regular intervals. Several radios take turns, so they face the same conditions. For each radio it shows
how many messages were picked up, by which repeaters, and how many went further, which means that at
least one more repeater passed them on. It only knows what your own radios heard. A row of dots shows
the same for every message: filled if it went further, half filled if it was only picked up, and empty
if no repeat was heard.

Under that, **Received during the test** shows what each radio heard while the test ran, and
**Show this period on the Overview** opens the whole Overview for just that time.

Finished tests fold down to one line each, with the newest open. Select a line to open it, and the page
remembers what you left open, as it does for the Ping section.

Every message is repeated all over the area, so a test is limited to 30 messages in all, at least 2
minutes apart, and can't use the Public channel. Messages that weren't sent, or that the radio didn't
confirm, are left out of the results. A test stops for good when you press Stop or exit the program.

A test can send pings in place of messages. It then shows, for each radio, how many pings every
repeater answered and the typical signal both ways. A ping test needs no channel, and may send up to 60
pings in all, at least 1 minute apart.

![A ping test: how many pings each repeater answered, for each radio](docs/screenshots/pingtest.png)

### Map

![The Map page: routers by distance and direction, with the ones that picked up your messages](docs/screenshots/map.png)

The Map page draws the routers around your radio by distance and direction: your radio in the middle, north up,
with rings for distance. There is no street map behind it, so it works without internet and nothing is sent
anywhere.

- A dot is a router you hear, placed where its owner says it is. The stronger its colour, the stronger its signal.
- An orange line goes to each router that picked up messages you sent from the dashboard. A thicker line means more messages.
- A hollow dot picked up your messages without being heard itself.
- Packets often carry only a short ID, which can fit several routers. They are then counted for the one of those
  you hear, or else the nearest. That is likely right but not certain, so the map marks it: a dashed line or
  ring and the word "probably" where everything about a router rests on short IDs, and a "?" where only part does.

The table beside it lists the same routers with distance, direction, signal and counts. Routers that don't tell
their position are listed under "Position unknown". Owners set positions by hand, so some are rough or wrong.

The page needs to know where your radio is. A radio that has its own position set fills this in when it
connects. Otherwise type the latitude and longitude on the **Radios** page. It is kept in `radios.json` on
your PC only. Keep in mind that a screenshot of the map shows roughly where you are.

### Router status

![A router page: signal at each radio over seven days, with markers](docs/screenshots/router.png)

When any router is fading or quiet, the **Need a look** tile is outlined. Select it to list only those.

| Status | Meaning |
|---|---|
| Learning | Fewer than 30 packets, so no idea yet what is normal |
| Normal | Within 4 dB of its own usual signal, or better |
| Fading | Last 10 packets at least 4 dB weaker than usual |
| Quiet | At least 8 packets overdue, judged by its usual share of what arrived since |
| Unclear | Only a short ID was sent, and it fits several routers |

After a marker, a router is judged only by what was heard since, so it starts again at Learning.

These limits have only been tried on one mesh so far. If they don't suit yours, please open an issue.

The bar beside each signal shows how much room it has. It is empty at the weakest signal that radio has
ever received, which is about as weak as it can make out, and full at 20 dB above that.

Many packets carry only a 1-byte router ID. The dashboard counts them towards a router when it
is the only one heard that fits. `routers.csv` keeps every ID exactly as received.

## Console only

    run.cmd --device MyRadio       # full radio name; summary every 5 minutes
    run.cmd                        # the same, once there is only one radio to choose from
    run.cmd --minutes 1
    run.cmd --no-messages          # signal logging only

Logs one radio to the same files, without the web page. Ctrl+C stops it and writes a final summary.
Run either this or the dashboard, not both.

## Files in `data/`

Each radio has its own files in `data/radios/<name>/`. `radios.json` lists the radios, their folders and, once known, where each radio is.
The `data` folder is ignored by git, as it holds other people's messages.

| File | Contents |
|---|---|
| `routers.csv` | Summary per router, over all runs |
| `messages.csv` | Channel messages, one row each, with every path a copy arrived by |
| `sent.tsv` | Messages sent from the dashboard |
| `pings.csv` | Pings sent from the dashboard, with one line for each repeater that answered |
| `channels.txt` | Names of the hashtag channels seen on the radio |
| `packets.csv` | Every packet received (time, SNR, RSSI, raw bytes) |
| `listening.csv` | When the radio was connected (start, end) |
| `nodes.tsv` | Names learned from the contact list and from adverts, and the position (latitude, longitude) of each node that sends one |

`tests.json`, next to `radios.json`, holds the tests and when each message was sent. `markers.tsv`,
in the same place, holds the markers (time, radio or empty for all, note). `app.json` holds the window's
place and what closing it does. `monitor.log` is what a console would show: each packet and message as
it arrives, and any connection problems. It is replaced once it reaches 2 MB, and the one before is kept
as `monitor.log.old`.

To start fresh, move or rename the `data` folder while everything is stopped.

## Messages

The monitor decodes the Public channel and every channel set up on the radio. Channel keys are read
from the radio and held in memory only. The names of hashtag channels are kept in `channels.txt`,
because a hashtag channel's key comes from its name. That lets their messages and test results show
while no radio is connected. Messages on private channels show only while a radio that has the
channel is connected. `messages.csv` is rebuilt from `packets.csv`, so it includes
earlier runs, and is written once the channels have been read. Direct messages cannot be decoded.
Sender names are unverified, and `sent_time` comes from the sender's clock.

Only messages heard while the monitor is connected are recorded. The radio keeps no history of
received packets, so anything that arrives while the monitor is disconnected, or while another app
such as the MeshCore phone app is connected, never appears. A radio does not hear its own
transmissions either, so a message sent from another app shows only if a second monitored radio
heard it. The monitor leaves the radio's queue of unread messages alone, so those messages are
still waiting when you open the MeshCore app. For a complete record, keep the monitor connected
to that radio.

## Reading the numbers

- A reading is credited to the last hop of a flood packet (or to a router's own zero-hop advert).
  Direct-routed packets are logged but not counted.
- Packets too weak to decode never appear, so averages for marginal routers are optimistic.
- Nothing is recorded while the monitor is stopped or disconnected.

## Development

    dotnet test

| Project | Contents |
|---|---|
| `MeshSignalMonitor.Core` | Bluetooth, packet decoding, sending, recording and analysis |
| `MeshSignalMonitor.Web` | Blazor dashboard, and the window and icon around it |
| `MeshSignalMonitor` | Console monitor |

Every push to `main` is built and tested by GitHub Actions. Pushing a tag such as `v1.2.3` also publishes
that version as a release, with both programs in one zip:

    git tag v1.2.3
    git push origin v1.2.3

## License

[MIT](LICENSE)
