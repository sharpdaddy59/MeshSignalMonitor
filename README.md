# MeshSignalMonitor

Logs the signal strength of every router a MeshCore companion radio hears, over Bluetooth.

## Run

    run.cmd                        # radio KBBM7257, summary every 5 minutes
    run.cmd --minutes 1
    run.cmd --device T114          # any part of a paired device's Bluetooth name
    run.cmd --no-messages          # signal logging only

Ctrl+C stops it and writes a final summary. Disconnect the MeshCore app from the radio first.

## Dashboard

    dashboard.cmd                  # logs like run.cmd and opens http://localhost:5080
    dashboard.cmd --no-radio       # look at recorded data without connecting
    dashboard.cmd --lan            # also reachable from other devices on the network (no password)

### Several radios

The **Radios** page scans for MeshCore radios and connects or disconnects them. Radios that were connected
are connected again at the next start. A new radio must first be paired in Windows Bluetooth settings.

With two or more, the main page shows each router's signal at every radio, and compares the radios over
the time they were all listening. A transmission counts as shared when both received exactly the same
packet by the same path. With `--lan`, anyone on the network can also connect and disconnect radios.

Run either the console monitor or the dashboard, not both: they write the same files.
`--device`, `--data`, `--port` and `--no-browser` are also accepted.

| Status | Meaning |
|---|---|
| Learning | Fewer than 30 packets, so no idea yet what is normal |
| Normal | Within 4 dB of its own usual signal, or better |
| Fading | Last 10 packets at least 4 dB weaker than usual |
| Quiet | At least 8 packets overdue, judged by its usual share of what arrived since |
| Unclear | Only a short ID was sent, and it fits several routers |

About half of all packets carry a 1-byte router ID. The dashboard counts them towards a router when it
is the only one heard that fits. `routers.csv` keeps every ID exactly as received.

## Files in `data/`

The first radio (KBBM7257) uses `data/` itself. Others have the same files in `data/radios/<name>/`,
for `run.cmd --device` too. `radios.json` lists the radios in use.

| File | Contents |
|---|---|
| `routers.csv` | Summary per router, over all runs |
| `messages.csv` | Channel messages, one row each, with every path a copy arrived by |
| `packets.csv` | Every packet received (time, SNR, RSSI, raw bytes) |
| `listening.csv` | When the radio was connected (start, end) |
| `nodes.tsv` | Names learned from the contact list and from adverts |

To start fresh, move or rename the `data` folder while the monitor is stopped.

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
