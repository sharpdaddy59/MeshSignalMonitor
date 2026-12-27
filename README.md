# MeshSignalMonitor

See what your [MeshCore](https://github.com/meshcore-dev/MeshCore) companion radio hears. This Windows app
connects to one or more radios over Bluetooth, logs every packet they receive, and shows it on a local
web dashboard:

- **Router health:** signal strength of each router, judged against its own normal
- **Messages** on Public and your radio's other channels, with every path a copy took to reach you
- **Traffic** over time, by packet type
- **Radio comparison:** what one radio hears and another misses

It only listens: it never transmits on the mesh or changes your radio's settings.

## Requirements

- Windows 10 (version 2004) or later, with Bluetooth
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- A MeshCore radio with Bluetooth companion firmware, paired in Windows Bluetooth settings

Disconnect the MeshCore app from the radio first, since a radio accepts one connection at a time.

## Dashboard

    dashboard.cmd                  # starts logging and opens http://localhost:5080
    dashboard.cmd --no-radio       # look at recorded data without connecting
    dashboard.cmd --lan            # also reachable from other devices on the network (no password)

Open **Radios**, scan, and connect yours. The app starts out looking for the author's radio, KBBM7257;
disconnect that entry there, and it won't be tried again.

Closing the browser doesn't stop the logging. Ctrl+C in the console window does.

### Several radios

The **Radios** page scans for MeshCore radios and connects or disconnects them. Radios that were connected
are connected again at the next start.

With two or more, the main page shows each router's signal at every radio, and compares the radios over
the time they were all listening. A transmission counts as shared when both received exactly the same
packet by the same path. With `--lan`, anyone on the network can also connect and disconnect radios.

`--device`, `--data`, `--port` and `--no-browser` are also accepted.

### Router status

| Status | Meaning |
|---|---|
| Learning | Fewer than 30 packets, so no idea yet what is normal |
| Normal | Within 4 dB of its own usual signal, or better |
| Fading | Last 10 packets at least 4 dB weaker than usual |
| Quiet | At least 8 packets overdue, judged by its usual share of what arrived since |
| Unclear | Only a short ID was sent, and it fits several routers |

Many packets carry only a 1-byte router ID. The dashboard counts them towards a router when it
is the only one heard that fits. `routers.csv` keeps every ID exactly as received.

## Console only

    run.cmd --device MyRadio       # full radio name; summary every 5 minutes
    run.cmd --minutes 1
    run.cmd --no-messages          # signal logging only

Logs one radio to the same files, without the web page. Ctrl+C stops it and writes a final summary.
Run either this or the dashboard, not both.

## Files in `data/`

Each radio has its own files in `data/radios/<name>/`, except KBBM7257, which uses `data/` itself.
`radios.json` lists the radios in use. The folder is ignored by git, as it holds other people's messages.

| File | Contents |
|---|---|
| `routers.csv` | Summary per router, over all runs |
| `messages.csv` | Channel messages, one row each, with every path a copy arrived by |
| `packets.csv` | Every packet received (time, SNR, RSSI, raw bytes) |
| `listening.csv` | When the radio was connected (start, end) |
| `nodes.tsv` | Names learned from the contact list and from adverts |

To start fresh, move or rename the `data` folder while everything is stopped.

## Messages

The monitor decodes the Public channel and every channel set up on the radio. Channel keys are read
from the radio and held in memory only. `messages.csv` is rebuilt from `packets.csv`, so it includes
earlier runs, and is written once the channels have been read. Direct messages cannot be decoded.
Sender names are unverified, and `sent_time` comes from the sender's clock.

## Reading the numbers

- A reading is credited to the last hop of a flood packet (or to a router's own zero-hop advert).
  Direct-routed packets are logged but not counted.
- Packets too weak to decode never appear, so averages for marginal routers are optimistic.
- Nothing is recorded while the monitor is stopped or disconnected.

## Development

    dotnet test

| Project | Contents |
|---|---|
| `MeshSignalMonitor.Core` | Bluetooth, packet decoding, recording and analysis |
| `MeshSignalMonitor.Web` | Blazor dashboard |
| `MeshSignalMonitor` | Console monitor |

## License

[MIT](LICENSE)
