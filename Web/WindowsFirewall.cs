using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace ProbeCast.Web;

internal sealed record FirewallStatus(bool NeedsRule, string Message);

internal static class WindowsFirewall
{
    private const int Inbound = 1;
    private const int Allow = 1;
    private const int Tcp = 6;
    private const int PrivateAndPublic = 6;
    private static string Executable => Path.Combine(AppContext.BaseDirectory, "ProbeCast.exe");

    public static bool ValidPort(int port) => port is >= 1 and <= 65535;

    public static FirewallStatus Check(int port)
    {
        try
        {
            dynamic policy = ComObject("HNetCfg.FwPolicy2");
            int profiles = policy.CurrentProfileTypes;
            int blockingProfiles = 0;

            foreach (int profile in new[] { 1, 2, 4 })
            {
                if ((profiles & profile) == 0 || !(bool)policy.FirewallEnabled[profile])
                    continue;

                if ((bool)policy.BlockAllInboundTraffic[profile])
                    return new(false, "Your firewall is set to block all incoming connections, so other devices can't connect.");

                if ((int)policy.DefaultInboundAction[profile] != Allow)
                    blockingProfiles |= profile;
            }

            if (blockingProfiles == 0)
                return new(false, "Your firewall isn't blocking ProbeCast.");

            if ((int)policy.LocalPolicyModifyState != 0)
                return new(true, "Your firewall may be managed by a policy that overrides this setting.");

            dynamic? rule = FindRule(policy.Rules, RuleName(port));
            if (rule is not null && (bool)rule.Enabled && (int)rule.Action == Allow
                && (int)rule.Direction == Inbound && (int)rule.Protocol == Tcp
                && string.Equals((string?)rule.ApplicationName, Executable, StringComparison.OrdinalIgnoreCase)
                && string.Equals((string?)rule.LocalPorts, port.ToString(), StringComparison.Ordinal)
                && string.Equals((string?)rule.RemoteAddresses, "LocalSubnet", StringComparison.OrdinalIgnoreCase)
                && string.Equals((string?)rule.InterfaceTypes, "Wireless", StringComparison.OrdinalIgnoreCase)
                && !(bool)rule.EdgeTraversal && ((int)rule.Profiles & blockingProfiles) == blockingProfiles)
            {
                return new(false, $"✓ Devices on your Wi-Fi can connect on port {port}.");
            }

            return new(true, $"Port {port} isn't open yet, so other devices may not connect. Windows will ask for administrator approval.");
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            return new(true, $"Could not check Windows Firewall. {exception.Message}");
        }
    }

    public static async Task<bool> RequestAllowanceAsync(int port)
    {
        var start = new ProcessStartInfo(Executable)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden
        };
        start.ArgumentList.Add("--allow-wifi-port");
        start.ArgumentList.Add(port.ToString());
        try
        {
            using var helper = Process.Start(start) ?? throw new InvalidOperationException("Could not start the firewall helper.");
            await helper.WaitForExitAsync();
            if (helper.ExitCode != 0)
                throw new InvalidOperationException("Windows did not apply the ProbeCast rule. Check your firewall policy.");

            return true;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            return false;
        }
    }

    public static int AllowPort(int port)
    {
        if (!ValidPort(port) || !File.Exists(Executable))
            return 1;

        try
        {
            dynamic policy = ComObject("HNetCfg.FwPolicy2");
            dynamic rules = policy.Rules;
            dynamic rule = ComObject("HNetCfg.FWRule");
            rule.Name = RuleName(port);
            rule.Description = "Allows ProbeCast dashboard connections from the local Wi-Fi subnet.";
            rule.ApplicationName = Executable;
            rule.Protocol = Tcp;
            rule.LocalPorts = port.ToString();
            rule.RemoteAddresses = "LocalSubnet";
            rule.InterfaceTypes = "Wireless";
            rule.Direction = Inbound;
            rule.Action = Allow;
            rule.Profiles = PrivateAndPublic;
            rule.EdgeTraversal = false;
            rule.Enabled = true;

            if (FindRule(rules, RuleName(port)) is not null)
                rules.Remove(RuleName(port));

            rules.Add(rule);
            return 0;
        }
        catch (Exception exception) when (exception is COMException or InvalidOperationException)
        {
            return 1;
        }
    }

    private static object ComObject(string id) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(id) ?? throw new InvalidOperationException($"{id} is unavailable."))
        ?? throw new InvalidOperationException($"{id} could not start.");

    private static object? FindRule(dynamic rules, string name)
    {
        // INetFwRules.Item reports an absent name as HRESULT_FROM_WIN32(ERROR_FILE_NOT_FOUND).
        try { return rules.Item(name); }
        catch (Exception exception) when ((uint)exception.HResult == 0x80070002) { return null; }
    }

    private static string RuleName(int port)
    {
        string installation = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Executable.ToUpperInvariant())))[..12];
        return $"ProbeCast Wi-Fi dashboard {port} ({installation})";
    }
}
