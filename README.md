# MeshSignalMonitor

Logs the signal strength of every router a MeshCore companion radio hears, over Bluetooth.

## Run

    run.cmd                        # radio KBBM7257, summary every 5 minutes
    run.cmd --minutes 1
    run.cmd --device T114          # any part of a paired device's Bluetooth name
    run.cmd --no-messages          # signal logging only

Ctrl+C stops it and writes a final summary. Disconnect the MeshCore app from the radio first.

## Files in `data/`

| File | Contents |
|---|---|
| `routers.csv` | Summary per router, over all runs |
| `messages.csv` | Channel messages, one row each, with every path a copy arrived by |
| `packets.csv` | Every packet received (time, SNR, RSSI, raw bytes) |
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
