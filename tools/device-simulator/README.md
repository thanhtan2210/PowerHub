# Virtual Device Simulator

Replays measured appliance data as one PowerHub device. It is an ordinary MQTT client: it signs in with a device credential and publishes to that device's topic. It calls no internal endpoint and writes no database. The [design](../../docs/testing/device-simulator.md) describes more than is built; see the limits below.

## Data

`fixtures/uci-appliances-2016-01-12.csv` holds two days (288 rows, every ten minutes) of one Belgian house, from [UCI Appliances Energy Prediction](https://archive.ics.uci.edu/dataset/374/appliances+energy+prediction) by Luis Candanedo, [doi:10.24432/C5VC8G](https://doi.org/10.24432/C5VC8G), licensed [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/). Changes: rows and columns were selected and temperature and humidity rounded to two decimals. `fixtures/build_fixture.py` rebuilds it and checks the source checksum.

| Published | From |
| --- | --- |
| `powerW` | Appliance energy per ten minutes, times six: the average power in that interval |
| `energyWh` | Running total of appliance energy since the first row |
| `temperatureC`, `humidityPct` | Kitchen sensor |

Times are shifted so that the last row is observed when the run starts. The ten-minute spacing is kept; `--speed` changes only how long the replay takes.

## Run

```sh
export POWERHUB_DEVICE_ID=... POWERHUB_DEVICE_CREDENTIAL=...   # shown once when the device is registered
export POWERHUB_ACCESS_TOKEN=...                               # optional: lets the run check what was stored
dotnet run --project tools/device-simulator/PowerHub.DeviceSimulator -- \
  --fixture tools/device-simulator/fixtures/uci-appliances-2016-01-12.csv --duplicates 10 --malformed 8
```

`--duplicates`, `--malformed`, `--late`, `--dropped` and `--disconnects` inject faults at places chosen by `--seed`. Message ids derive from `--run`, so repeating a run, also after stopping it halfway, stores nothing twice.

The summary compares what was sent with what the public API returns afterwards. [`reports/simulator-run.json`](../../reports/simulator-run.json) is the summary of the last `tests/integration/telemetry-flow.sh`.

## Limits

One device per process. No checkpoint, pause, or REFIT data. A passing replay says nothing about real sensors, firmware, or radio.
