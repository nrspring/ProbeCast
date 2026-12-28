<img src="Assets/ProbeCast.svg" alt="ProbeCast icon: a smiling steak with a probe in it" width="96">

# ProbeCast

ProbeCast is a Windows app that shows live temperatures from Chef iQ wireless meat probes, graphs them, and saves each cook so you can look back at it later. It can also share a live dashboard with phones and other computers on your Wi-Fi.

![ProbeCast showing two probes, their targets, and a live temperature graph](docs/images/dashboard.png)

It listens to the Bluetooth signal the probes already broadcast. There is no pairing, account, or cloud service, and the Chef iQ hub and app keep working alongside it.

> ProbeCast is an unofficial project and is not affiliated with Chef iQ. The screenshots use simulated readings.

## What it does

- Finds nearby probes automatically
- Shows internal, ambient, and individual tip temperatures, plus battery and signal strength
- Marks each reading low, OK, or high against targets you set
- Has a stopwatch that shows on your computer and phone
- Records titled cooks to a SQLite database on your computer
- Shares a read-only live view over Wi-Fi, opened with a QR code
- Warns you when a probe's signal is weak or a phone loses its connection

## What you need

- Windows 10 version 2004 or later, or Windows 11
- A Bluetooth Low Energy adapter, which most laptops have built in
- One or more Chef iQ CQ60 probes
- The [.NET 11 SDK](https://dotnet.microsoft.com/download) to build and run it

## Install and run

```powershell
git clone https://github.com/nrspring/ProbeCast.git
cd ProbeCast
dotnet run -c Release
```

You can also open `ProbeCast.slnx` in Visual Studio.

## Using ProbeCast

### 1. Wake your probes

Take a probe out of its charging dock and keep it near your computer. It appears on its own within a few seconds. **Discover probes** lists everything in range if you want to check.

Each card shows the internal and ambient temperatures, with the tip sensors drawn along the probe.

### 2. Choose where to save cooks

The first time you run ProbeCast, click **Choose a folder** to create a database there, or **Open existing database** if you already have one. You can switch later with the **Database** button. Live readings work without a database, but recording needs one.

### 3. Set targets (optional)

Click **Set targets** and enter a low and high for the internal and ambient temperatures. Use the same targets for every probe or set each one individually. Leave a box empty to skip that limit.

<img src="docs/images/targets.png" alt="Temperature targets popup with low and high boxes for internal and ambient" width="520">

Targets are shaded on the live graph, and each reading is marked **Low**, **OK**, or **High**.

### 4. Record a cook

1. Enter a cook title.
2. Choose how often to save a reading, from every 10 seconds to every minute.
3. Click **Start recording**.
4. Click **Stop recording** when the food is done.

Every probe in range is recorded.

### 5. Time it

Use the stopwatch at the top of the window. It keeps counting if you close ProbeCast, and it also shows on the phone dashboard. Click **Pause** to stop it, then **Reset** to clear it.

The stopwatch is separate from recording, so starting one doesn't start the other.

### 6. Look back at old cooks

Pick a cook from **Cook history** to see its graph, and move the mouse over the graph for exact temperatures. **Back to live** returns to the current readings. **Delete cook** permanently removes the cook and its readings.

![A saved brisket cook shown on the graph](docs/images/cook-history.png)

### 7. Watch from your phone

1. Click **Wi-Fi settings** and tick **Share over Wi-Fi**.
2. If the popup says the port isn't open, click **Allow on Wi-Fi** and approve the Windows prompt.
3. Scan the QR code on the main screen with a phone on the same Wi-Fi.

<img src="docs/images/wifi-settings.png" alt="Wi-Fi casting popup with the sharing switch, port, and firewall status" width="420">

The dashboard updates every second. If it loses touch with your computer, it says so clearly, dims the old readings, and keeps trying to reconnect.

<p>
  <img src="docs/images/phone.png" alt="Phone dashboard with two probes and a graph" width="300">
  <img src="docs/images/phone-disconnected.png" alt="Phone dashboard with a red connection lost banner" width="300">
</p>

ProbeCast has to stay open on your computer while you use the dashboard. Anyone on the same Wi-Fi who has the address can view it without a password, but they can't change anything, including the stopwatch.

## Signal range

Metal blocks Bluetooth, so a closed grill or smoker shortens the range a lot. Start with the computer 5 to 10 feet away. When a probe's signal gets weak, its card turns yellow:

![A probe card with a yellow weak signal warning](docs/images/weak-signal.png)

## Troubleshooting

| Problem | What to try |
| --- | --- |
| No probes appear | Turn on Bluetooth, take the probe out of its dock, and move closer. Click **Retry** if ProbeCast shows a Bluetooth error. |
| A card is dimmed | No reading has arrived for 30 seconds. Move the computer closer. Readings resume on their own. |
| **Start recording** is grayed out | Enter a cook title. |
| Your phone can't open the dashboard | Check that both devices are on the same Wi-Fi and that **Wi-Fi settings** shows the port is open. Guest networks often block devices from reaching each other. |
| The dashboard says the port can't be used | Another program may be using it. Enter a different port in **Wi-Fi settings**, then scan the new QR code. |

## Your data

Cooks are stored in the SQLite file you chose, named `ProbeCast.sqlite` by default. ProbeCast doesn't send them anywhere.

| Table | Contents |
| --- | --- |
| `cooks` | Title, start time, and end time |
| `probe_samples` | Temperatures, battery, and signal strength (`rssi_dbm`) for each saved reading |

Temperatures are stored in Celsius and shown in Fahrenheit. Times are Unix milliseconds in UTC. Targets are not saved with a cook.

App settings are kept in `%LOCALAPPDATA%\ProbeCast\settings.json`.

## Good to know

- Chef iQ doesn't publish its Bluetooth format, so a probe firmware update could stop ProbeCast from reading it.
- The order of the tip sensors on the probe drawing is a best guess. It isn't documented.

## Credits

Probe decoding is based on the packet format documented by [chefiq-ble](https://github.com/Invader444/chefiq-ble). The app is built with [Avalonia](https://avaloniaui.net/) and [QRCoder](https://github.com/codebude/QRCoder).

## License

ProbeCast is available under the [MIT License](LICENSE).
