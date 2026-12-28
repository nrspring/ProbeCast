using System.Collections.Concurrent;
using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace ProbeCast.Bluetooth;

internal sealed class ProbeScanner : IDisposable
{
    private readonly ConcurrentQueue<ProbePacket> _packets = new();
    private BluetoothLEAdvertisementWatcher? _watcher;
    private string _status = "Starting Bluetooth";
    private bool _disposed;

    public string Status => Volatile.Read(ref _status);

    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_watcher?.Status is BluetoothLEAdvertisementWatcherStatus.Started
            or BluetoothLEAdvertisementWatcherStatus.Stopping)
            return;

        try
        {
            if (_watcher is null)
            {
                _watcher = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Passive };
                _watcher.Received += OnReceived;
                _watcher.Stopped += OnStopped;
            }

            Volatile.Write(ref _status, "Listening for Chef iQ probes");
            _watcher.Start();
        }
        catch (Exception exception)
        {
            Volatile.Write(ref _status, $"Bluetooth unavailable · {exception.Message}");
        }
    }

    public bool TryRead(out ProbePacket? packet) => _packets.TryDequeue(out packet);

    private void OnReceived(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        foreach (var data in args.Advertisement.ManufacturerData)
        {
            if (data.CompanyId != ProbeDecoder.CompanyId || data.Data.Length is < 2 or > 18)
                continue;

            using var reader = DataReader.FromBuffer(data.Data);
            var bytes = new byte[data.Data.Length];
            reader.ReadBytes(bytes);
            var packet = ProbeDecoder.Decode(bytes, args.BluetoothAddress, args.Advertisement.LocalName,
                args.Timestamp.ToUniversalTime(), args.RawSignalStrengthInDBm);
            if (packet is not null)
                _packets.Enqueue(packet);
        }
    }

    private void OnStopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
        => Volatile.Write(ref _status, $"Bluetooth stopped · {args.Error}. Enable Bluetooth and retry.");

    public void Dispose()
    {
        _disposed = true;
        if (_watcher is null)
            return;

        _watcher.Received -= OnReceived;
        _watcher.Stopped -= OnStopped;
        _watcher.Stop();
    }
}
